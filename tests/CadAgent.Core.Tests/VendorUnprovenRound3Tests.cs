using CadAgent.Core.Cad;

namespace CadAgent.Core.Tests;

/// <summary>
/// T9 复审第三轮 Important-1：`RegisterUnproven` **不得**移除「登记进程非本进程且仍存活」的记录
/// （另一活着的 CadAgent 任务刚写下的**已证实**记录），且 `TryClearUnprovenInstance` 在发出清除动作前
/// 必须**再查一次**是否存在他方存活登记。
/// <para>
/// 本类**读真实登记文件**（<see cref="VendorInstanceOwnershipClassifier.RecordsReader"/> 指向
/// <see cref="VendorInstanceRegistry.Read"/>）——只有这样「覆写」才是**可观测**的。
/// 全程**只读 + 注入**：枚举缝 / 存活缝 / 登记目录缝 / 清除动作缝全部注入；
/// **绝不启动 / 附着 / 关闭 / 杀死任何真实进程**（<c>KillOwnInstance</c> 一律注入记录器）。
/// </para>
/// </summary>
[Collection("CadAgentRegistrySeams")]
public class VendorUnprovenRound3Tests : IDisposable
{
    private readonly Func<string[]> _origNames = VendorGuard.ProcessNames;
    private readonly TimeSpan _origWait = VendorGuard.GuardWait;
    private readonly TimeSpan _origPoll = VendorGuard.PollInterval;
    private readonly Func<string, VendorProcessSnapshot[]> _origEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly Func<int> _origCurrentPid = VendorGuard.CurrentProcessId;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly Action<int> _origKill = VendorGuard.KillOwnInstance;
    private readonly Func<int, bool> _origUnprovenAuth = VendorGuard.UnprovenKillAuthorized;
    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly string _registryDir;

    public VendorUnprovenRound3Tests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t9r3-core-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_registryDir);
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        VendorGuard.PollInterval = TimeSpan.FromMilliseconds(20);
        VendorGuard.GuardWait = TimeSpan.FromMilliseconds(120);
        VendorGuard.CurrentProcessId = () => 42;
        // 本文件内绝不真杀。
        VendorGuard.KillOwnInstance = _ => throw new InvalidOperationException("单元测试不得真的杀进程");
    }

    public void Dispose()
    {
        VendorGuard.ProcessNames = _origNames;
        VendorGuard.GuardWait = _origWait;
        VendorGuard.PollInterval = _origPoll;
        VendorGuard.InstanceEnumerator = _origEnumerator;
        VendorGuard.ProcessAlive = _origAlive;
        VendorGuard.CurrentProcessId = _origCurrentPid;
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
        VendorGuard.KillOwnInstance = _origKill;
        VendorGuard.UnprovenKillAuthorized = _origUnprovenAuth;
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    private static readonly DateTime Start = new(2027, 1, 1, 3, 16, 31, DateTimeKind.Utc);

    private static VendorProcessSnapshot Snap(int pid, DateTime? start = null, bool visible = false) =>
        new(pid, start ?? Start, visible, null);

    /// <summary>把一条「登记进程＝<paramref name="owner"/>」的记录写进**真实登记文件**。</summary>
    private static void SeedRecordInFile(string processName, int pid, DateTime start, int owner, bool unproven)
    {
        File.WriteAllText(VendorInstanceRegistry.FilePathFor(processName),
            "[{\"Pid\":" + pid +
            ",\"StartTimeUtc\":\"" + start.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") + "\"" +
            ",\"Purpose\":\"other-task\"" +
            ",\"RecordedAtUtc\":\"" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") + "\"" +
            ",\"OwnerProcessId\":" + owner +
            ",\"Unproven\":" + (unproven ? "true" : "false") + "}]");
    }

    // ================= RegisterUnproven 不得移除他方存活记录 =================

    [Fact]
    public void RegisterUnproven_DoesNotRemoveForeignLiveProvenRecord()
    {
        // 登记进程 999 仍存活且非本进程 → 它写的**已证实**记录绝不得被本方的未证实登记覆写。
        SeedRecordInFile("acad", 2852, Start, owner: 999, unproven: false);
        VendorGuard.ProcessAlive = pid => pid == 999;

        VendorInstanceRegistry.RegisterUnproven("acad", 2852, Start, "acad-unproven:test");

        var records = VendorInstanceRegistry.Read("acad");
        Assert.Equal(2, records.Count);
        var foreign = Assert.Single(records.Where(r => !r.Unproven));
        Assert.Equal(999, foreign.OwnerProcessId);
        Assert.Equal("other-task", foreign.Purpose);
        var ours = Assert.Single(records.Where(r => r.Unproven));
        Assert.Equal(Environment.ProcessId, ours.OwnerProcessId);
    }

    [Fact]
    public void RegisterUnproven_OwnerAliveUndeterminable_KeepsForeignRecord()
    {
        // 存活判定抛异常 → 保守当作「仍在跑」→ 记录受保护、不得被移除（fail-closed）。
        SeedRecordInFile("acad", 2852, Start, owner: 999, unproven: false);
        VendorGuard.ProcessAlive = _ => throw new InvalidOperationException("存活不可判定");

        VendorInstanceRegistry.RegisterUnproven("acad", 2852, Start, "acad-unproven:test");

        var records = VendorInstanceRegistry.Read("acad");
        Assert.Equal(2, records.Count);
        Assert.Single(records.Where(r => !r.Unproven && r.OwnerProcessId == 999));
    }

    [Fact]
    public void RegisterUnproven_RemovesOwnAndDeadForeignRecords()
    {
        // 已死登记进程 / 本进程自己的旧记录仍应被同 PID 覆盖（否则登记表无界增长）。
        SeedRecordInFile("acad", 2852, Start, owner: 999, unproven: false);
        VendorGuard.ProcessAlive = _ => false;   // 999 已不在

        VendorInstanceRegistry.RegisterUnproven("acad", 2852, Start, "acad-unproven:test");

        var record = Assert.Single(VendorInstanceRegistry.Read("acad"));
        Assert.True(record.Unproven);
        Assert.Equal(Environment.ProcessId, record.OwnerProcessId);
    }

    // ================= TryClearUnprovenInstance 发出清除前必须再查他方存活登记 =================

    [Fact]
    public void TryClearUnproven_ForeignLiveProvenRecordCoexists_RefusesToKill()
    {
        // 本方未证实登记（精确点名授权齐备）与**另一存活任务的已证实登记**共存于同一 PID+启动时间。
        // 旧实现只看第一条未证实记录（`fresh`），条件⑥被我们自己的记录绕过 → 会杀掉另一任务的实例。
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        SeedRecordInFile("acad", 2852, Start, owner: 999, unproven: false);
        VendorGuard.ProcessAlive = pid => pid == 999;
        VendorInstanceRegistry.RegisterUnproven("acad", 2852, Start, "acad-unproven:test");

        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(2852) };
        VendorGuard.UnprovenKillAuthorized = pid => pid == 2852;   // 精确点名授权齐备

        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

        Assert.Empty(killed);
        Assert.Contains("另一任务派发", ex.Message);
        // 登记表也必须原封不动（清除被拒 → 不得顺手覆写）。
        Assert.Equal(2, VendorInstanceRegistry.Read("acad").Count);
    }

    [Fact]
    public void TryClearUnproven_NoForeignRecord_StillClearsAfterDoubleCheck()
    {
        // 正向对照：无他方存活登记时，精确点名授权 + 二次校验后仍须可清除（收紧不得误伤可恢复性）。
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.ProcessAlive = _ => false;
        VendorInstanceRegistry.RegisterUnproven("acad", 2852, Start, "acad-unproven:test");

        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.UnprovenKillAuthorized = pid => pid == 2852;
        int scans = 0;
        VendorGuard.InstanceEnumerator = _ =>
        {
            scans++;
            return scans <= 2 ? new[] { Snap(2852) } : Array.Empty<VendorProcessSnapshot>();
        };

        VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad);

        Assert.Equal(new[] { 2852 }, killed);
    }
}
