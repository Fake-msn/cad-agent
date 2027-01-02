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
    /// ① 缺子命令/非 export/缺 --drawing/--out → 用法 + exit 1（不拉起进程）；未知子命令先报
    ///   `未知子命令: {sub}` 再给用法（缺子命令只给用法）；
    /// ② --drawing/--out 用 GetOption + 显式用法守卫（不用会抛 ArgumentException 的 RequireOption）；
    /// ③ --project 写死为 agentDir 的父目录全路径（C5；VisionScanRelay/RelateExtract 先例）；
    /// ④ --width/--max-pixels 只透传（不改写不校验）：旗标存在但无值 → 传空串（由 View 报用法错误，
    ///   不再因 `{ Length: > 0 }` 静默忽略）；缺省不传（View 取默认）；
    /// ⑤ View 退出码透传（含 2=有跳过、部分成功）：非 0 → View stdout（若有，如 exit 2 的结构化 skipped
    ///   JSON）照写 CLI stdout + stderr 转发 + 原样返回 Code；0 → stdout 原样写回 + View stderr 非空则转发；
    /// ⑥ Process.Start 失败 → 中文原因写 stderr + exit 1（不崩栈）。
    /// </summary>
    private static int Sheet(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 2)
        {
            stderr.WriteLine(SheetExportUsage);
            return 1;
        }
        if (positional[1] != "export")
        {
            stderr.WriteLine($"未知子命令: {positional[1]}");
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
        // 旗标存在性区分：无值（末尾）/空串均传空串给 View 报用法错误（不再静默忽略）。
        if (TryReadRelayOption(args, "--width", out string width)) { gargs.Add("--width"); gargs.Add(width); }
        if (TryReadRelayOption(args, "--max-pixels", out string maxPixels)) { gargs.Add("--max-pixels"); gargs.Add(maxPixels); }
        var (code, outText, errText) = RunSheetExport(gargs.ToArray());
        if (code != 0)
        {
            // 非 0（含 2=有跳过）：结构化 skipped JSON（若有）写回 CLI stdout 使边界可见，stderr 转发，原码返回。
            if (!string.IsNullOrEmpty(outText)) stdout.Write(outText);
            stderr.WriteLine(string.IsNullOrWhiteSpace(errText) ? $"sheet export 失败（exit {code}）" : errText.Trim());
            return code;
        }
        // 成功：View stdout（单行 JSON）原样写回，不重排不截断；View stderr 非空则转发（不静默吞）。
        if (!string.IsNullOrEmpty(errText)) stderr.Write(errText);
        stdout.Write(outText);
        return 0;
    }

    /// <summary>
    /// 透传选项读取：返回 true=旗标存在，value 为后继值；旗标在末尾无值或后继为空串 → value=""（交给 View 报用法错误）。
    /// 与 GetOption 的区别：区分「未给出」（false）与「给出但无值/空串」（true + ""）。
    /// </summary>
    private static bool TryReadRelayOption(string[] args, string name, out string value)
    {
        int i = Array.IndexOf(args, name);
        value = i >= 0 && i + 1 < args.Length ? args[i + 1] : "";
        return i >= 0;
    }

    /// <summary>
    /// 拉起 View 进程执行 --sheet-export（VisionGraphic 同口径：BuildVisionScanArgs 加引号装配 +
    /// 双异步读防 stderr 缓冲满了死锁 + UTF-8 重定向）。I7：View 程序集缺失守卫；
    /// Process.Start 失败（含返回 null）包成中文原因返回 (1, "", 原因) → CLI stderr 报出并 exit 1。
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
        System.Diagnostics.Process proc;
        try
        {
            proc = System.Diagnostics.Process.Start(psi)
                ?? throw new InvalidOperationException("Process.Start 返回 null");
        }
        catch (Exception ex)
        {
            // 中文异常语义（CommandRouter.cs VisionScanRelay 先例）：原因写 stderr 由调用方返回 1。
            return (1, "", FormatSheetStartFailure(ex));
        }
        using (proc)
        {
            var o = proc.StandardOutput.ReadToEndAsync();
            var e = proc.StandardError.ReadToEndAsync();
            proc.WaitForExit();
            return (proc.ExitCode, o.GetAwaiter().GetResult(), e.GetAwaiter().GetResult());
        }
    }

    /// <summary>View 进程启动失败消息：单前缀（throw 只带裸因由）；Message 空白时兜底类型名，不悬空 `: `。</summary>
    internal static string FormatSheetStartFailure(Exception ex)
    {
        string reason = string.IsNullOrWhiteSpace(ex.Message) ? ex.GetType().Name : ex.Message;
        return $"View 进程启动失败: {reason}";
    }
}
