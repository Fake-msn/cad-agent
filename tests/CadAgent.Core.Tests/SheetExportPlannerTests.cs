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
        var t = Assert.Single(SheetExportPlanner.Plan(new[] { Sheet("S1", "图框1", "建施-01", 400, 300) }, 2400));
        Assert.Equal(2400, t.WidthPx);
        Assert.Equal(1800, t.HeightPx);
        Assert.Equal("建施-01.png", t.FileName);
    }

    [Fact]
    public void Plan_ZeroOrNonFiniteBounds_AreSkipped()
    {
        var sheets = new[]
        {
            Sheet("S1", "退化", null, 0, 100),
            Sheet("S2", "正常", null, 100, 100),
        };
        var t = Assert.Single(SheetExportPlanner.Plan(sheets, 500));
        Assert.Equal("S2", t.SheetId);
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
        IReadOnlyList<SheetExportTarget> r = SheetExportPlanner.Plan(sheets, 100);
        Assert.Equal("图_号.png", r[0].FileName);
        Assert.Equal("图_号-2.png", r[1].FileName);
        Assert.Equal("S3.png", r[2].FileName);
    }

    [Fact]
    public void Plan_NullOrEmpty_IsEmpty_AndNonPositiveWidthThrows()
    {
        Assert.Empty(SheetExportPlanner.Plan(null, 100));
        Assert.Empty(SheetExportPlanner.Plan(Array.Empty<SheetRecord>(), 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => SheetExportPlanner.Plan(null, 0));
    }

    [Fact]
    public void Plan_HeightExceedingMax_IsSkipped_AndExactBoundaryKept()
    {
        // widthPx*(h/w)：16100 > MaxHeightPx(16000) 跳过；16000 恰等于上限保留。
        var sheets = new[]
        {
            Sheet("S1", "过高", null, 1, 161),
            Sheet("S2", "边界", null, 1, 160),
        };
        var t = Assert.Single(SheetExportPlanner.Plan(sheets, 100));
        Assert.Equal("S2", t.SheetId);
        Assert.Equal(16000, t.HeightPx);
        Assert.Equal(16000, SheetExportPlanner.MaxHeightPx);
    }
}
