using CadAgent.Core;
using Xunit;

namespace CadAgent.Core.Tests;

public class SheetExportPlannerTests
{
    private static SheetRecord Sheet(string id, string name, string? number, double w, double h) =>
        new(id, name, number, null, null, null, (0, 0, w, h), null, new Dictionary<string, string>());

    [Fact]
    public void Plan_ScalesHeightByAspectRatio()
    {
        SheetExportPlan plan = SheetExportPlanner.Plan(new[] { Sheet("S1", "图框1", "建施-01", 400, 300) }, 2400);
        var t = Assert.Single(plan.Targets);
        Assert.Equal(2400, t.WidthPx);
        Assert.Equal(1800, t.HeightPx);
        Assert.Equal("建施-01.png", t.FileName);
        Assert.Empty(plan.Skipped);
    }

    [Fact]
    public void Plan_ZeroBounds_AreSkipped_WithReasonContainingDegenerateAndNumbers()
    {
        var sheets = new[]
        {
            Sheet("S1", "退化", null, 0, 100),
            Sheet("S2", "正常", null, 100, 100),
        };
        SheetExportPlan plan = SheetExportPlanner.Plan(sheets, 500);
        var t = Assert.Single(plan.Targets);
        Assert.Equal("S2", t.SheetId);
        // 退化幅面不静默：进 Skipped 且原因带原始 w/h 数字依据。
        var skip = Assert.Single(plan.Skipped);
        Assert.Equal("S1", skip.SheetId);
        Assert.Equal("退化", skip.Name);
        Assert.Contains("退化", skip.Reason);
        Assert.Equal("幅面边界退化（宽 0 × 高 100 非正或非有限）", skip.Reason);
    }

    [Fact]
    public void Plan_NonFiniteBounds_AreSkipped_WithDegenerateReason()
    {
        var sheets = new[]
        {
            Sheet("S1", "NaN", null, double.NaN, 100),
            Sheet("S2", "无限", null, double.PositiveInfinity, 100),
        };
        SheetExportPlan plan = SheetExportPlanner.Plan(sheets, 100);
        Assert.Empty(plan.Targets);
        Assert.Equal(2, plan.Skipped.Count);
        Assert.All(plan.Skipped, s => Assert.Contains("退化", s.Reason));
    }

    [Fact]
    public void Plan_SanitizesFileName_FallsBackToName_ThenSheetId_DedupesSuffix()
    {
        var sheets = new[]
        {
            Sheet("S1", "图签:试/验", "图/号", 10, 10),
            Sheet("S2", "同图号", "图_号", 10, 10),
            Sheet("S3", "   ", null, 10, 10),
        };
        IReadOnlyList<SheetExportTarget> r = SheetExportPlanner.Plan(sheets, 100).Targets;
        Assert.Equal("图_号.png", r[0].FileName);
        Assert.Equal("图_号-2.png", r[1].FileName);
        Assert.Equal("S3.png", r[2].FileName);
    }

    [Fact]
    public void Plan_NullOrEmpty_IsEmpty_AndNonPositiveWidthThrows()
    {
        foreach (SheetExportPlan plan in new[]
                 {
                     SheetExportPlanner.Plan(null, 100),
                     SheetExportPlanner.Plan(Array.Empty<SheetRecord>(), 100),
                 })
        {
            Assert.Empty(plan.Targets);
            Assert.Empty(plan.Skipped);
        }
        Assert.Throws<ArgumentOutOfRangeException>(() => SheetExportPlanner.Plan(null, 0));
    }

    [Fact]
    public void Plan_PixelBudget_ExactBoundaryAllowed_OneOverSkipped_WithReasonNumbers()
    {
        // widthPx=100、幅面 1×10 → heightPx=Round(100*10)=1000、pixels=100*1000=100000。
        SheetRecord boundary = Sheet("S1", "恰好", null, 1, 10);

        // pixels == maxPixels：允许。
        SheetExportPlan ok = SheetExportPlanner.Plan(new[] { boundary }, 100, maxPixels: 100_000);
        var t = Assert.Single(ok.Targets);
        Assert.Equal(1000, t.HeightPx);
        Assert.Empty(ok.Skipped);

        // pixels == maxPixels + 1：跳过，原因含 max-pixels、pixels 与 maxPixels 两个数。
        SheetRecord over = Sheet("S2", "超一像素", null, 1, 10);
        SheetExportPlan overPlan = SheetExportPlanner.Plan(new[] { over }, 100, maxPixels: 99_999);
        Assert.Empty(overPlan.Targets);
        var skip = Assert.Single(overPlan.Skipped);
        Assert.Equal("S2", skip.SheetId);
        Assert.Equal("超一像素", skip.Name);
        Assert.Contains("max-pixels", skip.Reason);
        Assert.Contains("100000", skip.Reason);
        Assert.Contains("99999", skip.Reason);
        Assert.Equal("像素数超预算（100×1000=100000 > max-pixels 99999）", skip.Reason);
    }

    [Fact]
    public void Plan_OverDefaultPixelBudget_IsSkipped()
    {
        // 默认预算 64,000,000 px（≈RGBA 256 MiB）：widthPx=8000、幅面 1×2 → heightPx=16000、
        // pixels=8000*16000=128,000,000 超预算。
        SheetExportPlan plan = SheetExportPlanner.Plan(
            new[] { Sheet("S1", "超高", null, 1, 2) }, SheetExportPlanner.MaxWidthPx);
        Assert.Empty(plan.Targets);
        var skip = Assert.Single(plan.Skipped);
        Assert.Contains("max-pixels", skip.Reason);
        Assert.Contains("128000000", skip.Reason);
        Assert.Contains(SheetExportPlanner.DefaultMaxPixels.ToString(), skip.Reason);
        Assert.Equal(64_000_000L, SheetExportPlanner.DefaultMaxPixels);
    }

    [Fact]
    public void Plan_TallButWithinPixelBudget_IsAllowed_NoMagicHeightCap()
    {
        // 移除魔数高度上限（原 MaxHeightPx=16000）：widthPx=100、幅面 1×200 → heightPx=20000 仍允许，
        // pixels=100*20000=2,000,000 < 64,000,000。
        SheetExportPlan plan = SheetExportPlanner.Plan(new[] { Sheet("S1", "瘦高", null, 1, 200) }, 100);
        var t = Assert.Single(plan.Targets);
        Assert.Equal(20000, t.HeightPx);
        Assert.Empty(plan.Skipped);
    }

    [Fact]
    public void Plan_NonPositiveMaxPixels_Throws()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => SheetExportPlanner.Plan(null, 100, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => SheetExportPlanner.Plan(null, 100, -1));
    }
}
