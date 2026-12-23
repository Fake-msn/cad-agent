using System.Text.Json;
using CadAgent.Cli;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli.Tests;

public class RelateVisionCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("relate-vision-").FullName;

    public void Dispose()
    {
        CommandRouter.VisionGraphicRunnerForTests = null;
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string MakeDxf(out string insertHandle)
    {
        var doc = new ACadSharp.CadDocument();
        // CadDocument 自带默认层 "0"，再 Add 同名层会撞表（RelateExtractCliTests 先例）——取既有默认层。
        var layer = doc.Layers.First(l => l.Name == "0");
        var blk = new ACadSharp.Tables.BlockRecord("BLK-X");
        doc.BlockRecords.Add(blk);
        var ins = new ACadSharp.Entities.Insert(blk) { InsertPoint = (CSMath.XYZ)new CSMath.XY(500, 500), Layer = layer };
        doc.Entities.Add(ins);
        doc.Entities.Add(new ACadSharp.Entities.TextEntity { InsertPoint = (CSMath.XYZ)new CSMath.XY(520, 500), Value = "PF-1", Height = 30, Layer = layer });
        var path = Path.Combine(_dir, "a.dxf");
        using var fs = File.Create(path);
        ACadSharp.IO.DxfWriter.Write(fs, doc);
        insertHandle = "?";
        return path;
    }

    private void SeedProject(string dxf)
    {
        var agent = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(agent);
        // DrawingSession 非 IDisposable（RelateExtractCliTests 同口径，不用 using）。
        var d = DrawingSession.Load(dxf);
        var walked = BlockWalker.Walk(d.Doc, d.Sheets).ToList();
        var ins = walked.First(w => w.Entity is ACadSharp.Entities.Insert);
        var overlay = new SemanticOverlay();
        overlay.RoomCandidates.Add(new RoomCandidate("R1", "变配电室", ins.SheetId,
            new double[] { 0, 0, 1000, 0, 1000, 1000, 0, 1000 }, null, 1.0, 0.9, Provenance.GeometryInference,
            Array.Empty<string>(), RoomCandidateFlags.None, "ph", true, null, null));
        overlay.Storeys.Add(new StoreyRecord(ins.SheetId!, "1F", new[] { 1 }, FloorKind.Upper, "图名", 0.95,
            Provenance.LayerInference, false, false, null, null));
        overlay.Save(Path.Combine(agent, "semantic.json"));
    }

    [Fact]
    public void Extract_Vision_OverTrust_AddsComponent()
    {
        string dxf = MakeDxf(out _);
        SeedProject(dxf);
        CommandRouter.VisionGraphicRunnerForTests = gargs =>
            (0, "{\"results\":[{\"block\":\"BLK-X\",\"claims\":[{\"kind\":\"symbol-class\",\"text\":\"Equipment\",\"region\":\"center\",\"confidence\":0.9}],\"parseError\":null}]}", "");
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "extract", dxf, "--vision", "--confirm-egress", "--project", _dir }, sw, ew);
        Assert.Equal(0, rc);
        using var jd = JsonDocument.Parse(sw.ToString());
        var comps = jd.RootElement.GetProperty("components");
        Assert.Equal(1, comps.GetArrayLength());
        Assert.Equal("Equipment", comps[0].GetProperty("class").GetString());
        Assert.Equal("LlmInference", comps[0].GetProperty("provenance").GetString());
    }

    [Fact]
    public void Extract_Vision_WithoutConfirmEgress_ExitsOne()
    {
        string dxf = MakeDxf(out _);
        SeedProject(dxf);
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "extract", dxf, "--vision", "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("--confirm-egress", ew.ToString());
    }

    /// <summary>I5：relay 非 0（读图进程失败）→ exit 1 + stderr 含「视觉补盲读图失败」+ relations.json 未落盘。</summary>
    [Fact]
    public void Extract_Vision_RelayFailsNonZero_ExitOne_ReadFailureMessage()
    {
        string dxf = MakeDxf(out _);
        SeedProject(dxf);
        CommandRouter.VisionGraphicRunnerForTests = gargs => (1, "", "relay boom");
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "extract", dxf, "--vision", "--confirm-egress", "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("视觉补盲读图失败", ew.ToString());
        Assert.False(File.Exists(Path.Combine(_dir, ".cadagent", "relations", "relations.json")));
    }
}
