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
    public void Measure_BoundaryInputs_CrNullTrailingAndRepeatedNewlines()
    {
        Assert.Equal((1, 2), RenderTextMetrics.Measure("AB\r"));
        Assert.Equal((1, 0), RenderTextMetrics.Measure(null));
        Assert.Equal((1, 0), RenderTextMetrics.Measure("\r"));
        Assert.Equal((2, 1), RenderTextMetrics.Measure("A\n"));
        Assert.Equal((3, 0), RenderTextMetrics.Measure("\n\n"));
        Assert.Equal((2, 4), RenderTextMetrics.Measure("AAAA\r\nBB"));
    }

    [Fact]
    public void CullingMargins_Multiline_IncludesExtraLinesAndLongestLine()
    {
        var items = new[]
        {
            new RenderItem(RenderKind.Text, new[] { (0.0, 0.0) }, "0", 0xFFFFFF, "AAAA\nBB", 10, 0, "m"),
            new RenderItem(RenderKind.Text, new[] { (0.0, 0.0) }, "0", 0xFFFFFF, "AB", 10, 0, "s"),
            new RenderItem(RenderKind.Line, new[] { (0.0, 0.0), (1.0, 1.0) }, "0", 0xFFFFFF, null, 0, 0, "l"),
        };

        (double ascent, double right) = RenderTextMetrics.CullingMargins(items, 0.6);

        Assert.Equal(22.0, ascent, 9); // 1.2×10 + (2-1)×10
        Assert.Equal(24.0, right, 9);  // 最长行 4×10×0.6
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
        Assert.Equal((0.0, 0.0, 24.0, 20.0), index.BoundsOf(0));
    }
}
