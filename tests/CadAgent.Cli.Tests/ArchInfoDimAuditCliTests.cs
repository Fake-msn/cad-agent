using System.Text.Json;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Adapters.Acad;
using CadAgent.Cli;
using CadAgent.Core;
using CadAgent.Core.Cad.DimAudit;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.ArchInfo;
using CadAgent.Data.DimAudit;
using CadAgent.Data.Tests;
using CSMath;

namespace CadAgent.Cli.Tests;

/// <summary>
/// T7 输出契约：`archinfo dimaudit` CLI + `archinfo extract` 的顶层 "dimAudit" 段。
/// 契约键：status/dimensionCount/dimensionSources/anchorTotal/anchorTruncated/anchorAnomalies/
/// chainTotal/chainTruncated/chainAnomalies/warnings（+ WhenWritingNull 省略的 tarchDecode）；
/// 枚举字符串；脱敏（无盘符路径/机器名）；原件只读（SHA + 源目录无新增 sidecar）。
/// </summary>
public class ArchInfoDimAuditCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("dim-audit-cli").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static ExplodeResult IdentityCopyExplode(string workCopy, string explodedPath)
    {
        File.Copy(workCopy, explodedPath, overwrite: true);
        return new ExplodeResult(true, true, Array.Empty<string>(), Array.Empty<string>(), 0.0, null);
    }

    private static LwPolyline Rect(Layer layer, double x0, double y0, double x1, double y1)
    {
        var poly = new LwPolyline { Layer = layer, IsClosed = true };
        poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(x0, y0) });
        poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(x1, y0) });
        poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(x1, y1) });
        poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(x0, y1) });
        return poly;
    }

    /// <summary>
    /// 契约夹具（对齐上游 test 4 几何）：WALL 层两闭合矩形 (0,0)-(75,10000) 与 (75,1155)-(500,1230)
    /// + 竖向线性尺寸 (75,0)→(75,1207.5)（定义点 (-500,1207.5)，轴 (0,1)）——defpoint2 距 y=1230
    /// 水平墙面吸附漂移 +22.5 → AnchorSnapDrift/High。
    /// </summary>
    private static void PopulateContract(CadDocument doc)
    {
        var wall = new Layer("WALL");
        doc.Layers.Add(wall);
        doc.Entities.Add(Rect(wall, 0, 0, 75, 10000));
        doc.Entities.Add(Rect(wall, 75, 1155, 500, 1230));
        doc.Entities.Add(new DimensionLinear
        {
            FirstPoint = new XYZ(75, 0, 0),
            SecondPoint = new XYZ(75, 1207.5, 0),
            DefinitionPoint = new XYZ(-500, 1207.5, 0),
            Rotation = Math.PI / 2,
            TextMiddlePoint = new XYZ(-500, 603.75, 0),
            Text = "",
        });
    }

    private static string WriteContractDwg(string path)
    {
        var tmp = DxfFixture.CreateTempDwg(PopulateContract);
        File.Move(tmp, path, overwrite: true);
        return path;
    }

    private static string MakeDxf()
    {
        return DxfFixture.CreateTempDxf(doc =>
        {
            var wall = new Layer("A-WALL");
            doc.Layers.Add(wall);
            doc.Entities.Add(new Line
            {
                StartPoint = new XYZ(0, 0, 0),
                EndPoint = new XYZ(6000, 0, 0),
                Layer = wall,
            });
        });
    }

    [Fact]
    public void Cli_DimAudit_MissingFile_ExitsOne()
    {
        var sw = new StringWriter(); var ew = new StringWriter();
        var rc = CommandRouter.Run(new[] { "archinfo", "dimaudit", Path.Combine(_dir, "nope.dwg"), "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("不存在", ew.ToString());
    }

    [Fact]
    public void Cli_DimAudit_Contract_KeysEnumStringsSanitized()
    {
        var srcDir = Directory.CreateTempSubdirectory("dim-audit-src").FullName;
        try
        {
            var dwg = WriteContractDwg(Path.Combine(srcDir, "dim.dwg"));
            var bytesBefore = File.ReadAllBytes(dwg);
            var filesBefore = Directory.GetFiles(srcDir).Select(Path.GetFileName).OrderBy(n => n).ToArray();

            CommandRouter.TryExplodeOverrideForTests = IdentityCopyExplode;
            try
            {
                var sw = new StringWriter(); var ew = new StringWriter();
                var rc = CommandRouter.Run(new[] { "archinfo", "dimaudit", dwg, "--project", _dir }, sw, ew);
                Assert.Equal(0, rc);

                var json = sw.ToString();
                using var doc = JsonDocument.Parse(json);
                var root = doc.RootElement;

                Assert.Equal("ok", root.GetProperty("status").GetString());
                Assert.Equal(1, root.GetProperty("dimensionCount").GetInt32());
                var sources = root.GetProperty("dimensionSources");
                Assert.Equal(1, sources.GetProperty("ordinary").GetInt32());
                Assert.Equal(
                    new[] { "ordinary", "tarchDimension2", "deduped", "skippedNonLinear", "skippedAnnotationText" },
                    sources.EnumerateObject().Select(p => p.Name).ToArray());

                var anomalies = root.GetProperty("anchorAnomalies").EnumerateArray().ToList();
                Assert.NotEmpty(anomalies);
                Assert.Equal("AnchorSnapDrift", anomalies[0].GetProperty("kind").GetString());
                Assert.Equal("High", anomalies[0].GetProperty("severity").GetString());
                Assert.Equal("defpoint2", anomalies[0].GetProperty("anchorWhich").GetString());
                var anchorPoint = anomalies[0].GetProperty("anchorPoint");
                Assert.True(anchorPoint.TryGetProperty("x", out _));
                Assert.True(anchorPoint.TryGetProperty("y", out _));

                Assert.True(root.GetProperty("anchorTotal").GetInt32() >= 1);
                Assert.False(root.GetProperty("anchorTruncated").GetBoolean());
                Assert.Equal(JsonValueKind.Number, root.GetProperty("chainTotal").ValueKind);
                Assert.Equal(JsonValueKind.Array, root.GetProperty("warnings").ValueKind);
                // WhenWritingNull：tarchDecode=null 省略；无 dimensionRun 等臆造键
                Assert.False(root.TryGetProperty("tarchDecode", out _));
                Assert.False(root.TryGetProperty("dimensionRun", out _));

                Assert.DoesNotMatch(@"[A-Za-z]:[\\/]", json);
                Assert.DoesNotContain(Environment.MachineName, json, StringComparison.OrdinalIgnoreCase);

                // 原件只读：字节不变 + 源目录无新增 sidecar
                Assert.Equal(bytesBefore, File.ReadAllBytes(dwg));
                Assert.Equal(filesBefore, Directory.GetFiles(srcDir).Select(Path.GetFileName).OrderBy(n => n).ToArray());
            }
            finally { CommandRouter.TryExplodeOverrideForTests = null; }
        }
        finally { Directory.Delete(srcDir, recursive: true); }
    }

    [Fact]
    public void Cli_DimAudit_InvalidBbox_ExitsOne()
    {
        var path = MakeDxf();
        try
        {
            var sw = new StringWriter(); var ew = new StringWriter();
            var rc = CommandRouter.Run(new[] { "archinfo", "dimaudit", path, "--project", _dir, "--bbox", "1,2" }, sw, ew);
            Assert.Equal(1, rc);
            Assert.Contains("--bbox", ew.ToString());
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Cli_DimAudit_BboxOutside_EmptyGeometryGraceful()
    {
        var srcDir = Directory.CreateTempSubdirectory("dim-audit-src").FullName;
        try
        {
            var dwg = WriteContractDwg(Path.Combine(srcDir, "dim.dwg"));
            CommandRouter.TryExplodeOverrideForTests = IdentityCopyExplode;
            try
            {
                var sw = new StringWriter(); var ew = new StringWriter();
                var rc = CommandRouter.Run(
                    new[] { "archinfo", "dimaudit", dwg, "--project", _dir, "--bbox", "999999,999999,1000000,1000000" }, sw, ew);
                Assert.Equal(0, rc);

                using var doc = JsonDocument.Parse(sw.ToString());
                var root = doc.RootElement;
                Assert.Equal("ok", root.GetProperty("status").GetString());
                // PF-2：dimensionCount 为 bbox 前（dedupe 后）计数；审计集合被 bbox 清空 → 零异常
                Assert.Equal(1, root.GetProperty("dimensionCount").GetInt32());
                Assert.Equal(0, root.GetProperty("anchorTotal").GetInt32());
                Assert.Equal(0, root.GetProperty("chainTotal").GetInt32());
                Assert.Empty(root.GetProperty("anchorAnomalies").EnumerateArray());
            }
            finally { CommandRouter.TryExplodeOverrideForTests = null; }
        }
        finally { Directory.Delete(srcDir, recursive: true); }
    }

    [Fact]
    public void Cli_DimAudit_BboxIncludesDim_AndReversedCornersEquivalent()
    {
        var srcDir = Directory.CreateTempSubdirectory("dim-audit-src").FullName;
        CommandRouter.TryExplodeOverrideForTests = IdentityCopyExplode;
        try
        {
            var dwg = WriteContractDwg(Path.Combine(srcDir, "dim.dwg"));

            static (int Rc, int DimCount, int AnchorTotal, string Kind, string Which, string Severity) RunBbox(
                string dwgPath, string projectDir, string bbox)
            {
                var sw = new StringWriter(); var ew = new StringWriter();
                var rc = CommandRouter.Run(
                    new[] { "archinfo", "dimaudit", dwgPath, "--project", projectDir, "--bbox", bbox }, sw, ew);
                Assert.Equal(0, rc);
                using var doc = JsonDocument.Parse(sw.ToString());
                var root = doc.RootElement;
                var anomalies = root.GetProperty("anchorAnomalies").EnumerateArray().ToList();
                Assert.NotEmpty(anomalies);
                return (rc,
                    root.GetProperty("dimensionCount").GetInt32(),
                    root.GetProperty("anchorTotal").GetInt32(),
                    anomalies[0].GetProperty("kind").GetString()!,
                    anomalies[0].GetProperty("anchorWhich").GetString()!,
                    anomalies[0].GetProperty("severity").GetString()!);
            }

            // 包含路径：--bbox 覆盖尺寸几何（defpoint1 (75,0)、defpoint2 (75,1207.5)、定义点 (-500,1207.5)）
            // → DimGeomBbox 相交过滤保留该尺寸 → 锚点审计照常出 defpoint2 漂移。
            var normal = RunBbox(dwg, _dir, "-600,0,100,1300");
            Assert.Equal(1, normal.DimCount);
            Assert.True(normal.AnchorTotal >= 1);
            Assert.Equal("AnchorSnapDrift", normal.Kind);
            Assert.Equal("defpoint2", normal.Which);
            Assert.Equal("High", normal.Severity);

            // 反向角点（x1>x2、y1>y2）→ 逐轴 min/max 归一 → 审计语义与正序角点一致。
            var reversed = RunBbox(dwg, _dir, "100,1300,-600,0");
            Assert.Equal(1, reversed.DimCount);
            Assert.True(reversed.AnchorTotal >= 1);
            Assert.Equal("AnchorSnapDrift", reversed.Kind);
            Assert.Equal("defpoint2", reversed.Which);
            Assert.Equal("High", reversed.Severity);
            Assert.Equal(normal, reversed);
        }
        finally
        {
            CommandRouter.TryExplodeOverrideForTests = null;
            Directory.Delete(srcDir, recursive: true);
        }
    }

    [Fact]
    public void Cli_DimAudit_DxfSource_TarchDecodeUnavailable()
    {
        // PF-1：DXF 源不得走恒等复制炸开（DXF 字节落到 .exploded.dwg 会被 DWG reader 拒）——
        // 用失败覆盖显式走降级路径。
        var path = MakeDxf();
        CommandRouter.TryExplodeOverrideForTests = (_, _) => new ExplodeResult(
            false, false, Array.Empty<string>(), Array.Empty<string>(), 0.0, "unavailable");
        try
        {
            var sw = new StringWriter(); var ew = new StringWriter();
            var rc = CommandRouter.Run(new[] { "archinfo", "dimaudit", path, "--project", _dir }, sw, ew);
            Assert.Equal(0, rc);

            using var doc = JsonDocument.Parse(sw.ToString());
            var root = doc.RootElement;
            Assert.Equal("degraded", root.GetProperty("status").GetString());
            Assert.Equal("unavailable", root.GetProperty("tarchDecode").GetString());
            Assert.Equal(0, root.GetProperty("anchorTotal").GetInt32());
            Assert.Empty(root.GetProperty("anchorAnomalies").EnumerateArray());
            Assert.Equal(0, root.GetProperty("dimensionSources").GetProperty("tarchDimension2").GetInt32());
            var warnings = root.GetProperty("warnings").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.Contains(warnings, w => w!.Contains("锚点审计已跳过"));
            Assert.Contains(warnings, w => w!.Contains("炸开未完成（unavailable）"));
        }
        finally
        {
            CommandRouter.TryExplodeOverrideForTests = null;
            File.Delete(path);
        }
    }

    [Fact]
    public void Cli_DimAudit_ExplodeFailure_DegradedWithEvidence()
    {
        var srcDir = Directory.CreateTempSubdirectory("dim-audit-src").FullName;
        CommandRouter.TryExplodeOverrideForTests = (_, _) => new ExplodeResult(
            true, false, Array.Empty<string>(), new[] { "title=AutoCAD" }, 0.0, "unknown-dialog");
        try
        {
            var dwg = WriteContractDwg(Path.Combine(srcDir, "dim.dwg"));
            var sw = new StringWriter(); var ew = new StringWriter();
            var rc = CommandRouter.Run(new[] { "archinfo", "dimaudit", dwg, "--project", _dir }, sw, ew);
            Assert.Equal(0, rc);

            using var doc = JsonDocument.Parse(sw.ToString());
            var root = doc.RootElement;
            Assert.Equal("degraded", root.GetProperty("status").GetString());
            Assert.Equal(0, root.GetProperty("anchorTotal").GetInt32());
            Assert.Empty(root.GetProperty("anchorAnomalies").EnumerateArray());
            Assert.Equal(JsonValueKind.Number, root.GetProperty("chainTotal").ValueKind);
            var warnings = root.GetProperty("warnings").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.Contains(warnings, w => w!.Contains("title=AutoCAD"));
            Assert.Contains(warnings, w => w!.Contains("锚点审计已跳过"));
            Assert.Contains(warnings, w => w!.Contains("炸开未完成（unknown-dialog）"));
        }
        finally
        {
            CommandRouter.TryExplodeOverrideForTests = null;
            Directory.Delete(srcDir, recursive: true);
        }
    }

    [Fact]
    public void Extract_OutputIncludesDimAuditSection_ExistingKeysByteIdentical()
    {
        // (a) 纯单测：3 参重载仅在末尾追加 "dimAudit"，既有键/键序/值字节不变
        var facts = new ArchFacts(
            Array.Empty<StoreyRecord>(), Array.Empty<FloorEvidence>(), Array.Empty<ElevationFact>(),
            Array.Empty<StoreyHeightFact>(), Array.Empty<RoomDetailFact>(), Array.Empty<AxisFact>(),
            Array.Empty<EnvelopeFact>(), Array.Empty<LegendDefFact>(), Array.Empty<LegendInstanceFact>(),
            Array.Empty<string>(), Array.Empty<string>(),
            new ArchResiduals(205, 0, Array.Empty<ArchResidualClass>()),
            ArchCoverage.Degraded, new[] { "警告样例" });
        var tarch = Array.Empty<TarchDecodedRecord>();
        var dimView = new DimAuditView(
            Status: "ok",
            DimensionCount: 0,
            DimensionSources: new DimSourceCounters(0, 0, 0, 0, 0),
            AnchorTotal: 0,
            AnchorTruncated: false,
            AnchorAnomalies: Array.Empty<DimAnchorAnomaly>(),
            ChainTotal: 0,
            ChainTruncated: false,
            ChainAnomalies: Array.Empty<DimChainAnomaly>(),
            Warnings: Array.Empty<string>(),
            TarchDecode: null);

        string withTarch = ArchInfoJson.Serialize(facts, tarch);
        string withDim = ArchInfoJson.Serialize(facts, tarch, dimView);
        using (var d1 = JsonDocument.Parse(withTarch))
        using (var d2 = JsonDocument.Parse(withDim))
        {
            var names1 = d1.RootElement.EnumerateObject().Select(p => p.Name).ToArray();
            var names2 = d2.RootElement.EnumerateObject().Select(p => p.Name).ToArray();
            Assert.Equal(names1, names2.Take(names1.Length).ToArray());
            Assert.Equal(new[] { "dimAudit" }, names2.Skip(names1.Length).ToArray());
            foreach (var p in d1.RootElement.EnumerateObject())
                Assert.Equal(p.Value.GetRawText(), d2.RootElement.GetProperty(p.Name).GetRawText());
        }
        Assert.Equal(ArchInfoJson.Serialize(facts), ArchInfoJson.Serialize(facts, null, null));

        // (b) CLI：extract stdout 与 arch-info.json 同带 dimAudit 段，既有顶层键仍在
        var srcDir = Directory.CreateTempSubdirectory("dim-audit-src").FullName;
        CommandRouter.TryExplodeOverrideForTests = IdentityCopyExplode;
        try
        {
            var dwg = WriteContractDwg(Path.Combine(srcDir, "dim.dwg"));
            var sw = new StringWriter(); var ew = new StringWriter();
            var rc = CommandRouter.Run(new[] { "archinfo", "extract", dwg, "--project", _dir }, sw, ew);
            Assert.Equal(0, rc);

            var stdoutJson = sw.ToString();
            using var doc = JsonDocument.Parse(stdoutJson);
            var root = doc.RootElement;
            Assert.True(root.TryGetProperty("tarch", out _));
            Assert.True(root.TryGetProperty("coverage", out _));
            Assert.True(root.TryGetProperty("rooms", out _));
            Assert.True(root.TryGetProperty("warnings", out _));
            var dimAudit = root.GetProperty("dimAudit");
            Assert.Equal(1, dimAudit.GetProperty("dimensionCount").GetInt32());
            Assert.True(dimAudit.TryGetProperty("dimensionSources", out _));
            Assert.True(dimAudit.TryGetProperty("anchorAnomalies", out _));
            Assert.True(dimAudit.TryGetProperty("warnings", out _));
            Assert.Equal("ok", dimAudit.GetProperty("status").GetString());

            var reportPath = Path.Combine(_dir, ".cadagent", "archinfo", "arch-info.json");
            using var report = JsonDocument.Parse(File.ReadAllText(reportPath));
            Assert.Equal(1, report.RootElement.GetProperty("dimAudit").GetProperty("dimensionCount").GetInt32());

            Assert.DoesNotMatch(@"[A-Za-z]:[\\/]", stdoutJson);
            Assert.DoesNotContain(Environment.MachineName, stdoutJson, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            CommandRouter.TryExplodeOverrideForTests = null;
            Directory.Delete(srcDir, recursive: true);
        }
    }
}
