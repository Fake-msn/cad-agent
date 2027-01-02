using System.Diagnostics;
using CadAgent.Adapters.Acad;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// <b>T9 收口轮（第五轮）Minor-6</b>：<c>AcadRuntime.RegisterLaunchedInstance</c> 的
/// **CAD-free 单元红证据**。
/// <para>
/// 上一轮该方法是 <c>EnsureAppTArch</c> 内的 <c>private</c> 方法，只能「经编译 + 代码审查确认」，
/// 没有单元级红证据。本轮把它改 <c>internal</c>（**不改行为**）并新增
/// <see cref="AcadRuntime.LaunchStartTimeReader"/> 缝，于是可以在**零 CAD 进程**的前提下直接驱动它。
/// </para>
/// <para>
/// **全程不启动 / 不附着 / 不关闭 / 不杀死任何 CAD 进程**：
/// 「被启动句柄」用 <c>Process.GetCurrentProcess()</c>（**测试进程自身，绝非 CAD**），
/// 启动时间经 <see cref="AcadRuntime.LaunchStartTimeReader"/> 缝注入；
/// 登记目录 / 存活判定 / 本进程号读取缝全部注入；**从不调用**
/// <c>AcadRuntime.ProcessLauncher</c> / <c>CreateComInstance</c> / <c>AcadProbe</c>。
/// </para>
/// </summary>
public class AcadRegisterLaunchedInstanceRound5Tests : IDisposable
{
    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly Func<int> _origCurrentPid = VendorGuard.CurrentProcessId;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly Func<Process, DateTime?> _origLaunchStart = AcadRuntime.LaunchStartTimeReader;
    private readonly string _registryDir;

    private const int LaunchedPid = 4242;

    public AcadRegisterLaunchedInstanceRound5Tests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t9r5-acad-reg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_registryDir);
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        // 读**真实登记文件**：「是否登记」必须可观测。
        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        VendorGuard.CurrentProcessId = () => LaunchedPid;
        VendorGuard.ProcessAlive = _ => false;
    }

    public void Dispose()
    {
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
        VendorGuard.CurrentProcessId = _origCurrentPid;
        VendorGuard.ProcessAlive = _origAlive;
        AcadRuntime.LaunchStartTimeReader = _origLaunchStart;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    private static readonly DateTime Start = new(2027, 1, 1, 3, 16, 31, DateTimeKind.Utc);

    /// <summary>把一条「登记进程＝<paramref name="owner"/>」的**已证实**记录写进真实登记文件。</summary>
    private void SeedProvenRecordInFile(int pid, DateTime start, int owner)
    {
        File.WriteAllText(VendorInstanceRegistry.FilePathFor("acad"),
            "[{\"Pid\":" + pid +
            ",\"StartTimeUtc\":\"" + start.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") + "\"" +
            ",\"Purpose\":\"other-task\"" +
            ",\"RecordedAtUtc\":\"" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") + "\"" +
            ",\"OwnerProcessId\":" + owner +
            ",\"Unproven\":false,\"LaunchedByProcess\":true}]");
    }

    private static void AssertNothingRegistered() =>
        Assert.Empty(VendorInstanceRegistry.Read("acad"));

    // ================= ① 五条拒绝条件各自成立时**不登记** =================

    [Fact]
    public void Reject1_ProcessIdNotDeterminable_DoesNotRegister()
    {
        // PID 不可判定（<=0）→ 不登记。
        AcadRuntime.LaunchStartTimeReader = _ => Start;
        var rt = new AcadRuntime();

        rt.RegisterLaunchedInstance(new HashSet<int>(), processId: 0, Process.GetCurrentProcess(), "acad-tarch:TElec20V5");

        AssertNothingRegistered();
    }

    [Fact]
    public void Reject2_SnapshotFailed_DoesNotRegister()
    {
        // 激活前快照失败（beforePids == null）→ 不得登记任何 PID。
        AcadRuntime.LaunchStartTimeReader = _ => Start;
        var rt = new AcadRuntime();

        rt.RegisterLaunchedInstance(beforePids: null, processId: LaunchedPid, Process.GetCurrentProcess(), "acad-tarch:TElec20V5");

        AssertNothingRegistered();
    }

    [Fact]
    public void Reject3_PidAlreadyPresentBeforeLaunch_DoesNotRegister()
    {
        // 启动前已在场（beforePids.Contains(processId)）→ 不是本次启动产生，不登记。
        AcadRuntime.LaunchStartTimeReader = _ => Start;
        var rt = new AcadRuntime();

        rt.RegisterLaunchedInstance(new HashSet<int> { LaunchedPid }, LaunchedPid, Process.GetCurrentProcess(), "acad-tarch:TElec20V5");

        AssertNothingRegistered();
    }

    [Fact]
    public void Reject4_StartTimeUnreadable_DoesNotRegister()
    {
        // 启动时间不可读（缝抛异常）→ 登记了也判不成 Own，不登记。
        AcadRuntime.LaunchStartTimeReader = _ => throw new InvalidOperationException("启动时间不可读");
        var rt = new AcadRuntime();

        rt.RegisterLaunchedInstance(new HashSet<int>(), LaunchedPid, Process.GetCurrentProcess(), "acad-tarch:TElec20V5");

        AssertNothingRegistered();
    }

    [Fact]
    public void Reject4b_StartTimeNull_DoesNotRegister()
    {
        // 缝返回 null（同属「启动时间不可读」）→ 不登记。
        AcadRuntime.LaunchStartTimeReader = _ => null;
        var rt = new AcadRuntime();

        rt.RegisterLaunchedInstance(new HashSet<int>(), LaunchedPid, Process.GetCurrentProcess(), "acad-tarch:TElec20V5");

        AssertNothingRegistered();
    }

    [Fact]
    public void Reject5_ForeignLiveOwnerRecord_DoesNotRegister()
    {
        // 登记表已有他方存活任务的已证实记录 → 不登记（且对方记录必须原封不动）。
        SeedProvenRecordInFile(LaunchedPid, Start, owner: 999);
        VendorGuard.ProcessAlive = pid => pid == 999;   // 登记进程 999 仍存活
        AcadRuntime.LaunchStartTimeReader = _ => Start;
        var rt = new AcadRuntime();

        rt.RegisterLaunchedInstance(new HashSet<int>(), LaunchedPid, Process.GetCurrentProcess(), "acad-tarch:TElec20V5");

        var foreign = Assert.Single(VendorInstanceRegistry.Read("acad"));
        Assert.Equal(999, foreign.OwnerProcessId);
        Assert.Equal("other-task", foreign.Purpose);
        Assert.False(foreign.Unproven);
    }

    // ================= ② 成功路径：LaunchedByProcess == true 且 OwnerStartTimeUtc 非空 =================

    [Fact]
    public void Success_RegistersWithLaunchedByProcessAndOwnerStartTime()
    {
        // 成功路径用**默认** LaunchStartTimeReader + 测试进程自身句柄（证明默认接线真的能读到启动时间）。
        var rt = new AcadRuntime();
        using Process self = Process.GetCurrentProcess();

        rt.RegisterLaunchedInstance(new HashSet<int>(), LaunchedPid, self, "acad-tarch:TElec20V5");

        var record = Assert.Single(VendorInstanceRegistry.Read("acad"));
        Assert.Equal(LaunchedPid, record.Pid);
        Assert.Equal("acad-tarch:TElec20V5", record.Purpose);
        Assert.False(record.Unproven);
        Assert.True(record.LaunchedByProcess);          // 唯一能豁免「可见窗口 ⇒ 用户会话」的凭据
        Assert.NotNull(record.OwnerStartTimeUtc);        // 第五轮 Important-1：写侧必须落本进程启动时间
        Assert.True(VendorInstanceOwnershipClassifier.StartTimeMatches(
            record.StartTimeUtc, self.StartTime.ToUniversalTime()));
    }

    [Fact]
    public void Success_InjectedStartTime_IsRecordedVerbatim()
    {
        AcadRuntime.LaunchStartTimeReader = _ => Start;
        var rt = new AcadRuntime();

        rt.RegisterLaunchedInstance(new HashSet<int>(), LaunchedPid, Process.GetCurrentProcess(), "acad-tarch:TElec20V5");

        var record = Assert.Single(VendorInstanceRegistry.Read("acad"));
        Assert.Equal(Start, record.StartTimeUtc);
        Assert.True(record.LaunchedByProcess);
        Assert.NotNull(record.OwnerStartTimeUtc);
    }
}
