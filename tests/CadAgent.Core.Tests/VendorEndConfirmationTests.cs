using CadAgent.Core.Cad;

namespace CadAgent.Core.Tests;

/// <summary>
/// <b>T10（2027-01-01）：免确认结束的 5 个条件——逐条非空断言（含负向）。</b>
/// <para>
/// 免确认**只覆盖「本进程自己创建的实例」**；附着既有实例与未证实残留一律不得免确认。
/// 任一条不满足 → <c>Exempt=false</c>（判错就**不动作**）。
/// </para>
/// <para>
/// 本类**全程不触碰任何进程**：<see cref="VendorEndConfirmation.Decide"/> 是纯函数，
/// 登记表、启动时间、他方存活标记全部显式传入；本进程启动时间走
/// <see cref="VendorInstanceOwnershipClassifier.CurrentProcessStartUtc"/> 缝。
/// </para>
/// </summary>
[Collection("CadAgentRegistrySeams")]
public class VendorEndConfirmationTests : IDisposable
{
    private readonly Func<DateTime?> _origCurrentStart = VendorInstanceOwnershipClassifier.CurrentProcessStartUtc;

    private const int Pid = 4242;
    private static readonly DateTime ProcessStart = new(2027, 1, 1, 3, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime InstanceStart = new(2027, 1, 1, 3, 16, 31, DateTimeKind.Utc);

    public VendorEndConfirmationTests()
    {
        VendorInstanceOwnershipClassifier.CurrentProcessStartUtc = () => ProcessStart;
    }

    public void Dispose() => VendorInstanceOwnershipClassifier.CurrentProcessStartUtc = _origCurrentStart;

    /// <summary>一条**满足全部条件**的已证实登记（本进程生命周期写下 + 本方 ProcessLauncher 创建）。</summary>
    private static VendorLaunchRecord ProvenOwnRecord(
        bool unproven = false,
        bool launchedByProcess = true,
        DateTime? ownerStart = null,
        DateTime? startTime = null,
        bool ownerStartMissing = false,
        bool startTimeMissing = false) =>
        new(Pid, startTimeMissing ? null : (startTime ?? InstanceStart), "acad-tarch:TElec20V5", DateTime.UtcNow, OwnerProcessId: 4242)
        {
            Unproven = unproven,
            LaunchedByProcess = launchedByProcess,
            OwnerStartTimeUtc = ownerStartMissing ? null : (ownerStart ?? ProcessStart),
        };

    /// <summary><paramref name="actualStartMissing"/>=true 时传 null（模拟「扫描里看不到 / 启动时间不可读」）。</summary>
    private static VendorEndDecision Decide(
        VendorLaunchRecord? record,
        bool comActivationCreatedProof = false,
        bool foreignLiveOwnerRecord = false,
        DateTime? actualStart = null,
        bool actualStartMissing = false,
        int pid = Pid) =>
        VendorEndConfirmation.Decide(
            pid,
            actualStartMissing ? null : (actualStart ?? InstanceStart),
            comActivationCreatedProof,
            foreignLiveOwnerRecord,
            record is null ? Array.Empty<VendorLaunchRecord>() : new[] { record });

    // ================= 正向：五条件全满足 =================

    [Fact]
    public void AllFiveConditionsMet_ProcessLauncherCreated_IsExemptWithoutAudit()
    {
        VendorEndDecision d = Decide(ProvenOwnRecord());

        Assert.True(d.Exempt, d.Reason);
        Assert.False(d.RequiresAudit);
        Assert.NotNull(d.Record);
        Assert.Contains("①", d.Reason, StringComparison.Ordinal);
        Assert.Contains("⑤", d.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AllFiveConditionsMet_ComActivationProof_IsExempt()
    {
        // 创建证明的第二条来源：本进程 COM 激活期证明（LaunchedByProcess=false 的 COM 路径）。
        VendorEndDecision d = Decide(ProvenOwnRecord(launchedByProcess: false), comActivationCreatedProof: true);

        Assert.True(d.Exempt, d.Reason);
        Assert.False(d.RequiresAudit);
    }

    // ================= 条件①：记录必须由本次进程生命周期写下 =================

    [Fact]
    public void Condition1_RecordMissingOwnerStartTime_IsNotExempt()
    {
        // 升级前遗留登记缺 OwnerStartTimeUtc → 一律不得判本进程生命周期写下（N5 运维注记）。
        VendorEndDecision d = Decide(ProvenOwnRecord(ownerStartMissing: true));

        Assert.False(d.Exempt);
        Assert.False(d.RequiresAudit);
        Assert.Contains("条件①不满足", d.Reason, StringComparison.Ordinal);
        Assert.Contains("本次进程生命周期", d.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Condition1_OwnerStartTimeFromAnotherProcessLifetime_IsNotExempt()
    {
        // 上一进程崩溃未 Unregister → 新进程复用到同一 PID：记录出自**另一个**进程生命周期。
        VendorEndDecision d = Decide(ProvenOwnRecord(ownerStart: ProcessStart.AddHours(5)));

        Assert.False(d.Exempt);
        Assert.Contains("条件①不满足", d.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Condition1_CurrentProcessStartUnreadable_IsNotExempt()
    {
        // 本进程启动时间读不到 → fail-closed，不得免确认。
        VendorInstanceOwnershipClassifier.CurrentProcessStartUtc = () => null;

        VendorEndDecision d = Decide(ProvenOwnRecord());

        Assert.False(d.Exempt);
        Assert.Contains("条件①不满足", d.Reason, StringComparison.Ordinal);
    }

    // ================= 条件②：非未证实 =================

    [Fact]
    public void Condition2_UnprovenResidue_IsNotExempt_AndPointsAtConfirmationGate()
    {
        VendorEndDecision d = Decide(ProvenOwnRecord(unproven: true));

        Assert.False(d.Exempt);
        Assert.Contains("条件②不满足", d.Reason, StringComparison.Ordinal);
        Assert.Contains(VendorEndConfirmation.ConfirmationVariable, d.Reason, StringComparison.Ordinal);
        Assert.Contains("仅设 1 无效", d.Reason, StringComparison.Ordinal);
    }

    // ================= 条件③：创建证明（附着不算创建） =================

    [Fact]
    public void Condition3_AttachedExistingInstance_IsNeverExempt()
    {
        // LaunchedByProcess=false 且无 COM 激活期证明 ⇒ 附着既有实例 ⇒ 一律不得免确认。
        VendorEndDecision d = Decide(ProvenOwnRecord(launchedByProcess: false), comActivationCreatedProof: false);

        Assert.False(d.Exempt);
        Assert.Contains("条件③不满足", d.Reason, StringComparison.Ordinal);
        Assert.Contains("附着既有实例一律不得免确认", d.Reason, StringComparison.Ordinal);
        Assert.Contains(VendorEndConfirmation.ConfirmationVariable, d.Reason, StringComparison.Ordinal);
    }

    // ================= 条件④：启动时间一致且目标存活 =================

    [Fact]
    public void Condition4_TargetNotVisibleInFreshScan_IsNotExempt()
    {
        // 放行前再取一次的只读扫描里看不到该 PID（或启动时间不可读）→ 无法证明存活且一致。
        VendorEndDecision d = Decide(ProvenOwnRecord(), actualStartMissing: true);

        Assert.False(d.Exempt);
        Assert.Contains("不得免确认", d.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Condition4_StartTimeChanged_PidReuse_IsNotExempt()
    {
        // 记录命中不了（同 PID 但启动时间不一致）⇒ 无匹配登记 ⇒ 不得免确认。
        VendorEndDecision d = Decide(ProvenOwnRecord(), actualStart: InstanceStart.AddMinutes(30));

        Assert.False(d.Exempt);
        Assert.Contains("不得免确认", d.Reason, StringComparison.Ordinal);
    }

    // ================= 前置：PID / 登记表不可判定 =================

    [Fact]
    public void PidNotDeterminable_IsNotExempt()
    {
        VendorEndDecision d = Decide(ProvenOwnRecord(), pid: 0);

        Assert.False(d.Exempt);
        Assert.Contains("不可判定", d.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void NoMatchingRecord_IsNotExempt()
    {
        VendorEndDecision d = Decide(record: null);

        Assert.False(d.Exempt);
        Assert.Contains("不得免确认", d.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void RecordsNull_RegistryUnreadable_IsNotExempt()
    {
        VendorEndDecision d = VendorEndConfirmation.Decide(
            Pid, InstanceStart, comActivationCreatedProof: true, foreignLiveOwnerRecord: false, records: null);

        Assert.False(d.Exempt);
        Assert.Contains("登记读失败", d.Reason, StringComparison.Ordinal);
    }

    // ================= 条件⑤：他方存活记录并存 → 可结束但必须审计 + 披露 =================

    [Fact]
    public void Condition5_ForeignLiveOwnerRecord_StillExempt_ButRequiresAuditAndDisclosure()
    {
        VendorEndDecision d = Decide(ProvenOwnRecord(), foreignLiveOwnerRecord: true);

        Assert.True(d.Exempt, d.Reason);
        Assert.True(d.RequiresAudit);
        Assert.Contains("另一存活任务登记过", d.Reason, StringComparison.Ordinal);
        Assert.Contains("不得静默", d.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void Condition5_ForeignRecord_DoesNotRescueAnyOtherFailedCondition()
    {
        // 条件⑤只影响「是否必须审计」，**绝不**能救回任一不满足的条件。
        VendorEndDecision d = Decide(ProvenOwnRecord(unproven: true), foreignLiveOwnerRecord: true);

        Assert.False(d.Exempt);
        Assert.False(d.RequiresAudit);
    }

    // ================= 顺序无关：登记表里本方记录与他方记录并存 =================

    [Fact]
    public void OwnRecordAfterForeignRecord_StillExempt_RegardlessOfOrder()
    {
        // 登记表里同时有「他方存活任务的记录」与「本进程自己写下的记录」：
        // 判定必须**顺序无关**——不得因他方记录排在前面就被误拒（那会让本方实例永久不可收尾）。
        var foreign = new VendorLaunchRecord(Pid, InstanceStart, "other-live-task", DateTime.UtcNow, 999)
        {
            Unproven = false,
            LaunchedByProcess = true,
            OwnerStartTimeUtc = ProcessStart.AddHours(-3),   // 出自另一个进程生命周期
        };
        VendorLaunchRecord ours = ProvenOwnRecord();

        var records = new[] { foreign, ours };   // 他方记录**排在前面**
        VendorEndDecision d = VendorEndConfirmation.Decide(
            Pid, InstanceStart, comActivationCreatedProof: false, foreignLiveOwnerRecord: true, records);

        Assert.True(d.Exempt, d.Reason);
        Assert.True(d.RequiresAudit);
        Assert.Same(ours, d.Record);
    }

    [Fact]
    public void OnlyForeignRecord_IsNotExempt()
    {
        var foreign = new VendorLaunchRecord(Pid, InstanceStart, "other-live-task", DateTime.UtcNow, 999)
        {
            Unproven = false,
            LaunchedByProcess = true,
            OwnerStartTimeUtc = ProcessStart.AddHours(-3),
        };

        VendorEndDecision d = VendorEndConfirmation.Decide(
            Pid, InstanceStart, comActivationCreatedProof: false, foreignLiveOwnerRecord: true, new[] { foreign });

        Assert.False(d.Exempt);
        Assert.Contains("条件①不满足", d.Reason, StringComparison.Ordinal);
    }

    // ================= 判据文档钉住 =================

    [Fact]
    public void ComActivationProofCriteria_IsPinnedAndExcludesAttach()
    {
        string criteria = VendorEndConfirmation.AcadActivationCreatedProof;

        Assert.Contains("∉ 快照", criteria, StringComparison.Ordinal);
        Assert.Contains("≥ 快照取样时刻", criteria, StringComparison.Ordinal);
        Assert.Contains("附着既有实例一律不满足", criteria, StringComparison.Ordinal);
    }
}
