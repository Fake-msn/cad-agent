using System.Runtime.InteropServices;
using System.Text;

namespace CadAgent.Adapters.Acad;

public sealed record DialogDecision(bool IsWhitelisted, bool ShouldClickYes, string Reason);

/// <summary>
/// 弹框白名单（spec 不变量 6）：仅两类自动应答，其余一律不点、留证降级。
/// 判定是纯函数（可单测）；Win32 扫描/点击在 ExplodeDialogResponder。
/// </summary>
public static class ExplodeDialogPolicy
{
    private const string DrawOrderMarker = "忽略绘图次序";
    private const string SaveMarker = "是否将改动保存到";

    public static DialogDecision Decide(string title, IReadOnlyList<string> staticTexts)
    {
        var joined = string.Join(" ", staticTexts);
        if (joined.Contains(DrawOrderMarker, StringComparison.Ordinal))
            return new DialogDecision(true, true, "绘图次序警告 → 是（性能无损，侦察实证）");
        if (joined.Contains(SaveMarker, StringComparison.Ordinal))
            return new DialogDecision(true, true, "保存确认 → 是（存工作副本，原件不动）");
        return new DialogDecision(false, false,
            $"未知弹框不点: title='{title}' text='{joined}'");
    }
}

public static class ExplodeDialogResponder
{
    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr h, EnumProc cb, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool fAttach);
    [DllImport("user32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int nCmdShow);

    /// <summary>
    /// 把弹框置前台（复核实测：Windows 前台锁下后台进程 SetForegroundWindow 可静默失败）：
    /// 先直试；失败则 AttachThreadInput 附到当前前台线程再试（附后还原）。
    /// </summary>
    private static bool TryBringToForeground(IntPtr h)
    {
        if (SetForegroundWindow(h) && GetForegroundWindow() == h) return true;
        IntPtr fg = GetForegroundWindow();
        uint fgThread = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out _);
        uint cur = GetCurrentThreadId();
        bool attached = false;
        try
        {
            if (fgThread != 0 && fgThread != cur) attached = AttachThreadInput(cur, fgThread, true);
            ShowWindow(h, 5);   // SW_SHOW
            BringWindowToTop(h);
            SetForegroundWindow(h);
            Thread.Sleep(80);
            return GetForegroundWindow() == h;
        }
        finally
        {
            if (attached) AttachThreadInput(cur, fgThread, false);
        }
    }
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint f, uint dx, uint dy, uint d, IntPtr e);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int L, T, R, B; }

    /// <summary>
    /// 扫描目标进程的可见 #32770 弹框：白名单命中 → 鼠标点「是」（侦察实证：BM_CLICK/UIA Invoke 均无效，鼠标点击有效）；
    /// 未命中 → 记 unknown，**绝不点击**。
    /// </summary>
    public static void ScanAndAnswer(int processId, List<string> answered, List<string> unknown)
    {
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pid != (uint)processId || !IsWindowVisible(h)) return true;
            var cls = Text(h, GetClassNameW);
            if (cls != "#32770") return true;

            var title = Text(h, GetWindowTextW);
            var statics = new List<string>();
            IntPtr yesButton = IntPtr.Zero;
            EnumChildWindows(h, (h2, _) =>
            {
                var c2 = Text(h2, GetClassNameW);
                var t2 = Text(h2, GetWindowTextW);
                if (c2 == "Static" && !string.IsNullOrWhiteSpace(t2)) statics.Add(t2);
                if (c2 == "Button" && t2.StartsWith("是", StringComparison.Ordinal)) yesButton = h2;
                return true;
            }, IntPtr.Zero);

            var decision = ExplodeDialogPolicy.Decide(title, statics);
            if (!decision.IsWhitelisted) { unknown.Add(decision.Reason); return true; }
            if (yesButton == IntPtr.Zero) { unknown.Add($"白名单弹框无「是」按钮: {decision.Reason}"); return true; }

            // 2027-01-02 真机实测（AutoCAD 2017 绘图次序警告框）：弹框非前台时仅 SetCursorPos+mouse_event 点击不生效
            // （光标已到「是」中心但框不消失）；置前台后再点即关闭。
            // 复审 I3：置前台失败（Windows 前台锁）不得盲点屏幕坐标——可能点到用户其它窗口；失败即留证降级（unknown）。
            if (!TryBringToForeground(h))
            {
                unknown.Add("白名单弹框置前台失败，不点击: " + decision.Reason);
                return true;
            }
            Thread.Sleep(60);
            GetWindowRect(yesButton, out var r);
            SetCursorPos((r.L + r.R) / 2, (r.T + r.B) / 2);
            Thread.Sleep(150);
            mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);   // LEFTDOWN
            mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);   // LEFTUP
            answered.Add(decision.Reason);
            return true;
        }, IntPtr.Zero);
    }

    private static string Text(IntPtr h, Func<IntPtr, StringBuilder, int, int> getter)
    {
        var sb = new StringBuilder(512);
        getter(h, sb, sb.Capacity);
        return sb.ToString();
    }
}
