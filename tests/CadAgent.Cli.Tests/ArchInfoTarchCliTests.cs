using System.Text.Json;
using CadAgent.Cli;
using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.ArchInfo;
using CadAgent.Data.Tarch;
using CadAgent.Data.Tests.Tarch;

namespace CadAgent.Cli.Tests;

public class ArchInfoTarchCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("tarch-cli").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    /// <summary>合成 .dxf（同 ArchInfoCliTests.MakeDxf 形态）：extract --no-explode 走离线段。</summary>
    private static string MakeDxf()
    {
        var doc = new ACadSharp.CadDocument();
        var wall = new ACadSharp.Tables.Layer("A-WALL");
        var space = new ACadSharp.Tables.Layer("A-SPACE");
        var area = new ACadSharp.Tables.Layer("面积计算");
        doc.Layers.Add(wall); doc.Layers.Add(space); doc.Layers.Add(area);
        doc.Entities.Add(new ACadSharp.Entities.Line
        {
            StartPoint = (CSMath.XYZ)new CSMath.XY(0, 0),
            EndPoint = (CSMath.XYZ)new CSMath.XY(6000, 0),
            Layer = wall,
        });
        doc.Entities.Add(new ACadSharp.Entities.TextEntity
        {
            InsertPoint = (CSMath.XYZ)new CSMath.XY(1000, 1000), Value = "变配电室", Height = 300, Layer = space,
        });
        doc.Entities.Add(new ACadSharp.Entities.TextEntity
        {
            InsertPoint = (CSMath.XYZ)new CSMath.XY(1600, 1000), Value = "12.50", Height = 300, Layer = area,
        });
        var path = Path.Combine(Path.GetTempPath(), $"tarch-cli-{Guid.NewGuid():N}.dxf");
        using var fs = File.Create(path);
        ACadSharp.IO.DxfWriter.Write(fs, doc);
        return path;
    }

    [Fact]
    public void Cli_Tarch_MissingFile_ExitsOne()
    {
        var sw = new StringWriter(); var ew = new StringWriter();
        var rc = CommandRouter.Run(new[] { "archinfo", "tarch", Path.Combine(_dir, "nope.dwg"), "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("不存在", ew.ToString());
    }

    [SkippableFact]
    public void Cli_Tarch_Specimen_OutputsCount()
    {
        var path = TarchSpecimens.ElecTdbe01();
        Skip.If(path is null, "elec-tdbe-01.dwg 标本不在场");
        var sw = new StringWriter(); var ew = new StringWriter();
        var rc = CommandRouter.Run(new[] { "archinfo", "tarch", path!, "--project", _dir }, sw, ew);
        Assert.Equal(0, rc);
        using var doc = JsonDocument.Parse(sw.ToString());
        Assert.Equal(205, doc.RootElement.GetProperty("count").GetInt32());
        Assert.Equal(205, doc.RootElement.GetProperty("records").GetArrayLength());
    }

    [Fact]
    public void Cli_Tarch_DxfSource_ReportsUnavailable_WithoutFakeRecords()
    {
        var path = MakeDxf();
        try
        {
            var sw = new StringWriter(); var ew = new StringWriter();
            var rc = CommandRouter.Run(new[] { "archinfo", "tarch", path, "--project", _dir }, sw, ew);
            Assert.Equal(0, rc);
            using var doc = JsonDocument.Parse(sw.ToString());
            Assert.Equal(0, doc.RootElement.GetProperty("count").GetInt32());
            Assert.Empty(doc.RootElement.GetProperty("records").EnumerateArray());
            Assert.Equal("unavailable", doc.RootElement.GetProperty("tarchDecode").GetString());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Cli_Extract_OutputIncludesTarchSection()
    {
        var path = MakeDxf();
        try
        {
            var sw = new StringWriter(); var ew = new StringWriter();
            var rc = CommandRouter.Run(new[] { "archinfo", "extract", path, "--project", _dir, "--no-explode" }, sw, ew);
            Assert.Equal(0, rc);
            using var doc = JsonDocument.Parse(sw.ToString());
            var tarch = doc.RootElement.GetProperty("tarch");
            Assert.Equal(0, tarch.GetProperty("count").GetInt32());
            Assert.Empty(tarch.GetProperty("records").EnumerateArray());
            // 既有键仍可解析（不因 tarch 段重排/丢失）
            Assert.Equal("Degraded", doc.RootElement.GetProperty("coverage").GetString());
            Assert.True(doc.RootElement.GetProperty("rooms").GetArrayLength() >= 1);
            Assert.True(doc.RootElement.TryGetProperty("warnings", out _));   // 既有键仍在

            // 报告文件同段
            using var report = JsonDocument.Parse(
                File.ReadAllText(Path.Combine(_dir, ".cadagent", "archinfo", "arch-info.json")));
            Assert.Equal(0, report.RootElement.GetProperty("tarch").GetProperty("count").GetInt32());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Serialize_WithTarch_ExistingKeysByteIdentical()
    {
        // 契约：ArchInfoJson.Serialize(facts, tarch) 不改任何既有键/键序/值字节（R1 收口面）。
        var facts = new ArchFacts(
            Array.Empty<StoreyRecord>(), Array.Empty<FloorEvidence>(), Array.Empty<ElevationFact>(),
            Array.Empty<StoreyHeightFact>(), Array.Empty<RoomDetailFact>(), Array.Empty<AxisFact>(),
            Array.Empty<EnvelopeFact>(), Array.Empty<LegendDefFact>(), Array.Empty<LegendInstanceFact>(),
            Array.Empty<string>(), Array.Empty<string>(),
            new ArchResiduals(205, 0, Array.Empty<ArchResidualClass>()),
            ArchCoverage.Degraded, new[] { "警告样例" });

        string without = ArchInfoJson.Serialize(facts);
        string with = ArchInfoJson.Serialize(facts, Array.Empty<CadAgent.Core.Cad.Tarch.TarchDecodedRecord>());

        using var w1 = JsonDocument.Parse(without);
        using var w2 = JsonDocument.Parse(with);
        var names1 = w1.RootElement.EnumerateObject().Select(p => p.Name).ToArray();
        var names2 = w2.RootElement.EnumerateObject().Select(p => p.Name).ToArray();
        Assert.Equal(names1, names2.Take(names1.Length).ToArray());   // 既有键序不变
        Assert.Equal(new[] { "tarch" }, names2.Skip(names1.Length).ToArray());   // 仅追加 tarch
        foreach (var p in w1.RootElement.EnumerateObject())
            Assert.Equal(p.Value.GetRawText(), w2.RootElement.GetProperty(p.Name).GetRawText());
    }

    [Fact]
    public void Cli_Extract_PreseededSidecar_ShortCircuitsRedecode()
    {
        // 侧车链非空回路：预置 <project>/.cadagent/tarch-decoded.json（SourcePath+Hash 对准
        // workCopy）后跑 extract --no-explode——侧车优先短路重解码，输出 tarch 段恰为预置的
        // N 条异柄记录（异柄 FEEDFACE* 不可能来自合成 DXF；若回路失效重解码，DXF 源 → 空段）。
        var path = MakeDxf();
        try
        {
            var outDir = Path.Combine(_dir, ".cadagent", "archinfo");
            Directory.CreateDirectory(outDir);
            var workCopy = Path.Combine(outDir,
                Path.GetFileNameWithoutExtension(path) + ".work" + Path.GetExtension(path));
            File.Copy(path, workCopy, overwrite: true);
            TarchDecodedRecord[] records =
            {
                new("FEEDFACE1", "TCH_SPACE", TarchEntityKind.Space, null, "侧车标注1",
                    new[] { "文本1" }, new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(), "stream", 11, Array.Empty<string>()),
                new("FEEDFACE2", "TCH_WALL", TarchEntityKind.Wall, "A-WALL", null,
                    Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(), "inline", 22, Array.Empty<string>()),
                new("FEEDFACE3", "TCH_ELEVATION", TarchEntityKind.Elevation, null, "±0.000",
                    new[] { "±0.000" }, new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(), "none", 33, new[] { "样例告警" }),
            };
            Assert.True(TarchDecodeStore.Save(_dir, workCopy, records));

            var sw = new StringWriter(); var ew = new StringWriter();
            var rc = CommandRouter.Run(new[] { "archinfo", "extract", path, "--project", _dir, "--no-explode" }, sw, ew);
            Assert.Equal(0, rc);
            using var doc = JsonDocument.Parse(sw.ToString());
            var tarch = doc.RootElement.GetProperty("tarch");
            Assert.Equal(3, tarch.GetProperty("count").GetInt32());
            var recs = tarch.GetProperty("records").EnumerateArray().ToList();
            Assert.Equal(new[] { "FEEDFACE1", "FEEDFACE2", "FEEDFACE3" },
                recs.Select(r => r.GetProperty("handle").GetString()).ToArray());
            Assert.Equal("侧车标注1", recs[0].GetProperty("label").GetString());
            Assert.Equal("Space", recs[0].GetProperty("kind").GetString());
            Assert.Equal("Wall", recs[1].GetProperty("kind").GetString());
            Assert.Equal("A-WALL", recs[1].GetProperty("layer").GetString());
            Assert.Equal("样例告警", recs[2].GetProperty("warnings").EnumerateArray().Single().GetString());
        }
        finally { File.Delete(path); }
    }
}
