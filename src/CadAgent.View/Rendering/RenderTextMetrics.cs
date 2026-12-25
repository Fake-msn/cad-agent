namespace CadAgent.View.Rendering;

/// <summary>
/// 文本逻辑字盒度量（单行/多行统一口径）：按 \n 分行，宽取最长行（忽略 \r），
/// 高为行数×字高。与既有单行公式逐字一致（无换行时 lines=1、maxLen=Text.Length）。
/// </summary>
public static class RenderTextMetrics
{
    public static (int Lines, int MaxLineLength) Measure(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return (1, 0);
        }
        int lines = 1;
        int max = 0;
        int cur = 0;
        foreach (char c in text)
        {
            if (c == '\n')
            {
                lines++;
                if (cur > max) max = cur;
                cur = 0;
            }
            else if (c != '\r')
            {
                cur++;
            }
        }
        if (cur > max) max = cur;
        return (lines, max);
    }

    public static double Width(string? text, double textHeight, double widthPerHeight)
    {
        (_, int maxLineLength) = Measure(text);
        return maxLineLength * textHeight * widthPerHeight;
    }

    public static double Height(string? text, double textHeight)
    {
        (int lines, _) = Measure(text);
        return lines * textHeight;
    }

    /// <summary>
    /// 文本剔除边距（世界单位）：上升边距 = 1.2×字高 + (行数-1)×字高；右向边距 = 最长行宽。
    /// 单行无换行时与原 1.2×最大字高 / len×字高×0.6 同口径。
    /// </summary>
    public static (double Ascent, double Right) CullingMargins(
        IEnumerable<RenderItem> items, double widthPerHeight)
    {
        double maxAscent = 0, maxWidth = 0;
        foreach (RenderItem item in items)
        {
            if (item.Kind != RenderKind.Text) continue;
            double ascent = 1.2 * item.TextHeight
                + Math.Max(0, Measure(item.Text).Lines - 1) * item.TextHeight;
            if (ascent > maxAscent) maxAscent = ascent;
            double width = Width(item.Text, item.TextHeight, widthPerHeight);
            if (width > maxWidth) maxWidth = width;
        }
        return (maxAscent, maxWidth);
    }
}
