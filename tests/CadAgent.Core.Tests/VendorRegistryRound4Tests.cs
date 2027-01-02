using CadAgent.Core.Cad;

namespace CadAgent.Core.Tests;

/// <summary>
/// <b>T9 复审第四轮</b>：New-1（<c>Register</c> 不得删除他方存活任务的已证实记录）、
/// Minor-5（本进程判定统一走 <c>VendorGuard.CurrentProcessId()</c> 缝）与
/// 归属分类缺口（本方 <c>ProcessLauncher</c> 拉起的实例**必然带可见主窗口** → 旧实现一律判
/// <c>UserSession</c> → 永久不可清理且与真用户会话不可区分）。
/// <para>
/// 全程**只读 + 注入**：枚举缝 / 存活缝 / 清除动作缝全部注入；
/// <b>绝不启动 / 附着 / 关闭 / 杀死任何真实进程</b>（<c>KillOwnInstance</c> 一律注入记录器）。
/// </para>
/// <para>
/// **隔离口径**：本类**不覆盖</b> <c>VendorInstanceRegistry.PathProvider</c>——
/// 既有 <c>TestInstanceRegistryGuardTests</c> 断言的是「装配级默认落点」，任何并行覆盖该缝的类
/// 都会让它变 flaky（本轮已实测）。本类改用**每实例唯一的进程名**实现登记文件隔离
/// （落点仍在装配级守卫的进程级临时目录内）。
/// </para>
/// </summary>
public class VendorRegistryRound4Tests : IDisposable
{
    private readonly Func<string[]> _origNames = VendorGuard.ProcessNames;
    private readonly TimeSpan _origWait = VendorGuard.GuardWait;
    private readonly TimeSpan _origPoll = VendorGuard.PollInterval;
    private readonly Func<string, VendorProcessSnapshot[]> _origEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly Func<int> _origCurrentPid = VendorGuard.CurrentProcessId;
    private readonly Action<int> _origKill = VendorGuard.KillOwnInstance;
    private readonly Func<int, bool> _origUnprovenAuth = VendorGuard.UnprovenKillAuthorized;
    private readonly bool _origKillEnabled = VendorGuard.KillOwnInstancesEnabled;

    /// <summary>每实例唯一的进程名（登记文件隔离；不覆盖 PathProvider）。</summary>
    private readonly string _name = "acad-t9r4-" + Guid.NewGuid().ToString("N");

    private readonly VendorProfile _profile;

    public VendorRegistryRound4Tests()
    {
        _profile = new VendorProfile("AutoCAD", "AutoCAD.Application.21", _name, BlocksAddNameFirst: false);
        VendorGuard.PollInterval = TimeSpan.FromMilliseconds(20);
        VendorGuard.GuardWait = TimeSpan.FromMilliseconds(120);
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
        VendorGuard.KillOwnInstance = _origKill;
        VendorGuard.UnprovenKillAuthorized = _origUnprovenAuth;
        VendorGuard.KillOwnInstancesEnabled = _origKillEnabled;
        try { File.Delete(VendorInstanceRegistry.FilePathFor(_name)); } catch { /* 清理失败不影响用例 */ }
    }

    private static readonly DateTime Start = new(2027, 1, 1, 3, 16, 31, DateTimeKind.Utc);

    private static VendorProcessSnapshot Snap(int pid, DateTime? start = null, bool visible = false, string? title = null) =>
        new(pid, start ?? Start, visible, title);

    /// <summary>把一条「登记进程＝<paramref name="owner"/>」的记录写进**真实登记文件**。</summary>
    private void SeedRecordInFile(int pid, DateTime start, int owner, bool unproven, bool launchedByProcess = false)
    {
        string path = VendorInstanceRegistry.FilePathFor(_name);
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path,
            "[{\"Pid\":" + pid +
            ",\"StartTimeUtc\":\"" + start.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") + "\"" +
            ",\"Purpose\":\"other-task\"" +
            ",\"RecordedAtUtc\":\"" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") + "\"" +
            ",\"OwnerProcessId\":" + owner +
            ",\"Unproven\":" + (unproven ? "true" : "false") +
            ",\"LaunchedByProcess\":" + (launchedByProcess ? "true" : "false") + "}]");
    }

    // ================= New-1：Register 不得删除他方存活任务的已证实记录 =================

    [Fact]
    public void Register_DoesNotRemoveForeignLiveProvenRecord()
    {
        // 另一活着的 CadAgent 任务（PID 999）已把 PID=2852 登记为**它自己的已证实**实例。
        // 旧实现 `RemoveAll(r => r.Pid == pid)` 会把它一并删掉 → 对方失去 Own 分类。
        SeedRecordInFile(2852, Start, owner: 999, unproven: false);
        VendorGuard.ProcessAlive = pid => pid == 999;

        VendorInstanceRegistry.Register(_name, 2852, Start, "acad-tarch:TElec20V5");

        var records = VendorInstanceRegistry.Read(_name);
        Assert.Equal(2, records.Count);
        var foreign = Assert.Single(records.Where(r => r.OwnerProcessId == 999));
        Assert.False(foreign.Unproven);
        Assert.Equal("other-task", foreign.Purpose);
    }

    [Fact]
    public void Register_OwnerAliveUndeterminable_KeepsForeignRecord()
    {
        // 存活判定抛异常 → 保守当作「仍在跑」→ 记录受保护、不得被移除（fail-closed）。
        SeedRecordInFile(2852, Start, owner: 999, unproven: false);
        VendorGuard.ProcessAlive = _ => throw new InvalidOperationException("存活不可判定");

        VendorInstanceRegistry.Register(_name, 2852, Start, "acad-tarch:TElec20V5");

        var records = VendorInstanceRegistry.Read(_name);
        Assert.Equal(2, records.Count);
        Assert.Single(records.Where(r => r.OwnerProcessId == 999 && !r.Unproven));
    }

    [Fact]
    public void Register_RemovesOwnAndDeadForeignRecords()
    {
        // 正向对照：已死登记进程 / 本进程自己的旧记录仍被同 PID 覆盖（否则登记表无界增长）。
        SeedRecordInFile(2852, Start, owner: 999, unproven: false);
        VendorGuard.ProcessAlive = _ => false;   // 999 已不在

        VendorInstanceRegistry.Register(_name, 2852, Start, "acad-tarch:TElec20V5");

        var record = Assert.Single(VendorInstanceRegistry.Read(_name));
        Assert.False(record.Unproven);
        Assert.Equal("acad-tarch:TElec20V5", record.Purpose);
    }

    [Fact]
    public void Register_UsesCurrentProcessIdSeam_NotEnvironmentProcessId()
    {
        // T9 复审第四轮 Minor-5：存活/本进程判定的缝口径必须统一。
        // 旧实现用 Environment.ProcessId，而 VendorGuard 各处用 CurrentProcessId() 缝——
        // 生产两者相等，测试里分裂：缝声明「本进程是 42」时，本进程自己写的记录会被误判成他方。
        SeedRecordInFile(2852, Start, owner: 42, unproven: false);
        VendorGuard.CurrentProcessId = () => 42;
        VendorGuard.ProcessAlive = _ => true;   // 42 活着，但它**是本进程**（按缝）

        VendorInstanceRegistry.Register(_name, 2852, Start, "acad-tarch:TElec20V5");

        // 本进程自己的旧记录必须被同 PID 覆盖（表不无界增长）——旧实现会保留它 → 2 条。
        var record = Assert.Single(VendorInstanceRegistry.Read(_name));
        Assert.Equal("acad-tarch:TElec20V5", record.Purpose);
    }

    // ================= 归属分类缺口：可见窗口规则的最窄例外 =================

    private static readonly int Self = Environment.ProcessId;

    [Fact]
    public void Classify_VisibleWindow_OwnProvenLaunchRecordByThisProcess_IsOwn()
    {
        // 本方 ProcessLauncher 拉起的实例必然带可见主窗口（事故实例已证）。
        // 只有**本进程自己**的、**LaunchedByProcess** 的已证实启动登记 + 启动时间一致，才允许判 Own。
        var records = new[]
        {
            new VendorLaunchRecord(2852, Start, "acad-tarch:TElec20V5", DateTime.UtcNow, Self)
            {
                LaunchedByProcess = true,
                // T9 收口轮（第五轮）Important-1：本判据**只补字段、不放宽**——Own 现在还要求
                // 「记录由本次进程生命周期写下」。
                OwnerStartTimeUtc = VendorInstanceOwnershipClassifier.CurrentProcessStartUtc(),
            },
        };

        var ownership = VendorInstanceOwnershipClassifier.Classify(
            Snap(2852, visible: true, title: "TElec20V5"), records, currentProcessId: Self, ownerProcessAlive: _ => true);

        Assert.Equal(VendorInstanceOwnership.Own, ownership);
    }

    [Fact]
    public void Classify_VisibleWindow_ComActivationRecord_StaysUserSession()
    {
        // **绝不得放宽**：COM 激活路径写下的登记（LaunchedByProcess=false）不带豁免——
        // COM 激活得到无窗口实例，出现可见窗口即用户接管，必须仍判 UserSession
        // （既有 M③ 断言 `M3_Classify_RegisteredButVisibleWindow_IsUserSessionNotOwn` 亦钉住此点）。
        var records = new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, Self) };

        var ownership = VendorInstanceOwnershipClassifier.Classify(
            Snap(2852, visible: true, title: "Drawing1.dwg - AutoCAD 2017"), records, currentProcessId: Self, ownerProcessAlive: _ => true);

        Assert.Equal(VendorInstanceOwnership.UserSession, ownership);
    }

    [Fact]
    public void Classify_VisibleWindow_DeadOwnerRecord_StaysUserSession()
    {
        // **绝不得放宽**：即使带 LaunchedByProcess，**登记进程已死**的记录也不得覆盖可见窗口规则
        // （无法区分 PID 复用后的真用户会话）。
        var records = new[]
        {
            new VendorLaunchRecord(2852, Start, "acad-tarch:TElec20V5", DateTime.UtcNow, 999)
            {
                LaunchedByProcess = true,
            },
        };

        var ownership = VendorInstanceOwnershipClassifier.Classify(
            Snap(2852, visible: true, title: "user.dwg"), records, currentProcessId: Self, ownerProcessAlive: _ => false);

        Assert.Equal(VendorInstanceOwnership.UserSession, ownership);
    }

    [Fact]
    public void Classify_VisibleWindow_UnprovenRecord_StaysUserSession()
    {
        // 未证实记录绝不参与 Own 分类（可见窗口规则亦然）。
        var records = new[]
        {
            new VendorLaunchRecord(2852, Start, "acad-unproven:x", DateTime.UtcNow, Self)
            {
                Unproven = true,
                LaunchedByProcess = true,
            },
        };

        var ownership = VendorInstanceOwnershipClassifier.Classify(
            Snap(2852, visible: true), records, currentProcessId: Self, ownerProcessAlive: _ => true);

        Assert.Equal(VendorInstanceOwnership.UserSession, ownership);
    }

    [Fact]
    public void Classify_VisibleWindow_StartTimeMismatch_StaysUserSession()
    {
        // PID 复用窗口：启动时间不一致 → 不得判 Own。
        var records = new[]
        {
            new VendorLaunchRecord(2852, Start, "acad-tarch:x", DateTime.UtcNow, Self)
            {
                LaunchedByProcess = true,
            },
        };

        var ownership = VendorInstanceOwnershipClassifier.Classify(
            Snap(2852, Start.AddMinutes(30), visible: true), records, currentProcessId: Self, ownerProcessAlive: _ => true);

        Assert.Equal(VendorInstanceOwnership.UserSession, ownership);
    }

    [Fact]
    public void Classify_VisibleWindow_ForeignLiveRecord_StaysUserSession()
    {
        // 他方存活任务的记录不参与例外。
        var records = new[]
        {
            new VendorLaunchRecord(2852, Start, "acad-tarch:other", DateTime.UtcNow, 999)
            {
                LaunchedByProcess = true,
            },
        };

        var ownership = VendorInstanceOwnershipClassifier.Classify(
            Snap(2852, visible: true), records, currentProcessId: Self, ownerProcessAlive: _ => true);

        Assert.Equal(VendorInstanceOwnership.UserSession, ownership);
    }

    [Fact]
    public void Classify_VisibleWindow_NoRecords_StaysUserSession()
    {
        // 无任何登记 → 可见窗口一律用户会话（既有 M③ 断言不得被削弱）。
        var ownership = VendorInstanceOwnershipClassifier.Classify(
            Snap(2852, visible: true), Array.Empty<VendorLaunchRecord>(), currentProcessId: Self, ownerProcessAlive: _ => true);

        Assert.Equal(VendorInstanceOwnership.UserSession, ownership);
    }

    // ================= 两条清除路径同口径 =================

    [Fact]
    public void TryClearOwn_VisibleWindowOwnProvenLaunchRecord_ClearsAfterDoubleCheck()
    {
        // 本方 /p 拉起的可见窗口实例：经授权 + 二次校验后**必须可清除**（否则永久卡死）。
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.KillOwnInstancesEnabled = true;
        try
        {
            VendorGuard.ProcessAlive = _ => false;
            VendorInstanceRegistry.Register(_name, 2852, Start, "acad-tarch:TElec20V5", launchedByProcess: true);
            VendorGuard.ProcessNames = () => new[] { _name };
            int scans = 0;
            VendorGuard.InstanceEnumerator = _ =>
            {
                scans++;
                return scans <= 2 ? new[] { Snap(2852, visible: true, title: "TElec20V5") } : Array.Empty<VendorProcessSnapshot>();
            };

            VendorGuard.EnsureNoForeignInstance(_profile);

            Assert.Equal(new[] { 2852 }, killed);
        }
        finally { VendorGuard.KillOwnInstancesEnabled = false; }
    }

    [Fact]
    public void TryClearOwn_VisibleWindowDeadOwnerRecord_IsRefusedAndNotKilled()
    {
        // **绝不得放宽**：登记进程已死 + 可见窗口 → 必须是用户会话，不得清除。
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.KillOwnInstancesEnabled = true;
        try
        {
            SeedRecordInFile(2852, Start, owner: 999, unproven: false, launchedByProcess: true);
            VendorGuard.ProcessAlive = _ => false;   // 登记进程 999 已死
            VendorGuard.ProcessNames = () => new[] { _name };
            VendorGuard.InstanceEnumerator = _ => new[] { Snap(2852, visible: true, title: "user.dwg") };

            var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(_profile));

            Assert.Empty(killed);
            Assert.Contains("用户", ex.Message);
        }
        finally { VendorGuard.KillOwnInstancesEnabled = false; }
    }
}
