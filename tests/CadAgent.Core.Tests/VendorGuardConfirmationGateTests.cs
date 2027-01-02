using CadAgent.Core.Cad;

namespace CadAgent.Core.Tests;

/// <summary>
/// <b>T10（2027-01-01）：非本方确认门＝env + 精确 PID 点名；点名不符即不动作并报错。</b>
/// <para>
/// 全程**零进程**：进程名 / 详情枚举 / 存活 / 清除动作 / 登记目录 / 登记读取缝全部注入；
/// **不启动、不附着、不关闭、不杀死任何 CAD 进程**（清除动作只记录到内存列表）。
/// </para>
/// </summary>
[Collection("CadAgentRegistrySeams")]
public class VendorGuardConfirmationGateTests : IDisposable
{
    private readonly Func<string[]> _origNames = VendorGuard.ProcessNames;
    private readonly Func<string, VendorProcessSnapshot[]> _origEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly Func<int> _origCurrentPid = VendorGuard.CurrentProcessId;
    private readonly Func<int, bool> _origUnprovenAuth = VendorGuard.UnprovenKillAuthorized;
    private readonly Action<int> _origKill = VendorGuard.KillOwnInstance;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly TimeSpan _origGuardWait = VendorGuard.GuardWait;
    private readonly TimeSpan _origClearSettle = VendorGuard.ClearSettleWait;
    private readonly string _registryDir;
    private readonly List<int> _killed = new();

    private const int ResiduePid = 7777;

    public VendorGuardConfirmationGateTests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t10-confirm-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_registryDir);
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        VendorGuard.CurrentProcessId = () => 42;
        VendorGuard.ProcessAlive = _ => false;
        VendorGuard.GuardWait = TimeSpan.FromMilliseconds(60);
        VendorGuard.ClearSettleWait = TimeSpan.FromMilliseconds(100);   // N-k：沉降上界收小（本类「进程仍在」用例会走满）
        VendorGuard.KillOwnInstance = _killed.Add;
    }

    public void Dispose()
    {
        VendorGuard.ProcessNames = _origNames;
        VendorGuard.InstanceEnumerator = _origEnumerator;
        VendorGuard.ProcessAlive = _origAlive;
        VendorGuard.CurrentProcessId = _origCurrentPid;
        VendorGuard.UnprovenKillAuthorized = _origUnprovenAuth;
        VendorGuard.KillOwnInstance = _origKill;
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        VendorGuard.GuardWait = _origGuardWait;
        VendorGuard.ClearSettleWait = _origClearSettle;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    private static VendorProcessSnapshot Snap(int pid, bool visible = false, string? title = null) =>
        new(pid, DateTime.UtcNow, visible, title);

    private void SeedUnprovenResidue()
    {
        VendorInstanceRegistry.RegisterUnproven("acad", ResiduePid, DateTime.UtcNow, "acad-unproven:t10");
    }

    // ================= ③ 确认门：env + 精确 PID =================

    [Fact]
    public void NamingADifferentPid_DoesNothingAndReports()
    {
        // 操作者点名了**另一个** PID → 绝不「就近取一个」：不动作 + 报错。
        SeedUnprovenResidue();
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(ResiduePid) };
        VendorGuard.UnprovenKillAuthorized = pid => pid == ResiduePid + 1;   // 点名不符

        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

        Assert.Empty(_killed);
        Assert.Contains(VendorGuard.KillUnprovenOptInVariable, ex.Message, StringComparison.Ordinal);
        Assert.Contains("点名与实际目标 PID 不一致", ex.Message, StringComparison.Ordinal);
        Assert.Contains(ResiduePid.ToString(), ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void NoAuthorizationAtAll_DoesNothingAndReports()
    {
        SeedUnprovenResidue();
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(ResiduePid) };
        VendorGuard.UnprovenKillAuthorized = _ => false;

        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

        Assert.Empty(_killed);
        Assert.Contains("精确点名授权", ex.Message, StringComparison.Ordinal);
        Assert.Contains("仅设 1 无效", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExactPidAuthorization_StillClears_AndOnlyThatPid()
    {
        SeedUnprovenResidue();
        VendorGuard.ProcessNames = () => new[] { "acad" };
        int scans = 0;
        VendorGuard.InstanceEnumerator = _ =>
        {
            scans++;
            return scans <= 2 ? new[] { Snap(ResiduePid) } : Array.Empty<VendorProcessSnapshot>();
        };
        VendorGuard.UnprovenKillAuthorized = pid => pid == ResiduePid;

        VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad);

        Assert.Equal(new[] { ResiduePid }, _killed);
    }

    [Fact]
    public void DefaultAuthorization_OnlyExactPid_AndSettingOneIsInvalid()
    {
        string? prev = Environment.GetEnvironmentVariable(VendorGuard.KillUnprovenOptInVariable);
        try
        {
            Func<int, bool> auth = VendorGuard.DefaultUnprovenKillAuthorizedForTest();

            Environment.SetEnvironmentVariable(VendorGuard.KillUnprovenOptInVariable, "1");
            Assert.False(auth(ResiduePid));   // 仅设 1 无效
            Assert.False(auth(0));

            Environment.SetEnvironmentVariable(VendorGuard.KillUnprovenOptInVariable, "8888");
            Assert.False(auth(ResiduePid));   // 点名不符
            Assert.True(auth(8888));

            Environment.SetEnvironmentVariable(VendorGuard.KillUnprovenOptInVariable, "8888,7777");
            Assert.True(auth(ResiduePid));   // 逗号分隔的精确点名
            Assert.True(auth(8888));

            Environment.SetEnvironmentVariable(VendorGuard.KillUnprovenOptInVariable, null);
            Assert.False(auth(ResiduePid));
        }
        finally
        {
            Environment.SetEnvironmentVariable(VendorGuard.KillUnprovenOptInVariable, prev);
        }
    }

    // ================= ④ 停止可验证 + 可动作 =================

    [Fact]
    public void OwnResidueNotStopped_ReportsActionablePidStartTimeAndPurpose_AndKeepsRegistration()
    {
        // 已授权清除 Own 残留，但进程仍在 → 必须报「未能停止」并**保留启动登记**，
        // 报出可动作 PID + StartTime + 用途。
        DateTime start = DateTime.UtcNow;
        VendorInstanceRegistry.Register("acad", ResiduePid, start, "acad-tarch:TElec20V5", launchedByProcess: true);
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[] { new VendorProcessSnapshot(ResiduePid, start, false, null) };

        var killEnabled = VendorGuard.KillOwnInstancesEnabled;
        try
        {
            VendorGuard.KillOwnInstancesEnabled = true;
            VendorGuard.KillOwnInstance = _ => { /* 发出清除动作但进程仍在 */ };

            var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

            Assert.Contains("未能停止", ex.Message, StringComparison.Ordinal);
            Assert.Contains($"PID={ResiduePid}", ex.Message, StringComparison.Ordinal);
            Assert.Contains("登记用途=\"acad-tarch:TElec20V5\"", ex.Message, StringComparison.Ordinal);
            Assert.Contains("启动登记已保留", ex.Message, StringComparison.Ordinal);

            // 登记确实保留（未被注销）——下次仍按本工具残留处置。
            Assert.Contains(VendorInstanceRegistry.Read("acad"), r => r.Pid == ResiduePid);
        }
        finally
        {
            VendorGuard.KillOwnInstancesEnabled = killEnabled;
        }
    }

    [Fact]
    public void PurposeOf_IsReadOnly_AndReportsUnreadableCases()
    {
        Assert.Equal("无登记", VendorGuard.PurposeOf("acad", ResiduePid));
        Assert.Equal("不可读", VendorGuard.PurposeOf("acad", 0));

        VendorInstanceRegistry.Register("acad", ResiduePid, DateTime.UtcNow, "acad-com:t10");
        Assert.Equal("acad-com:t10", VendorGuard.PurposeOf("acad", ResiduePid));
    }

    // ================= 免确认判定公开入口（缝驱动） =================

    [Fact]
    public void DecideEndWithoutConfirmation_ForeignLiveRecord_RequiresAudit()
    {
        DateTime start = DateTime.UtcNow;
        // 另一存活任务（PID 999）登记了同一 PID+启动时间。
        File.WriteAllText(VendorInstanceRegistry.FilePathFor("acad"),
            "[{\"Pid\":" + ResiduePid +
            ",\"StartTimeUtc\":\"" + start.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") + "\"" +
            ",\"Purpose\":\"other-task\",\"RecordedAtUtc\":\"" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") + "\"" +
            ",\"OwnerProcessId\":999,\"Unproven\":false,\"LaunchedByProcess\":true}]");
        VendorGuard.ProcessAlive = pid => pid == 999;

        VendorEndDecision d = VendorGuard.DecideEndWithoutConfirmation(
            "acad", ResiduePid, start, comActivationCreatedProof: true);

        // 他方存活登记存在 → 条件①（记录由本次进程生命周期写下）不成立 → 不得免确认。
        Assert.False(d.Exempt);
        Assert.Contains("条件①不满足", d.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void DecideEndWithoutConfirmation_RegistryUnreadable_IsNotExempt()
    {
        VendorInstanceOwnershipClassifier.RecordsReader = _ => throw new InvalidOperationException("登记读失败");

        VendorEndDecision d = VendorGuard.DecideEndWithoutConfirmation(
            "acad", ResiduePid, DateTime.UtcNow, comActivationCreatedProof: true);

        Assert.False(d.Exempt);
        Assert.Contains("登记读失败", d.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AppendEndAudit_WritesAuditLine_AndNeverThrows()
    {
        var decision = new VendorEndDecision(true, true, "他方存活任务登记过同一实例", null);

        VendorGuard.AppendEndAudit("acad", ResiduePid, decision);

        string audit = File.ReadAllText(VendorInstanceRegistry.FilePathFor("acad") + "-audit.log");
        Assert.Contains("end-without-confirmation", audit, StringComparison.Ordinal);
        Assert.Contains("auditRequired=true", audit, StringComparison.Ordinal);
        Assert.Contains($"PID={ResiduePid}", audit, StringComparison.Ordinal);

        // null 决策不得抛。
        VendorGuard.AppendEndAudit("acad", ResiduePid, null!);
    }
}
