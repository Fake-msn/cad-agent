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
/// ⑤ 异常兜底：stderr + exit 1，不崩进程栈，也不静默返回 0。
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

    /// <summary>
    /// 入口：exit 0=全部幅面出图完成（stdout 输出结果 JSON）；exit 1=用法/--width 非法/渲染异常。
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
            stderr.WriteLine("用法: CadAgent.View --sheet-export --drawing <file> --out <dir> [--project <dir>] [--width <像素宽>]");
            return 1;
        }
        // M1：--width 合法性由本入口校验（CLI 只透传）；用法错误先于一切副作用（不建目录不加载会话）。
        int width = SheetExportPlanner.DefaultWidthPx;
        string? widthRaw = GetOption(args, "--width");
        if (widthRaw is not null)
        {
            if (!int.TryParse(widthRaw, NumberStyles.Integer, CultureInfo.InvariantCulture, out width)
                || width < 1 || width > SheetExportPlanner.MaxWidthPx)
            {
                stderr.WriteLine($"用法: --width 须为 1..{SheetExportPlanner.MaxWidthPx} 的整数（收到: {widthRaw}）");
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
            return RunWithSheets(session.Sheets, outDir, width, provider, stdout);
        }
        catch (Exception ex)
        {
            // 异常兜底（I3）：单幅面失败整批中止——已写文件保留，stderr 报错不吞。
            stderr.WriteLine(ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// 出图主体（I8：测试直测本方法，不造 DXF 图框夹具——普通 DXF 只得默认幅面 S0）：
    /// Plan → 逐幅面 RenderPng → 写 PNG → stdout JSON。
    /// 异常（含单幅面渲染失败）不在此吞——上抛至调用方中止整批（已写文件保留），不静默跳过续跑。
    /// 显式契约：无幅面（sheets 为空或全部被 Plan 跳过）时 ok=true、stdout 输出空 `sheets:[]`、返回 0（exit 0），
    /// 不视为错误（与「退化/超高幅面静默跳过不产出」裁定一致）。
    /// </summary>
    internal static int RunWithSheets(IReadOnlyList<SheetRecord> sheets, string outDir, int widthPx,
        IRenderSnapshot provider, TextWriter stdout)
    {
        IReadOnlyList<SheetExportTarget> targets = SheetExportPlanner.Plan(sheets, widthPx);
        Directory.CreateDirectory(outDir);
        var items = new List<SheetExportItem>(targets.Count);
        foreach (SheetExportTarget t in targets)
        {
            // I3：原样透传幅面 FrameBounds（不重算不舍入）——否则 CropToFrame 判等失败。
            byte[] png = provider.RenderPng(t.SheetId, (t.MinX, t.MinY, t.MaxX, t.MaxY), t.WidthPx, t.HeightPx);
            File.WriteAllBytes(Path.Combine(outDir, t.FileName), png);
            items.Add(new SheetExportItem(t.SheetId, t.FileName, t.WidthPx, t.HeightPx));
        }
        stdout.WriteLine(JsonSerializer.Serialize(new { outDir, sheets = items }, JsonOpts));
        return 0;
    }

    private static string? GetOption(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
