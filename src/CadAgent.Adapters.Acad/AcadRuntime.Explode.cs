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
}
