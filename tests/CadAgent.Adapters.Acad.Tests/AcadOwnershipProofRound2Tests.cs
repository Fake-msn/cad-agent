using System.Diagnostics;
using System.Runtime.InteropServices;
using CadAgent.Adapters.Acad;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// T9 复审第二轮（2027-01-01）：I-1（窗口证明缺口）/ N-1（CleanupTArchFailure 无条件 Quit +
/// DefaultOwnershipMatches fail-open）/ N-3（拒绝 Quit ⇒ 自锁残留）/ N-5（Dispose 抛出 ⇒ 假称已停止）/
/// 结构性守卫（忘记注入 CreateComInstance 必须变红，绝不拉起真机）的红→绿用例。
/// <para>
/// 全程**零 COM、零真机**：ProgIdResolver / CreateComInstance / ProgIdValidator / 注册表读取缝 /
/// 进程枚举缝 / 存活缝 / 登记目录缝 / HWND→PID 缝全部注入；
/// **不启动、不附着、不关闭、不杀死任何 CAD 进程**。
/// </para>
/// </summary>
public class AcadOwnershipProofRound2Tests : IDisposable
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
    private readonly TimeSpan _origExit = VendorGuard.ExitWait;
    private readonly Func<object?, int> _origHwnd = AcadWindows.HwndReader;
    private readonly Func<IntPtr, int> _origWindowPid = AcadWindows.WindowProcessId;
    private readonly Action? _origFaultInjector = AcadRuntime.PreDisposeFaultInjector;
    private readonly string _registryDir;

    public AcadOwnershipProofRound2Tests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t9r2-acad-{Guid.NewGuid():N}");
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        AcadRuntime.ProgIdValidator = AcadProgIdSeam.Ok;
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, true, "{0D327DA6-B4DF-4842-B833-2CFF84F0948F}",
                @"C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation", null);
        // T10（免确认结束判定）：必须读**真实登记文件**——解耦的内存 reader 会让「本方刚写下的记录」
        // 不可见，等于让正向路径（免确认结束）永远不可达。断言一字未改。
        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        VendorGuard.ProcessAlive = _ => false;
        VendorGuard.CurrentProcessId = () => 42;
        VendorGuard.ExitWait = TimeSpan.FromMilliseconds(120);
        AcadWindows.HwndReader = _ => 1234;
        AcadWindows.WindowProcessId = _ => 4242;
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
        VendorGuard.ExitWait = _origExit;
        AcadWindows.HwndReader = _origHwnd;
        AcadWindows.WindowProcessId = _origWindowPid;
        AcadRuntime.PreDisposeFaultInjector = _origFaultInjector;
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

    private static VendorProcessSnapshot Snap(int pid, DateTime? start = null, bool visible = false, string? title = null) =>
        new(pid, start ?? DateTime.UtcNow, visible, title);

    // ================= I-1（第二轮）：窗口内他方 acad 恰好「∉ 快照」也不得判 Own =================

    [Fact]
    public void I1_WindowForeignAcad_StartTimeBeforeSnapshot_RefusesQuitAndRegistersNothing()
    {
        // 守卫放行、激活前快照为空集（快路径），但窗口内出现的**他方** acad 启动时间早于快照取样时刻
        // → 「∉ 快照」不足以证明归属：必须拒绝登记 + 拒绝 Quit。
        var app = new QuitRecordingApp();
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => app;
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            Snap(4242, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
        };

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);
        Assert.Empty(VendorInstanceRegistry.Read("acad").Where(r => !r.Unproven));
        Assert.False(rt.OwnInstanceStopped);
        Assert.Contains("早于激活前快照取样时刻", rt.OwnInstanceQuitRefusal);
    }

    [Fact]
    public void I1_ForeignLiveOwnerRecord_RefusesQuitAndRegistersNothing()
    {
        // 另一活着的 CadAgent 任务已登记该 PID+启动时间 → 属另一任务派发，绝不登记、绝不 Quit。
        //
        // **T9 复审第三轮 Important-1（本用例被点名修改）**：
        // 旧断言 `Assert.Empty(VendorInstanceRegistry.Read("acad").Where(r => !r.Unproven))`
        // ① 用**解耦的内存 reader**（`RecordsReader = _ => new[]{…}`）驱动守卫，测试**看不见真实登记文件**；
        // ② 只断言「没有已证实记录」，等于**主动放行**拒绝分支把对方的已证实记录覆写成本方未证实记录。
        // 那是**不安全行为**：另一任务失去 Own 分类、无法再经授权清除自己的残留；其后设
        // CADAGENT_ALLOW_KILL_UNPROVEN_INSTANCE=<pid> 时条件⑥被我们自己的覆写绕过，可能杀掉另一存活任务的实例。
        // 现改为：**读真实登记文件**（RecordsReader → VendorInstanceRegistry.Read），并断言对方的
        // 已证实记录**原封不动**、我们一条未证实记录都没写。断言只**变强**（旧判据「不得登记本方已证实记录」仍成立）。
        var app = new QuitRecordingApp();
        bool activated = false;
        // 候选实例启动时间取**未来**时刻：恒 ≥ 激活前快照取样时刻，避免被 Minor-2「正面证伪」分支先拦下
        // 而使本用例测不到 Important-1 的覆写路径。
        DateTime start = DateTime.UtcNow.AddHours(1);
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => { activated = true; return app; };
        VendorGuard.ProcessNames = () => activated ? new[] { "acad" } : Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { Snap(4242, start) }
            : Array.Empty<VendorProcessSnapshot>();

        // 把另一任务（登记进程 999，仍存活且非本进程 42）的**已证实**记录写进**真实登记文件**。
        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        Directory.CreateDirectory(_registryDir);
        File.WriteAllText(VendorInstanceRegistry.FilePathFor("acad"),
            "[{\"Pid\":4242,\"StartTimeUtc\":\"" + start.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") +
            "\",\"Purpose\":\"acad-com-other-task\",\"RecordedAtUtc\":\"" +
            DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") +
            "\",\"OwnerProcessId\":999,\"Unproven\":false}]");
        VendorGuard.ProcessAlive = pid => pid == 999;

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);
        Assert.False(rt.OwnInstanceStopped);
        Assert.Contains("另一任务派发", rt.OwnInstanceQuitRefusal);

        // 真实登记文件：对方的已证实记录必须原封不动，且我们一条未证实记录都不许写。
        var records = VendorInstanceRegistry.Read("acad");
        var foreign = Assert.Single(records);
        Assert.Equal(4242, foreign.Pid);
        Assert.False(foreign.Unproven);
        Assert.Equal(999, foreign.OwnerProcessId);
        Assert.Equal("acad-com-other-task", foreign.Purpose);
    }

    [Fact]
    public void I1_RescanMissingPid_RefusesQuitAndRegistersNothing()
    {
        // 复核只读扫描里根本没有手上实例的 PID → 无法证明由本次激活产生 → 拒绝。
        var app = new QuitRecordingApp();
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => app;
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => Array.Empty<VendorProcessSnapshot>();

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);
        Assert.Empty(VendorInstanceRegistry.Read("acad"));
        Assert.False(rt.OwnInstanceStopped);
        Assert.Contains("复核只读扫描未发现 PID=4242", rt.OwnInstanceQuitRefusal);
    }

    [Fact]
    public void I1_OwnInstance_StillQuitsAndReportsStopped()
    {
        // 正向对照（证明收紧没有把本方实例也拒掉）。
        var app = new QuitRecordingApp();
        bool activated = false;
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => { activated = true; return app; };
        VendorGuard.ProcessNames = () => activated ? new[] { "acad" } : Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { Snap(4242) }
            : Array.Empty<VendorProcessSnapshot>();
        VendorGuard.ProcessAlive = _ => false;

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        Assert.Single(VendorInstanceRegistry.Read("acad"));
        rt.Dispose();

        Assert.Equal(1, app.QuitCalls);
        Assert.True(rt.OwnInstanceStopped);
        Assert.Empty(VendorInstanceRegistry.Read("acad"));
    }

    // ================= N-1：CleanupTArchFailure 必须过归属守卫；DefaultOwnershipMatches fail-closed =================

    [Fact]
    public void N1_DefaultOwnershipMatches_NoHwnd_IsFailClosed()
    {
        // 旧实现 hwnd==0 → return true（fail-open）→ 会对未证实的 ROT 实例发 Quit。
        var origHwnd = AcadWindows.HwndReader;
        try
        {
            AcadWindows.HwndReader = _ => 0;
            using var proc = Process.GetCurrentProcess();
            Assert.False(AcadRuntime.DefaultOwnershipMatchesForTest(new object(), proc));
        }
        finally { AcadWindows.HwndReader = origHwnd; }
    }

    [Fact]
    public void N1_DefaultOwnershipMatches_ReaderThrows_IsFailClosed()
    {
        var origHwnd = AcadWindows.HwndReader;
        try
        {
            AcadWindows.HwndReader = _ => throw new COMException("读拒");
            using var proc = Process.GetCurrentProcess();
            Assert.False(AcadRuntime.DefaultOwnershipMatchesForTest(new object(), proc));
        }
        finally { AcadWindows.HwndReader = origHwnd; }
    }

    [Fact]
    public void N1_DefaultOwnershipMatches_WindowBelongsToForeignProcess_IsFalse()
    {
        var origWindowPid = AcadWindows.WindowProcessId;
        try
        {
            using var proc = Process.GetCurrentProcess();
            AcadWindows.WindowProcessId = _ => proc.Id + 1;
            Assert.False(AcadRuntime.DefaultOwnershipMatchesForTest(new HwndApp(4242), proc));
        }
        finally { AcadWindows.WindowProcessId = origWindowPid; }
    }

    [Fact]
    public void N1_DefaultOwnershipMatches_WindowBelongsToLaunchedProcess_IsTrue()
    {
        var origWindowPid = AcadWindows.WindowProcessId;
        try
        {
            using var proc = Process.GetCurrentProcess();
            AcadWindows.WindowProcessId = _ => proc.Id;
            Assert.True(AcadRuntime.DefaultOwnershipMatchesForTest(new HwndApp(4242), proc));
        }
        finally { AcadWindows.WindowProcessId = origWindowPid; }
    }

    public sealed class HwndApp
    {
        public HwndApp(int hwnd) => HWND = hwnd;
        public int HWND { get; }
    }

    // ================= N-3：拒绝分支必须披露只读事实 + 登记「本方未证实」使残留可恢复 =================

    [Fact]
    public void N3_Refusal_DisclosesScannedFactsAndRegistersUnprovenResidue()
    {
        // PID 不可判定（HWND=0）→ 拒绝 Quit；但必须把只读扫描到的 PID/启动时间/窗口标题写进拒绝文案，
        // 并把窗口内出现且无可见窗口的候选登记为「本方未证实」残留（否则永久卡在 Unknown，opt-in 也救不了）。
        var app = new QuitRecordingApp();
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => app;
        AcadWindows.HwndReader = _ => 0;                       // PID 不可判定
        VendorGuard.ProcessNames = () => Array.Empty<string>(); // 快照快路径 → 空集
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            Snap(7777, visible: false),
            Snap(8888, visible: true, title: "user.dwg - AutoCAD 2017"),
        };

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);
        Assert.False(rt.OwnInstanceStopped);
        string refusal = Assert.IsType<string>(rt.OwnInstanceQuitRefusal);
        Assert.Contains("PID=7777", refusal);          // 只读披露：操作者拿到可动作的 PID
        Assert.Contains("PID=8888", refusal);
        Assert.Contains("user.dwg - AutoCAD 2017", refusal);
        Assert.Contains(VendorGuard.KillUnprovenOptInVariable, refusal);

        var records = VendorInstanceRegistry.Read("acad");
        var unproven = Assert.Single(records);
        Assert.True(unproven.Unproven);
        Assert.Equal(7777, unproven.Pid);               // 只有无可见窗口的候选被登记（有窗口的绝不登记）
    }

    [Fact]
    public void N3_UnprovenResidue_IsRecoverableUnderStricterOptIn()
    {
        // 端到端可恢复性：上一轮留下的「本方未证实」登记，本轮经精确点名授权 + 二次校验后可被清除。
        VendorInstanceRegistry.RegisterUnproven("acad", 7777, DateTime.UtcNow, "acad-unproven:test");
        var origRecords = VendorInstanceOwnershipClassifier.RecordsReader;
        var origWait = VendorGuard.GuardWait;
        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        VendorGuard.GuardWait = TimeSpan.FromSeconds(5);
        VendorGuard.ProcessNames = () => new[] { "acad" };
        var killed = new List<int>();
        var origKill = VendorGuard.KillOwnInstance;
        var origAuth = VendorGuard.UnprovenKillAuthorized;
        try
        {
            VendorGuard.KillOwnInstance = killed.Add;
            VendorGuard.UnprovenKillAuthorized = pid => pid == 7777;   // 精确点名授权
            int scans = 0;
            VendorGuard.InstanceEnumerator = _ =>
            {
                scans++;
                return scans <= 2 ? new[] { Snap(7777) } : Array.Empty<VendorProcessSnapshot>();
            };

            VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad);

            Assert.Equal(new[] { 7777 }, killed);
        }
        finally
        {
            VendorGuard.KillOwnInstance = origKill;
            VendorGuard.UnprovenKillAuthorized = origAuth;
            VendorInstanceOwnershipClassifier.RecordsReader = origRecords;
            VendorGuard.GuardWait = origWait;
        }
    }

    // ================= N-5：Dispose 抛出 ⇒ 不得假称已停止 =================

    [Fact]
    public void N5_SessionDispose_WhenRuntimeDisposeThrows_DoesNotClaimStopped()
    {
        var app = new QuitRecordingApp();
        bool activated = false;
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => { activated = true; return app; };
        VendorGuard.ProcessNames = () => activated ? new[] { "acad" } : Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { Snap(4242) }
            : Array.Empty<VendorProcessSnapshot>();
        VendorGuard.ProcessAlive = _ => false;

        var session = new TchLiveVerifier.AcadLiveSession();
        session.Open("fake.dwg");
        Assert.True(session.OwnInstanceStopped);   // 收尾前默认 true（从未收尾）

        AcadRuntime.PreDisposeFaultInjector = () => throw new InvalidOperationException("Dispose 故障注入");
        session.Dispose();

        Assert.False(session.OwnInstanceStopped, "Dispose 抛出时绝不得假称「已停止」");
    }

    [Fact]
    public void N5_SessionDispose_NormalPath_ReportsStopped()
    {
        var app = new QuitRecordingApp();
        bool activated = false;
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => { activated = true; return app; };
        VendorGuard.ProcessNames = () => activated ? new[] { "acad" } : Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { Snap(4242) }
            : Array.Empty<VendorProcessSnapshot>();
        VendorGuard.ProcessAlive = _ => false;

        var session = new TchLiveVerifier.AcadLiveSession();
        session.Open("fake.dwg");
        session.Dispose();

        Assert.True(session.OwnInstanceStopped);
        Assert.Equal(1, app.QuitCalls);
    }

    // ================= 结构性守卫：忘记注入 CreateComInstance 必须变红，绝不拉起真机 =================

    [Fact]
    public void StructuralGuard_ForgettingToInject_FailsLoudInsteadOfLaunchingAutoCAD()
    {
        // 复位为装配级默认（fail-loud 桩），模拟「忘记注入 CreateComInstance」。
        TestComActivationGuard.InstallFailLoudDefault();
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        VendorGuard.ProcessNames = () => Array.Empty<string>();

        using var rt = new AcadRuntime();
        var ex = Assert.Throws<CadRuntimeException>(() => rt.Open("fake.dwg"));

        var inner = Assert.IsType<InvalidOperationException>(ex.InnerException);
        Assert.Contains("结构性守卫", inner.Message);
        Assert.Contains("未注入 AcadRuntime.CreateComInstance", inner.Message);
    }
}
