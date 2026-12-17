using System.Diagnostics;
using System.Runtime.InteropServices;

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
        Run(() => SendCommandRetry((object)_doc!, "_.EXPLODE\nALL\n\n"));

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
