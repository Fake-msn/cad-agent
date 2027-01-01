using CadAgent.Core.Cad;

namespace CadAgent.Core.Tests;

/// <summary>
/// T9：`VendorGuard` 归属处置与「停止必须可验证」的单元测试。
/// <para/>
/// 覆盖：<c>UserSession</c> 立即可区分报错 / <c>Unknown</c> 轮询至超时如实报告 /
/// <c>Own</c> 未授权不杀且如实报告 / <c>Own</c> 显式授权后二次校验才清除（**用注入记录器，绝不真杀**） /
/// 二次校验不符即拒绝清除 / <c>WaitForProcessExit</c> 超时返回 false。
/// </para>
/// </summary>
[Collection("CadAgentRegistrySeams")]
public class VendorGuardOwnershipTests : IDisposable
{
    private readonly Func<string[]> _origNames = VendorGuard.ProcessNames;
    private readonly TimeSpan _origWait = VendorGuard.GuardWait;
    private readonly TimeSpan _origExit = VendorGuard.ExitWait;
    private readonly TimeSpan _origPoll = VendorGuard.PollInterval;
    private readonly TimeSpan _origClearSettle = VendorGuard.ClearSettleWait;
    private readonly Func<string, VendorProcessSnapshot[]> _origEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly Func<int> _origCurrentPid = VendorGuard.CurrentProcessId;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly Action<int> _origKill = VendorGuard.KillOwnInstance;
    private readonly bool _origKillEnabled = VendorGuard.KillOwnInstancesEnabled;
    private readonly string _registryDir;

    public VendorGuardOwnershipTests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t9-guard-{Guid.NewGuid():N}");
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        VendorGuard.PollInterval = TimeSpan.FromMilliseconds(20);
        VendorGuard.ClearSettleWait = TimeSpan.FromMilliseconds(100);   // N-k：沉降上界压到毫秒级
        VendorGuard.CurrentProcessId = () => 42;
        VendorGuard.ProcessAlive = _ => false;
        VendorInstanceOwnershipClassifier.RecordsReader = _ => Array.Empty<VendorLaunchRecord>();
    }

    public void Dispose()
    {
        VendorGuard.ProcessNames = _origNames;
        VendorGuard.GuardWait = _origWait;
        VendorGuard.ExitWait = _origExit;
        VendorGuard.PollInterval = _origPoll;
        VendorGuard.ClearSettleWait = _origClearSettle;
        VendorGuard.InstanceEnumerator = _origEnumerator;
        VendorGuard.ProcessAlive = _origAlive;
        VendorGuard.CurrentProcessId = _origCurrentPid;
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
        // T9 收口轮（第五轮）Important-2：构造函数覆盖了 PathProvider 却**从不还原** →
        // 同进程内后跑的类（如 TestInstanceRegistryGuardTests，断言的是「装配级默认落点」）
        // 会读到本类已删除的临时目录。这是**顺序依赖**（装配级 DisableTestParallelization=true，
        // 不存在类间并行），不是并行竞态。
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        VendorGuard.KillOwnInstance = _origKill;
        VendorGuard.KillOwnInstancesEnabled = _origKillEnabled;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    private static readonly DateTime Start = new(2027, 1, 1, 3, 16, 31, DateTimeKind.Utc);

    private static VendorProcessSnapshot Snap(int pid, bool visible = false, string? title = null) =>
        new(pid, Start, visible, title);

    // ---- 无实例：立即放行 ----

    [Fact]
    public void NoInstance_ReturnsImmediately()
    {
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => throw new InvalidOperationException("无进程时不得做详情枚举");
        VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad);
    }

    // ---- UserSession：立即、可区分、不代为关闭 ----

    [Fact]
    public void UserSession_ThrowsImmediatelyWithDistinguishableMessage()
    {
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(555, visible: true, title: "Drawing1.dwg - AutoCAD 2017") };
        VendorGuard.GuardWait = TimeSpan.FromSeconds(30);   // 30s 窗口仍必须立即抛（不得等满）

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));
        sw.Stop();

        Assert.Contains("用户会话", ex.Message);
        Assert.Contains("不代为关闭", ex.Message);
        Assert.Contains("555", ex.Message);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"用户会话必须立即报告，实测 {sw.Elapsed}");
        // 旧文案（等满窗口后抛「请关闭已有 AutoCAD（含人工会话）后重试」）不得再出现。
        Assert.DoesNotContain("请关闭已有 AutoCAD（含人工会话）后重试", ex.Message);
    }

    // ---- Unknown：轮询等待，超时如实报告（不是静默跳过） ----

    [Fact]
    public void Unknown_PollsUntilTimeout_ThenReportsHonestly()
    {
        int scans = 0;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => { scans++; return new[] { Snap(777) }; };
        VendorGuard.GuardWait = TimeSpan.FromMilliseconds(150);

        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

        Assert.Contains("轮询等待超时", ex.Message);
        Assert.Contains("777", ex.Message);
        Assert.Contains("另一任务派发", ex.Message);
        Assert.True(scans >= 2, $"必须真的轮询，实测扫描 {scans} 次");
    }

    [Fact]
    public void Unknown_ClearsWithinWait_Proceeds()
    {
        int scans = 0;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => ++scans <= 2 ? new[] { Snap(777) } : Array.Empty<VendorProcessSnapshot>();
        VendorGuard.GuardWait = TimeSpan.FromSeconds(5);

        VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad);

        Assert.True(scans >= 3, $"实例退出后必须放行，实测扫描 {scans} 次");
    }

    // ---- Own：未授权不杀，如实报告 ----

    [Fact]
    public void Own_KillNotAuthorized_DoesNotKillAndReportsHonestly()
    {
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.KillOwnInstancesEnabled = false;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(2852) };
        VendorInstanceOwnershipClassifier.RecordsReader = _ =>
            new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 999) };
        VendorGuard.GuardWait = TimeSpan.FromMilliseconds(100);

        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

        Assert.Empty(killed);   // 默认不杀
        Assert.Contains("本工具残留", ex.Message);
        Assert.Contains("2852", ex.Message);
        Assert.Contains("显式授权", ex.Message);
    }

    // ---- Own：显式授权 + 二次校验一致 → 清除后放行 ----

    [Fact]
    public void Own_KillAuthorizedAndDoubleCheckMatches_ClearsThenProceeds()
    {
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.KillOwnInstancesEnabled = true;
        int scans = 0;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ =>
        {
            scans++;
            // 第 1 次 = 初次判定；第 2 次 = 二次校验（PID/启动时间/无窗口/归属 Own 全部一致）；第 3 次 = 清除后复核（已消失）。
            return scans <= 2 ? new[] { Snap(2852) } : Array.Empty<VendorProcessSnapshot>();
        };
        VendorInstanceOwnershipClassifier.RecordsReader = _ =>
            new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 999) };
        VendorGuard.GuardWait = TimeSpan.FromSeconds(5);

        VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad);

        Assert.Equal(new[] { 2852 }, killed);
        Assert.True(scans >= 3, $"清除后必须复核，实测扫描 {scans} 次");
    }

    // ---- Own：二次校验出现可见窗口 → 拒绝清除（绝不误杀用户会话） ----

    [Fact]
    public void Own_KillAuthorizedButDoubleCheckShowsWindow_RefusesToKill()
    {
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.KillOwnInstancesEnabled = true;
        int scans = 0;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ =>
        {
            scans++;
            // 二次校验时该 PID 已出现可见窗口 → 必须按 UserSession 处置，绝不杀。
            return scans == 1
                ? new[] { Snap(2852) }
                : new[] { Snap(2852, visible: true, title: "user.dwg") };
        };
        VendorInstanceOwnershipClassifier.RecordsReader = _ =>
            new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 999) };
        VendorGuard.GuardWait = TimeSpan.FromMilliseconds(120);

        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

        Assert.Empty(killed);
        Assert.Contains("用户会话", ex.Message);
        // T9 复审 M③：原断言只命中**拒绝文案**（"二次校验发现可见窗口（可能是用户会话）"），
        // 比用例名弱——现在必须真正断言**分类结论**：有可见主窗口的实例就是 UserSession，
        // 且绝不得被判成 Own（Own 是唯一可被清除的类别）。
        VendorInstanceScan scan = VendorGuard.ScanInstances(VendorProfiles.Acad);
        var only = Assert.Single(scan.Instances);
        Assert.Equal(VendorInstanceOwnership.UserSession, only.Ownership);
        Assert.False(scan.Has(VendorInstanceOwnership.Own));
        // 也不得被当成「本工具残留未能停止」——那是 Own 专属结论。
        Assert.DoesNotContain("本工具残留", ex.Message);
    }

    // ---- Own：二次校验启动时间不符（PID 复用）→ 拒绝清除 ----

    [Fact]
    public void Own_KillAuthorizedButDoubleCheckStartTimeDiffers_RefusesToKill()
    {
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.KillOwnInstancesEnabled = true;
        int scans = 0;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ =>
        {
            scans++;
            return scans == 1
                ? new[] { Snap(2852) }
                : new[] { new VendorProcessSnapshot(2852, Start.AddHours(5), false, null) };
        };
        VendorInstanceOwnershipClassifier.RecordsReader = _ =>
            new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 999) };
        VendorGuard.GuardWait = TimeSpan.FromMilliseconds(120);

        Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

        Assert.Empty(killed);
    }

    // ---- Own：清除后仍不退出 → 如实报告（不得掩盖） ----

    [Fact]
    public void Own_KillAuthorizedButInstanceNeverExits_ReportsHonestly()
    {
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.KillOwnInstancesEnabled = true;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(2852) };
        VendorInstanceOwnershipClassifier.RecordsReader = _ =>
            new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 999) };
        VendorGuard.GuardWait = TimeSpan.FromMilliseconds(150);

        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

        Assert.Equal(new[] { 2852 }, killed);   // 只尝试一次，不无限重杀
        Assert.Contains("2852", ex.Message);
        Assert.Contains("未能停止", ex.Message);
    }

    // ---- 停止必须可验证 ----

    [Fact]
    public void WaitForProcessExit_AllExited_ReturnsTrue()
    {
        int calls = 0;
        VendorGuard.ProcessNames = () => ++calls <= 2 ? new[] { "acad" } : Array.Empty<string>();

        Assert.True(VendorGuard.WaitForProcessExit(VendorProfiles.Acad, TimeSpan.FromSeconds(5)));
        Assert.True(calls >= 3);
    }

    [Fact]
    public void WaitForProcessExit_Timeout_ReturnsFalseNotSilent()
    {
        VendorGuard.ProcessNames = () => new[] { "acad" };

        Assert.False(VendorGuard.WaitForProcessExit(VendorProfiles.Acad, TimeSpan.FromMilliseconds(120)));
    }

    [Fact]
    public void WaitForProcessExit_AlreadyGone_ReturnsTrueImmediately()
    {
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        Assert.True(VendorGuard.WaitForProcessExit(VendorProfiles.Acad, TimeSpan.FromSeconds(30)));
    }

    // ---- 异厂商进程不得触发本厂商守卫 ----

    [Fact]
    public void OtherVendorProcess_NotDetected()
    {
        VendorGuard.ProcessNames = () => new[] { "ZWCAD" };
        VendorGuard.InstanceEnumerator = _ => throw new InvalidOperationException("异厂商进程不得做详情枚举");
        VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad);
    }

    // ---- N-k（2027-01-02）：清除后退出窗口沉降 ----

    [Fact]
    public void Own_Clears_EnumerationLingersWithinSettleWait_Proceeds()
    {
        // 清除已发出但进程仍在退出中（表项残留 ~0.5s）→ 有界沉降等待内消失 ⇒ 必须放行，不得误报未停止。
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.KillOwnInstancesEnabled = true;
        int scans = 0;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ =>
        {
            scans++;
            // 1=初次判定 2=二次校验 3=等待后首扫（仍在退出中） 4=沉降首轮（仍在） 5=已消失
            return scans <= 4 ? new[] { Snap(2852) } : Array.Empty<VendorProcessSnapshot>();
        };
        VendorInstanceOwnershipClassifier.RecordsReader = _ =>
            new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 999) };
        VendorGuard.GuardWait = TimeSpan.FromSeconds(5);

        VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad);

        Assert.Equal(new[] { 2852 }, killed);
        Assert.True(scans >= 6, $"沉降须等到枚举消失，实测扫描 {scans} 次");
    }

    // ---- N-l（2027-01-02）：Own 清除路径补审计行 ----

    [Fact]
    public void Own_Clear_WritesAuditLine()
    {
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.KillOwnInstancesEnabled = true;
        int scans = 0;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ =>
        {
            scans++;
            return scans <= 2 ? new[] { Snap(2852) } : Array.Empty<VendorProcessSnapshot>();
        };
        VendorInstanceOwnershipClassifier.RecordsReader = _ =>
            new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 999) };
        VendorGuard.GuardWait = TimeSpan.FromSeconds(5);

        VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad);

        string audit = File.ReadAllText(VendorInstanceRegistry.FilePathFor("acad") + "-audit.log");
        Assert.Contains("cleared-own", audit, StringComparison.Ordinal);
        Assert.Contains("PID=2852", audit, StringComparison.Ordinal);
    }

    // ---- 复审 Minor-2（2027-01-02）：二次校验发现已自行退出（未发出 kill）⇒ 不得写 cleared-* 审计 ----

    [Fact]
    public void Own_AlreadyExitedBeforeDoubleCheck_DoesNotWriteClearAudit()
    {
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.KillOwnInstancesEnabled = true;
        int scans = 0;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ =>
        {
            scans++;
            // 1=初次判定（在场） 2=二次校验（已自行退出 → now==null → 不 kill、不写审计） 3=主循环（空 → 放行）
            return scans == 1 ? new[] { Snap(2852) } : Array.Empty<VendorProcessSnapshot>();
        };
        VendorInstanceOwnershipClassifier.RecordsReader = _ =>
            new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 999) };
        VendorGuard.GuardWait = TimeSpan.FromSeconds(5);

        VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad);

        Assert.Empty(killed);
        string auditPath = VendorInstanceRegistry.FilePathFor("acad") + "-audit.log";
        Assert.False(File.Exists(auditPath), "未发出 kill 时不得写 cleared-* 审计");
    }
}
