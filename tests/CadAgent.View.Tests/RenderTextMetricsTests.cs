using CadAgent.View.Rendering;

namespace CadAgent.View.Tests;

public class RenderTextMetricsTests
{
    [Fact]
    public void Measure_SingleLine_MatchesLegacyLengthFormula()
    {
        Assert.Equal((1, 7), RenderTextMetrics.Measure("ABCDEFG"));
        Assert.Equal((1, 0), RenderTextMetrics.Measure(""));
        Assert.Equal(0.0, RenderTextMetrics.Width("", 10, 0.6), 9);
        Assert.Equal(10.0, RenderTextMetrics.Height("", 10), 9);
    }

    [Fact]
    public void Measure_Multiline_UsesLineCountAndLongestLine()
    {
        Assert.Equal((2, 4), RenderTextMetrics.Measure("AAAA\nBB"));
        Assert.Equal((3, 1), RenderTextMetrics.Measure("A\r\nB\nC"));
        Assert.Equal(24.0, RenderTextMetrics.Width("AAAA\nBB", 10, 0.6), 9);
        Assert.Equal(20.0, RenderTextMetrics.Height("AAAA\nBB", 10), 9);
    }

    [Fact]
    public void Index_HitAndBox_MultilineUsesMaxLineWidthAndFullHeight()
    {
        var item = new RenderItem(RenderKind.Text, new[] { (0.0, 0.0) }, "0", 0xFFFFFF,
            "AAAA\nBB", 10, 0, "t1");
        var index = new RenderItemIndex(new[] { item });

        Assert.Equal(0, index.FirstHit(1, 1, 0));
        Assert.Equal(0, index.FirstHit(10, 15, 0)); // 第二行区域（旧单行盒 y<=10 会漏）
        Assert.Null(index.FirstHit(25, 5, 0));       // 超过最长行宽 4×10×0.6=24（旧总长 7 会把 \n 算宽）
    }
}
