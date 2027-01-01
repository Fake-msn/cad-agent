using CadAgent.Adapters.Acad;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// <b>T10（2027-01-01）：免确认结束在 <see cref="AcadRuntime"/> 收尾路径上的端到端非空断言。</b>
/// <para>
/// 免确认**只覆盖「本进程自己创建的实例」**：任一条件不满足即**不得免确认 → 不动作 + 如实报告**；
/// 他方存活任务的登记并存时**仍可结束，但必须落审计并如实披露**（不得静默）；
/// 未停止时必须报出**可动作 PID + StartTime + 用途**并**保留启动登记**。
/// </para>
/// <para>
/// 全程**零 COM、零真机、零进程启动**：ProgIdResolver / CreateComInstance / ProgIdValidator /
/// 进程枚举缝 / 存活缝 / 登记目录缝 / HWND→PID 缝全部注入；
/// **不启动、不附着、不关闭、不杀死任何 CAD 进程**（<c>QuitCalls</c> 即「是否发出 Quit」的可断言信号）。
/// </para>
/// </summary>
public class AcadEndConfirmationTests : IDisposable
{
    private readonly Func<string, Type?> _origResolver = AcadRuntime.ProgIdResolver;
    private readonly Func<Type, object?> _origCreate = AcadRuntime.CreateComInstance;
    private readonly Func<string, ProgIdValidation> _origValidator = AcadRuntime.ProgIdValidator;
    private readonly Func<string, ProgIdRegistration> _origRegReader = VendorProgIdRegistry.RegistrationReader;
    private readonly Func<string[]> _origNames = VendorGuard.ProcessNames;
    private readonly Func<string, VendorProcessSnapshot[]> _origEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly Func<int> _origCurrentPid = VendorGuard.CurrentProcessId;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly Func<DateTime?> _origCurrentStart = VendorInstanceOwnershipClassifier.CurrentProcessStartUtc;
    private readonly TimeSpan _origExit = VendorGuard.ExitWait;
    private readonly Func<object?, int> _origHwnd = AcadWindows.HwndReader;
    private readonly Func<IntPtr, int> _origWindowPid = AcadWindows.WindowProcessId;
    private readonly string _registryDir;

    private const int OwnPid = 4242;
    private static readonly DateTime Start = DateTime.UtcNow.AddHours(1);   // 恒 ≥ 激活前快照取样时刻

    public AcadEndConfirmationTests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t10-end-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_registryDir);
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        AcadRuntime.ProgIdValidator = AcadProgIdSeam.Ok;
        VendorProgIdRegistry.RegistrationReader = progId => new ProgIdRegistration(
            progId, true, "{0D327DA6-B4DF-4842-B833-2CFF84F0948F}",
            @"C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation", null);
        VendorGuard.ProcessAlive = _ => false;
        VendorGuard.ExitWait = TimeSpan.FromMilliseconds(120);
        AcadWindows.HwndReader = _ => 1234;
        AcadWindows.WindowProcessId = _ => OwnPid;
    }

    public void Dispose()
    {
        AcadRuntime.ProgIdResolver = _origResolver;
        AcadRuntime.CreateComInstance = _origCreate;
        AcadRuntime.ProgIdValidator = _origValidator;
        VendorProgIdRegistry.RegistrationReader = _origRegReader;
        VendorGuard.ProcessNames = _origNames;
        VendorGuard.InstanceEnumerator = _origEnumerator;
        VendorGuard.ProcessAlive = _origAlive;
        VendorGuard.CurrentProcessId = _origCurrentPid;
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        VendorInstanceOwnershipClassifier.CurrentProcessStartUtc = _origCurrentStart;
        VendorGuard.ExitWait = _origExit;
        AcadWindows.HwndReader = _origHwnd;
        AcadWindows.WindowProcessId = _origWindowPid;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    /// <summary>假 COM 应用：记录 Quit 调用次数（必须 public：dynamic 绑定从适配器程序集发起）。</summary>
    public sealed class QuitRecordingApp
    {
        public int QuitCalls { get; private set; }
        public bool Visible { get; set; }
        public FakeDocuments Documents => new();
        public void Quit() => QuitCalls++;
    }

    public sealed class FakeDoc
    {
        public void Close(bool save) { }
    }

    public sealed class FakeDocuments
    {
        public FakeDoc Open(string path) => new();
    }

    private static VendorProcessSnapshot Snap(int pid) => new(pid, Start, false, null);

    /// <summary>激活一个由**本进程 COM 激活创建**的实例（PID=4242，∉ 激活前快照），并返回运行时。</summary>
    private (AcadRuntime Rt, QuitRecordingApp App) ActivatedOwnInstance()
    {
        var app = new QuitRecordingApp();
        bool activated = false;
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => { activated = true; return app; };
        VendorGuard.ProcessNames = () => activated ? new[] { "acad" } : Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { Snap(OwnPid) }
            : Array.Empty<VendorProcessSnapshot>();

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        return (rt, app);
    }

    private static void WriteRecords(params VendorLaunchRecord[] records)
    {
        var dtos = records.Select(r => new
        {
            r.Pid,
            r.StartTimeUtc,
            r.Purpose,
            r.RecordedAtUtc,
            r.OwnerProcessId,
            r.Unproven,
            r.LaunchedByProcess,
            r.OwnerStartTimeUtc,
        });
        File.WriteAllText(VendorInstanceRegistry.FilePathFor("acad"),
            System.Text.Json.JsonSerializer.Serialize(dtos));
    }

    // ================= 正向：本进程 COM 激活创建 ⇒ 免确认结束 =================

    [Fact]
    public void OwnComCreatedInstance_IsEndedWithoutConfirmation_AndRegistrationRemoved()
    {
        (AcadRuntime rt, QuitRecordingApp app) = ActivatedOwnInstance();
        Assert.Single(VendorInstanceRegistry.Read("acad"));

        rt.Dispose();

        Assert.Equal(1, app.QuitCalls);
        Assert.True(rt.OwnInstanceStopped);
        Assert.Null(rt.OwnInstanceQuitRefusal);
        Assert.Null(rt.LastEndDisclosure);          // 无他方存活登记 → 无需披露
        Assert.Empty(VendorInstanceRegistry.Read("acad"));

        string audit = File.ReadAllText(VendorInstanceRegistry.FilePathFor("acad") + "-audit.log");
        Assert.Contains("end-without-confirmation", audit, StringComparison.Ordinal);
        Assert.Contains("exempt=true", audit, StringComparison.Ordinal);
        Assert.Contains("auditRequired=false", audit, StringComparison.Ordinal);
    }

    // ================= 条件①：记录不是本次进程生命周期写下 =================

    [Fact]
    public void RecordFromAnotherProcessLifetime_IsNotEnded_AndReportsRefusal()
    {
        (AcadRuntime rt, QuitRecordingApp app) = ActivatedOwnInstance();

        // 收尾时「本进程启动时间」读到的值与登记时不同 ⇒ 记录出自另一个进程生命周期。
        VendorInstanceOwnershipClassifier.CurrentProcessStartUtc = () => DateTime.UtcNow.AddHours(9);
        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);
        Assert.False(rt.OwnInstanceStopped);
        Assert.Contains("不得免确认结束", rt.OwnInstanceQuitRefusal!, StringComparison.Ordinal);
        Assert.Contains("条件①不满足", rt.OwnInstanceQuitRefusal!, StringComparison.Ordinal);
    }

    // ================= 条件②：未证实残留 =================

    [Fact]
    public void UnprovenResidueRecord_IsNotEnded_AndPointsAtConfirmationGate()
    {
        (AcadRuntime rt, QuitRecordingApp app) = ActivatedOwnInstance();
        VendorLaunchRecord ours = Assert.Single(VendorInstanceRegistry.Read("acad"));
        WriteRecords(ours with { Unproven = true });

        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);
        Assert.False(rt.OwnInstanceStopped);
        Assert.Contains("条件②不满足", rt.OwnInstanceQuitRefusal!, StringComparison.Ordinal);
        Assert.Contains(VendorGuard.KillUnprovenOptInVariable, rt.OwnInstanceQuitRefusal!, StringComparison.Ordinal);
    }

    // ================= 条件③：附着既有实例一律不得免确认 =================

    [Fact]
    public void AttachedExistingInstance_IsNeverEndedWithoutConfirmation()
    {
        // 附着既有实例：记录既非本方 ProcessLauncher 拉起，也无本进程 COM 激活期证明。
        var record = new VendorLaunchRecord(OwnPid, Start, "acad-attach", DateTime.UtcNow, Environment.ProcessId)
        {
            Unproven = false,
            LaunchedByProcess = false,
            OwnerStartTimeUtc = VendorInstanceOwnershipClassifier.CurrentProcessStartUtc(),
        };
        WriteRecords(record);

        VendorEndDecision d = VendorGuard.DecideEndWithoutConfirmation(
            "acad", OwnPid, Start, comActivationCreatedProof: false);

        Assert.False(d.Exempt);
        Assert.Contains("条件③不满足", d.Reason, StringComparison.Ordinal);
        Assert.Contains("附着既有实例一律不得免确认", d.Reason, StringComparison.Ordinal);
    }

    // ================= 条件④：目标不在场 / 启动时间变了 =================

    [Fact]
    public void Condition4_RecordStartTimeNoLongerMatchesActualProcess_IsNotEnded()
    {
        // 条件④：放行前的只读复核扫描拿到的**实际启动时间**与登记启动时间不一致
        // （PID 复用窗口）→ 免确认判定找不到匹配记录 → 不得免确认、不动作。
        (AcadRuntime rt, QuitRecordingApp app) = ActivatedOwnInstance();
        VendorLaunchRecord ours = Assert.Single(VendorInstanceRegistry.Read("acad"));
        WriteRecords(ours with { StartTimeUtc = Start.AddMinutes(45) });

        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);
        Assert.False(rt.OwnInstanceStopped);
        Assert.Contains("不得免确认结束", rt.OwnInstanceQuitRefusal!, StringComparison.Ordinal);
        Assert.Contains("启动时间与实际进程一致", rt.OwnInstanceQuitRefusal!, StringComparison.Ordinal);
    }

    [Fact]
    public void Condition4_TargetNoLongerVisibleInFreshScan_IsNotEnded()
    {
        // 收尾前的只读复核扫描里已经看不到本方 PID（或启动时间不可读）→ 条件④无法核验 → 不得免确认。
        (AcadRuntime rt, QuitRecordingApp app) = ActivatedOwnInstance();
        VendorGuard.InstanceEnumerator = _ => Array.Empty<VendorProcessSnapshot>();

        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);              // **不动作**
        Assert.False(rt.OwnInstanceStopped);
        Assert.False(string.IsNullOrWhiteSpace(rt.OwnInstanceQuitRefusal));
    }

    [Fact]
    public void StartTimeChangedOnRescan_PidReuse_IsNotEnded()
    {
        // T9 既有守卫（放行前复核启动时间）先于免确认判定拦下：仍不得凭 PID 号放行。
        (AcadRuntime rt, QuitRecordingApp app) = ActivatedOwnInstance();
        VendorGuard.InstanceEnumerator = _ =>
            new[] { new VendorProcessSnapshot(OwnPid, Start.AddMinutes(30), false, null) };

        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);
        Assert.False(rt.OwnInstanceStopped);
        Assert.Contains("复核启动时间失败", rt.OwnInstanceQuitRefusal!, StringComparison.Ordinal);
    }

    // ================= 条件⑤：他方存活任务的登记并存 ⇒ 可结束但必须审计 + 披露 =================

    [Fact]
    public void ForeignLiveOwnerRecord_StillEnds_ButAuditsAndDiscloses_NotSilently()
    {
        (AcadRuntime rt, QuitRecordingApp app) = ActivatedOwnInstance();
        VendorLaunchRecord ours = Assert.Single(VendorInstanceRegistry.Read("acad"));

        // 另一个**仍存活**的 CadAgent 任务（PID 999）也登记过同一 PID + 同一启动时间。
        var foreign = new VendorLaunchRecord(OwnPid, Start, "other-live-task", DateTime.UtcNow, 999)
        {
            Unproven = false,
            LaunchedByProcess = true,
            OwnerStartTimeUtc = DateTime.UtcNow.AddHours(-3),
        };
        WriteRecords(ours, foreign);
        VendorGuard.ProcessAlive = pid => pid == 999;   // 999 存活；本方 4242 视为已退出

        rt.Dispose();

        Assert.Equal(1, app.QuitCalls);                 // 仍属本方、可结束
        Assert.True(rt.OwnInstanceStopped);
        Assert.NotNull(rt.LastEndDisclosure);           // **不得静默**
        Assert.Contains("另一存活任务登记过", rt.LastEndDisclosure!, StringComparison.Ordinal);

        string audit = File.ReadAllText(VendorInstanceRegistry.FilePathFor("acad") + "-audit.log");
        Assert.Contains("auditRequired=true", audit, StringComparison.Ordinal);
        Assert.Contains("ended-instance-registered-by-another-live-task", audit, StringComparison.Ordinal);
    }

    // ================= ④ 停止可验证 + 可动作 =================

    [Fact]
    public void NotStopped_ReportsActionablePidStartTimeAndPurpose_AndKeepsRegistration()
    {
        (AcadRuntime rt, QuitRecordingApp app) = ActivatedOwnInstance();
        // Quit 已发出但本方进程仍在（存活缝恒 true）→ 必须如实报「未能停止」并保留登记。
        VendorGuard.ProcessAlive = _ => true;

        rt.Dispose();

        Assert.Equal(1, app.QuitCalls);
        Assert.False(rt.OwnInstanceStopped);
        string report = Assert.IsType<string>(rt.OwnInstanceStopReport);
        Assert.Contains($"PID={OwnPid}", report, StringComparison.Ordinal);
        Assert.Contains("启动时间=", report, StringComparison.Ordinal);
        Assert.Contains("用途=\"acad-com\"", report, StringComparison.Ordinal);
        Assert.Contains(VendorGuard.KillUnprovenOptInVariable, report, StringComparison.Ordinal);
        Assert.Contains("启动登记**已保留**", report, StringComparison.Ordinal);
        // 登记确实保留（未注销）。
        Assert.Contains(VendorInstanceRegistry.Read("acad"), r => r.Pid == OwnPid);
    }

    // ================= T10 修轮2 #4：Quit 被拒（PID 可判定）⇒ 未停止报告必须可动作 =================

    [Fact]
    public void QuitRefused_PidDeterminable_ReportsActionablePidStartTimePurposeAndExactNaming()
    {
        // 条件①不满足（记录出自另一个进程生命周期）⇒ **拒绝 Quit**（未发出 Quit）；
        // 手上实例 PID **可判定**（HWND→PID 缝返回 4242）⇒ 报告必须含
        // 可动作 PID + StartTime + 用途 + **精确点名指引**（仅设 1 无效），并保留启动登记。
        (AcadRuntime rt, QuitRecordingApp app) = ActivatedOwnInstance();
        VendorInstanceOwnershipClassifier.CurrentProcessStartUtc = () => DateTime.UtcNow.AddHours(9);

        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);                      // **未发出 Quit**
        Assert.False(rt.OwnInstanceStopped);
        Assert.False(string.IsNullOrWhiteSpace(rt.OwnInstanceQuitRefusal));

        string report = Assert.IsType<string>(rt.OwnInstanceStopReport);
        Assert.Contains($"PID={OwnPid}", report, StringComparison.Ordinal);              // 可动作 PID
        Assert.Contains("启动时间=", report, StringComparison.Ordinal);                    // StartTime
        Assert.Contains("用途=\"acad-com\"", report, StringComparison.Ordinal);            // 用途
        Assert.Contains(
            VendorGuard.KillUnprovenOptInVariable + "=" + OwnPid, report, StringComparison.Ordinal);   // 精确点名
        Assert.Contains("仅设 1 无效", report, StringComparison.Ordinal);
        Assert.Contains("**未发出 Quit**", report, StringComparison.Ordinal);
        Assert.Contains("启动登记**已保留**", report, StringComparison.Ordinal);
        // 登记确实保留（未注销）。
        Assert.Contains(VendorInstanceRegistry.Read("acad"), r => r.Pid == OwnPid);
    }

    // ================= 收尾文案诚实性（2027-01-01 只读诊断后的修法） =================

    [Fact]
    public void NotStopped_ReportsMeasuredWait_NotConfiguredBound()
    {
        (AcadRuntime rt, QuitRecordingApp app) = ActivatedOwnInstance();
        VendorGuard.ProcessAlive = _ => true;   // 恒存活 ⇒ 等满上界（120ms）后仍未退出

        rt.Dispose();

        Assert.Equal(1, app.QuitCalls);
        Assert.False(rt.OwnInstanceStopped);
        string report = Assert.IsType<string>(rt.OwnInstanceStopReport);
        Assert.Contains("实际等待", report, StringComparison.Ordinal);
        Assert.Contains("上界", report, StringComparison.Ordinal);
        // 旧形态把**配置上界**当**已等待时长**写进文案（「等待 00:00:15」），实测已证伪。
        Assert.DoesNotContain("进程仍在，等待", report, StringComparison.Ordinal);
    }

    [Fact]
    public void RegistrationWriteFailed_ReportDisclosesReadBackMiss()
    {
        // 登记目录不可写 ⇒ `VendorInstanceRegistry.Register` 静默降级为未落盘（内存集合仍含本方 PID）。
        VendorInstanceRegistry.PathProvider = () => throw new InvalidOperationException("登记目录不可写（测试注入）");
        (AcadRuntime rt, QuitRecordingApp app) = ActivatedOwnInstance();

        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);   // 无磁盘记录 ⇒ 免确认条件不成立 ⇒ 不得凭内存集合放行 Quit
        Assert.False(rt.OwnInstanceStopped);
        string report = Assert.IsType<string>(rt.OwnInstanceStopReport);
        // 报告必须**如实**披露「读回校验未命中」——不得让操作者以为登记在册、可以走 kill 变量。
        Assert.Contains("读回校验未命中", report, StringComparison.Ordinal);
        // 该形态下两个 kill 变量都不可达（无磁盘记录）⇒ 指引旁必须如实写明，不得只给「可动作」指引。
        Assert.Contains("均不生效", report, StringComparison.Ordinal);
    }
}
