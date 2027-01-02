using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// T9 复审第二轮：探针侧 I-1（窗口证明缺口，与产品同一口径）与 N-6（异常分支收尾文案不实）。
/// <para>全程零 COM、零真机：只调 <see cref="AcadProbe"/> 的**纯函数**与注入缝；
/// **不启动、不附着、不关闭、不杀死任何 CAD 进程**。</para>
/// </summary>
public class AcadProbeOwnershipRound2Tests : IDisposable
{
    private readonly Func<string, VendorProcessSnapshot[]> _origEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly Func<int> _origCurrentPid = VendorGuard.CurrentProcessId;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;

    public AcadProbeOwnershipRound2Tests()
    {
        VendorInstanceOwnershipClassifier.RecordsReader = _ => Array.Empty<VendorLaunchRecord>();
        VendorGuard.CurrentProcessId = () => 42;
        VendorGuard.ProcessAlive = _ => false;
    }

    public void Dispose()
    {
        VendorGuard.InstanceEnumerator = _origEnumerator;
        VendorGuard.ProcessAlive = _origAlive;
        VendorGuard.CurrentProcessId = _origCurrentPid;
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
    }

    private static readonly DateTime SnapshotAt = new(2027, 1, 1, 3, 16, 31, DateTimeKind.Utc);

    // ================= I-1：探针侧归属证明 =================

    [Fact]
    public void I1_Probe_OwnInstance_Proves()
    {
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            new VendorProcessSnapshot(4242, SnapshotAt.AddSeconds(5), false, null),
        };

        Assert.True(AcadProbe.TryProveOwnActivation(4242, new HashSet<int>(), SnapshotAt, out string? refusal));
        Assert.Null(refusal);
    }

    [Fact]
    public void I1_Probe_StartTimeBeforeSnapshot_Refuses()
    {
        // 窗口内出现的他方 acad 恰好「∉ 快照」，但启动时间早于快照取样时刻 → 不得证明。
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            new VendorProcessSnapshot(4242, SnapshotAt.AddSeconds(-5), false, null),
        };

        Assert.False(AcadProbe.TryProveOwnActivation(4242, new HashSet<int>(), SnapshotAt, out string? refusal));
        Assert.Contains("早于激活前快照取样时刻", refusal);
    }

    [Fact]
    public void I1_Probe_ForeignLiveOwnerRecord_Refuses()
    {
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            new VendorProcessSnapshot(4242, SnapshotAt.AddSeconds(5), false, null),
        };
        VendorInstanceOwnershipClassifier.RecordsReader = _ => new[]
        {
            new VendorLaunchRecord(4242, SnapshotAt.AddSeconds(5), "acad-com", DateTime.UtcNow, OwnerProcessId: 999),
        };
        VendorGuard.ProcessAlive = pid => pid == 999;

        Assert.False(AcadProbe.TryProveOwnActivation(4242, new HashSet<int>(), SnapshotAt, out string? refusal));
        Assert.Contains("另一任务派发", refusal);
    }

    [Fact]
    public void I1_Probe_PidInSnapshot_Refuses()
    {
        Assert.False(AcadProbe.TryProveOwnActivation(4242, new HashSet<int> { 4242 }, SnapshotAt, out string? refusal));
        Assert.Contains("在本次激活前已存在", refusal);
    }

    [Fact]
    public void I1_Probe_SnapshotFailed_Refuses()
    {
        Assert.False(AcadProbe.TryProveOwnActivation(4242, null, SnapshotAt, out string? refusal));
        Assert.Contains("激活前实例快照失败", refusal);
    }

    [Fact]
    public void I1_Probe_PidUndeterminable_Refuses()
    {
        Assert.False(AcadProbe.TryProveOwnActivation(0, new HashSet<int>(), SnapshotAt, out string? refusal));
        Assert.Contains("PID 不可判定", refusal);
    }

    [Fact]
    public void I1_Probe_RescanMissingPid_Refuses()
    {
        VendorGuard.InstanceEnumerator = _ => Array.Empty<VendorProcessSnapshot>();

        Assert.False(AcadProbe.TryProveOwnActivation(4242, new HashSet<int>(), SnapshotAt, out string? refusal));
        Assert.Contains("复核只读扫描未发现 PID=4242", refusal);
    }

    [Fact]
    public void I1_Probe_RescanFailClosed_Refuses()
    {
        VendorGuard.InstanceEnumerator = _ => throw new InvalidOperationException("枚举失败");

        Assert.False(AcadProbe.TryProveOwnActivation(4242, new HashSet<int>(), SnapshotAt, out string? refusal));
        Assert.Contains("fail-closed", refusal);
    }

    // ================= N-6：异常分支收尾文案必须如实 =================

    [Fact]
    public void N6_CleanupOutcome_PidUndeterminable_DoesNotClaimCleanedUp()
    {
        // WaitForPidsExit(new[]{0}) 因 pid<=0 → continue 会**立即返回 true**，
        // 那不是「已收尾」的证据；文案必须如实写「未能确认收尾」。
        string text = AcadProbe.DescribeCleanupOutcome(0, confirmedExit: true);

        Assert.Contains("未能确认收尾", text);
        Assert.Contains("PID 不可判定", text);
        Assert.DoesNotContain("已确认本方实例退出", text);
    }

    [Fact]
    public void N6_CleanupOutcome_ConfirmedExit_SaysConfirmed()
    {
        string text = AcadProbe.DescribeCleanupOutcome(4242, confirmedExit: true);

        Assert.Contains("已确认本方实例退出", text);
        Assert.Contains("4242", text);
    }

    [Fact]
    public void N6_CleanupOutcome_StillAlive_SaysNotConfirmed()
    {
        string text = AcadProbe.DescribeCleanupOutcome(4242, confirmedExit: false);

        Assert.Contains("未能确认收尾", text);
        Assert.Contains("仍在", text);
        Assert.DoesNotContain("已确认本方实例退出", text);
    }
}
