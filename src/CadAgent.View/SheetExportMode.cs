using System.Globalization;
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Tarch;
using CadAgent.Data.Vision;
using CadAgent.View.Rendering;

namespace CadAgent.View;

/// <summary>
/// G6-1①：--sheet-export headless 入口（先于窗口 AppBuilder；--vision-scan/--vision-graphic 同口径）。
/// 逐幅面（<see cref="SheetExportPlanner.Plan"/>）→ RenderSnapshotProvider.RenderPng → PNG 写盘 → stdout JSON。
/// 契约：
/// ① 文件名/像素尺寸只由规划层（纯函数）决定，本入口不重算；
/// ② RenderPng 原样透传幅面 FrameBounds（RenderSnapshotProvider 按 rect==sheet.FrameBounds 判 CropToFrame，
///   重算/舍入会静默降级为几何相交裁剪）；
/// ③ 单幅面渲染失败（异常，含布局幅面缺视口）→ 整批中止：异常上抛至 Run 统一 catch → stderr + exit 1，
///   已写文件保留（不清理、不静默跳过续产半成品）；
/// ④ stdout JSON：camelCase + 中文不转义（JavaScriptEncoder.UnsafeRelaxedJsonEscaping），消费方按字面读文件名；
///   始终含 `skipped` 字段（`[{sheetId,name,reason}]`，无跳过则 `[]`）；
/// ⑤ 跳过必须报出（不得静默）：退化/超预算幅面进 skipped（原因带数字依据）+ stderr 每幅面一行
///   `跳过幅面 {sheetId}（{name}）：{reason}` + 汇总一行 `共跳过 N 个幅面（详见 skipped）`；退出码 2=有跳过
///   （部分成功，已导出文件保留写出；全部跳过同样 2：sheets 空、skipped 非空）；
///   零幅面（sheets 为空列表，无幅面可导出）→ 退出码 0 且 skipped 为 `[]`（无跳过 ≠ 失败，与「全部跳过=2」区分）；
/// ⑥ 像素预算：单张导出图 W×H ≤ max-pixels（默认 64,000,000 px ≈ RGBA 位图 256 MiB，编码/绘制期间可能同时
///   存在 1–2 份、峰值约 512 MiB；`--max-pixels` 可覆盖）；不存在魔数高度上限；
/// ⑦ 异常兜底：stderr + exit 1，不崩进程栈，也不静默返回 0；`ex.Message` 为空时以 `ex.GetType().Name` 兜底；
/// ⑧ 用法校验：`--width` / `--max-pixels` 旗标存在但缺值（在末尾无后继）、空串、或 `NumberStyles.None`
///   解析失败（拒绝 `+100` / 负数 / 小数）→ 用法错误 + exit 1（先于一切副作用）。
/// </summary>
internal static class SheetExportMode
{
    // stdout JSON 契约（VisionGraphicMode/Cli SemanticJsonOpts 同口径）：camelCase + 中文按字面。
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>单幅面出图条目（camelCase 策略产出 sheetId/file/width/height 字段名）。</summary>
    private sealed record SheetExportItem(string SheetId, string File, int Width, int Height);

    /// <summary>被跳过幅面条目（camelCase 策略产出 sheetId/name/reason 字段名）。</summary>
    private sealed record SheetExportSkipItem(string SheetId, string Name, string Reason);

    /// <summary>
    /// 入口：exit 0=全部幅面出图完成（stdout 输出结果 JSON；零幅面亦 0 且 skipped 为 []）；
    /// exit 2=有跳过（部分成功，已导出文件已写出）；exit 1=用法/--width/--max-pixels 非法或缺值/渲染异常。
    /// `--width` / `--max-pixels` 旗标存在但无值（在末尾）或空串 → 用法错误 + 1（不得静默回落默认值）；
    /// 两者用 <see cref="NumberStyles.None"/> 解析（拒绝 `+100` / 负数 / 小数）。
    /// providerOverride/sessionOverride 仅测试注入（fake 不渲染、不触 Avalonia 平台）。
    /// renderOptions（I4，VisionScanMode/VisionGraphicMode 同口径）：生产入口传 env CADAGENT_RENDER_CONFIG
    /// 载入结果；null → RenderOptions.Default（默认零变化）。
    /// </summary>
    public static int Run(string[] args, TextWriter stdout, TextWriter stderr,
        IRenderSnapshot? providerOverride = null, DrawingSession? sessionOverride = null,
        RenderOptions? renderOptions = null)
    {
        string? drawing = GetOption(args, "--drawing");
        string? outDir = GetOption(args, "--out");
        if (drawing is null || outDir is null)
        {
            stderr.WriteLine("用法: CadAgent.View --sheet-export --drawing <file> --out <dir> [--project <dir>] [--width <像素宽>] [--max-pixels <像素数>]");
            return 1;
        }
        // M1：--width 合法性由本入口校验（CLI 只透传）；用法错误先于一切副作用（不建目录不加载会话）。
        int width = SheetExportPlanner.DefaultWidthPx;
        if (TryGetOption(args, "--width", out string? widthRaw))
        {
            if (widthRaw is null)
            {
                // 旗标在末尾无值：不得静默回落默认宽，报缺值用法错误。
                stderr.WriteLine("用法: --width 缺少取值（须为 1.." + SheetExportPlanner.MaxWidthPx + " 的整数）");
                return 1;
            }
            if (!int.TryParse(widthRaw, NumberStyles.None, CultureInfo.InvariantCulture, out width)
                || width < 1 || width > SheetExportPlanner.MaxWidthPx)
            {
                stderr.WriteLine($"用法: --width 须为 1..{SheetExportPlanner.MaxWidthPx} 的整数（收到: {widthRaw}）");
                return 1;
            }
        }
        // --max-pixels 同口径：正整数（NumberStyles.None 拒绝符号/小数/空串），不合法 → 用法 + 1（先于一切副作用）。
        long maxPixels = SheetExportPlanner.DefaultMaxPixels;
        if (TryGetOption(args, "--max-pixels", out string? maxPixelsRaw))
        {
            if (maxPixelsRaw is null)
            {
                stderr.WriteLine("用法: --max-pixels 缺少取值（须为正整数）");
                return 1;
            }
            if (!long.TryParse(maxPixelsRaw, NumberStyles.None, CultureInfo.InvariantCulture, out maxPixels)
                || maxPixels < 1)
            {
                stderr.WriteLine($"用法: --max-pixels 须为正整数（收到: {maxPixelsRaw}）");
                return 1;
            }
        }
        string project = GetOption(args, "--project") ?? Directory.GetCurrentDirectory();
        try
        {
            // 会话加载：census 侧车不参与出图（本次不重算未解析覆盖率），TCH overlay 侧车按项目目录加载
            // （MainViewModel/CLI LoadWithCensus 同口径，fail-closed 缺省 Empty）。
            DrawingSession session = sessionOverride ?? DrawingSession.Load(drawing,
                persisted: null, trustEmptySource: false,
                persistedTch: TchOverlayStore.Load(project, drawing));
            IRenderSnapshot provider = providerOverride ?? new RenderSnapshotProvider(session, renderOptions);
            return RunWithSheets(session.Sheets, outDir, width, provider, stdout, stderr, maxPixels);
        }
        catch (Exception ex)
        {
            // 异常兜底（I3）：单幅面失败整批中止——已写文件保留，stderr 报错不吞；
            // Message 为空（自定义异常）时以类型名兜底，不写空行误导。
            stderr.WriteLine(string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// 出图主体（I8：测试直测本方法，不造 DXF 图框夹具——普通 DXF 只得默认幅面 S0）：
    /// Plan → 逐幅面 RenderPng → 写 PNG → stdout JSON（含 skipped）。
    /// 异常（含单幅面渲染失败）不在此吞——上抛至调用方中止整批（已写文件保留），不静默跳过续跑。
    /// 退出码：0=全部导出（含零幅面：sheets 空、skipped 空数组 `[]`，无跳过不是失败）；
    /// 2=有跳过（部分成功，已导出文件写出；全部跳过亦为 2：sheets 空、skipped 非空）。
    /// maxPixels（--max-pixels 透传；默认 64,000,000 px）决定像素预算，超预算幅面进 skipped（带数字依据）。
    /// 跳过必须可观察：进 stdout skipped（带数字依据）+ stderr 每幅面一行 + 汇总一行，不静默丢弃。
    /// </summary>
    internal static int RunWithSheets(IReadOnlyList<SheetRecord> sheets, string outDir, int widthPx,
        IRenderSnapshot provider, TextWriter stdout, TextWriter stderr,
        long maxPixels = SheetExportPlanner.DefaultMaxPixels)
    {
        SheetExportPlan plan = SheetExportPlanner.Plan(sheets, widthPx, maxPixels);
        // 跳过先报出（stderr）：即使后续渲染异常中止整批，跳过也已留痕。
        var skippedItems = new List<SheetExportSkipItem>(plan.Skipped.Count);
        foreach (SheetExportSkip s in plan.Skipped)
        {
            skippedItems.Add(new SheetExportSkipItem(s.SheetId, s.Name, s.Reason));
            stderr.WriteLine($"跳过幅面 {s.SheetId}（{s.Name}）：{s.Reason}");
        }
        if (skippedItems.Count > 0)
            stderr.WriteLine($"共跳过 {skippedItems.Count} 个幅面（详见 skipped）");
        Directory.CreateDirectory(outDir);
        var items = new List<SheetExportItem>(plan.Targets.Count);
        foreach (SheetExportTarget t in plan.Targets)
        {
            // I3：原样透传幅面 FrameBounds（不重算不舍入）——否则 CropToFrame 判等失败。
            byte[] png = provider.RenderPng(t.SheetId, (t.MinX, t.MinY, t.MaxX, t.MaxY), t.WidthPx, t.HeightPx);
            File.WriteAllBytes(Path.Combine(outDir, t.FileName), png);
            items.Add(new SheetExportItem(t.SheetId, t.FileName, t.WidthPx, t.HeightPx));
        }
        stdout.WriteLine(JsonSerializer.Serialize(new { outDir, sheets = items, skipped = skippedItems }, JsonOpts));
        return skippedItems.Count > 0 ? 2 : 0;
    }

    private static string? GetOption(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>
    /// 带存在性区分的选项读取：返回 false=旗标不存在；true 时 value 为后继值或 null（旗标在末尾无值）。
    /// 用于 --width/--max-pixels：缺值须报用法错误，不得与「未给出」混淆而静默回落默认值。
    /// </summary>
    private static bool TryGetOption(string[] args, string name, out string? value)
    {
        int i = Array.IndexOf(args, name);
        value = i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        return i >= 0;
    }
}
