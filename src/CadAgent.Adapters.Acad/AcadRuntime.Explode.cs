using System.Diagnostics;
using System.Runtime.InteropServices;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad;

public sealed record ExplodeOptions(TimeSpan DialogPoll, TimeSpan Deadline);

public sealed record ExplodeResult(
    bool CommandSent, bool Completed,
    IReadOnlyList<string> DialogsAnswered, IReadOnlyList<string> UnknownDialogs,
    double ElapsedSeconds, string? FailureReason);

public sealed partial class AcadRuntime
{
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    /// <summary>
    /// 真机炸开（spec §3）：在**已打开的副本**上发 _EXPLODE ALL；命令期间 COM 会拒调
    /// （RPC_E_CALL_REJECTED）→ 轮询 CMDACTIVE + 逐轮扫描弹框；未知弹框 → 立即失败不点。
    /// </summary>
    public ExplodeResult ExplodeAll(ExplodeOptions options)
    {
        var answered = new List<string>();
        var unknown = new List<string>();
        var sw = Stopwatch.StartNew();

        // 读实例 HWND：单 COM 基元经 RetryBusy 有界重试（真机实证 2026-12-17：Open 刚返回时
        // HWND 读数遇 RPC_E_CALL_REJECTED——"Open 后再生窗口"忙窗，与 Gate1 同款吸收）。
        var hwnd = (int)Run(() => RetryBusy(() => (int)_app!.HWND));
        GetWindowThreadProcessId(new IntPtr(hwnd), out var pid);

        // SendCommand 是单写调用（被拒=命令未发）：忙拒绝经 RetryBusy 有界重试（SendCommandRetry
        // 同款口径，真机 run7 实证）；命令**期间**的全量拒调由下方轮询环处理，不在这里重试。
        //
        // 2027-01-02（AutoCAD 2017 真机）：EXPLODE 期间 AutoCAD 会**同步**弹出白名单「绘图次序」警告框并
        // 阻塞 SendCommand 返回——原设计「SendCommand 返回后再进轮询环应答」在 2017 上永远跑不到（挂死）。
        // 改为：发命令**前**起后台白名单应答看门狗（同一 ScanAndAnswer），SendCommand 返回即停并 join；
        // 之后既有轮询环照旧。
        // 复审 I1/I2：看门狗线程体**兜底异常**（否则后台线程未处理异常会杀进程——补丁前主线程语义是可捕获降级）；
        // join 超时则**不读取**共享 List（看门狗可能仍在写）并如实降级返回。复审 M1：首扫立即（不先等一个周期）。
        const int watcherJoinMs = 2000;   // ≥ 单次 ScanAndAnswer 最坏耗时（置前台 120ms + 点击 150ms + 枚举）
        var watcherStop = new ManualResetEventSlim(false);
        Exception? watcherError = null;
        var dialogWatch = new Thread(() =>
        {
            try
            {
                while (true)
                {
                    ExplodeDialogResponder.ScanAndAnswer((int)pid, answered, unknown);
                    if (watcherStop.IsSet || watcherStop.Wait(options.DialogPoll)) break;
                }
            }
            catch (Exception ex) { watcherError = ex; }
        }) { IsBackground = true };
        dialogWatch.Start();
        bool joined = false;
        try { Run(() => SendCommandRetry((object)_doc!, "_.EXPLODE\nALL\n\n")); }
        finally
        {
            watcherStop.Set();
            joined = dialogWatch.Join(watcherJoinMs);
            if (joined) watcherStop.Dispose();
        }
        if (!joined)
            return new ExplodeResult(true, false, Array.Empty<string>(),
                new[] { "白名单应答看门狗未在 2s 内退出：共享列表不可安全读取（降级）" },
                sw.Elapsed.TotalSeconds, "explode-watcher-stuck");
        if (watcherError != null)
            throw new CadRuntimeException("炸开白名单应答看门狗异常: " + watcherError.Message, watcherError);

        // SendCommand 异步返回≠命令已启动（桥通道同款"发后轮询收尾"实证）：先等一轮 DialogPoll
        // 让命令进入 CMDACTIVE>0 或跑完，防首轮把"尚未启动"误判成"已完成"（T9 会读到未炸开内容）。
        Thread.Sleep(options.DialogPoll);

        while (sw.Elapsed < options.Deadline)
        {
            ExplodeDialogResponder.ScanAndAnswer((int)pid, answered, unknown);
            if (unknown.Count > 0)
                return new ExplodeResult(true, false, answered, unknown, sw.Elapsed.TotalSeconds, "unknown-dialog");

            var busy = 1;
            try { busy = (int)Run(() => (int)_doc!.GetVariable("CMDACTIVE")); }
            // 拒调=仍在执行（RPC_E_CALL_REJECTED 真机实证形态是 COMException/MissingMemberException，
            // 与 IsBusyRejection 同口径；brief 的 CadRuntimeException 形态不会由此调用产生）。
            catch (Exception ex) when (IsBusyRejection(ex)) { busy = 1; }
            if (busy == 0)
                return new ExplodeResult(true, true, answered, unknown, sw.Elapsed.TotalSeconds, null);

            Thread.Sleep(options.DialogPoll);
        }

        return new ExplodeResult(true, false, answered, unknown, sw.Elapsed.TotalSeconds, "deadline");
    }

    /// <summary>弹框看门狗降级/异常/未应答留痕缝（测试注入断言；默认无操作）。</summary>
    internal static Action<string> DialogWatchdogAudit = _ => { };

    /// <summary>
    /// <b>C（2027-01-02）</b>：打开图纸期间的**白名单弹框应答看门狗**（与 <see cref="ExplodeAll"/> 同款机制）——
    /// 2017 profile 打开含 TCH 对象的图时可能弹「安全性 - 未签名的可执行文件」并阻塞
    /// <c>Documents.Open</c>；看门狗周期调用 <see cref="ExplodeDialogResponder.ScanAndAnswer"/>
    /// （未知框绝不点击；安全框仅当路径在已配置天正 sys 目录时点「加载一次」）。
    /// 仅在 STA 线程内调用；PID 不可得时退化为直接 Open（审计缝留痕，不静默）。
    /// 复审 I1：<see cref="Open"/> 与 /p 路径（ReadNativeParams / ReadExplodeEvidence）共用本方法。
    /// </summary>
    private object? WithDialogWatchdog(object appObject, Func<object?> open)
    {
        // 形参用 object 静态绑定：dynamic 实参会令含 lambda 的调用变成动态分派（CS1977）。
        dynamic app = appObject;
        int pid = 0;
        try
        {
            // 复审 I2：与 ExplodeAll 同款——HWND 读数遇忙窗拒调经 RetryBusy 有界重试。
            int hwnd = RetryBusy(() => (int)app.HWND);
            if (hwnd != 0)
            {
                GetWindowThreadProcessId(new IntPtr(hwnd), out uint p);
                pid = (int)p;
            }
        }
        catch { pid = 0; }
        return RunOpenDialogWatchdog(pid, open);
    }

    /// <summary>
    /// 看门狗核心（可单测）：pid≤0 → 退化为直接调用 open 并经 <see cref="DialogWatchdogAudit"/> 留痕；
    /// 未知弹框由 ExplodeDialogResponder.AddUnknown 按原因去重记录（同一弹框每秒重扫只记一条，
    /// 不设停扫上限——2027-01-02 真机实证：置前台失败/文本未就绪等瞬时原因若触发上限会永久停扫）；
    /// 单轮扫描异常不终止线程（记首条 watchError）；
    /// join 成功后经审计缝留痕：线程异常 / 未应答弹框 / 已应答弹框（首条）；join 超时只记一条降级、
    /// 不读共享列表（复审 I2 + 修复轮复审残留 Minor）。
    /// </summary>
    internal static object? RunOpenDialogWatchdog(int pid, Func<object?> open)
    {
        if (pid <= 0)
        {
            Audit("弹框看门狗未启用：PID 不可得，退化为直接 Open");
            return open();
        }

        var answered = new List<string>();
        var unknown = new List<string>();
        var stop = new ManualResetEventSlim(false);
        Exception? watchError = null;
        var watcher = new Thread(() =>
        {
            while (true)
            {
                try { ExplodeDialogResponder.ScanAndAnswer(pid, answered, unknown); }
                catch (Exception ex) { watchError ??= ex; }
                if (stop.IsSet || stop.Wait(TimeSpan.FromSeconds(1))) break;
            }
        }) { IsBackground = true };
        watcher.Start();
        try { return open(); }
        finally
        {
            stop.Set();
            bool joined = watcher.Join(2000);
            if (joined)
            {
                stop.Dispose();
                if (watchError != null) Audit("弹框看门狗异常: " + watchError.Message);
                else if (unknown.Count > 0) Audit("弹框看门狗遇到未应答弹框: " + unknown[0]);
                else if (answered.Count > 0) Audit("弹框看门狗已应答弹框: " + answered[0]);
            }
            else
            {
                Audit("弹框看门狗未在 2s 内退出（不读共享列表，降级返回）");
            }
        }
    }

    private static void Audit(string message)
    {
        try { DialogWatchdogAudit(message); }
        catch { /* 审计缝不得影响主流程 */ }
    }

    /// <summary>
    /// 启动期看门狗**生产默认值**（常量 true）：测试装配的模块初始化器在测试开始前会把
    /// <see cref="StartupDialogWatchdogEnabled"/> 置 false，字段初值不再可见——本常量供断言直接钉住
    /// 生产初值（复审 Minor-1：误改 false 时用例必红）。
    /// </summary>
    internal const bool StartupDialogWatchdogDefault = true;

    /// <summary>
    /// 启动期看门狗启用开关（生产恒 true / 字段初值取 <see cref="StartupDialogWatchdogDefault"/>）。
    /// 测试装配的模块初始化器（<c>TestComActivationGuard</c>）默认置 false——单元测试用假 app/假进程
    /// 驱动 EnsureApp/EnsureAppTArch 时 PID 不可得，若启用则按 acad 进程名匹配可能命中开发者机上真实
    /// acad 的白名单弹框（ISTQB 复审 Minor-1）；测试需验证启动期接线时显式置 true 并还原。
    /// </summary>
    internal static bool StartupDialogWatchdogEnabled = StartupDialogWatchdogDefault;

    /// <summary>
    /// 启动期看门狗进程选择（复审 Minor-3 可单测纯函数）：PID 已知 → 走精确 PID（name=null）；
    /// PID 未知 → 仅当激活前快照成功（<paramref name="beforePids"/>≠null）才按名匹配（返回
    /// <paramref name="profileName"/>）；否则 null（不匹配任何窗，fail-closed；EnsureApp/EnsureAppTArch 同口径）。
    /// </summary>
    internal static string? PickDialogWatchdogName(int processId, IReadOnlyCollection<int>? beforePids, string profileName)
        => processId > 0 || beforePids == null ? null : profileName;

    /// <summary>
    /// <b>C 启动期看门狗（2027-01-02 真机）</b>：AutoCAD 2017 的非受信 profile 在**启动阶段**就可能弹
    /// 「安全性 - 未签名的可执行文件」（ARX 启动加载），阻塞 COM 激活 / ROT 附着（早于 <see cref="Open"/>
    /// 的 <see cref="WithDialogWatchdog"/>）。在 EnsureApp / EnsureAppTArch 的启动与附着等待期起本看门狗：
    /// 每 1s 扫描（PID 已知按 PID；未知按进程名）→ 仅白名单弹框（路径在已配置天正 sys 目录）点「加载一次」。
    /// 线程体兜底异常（不影响主流程）；<see cref="StopDialogWatchdog"/> 有界 join。
    /// </summary>
    internal static (Thread Thread, ManualResetEventSlim Stop) StartDialogWatchdog(
        int processId, string? processNameIfPidUnknown, IReadOnlyCollection<int>? excludedPids = null)
    {
        var stop = new ManualResetEventSlim(false);
        var answered = new List<string>();
        var unknown = new List<string>();
        var t = new Thread(() =>
        {
            while (true)
            {
                try { ExplodeDialogResponder.ScanAndAnswer(processId, answered, unknown, processNameIfPidUnknown, excludedPids); }
                catch (Exception ex) { Audit("启动期看门狗异常: " + ex.Message); }
                if (stop.IsSet || stop.Wait(TimeSpan.FromSeconds(1))) break;
            }
        }) { IsBackground = true };
        t.Start();
        return (t, stop);
    }

    internal static void StopDialogWatchdog((Thread Thread, ManualResetEventSlim Stop) watch)
    {
        try
        {
            watch.Stop.Set();
            // Join 成功才 Dispose 事件；超时（线程可能仍等 1s）不 Dispose 防 ObjectDisposedException，
            // 留给 GC 回收（复审 M-7）。
            if (watch.Thread.Join(2000)) watch.Stop.Dispose();
        }
        catch { /* best-effort */ }
    }
}
