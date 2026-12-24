using System.Text.Json;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Adapters.Acad;
using CadAgent.Cli;
using CadAgent.Core;
using CadAgent.Core.Cad.DimAudit;
using CadAgent.Core.Cad.Scene;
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

    /// <summary>竖向线性尺寸（Rotation=π/2，定义点 (dimLineX, y1)，文本中点取尺寸线中点）。</summary>
    private static DimensionLinear VLinear(Layer layer, double y0, double y1, double dimLineX) => new()
    {
        Layer = layer,
        FirstPoint = new XYZ(0, y0, 0),
        SecondPoint = new XYZ(0, y1, 0),
        DefinitionPoint = new XYZ(dimLineX, y1, 0),
        Rotation = Math.PI / 2,
        TextMiddlePoint = new XYZ(dimLineX, 0.5 * (y0 + y1), 0),
        Text = "",
    };

    /// <summary>
    /// 缺口链夹具（对齐上游 test 5 子图 1 的竖向尺寸）：总尺寸 0..10000 + 子链 0..4000 / 4000..9000
    /// → 端缺口 1000（ChainGap/High，EndGap spanCad=1000）。
    /// </summary>
    private static void PopulateGapChain(CadDocument doc)
    {
        var layer = new Layer("DIM");
        doc.Layers.Add(layer);
        doc.Entities.Add(VLinear(layer, 0, 10000, -800));
        doc.Entities.Add(VLinear(layer, 0, 4000, -400));
        doc.Entities.Add(VLinear(layer, 4000, 9000, -400));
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

    // ISTQB 加固 I2：PF-2 尺寸几何 bbox 过滤判别测——bbox 内含墙面几何（has_any_geom 仍真：大墙
    // 矩形与 (75,1155)-(500,1230) 均在 expandedBbox 内）但完全不含尺寸几何包围盒
    // (-500..75, 0..1207.5)（x 75 < 100）→ 该尺寸被剔出审计集。若无过滤，defpoint2 (75,1207.5)
    // 距 y=1230 墙面 22.5 漂移会产 AnchorSnapDrift（anchorTotal≥1）→ 本测可判别删过滤的变异。
    [Fact]
    public void Cli_DimAudit_BboxExcludingDim_FilteredOutOfAudit()
    {
        var srcDir = Directory.CreateTempSubdirectory("dim-audit-src").FullName;
        CommandRouter.TryExplodeOverrideForTests = IdentityCopyExplode;
        try
        {
            var dwg = WriteContractDwg(Path.Combine(srcDir, "dim.dwg"));
            var sw = new StringWriter(); var ew = new StringWriter();
            var rc = CommandRouter.Run(
                new[] { "archinfo", "dimaudit", dwg, "--project", _dir, "--bbox", "100,1155,500,1230" }, sw, ew);
            Assert.Equal(0, rc);

            using var doc = JsonDocument.Parse(sw.ToString());
            var root = doc.RootElement;
            Assert.Equal("ok", root.GetProperty("status").GetString());
            // PF-2：dimensionCount 为 bbox 前（去重后）计数
            Assert.Equal(1, root.GetProperty("dimensionCount").GetInt32());
            Assert.Equal(0, root.GetProperty("anchorTotal").GetInt32());
            Assert.Equal(0, root.GetProperty("chainTotal").GetInt32());
            Assert.Empty(root.GetProperty("anchorAnomalies").EnumerateArray());
            Assert.Empty(root.GetProperty("chainAnomalies").EnumerateArray());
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

    // ISTQB 加固 I3：degraded 分支链式闭合审计仍执行且出值（此前仅类型断言）——炸开失败 →
    // 锚点审计跳过（anchorTotal=0），但缺口链仍产 ChainGap/High + EndGap 区间（spanCad=1000）；
    // 同时覆盖 chainAnomalies/intervals 的 JSON 运行时形态。
    [Fact]
    public void Cli_DimAudit_Degraded_ChainAuditStillRuns()
    {
        var dwg = DxfFixture.CreateTempDwg(PopulateGapChain);
        CommandRouter.TryExplodeOverrideForTests = (_, _) => new ExplodeResult(
            false, false, Array.Empty<string>(), Array.Empty<string>(), 0.0, "unavailable");
        try
        {
            var sw = new StringWriter(); var ew = new StringWriter();
            var rc = CommandRouter.Run(new[] { "archinfo", "dimaudit", dwg, "--project", _dir }, sw, ew);
            Assert.Equal(0, rc);

            using var doc = JsonDocument.Parse(sw.ToString());
            var root = doc.RootElement;
            Assert.Equal("degraded", root.GetProperty("status").GetString());
            Assert.Equal(0, root.GetProperty("anchorTotal").GetInt32());
            Assert.False(root.GetProperty("anchorTruncated").GetBoolean());
            Assert.Empty(root.GetProperty("anchorAnomalies").EnumerateArray());

            Assert.Equal(1, root.GetProperty("chainTotal").GetInt32());
            Assert.False(root.GetProperty("chainTruncated").GetBoolean());
            var ca = Assert.Single(root.GetProperty("chainAnomalies").EnumerateArray().ToList());
            Assert.Equal("ChainGap", ca.GetProperty("kind").GetString());
            Assert.Equal("High", ca.GetProperty("severity").GetString());
            Assert.Equal(JsonValueKind.Array, ca.GetProperty("intervals").ValueKind);
            var iv = Assert.Single(ca.GetProperty("intervals").EnumerateArray().ToList());
            Assert.Equal("EndGap", iv.GetProperty("kind").GetString());
            Assert.Equal(1000.0, iv.GetProperty("spanCad").GetDouble());

            var warnings = root.GetProperty("warnings").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.Contains(warnings, w => w!.Contains("锚点审计已跳过"));
        }
        finally
        {
            CommandRouter.TryExplodeOverrideForTests = null;
            File.Delete(dwg);
        }
    }

    // ---------- ISTQB 加固 I4：DimAuditJson 契约（键序 / 枚举字符串 / WhenWritingNull） ----------

    private static string[] KeyNames(JsonElement obj) => obj.EnumerateObject().Select(p => p.Name).ToArray();

    [Fact]
    public void DimAuditJson_Contract_ChainAndAnchorKeyOrder_EnumStrings_NullOmission()
    {
        var chainFull = new DimChainAnomaly(
            TotalHandle: "T1", TotalLayer: "DIM", X: 100.5, Y: 200.25, TotalShown: "10000",
            TotalMeasuredCad: 10000.0, TotalParsed: 5000.0, SubHandles: new[] { "S1", "S2" },
            SubShown: new[] { "4000", "5000" }, SubSumMeasuredCad: 9000.0, SubSumParsed: 5000.0,
            GeometricDiffCad: 1000.0, DisplayedDiff: 1.5, AxisDeg: 90.0,
            Intervals: new[]
            {
                new DimChainInterval(DimChainIntervalKind.InternalGap, new Vec2(1.25, -3.5), new Vec2(7.5, 9.0), 500.0),
            },
            Kind: DimChainKind.ChainGap, Severity: DimSeverity.High);
        var chainSparse = new DimChainAnomaly(
            TotalHandle: "T2", TotalLayer: "DIM", X: 0.0, Y: 0.0, TotalShown: "10000",
            TotalMeasuredCad: 10000.0, TotalParsed: null, SubHandles: new[] { "S3", "S4" },
            SubShown: new[] { "5000", "5000" }, SubSumMeasuredCad: 10000.0, SubSumParsed: null,
            GeometricDiffCad: 0.0, DisplayedDiff: null, AxisDeg: 0.0,
            Intervals: Array.Empty<DimChainInterval>(), Kind: DimChainKind.ChainSumMismatch, Severity: DimSeverity.Medium);
        var anchorFull = new DimAnchorAnomaly(
            Handle: "A1", Layer: "DIM", X: 10.5, Y: 20.25, Shown: "1207.5", MeasuredCad: 1207.5,
            AnchorWhich: "defpoint2", AnchorPoint: new Vec2(75.0, 1207.5), AxisDriftCad: 22.5, AxisDriftMm: 22.5,
            NearestHandle: "E1", NearestLayer: "WALL", Kind: DimAnchorKind.AnchorSnapDrift, Severity: DimSeverity.High);
        var anchorSparse = new DimAnchorAnomaly(
            Handle: "A2", Layer: "DIM", X: 0.0, Y: 0.0, Shown: "5000", MeasuredCad: 5000.0,
            AnchorWhich: "defpoint2", AnchorPoint: new Vec2(0.0, 5000.0), AxisDriftCad: null, AxisDriftMm: null,
            NearestHandle: null, NearestLayer: null, Kind: DimAnchorKind.AnchorOrphaned, Severity: DimSeverity.Medium);
        var view = new DimAuditView(
            Status: "ok",
            DimensionCount: 2,
            DimensionSources: new DimSourceCounters(2, 0, 0, 0, 0),
            AnchorTotal: 2,
            AnchorTruncated: false,
            AnchorAnomalies: new[] { anchorFull, anchorSparse },
            ChainTotal: 2,
            ChainTruncated: false,
            ChainAnomalies: new[] { chainFull, chainSparse },
            Warnings: new[] { "w1" },
            TarchDecode: null);

        using var doc = JsonDocument.Parse(DimAuditJson.Serialize(view));
        var root = doc.RootElement;

        // 顶层键序（tarchDecode=null 被 WhenWritingNull 省略）
        Assert.Equal(
            new[]
            {
                "status", "dimensionCount", "dimensionSources", "anchorTotal", "anchorTruncated",
                "anchorAnomalies", "chainTotal", "chainTruncated", "chainAnomalies", "warnings",
            },
            KeyNames(root));
        Assert.False(root.TryGetProperty("tarchDecode", out _));
        Assert.Equal("ok", root.GetProperty("status").GetString());

        // 链式异常 #1：全可选字段在场 → 声明序即键序
        var c0 = root.GetProperty("chainAnomalies")[0];
        Assert.Equal(
            new[]
            {
                "totalHandle", "totalLayer", "x", "y", "totalShown", "totalMeasuredCad", "totalParsed",
                "subHandles", "subShown", "subSumMeasuredCad", "subSumParsed", "geometricDiffCad",
                "displayedDiff", "axisDeg", "intervals", "kind", "severity",
            },
            KeyNames(c0));
        Assert.Equal("T1", c0.GetProperty("totalHandle").GetString());
        Assert.Equal("DIM", c0.GetProperty("totalLayer").GetString());
        Assert.Equal(100.5, c0.GetProperty("x").GetDouble());
        Assert.Equal(200.25, c0.GetProperty("y").GetDouble());
        Assert.Equal("10000", c0.GetProperty("totalShown").GetString());
        Assert.Equal(10000.0, c0.GetProperty("totalMeasuredCad").GetDouble());
        Assert.Equal(5000.0, c0.GetProperty("totalParsed").GetDouble());
        Assert.Equal(
            new[] { "S1", "S2" },
            c0.GetProperty("subHandles").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Equal(
            new[] { "4000", "5000" },
            c0.GetProperty("subShown").EnumerateArray().Select(e => e.GetString()!).ToArray());
        Assert.Equal(9000.0, c0.GetProperty("subSumMeasuredCad").GetDouble());
        Assert.Equal(5000.0, c0.GetProperty("subSumParsed").GetDouble());
        Assert.Equal(1000.0, c0.GetProperty("geometricDiffCad").GetDouble());
        Assert.Equal(1.5, c0.GetProperty("displayedDiff").GetDouble());
        Assert.Equal(90.0, c0.GetProperty("axisDeg").GetDouble());
        Assert.Equal("ChainGap", c0.GetProperty("kind").GetString());
        Assert.Equal("High", c0.GetProperty("severity").GetString());
        var iv0 = Assert.Single(c0.GetProperty("intervals").EnumerateArray().ToList());
        Assert.Equal(new[] { "kind", "startXy", "endXy", "spanCad" }, KeyNames(iv0));
        Assert.Equal("InternalGap", iv0.GetProperty("kind").GetString());
        Assert.Equal(new[] { "x", "y" }, KeyNames(iv0.GetProperty("startXy")));
        Assert.Equal(new[] { "x", "y" }, KeyNames(iv0.GetProperty("endXy")));
        Assert.Equal(1.25, iv0.GetProperty("startXy").GetProperty("x").GetDouble());
        Assert.Equal(-3.5, iv0.GetProperty("startXy").GetProperty("y").GetDouble());
        Assert.Equal(7.5, iv0.GetProperty("endXy").GetProperty("x").GetDouble());
        Assert.Equal(9.0, iv0.GetProperty("endXy").GetProperty("y").GetDouble());
        Assert.Equal(500.0, iv0.GetProperty("spanCad").GetDouble());

        // 链式异常 #2：可空字段为 null → 键省略；intervals 空数组仍写出 []；枚举仍为字符串
        var c1 = root.GetProperty("chainAnomalies")[1];
        Assert.False(c1.TryGetProperty("totalParsed", out _));
        Assert.False(c1.TryGetProperty("subSumParsed", out _));
        Assert.False(c1.TryGetProperty("displayedDiff", out _));
        Assert.Equal(JsonValueKind.Array, c1.GetProperty("intervals").ValueKind);
        Assert.Empty(c1.GetProperty("intervals").EnumerateArray());
        Assert.Equal("ChainSumMismatch", c1.GetProperty("kind").GetString());
        Assert.Equal("Medium", c1.GetProperty("severity").GetString());

        // 锚点异常 #1：全可选字段在场 → 声明序即键序
        var a0 = root.GetProperty("anchorAnomalies")[0];
        Assert.Equal(
            new[]
            {
                "handle", "layer", "x", "y", "shown", "measuredCad", "anchorWhich", "anchorPoint",
                "axisDriftCad", "axisDriftMm", "nearestHandle", "nearestLayer", "kind", "severity",
            },
            KeyNames(a0));
        Assert.Equal("A1", a0.GetProperty("handle").GetString());
        Assert.Equal("DIM", a0.GetProperty("layer").GetString());
        Assert.Equal(10.5, a0.GetProperty("x").GetDouble());
        Assert.Equal(20.25, a0.GetProperty("y").GetDouble());
        Assert.Equal("1207.5", a0.GetProperty("shown").GetString());
        Assert.Equal(1207.5, a0.GetProperty("measuredCad").GetDouble());
        Assert.Equal("defpoint2", a0.GetProperty("anchorWhich").GetString());
        Assert.Equal(new[] { "x", "y" }, KeyNames(a0.GetProperty("anchorPoint")));
        Assert.Equal(75.0, a0.GetProperty("anchorPoint").GetProperty("x").GetDouble());
        Assert.Equal(1207.5, a0.GetProperty("anchorPoint").GetProperty("y").GetDouble());
        Assert.Equal(22.5, a0.GetProperty("axisDriftCad").GetDouble());
        Assert.Equal(22.5, a0.GetProperty("axisDriftMm").GetDouble());
        Assert.Equal("E1", a0.GetProperty("nearestHandle").GetString());
        Assert.Equal("WALL", a0.GetProperty("nearestLayer").GetString());
        Assert.Equal("AnchorSnapDrift", a0.GetProperty("kind").GetString());
        Assert.Equal("High", a0.GetProperty("severity").GetString());

        // 锚点异常 #2：可空字段为 null → 键省略；anchorWhich 原样字符串
        var a1 = root.GetProperty("anchorAnomalies")[1];
        Assert.False(a1.TryGetProperty("axisDriftCad", out _));
        Assert.False(a1.TryGetProperty("axisDriftMm", out _));
        Assert.False(a1.TryGetProperty("nearestHandle", out _));
        Assert.False(a1.TryGetProperty("nearestLayer", out _));
        Assert.Equal("defpoint2", a1.GetProperty("anchorWhich").GetString());
        Assert.Equal("AnchorOrphaned", a1.GetProperty("kind").GetString());
        Assert.Equal("Medium", a1.GetProperty("severity").GetString());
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
