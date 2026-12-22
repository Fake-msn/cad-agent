using System.Diagnostics;
using System.Text.RegularExpressions;

namespace CadAgent.Adapters.Acad;

/// <summary>
/// 启动崩溃取证（2026-12-23 tch_public.arx 崩溃分析处理意见 #2）：附着中止（本方进程崩溃退出）
/// 时收集进程事实（PID/起止时间/退出码+常见码名）与 Windows 事件 1000 快照，随异常消息进测试输出。
/// 只在失败路径调用；全部读取 best-effort（fake/已释放句柄一律降级为「未知」，绝不影响主异常）。
/// </summary>
internal static class StartupCrashForensics
{
    /// <summary>事件快照读取缝（单测注入；默认 wevtutil 查 Application 最近 5 条事件 1000）。</summary>
    internal static Func<string, string?> EventSnapshotReader = DefaultEventSnapshot;

    /// <summary>聚合取证行：进程事实 + 事件快照（单行，供异常消息追加）。</summary>
    internal static string CollectSafe(Process proc)
    {
        int? pid = null;
        DateTime? start = null, exit = null;
        int? code = null;
        string exe;
        try { pid = proc.Id; } catch { /* 未启动/句柄已释放 */ }
        try { exe = proc.ProcessName + ".exe"; } catch { exe = "acad.exe"; }
        try { start = proc.StartTime; } catch { /* 同上 */ }
        try { exit = proc.ExitTime; code = proc.ExitCode; } catch { /* 未退出/句柄已释放 */ }
        return Format(pid, start, exit, code, BuildSnapshot(exe));
    }

    /// <summary>事件快照（best-effort）：读取失败/无记录均降级文案，不抛。</summary>
    internal static string BuildSnapshot(string exeName)
    {
        try
        {
            string? s = EventSnapshotReader(exeName);
            return string.IsNullOrEmpty(s) ? "事件快照: 无记录" : s;
        }
        catch (Exception ex) { return "事件快照不可用: " + ex.Message; }
    }

    /// <summary>取证行格式（纯函数）：任何事实缺失→「未知」，绝不抛。</summary>
    internal static string Format(int? pid, DateTime? start, DateTime? exit, int? exitCode, string? snapshot)
    {
        string code = exitCode is int c
            ? $"0x{c:X8}（{DescribeExitCode(c)}）"
            : "未知";
        return $"PID={pid?.ToString() ?? "未知"} 启动={Fmt(start)} 退出={Fmt(exit)} 退出码={code} " +
               (string.IsNullOrEmpty(snapshot) ? "事件快照: 无记录" : snapshot);
    }

    private static string Fmt(DateTime? t) => t?.ToString("yyyy-MM-dd HH:mm:ss") ?? "未知";

    /// <summary>常见退出码名（纯函数）：0=正常；崩溃码取 Windows NTSTATUS 习惯名；其余未知。</summary>
    internal static string DescribeExitCode(int code) => code switch
    {
        0 => "正常退出",
        unchecked((int)0xC0000005) => "ACCESS_VIOLATION",
        unchecked((int)0xE0434352) => "CLR 托管异常",
        unchecked((int)0xC00000FD) => "STACK_OVERFLOW",
        unchecked((int)0xC0000409) => "FAST_FAIL",
        unchecked((int)0xC0000417) => "INVALID_PARAMETER",
        _ => "未知",
    };

    /// <summary>默认事件快照：wevtutil 查 Application 最近 5 条「Application Error/1000」，
    /// 取含目标 exe 名的最近一块（纯文本分块）截 600 字。失败/超时返回 null（上层降级）。</summary>
    private static string? DefaultEventSnapshot(string exeName)
    {
        try
        {
            var psi = new ProcessStartInfo("wevtutil")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("qe");
            psi.ArgumentList.Add("Application");
            psi.ArgumentList.Add("/q:*[System[Provider[@Name='Application Error'] and EventID=1000]]");
            psi.ArgumentList.Add("/c:5");
            psi.ArgumentList.Add("/rd:true");
            psi.ArgumentList.Add("/f:text");
            using var p = Process.Start(psi);
            if (p == null) return null;
            string output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(5000))
            {
                try { p.Kill(); } catch { /* best-effort */ }
                return "事件快照: 查询超时";
            }
            foreach (var block in output.Split("Event[", StringSplitOptions.None).Skip(1))
            {
                if (!block.Contains(exeName, StringComparison.OrdinalIgnoreCase)) continue;
                string t = Regex.Replace(block, @"\s+", " ").Trim();
                return t.Length > 600 ? t[..600] + "…" : t;
            }
            return null;
        }
        catch { return null; }
    }
}
