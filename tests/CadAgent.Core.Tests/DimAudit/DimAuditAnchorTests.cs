using CadAgent.Core.Cad;
using CadAgent.Core.Cad.DimAudit;
using CadAgent.Core.Cad.Scene;

namespace CadAgent.Core.Tests.DimAudit;

public class DimAuditAnchorTests
{
    private const string Space = "Model";

    [Fact]
    public void CleanSnappedDimensions_AndParallelWall_ZeroAnomalies()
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

        var (anomalies, total, truncated) = DimAuditEngine.AuditDimAnchors(
            dims, scene, Space, null, DimAuditTestKit.Ctx(600, 10000));

        Assert.Empty(anomalies);
        Assert.Equal(0, total);
        Assert.False(truncated);
    }

    [Fact]
    public void SubToleranceOffset_NotFlagged_AndDimOnlyLayout_NotFlagged()
    {
        var scene = DimAuditTestKit.Scene(
            DimAuditTestKit.Rect("WALL", 0, 0, 75, 10000),
            DimAuditTestKit.Rect("WALL", 75, 1155, 500, 1230));
        var dims = new[] { DimAuditTestKit.VDim(75, 0, 1228.5, -500) };

        var (anomalies, total, truncated) = DimAuditEngine.AuditDimAnchors(
            dims, scene, Space, null, DimAuditTestKit.Ctx(500, 10000));

        Assert.Empty(anomalies);
        Assert.Equal(0, total);
        Assert.False(truncated);

        var emptyScene = DimAuditTestKit.Scene();
        var dimOnly = new[] { DimAuditTestKit.VDim(0, 0, 2500, -400) };

        var (anomalies2, total2, truncated2) = DimAuditEngine.AuditDimAnchors(
            dimOnly, emptyScene, Space, null, DimAuditTestKit.Ctx(500, 10000));

        Assert.Empty(anomalies2);
        Assert.Equal(0, total2);
        Assert.False(truncated2);
    }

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

        var (anomalies, total, truncated) = DimAuditEngine.AuditDimAnchors(
            dims, scene, Space, null, DimAuditTestKit.Ctx(3600, 500));

        Assert.Equal(2, anomalies.Count);
        Assert.Equal(2, total);
        Assert.False(truncated);

        var circleDrift = anomalies.First(a => Math.Abs(a.AnchorPoint.X - 500.0) < 1.0);
        Assert.Equal(DimAnchorKind.AnchorSnapDrift, circleDrift.Kind);
        Assert.Equal("defpoint2", circleDrift.AnchorWhich);
        Assert.NotNull(circleDrift.AxisDriftCad);
        Assert.True(Math.Abs(circleDrift.AxisDriftCad!.Value + 20.0) < 0.5,
            $"expected -20mm drift to circle top tangent, got {circleDrift.AxisDriftCad}");

        var bulgeDrift = anomalies.First(a => Math.Abs(a.AnchorPoint.X - 3700.0) < 1.0);
        Assert.Equal(DimAnchorKind.AnchorSnapDrift, bulgeDrift.Kind);
        Assert.Equal("defpoint2", bulgeDrift.AnchorWhich);
        Assert.NotNull(bulgeDrift.AxisDriftCad);
        Assert.True(Math.Abs(bulgeDrift.AxisDriftCad!.Value + 22.5) < 0.5,
            $"expected -22.5mm drift to bulge arc top tangent, got {bulgeDrift.AxisDriftCad}");
    }

    [Fact]
    public void ParallelWallDrift_AndOrphaned_Flagged()
    {
        var scene = DimAuditTestKit.Scene(
            DimAuditTestKit.Rect("WALL", 0, 0, 75, 10000),
            DimAuditTestKit.Rect("WALL", 75, 1155, 500, 1230));
        var dims = new[]
        {
            DimAuditTestKit.VDim(75, 0, 1207.5, -500),
            DimAuditTestKit.VDim(-400, 5000, 5600, -600),
        };

        var (anomalies, _, _) = DimAuditEngine.AuditDimAnchors(
            dims, scene, Space, null, DimAuditTestKit.Ctx(500, 10000));

        var drift = anomalies.FirstOrDefault(a =>
            a.AnchorWhich == "defpoint2" && Math.Abs(a.AnchorPoint.Y - 1207.5) < 0.5);
        Assert.NotNull(drift);
        Assert.Equal(DimAnchorKind.AnchorSnapDrift, drift!.Kind);
        Assert.NotNull(drift.AxisDriftCad);
        Assert.True(Math.Abs(drift.AxisDriftCad!.Value - 22.5) < 0.5,
            $"expected +22.5mm drift to y=1230 wall face, got {drift.AxisDriftCad}");

        int orphanCount = anomalies.Count(a => Math.Abs(a.AnchorPoint.X + 400.0) < 1.0);
        Assert.Equal(2, orphanCount);
    }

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

        // Millimeters ($INSUNITS=4) and meters ($INSUNITS=6):
        // 1.5mm offset is accepted; 22.5mm drift is flagged with identical physical drift_mm.
        foreach ((short insunits, double k, ScaleContext ctx) in new[]
                 {
                     ((short)4, 1.0, DimAuditTestKit.Ctx(500, 10000, 4, 1.0)),
                     ((short)6, 1e-3, DimAuditTestKit.Ctx(0.5, 10, 6, 1000.0)),
                 })
        {
            var (cleanScene, cleanDims) = BuildDoc(k, 1.5);
            var (clean, _, _) = DimAuditEngine.AuditDimAnchors(cleanDims, cleanScene, Space, null, ctx);
            Assert.True(clean.Count == 0,
                $"insunits={insunits} sub-tolerance 1.5mm offset should pass: {clean.Count} anomalies");

            var (driftScene, driftDims) = BuildDoc(k, 22.5);
            var (drifted, _, _) = DimAuditEngine.AuditDimAnchors(driftDims, driftScene, Space, null, ctx);
            Assert.Single(drifted);
            double dMm = drifted[0].AxisDriftMm ?? double.NaN;
            Assert.True(Math.Abs(dMm - 22.5) < 0.5,
                $"insunits={insunits} expected 22.5mm drift, got {dMm}");
        }

        // Unitless ($INSUNITS=0) across 6 orders of magnitude: thresholds scale purely with sheet_diag.
        foreach (double k in new[] { 1e-4, 100.0 })
        {
            var ctx = DimAuditTestKit.Ctx(500 * k, 10000 * k, 0, null);

            var (cleanScene, cleanDims) = BuildDoc(k, 0.5);
            var (clean, _, _) = DimAuditEngine.AuditDimAnchors(cleanDims, cleanScene, Space, null, ctx);
            Assert.True(clean.Count == 0,
                $"unitless k={k} sub-threshold 0.5*k offset should pass: {clean.Count} anomalies");

            var (driftScene, driftDims) = BuildDoc(k, 22.5);
            var (drifted, _, _) = DimAuditEngine.AuditDimAnchors(driftDims, driftScene, Space, null, ctx);
            Assert.Single(drifted);
            var anom = drifted[0];
            Assert.Equal(DimAnchorKind.AnchorSnapDrift, anom.Kind);
            Assert.Null(anom.AxisDriftMm);
            Assert.NotNull(anom.AxisDriftCad);
            Assert.True(Math.Abs(anom.AxisDriftCad!.Value - 22.5 * k) <= 0.5 * k,
                $"unitless k={k} expected drift {22.5 * k}, got {anom.AxisDriftCad}");
        }
    }

    [Fact]
    public void NormBbox_ExpandedPad_KeepsNearWitness_ExcludesBeyondPad()
    {
        // Ctx(1000,1000) insunits=4(mm)：diag≈1414.21，directSearch=250，marginExtMin=1500，
        // marginExtCap=max(diag*0.35≈494.97, 1500)=1500 → pad=max(min(1500, diag*0.25≈353.55), 250)≈353.55。
        // normBbox y 上限 1100 → 扩展后 y 上限 ≈1453.55（原始 bbox 不含 y=1400 见证线，扩展后含）。
        var ctx = DimAuditTestKit.Ctx(1000, 1000);
        var bbox = new Aabb(-100, 900, 100, 1100);
        var dims = new[] { DimAuditTestKit.VDim(0, 0, 1000, -200) };

        // 近框见证线 y=1400：不在原始 bbox（1400>1100）但在扩展 pad 内（1400<=1453.55）→ 保留可审计几何。
        var nearScene = DimAuditTestKit.Scene(DimAuditTestKit.Line(0, 1400, 1000, 1400));
        var (nearAnoms, nearTotal, nearTruncated) = DimAuditEngine.AuditDimAnchors(
            dims, nearScene, Space, bbox, ctx);
        Assert.NotEmpty(nearAnoms);
        Assert.True(nearTotal >= 1);
        Assert.False(nearTruncated);
        var nearDefpoint2 = nearAnoms.FirstOrDefault(a => a.AnchorWhich == "defpoint2");
        Assert.NotNull(nearDefpoint2);
        Assert.Equal(1000.0, nearDefpoint2!.AnchorPoint.Y, 6);

        // 无 bbox 路径同场景给同一 defpoint2 异常（bbox 只做保留，不改变判据）。
        var (fullAnoms, fullTotal, fullTruncated) = DimAuditEngine.AuditDimAnchors(
            dims, nearScene, Space, null, ctx);
        Assert.Equal(fullAnoms.Count, nearAnoms.Count);
        Assert.Equal(fullTotal, nearTotal);
        Assert.Equal(fullTruncated, nearTruncated);
        Assert.Equal(fullAnoms.Count(a => a.AnchorWhich == "defpoint2"),
            nearAnoms.Count(a => a.AnchorWhich == "defpoint2"));

        // 超 pad 见证线 y=2000：超出扩展上限（2000>1453.55）→ 被排除 → 无可审计几何 → 空结果。
        var farScene = DimAuditTestKit.Scene(DimAuditTestKit.Line(0, 2000, 1000, 2000));
        var (farAnoms, farTotal, farTruncated) = DimAuditEngine.AuditDimAnchors(
            dims, farScene, Space, bbox, ctx);
        Assert.Empty(farAnoms);
        Assert.Equal(0, farTotal);
        Assert.False(farTruncated);
    }

    [Fact]
    public void Truncation_AnchorsOver200_CapsAt200WithFlag()
    {
        var scene = DimAuditTestKit.Scene(DimAuditTestKit.Line(1e9, 1e9, 1e9 + 1, 1e9));
        var dims = new List<DimGeomRecord>();
        for (int i = 0; i < 201; i++)
        {
            double x = i * 10_000.0;
            dims.Add(DimAuditTestKit.VDim(x, 0.0, 1000.0, x - 200.0));
        }

        var (anomalies, total, truncated) = DimAuditEngine.AuditDimAnchors(
            dims, scene, Space, null, DimAuditTestKit.Ctx(500, 10000));

        Assert.Equal(200, anomalies.Count);
        Assert.Equal(402, total);
        Assert.True(truncated);
    }
}
