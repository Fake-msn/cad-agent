using System.Text.Json;
using CadAgent.Cli;
using CadAgent.Core;
using CadAgent.Core.Audit;
using CadAgent.Data;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli.Tests;

public class RelateExtractCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("relate-extract-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string MakeDxf()
    {
        var doc = new ACadSharp.CadDocument();
        // CadDocument 自带默认层 "0"，再 Add 同名层会撞表（ACadSharp 表按名字典）——取既有默认层（LineHandlers 先例）。
        var layer = doc.Layers.First(l => l.Name == "0");
        doc.Entities.Add(new ACadSharp.Entities.Circle { Center = (CSMath.XYZ)new CSMath.XY(100, 100), Radius = 50, Layer = layer });
        doc.Entities.Add(new ACadSharp.Entities.TextEntity { InsertPoint = (CSMath.XYZ)new CSMath.XY(120, 100), Value = "AL1", Height = 30, Layer = layer });
        var path = Path.Combine(_dir, "a.dxf");
        using var fs = File.Create(path);
        ACadSharp.IO.DxfWriter.Write(fs, doc);
        return path;
    }

    private void SeedProject(string dxf)
    {
        var agent = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(agent);
        var d = DrawingSession.Load(dxf);
        var walked = BlockWalker.Walk(d.Doc, d.Sheets).ToList();
        var comp = walked.First(w => w.Entity is ACadSharp.Entities.Circle);
        var overlay = new SemanticOverlay();
        overlay.Annotations.Add(new SemanticAnnotation(comp.HandlePath, SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", comp.SheetId));
        overlay.RoomCandidates.Add(new RoomCandidate("R1", "变配电室", comp.SheetId,
            new double[] { 0, 0, 1000, 0, 1000, 1000, 0, 1000 }, null, 1.0, 0.9, Provenance.GeometryInference,
            Array.Empty<string>(), RoomCandidateFlags.None, "ph", true, null, null));
        overlay.Storeys.Add(new StoreyRecord(comp.SheetId!, "1F", new[] { 1 }, FloorKind.Upper, "图名", 0.95,
            Provenance.LayerInference, false, false, null, null));
        overlay.Save(Path.Combine(agent, "semantic.json"));
    }

    [Fact]
    public void Extract_WritesRelations_Report_Audit_NoAbsolutePaths()
    {
        string dxf = MakeDxf();
        SeedProject(dxf);
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "extract", dxf, "--project", _dir }, sw, ew);
        Assert.Equal(0, rc);
        using var jd = JsonDocument.Parse(sw.ToString());
        Assert.Equal(1, jd.RootElement.GetProperty("components").GetArrayLength());
        Assert.Equal("lighting", jd.RootElement.GetProperty("systemEdges")[0].GetProperty("system").GetString());
        Assert.True(File.Exists(Path.Combine(_dir, ".cadagent", "relations", "relations.json")));
        Assert.True(File.Exists(Path.Combine(_dir, ".cadagent", "relations", "relations-report.md")));
        Assert.DoesNotMatch(@"[A-Za-z]:[\\/]", sw.ToString());
        var audit = new SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db")).ReadAll();
        Assert.Contains(audit, r => r.Entry.Kind == "relate-extract");
    }

    [Fact]
    public void Extract_MissingSemantic_Exit1WithGuidance()
    {
        string dxf = MakeDxf();
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "extract", dxf, "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("semantic.json", ew.ToString());
        Assert.Empty(sw.ToString());
    }

    /// <summary>守卫前置夹具：semantic.json 存在但 RoomCandidates/Storeys 按开关裁剪（spec §7 错误契约）。</summary>
    private void SeedGuards(bool withRooms, bool withStoreys)
    {
        var agent = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(agent);
        var overlay = new SemanticOverlay();
        if (withRooms)
            overlay.RoomCandidates.Add(new RoomCandidate("R1", "变配电室", "S0",
                new double[] { 0, 0, 1000, 0, 1000, 1000, 0, 1000 }, null, 1.0, 0.9, Provenance.GeometryInference,
                Array.Empty<string>(), RoomCandidateFlags.None, "ph", true, null, null));
        if (withStoreys)
            overlay.Storeys.Add(new StoreyRecord("S0", "1F", new[] { 1 }, FloorKind.Upper, "图名", 0.95,
                Provenance.LayerInference, false, false, null, null));
        overlay.Save(Path.Combine(agent, "semantic.json"));
    }

    /// <summary>C2 错误契约①：semantic 存在但 RoomCandidates 空 → exit 1 + stderr 指引 semantic rooms + 未落盘。</summary>
    [Fact]
    public void Extract_RoomCandidatesEmpty_Exit1_GuidanceSemanticRooms_NoRelationsFile()
    {
        string dxf = MakeDxf();
        SeedGuards(withRooms: false, withStoreys: true);
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "extract", dxf, "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("semantic rooms", ew.ToString());
        Assert.False(File.Exists(Path.Combine(_dir, ".cadagent", "relations", "relations.json")));
    }

    /// <summary>C2 错误契约②：Storeys 空（RoomCandidates 在）→ exit 1 + stderr 指引 semantic storeys + 未落盘。</summary>
    [Fact]
    public void Extract_StoreysEmpty_Exit1_GuidanceSemanticStoreys_NoRelationsFile()
    {
        string dxf = MakeDxf();
        SeedGuards(withRooms: true, withStoreys: false);
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "extract", dxf, "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("semantic storeys", ew.ToString());
        Assert.False(File.Exists(Path.Combine(_dir, ".cadagent", "relations", "relations.json")));
    }

    [Fact]
    public void Extract_SourceMutatedMidRun_Exit1NoRelations()
    {
        string dxf = MakeDxf();
        SeedProject(dxf);
        var sw = new StringWriter(); var ew = new StringWriter();
        CommandRouter.RelateExtractProbeForTests = () => File.AppendAllText(dxf, "\nGARBAGE");
        int rc;
        try
        {
            rc = CommandRouter.Run(new[] { "relate", "extract", dxf, "--project", _dir }, sw, ew);
        }
        finally { CommandRouter.RelateExtractProbeForTests = null; }
        Assert.Equal(1, rc);
        Assert.Contains("原件 SHA 变化", ew.ToString());
        Assert.False(File.Exists(Path.Combine(_dir, ".cadagent", "relations", "relations.json")));
    }

    [Fact]
    public void Extract_MissingDrawingAndSemantic_GuardOrderReportsDrawingFirst()
    {
        string missing = Path.Combine(_dir, "no-such.dxf");
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "extract", missing, "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("图纸不存在", ew.ToString());
        Assert.DoesNotContain("semantic.json", ew.ToString());
    }

    [Fact]
    public void Extract_Usage_Exit1()
    {
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "extract" }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("用法", ew.ToString());
    }
}
