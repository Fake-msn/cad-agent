using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data.Relations;
using CadAgent.Data.Semantic;
using CadAgent.Data.Vision;
using CSMath;

namespace CadAgent.Data.Tests;

public class RelationVisionTests
{
    private static WalkedEntity WI(string handle, double x, double y, string blockName, string sheet = "S0")
    {
        var blk = new BlockRecord(blockName);
        return new WalkedEntity(new Insert(blk) { InsertPoint = (XYZ)new XY(x, y) }, handle, "0", x, y, sheet, Array.Empty<(double X, double Y)>());
    }

    private static WalkedEntity WT(string handle, double x, double y, string text) =>
        new(new TextEntity { InsertPoint = (XYZ)new XY(x, y), Value = text }, handle, "0", x, y, "S0", Array.Empty<(double X, double Y)>());

    private sealed class FakeLlm : CadAgent.Core.ILlmClient
    {
        public string Reply = "";
        public string? LastPrompt;
        public Task<CadAgent.Core.ChatResponse> ChatAsync(CadAgent.Core.ChatRequest r, CancellationToken ct = default)
        {
            LastPrompt = r.Messages.Count > 0 ? r.Messages[0].Content : null;
            return Task.FromResult(new CadAgent.Core.ChatResponse(Reply, new CadAgent.Core.TokenUsage(1, 1), "fake"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    [Fact]
    public void ParseGraphicClaims_ValidAndInvalid()
    {
        var (claims, err) = VisionReader.ParseGraphicClaims(
            "{\"claims\":[{\"kind\":\"symbol-class\",\"text\":\"Equipment\",\"region\":\"center\",\"confidence\":0.9}," +
            "{\"kind\":\"label-attach\",\"text\":\"PF-1\",\"region\":\"left\",\"confidence\":0.85}," +
            "{\"kind\":\"bogus\",\"text\":\"x\",\"region\":\"r\",\"confidence\":0.9}]}");
        Assert.Null(err);
        Assert.Equal(2, claims.Count);
        Assert.Equal("symbol-class", claims[0].Kind);
        Assert.Equal("Equipment", claims[0].Text);
        var (bad, berr) = VisionReader.ParseGraphicClaims("not json");
        Assert.Empty(bad);
        Assert.NotNull(berr);
    }

    [Fact]
    public void ReadGraphicTile_UsesGraphicPrompt_AndParsesClaims()
    {
        var llm = new FakeLlm { Reply = "{\"claims\":[{\"kind\":\"symbol-class\",\"text\":\"Lighting\",\"region\":\"c\",\"confidence\":0.9}]}" };
        var reader = new VisionReader(llm);
        var read = reader.ReadGraphicTileAsync(new byte[] { 1, 2, 3 }).GetAwaiter().GetResult();
        Assert.Single(read.Claims);
        Assert.Null(read.ParseError);
        Assert.Equal(VisionReader.GraphicPrompt, llm.LastPrompt);
    }

    [Fact]
    public void FindCandidates_UnannotatedInsertBlocks_GroupedByBlockName()
    {
        var overlay = new SemanticOverlay();
        overlay.Annotations.Add(new SemanticAnnotation("I-ANNOT", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S0"));
        var walked = new List<WalkedEntity>
        {
            WI("I-1", 0, 0, "BLK-X"), WI("I-2", 100, 0, "BLK-X"),
            WI("I-ANNOT", 200, 0, "BLK-OK"),
            WI("I-3", 300, 0, "BLK-Y"),
        };
        var cs = RelationVisionGate.FindCandidates(overlay, walked, 20);
        Assert.Equal(new[] { "BLK-X", "BLK-Y" }, cs.Select(c => c.BlockName));
        Assert.Equal(2, cs[0].Instances);
        Assert.Equal("I-1", cs[0].Handle);
    }

    [Fact]
    public void Gate_SymbolClass_OverTrust_AddsAnnotations_And_LabelAttachNeedsGtMatch()
    {
        var cands = new[] { new VisionBlockCandidate("BLK-X", 2, "I-1", "S0") };
        var claims = new Dictionary<string, IReadOnlyList<VisionGraphicClaim>>
        {
            ["BLK-X"] = new[]
            {
                new VisionGraphicClaim("symbol-class", "Equipment", "center", 0.9),
                new VisionGraphicClaim("label-attach", "PF-1", "left", 0.85),
                new VisionGraphicClaim("label-attach", "不存在的字", "right", 0.85),
                new VisionGraphicClaim("symbol-class", "Unknown", "center", 0.9),
            },
        };
        var walked = new List<WalkedEntity>
        {
            WI("I-1", 0, 0, "BLK-X"), WI("I-2", 100, 0, "BLK-X"),
            WT("T-1", 10, 10, "PF-1"),
        };
        var g = RelationVisionGate.Gate(cands, claims, walked);
        Assert.Equal(2, g.ExtraAnnotations.Count);
        Assert.All(g.ExtraAnnotations, a => Assert.Equal(SemanticClass.Equipment, a.Class));
        Assert.All(g.ExtraAnnotations, a => Assert.Equal(Provenance.LlmInference, a.Provenance));
        Assert.All(g.ExtraAnnotations, a => Assert.Equal(0.9, a.Confidence, 3));
        Assert.Contains(g.LabelHints, h => h.BlockName == "BLK-X" && h.Text == "PF-1");
        Assert.DoesNotContain(g.LabelHints, h => h.Text == "不存在的字");
        Assert.Contains(g.Ambiguities, a => a.Kind == "vision-rejected" && a.Reason.Contains("不存在的字"));
        Assert.Contains(g.Ambiguities, a => a.Kind == "vision-rejected" && a.Reason.Contains("Unknown"));
    }

    [Fact]
    public void Gate_LowConfidence_Rejected()
    {
        var cands = new[] { new VisionBlockCandidate("BLK-X", 1, "I-1", "S0") };
        var claims = new Dictionary<string, IReadOnlyList<VisionGraphicClaim>>
        {
            ["BLK-X"] = new[] { new VisionGraphicClaim("symbol-class", "Equipment", "c", 0.79) },
        };
        var g = RelationVisionGate.Gate(cands, claims, new List<WalkedEntity> { WI("I-1", 0, 0, "BLK-X") });
        Assert.Empty(g.ExtraAnnotations);
        Assert.Single(g.Ambiguities);
        Assert.Equal("vision-rejected", g.Ambiguities[0].Kind);
    }

    [Fact]
    public void ParseGraphicResults_ReadsViewOutput()
    {
        var d = RelationVisionGate.ParseGraphicResults(
            "{\"results\":[{\"block\":\"BLK-X\",\"claims\":[{\"kind\":\"symbol-class\",\"text\":\"Device\",\"region\":\"c\",\"confidence\":0.9}],\"parseError\":null}]}");
        Assert.Single(d);
        Assert.Equal("Device", d["BLK-X"][0].Text);
    }
}
