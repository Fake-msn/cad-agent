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
    public async Task ReadGraphicTile_UsesGraphicPrompt_AndParsesClaims()
    {
        var llm = new FakeLlm { Reply = "{\"claims\":[{\"kind\":\"symbol-class\",\"text\":\"Lighting\",\"region\":\"c\",\"confidence\":0.9}]}" };
        var reader = new VisionReader(llm);
        var read = await reader.ReadGraphicTileAsync(new byte[] { 1, 2, 3 });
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
        var claims = new Dictionary<string, ParsedGraphicBlock>
        {
            ["BLK-X"] = new ParsedGraphicBlock(new[]
            {
                new VisionGraphicClaim("symbol-class", "Equipment", "center", 0.9),
                new VisionGraphicClaim("label-attach", "PF-1", "left", 0.85),
                new VisionGraphicClaim("label-attach", "不存在的字", "right", 0.85),
                new VisionGraphicClaim("symbol-class", "Unknown", "center", 0.9),
            }, null),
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
        var claims = new Dictionary<string, ParsedGraphicBlock>
        {
            ["BLK-X"] = new ParsedGraphicBlock(new[] { new VisionGraphicClaim("symbol-class", "Equipment", "c", 0.79) }, null),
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
        Assert.Equal("Device", d["BLK-X"].Claims[0].Text);
        Assert.Null(d["BLK-X"].ParseError);
    }

    [Fact]
    public void ParseGraphicResults_DirtyInput_DoesNotThrow()
    {
        // 非 JSON 文本→空字典
        Assert.Empty(RelationVisionGate.ParseGraphicResults("not json"));
        Assert.Empty(RelationVisionGate.ParseGraphicResults("{bad json"));
        // 根为数组/字符串→空字典（不抛 InvalidOperationException）
        Assert.Empty(RelationVisionGate.ParseGraphicResults("[{\"block\":\"BLK-A\"}]"));
        Assert.Empty(RelationVisionGate.ParseGraphicResults("\"just a string\""));
        Assert.Empty(RelationVisionGate.ParseGraphicResults("{\"results\":42}"));
        // results 元素为标量 / claims 元素为标量→跳过非法条目，合法条目保留
        var d = RelationVisionGate.ParseGraphicResults(
            "{\"results\":[7,\"x\",null,{\"block\":\"BLK-A\",\"claims\":[\"scalar\",7," +
            "{\"kind\":\"symbol-class\",\"text\":\"Device\",\"region\":\"c\",\"confidence\":0.9}]}]}");
        Assert.Single(d);
        Assert.Equal("Device", d["BLK-A"].Claims[0].Text);
    }

    [Fact]
    public void ParseGraphicResults_ConfidenceRange_SkipsOutOfBoundsAndMissing()
    {
        var d = RelationVisionGate.ParseGraphicResults(
            "{\"results\":[{\"block\":\"BLK-A\",\"claims\":[" +
            "{\"kind\":\"symbol-class\",\"text\":\"Device\",\"region\":\"c\",\"confidence\":1.01}," +
            "{\"kind\":\"symbol-class\",\"text\":\"Device\",\"region\":\"c\",\"confidence\":-0.01}," +
            "{\"kind\":\"symbol-class\",\"text\":\"Device\",\"region\":\"c\"}," +
            "{\"kind\":\"symbol-class\",\"text\":\"Device\",\"region\":\"c\",\"confidence\":\"high\"}," +
            "{\"kind\":\"symbol-class\",\"text\":\"Device\",\"region\":\"c\",\"confidence\":0.8}]}]}");
        var claims = d["BLK-A"].Claims;
        Assert.Single(claims);
        Assert.Equal(0.8, claims[0].Confidence, 3);
    }

    [Fact]
    public void ParseGraphicClaims_MissingClaimsArray_ReturnsParseError()
    {
        var (claims, err) = VisionReader.ParseGraphicClaims("{\"foo\":1}");
        Assert.Empty(claims);
        Assert.NotNull(err);
        Assert.Contains("claims", err);
    }

    [Fact]
    public void Gate_ConfidenceAt08_AcceptedBoundary()
    {
        var cands = new[] { new VisionBlockCandidate("BLK-X", 1, "I-1", "S0") };
        var claims = new Dictionary<string, ParsedGraphicBlock>
        {
            ["BLK-X"] = new ParsedGraphicBlock(new[]
            {
                new VisionGraphicClaim("symbol-class", "Equipment", "c", 0.8),
                new VisionGraphicClaim("label-attach", "PF-1", "left", 0.8),
            }, null),
        };
        var walked = new List<WalkedEntity>
        {
            WI("I-1", 0, 0, "BLK-X"),
            WT("T-1", 10, 10, "PF-1"),
        };
        var g = RelationVisionGate.Gate(cands, claims, walked);
        Assert.Single(g.ExtraAnnotations);
        Assert.Single(g.LabelHints);
        Assert.Empty(g.Ambiguities);
    }

    [Fact]
    public void Gate_UnknownKind_FailClosed_VisionRejected()
    {
        var cands = new[] { new VisionBlockCandidate("BLK-X", 1, "I-1", "S0") };
        var claims = new Dictionary<string, ParsedGraphicBlock>
        {
            ["BLK-X"] = new ParsedGraphicBlock(new[] { new VisionGraphicClaim("bogus-kind", "x", "c", 0.99) }, null),
        };
        var g = RelationVisionGate.Gate(cands, claims, new List<WalkedEntity> { WI("I-1", 0, 0, "BLK-X") });
        Assert.Empty(g.ExtraAnnotations);
        Assert.Empty(g.LabelHints);
        Assert.Single(g.Ambiguities);
        Assert.Equal("vision-rejected", g.Ambiguities[0].Kind);
    }

    [Fact]
    public void Gate_ParseErrorBlock_ReasonCarriesFailure_NotGenericNoClaims()
    {
        // I-1/M1：带 parseError 的块（读图失败降级产物）→ fail-closed 仍 vision-rejected，
        // 但 Reason 写明失败原因而非笼统「无视觉 claims」。
        var d = RelationVisionGate.ParseGraphicResults(
            "{\"results\":[{\"block\":\"BLK-X\",\"claims\":[],\"parseError\":\"LlmException\"}]}");
        Assert.Equal("LlmException", d["BLK-X"].ParseError);
        var cands = new[] { new VisionBlockCandidate("BLK-X", 1, "I-1", "S0") };
        var g = RelationVisionGate.Gate(cands, d, new List<WalkedEntity> { WI("I-1", 0, 0, "BLK-X") });
        Assert.Empty(g.ExtraAnnotations);
        Assert.Single(g.Ambiguities);
        Assert.Equal("vision-rejected", g.Ambiguities[0].Kind);
        Assert.Contains("视觉输出解析/读图失败", g.Ambiguities[0].Reason);
        Assert.Contains("LlmException", g.Ambiguities[0].Reason);
    }

    [Fact]
    public void FindCandidates_MaxBlocks_Truncates()
    {
        var overlay = new SemanticOverlay();
        var walked = new List<WalkedEntity>
        {
            WI("I-1", 0, 0, "BLK-C"),
            WI("I-2", 100, 0, "BLK-A"),
            WI("I-3", 200, 0, "BLK-B"),
        };
        var cs = RelationVisionGate.FindCandidates(overlay, walked, 2);
        Assert.Equal(2, cs.Count);
        Assert.Equal(new[] { "BLK-A", "BLK-B" }, cs.Select(c => c.BlockName));
    }

    [Fact]
    public void Gate_SymbolClass_EmptyRegion_Rejected_NotInEdges()
    {
        // I8：symbol-class claim Region 空/空白 → 不过信（Region 为空的认读不可定位）→
        // vision-rejected，不建 ExtraAnnotations（不入边），回指 claim 文字。
        var cands = new[] { new VisionBlockCandidate("BLK-X", 1, "I-1", "S0") };
        var claims = new Dictionary<string, ParsedGraphicBlock>
        {
            ["BLK-X"] = new ParsedGraphicBlock(new[]
            {
                new VisionGraphicClaim("symbol-class", "Equipment", "", 0.9),
                new VisionGraphicClaim("symbol-class", "Lighting", "   ", 0.9),
            }, null),
        };
        var g = RelationVisionGate.Gate(cands, claims, new List<WalkedEntity> { WI("I-1", 0, 0, "BLK-X") });
        Assert.Empty(g.ExtraAnnotations);
        Assert.Empty(g.LabelHints);
        Assert.Equal(2, g.Ambiguities.Count);
        Assert.All(g.Ambiguities, a => Assert.Equal("vision-rejected", a.Kind));
        Assert.Contains(g.Ambiguities, a => a.Reason.Contains("Equipment"));
        Assert.Contains(g.Ambiguities, a => a.Reason.Contains("Lighting"));
    }
}
