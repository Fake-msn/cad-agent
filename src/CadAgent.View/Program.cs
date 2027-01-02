using Avalonia;

namespace CadAgent.View;

/// <summary>
/// 入口（计划4 T1）：--drawing 必需（缺失→stderr + exit 1）；--project 默认 cwd。
/// T10：--skill 可重复（出现序）→ App → MainViewModel.SkillDirs →
/// Issues/Adjudication/Semantic 接线（包校验在 View 内降级为行内错误，不崩 UI）。
/// AppBuilder code-driven（无 XAML）；解析结果经 App 构造函数传入（无静态可变状态）。
/// </summary>
internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // 视觉接线 T3：--vision-scan headless 入口先于窗口分支（无 AppBuilder/窗口生命周期；
        // CLI semantic scan --vision 经独立进程 relay 拉起，stdout UTF-8 供 relay 读取）。
        if (args.Contains("--vision-scan"))
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            // I-1（Task3 复审）：扫描 headless 入口与 MainViewModel 同口径读 env CADAGENT_RENDER_CONFIG
            // （未设 → 默认零变化；载入 fail-open），注入瓦片快照 provider。
            return VisionScanMode.Run(args, Console.Out, Console.Error,
                null, null,
                CadAgent.View.Rendering.RenderOptions.Load(
                    Environment.GetEnvironmentVariable("CADAGENT_RENDER_CONFIG")).Options);
        }
        // 视觉补盲 T8：--vision-graphic headless 入口（--vision-scan 同口径先于窗口分支；
        // CLI relate extract --vision 经独立进程 relay 拉起，stdout UTF-8 供 relay 读取）。
        if (args.Contains("--vision-graphic"))
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            // I-1（VisionScanMode 同口径）：headless 入口与 MainViewModel 同口径读 env CADAGENT_RENDER_CONFIG
            // （未设 → 默认零变化；载入 fail-open），注入瓦片快照 provider。
            return VisionGraphicMode.Run(args, Console.Out, Console.Error,
                null, null,
                CadAgent.View.Rendering.RenderOptions.Load(
                    Environment.GetEnvironmentVariable("CADAGENT_RENDER_CONFIG")).Options);
        }
        // G6-1①：--sheet-export headless 入口（逐幅面出图 PNG；--vision-scan 同口径先于窗口分支，
        // CLI sheet export 经独立进程 relay 拉起，stdout UTF-8 供 relay 读取）。
        if (args.Contains("--sheet-export"))
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            // I4（VisionScanMode/VisionGraphicMode 同口径）：headless 入口与 MainViewModel 同口径读 env
            // CADAGENT_RENDER_CONFIG（未设 → 默认零变化；载入 fail-open），注入出图快照 provider。
            return SheetExportMode.Run(args, Console.Out, Console.Error,
                null, null,
                CadAgent.View.Rendering.RenderOptions.Load(
                    Environment.GetEnvironmentVariable("CADAGENT_RENDER_CONFIG")).Options);
        }
        string? drawing = GetOption(args, "--drawing");
        if (drawing is null)
        {
            Console.Error.WriteLine("用法: CadAgent.View --drawing <file> [--project <dir>] [--skill <dir>...]");
            return 1;
        }
        string project = GetOption(args, "--project") ?? Directory.GetCurrentDirectory();
        IReadOnlyList<string> skillDirs = GetOptionValues(args, "--skill");
        return AppBuilder.Configure(() => new App(drawing, project, skillDirs))
            .UsePlatformDetect()
            .WithInterFont()
            .StartWithClassicDesktopLifetime(args);
    }

    private static string? GetOption(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    /// <summary>
    /// 可重复选项的全部值（按出现序；T10 --skill 直通）——与 CLI GetOptionValues
    /// 同口径：尾随无值选项忽略。
    /// </summary>
    internal static IReadOnlyList<string> GetOptionValues(string[] args, string name)
    {
        var values = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] != name) continue;
            if (i + 1 < args.Length) values.Add(args[i + 1]);
        }
        return values;
    }
}
