namespace CadAgent.Cli;

public static partial class CommandRouter
{
    // 用法文案（缺参/未知子命令守卫与 Usage 行同口径；--width/--max-pixels 合法性由 View 校验，CLI 只透传）。
    private const string SheetExportUsage =
        "用法: cadagent sheet export --drawing <图纸> --out <输出目录> [--width <像素宽>] [--max-pixels <像素数>] [--project <项目目录>]";

    /// <summary>
    /// 测试缝：G6-1① sheet export 出图版 relay（生产 null → 拉起 View dll 进程
    /// `dotnet CadAgent.View.dll --sheet-export ...`，stdout/stderr UTF-8）。与 VisionGraphicRunnerForTests 同口径。
    /// </summary>
    internal static Func<string[], (int Code, string Stdout, string Stderr)>? SheetExportRunnerForTests;

    /// <summary>
    /// G6-1①：`sheet export --drawing <file> --out <dir> [--width <px>] [--max-pixels <px数>] [--project <dir>]`。
    /// 幅面规划/渲染/JSON 全在 View 进程（SheetExportMode.Run）；CLI 只做参数守卫 + relay：
    /// ① 缺子命令/非 export/缺 --drawing/--out → 用法 + exit 1（不拉起进程）；
    /// ② --drawing/--out 用 GetOption + 显式用法守卫（不用会抛 ArgumentException 的 RequireOption）；
    /// ③ --project 写死为 agentDir 的父目录全路径（C5；VisionScanRelay/RelateExtract 先例）；
    /// ④ --width/--max-pixels 只透传（有则原样传，不改写不校验），合法性由 View 校验（M2）；
    /// ⑤ View 退出码透传（含 2=有跳过、部分成功）：非 0 → stderr 转发 + 原样返回 Code；0 → stdout 原样写回。
    /// </summary>
    private static int Sheet(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 2 || positional[1] != "export")
        {
            stderr.WriteLine(SheetExportUsage);
            return 1;
        }
        string? drawing = GetOption(args, "--drawing");
        string? outDir = GetOption(args, "--out");
        if (string.IsNullOrEmpty(drawing) || string.IsNullOrEmpty(outDir))
        {
            stderr.WriteLine(SheetExportUsage);
            return 1;
        }
        // C5：--project 传 agentDir 的父目录（= 项目根全路径），--width/--max-pixels 缺省不传（View 取默认）。
        var gargs = new List<string>
        {
            "--sheet-export", "--drawing", drawing, "--out", outDir,
            "--project", Path.GetDirectoryName(Path.GetFullPath(agentDir))!,
        };
        if (GetOption(args, "--width") is { Length: > 0 } width) { gargs.Add("--width"); gargs.Add(width); }
        if (GetOption(args, "--max-pixels") is { Length: > 0 } maxPixels) { gargs.Add("--max-pixels"); gargs.Add(maxPixels); }
        var (code, outText, errText) = RunSheetExport(gargs.ToArray());
        if (code != 0)
        {
            stderr.WriteLine(string.IsNullOrWhiteSpace(errText) ? $"sheet export 失败（exit {code}）" : errText.Trim());
            return code;
        }
        // 成功：View stdout（单行 JSON）原样写回，不重排不截断。
        stdout.Write(outText);
        return 0;
    }

    /// <summary>
    /// 拉起 View 进程执行 --sheet-export（VisionGraphic 同口径：BuildVisionScanArgs 加引号装配 +
    /// 双异步读防 stderr 缓冲满了死锁 + UTF-8 重定向）。I7：View 程序集缺失守卫。
    /// </summary>
    private static (int Code, string Stdout, string Stderr) RunSheetExport(string[] gargs)
    {
        if (SheetExportRunnerForTests is { } fake) return fake(gargs);
        string viewDll = Path.Combine(AppContext.BaseDirectory, "CadAgent.View.dll");
        if (!File.Exists(viewDll)) return (1, "", $"未找到视图程序集: {viewDll}");
        var psi = new System.Diagnostics.ProcessStartInfo("dotnet", BuildVisionScanArgs(viewDll, gargs))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        using var proc = System.Diagnostics.Process.Start(psi)!;
        var o = proc.StandardOutput.ReadToEndAsync();
        var e = proc.StandardError.ReadToEndAsync();
        proc.WaitForExit();
        return (proc.ExitCode, o.GetAwaiter().GetResult(), e.GetAwaiter().GetResult());
    }
}
