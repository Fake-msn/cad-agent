using CadAgent.Core.Cad;

namespace CadAgent.Core.Tests;

/// <summary>
/// T9：实例归属判定（Own / UserSession / Unknown）与启动登记的单元测试。
/// 全程**只读 + 注入**：枚举缝、存活缝、登记文件路径缝全部注入，
/// **绝不启动 / 附着 / 关闭 / 杀死任何真实进程**（<c>KillOwnInstance</c> 缝在本文件内一律注入记录器）。
/// </summary>
[Collection("CadAgentRegistrySeams")]
public class VendorInstanceOwnershipTests : IDisposable
{
    private readonly Func<string, VendorProcessSnapshot[]> _origEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly Func<int> _origCurrentPid = VendorGuard.CurrentProcessId;
    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly Action<int> _origKill = VendorGuard.KillOwnInstance;
    private readonly bool _origKillEnabled = VendorGuard.KillOwnInstancesEnabled;
    private readonly string _registryDir;

    public VendorInstanceOwnershipTests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t9-registry-{Guid.NewGuid():N}");
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        // 默认：本文件内绝不真杀（即便 KillOwnInstancesEnabled 被打开）。
        VendorGuard.KillOwnInstance = _ => throw new InvalidOperationException("单元测试不得真的杀进程");
        VendorGuard.KillOwnInstancesEnabled = false;
    }

    public void Dispose()
    {
        VendorGuard.InstanceEnumerator = _origEnumerator;
        VendorGuard.ProcessAlive = _origAlive;
        VendorGuard.CurrentProcessId = _origCurrentPid;
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
        VendorGuard.KillOwnInstance = _origKill;
        VendorGuard.KillOwnInstancesEnabled = _origKillEnabled;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 临时目录清理失败不影响用例 */ }
    }

    private static VendorProcessSnapshot Snap(int pid, bool visible = false, string? title = null, DateTime? start = null) =>
        new(pid, start ?? new DateTime(2027, 1, 1, 3, 16, 31, DateTimeKind.Utc), visible, title);

    // ---- 分类：三类归属各有非空断言 ----

    [Fact]
    public void Classify_RegistryHitWithDeadOwner_IsOwn()
    {
        var records = new[] { new VendorLaunchRecord(2852, Snap(2852).StartTimeUtc, "acad-com", DateTime.UtcNow, OwnerProcessId: 999) };
        var ownership = VendorInstanceOwnershipClassifier.Classify(Snap(2852), records, currentProcessId: 1, _ => false);
        Assert.Equal(VendorInstanceOwnership.Own, ownership);
    }

    [Fact]
    public void Classify_RegistryHitWithSelfOwner_IsOwn()
    {
        // T9 收口轮（第五轮）Important-1：本判据**只补字段、不放宽**——记录现在还必须证明
        // 「由本次进程生命周期写下」（OwnerStartTimeUtc 与本进程启动时间 ±1s 一致）。
        var records = new[]
        {
            new VendorLaunchRecord(2852, Snap(2852).StartTimeUtc, "acad-com", DateTime.UtcNow, OwnerProcessId: 42)
            {
                OwnerStartTimeUtc = VendorInstanceOwnershipClassifier.CurrentProcessStartUtc(),
            },
        };
        var ownership = VendorInstanceOwnershipClassifier.Classify(Snap(2852), records, currentProcessId: 42, _ => true);
        Assert.Equal(VendorInstanceOwnership.Own, ownership);
    }

    [Fact]
    public void Classify_RegistryHitButOwnerStillAliveAndNotSelf_IsNotOwn()
    {
        // 另一任务派发：登记进程仍活着且不是本进程 → 不得判为本工具残留（否则可能被误清）。
        var records = new[] { new VendorLaunchRecord(2852, Snap(2852).StartTimeUtc, "acad-com", DateTime.UtcNow, OwnerProcessId: 777) };
        var ownership = VendorInstanceOwnershipClassifier.Classify(Snap(2852), records, currentProcessId: 42, _ => true);
        Assert.Equal(VendorInstanceOwnership.Unknown, ownership);
    }

    [Fact]
    public void Classify_VisibleWindow_IsUserSession()
    {
        var ownership = VendorInstanceOwnershipClassifier.Classify(
            Snap(7, visible: true, title: "Drawing1.dwg - AutoCAD 2017"), Array.Empty<VendorLaunchRecord>(), 42, _ => false);
        Assert.Equal(VendorInstanceOwnership.UserSession, ownership);
    }

    [Fact]
    public void Classify_NoWindowAndUnregistered_IsUnknown()
    {
        var ownership = VendorInstanceOwnershipClassifier.Classify(
            Snap(8), Array.Empty<VendorLaunchRecord>(), 42, _ => false);
        Assert.Equal(VendorInstanceOwnership.Unknown, ownership);
    }

    [Fact]
    public void Classify_RegistryPidMatchesButStartTimeDiffers_IsNotOwn()
    {
        // PID 复用窗口：同 PID 不同启动时间不得判 Own（fail-closed）。
        var records = new[] { new VendorLaunchRecord(2852, new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc), "acad-com", DateTime.UtcNow, 999) };
        var ownership = VendorInstanceOwnershipClassifier.Classify(Snap(2852), records, 42, _ => false);
        Assert.Equal(VendorInstanceOwnership.Unknown, ownership);
    }

    [Fact]
    public void Classify_RegistryStartTimeUnreadable_IsNotOwn()
    {
        var records = new[] { new VendorLaunchRecord(2852, null, "acad-com", DateTime.UtcNow, 999) };
        var ownership = VendorInstanceOwnershipClassifier.Classify(Snap(2852), records, 42, _ => false);
        Assert.Equal(VendorInstanceOwnership.Unknown, ownership);
    }

    // ---- 扫描：只读 + 枚举失败 fail-closed ----

    [Fact]
    public void ScanInstances_EnumerationThrows_FailsClosedToUnknownAndDoesNotThrow()
    {
        VendorGuard.InstanceEnumerator = _ => throw new InvalidOperationException("boom");
        VendorInstanceOwnershipClassifier.RecordsReader = _ => Array.Empty<VendorLaunchRecord>();

        VendorInstanceScan scan = VendorGuard.ScanInstances(VendorProfiles.Acad);

        Assert.True(scan.EnumerationFailed);
        Assert.Contains("boom", scan.Error);
        Assert.NotEmpty(scan.Instances);
        Assert.All(scan.Instances, i => Assert.Equal(VendorInstanceOwnership.Unknown, i.Ownership));
    }

    [Fact]
    public void ScanInstances_ClassifiesEachSnapshot()
    {
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            Snap(101, visible: true, title: "user.dwg"),
            Snap(102),
        };
        VendorInstanceOwnershipClassifier.RecordsReader = _ => Array.Empty<VendorLaunchRecord>();

        VendorInstanceScan scan = VendorGuard.ScanInstances(VendorProfiles.Acad);

        Assert.False(scan.EnumerationFailed);
        Assert.Equal(2, scan.Instances.Count);
        Assert.True(scan.Has(VendorInstanceOwnership.UserSession));
        Assert.True(scan.Has(VendorInstanceOwnership.Unknown));
        Assert.False(scan.Has(VendorInstanceOwnership.Own));
    }

    // ---- 启动登记：写 / 读 / 移除 ----

    [Fact]
    public void Registry_RegisterThenRead_RoundTripsAllFields()
    {
        var start = new DateTime(2027, 1, 1, 3, 16, 31, DateTimeKind.Utc);
        VendorInstanceRegistry.Register("acad", 2852, start, "acad-com");

        var records = VendorInstanceRegistry.Read("acad");

        var record = Assert.Single(records);
        Assert.Equal(2852, record.Pid);
        Assert.Equal(start, record.StartTimeUtc);
        Assert.Equal("acad-com", record.Purpose);
        Assert.True(record.RecordedAtUtc > DateTime.UtcNow.AddMinutes(-5));
        Assert.Equal(Environment.ProcessId, record.OwnerProcessId);
    }

    [Fact]
    public void Registry_Unregister_RemovesOnlyThatPid()
    {
        VendorInstanceRegistry.Register("acad", 1, null, "a");
        VendorInstanceRegistry.Register("acad", 2, null, "b");

        Assert.True(VendorInstanceRegistry.Unregister("acad", 1));

        var records = VendorInstanceRegistry.Read("acad");
        var record = Assert.Single(records);
        Assert.Equal(2, record.Pid);
    }

    [Fact]
    public void Registry_Unregister_MissingPid_ReturnsFalse()
    {
        Assert.False(VendorInstanceRegistry.Unregister("acad", 4242));
    }

    [Fact]
    public void Registry_Read_CorruptFile_ReturnsEmptyNotThrow()
    {
        Directory.CreateDirectory(_registryDir);
        File.WriteAllText(VendorInstanceRegistry.FilePathFor("acad"), "{ this is not json ");
        Assert.Empty(VendorInstanceRegistry.Read("acad"));
    }

    [Fact]
    public void Registry_Read_MissingFile_ReturnsEmpty()
    {
        Assert.Empty(VendorInstanceRegistry.Read("acad"));
    }

    [Fact]
    public void Registry_IsolatesPerProcessName()
    {
        VendorInstanceRegistry.Register("acad", 1, null, "a");
        Assert.Empty(VendorInstanceRegistry.Read("ZWCAD"));
        Assert.Single(VendorInstanceRegistry.Read("acad"));
    }
}
