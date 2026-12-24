using CadAgent.Core.Cad;
using CadAgent.Core.Cad.DimAudit;
using CadAgent.Core.Cad.Scene;

namespace CadAgent.Core.Tests.DimAudit;

/// <summary>
/// 上游 dim_audit.rs:1513-1961 全部 7 个 <c>#[test]</c> 的整合移植：一律走
/// <see cref="DimAuditEngine.RunDimGeomAudit"/>（锚点 + 链式联合入口）。
/// </summary>
public class DimAuditRunTests
{
    private const string Space = "Model";

    private static DimGeomAuditResult Run(
        DimGeomRecord[] dims, NormalizedScene scene, ScaleContext ctx)
        => DimAuditEngine.RunDimGeomAudit(dims, scene, Space, null, ctx);

    // 上游 test 1（dim_audit.rs:1513-1544）
    [Fact]
    public void CleanSnappedDimensionsAndClosedChain_HaveZeroAnomalies()
    {
        var scene = DimAuditTestKit.Scene(
            DimAuditTestKit.Rect("WALL", 0, 0, 100, 10000),
            DimAuditTestKit.Rect("WALL", 100, 2000, 600, 2100));
        var dims = new[]
        {
            DimAuditTestKit.VDim(100, 0, 2100, -400),
            DimAuditTestKit.VDim(100, 2100, 10000, -400),
            DimAuditTestKit.VDim(-300, 0, 10000, -800),
        };

        var res = Run(dims, scene, DimAuditTestKit.Ctx(600, 10000));

        Assert.Empty(res.AnchorAnomalies);
        Assert.Empty(res.ChainAnomalies);
        Assert.Equal(0, res.AnchorTotal);
        Assert.Equal(0, res.ChainTotal);
        Assert.False(res.AnchorTruncated);
        Assert.False(res.ChainTruncated);
    }

    // 上游 test 2（dim_audit.rs:1546-1577）：两个负例
    [Fact]
    public void SubToleranceOffset_AndDimOnlyLayout_NotFlagged()
    {
        // 负例 1：亚容差 1.5mm 偏移（<= 3.0mm snap_tol）不得告警
        var scene = DimAuditTestKit.Scene(
            DimAuditTestKit.Rect("WALL", 0, 0, 75, 10000),
            DimAuditTestKit.Rect("WALL", 75, 1155, 500, 1230));
        var dims = new[] { DimAuditTestKit.VDim(75, 0, 1228.5, -500) };

        var res = Run(dims, scene, DimAuditTestKit.Ctx(500, 10000));
        Assert.Empty(res.AnchorAnomalies);
        Assert.Empty(res.ChainAnomalies);

        // 负例 2：纯尺寸无任何线图时不得产生虚假异常
        var emptyScene = DimAuditTestKit.Scene();
        var dimOnly = new[] { DimAuditTestKit.VDim(0, 0, 2500, -400) };

        var res2 = Run(dimOnly, emptyScene, DimAuditTestKit.Ctx(500, 10000));
        Assert.Empty(res2.AnchorAnomalies);
        Assert.Empty(res2.ChainAnomalies);
    }

    // 上游 test 3（dim_audit.rs:1579-1673）
    [Fact]
    public void AnalyticCircleArcAndBulge_AnchorSnap()
    {
        var scene = DimAuditTestKit.Scene(
            DimAuditTestKit.Circle(500, 500, 200),
            DimAuditTestKit.Arc(2000, 500, 300, 0, Math.PI / 2),
            DimAuditTestKit.BulgeCircle(3700, 500, 200));
        var dims = new[]
        {
            DimAuditTestKit.AlignedDiag(),
            DimAuditTestKit.VDim(500, 500, 700, 100),
            DimAuditTestKit.VDim(500, 500, 720, 100),
            DimAuditTestKit.HDim(2000, 800, 2300, 500, 950),
            DimAuditTestKit.VDim(3700, 300, 700, 3300),
            DimAuditTestKit.VDim(3700, 300, 722.5, 3300),
        };

        var res = Run(dims, scene, DimAuditTestKit.Ctx(3600, 500));

        Assert.Equal(2, res.AnchorAnomalies.Count);
        var circleDrift = res.AnchorAnomalies.First(a => Math.Abs(a.AnchorPoint.X - 500.0) < 1.0);
        Assert.Equal(DimAnchorKind.AnchorSnapDrift, circleDrift.Kind);
        Assert.Equal("defpoint2", circleDrift.AnchorWhich);
        Assert.NotNull(circleDrift.AxisDriftCad);
        Assert.True(Math.Abs(circleDrift.AxisDriftCad!.Value + 20.0) < 0.5,
            $"expected -20mm drift to circle top tangent, got {circleDrift.AxisDriftCad}");

        var bulgeDrift = res.AnchorAnomalies.First(a => Math.Abs(a.AnchorPoint.X - 3700.0) < 1.0);
        Assert.Equal(DimAnchorKind.AnchorSnapDrift, bulgeDrift.Kind);
        Assert.Equal("defpoint2", bulgeDrift.AnchorWhich);
        Assert.NotNull(bulgeDrift.AxisDriftCad);
        Assert.True(Math.Abs(bulgeDrift.AxisDriftCad!.Value + 22.5) < 0.5,
            $"expected -22.5mm drift to bulge arc top tangent, got {bulgeDrift.AxisDriftCad}");

        Assert.Empty(res.ChainAnomalies);
    }

    // 上游 test 4（dim_audit.rs:1675-1723）
    [Fact]
    public void ParallelWallMisSnap_AndOrphanedDim_Flagged()
    {
        var scene = DimAuditTestKit.Scene(
            DimAuditTestKit.Rect("WALL", 0, 0, 75, 10000),
            DimAuditTestKit.Rect("WALL", 75, 1155, 500, 1230));
        var dims = new[]
        {
            DimAuditTestKit.VDim(75, 0, 1207.5, -500),
            DimAuditTestKit.VDim(-400, 5000, 5600, -600),
        };

        var res = Run(dims, scene, DimAuditTestKit.Ctx(500, 10000));

        var drift = res.AnchorAnomalies.FirstOrDefault(a =>
            a.AnchorWhich == "defpoint2" && Math.Abs(a.AnchorPoint.Y - 1207.5) < 0.5);
        Assert.NotNull(drift);
        Assert.Equal(DimAnchorKind.AnchorSnapDrift, drift!.Kind);
        Assert.NotNull(drift.AxisDriftCad);
        Assert.True(Math.Abs(drift.AxisDriftCad!.Value - 22.5) < 0.5,
            $"expected +22.5mm drift to y=1230 wall face, got {drift.AxisDriftCad}");

        int orphanCount = res.AnchorAnomalies.Count(a => Math.Abs(a.AnchorPoint.X + 400.0) < 1.0);
        Assert.Equal(2, orphanCount);

        Assert.Empty(res.ChainAnomalies);
    }

    // 上游 test 5（dim_audit.rs:1725-1785）
    [Fact]
    public void BrokenChain_GapAndOverlap_Flagged()
    {
        // 子图 1：总尺寸 0..10000，子链缺失 5500..6000（500mm 缺口）
        var gapScene = DimAuditTestKit.Scene(
            DimAuditTestKit.Line(0, 0, 1000, 0),
            DimAuditTestKit.Line(0, 3000, 1000, 3000),
            DimAuditTestKit.Line(0, 5500, 1000, 5500),
            DimAuditTestKit.Line(0, 6000, 1000, 6000),
            DimAuditTestKit.Line(0, 10000, 1000, 10000));
        var gapDims = new[]
        {
            DimAuditTestKit.VDim(0, 0, 10000, -800),
            DimAuditTestKit.VDim(0, 0, 3000, -400),
            DimAuditTestKit.VDim(0, 3000, 5500, -400),
            DimAuditTestKit.VDim(0, 6000, 10000, -400),
        };

        var gapRes = Run(gapDims, gapScene, DimAuditTestKit.Ctx(1000, 10000));
        Assert.Single(gapRes.ChainAnomalies);
        var ca = gapRes.ChainAnomalies[0];
        Assert.Equal(DimChainKind.ChainGap, ca.Kind);
        Assert.Equal(DimSeverity.High, ca.Severity);
        Assert.True(Math.Abs(ca.GeometricDiffCad - 500.0) < 1.0,
            $"expected geometric diff ~500, got {ca.GeometricDiffCad}");
        Assert.Contains(ca.Intervals, iv =>
            iv.Kind == DimChainIntervalKind.InternalGap && Math.Abs(iv.SpanCad - 500.0) < 1.0);

        // 子图 2：重叠子尺寸 0..6000 与 5000..10000（1000mm 重叠）
        var ovScene = DimAuditTestKit.Scene(
            DimAuditTestKit.Line(0, 0, 1000, 0),
            DimAuditTestKit.Line(0, 5000, 1000, 5000),
            DimAuditTestKit.Line(0, 6000, 1000, 6000),
            DimAuditTestKit.Line(0, 10000, 1000, 10000));
        var ovDims = new[]
        {
            DimAuditTestKit.VDim(0, 0, 10000, -800),
            DimAuditTestKit.VDim(0, 0, 6000, -400),
            DimAuditTestKit.VDim(0, 5000, 10000, -400),
        };

        var ovRes = Run(ovDims, ovScene, DimAuditTestKit.Ctx(1000, 10000));
        Assert.Single(ovRes.ChainAnomalies);
        Assert.Equal(DimChainKind.ChainOverlap, ovRes.ChainAnomalies[0].Kind);
        Assert.Contains(ovRes.ChainAnomalies[0].Intervals, iv =>
            iv.Kind == DimChainIntervalKind.Overlap && Math.Abs(iv.SpanCad - 1000.0) < 1.0);
    }

    // 上游 test 6（dim_audit.rs:1787-1891）
    [Fact]
    public void ChainBoundaryGaps_SumMismatch_AndRoundingSlack()
    {
        // 子图 1：边界缺口 —— 子链覆盖 400..4500 与 4500..9400，总尺寸 0..10000
        var bgScene = DimAuditTestKit.Scene(
            DimAuditTestKit.Line(0, 0, 1000, 0),
            DimAuditTestKit.Line(0, 400, 1000, 400),
            DimAuditTestKit.Line(0, 4500, 1000, 4500),
            DimAuditTestKit.Line(0, 9400, 1000, 9400),
            DimAuditTestKit.Line(0, 10000, 1000, 10000));
        var bgDims = new[]
        {
            DimAuditTestKit.VDim(0, 0, 10000, -800),
            DimAuditTestKit.VDim(0, 400, 4500, -400),
            DimAuditTestKit.VDim(0, 4500, 9400, -400),
        };

        var bgRes = Run(bgDims, bgScene, DimAuditTestKit.Ctx(1000, 10000));
        Assert.Single(bgRes.ChainAnomalies);
        var ca = bgRes.ChainAnomalies[0];
        Assert.Equal(DimChainKind.ChainGap, ca.Kind);
        Assert.Contains(ca.Intervals, iv =>
            iv.Kind == DimChainIntervalKind.StartGap && Math.Abs(iv.SpanCad - 400.0) < 1.0);
        Assert.Contains(ca.Intervals, iv =>
            iv.Kind == DimChainIntervalKind.EndGap && Math.Abs(iv.SpanCad - 600.0) < 1.0);

        // 子图 2：几何闭合但总尺寸覆盖文本 "10500" 与子尺寸之和 10000 不一致
        var sumScene = DimAuditTestKit.Scene(
            DimAuditTestKit.Line(0, 0, 1000, 0),
            DimAuditTestKit.Line(0, 3000, 1000, 3000),
            DimAuditTestKit.Line(0, 10000, 1000, 10000));
        var sumDims = new[]
        {
            DimAuditTestKit.VDim(0, 0, 10000, -800, overrideText: "10500"),
            DimAuditTestKit.VDim(0, 0, 3000, -400),
            DimAuditTestKit.VDim(0, 3000, 10000, -400),
        };

        var sumRes = Run(sumDims, sumScene, DimAuditTestKit.Ctx(1000, 10000));
        Assert.Single(sumRes.ChainAnomalies);
        var sm = sumRes.ChainAnomalies[0];
        Assert.Equal(DimChainKind.ChainSumMismatch, sm.Kind);
        Assert.Equal(DimSeverity.High, sm.Severity);
        Assert.Empty(sm.Intervals);
        Assert.NotNull(sm.DisplayedDiff);
        Assert.True(Math.Abs(sm.DisplayedDiff!.Value - 500.0) < 1.0,
            $"expected displayed diff ~500, got {sm.DisplayedDiff}");
        Assert.NotNull(sm.TotalParsed);
        Assert.True(Math.Abs(sm.TotalParsed!.Value - 10500.0) < 1.0,
            $"expected total parsed ~10500, got {sm.TotalParsed}");
        Assert.NotNull(sm.SubSumParsed);
        Assert.True(Math.Abs(sm.SubSumParsed!.Value - 10000.0) < 1.0,
            $"expected sub sum parsed ~10000, got {sm.SubSumParsed}");

        // 子图 3：DIMRND-10 舍入负例 —— 舍入差在容差内（10mm <= 3*5mm）不得告警
        var rndScene = DimAuditTestKit.Scene(
            DimAuditTestKit.Line(0, 0, 1000, 0),
            DimAuditTestKit.Line(0, 3333.4, 1000, 3333.4),
            DimAuditTestKit.Line(0, 6666.7, 1000, 6666.7),
            DimAuditTestKit.Line(0, 10000, 1000, 10000));
        var rndDims = new[]
        {
            DimAuditTestKit.VDim(0, 0, 10000, -800),
            DimAuditTestKit.VDim(0, 0, 3333.4, -400, overrideText: "3330"),
            DimAuditTestKit.VDim(0, 3333.4, 6666.7, -400, overrideText: "3330"),
            DimAuditTestKit.VDim(0, 6666.7, 10000, -400, overrideText: "3330"),
        };

        var rndRes = Run(rndDims, rndScene, DimAuditTestKit.Ctx(1000, 10000));
        Assert.Empty(rndRes.ChainAnomalies);
    }

    // 上游 test 7（dim_audit.rs:1893-1959）
    [Fact]
    public void ScaleAdaptiveAcrossMmMetersAndUnitless()
    {
        static (NormalizedScene Scene, DimGeomRecord[] Dims) BuildDoc(double k, double driftUnits)
        {
            var scene = DimAuditTestKit.Scene(
                DimAuditTestKit.Rect("WALL", 0, 0, 75.0 * k, 10000.0 * k),
                DimAuditTestKit.Rect("WALL", 75.0 * k, 1155.0 * k, 500.0 * k, 1230.0 * k));
            var dims = new[]
            {
                DimAuditTestKit.VDim(75.0 * k, 0.0, (1230.0 - driftUnits) * k, -500.0 * k),
            };
            return (scene, dims);
        }

        // 毫米（$INSUNITS=4）与米（$INSUNITS=6）：1.5mm 偏移放过，22.5mm 漂移告警且物理 drift_mm 一致
        foreach ((short insunits, double k, ScaleContext ctx) in new[]
                 {
                     ((short)4, 1.0, DimAuditTestKit.Ctx(500, 10000, 4, 1.0)),
                     ((short)6, 1e-3, DimAuditTestKit.Ctx(0.5, 10, 6, 1000.0)),
                 })
        {
            var (cleanScene, cleanDims) = BuildDoc(k, 1.5);
            var clean = Run(cleanDims, cleanScene, ctx);
            Assert.True(clean.AnchorAnomalies.Count == 0,
                $"insunits={insunits} sub-tolerance 1.5mm offset should pass: {clean.AnchorAnomalies.Count} anomalies");

            var (driftScene, driftDims) = BuildDoc(k, 22.5);
            var drifted = Run(driftDims, driftScene, ctx);
            Assert.Single(drifted.AnchorAnomalies);
            double dMm = drifted.AnchorAnomalies[0].AxisDriftMm ?? double.NaN;
            Assert.True(Math.Abs(dMm - 22.5) < 0.5,
                $"insunits={insunits} expected 22.5mm drift, got {dMm}");
        }

        // 无单位（$INSUNITS=0）跨 6 个数量级：阈值纯按 sheet_diag 缩放
        foreach (double k in new[] { 1e-4, 100.0 })
        {
            var ctx = DimAuditTestKit.Ctx(500 * k, 10000 * k, 0, null);

            var (cleanScene, cleanDims) = BuildDoc(k, 0.5);
            var clean = Run(cleanDims, cleanScene, ctx);
            Assert.True(clean.AnchorAnomalies.Count == 0,
                $"unitless k={k} sub-threshold 0.5*k offset should pass: {clean.AnchorAnomalies.Count} anomalies");

            var (driftScene, driftDims) = BuildDoc(k, 22.5);
            var drifted = Run(driftDims, driftScene, ctx);
            Assert.Single(drifted.AnchorAnomalies);
            var anom = drifted.AnchorAnomalies[0];
            Assert.Equal(DimAnchorKind.AnchorSnapDrift, anom.Kind);
            Assert.Null(anom.AxisDriftMm);
            Assert.NotNull(anom.AxisDriftCad);
            Assert.True(Math.Abs(anom.AxisDriftCad!.Value - 22.5 * k) <= 0.5 * k,
                $"unitless k={k} expected drift {22.5 * k}, got {anom.AxisDriftCad}");
        }
    }

    /// <summary>
    /// ISTQB 加固 I1 夹具：N 个互不干扰的缺口簇（每簇恰产 1 条 ChainGap）。
    /// 簇 i 位于 x = i*100000：总尺寸 0..10000 + 子链 0..4000 / 4000..9000（端缺口 1000）；
    /// 簇间尺寸线法向坐标 n_line 相差 ~100000 > parallelBand 2500 → 不互为候选。
    /// </summary>
    private static DimGeomRecord[] GapClusters(int count)
    {
        var dims = new List<DimGeomRecord>(count * 3);
        for (int i = 0; i < count; i++)
        {
            double x = i * 100000.0;
            dims.Add(DimAuditTestKit.VDim(x, 0, 10000, x - 800));
            dims.Add(DimAuditTestKit.VDim(x, 0, 4000, x - 400));
            dims.Add(DimAuditTestKit.VDim(x, 4000, 9000, x - 400));
        }
        return dims.ToArray();
    }

    // ISTQB 加固 I1：链式异常上限 100 / chainTruncated / chainTotal（上游 1490-1504 截断路径）。
    [Fact]
    public void ChainTruncation_101Clusters_CapsAt100_Total101_Truncated()
    {
        var dims = GapClusters(101);
        var ctx = DimAuditTestKit.Ctx(1000, 10000);

        var (anomalies, total, truncated) = DimAuditEngine.AuditDimChains(dims, ctx);
        Assert.Equal(100, anomalies.Count);
        Assert.Equal(101, total);
        Assert.True(truncated);

        // 传播：RunDimGeomAudit 总入口原样透传截断后列表/截断前总数/截断旗。
        var res = Run(dims, DimAuditTestKit.Scene(), ctx);
        Assert.Equal(100, res.ChainAnomalies.Count);
        Assert.Equal(101, res.ChainTotal);
        Assert.True(res.ChainTruncated);
        Assert.All(res.ChainAnomalies, a => Assert.Equal(DimChainKind.ChainGap, a.Kind));
    }

    // ISTQB 加固 I1：严格 `>` 边界——恰好 100 簇不置截断旗。
    [Fact]
    public void ChainTruncation_Exactly100Clusters_NotTruncated()
    {
        var (anomalies, total, truncated) = DimAuditEngine.AuditDimChains(
            GapClusters(100), DimAuditTestKit.Ctx(1000, 10000));
        Assert.Equal(100, anomalies.Count);
        Assert.Equal(100, total);
        Assert.False(truncated);
    }

    // ISTQB 加固 I6：链式容差（baseGapTol/chainLineTol/baseContainTol 均取自 ScaleContext）
    // 随尺度线性同变——非 mm 无单位图（k=1e-4 / 100）与 mm 图（k=1）同构行为，防硬编码绝对容差。
    [Fact]
    public void ChainTolerances_ScaleAdaptive_Unitless()
    {
        foreach (double k in new[] { 1e-4, 100.0 })
        {
            var ctx = DimAuditTestKit.Ctx(1000 * k, 10000 * k, 0, null);

            // 正例：端缺口 1000*k（> gapTol=10*k）→ ChainGap/High，几何差与区间长随 k 同比缩放。
            var gapDims = new[]
            {
                DimAuditTestKit.VDim(0, 0, 10000 * k, -800 * k),
                DimAuditTestKit.VDim(0, 0, 4000 * k, -400 * k),
                DimAuditTestKit.VDim(0, 4000 * k, 9000 * k, -400 * k),
            };
            var gap = DimAuditEngine.AuditDimChains(gapDims, ctx);
            Assert.Single(gap.Anomalies);
            var ga = gap.Anomalies[0];
            Assert.Equal(DimChainKind.ChainGap, ga.Kind);
            Assert.Equal(DimSeverity.High, ga.Severity);
            Assert.Equal(1000 * k, ga.GeometricDiffCad);
            var iv = Assert.Single(ga.Intervals);
            Assert.Equal(DimChainIntervalKind.EndGap, iv.Kind);
            Assert.Equal(1000 * k, iv.SpanCad);

            // 负例：内部缺口 0.5*k（< gapTol=10*k）且子链量测和 == 总长（子 4000k + 6000k = 总 10000k，
            // 总端 10000k 容差内包含子端 10000.5k）→ 无缺口/重叠/显示和失配 → 零异常。
            var cleanDims = new[]
            {
                DimAuditTestKit.VDim(0, 0, 10000 * k, -800 * k),
                DimAuditTestKit.VDim(0, 0, 4000 * k, -400 * k),
                DimAuditTestKit.VDim(0, 4000 * k + 0.5 * k, 10000.5 * k, -400 * k),
            };
            var (cleanAnomalies, cleanTotal, cleanTruncated) =
                DimAuditEngine.AuditDimChains(cleanDims, ctx);
            Assert.Empty(cleanAnomalies);
            Assert.Equal(0, cleanTotal);
            Assert.False(cleanTruncated);
        }
    }
}
