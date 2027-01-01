using CadAgent.Core.Cad;

namespace CadAgent.Core.Tests;

/// <summary>
/// <b>T10（2027-01-01）：进程数审计（只读）的非空断言用例。</b>
/// <para>
/// 真机用例 / 真机通道跑**前后**各记录一次 <c>acad</c> **与** <c>ZWCAD</c> 的进程数（附 PID 列表）；
/// <b>发现非本方登记的进程 → 立即停下报告，不得关闭或杀死</b>。
/// </para>
/// <para>
/// 本类**全程只读**：快照读取缝全部注入，**不启动、不附着、不关闭、不杀死任何进程**；
/// 并由「清除动作缝一次都没被调用」这条断言钉住。
/// </para>
[Collection("CadAgentRegistrySeams")]
public class VendorProcessAuditTests : IDisposable
{
    private readonly Func<string, VendorProcessSnapshot[]> _origReader = VendorProcessAudit.SnapshotReader;
    private readonly Action<int> _origKill = VendorGuard.KillOwnInstance;
    private readonly List<int> _killed = new();

    public VendorProcessAuditTests()
    {
        VendorGuard.KillOwnInstance = _killed.Add;
    }

    public void Dispose()
    {
        VendorProcessAudit.SnapshotReader = _origReader;
        VendorGuard.KillOwnInstance = _origKill;
    }

    [Fact]
    public void DefaultProcessNames_CoverAcadAndZwcad()
    {
        Assert.Contains("acad", VendorProcessAudit.DefaultProcessNames);
        Assert.Contains("ZWCAD", VendorProcessAudit.DefaultProcessNames);
    }

    [Fact]
    public void Audit_ReportsCountsAndPidList_ForBothVendors()
    {
        VendorProcessAudit.SnapshotReader = name => name == "acad"
            ? new[] { new VendorProcessSnapshot(111, DateTime.UtcNow, false, null), new VendorProcessSnapshot(222, DateTime.UtcNow, false, null) }
            : new[] { new VendorProcessSnapshot(333, DateTime.UtcNow, true, "user.dwg") };

        VendorProcessAuditSnapshot snap = VendorProcessAudit.AuditCadAndZwcad();

        Assert.False(snap.EnumerationFailed);
        Assert.Equal(2, snap.CountOf("acad"));
        Assert.Equal(1, snap.CountOf("ZWCAD"));
        Assert.Equal(3, snap.TotalCount);
        Assert.True(snap.AnyPresent);
        Assert.Equal(new[] { 111, 222, 333 }, snap.AllPids);

        string text = snap.Describe();
        Assert.Contains("acad=2", text, StringComparison.Ordinal);
        Assert.Contains("PID=111,222", text, StringComparison.Ordinal);
        Assert.Contains("ZWCAD=1", text, StringComparison.Ordinal);
        // 发现 CAD 进程在场 → 文案必须明写「立即停下报告，不得关闭或杀死」。
        Assert.Contains("立即停下报告", text, StringComparison.Ordinal);
        Assert.Contains("不得关闭或杀死", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Audit_ZeroProcesses_SaysNone_AndNoStopInstruction()
    {
        VendorProcessAudit.SnapshotReader = _ => Array.Empty<VendorProcessSnapshot>();

        VendorProcessAuditSnapshot snap = VendorProcessAudit.AuditCadAndZwcad();

        Assert.False(snap.EnumerationFailed);
        Assert.False(snap.AnyPresent);
        Assert.Equal(0, snap.TotalCount);
        Assert.Empty(snap.AllPids);

        string text = snap.Describe();
        Assert.Contains("acad=0（无）", text, StringComparison.Ordinal);
        Assert.Contains("ZWCAD=0（无）", text, StringComparison.Ordinal);
        Assert.DoesNotContain("立即停下报告", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Audit_EnumerationThrows_IsFailClosed_NotTreatedAsClean()
    {
        // 枚举失败**不得**当作「无进程」放行：必须标记 fail-closed 并如实写进文案。
        VendorProcessAudit.SnapshotReader = name => name == "acad"
            ? throw new InvalidOperationException("拒绝访问进程表")
            : Array.Empty<VendorProcessSnapshot>();

        VendorProcessAuditSnapshot snap = VendorProcessAudit.AuditCadAndZwcad();

        Assert.True(snap.EnumerationFailed);
        Assert.Contains("拒绝访问进程表", snap.Error!, StringComparison.Ordinal);
        Assert.Contains("fail-closed", snap.Describe(), StringComparison.Ordinal);
    }

    [Fact]
    public void Audit_IgnoresNonPositivePids()
    {
        VendorProcessAudit.SnapshotReader = _ => new[]
        {
            new VendorProcessSnapshot(0, null, false, null),      // PID 不可读
            new VendorProcessSnapshot(-1, null, false, null),
            new VendorProcessSnapshot(777, DateTime.UtcNow, false, null),
        };

        VendorProcessAuditSnapshot snap = VendorProcessAudit.AuditCadAndZwcad();

        Assert.Equal(new[] { 777 }, snap.AllPids);
        Assert.Equal(1, snap.CountOf("acad"));
        Assert.Equal(1, snap.CountOf("ZWCAD"));
    }

    [Fact]
    public void Audit_IsReadOnly_NeverInvokesAnyKillAction()
    {
        // 审计是**只读**事实：无论在场多少进程，一次清除动作都不得发出。
        VendorProcessAudit.SnapshotReader = _ => new[]
        {
            new VendorProcessSnapshot(111, DateTime.UtcNow, false, null),
            new VendorProcessSnapshot(222, DateTime.UtcNow, true, "user.dwg"),
        };

        VendorProcessAuditSnapshot snap = VendorProcessAudit.AuditCadAndZwcad();
        _ = snap.Describe();

        Assert.Empty(_killed);
    }
}
