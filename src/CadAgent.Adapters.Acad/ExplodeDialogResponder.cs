using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace CadAgent.Adapters.Acad;

public sealed record DialogDecision(bool IsWhitelisted, bool ShouldClickYes, string Reason)
{
    /// <summary>非「是」类白名单按钮：按钮文本包含该子串即点击（如安全弹框的「加载一次」）。</summary>
    public string? ClickButtonText { get; init; }
}

/// <summary>
/// 弹框白名单（spec 不变量 6）：四类自动应答（绘图次序警告 / 保存确认 / 未签名可执行文件 / 图形修复）——
/// 其余一律不点、留证降级。
/// <para><b>C（2027-01-02）</b>：新增第三类「未签名的可执行文件」安全弹框——仅当弹框给出的文件路径
/// 位于**已配置天正 sys 目录**（<c>C:\Tangent\&lt;产品&gt;\sys*</c>）内才应答，按钮选「加载一次」
/// （最小授权：不持久化「始终加载」）；路径不可判定/不在允许目录 → 不点、留证降级。</para>
/// <para><b>第四类（2027-01-02 真机）</b>：AutoCAD「图形修复」弹框（标题含「图形修复」，仅「关闭」按钮）——
/// 上次异常/强制结束遗留的恢复列表，只读展示不写图纸；自动点「关闭」（测试/自启实例不需要保存恢复态）。</para>
/// <para><b>C 真机补读（2027-01-02）</b>：真实 AutoCAD 2017 安全弹框正文在 DirectUIHWND 内（无 Static 文本），
/// 由 <c>ExplodeDialogResponder.DialogTextReader</c>（UI Automation）补读后再判（见其注）。</para>
/// 判定是纯函数（可单测）；Win32/UIA 扫描与点击在 ExplodeDialogResponder。
/// </summary>
public static class ExplodeDialogPolicy
{
    private const string DrawOrderMarker = "忽略绘图次序";
    private const string SaveMarker = "是否将改动保存到";
    private const string UnsignedMarker = "未签名的可执行文件";
    private const string RecoveryMarker = "图形修复";
    private const string CloseButton = "关闭";
    private const string ChooseOnceButton = "加载一次";   // 最小授权：仅本次加载，不持久化

    public static DialogDecision Decide(
        string title, IReadOnlyList<string> staticTexts, IReadOnlyList<string>? allowedExeDirs = null)
    {
        var joined = string.Join(" ", staticTexts);
        if (joined.Contains(DrawOrderMarker, StringComparison.Ordinal))
            return new DialogDecision(true, true, "绘图次序警告 → 是（性能无损，侦察实证）");
        if (joined.Contains(SaveMarker, StringComparison.Ordinal))
            return new DialogDecision(true, true, "保存确认 → 是（存工作副本，原件不动）");
        if (title?.Contains(RecoveryMarker, StringComparison.Ordinal) == true)
            return new DialogDecision(true, false, "图形修复弹框（只读恢复列表，不写图纸）→ 关闭")
                { ClickButtonText = CloseButton };
        if (title?.Contains(UnsignedMarker, StringComparison.Ordinal) == true
            || joined.Contains(UnsignedMarker, StringComparison.Ordinal))
        {
            string? path = ExtractExecutablePath(staticTexts);
            if (path != null && allowedExeDirs is { Count: > 0 } && IsUnderAnyDir(path, allowedExeDirs))
                return new DialogDecision(true, false,
                    $"未签名可执行文件（已配置天正 sys 目录内）→ {ChooseOnceButton}: {path}")
                { ClickButtonText = ChooseOnceButton };
            return new DialogDecision(false, false,
                $"未签名可执行文件但路径不在允许目录/不可判定，不点: path='{path ?? "<不可判定>"}' text='{joined}'");
        }
        return new DialogDecision(false, false,
            $"未知弹框不点: title='{title}' text='{joined}'");
    }

    /// <summary>
    /// 由决策选按钮文本谓词：<see cref="DialogDecision.ClickButtonText"/> 优先（Contains，如「加载一次」；
    /// 「始终加载」不含该子串→不命中）；否则 <see cref="DialogDecision.ShouldClickYes"/> → 文本以「是」开头。
    /// 未白名单 → null（绝不点击）。纯函数，钉住「加载一次 vs 始终加载」安全边界。
    /// </summary>
    public static Func<string, bool>? ButtonSelector(DialogDecision decision)
    {
        if (!decision.IsWhitelisted) return null;
        if (decision.ClickButtonText != null)
        {
            string target = decision.ClickButtonText;
            return text => text.Contains(target, StringComparison.Ordinal);
        }
        if (decision.ShouldClickYes)
            return text => text.StartsWith("是", StringComparison.Ordinal);
        return null;
    }

    /// <summary>从静态文本里提取被问及的可执行文件路径（「位置:」行优先，其次任何 .arx 令牌）；不可判定→null。</summary>
    private static string? ExtractExecutablePath(IReadOnlyList<string> staticTexts)
    {
        foreach (var text in staticTexts)
        {
            foreach (var rawLine in (text ?? string.Empty).Split('\n'))
            {
                string line = rawLine.Trim();
                int idx = line.IndexOf("位置:", StringComparison.Ordinal);
                if (idx < 0) idx = line.IndexOf("位置：", StringComparison.Ordinal);
                if (idx < 0) continue;
                string p = line[(idx + 3)..].Trim().Trim('"');
                if (p.Length > 0) return p;
            }
        }
        foreach (var text in staticTexts)
        {
            foreach (var token in (text ?? string.Empty).Split(
                         new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string t = token.Trim().Trim('"');
                if (t.Length > 4 && t.Contains(':') && t.EndsWith(".arx", StringComparison.OrdinalIgnoreCase))
                    return t;
            }
        }
        return null;
    }

    private static bool IsUnderAnyDir(string path, IReadOnlyList<string> dirs)
    {
        // 归一化（复审 M2）：.. 段与 / 分隔符按真实路径语义比较；不可解析→fail-closed(false)。
        string norm;
        try { norm = Path.GetFullPath(path.Trim()).TrimEnd('\\', '/'); }
        catch { return false; }
        foreach (var d in dirs)
        {
            if (string.IsNullOrWhiteSpace(d)) continue;
            string dn;
            try { dn = Path.GetFullPath(d.Trim()).TrimEnd('\\', '/'); }
            catch { continue; }
            if (norm.Equals(dn, StringComparison.OrdinalIgnoreCase) ||
                norm.StartsWith(dn + "\\", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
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
    /// <b>C（2027-01-02）</b>：允许自动应答「未签名可执行文件」安全弹框的文件目录集合
    /// （缝：单测注入；默认＝已安装天正产品的 <c>&lt;root&gt;\*\sys*</c> 目录，root 默认 <c>C:\Tangent</c>
    /// 并叠加 <c>CADAGENT_TANGENT_ROOTS</c> 追加根）。目录外/不可判定 → 策略不白名单、不点击。
    /// <c>CADAGENT_TANGENT_ROOTS</c> 等价于「信任位置」配置（由当前用户控制，与 TRUSTEDPATHS 同级）；
    /// 根不存在/枚举失败 → 空集 fail-closed。
    /// </summary>
    internal static Func<IReadOnlyList<string>> SecurityDialogAllowedDirs = DefaultSecurityDialogAllowedDirs;

    // 允许目录枚举带 5s TTL 缓存（复审 I-5：看门狗每秒每弹框都枚举 C:\Tangent 磁盘开销）；
    // 缓存键含根列表（CADAGENT_TANGENT_ROOTS 变化即失效）。
    private static readonly object AllowedDirsCacheLock = new();
    private static (string Key, DateTime AtUtc, IReadOnlyList<string> Dirs)? _allowedDirsCache;

    internal static IReadOnlyList<string> DefaultSecurityDialogAllowedDirs()
    {
        try
        {
            var roots = new List<string> { @"C:\Tangent" };
            string? extra = Environment.GetEnvironmentVariable("CADAGENT_TANGENT_ROOTS");
            if (!string.IsNullOrWhiteSpace(extra))
                roots.AddRange(extra.Split(';', StringSplitOptions.RemoveEmptyEntries));
            string cacheKey = string.Join("|", roots);
            lock (AllowedDirsCacheLock)
            {
                if (_allowedDirsCache is { } cached && cached.Key == cacheKey
                    && (DateTime.UtcNow - cached.AtUtc).TotalSeconds < 5)
                    return cached.Dirs;
            }
            var dirs = new List<string>();
            foreach (string r in roots)
            {
                try
                {
                    if (!Directory.Exists(r)) continue;
                    foreach (string prod in Directory.EnumerateDirectories(r))
                        foreach (string sys in Directory.EnumerateDirectories(prod, "sys*"))
                            dirs.Add(sys);
                }
                catch { /* 单根不可枚举不影响其余根 */ }
            }
            lock (AllowedDirsCacheLock)
                _allowedDirsCache = (cacheKey, DateTime.UtcNow, dirs);
            return dirs;
        }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>
    /// <b>C 真机补读（2027-01-02）</b>：弹框正文读取缝（单测注入；默认走 UI Automation）。
    /// 真机实证：AutoCAD 2017「安全性 - 未签名的可执行文件」的正文（名称/位置/发布者…）在
    /// DirectUIHWND 内——EnumChildWindows + GetWindowTextW 只读得到按钮文本（无 Static 文本），
    /// 策略因此拿不到「位置:」行而永远不可判定。默认实现经 UIAutomation 读 ControlType.Text 的名称。
    /// 失败/异常 → 空表（fail-closed，不改变原判定）。
    /// </summary>
    internal static Func<IntPtr, IReadOnlyList<string>> DialogTextReader = DefaultReadDialogTexts;

    private static IReadOnlyList<string> DefaultReadDialogTexts(IntPtr hwnd) => UiaTextReader.ReadTexts(hwnd);

    /// <summary>
    /// 策略判定 + UIA 正文补读兜底（复审 I-4：可单测入口）：静态文本已白名单 → **不再调用** reader；
    /// 否则调用 <paramref name="readMore"/> 补读并合并后二次判定；reader 为 null/空/抛异常 → 保持原判定（fail-closed）。
    /// </summary>
    internal static DialogDecision DecideWithTextFallback(
        string title, IReadOnlyList<string> statics, IReadOnlyList<string> allowedDirs,
        Func<IReadOnlyList<string>>? readMore)
    {
        var decision = ExplodeDialogPolicy.Decide(title, statics, allowedDirs);
        if (decision.IsWhitelisted || readMore == null) return decision;
        IReadOnlyList<string> extra;
        try { extra = readMore() ?? Array.Empty<string>(); }
        catch { extra = Array.Empty<string>(); }
        if (extra.Count == 0) return decision;
        var merged = new List<string>(statics);
        merged.AddRange(extra);
        return ExplodeDialogPolicy.Decide(title, merged, allowedDirs);
    }

    /// <summary>
    /// 弹框是否属于本看门狗目标进程（纯判定、可单测）：<paramref name="processId"/> &gt; 0 → 精确匹配；
    /// 否则按进程名匹配（仅当 dialogPid ∉ excludedPids——激活前快照，防误答他方既有 acad 实例的弹框，
    /// 复审 I-1）；两者皆无 → 不匹配任何窗口（安全）。
    /// </summary>
    internal static bool ShouldInspectDialogProcess(int dialogPid, int processId,
        string? processNameIfPidUnknown, IReadOnlyCollection<int>? excludedPids,
        Func<int, string, bool>? nameMatcher = null)
    {
        if (processId > 0) return dialogPid == processId;
        if (processNameIfPidUnknown == null) return false;
        if (excludedPids != null)
        {
            foreach (int p in excludedPids)
                if (p == dialogPid) return false;
        }
        return (nameMatcher ?? IsProcessNamed)(dialogPid, processNameIfPidUnknown);
    }

    /// <summary>
    /// 扫描目标进程的可见 #32770 弹框：白名单命中 → 按决策经 <see cref="ExplodeDialogPolicy.ButtonSelector"/>
    /// 选按钮并用鼠标点击（「是」或「加载一次」；侦察实证：BM_CLICK/UIA Invoke 均无效，鼠标点击有效）；
    /// 未命中 → 记 unknown，**绝不点击**。
    /// <para><b>启动期模式（2027-01-02 真机）</b>：<paramref name="processId"/> ≤ 0 且给了
    /// <paramref name="processNameIfPidUnknown"/> 时，按「弹框所属进程名」匹配（COM 激活/`/p` 启动期
    /// PID 未知或未拿到时用），且仅匹配 pid ∉ <paramref name="excludedPids"/>（激活前已有实例快照，
    /// 防误答他方既有 acad 实例的弹框）；仍只对白名单弹框点击。</para>
    /// </summary>
    public static void ScanAndAnswer(int processId, List<string> answered, List<string> unknown,
        string? processNameIfPidUnknown = null, IReadOnlyCollection<int>? excludedPids = null)
    {
        // 复审 I-5：先可见性/类名过滤再做进程判定；单轮内缓存 pid→name 结果（EnumWindows 顶层窗数百个）。
        var nameCache = new Dictionary<int, bool>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h)) return true;
            var cls = Text(h, GetClassNameW);
            if (cls != "#32770") return true;
            GetWindowThreadProcessId(h, out var pid);
            if (!ShouldInspectDialogProcess((int)pid, processId, processNameIfPidUnknown, excludedPids,
                    (p, n) =>
                    {
                        if (!nameCache.TryGetValue(p, out bool cached))
                        {
                            cached = IsProcessNamed(p, n);
                            nameCache[p] = cached;
                        }
                        return cached;
                    }))
                return true;

            var title = Text(h, GetWindowTextW);
            var statics = new List<string>();
            var buttons = new List<(IntPtr H, string Text)>();
            EnumChildWindows(h, (h2, _) =>
            {
                var c2 = Text(h2, GetClassNameW);
                var t2 = Text(h2, GetWindowTextW);
                if (c2 == "Static" && !string.IsNullOrWhiteSpace(t2)) statics.Add(t2);
                if (c2 == "Button") buttons.Add((h2, t2));
                return true;
            }, IntPtr.Zero);

            IReadOnlyList<string> allowedDirs;
            try { allowedDirs = SecurityDialogAllowedDirs() ?? Array.Empty<string>(); }
            catch { allowedDirs = Array.Empty<string>(); }
            // 复审 I-4：策略判定 + UIA 正文补读兜底抽为可单测入口（DecideWithTextFallback）。
            var decision = DecideWithTextFallback(title, statics, allowedDirs, () => DialogTextReader(h));
            if (!decision.IsWhitelisted) { AddUnknown(unknown, decision.Reason); return true; }

            IntPtr targetButton = IntPtr.Zero;
            var selector = ExplodeDialogPolicy.ButtonSelector(decision);
            if (selector != null)
            {
                foreach (var b in buttons)
                    if (selector(b.Text)) { targetButton = b.H; break; }
            }
            if (targetButton == IntPtr.Zero)
            {
                AddUnknown(unknown, $"白名单弹框无可点按钮（{decision.ClickButtonText ?? "是"}）: {decision.Reason}");
                return true;
            }

            // 2027-01-02 真机实测（AutoCAD 2017 绘图次序警告框）：弹框非前台时仅 SetCursorPos+mouse_event 点击不生效
            // （光标已到「是」中心但框不消失）；置前台后再点即关闭。
            // 复审 I3：置前台失败（Windows 前台锁）不得盲点屏幕坐标——可能点到用户其它窗口；失败即留证降级（unknown）。
            if (!TryBringToForeground(h))
            {
                AddUnknown(unknown, "白名单弹框置前台失败，不点击: " + decision.Reason);
                return true;
            }
            Thread.Sleep(60);
            GetWindowRect(targetButton, out var r);
            SetCursorPos((r.L + r.R) / 2, (r.T + r.B) / 2);
            Thread.Sleep(150);
            mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);   // LEFTDOWN
            mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);   // LEFTUP
            answered.Add(decision.Reason);
            return true;
        }, IntPtr.Zero);
    }

    /// <summary>未应答原因按文本去重（同一弹框每秒重扫只记一条）——防无界增长且不达上限停扫。</summary>
    private static void AddUnknown(List<string> unknown, string reason)
    {
        if (!unknown.Contains(reason)) unknown.Add(reason);
    }

    private static string Text(IntPtr h, Func<IntPtr, StringBuilder, int, int> getter)
    {
        var sb = new StringBuilder(512);
        getter(h, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>弹框所属进程名匹配（启动期 PID 未知路径；进程已退出/不可读→false，fail-closed）。</summary>
    private static bool IsProcessNamed(int pid, string name)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            return string.Equals(p.ProcessName, name, StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }
}
