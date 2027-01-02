namespace CadAgent.Core.Cad;

/// <summary>
/// <b>T10（2027-01-01）：「免确认结束」判定结论。</b>
/// </summary>
/// <param name="Exempt">是否可**免确认**结束（无需任何环境变量）。false＝**不得免确认**，
/// 必须退化为确认门（env + 精确 PID 点名）或不动作 + 如实报告。</param>
/// <param name="RequiresAudit">为 true 时仍可结束，但**必须落审计并如实披露**
/// 「结束了另一存活任务登记过的实例」，**不得静默**。</param>
/// <param name="Reason">判定理由（**非空**；拒绝时必须写明是哪一条不满足）。</param>
/// <param name="Record">命中的启动登记（未命中为 null）。</param>
public sealed record VendorEndDecision(
    bool Exempt,
    bool RequiresAudit,
    string Reason,
    VendorLaunchRecord? Record);

/// <summary>
/// <b>T10：「免确认结束」判定（纯函数；缝全部由调用方显式传入）。</b>
/// <para>
/// 免确认**只覆盖「本进程自己创建的实例」**，须**全部**满足：
/// </para>
/// <list type="number">
/// <item>记录由**本次进程生命周期**写下（<see cref="VendorInstanceOwnershipClassifier.WrittenByCurrentProcessLifetime"/>：
/// <c>OwnerStartTimeUtc != null</c> 且与本进程启动时间 ±1s 一致）；</item>
/// <item><c>Unproven == false</c>；</item>
/// <item><b>创建证明</b>：<c>LaunchedByProcess == true</c>（本方 <c>Process.Start</c> / <c>ProcessLauncher</c>），
/// <b>或</b>调用方给出的「本进程 COM 激活期证明」（判据见 <see cref="AcadActivationCreatedProof"/>）；
/// <b>附着既有实例一律不得免确认</b>；</item>
/// <item><c>StartTimeMatches(record.StartTimeUtc, 实际进程 StartTime)</c>，且目标 PID 存活且
/// StartTime 一致（防 PID 复用）——<paramref name="actualStartTimeUtc"/> 必须来自**放行前的再取一次只读扫描**，
/// 扫描里能取到即证明该 PID 此刻在场（存活）且启动时间与登记一致；</item>
/// <item><b>他方存活任务的已证实记录</b>：不存在 → 可直接结束；存在 → **仍属本方、可结束，
/// 但必须落审计并如实披露**（不得静默）。</item>
/// </list>
/// <para>
/// <b>任一条不满足 → <see cref="VendorEndDecision.Exempt"/>=false</b>（退化为确认门或不动作 + 如实报告）。
/// 方向**只收紧**：本函数只会让原本可免确认的退化为不可免确认，绝不新增任何免确认。
/// </para>
/// </summary>
public static class VendorEndConfirmation
{
    /// <summary>
    /// 「本进程 COM 激活期证明」的**判据**（T10 明确定义；调用方负责按此判定后传入
    /// <c>comActivationCreatedProof</c>）：
    /// <list type="number">
    /// <item>激活前只读快照成功，且手上实例 PID **∉ 快照**（启动前不在场 ⇒ 不是被附着的既有实例）；</item>
    /// <item>**再取一次只读扫描**，该 PID 必须在其中；</item>
    /// <item>该 PID 的 <c>StartTimeUtc</c> 可读且 **≥ 快照取样时刻**（进程创建必晚于快照）；</item>
    /// <item>登记表中不存在同一 PID+启动时间但登记进程非本进程且仍存活的记录。</item>
    /// </list>
    /// 即 <c>AcadRuntime.TryProveOwnActivation</c> / <c>AcadProbe.TryProveOwnActivation</c> 的同一口径。
    /// <b>附着既有实例（<c>provenByAttach</c>，即 ROT/既有实例附着）不满足第 1 条 ⇒ 一律不得免确认。</b>
    /// </summary>
    public const string AcadActivationCreatedProof =
        "本进程 COM 激活期证明＝激活前快照成功 ∧ 手上实例 PID ∉ 快照 ∧ 复核只读扫描可见 ∧ " +
        "StartTimeUtc ≥ 快照取样时刻 ∧ 登记表无他方存活登记；附着既有实例一律不满足";

    /// <summary>非本方确认门的环境变量（精确 PID 点名；仅设 1 无效）。</summary>
    public const string ConfirmationVariable = "CADAGENT_ALLOW_KILL_UNPROVEN_INSTANCE";

    /// <summary>
    /// 逐条判定。参数全部显式传入（纯函数，不触碰任何进程表）。
    /// </summary>
    /// <param name="pid">目标实例 PID。</param>
    /// <param name="actualStartTimeUtc">**放行前再取一次只读扫描**得到的该 PID 启动时间（null＝扫描不到/不可读）。</param>
    /// <param name="comActivationCreatedProof">调用方按 <see cref="AcadActivationCreatedProof"/> 判定的「本进程 COM 激活期证明」。</param>
    /// <param name="foreignLiveOwnerRecord">登记表中是否存在同一 PID+启动时间、登记进程非本进程且仍存活的记录。</param>
    /// <param name="records">登记表快照（null/读失败由调用方 fail-closed 处理）。</param>
    public static VendorEndDecision Decide(
        int pid,
        DateTime? actualStartTimeUtc,
        bool comActivationCreatedProof,
        bool foreignLiveOwnerRecord,
        IReadOnlyList<VendorLaunchRecord>? records)
    {
        // ---- 前置：目标可判定 ----
        if (pid <= 0)
            return Refuse($"目标 PID={pid} 不可判定（HWND/窗口→PID 读取失败）：无法核验任何免确认条件");
        if (actualStartTimeUtc is null)
            return Refuse($"PID={pid} 在放行前的只读复核扫描中不可见或启动时间不可读：" +
                          "无法证明「目标 PID 存活且 StartTime 一致」（防 PID 复用），不得免确认");
        if (records == null)
            return Refuse($"PID={pid} 的启动登记读失败（fail-closed）：不得免确认");

        // ---- 逐条判定：登记表中可能同时存在本方记录与他方记录，**任一条**满足 ①②③（④ 已由匹配保证）
        //      即构成「本进程自己创建了该实例」的证明；顺序无关（不得因他方记录排在前面就被误拒）。
        VendorLaunchRecord? firstMatch = null;
        string? firstFailure = null;
        foreach (VendorLaunchRecord record in records)
        {
            if (record.Pid != pid) continue;
            // 条件④：登记启动时间与放行前**再取一次**的只读扫描得到的实际启动时间 ±1s 一致
            // （扫描可见 ⇒ 目标 PID 此刻在场；启动时间一致 ⇒ 不是 PID 复用后的同号新进程）。
            if (!VendorInstanceOwnershipClassifier.StartTimeMatches(record.StartTimeUtc, actualStartTimeUtc)) continue;
            firstMatch ??= record;

            // ---- 条件 ①：记录由本次进程生命周期写下 ----
            if (!VendorInstanceOwnershipClassifier.WrittenByCurrentProcessLifetime(record))
            {
                firstFailure ??=
                    $"条件①不满足：PID={pid} 的登记不是由**本次进程生命周期**写下" +
                    $"（OwnerStartTimeUtc={(record.OwnerStartTimeUtc is DateTime t ? t.ToString("yyyy-MM-dd HH:mm:ss") + "Z" : "缺失")}，" +
                    "可能是升级前遗留登记或上一进程崩溃后 PID 复用）：不得免确认";
                continue;
            }

            // ---- 条件 ②：非未证实 ----
            if (record.Unproven)
            {
                firstFailure ??=
                    $"条件②不满足：PID={pid} 的登记是**本方未证实**残留（Unproven=true）：" +
                    $"不得免确认，须走确认门（设 {ConfirmationVariable}={pid}；仅设 1 无效）";
                continue;
            }

            // ---- 条件 ③：创建证明（附着不算创建）----
            if (!record.LaunchedByProcess && !comActivationCreatedProof)
            {
                firstFailure ??=
                    $"条件③不满足：PID={pid} 既非本方 ProcessLauncher 拉起（LaunchedByProcess=false），" +
                    "也未取得「本进程 COM 激活期证明」——**附着既有实例一律不得免确认**：" +
                    $"须走确认门（设 {ConfirmationVariable}={pid}；仅设 1 无效）";
                continue;
            }

            // ---- 条件 ⑤：他方存活任务的登记并存 → 仍属本方、可结束，但必须审计 + 披露 ----
            if (foreignLiveOwnerRecord)
            {
                return new VendorEndDecision(
                    Exempt: true,
                    RequiresAudit: true,
                    Reason:
                        $"PID={pid} 满足免确认条件①–④（本次进程生命周期写下 ∧ 非未证实 ∧ 创建证明成立 ∧ 启动时间一致），" +
                        "但登记表中**同时存在另一存活任务登记过的同一 PID+启动时间记录**：" +
                        "仍属本方、可结束，**但必须落审计并如实披露「结束了另一存活任务登记过的实例」，不得静默**",
                    Record: record);
            }

            return new VendorEndDecision(
                Exempt: true,
                RequiresAudit: false,
                Reason:
                    $"PID={pid} 满足全部免确认条件（①本次进程生命周期写下 ∧ ②非未证实 ∧ " +
                    "③创建证明成立（非附着）∧ ④启动时间一致且目标存活 ∧ ⑤无他方存活登记）",
                Record: record);
        }

        if (firstMatch == null)
            return Refuse($"登记表中不存在 PID={pid} 且启动时间与实际进程一致的记录：" +
                          "无法证明该实例由本进程自己创建，不得免确认");
        return Refuse(firstFailure ?? $"PID={pid} 无任何登记满足免确认条件", firstMatch);
    }

    private static VendorEndDecision Refuse(string reason, VendorLaunchRecord? record = null) =>
        new(Exempt: false, RequiresAudit: false, Reason: reason, Record: record);
}
