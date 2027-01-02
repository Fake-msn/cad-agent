using System.Text;

namespace CadAgent.Core;

/// <summary>单幅面出图目标：像素尺寸按幅面外接矩形等比放大（宽固定，高四舍五入去远离零）。</summary>
public sealed record SheetExportTarget(
    string SheetId, string FileName, double MinX, double MinY, double MaxX, double MaxY, int WidthPx, int HeightPx);

/// <summary>出图版拆分规划（纯函数）：Fig边框幅面 → 导出文件名/像素尺寸；退化幅面跳过；重名去重。</summary>
public static class SheetExportPlanner
{
    public const int DefaultWidthPx = 2400;
    public const int MaxWidthPx = 8000;

    /// <summary>按比例换算后的像素高度上限；超过者视为异常瘦高幅面，直接跳过（防 OOM）。</summary>
    public const int MaxHeightPx = 16000;

    public static IReadOnlyList<SheetExportTarget> Plan(IReadOnlyList<SheetRecord>? sheets, int widthPx)
    {
        if (widthPx < 1) throw new ArgumentOutOfRangeException(nameof(widthPx));
        var result = new List<SheetExportTarget>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SheetRecord sheet in sheets ?? Array.Empty<SheetRecord>())
        {
            var (minX, minY, maxX, maxY) = sheet.FrameBounds;
            double w = maxX - minX, h = maxY - minY;
            if (!(w > 0) || !(h > 0) || !double.IsFinite(w) || !double.IsFinite(h)) continue;
            double scaledHeight = widthPx * (h / w);
            if (!(scaledHeight <= MaxHeightPx)) continue;
            int heightPx = (int)Math.Round(scaledHeight, MidpointRounding.AwayFromZero);
            if (heightPx < 1) heightPx = 1;
            string stem = Sanitize(string.IsNullOrWhiteSpace(sheet.Number) ? sheet.Name : sheet.Number!, sheet.SheetId);
            string name = stem;
            int n = 2;
            while (!used.Add(name)) name = $"{stem}-{n++}";
            result.Add(new SheetExportTarget(sheet.SheetId, name + ".png", minX, minY, maxX, maxY, widthPx, heightPx));
        }
        return result;
    }

    private static string Sanitize(string raw, string sheetId)
    {
        string s = string.IsNullOrWhiteSpace(raw) ? sheetId : raw.Trim();
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s)
            sb.Append(ch is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' || char.IsControl(ch) ? '_' : ch);
        string r = sb.ToString().Trim('.', ' ');
        return r.Length == 0 ? "sheet" : r;
    }
}
