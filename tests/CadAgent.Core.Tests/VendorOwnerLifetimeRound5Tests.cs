using CadAgent.Core.Cad;

namespace CadAgent.Core.Tests;

/// <summary>
/// <b>T9 收口轮（第五轮）Important-1</b>：归属接受点必须证明「这条登记确实由**本次进程生命周期**写下」。
/// <para>
/// 缺口：第四轮的两个接受点只比 <c>OwnerProcessId == currentProcessId</c>（**PID 号**）。
/// 上一 CadAgent 进程崩溃未 <c>Unregister</c> → 新进程复用到同一 PID → 陈旧的
/// <c>LaunchedByProcess=true</c> 记录会被当成「本进程自己写的」，其残留实例（已被用户接管出窗口）
/// 即可被判 <c>Own</c>，在 <c>CADAGENT_ALLOW_KILL_OWN_INSTANCE=1</c> 下可被清除。
/// </para>
/// <para>
/// 修法：新增 <see cref="VendorLaunchRecord.OwnerStartTimeUtc"/>（写下该记录的进程自身的启动时间，UTC），
/// 两处接受点（<c>HasOwnProvenLaunchRecord</c> 与 <c>Classify</c> 无窗口路径）**追加**一条
/// <c>OwnerStartTimeUtc != null &amp;&amp; 与本进程启动时间 ±1s 一致</c> 的必要条件。
/// <b>方向只收紧</b>：旧登记缺该字段 → <c>null</c> → 一律 fail-closed 不得判 <c>Own</c>。
/// </para>
/// <para>
/// 全程**只读 + 注入**：枚举缝 / 存活缝 / 登记目录缝 / 清除动作缝全部注入；
/// <b>绝不启动 / 附着 / 关闭 / 杀死任何真实进程</b>（本类连 <c>KillOwnInstance</c> 都不触碰，
/// 只调纯函数 <c>Classify</c> 与只读的 <c>HasOwnProvenLaunchRecord</c>）。
/// </para>
/// </summary>
[Collection("CadAgentRegistrySeams")]
public class VendorOwnerLifetimeRound5Tests : IDisposable
{
    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly Func<DateTime?> _origCurrentStart = VendorInstanceOwnershipClassifier.CurrentProcessStartUtc;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly Func<int> _origCurrentPid = VendorGuard.CurrentProcessId;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly string _registryDir;

    public VendorOwnerLifetimeRound5Tests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t9r5-lifetime-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_registryDir);
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        // 读**真实登记文件**：写侧/读侧的 OwnerStartTimeUtc 往返必须可观测。
        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        VendorGuard.CurrentProcessId = () => 42;
        VendorGuard.ProcessAlive = _ => true;
    }

    public void Dispose()
    {
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        VendorInstanceOwnershipClassifier.CurrentProcessStartUtc = _origCurrentStart;
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
        VendorGuard.CurrentProcessId = _origCurrentPid;
        VendorGuard.ProcessAlive = _origAlive;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    private const int Pid = 2852;
    private const int SelfPid = 42;

    private static readonly DateTime Start = new(2027, 1, 1, 3, 16, 31, DateTimeKind.Utc);

    private static VendorProcessSnapshot Snap(bool visible = false, string? title = null) =>
        new(Pid, Start, visible, title);

    /// <summary>本进程生命周期写下的记录（<c>OwnerStartTimeUtc</c> 与当前进程启动时间一致）。</summary>
    private static VendorLaunchRecord RecordByThisProcess(bool launchedByProcess) =>
        new(Pid, Start, "acad-tarch:TElec20V5", DateTime.UtcNow, SelfPid)
        {
            LaunchedByProcess = launchedByProcess,
            OwnerStartTimeUtc = VendorInstanceOwnershipClassifier.CurrentProcessStartUtc(),
        };

    /// <summary>旧登记：<c>Pid</c> / <c>StartTimeUtc</c> / <c>LaunchedByProcess</c> / <c>OwnerProcessId</c> 全部命中，
    /// 唯独缺 <c>OwnerStartTimeUtc</c>（<c>null</c>）。</summary>
    private static VendorLaunchRecord LegacyRecordWithoutOwnerStart(bool launchedByProcess) =>
        new(Pid, Start, "acad-tarch:TElec20V5", DateTime.UtcNow, SelfPid)
        {
            LaunchedByProcess = launchedByProcess,
            OwnerStartTimeUtc = null,
        };

    /// <summary>PID 复用：陈旧记录由**上一进程实例**写下（<c>OwnerStartTimeUtc</c> 与本进程启动时间不一致）。</summary>
    private static VendorLaunchRecord RecordByPreviousProcessWithSamePid(bool launchedByProcess)
    {
        DateTime? now = VendorInstanceOwnershipClassifier.CurrentProcessStartUtc();
        DateTime stale = (now ?? DateTime.UtcNow).AddHours(-3);
        return new VendorLaunchRecord(Pid, Start, "acad-tarch:TElec20V5", DateTime.UtcNow, SelfPid)
        {
            LaunchedByProcess = launchedByProcess,
            OwnerStartTimeUtc = stale,
        };
    }

    // ================= ① 本进程写的记录仍判 Own（证明没有把正常路径改坏） =================

    [Fact]
    public void VisibleWindow_RecordWrittenByThisProcessLifetime_StillOwn()
    {
        // 可见窗口路径：只有本进程自己的 LaunchedByProcess 已证实记录才允许判 Own（第四轮最窄例外）。
        var records = new[] { RecordByThisProcess(launchedByProcess: true) };

        var ownership = VendorInstanceOwnershipClassifier.Classify(
            Snap(visible: true, title: "TElec20V5"), records, SelfPid, _ => true);

        Assert.Equal(VendorInstanceOwnership.Own, ownership);
    }

    [Fact]
    public void NoWindow_RecordWrittenByThisProcessLifetime_StillOwn()
    {
        // 无窗口路径：登记进程＝本进程 + 记录出自本次进程生命周期 → 仍判 Own。
        var records = new[] { RecordByThisProcess(launchedByProcess: false) };

        var ownership = VendorInstanceOwnershipClassifier.Classify(Snap(), records, SelfPid, _ => true);

        Assert.Equal(VendorInstanceOwnership.Own, ownership);
    }

    [Fact]
    public void VisibleWindow_RecordWrittenByRealRegister_StillOwn()
    {
        // 端到端写侧证明：`Register` 写下的记录自带 OwnerStartTimeUtc，正常路径不得被收紧改坏。
        VendorInstanceRegistry.Register("acad", Pid, Start, "acad-tarch:TElec20V5", launchedByProcess: true);
        VendorGuard.CurrentProcessId = () => Environment.ProcessId;   // 写侧用 Environment.ProcessId（Minor-3 本轮不改）

        var record = Assert.Single(VendorInstanceRegistry.Read("acad"));
        Assert.True(record.LaunchedByProcess);
        Assert.NotNull(record.OwnerStartTimeUtc);

        Assert.True(VendorGuard.HasOwnProvenLaunchRecord("acad", Pid, Start));
    }

    // ================= ② 旧记录（OwnerStartTimeUtc == null）一律不得判 Own =================

    [Fact]
    public void VisibleWindow_LegacyRecordWithoutOwnerStart_IsNotOwn()
    {
        // Pid / StartTimeUtc / LaunchedByProcess / OwnerProcessId 全部命中，只缺 OwnerStartTimeUtc。
        var records = new[] { LegacyRecordWithoutOwnerStart(launchedByProcess: true) };

        var ownership = VendorInstanceOwnershipClassifier.Classify(
            Snap(visible: true, title: "user.dwg"), records, SelfPid, _ => true);

        Assert.Equal(VendorInstanceOwnership.UserSession, ownership);
        Assert.NotEqual(VendorInstanceOwnership.Own, ownership);
    }

    [Fact]
    public void NoWindow_LegacyRecordWithoutOwnerStart_IsNotOwn()
    {
        var records = new[] { LegacyRecordWithoutOwnerStart(launchedByProcess: true) };

        var ownership = VendorInstanceOwnershipClassifier.Classify(Snap(), records, SelfPid, _ => true);

        // 无窗口路径退化为 Unknown；**绝不得**经「登记进程已死 → Own」的残留清理路径复活
        // （ownerProcessAlive 返回 false 亦然）。
        Assert.Equal(VendorInstanceOwnership.Unknown, ownership);
        Assert.NotEqual(VendorInstanceOwnership.Own, ownership);
    }

    [Fact]
    public void NoWindow_LegacyRecordWithoutOwnerStart_EvenIfOwnerLooksDead_IsNotOwn()
    {
        // 纵深：即使存活缝声称「本进程号已死」，本进程号命中的陈旧记录也不得判 Own。
        var records = new[] { LegacyRecordWithoutOwnerStart(launchedByProcess: true) };

        var ownership = VendorInstanceOwnershipClassifier.Classify(Snap(), records, SelfPid, _ => false);

        Assert.Equal(VendorInstanceOwnership.Unknown, ownership);
    }

    [Fact]
    public void VendorGuard_LegacyRecordWithoutOwnerStart_IsNotOwnProven()
    {
        VendorInstanceOwnershipClassifier.RecordsReader = _ => new[] { LegacyRecordWithoutOwnerStart(true) };

        Assert.False(VendorGuard.HasOwnProvenLaunchRecord("acad", Pid, Start));
    }

    // ================= ③ 模拟 PID 复用（OwnerStartTimeUtc 与当前进程启动时间不一致） =================

    [Fact]
    public void VisibleWindow_PidReuseStaleRecord_IsNotOwn()
    {
        var records = new[] { RecordByPreviousProcessWithSamePid(launchedByProcess: true) };

        var ownership = VendorInstanceOwnershipClassifier.Classify(
            Snap(visible: true, title: "user.dwg"), records, SelfPid, _ => true);

        Assert.Equal(VendorInstanceOwnership.UserSession, ownership);
        Assert.NotEqual(VendorInstanceOwnership.Own, ownership);
    }

    [Fact]
    public void NoWindow_PidReuseStaleRecord_IsNotOwn()
    {
        var records = new[] { RecordByPreviousProcessWithSamePid(launchedByProcess: true) };

        var ownership = VendorInstanceOwnershipClassifier.Classify(Snap(), records, SelfPid, _ => true);

        Assert.Equal(VendorInstanceOwnership.Unknown, ownership);
        Assert.NotEqual(VendorInstanceOwnership.Own, ownership);
    }

    [Fact]
    public void PidReuseStaleRecord_NotClearedUnderExplicitKillOptIn()
    {
        // 端到端安全口径：陈旧记录 + 显式授权门打开 → 仍**不得**被清除（只读断言，绝不真杀：
        // 本用例把清除动作缝注入记录器，且分类本身必须先判成非 Own）。
        var killed = new List<int>();
        var origKill = VendorGuard.KillOwnInstance;
        var origEnabled = VendorGuard.KillOwnInstancesEnabled;
        var origNames = VendorGuard.ProcessNames;
        var origEnumerator = VendorGuard.InstanceEnumerator;
        var origWait = VendorGuard.GuardWait;
        try
        {
            VendorGuard.KillOwnInstance = killed.Add;
            VendorGuard.KillOwnInstancesEnabled = true;
            VendorGuard.ProcessNames = () => new[] { "acad" };
            VendorGuard.InstanceEnumerator = _ => new[] { Snap(visible: true, title: "user.dwg") };
            VendorGuard.GuardWait = TimeSpan.FromMilliseconds(120);
            VendorInstanceOwnershipClassifier.RecordsReader = _ => new[] { RecordByPreviousProcessWithSamePid(true) };

            var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

            Assert.Empty(killed);
            Assert.Contains("用户会话", ex.Message);
            Assert.Contains("不代为关闭", ex.Message);
        }
        finally
        {
            VendorGuard.KillOwnInstance = origKill;
            VendorGuard.KillOwnInstancesEnabled = origEnabled;
            VendorGuard.ProcessNames = origNames;
            VendorGuard.InstanceEnumerator = origEnumerator;
            VendorGuard.GuardWait = origWait;
        }
    }

    // ================= ④ 写侧 / 读侧：OwnerStartTimeUtc 必须落盘与往返 =================

    [Fact]
    public void Register_WritesOwnerStartTimeUtc_RoundTripsThroughFile()
    {
        VendorInstanceRegistry.Register("acad", Pid, Start, "acad-com");

        var record = Assert.Single(VendorInstanceRegistry.Read("acad"));
        Assert.NotNull(record.OwnerStartTimeUtc);
        Assert.True(VendorInstanceOwnershipClassifier.StartTimeMatches(
            record.OwnerStartTimeUtc, VendorInstanceOwnershipClassifier.CurrentProcessStartUtc()));
    }

    [Fact]
    public void RegisterUnproven_WritesOwnerStartTimeUtc_RoundTripsThroughFile()
    {
        VendorInstanceRegistry.RegisterUnproven("acad", Pid, Start, "acad-unproven:test");

        var record = Assert.Single(VendorInstanceRegistry.Read("acad"));
        Assert.True(record.Unproven);
        Assert.NotNull(record.OwnerStartTimeUtc);
    }

    [Fact]
    public void WriteSide_SeamReturnsNull_RecordCanNeverBeOwn()
    {
        // 缝读不到本进程启动时间 → 写 null → 该记录**永不可能**判 Own（fail-closed）。
        VendorInstanceOwnershipClassifier.CurrentProcessStartUtc = () => null;
        VendorInstanceRegistry.Register("acad", Pid, Start, "acad-tarch:TElec20V5", launchedByProcess: true);

        var record = Assert.Single(VendorInstanceRegistry.Read("acad"));
        Assert.Null(record.OwnerStartTimeUtc);
    }

    [Fact]
    public void WriteSide_SeamThrows_RecordCanNeverBeOwn()
    {
        VendorInstanceOwnershipClassifier.CurrentProcessStartUtc = () => throw new InvalidOperationException("不可读");
        VendorInstanceRegistry.Register("acad", Pid, Start, "acad-tarch:TElec20V5", launchedByProcess: true);

        var record = Assert.Single(VendorInstanceRegistry.Read("acad"));
        Assert.Null(record.OwnerStartTimeUtc);
    }

    [Fact]
    public void ReadSide_LegacyJsonWithoutOwnerStartTimeUtc_DeserializesToNull()
    {
        // 旧登记文件（第四轮及以前写的）缺该字段 → 反序列化取默认 null → fail-closed。
        File.WriteAllText(VendorInstanceRegistry.FilePathFor("acad"),
            "[{\"Pid\":" + Pid +
            ",\"StartTimeUtc\":\"" + Start.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") + "\"" +
            ",\"Purpose\":\"acad-tarch:old\"" +
            ",\"RecordedAtUtc\":\"" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") + "\"" +
            ",\"OwnerProcessId\":" + SelfPid +
            ",\"Unproven\":false,\"LaunchedByProcess\":true}]");

        var record = Assert.Single(VendorInstanceRegistry.Read("acad"));
        Assert.Null(record.OwnerStartTimeUtc);
        Assert.True(record.LaunchedByProcess);
        Assert.Equal(SelfPid, record.OwnerProcessId);

        VendorGuard.CurrentProcessId = () => SelfPid;
        Assert.False(VendorGuard.HasOwnProvenLaunchRecord("acad", Pid, Start));
    }
}
