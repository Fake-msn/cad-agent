using CadAgent.Core.Cad;

namespace CadAgent.Core.Tests;

/// <summary>
/// T9 复审第二轮：I-1（窗口证明缺口）+ N-3（拒绝 Quit ⇒ 自锁残留）+ N-7（清除副作用可观测）的红→绿用例。
/// <para>
/// 全程**只读 + 注入**：枚举缝 / 存活缝 / 登记缝 / 清除动作缝全部注入；
/// **绝不启动 / 附着 / 关闭 / 杀死任何真实进程**（<c>KillOwnInstance</c> 一律注入记录器）。
/// </para>
/// </summary>
[Collection("CadAgentRegistrySeams")]
public class VendorUnprovenResidueTests : IDisposable
{
    private readonly Func<string[]> _origNames = VendorGuard.ProcessNames;
    private readonly TimeSpan _origWait = VendorGuard.GuardWait;
    private readonly TimeSpan _origPoll = VendorGuard.PollInterval;
    private readonly TimeSpan _origClearSettle = VendorGuard.ClearSettleWait;
    private readonly Func<string, VendorProcessSnapshot[]> _origEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly Func<int> _origCurrentPid = VendorGuard.CurrentProcessId;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly Action<int> _origKill = VendorGuard.KillOwnInstance;
    private readonly bool _origKillEnabled = VendorGuard.KillOwnInstancesEnabled;
    private readonly Func<int, bool> _origUnprovenAuth = VendorGuard.UnprovenKillAuthorized;
    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly string? _origUnprovenEnv =
        Environment.GetEnvironmentVariable(VendorGuard.KillUnprovenOptInVariable);
    private readonly string _registryDir;

    public VendorUnprovenResidueTests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t9r2-unproven-{Guid.NewGuid():N}");
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        VendorGuard.PollInterval = TimeSpan.FromMilliseconds(20);
        VendorGuard.ClearSettleWait = TimeSpan.FromMilliseconds(300);   // N-k：沉降上界压到毫秒级
        VendorGuard.GuardWait = TimeSpan.FromMilliseconds(120);
        VendorGuard.CurrentProcessId = () => 42;
        VendorGuard.ProcessAlive = _ => false;
        VendorGuard.KillOwnInstancesEnabled = false;
        // 本文件内绝不真杀。
        VendorGuard.KillOwnInstance = _ => throw new InvalidOperationException("单元测试不得真的杀进程");
    }

    public void Dispose()
    {
        VendorGuard.ProcessNames = _origNames;
        VendorGuard.GuardWait = _origWait;
        VendorGuard.PollInterval = _origPoll;
        VendorGuard.ClearSettleWait = _origClearSettle;
        VendorGuard.InstanceEnumerator = _origEnumerator;
        VendorGuard.ProcessAlive = _origAlive;
        VendorGuard.CurrentProcessId = _origCurrentPid;
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
        VendorGuard.KillOwnInstance = _origKill;
        VendorGuard.KillOwnInstancesEnabled = _origKillEnabled;
        VendorGuard.UnprovenKillAuthorized = _origUnprovenAuth;
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        Environment.SetEnvironmentVariable(VendorGuard.KillUnprovenOptInVariable, _origUnprovenEnv);
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    private static readonly DateTime Start = new(2027, 1, 1, 3, 16, 31, DateTimeKind.Utc);

    private static VendorProcessSnapshot Snap(int pid, bool visible = false, string? title = null, DateTime? start = null) =>
        new(pid, start ?? Start, visible, title);

    private static VendorLaunchRecord UnprovenRecord(int pid, int owner = 42, DateTime? start = null) =>
        new VendorLaunchRecord(pid, start ?? Start, "acad-unproven:test", DateTime.UtcNow, owner) { Unproven = true };

    // ================= N-3：未证实登记绝不参与 Own 分类 =================

    [Fact]
    public void N3_UnprovenRecord_NeverClassifiesAsOwn()
    {
        // 「本方未证实」登记绝不得让实例被判 Own（Own 是唯一可经既有 env 门清除的类别）。
        var records = new[] { UnprovenRecord(2852) };

        var ownership = VendorInstanceOwnershipClassifier.Classify(
            Snap(2852), records, currentProcessId: 42, ownerProcessAlive: _ => false);

        Assert.Equal(VendorInstanceOwnership.Unknown, ownership);
    }

    [Fact]
    public void N3_UnprovenRecord_ScanNeverYieldsOwn()
    {
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(2852) };
        VendorInstanceOwnershipClassifier.RecordsReader = _ => new[] { UnprovenRecord(2852) };

        VendorInstanceScan scan = VendorGuard.ScanInstances(VendorProfiles.Acad);

        Assert.False(scan.Has(VendorInstanceOwnership.Own), "未证实登记绝不得让扫描产出 Own");
        Assert.True(scan.Has(VendorInstanceOwnership.Unknown));
    }

    // ================= N-3：未授权 → 如实报告（带可动作 PID），不清除 =================

    [Fact]
    public void N3_Unproven_NotAuthorized_ReportsPidAndDoesNotKill()
    {
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(2852) };
        VendorInstanceOwnershipClassifier.RecordsReader = _ => new[] { UnprovenRecord(2852) };
        VendorGuard.UnprovenKillAuthorized = _ => false;

        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

        Assert.Empty(killed);
        Assert.Contains("本方未证实", ex.Message);
        Assert.Contains("2852", ex.Message);                                    // 可动作的 PID
        Assert.Contains(VendorGuard.KillUnprovenOptInVariable, ex.Message);      // 可执行的下一步
    }

    [Fact]
    public void N3_Unproven_AuthorizedOnlyWithLiteralOne_IsNotEnough()
    {
        // 「仅设 1」必须无效——授权必须**精确点名 PID**（比 Own 门更严）。
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(2852) };
        VendorInstanceOwnershipClassifier.RecordsReader = _ => new[] { UnprovenRecord(2852) };
        VendorGuard.UnprovenKillAuthorized = VendorGuard.DefaultUnprovenKillAuthorizedForTest();
        Environment.SetEnvironmentVariable(VendorGuard.KillUnprovenOptInVariable, "1");

        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

        Assert.Empty(killed);
        Assert.Contains("本方未证实", ex.Message);
    }

    [Fact]
    public void N3_Unproven_AuthorizedWithExactPid_ClearsAfterDoubleCheck()
    {
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(2852) };
        VendorInstanceOwnershipClassifier.RecordsReader = _ => new[] { UnprovenRecord(2852) };
        VendorGuard.UnprovenKillAuthorized = VendorGuard.DefaultUnprovenKillAuthorizedForTest();
        Environment.SetEnvironmentVariable(VendorGuard.KillUnprovenOptInVariable, "2852");

        // 清除后实例消失 → 守卫放行。
        int scans = 0;
        VendorGuard.InstanceEnumerator = _ =>
        {
            scans++;
            return scans <= 2 ? new[] { Snap(2852) } : Array.Empty<VendorProcessSnapshot>();
        };

        VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad);

        Assert.Equal(new[] { 2852 }, killed);
    }

    [Fact]
    public void N3_Unproven_WindowAppears_RefusesToClear()
    {
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(2852, visible: true, title: "user.dwg") };
        VendorInstanceOwnershipClassifier.RecordsReader = _ => new[] { UnprovenRecord(2852) };
        VendorGuard.UnprovenKillAuthorized = _ => true;

        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

        Assert.Empty(killed);
        Assert.Contains("用户", ex.Message);   // 可见窗口 → UserSession 优先，绝不清除
    }

    [Fact]
    public void N3_Unproven_StartTimeMismatch_RefusesToClear()
    {
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        // 二次校验扫描到的启动时间与未证实登记不符（PID 复用窗口）。
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(2852, start: Start.AddMinutes(5)) };
        VendorInstanceOwnershipClassifier.RecordsReader = _ => new[] { UnprovenRecord(2852) };
        VendorGuard.UnprovenKillAuthorized = _ => true;

        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

        Assert.Empty(killed);
        Assert.Contains("本方未证实", ex.Message);
    }

    [Fact]
    public void N3_Unproven_ForeignLiveOwnerRecord_RefusesToClear()
    {
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(2852) };
        // 登记进程是**另一个仍存活**的 CadAgent 任务 → 属另一任务派发，绝不清除。
        VendorInstanceOwnershipClassifier.RecordsReader = _ => new[] { UnprovenRecord(2852, owner: 999) };
        VendorGuard.ProcessAlive = pid => pid == 999;
        VendorGuard.UnprovenKillAuthorized = _ => true;

        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

        Assert.Empty(killed);
        Assert.Contains("本方未证实", ex.Message);
    }

    // ================= I-1：登记冲突判定（fail-closed） =================

    [Fact]
    public void I1_HasForeignLiveOwnerRecord_SamePidStartTime_LiveForeignOwner_IsConflict()
    {
        VendorInstanceOwnershipClassifier.RecordsReader = _ =>
            new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 999) };
        VendorGuard.ProcessAlive = pid => pid == 999;

        Assert.True(VendorGuard.HasForeignLiveOwnerRecord("acad", 2852, Start));
    }

    [Fact]
    public void I1_HasForeignLiveOwnerRecord_DeadForeignOwner_IsNotConflict()
    {
        VendorInstanceOwnershipClassifier.RecordsReader = _ =>
            new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 999) };
        VendorGuard.ProcessAlive = _ => false;

        Assert.False(VendorGuard.HasForeignLiveOwnerRecord("acad", 2852, Start));
    }

    [Fact]
    public void I1_HasForeignLiveOwnerRecord_OwnRecord_IsNotConflict()
    {
        VendorInstanceOwnershipClassifier.RecordsReader = _ =>
            new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 42) };
        VendorGuard.CurrentProcessId = () => 42;

        Assert.False(VendorGuard.HasForeignLiveOwnerRecord("acad", 2852, Start));
    }

    [Fact]
    public void I1_HasForeignLiveOwnerRecord_UnreadableFacts_FailClosed()
    {
        // pid<=0 / 启动时间不可读 / 登记读失败 / 存活判定抛异常 → 一律视为冲突（拒绝登记与 Quit）。
        Assert.True(VendorGuard.HasForeignLiveOwnerRecord("acad", 0, Start));
        Assert.True(VendorGuard.HasForeignLiveOwnerRecord("acad", 2852, null));

        VendorInstanceOwnershipClassifier.RecordsReader = _ => throw new InvalidOperationException("读失败");
        Assert.True(VendorGuard.HasForeignLiveOwnerRecord("acad", 2852, Start));

        VendorInstanceOwnershipClassifier.RecordsReader = _ =>
            new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 999) };
        VendorGuard.ProcessAlive = _ => throw new InvalidOperationException("存活不可判定");
        Assert.True(VendorGuard.HasForeignLiveOwnerRecord("acad", 2852, Start));
    }

    [Fact]
    public void I1_StartTimeMatches_NullOnEitherSide_IsNotMatch()
    {
        Assert.False(VendorGuard.StartTimeMatches(null, Start));
        Assert.False(VendorGuard.StartTimeMatches(Start, null));
        Assert.True(VendorGuard.StartTimeMatches(Start, Start.AddMilliseconds(500)));
        Assert.False(VendorGuard.StartTimeMatches(Start, Start.AddSeconds(5)));
    }

    // ================= N-7：清除副作用可观测 =================

    [Fact]
    public void N7_ClearedInstanceCount_IncrementsOnlyOnActualClear()
    {
        int before = VendorGuard.ClearedInstanceCount;

        // 未授权的 Own → 不清除 → 计数不变。
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.KillOwnInstancesEnabled = false;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(2852) };
        VendorInstanceOwnershipClassifier.RecordsReader = _ =>
            new[]
            {
                // T9 收口轮（第五轮）Important-1：本判据**只补字段、不放宽**——Own 现在还要求
                // 「记录由本次进程生命周期写下」。
                new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 42)
                {
                    OwnerStartTimeUtc = VendorInstanceOwnershipClassifier.CurrentProcessStartUtc(),
                },
            };

        Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));
        Assert.Empty(killed);
        Assert.Equal(before, VendorGuard.ClearedInstanceCount);

        // 授权 + 二次校验一致 → 清除一次 → 计数 +1。
        VendorGuard.KillOwnInstancesEnabled = true;
        int scans = 0;
        VendorGuard.InstanceEnumerator = _ =>
        {
            scans++;
            return scans <= 2 ? new[] { Snap(2852) } : Array.Empty<VendorProcessSnapshot>();
        };
        VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad);

        Assert.Equal(new[] { 2852 }, killed);
        Assert.Equal(before + 1, VendorGuard.ClearedInstanceCount);
    }

    [Fact]
    public void N7_ClearedInstanceCount_IsReadOnly()
    {
        // 只读观测：不得有 public setter（外部代码不得伪造/清零清除计数）。
        var prop = typeof(VendorGuard).GetProperty(nameof(VendorGuard.ClearedInstanceCount));
        Assert.NotNull(prop);
        Assert.Null(prop!.SetMethod);
    }

    // ================= N-k（2027-01-02）：清除后退出窗口沉降 =================

    [Fact]
    public void N3_Unproven_Clears_EnumerationLingersWithinSettleWait_Proceeds()
    {
        // N-k：清除已发出，但进程仍在退出中（表项残留 ~0.5s 实测）→ 有界沉降等待内消失
        // ⇒ 必须放行，不得误报「已发出清除但进程仍在」。
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorInstanceOwnershipClassifier.RecordsReader = _ => new[] { UnprovenRecord(2852) };
        VendorGuard.UnprovenKillAuthorized = _ => true;
        int scans = 0;
        VendorGuard.InstanceEnumerator = _ =>
        {
            scans++;
            // 1=初次判定 2=二次校验 3=等待后首扫（仍在退出中） 4=沉降首轮（仍在） 5=已消失
            return scans <= 4 ? new[] { Snap(2852) } : Array.Empty<VendorProcessSnapshot>();
        };
        VendorGuard.GuardWait = TimeSpan.FromSeconds(5);

        VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad);

        Assert.Equal(new[] { 2852 }, killed);
        Assert.True(scans >= 6, $"沉降须等到枚举消失，实测扫描 {scans} 次");
    }

    [Fact]
    public void N3_Unproven_Clears_StillPresentBeyondSettleWait_ReportsNotStopped()
    {
        // 上界语义：沉降到上界仍见该 PID ⇒ 必须如实报「未能停止」（不得被沉降掩盖）。
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(2852) };
        VendorInstanceOwnershipClassifier.RecordsReader = _ => new[] { UnprovenRecord(2852) };
        VendorGuard.UnprovenKillAuthorized = _ => true;

        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

        Assert.Equal(new[] { 2852 }, killed);
        Assert.Contains("未能停止", ex.Message);
    }

    // ================= N-l（2027-01-02）：未证实清除路径补审计行 =================

    [Fact]
    public void N3_Unproven_Clear_WritesAuditLine()
    {
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorInstanceOwnershipClassifier.RecordsReader = _ => new[] { UnprovenRecord(2852) };
        VendorGuard.UnprovenKillAuthorized = _ => true;
        int scans = 0;
        VendorGuard.InstanceEnumerator = _ =>
        {
            scans++;
            return scans <= 2 ? new[] { Snap(2852) } : Array.Empty<VendorProcessSnapshot>();
        };
        VendorGuard.GuardWait = TimeSpan.FromSeconds(5);

        VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad);

        string audit = File.ReadAllText(VendorInstanceRegistry.FilePathFor("acad") + "-audit.log");
        Assert.Contains("cleared-unproven", audit, StringComparison.Ordinal);
        Assert.Contains("PID=2852", audit, StringComparison.Ordinal);
    }
}
