using System.Globalization;
using System.Text;

namespace CadAgent.Core;

/// <summary>单幅面出图目标：像素尺寸按幅面外接矩形等比放大（宽固定，高四舍五入去远离零）。</summary>
public sealed record SheetExportTarget(
    string SheetId, string FileName, double MinX, double MinY, double MaxX, double MaxY, int WidthPx, int HeightPx);

/// <summary>被跳过的幅面（原因必须带数字依据；不得静默）。</summary>
public sealed record SheetExportSkip(string SheetId, string Name, string Reason);

/// <summary>出图规划结果：可导出目标 + 被跳过幅面（含原因）。</summary>
public sealed record SheetExportPlan(IReadOnlyList<SheetExportTarget> Targets, IReadOnlyList<SheetExportSkip> Skipped);

/// <summary>出图版拆分规划（纯函数）：图框幅面 → 导出文件名/像素尺寸；退化/超预算幅面进 Skipped（带原因）；重名去重。</summary>
public static class SheetExportPlanner
{
    public const int DefaultWidthPx = 2400;
    public const int MaxWidthPx = 8000;

    /// <summary>单张导出图的像素数预算（W×H）。依据：RGBA 位图 4 B/px，64,000,000 px ≈ 256 MiB 单份位图
    /// （编码/绘制期间可能同时存在 1–2 份，峰值约 512 MiB）；可用 `--max-pixels` 覆盖。</summary>
    public const long DefaultMaxPixels = 64_000_000;

    public static SheetExportPlan Plan(IReadOnlyList<SheetRecord>? sheets, int widthPx, long maxPixels = DefaultMaxPixels)
    {
        if (widthPx < 1) throw new ArgumentOutOfRangeException(nameof(widthPx));
        if (maxPixels < 1) throw new ArgumentOutOfRangeException(nameof(maxPixels));
        var targets = new List<SheetExportTarget>();
        var skipped = new List<SheetExportSkip>();
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (SheetRecord sheet in sheets ?? Array.Empty<SheetRecord>())
        {
            var (minX, minY, maxX, maxY) = sheet.FrameBounds;
            double w = maxX - minX, h = maxY - minY;
            if (!(w > 0) || !(h > 0) || !double.IsFinite(w) || !double.IsFinite(h))
            {
                // 退化幅面：原因带原始 min/max 差（数字依据），不得静默丢弃。
                skipped.Add(new SheetExportSkip(sheet.SheetId, sheet.Name,
                    string.Format(CultureInfo.InvariantCulture,
                        "幅面边界退化（宽 {0:0.###} × 高 {1:0.###} 非正或非有限）", w, h)));
                continue;
            }
            double scaledHeight = widthPx * (h / w);
            // heightPx = AwayFromZero 取整后（极瘦高导致 double 溢出时饱和到 int.MaxValue，仍按超预算报出）。
            long heightPx = !double.IsFinite(scaledHeight) || scaledHeight >= int.MaxValue
                ? int.MaxValue
                : (long)Math.Round(scaledHeight, MidpointRounding.AwayFromZero);
            if (heightPx < 1) heightPx = 1;
            long pixels = (long)widthPx * heightPx;
            if (pixels > maxPixels)
            {
                // 超像素预算：原因带 widthPx×heightPx=pixels 与 maxPixels 数字依据。
                skipped.Add(new SheetExportSkip(sheet.SheetId, sheet.Name,
                    string.Format(CultureInfo.InvariantCulture,
                        "像素数超预算（{0}×{1}={2} > max-pixels {3}）", widthPx, heightPx, pixels, maxPixels)));
                continue;
            }
            string stem = Sanitize(string.IsNullOrWhiteSpace(sheet.Number) ? sheet.Name : sheet.Number!, sheet.SheetId);
            string name = stem;
            int n = 2;
            while (!used.Add(name)) name = $"{stem}-{n++}";
            targets.Add(new SheetExportTarget(sheet.SheetId, name + ".png", minX, minY, maxX, maxY, widthPx, (int)heightPx));
        }
        return new SheetExportPlan(targets, skipped);
    }

    /// <summary>Windows 保留设备名（大小写不敏感；落盘为同名文件会失败/异常重定向）。</summary>
    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static string Sanitize(string raw, string sheetId)
    {
        string s = string.IsNullOrWhiteSpace(raw) ? sheetId : raw.Trim();
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s)
            sb.Append(ch is '<' or '>' or ':' or '"' or '/' or '\\' or '|' or '?' or '*' || char.IsControl(ch) ? '_' : ch);
        string r = sb.ToString().Trim('.', ' ');
        if (r.Length == 0) return "sheet";
        // 保留设备名按 Windows 规则取首个 `.` 前段判定（大小写不敏感）→ 首段后追加下划线
        // （CON → CON_.png；CON.01 → CON_.01.png），其余分段原样保留；近似的 CON1/COM0、非首段 ABC.CON 不误改。
        int dot = r.IndexOf('.');
        string head = dot >= 0 ? r[..dot] : r;
        if (!ReservedDeviceNames.Contains(head)) return r;
        return dot >= 0 ? head + "_" + r[dot..] : r + "_";
    }
}
