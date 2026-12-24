using CadAgent.Core.Cad;
using Xunit;

namespace CadAgent.Core.Tests;

/// <summary>
/// ScaleContext 移植验证（对照 maiyulao-cad v11.7.0 rust/crates/cad-kernel/src/scale_context.rs
/// 内置测试）：线性不变量、容差单调层级、毫米换算、12 位舍入。
/// </summary>
public class ScaleContextTests
{
    private static double RelErr(double a, double b) => Math.Abs((a - b) / b);

    [Fact]
    public void LinearlyInvariant_Across_Mm_M_Km()
    {
        var ctxMm = new ScaleContext(18_000, 12_000, new[] { 250.0 }, 4, 1.0);
        var ctxM = new ScaleContext(18, 12, new[] { 0.25 }, 6, 1000.0);
        var ctxKm = new ScaleContext(0.018, 0.012, new[] { 0.00025 }, 7, 1_000_000.0);

        Assert.True(Math.Abs(ctxMm.TextDedupGrid().Value / ctxM.TextDedupGrid().Value - 1000.0) < 1e-6);
        Assert.True(Math.Abs(ctxM.TextDedupGrid().Value / ctxKm.TextDedupGrid().Value - 1000.0) < 1e-6);
        Assert.True(Math.Abs(ctxMm.DefaultDiffTol() / ctxM.DefaultDiffTol() - 1000.0) < 1e-6);

        var mm = ctxM.MmToCad(new PhysicalMm(200.0));
        Assert.NotNull(mm);
        Assert.True(Math.Abs(mm!.Value.Value - 0.2) < 1e-9);

        Assert.Equal(0.0125, ScaleContext.RoundSig12(0.0125));
    }

    [Fact]
    public void GeomTolerances_LinearlyInvariant_Micro_To_Gis()
    {
        // 基准：18×12 图幅、文字高 0.25（米制）
        var baseCtx = new ScaleContext(18, 12, new[] { 0.25 }, 6, 1000.0);

        // 微米 1e-4/1e-3 → 米 1 → 毫米 1e3 → 测绘/GIS 1e6/1e7，跨 11 个数量级
        foreach (double k in new[] { 1e-4, 1e-3, 1.0, 1e3, 1e6, 1e7 })
        {
            var ctx = new ScaleContext(18 * k, 12 * k, new[] { 0.25 * k }, 0, 1000.0 / k);

            Assert.True(RelErr(ctx.CharacteristicScale(), baseCtx.CharacteristicScale() * k) < 1e-9,
                $"characteristic_scale drift at k={k}");
            Assert.True(RelErr(ctx.GeomEps(), baseCtx.GeomEps() * k) < 1e-9, $"geom_eps drift at k={k}");
            Assert.True(RelErr(ctx.CoincidentTol(), baseCtx.CoincidentTol() * k) < 1e-9,
                $"coincident_tol drift at k={k}");
            Assert.True(RelErr(ctx.CollinearTol(), baseCtx.CollinearTol() * k) < 1e-9,
                $"collinear_tol drift at k={k}");
            Assert.True(RelErr(ctx.SnapTol(), baseCtx.SnapTol() * k) < 1e-9, $"snap_tol drift at k={k}");

            // 单调层级：geom_eps ≤ coincident_tol ≤ collinear_tol ≤ snap_tol
            Assert.True(ctx.GeomEps() <= ctx.CoincidentTol());
            Assert.True(ctx.CoincidentTol() <= ctx.CollinearTol());
            Assert.True(ctx.CollinearTol() <= ctx.SnapTol());

            // 局部 Class (b) 辅助同样线性同变
            var sq = new (double, double)[] { (0, 0), (10 * k, 0), (10 * k, 10 * k), (0, 10 * k) };
            Assert.True(RelErr(ScaleContext.RingCloseEps(sq), 10 * k * 1e-9) < 1e-9);
            Assert.True(RelErr(ScaleContext.BboxPadRel((0, 0, 3 * k, 4 * k), 1e-4), 5 * k * 1e-4) < 1e-9);
            Assert.True(RelErr(ScaleContext.AreaZeroEps((0, 0, 10 * k, 10 * k)), 100 * k * k * 1e-12) < 1e-9);
        }
    }

    [Fact]
    public void NoTextHeights_FallsBackTo_DiagFraction()
    {
        var ctx = new ScaleContext(1000, 1000, Array.Empty<double>(), 0, null);
        // 无文字高时中位文字高 = diag × 0.004（地板以上）
        double diag = Math.Sqrt(2) * 1000;
        Assert.Equal(diag * 0.004, ctx.MedianTextH, 9);
        Assert.True(ctx.GeomEps() > 0);
    }

    [Fact]
    public void DegenerateSpan_UsesFloor_NotZero()
    {
        var ctx = ScaleContext.FromSpanAndTextH(0, 0, 0);
        Assert.True(ctx.SheetDiag > 0);
        Assert.True(ctx.GeomEps() > 0);
        Assert.True(ctx.SnapTol() > 0);
    }

    [Fact]
    public void SegmentZeroEps_ScalesWithCoordinateMagnitude()
    {
        // 小坐标：eps 随量级缩小；大坐标（GIS）：eps 随量级放大——均不为 0
        double small = ScaleContext.SegmentZeroEps((0, 0), (1e-3, 0));
        double large = ScaleContext.SegmentZeroEps((1e7, 1e7), (1e7 + 1, 1e7));
        Assert.True(small > 0 && small < 1e-12);
        Assert.True(large > 1e-5);
        // 全零端点仍有地板
        Assert.True(ScaleContext.SegmentZeroEps((0, 0), (0, 0)) > 0);
    }

    [Fact]
    public void RoundSig12_PreservesSubCentimeter_OnMeterDrawings()
    {
        Assert.Equal(0.0125, ScaleContext.RoundSig12(0.0125));
        // 12 位有效数字：1234.5678901234567 → 1234.56789012（不是 13 位）
        Assert.Equal(1234.56789012, ScaleContext.RoundSig12(1234.5678901234567), 9);
        Assert.Equal(0.0, ScaleContext.RoundSig12(0.0));
        Assert.Equal(0.0, ScaleContext.RoundSig12(double.NaN));
    }

    [Fact]
    public void RoundSig12_HalfAtMidpoint_RoundsHalfAwayLikeUpstream()
    {
        // 12 位有效数字恰为中点：mag=10, scale=10, v*scale=100000000002.5
        // 上游 round_sig12 用 f64::round()（half away from zero）→ 100000000003 / 10 = 10000000000.3；
        // banker's 舍入（Math.Round 默认）会得 10000000000.2。
        Assert.Equal(10000000000.3, ScaleContext.RoundSig12(10000000000.25));
        Assert.Equal(-10000000000.3, ScaleContext.RoundSig12(-10000000000.25));
    }

    [Fact]
    public void CoordEqEps_UsesCoordinateMagnitude()
    {
        double epsSmall = ScaleContext.CoordEqEps(1e-6, 2e-6);
        double epsLarge = ScaleContext.CoordEqEps(1e7, 1e7);
        Assert.True(epsSmall < 1e-12);
        Assert.True(epsLarge > 1e-3);
        Assert.True(ScaleContext.CoordEqEps(0, 0) > 0); // 零坐标有地板
    }
}
