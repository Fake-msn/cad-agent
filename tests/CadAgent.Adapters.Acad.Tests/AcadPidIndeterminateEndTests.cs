using System.Diagnostics;
using System.Runtime.InteropServices;
using CadAgent.Adapters.Acad;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// <b>T10 修轮1 N1：PID 不可判定分支不得绕过统一免确认判定 / 审计 / 条件⑤。</b>
/// <para>
/// 旧实现：<c>ReadInstancePid(app) &lt;= 0</c> 时直接 <c>return true</c>
/// （<c>_appOwnershipProven &amp;&amp; createdProof</c>）——**不经过** <c>VendorEndConfirmation.Decide</c>、
/// **不落** <c>AppendEndAudit</c>、**不复查条件⑤**（他方存活任务的已证实记录）、**也不复核条件①/②**；
/// 登记失败（无记录）时比统一判定**更宽**。现改为 Tier A：归属守卫与创建证明一条不放宽，
/// 成立后**一律路由进 <c>AllowEndWithoutConfirmation</c>（候选 PID ＝ 本方 <c>ProcessLauncher</c>
/// 句柄，或本方登记**唯一**时取它；判不出也照进 ⇒ 一律拒绝并落审计）。</para>
/// <para>
/// 全程**零 COM、零真机、零进程启动**：ProgIdResolver / CreateComInstance / ProgIdValidator /
/// 进程枚举缝 / 存活缝 / 登记目录缝 / HWND→PID 缝 / ProcessLauncher / ROT 解析缝全部注入；
/// **不启动、不附着、不关闭、不杀死任何 CAD 进程**（<c>QuitCalls</c> 即「是否发出 Quit」的可断言信号）。
/// </para>
/// </summary>
public class AcadPidIndeterminateEndTests : IDisposable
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
    private readonly Func<string, Process?> _origLauncher = AcadRuntime.ProcessLauncher;
    private readonly Func<string, object?> _origActive = AcadAttach.ActiveObjectResolver;
    private readonly Func<dynamic, Process, bool> _origOwnership = AcadRuntime.OwnershipMatches;
    private readonly Func<Process, int> _origPidReader = AcadRuntime.ProcessIdReader;
    private readonly Func<Process, DateTime?> _origLaunchStart = AcadRuntime.LaunchStartTimeReader;
    private readonly Func<string, int, object?> _origRotAttachByPid = AcadAttach.RotAttachByPid;
    private readonly Func<int, AcadWindows.TopLevelWindow[]> _origWindowsOfProcess = AcadWindows.WindowsOfProcess;
    private readonly Action<IntPtr> _origCloseWindow = AcadWindows.CloseWindow;
    private readonly Action? _origFaultInjector = AcadRuntime.PreDisposeFaultInjector;
    private readonly int _origAttempts = AcadRuntime.StartupRetryAttempts;
    private readonly TimeSpan _origDelay = AcadRuntime.StartupRetryDelay;
    private readonly string _registryDir;

    private const int OwnPid = 4242;
    private const int CandidatePid = 7777;   // T10 修轮3 A：真实形态的候选 PID（>0）
    private static readonly DateTime Start = DateTime.UtcNow.AddHours(1);   // 恒 ≥ 激活前快照取样时刻

    public AcadPidIndeterminateEndTests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t10f1-pid-{Guid.NewGuid():N}");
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
        AcadRuntime.ProcessLauncher = _origLauncher;
        AcadAttach.ActiveObjectResolver = _origActive;
        AcadRuntime.OwnershipMatches = _origOwnership;
        AcadRuntime.ProcessIdReader = _origPidReader;
        AcadRuntime.LaunchStartTimeReader = _origLaunchStart;
        AcadAttach.RotAttachByPid = _origRotAttachByPid;
        AcadWindows.WindowsOfProcess = _origWindowsOfProcess;
        AcadWindows.CloseWindow = _origCloseWindow;
        AcadRuntime.PreDisposeFaultInjector = _origFaultInjector;
        AcadRuntime.StartupRetryAttempts = _origAttempts;
        AcadRuntime.StartupRetryDelay = _origDelay;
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

    /// <summary>假 TArch app：Gate1 读 Version + Documents.Count（就绪）。</summary>
    public sealed class GateApp
    {
        public string Version => "19.1s (LMS Tech)";
        public GateDocs Documents => new(1);
        public bool Visible { get; set; }
        public int QuitCalls { get; private set; }
        public void Quit() => QuitCalls++;
    }

    public sealed class GateDocs
    {
        private readonly int _count;
        public GateDocs(int count) => _count = count;
        public int Count => _count;
    }

    /// <summary>
    /// T10 修轮4 N-4 夹具：假 COM 应用——<c>Documents.Open</c> 返回的文档可在需要时把
    /// <c>Close</c> 变成**忙拒绝**（<c>RPC_E_CALL_REJECTED</c>），由生产 <c>RetryBusy</c> 有界重试
    /// 后耗尽上抛。**零 COM、零真机、零进程、零窗口**。
    /// </summary>
    public sealed class BusyCloseApp
    {
        public int QuitCalls { get; private set; }
        public bool Visible { get; set; }
        /// <summary>true 时本应用打开的文档 <c>Close</c> 抛忙拒绝（测试注入）。</summary>
        public bool RejectCloseAsBusy { get; set; }
        public BusyCloseDocuments Documents => new(this);
        public void Quit() => QuitCalls++;
    }

    public sealed class BusyCloseDocuments
    {
        private readonly BusyCloseApp _app;
        public BusyCloseDocuments(BusyCloseApp app) => _app = app;
        public BusyCloseDoc Open(string path) => new(_app);
    }

    public sealed class BusyCloseDoc
    {
        private readonly BusyCloseApp _app;
        public BusyCloseDoc(BusyCloseApp app) => _app = app;
        public void Close(bool save)
        {
            if (_app.RejectCloseAsBusy)
                throw new COMException("RPC_E_CALL_REJECTED（测试注入的忙拒绝）", unchecked((int)0x80010001));
        }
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

    private static string AuditText() =>
        File.Exists(VendorInstanceRegistry.FilePathFor("acad") + "-audit.log")
            ? File.ReadAllText(VendorInstanceRegistry.FilePathFor("acad") + "-audit.log")
            : string.Empty;

    // ================= ① PID 不可判定 + 存在他方存活记录 ⇒ 必须落审计并披露（不得静默） =================

    [Fact]
    public void PidIndeterminate_ForeignLiveOwnerRecord_IsAuditedAndDisclosed_NeverSilent()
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
        VendorGuard.ProcessAlive = pid => pid == 999;

        // 收尾时手上实例 PID **不可判定**（HWND 不可读）⇒ 必须走统一判定（候选 PID＝唯一本方登记）。
        AcadWindows.HwndReader = _ => 0;
        rt.Dispose();

        Assert.Equal(1, app.QuitCalls);                        // 条件①–④成立、⑤命中 ⇒ 仍属本方、可结束
        Assert.NotNull(rt.LastEndDisclosure);                  // **不得静默**
        Assert.Contains("另一存活任务登记过", rt.LastEndDisclosure!, StringComparison.Ordinal);

        string audit = AuditText();
        Assert.Contains("end-without-confirmation", audit, StringComparison.Ordinal);
        Assert.Contains("auditRequired=true", audit, StringComparison.Ordinal);
        Assert.Contains("ended-instance-registered-by-another-live-task", audit, StringComparison.Ordinal);
    }

    // ================= ② PID 不可判定 + 无创建证明 ⇒ 拒绝 =================

    [Fact]
    public void PidIndeterminate_NoCreationProof_IsRefused_AndAudited()
    {
        // 激活前该 PID 就在场（∈ 激活前快照）⇒ 既证明不了归属、也拿不到创建证明、也不登记。
        // （守卫快路径第 1 次放行，其后进程名查询返回 acad，使激活前快照取到 PID=4242。）
        var app = new QuitRecordingApp();
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => app;
        int names = 0;
        VendorGuard.ProcessNames = () => (++names == 1) ? Array.Empty<string>() : new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(OwnPid) };
        AcadWindows.HwndReader = _ => 1234;
        AcadWindows.WindowProcessId = _ => OwnPid;

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        Assert.Empty(VendorInstanceRegistry.Read("acad"));     // 不登记（不是本次激活产生）

        AcadWindows.HwndReader = _ => 0;                       // 收尾时 PID 不可判定
        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);                        // **拒绝**：不得对身份无法核验的实例发 Quit
        Assert.False(rt.OwnInstanceStopped);
        string refusal = Assert.IsType<string>(rt.OwnInstanceQuitRefusal);
        Assert.Contains("PID 不可判定", refusal, StringComparison.Ordinal);
        Assert.Contains("未能证明归属", refusal, StringComparison.Ordinal);
        Assert.Contains("quit-refused", AuditText(), StringComparison.Ordinal);
    }

    [Fact]
    public void NoCreationProof_UnifiedDecision_RefusesWithCondition3()
    {
        // 统一判定侧的「无创建证明 ⇒ 拒绝」钉子：PID 不可判定分支现已**路由进**该判定。
        var record = new VendorLaunchRecord(OwnPid, Start, "acad-attach", DateTime.UtcNow, Environment.ProcessId)
        {
            Unproven = false,
            LaunchedByProcess = false,   // 既非本方 ProcessLauncher 拉起……
            OwnerStartTimeUtc = VendorInstanceOwnershipClassifier.CurrentProcessStartUtc(),
        };
        WriteRecords(record);

        VendorEndDecision d = VendorGuard.DecideEndWithoutConfirmation(
            "acad", OwnPid, Start, comActivationCreatedProof: false);   // ……也无 COM 激活期证明

        Assert.False(d.Exempt);
        Assert.Contains("条件③不满足", d.Reason, StringComparison.Ordinal);
        Assert.Contains("附着既有实例一律不得免确认", d.Reason, StringComparison.Ordinal);
    }

    // ================= ③ PID 不可判定 + 候选 PID 判不出 ⇒ 拒绝且落审计 =================

    [Fact]
    public void PidIndeterminate_CandidatePidUndeterminable_IsRefused_AndAudited()
    {
        // TArch 形态：本方 /p 启动进程句柄在手（创建证明成立）但句柄 PID 不可读（未启动的 fake），
        // 且本方登记为空（启动即登记因 processId<=0 早退）⇒ **候选 PID 判不出**。
        AcadRuntime.StartupRetryAttempts = 2;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(10);
        AcadRuntime.ProcessLauncher = _ => new Process();   // 未启动 → SafeProcessId 恒 0
        AcadRuntime.OwnershipMatches = (_, __) => true;
        var app = new GateApp();
        AcadAttach.ActiveObjectResolver = _ => app;
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => Array.Empty<VendorProcessSnapshot>();
        AcadWindows.HwndReader = _ => 0;                   // 手上实例 PID 不可判定（全程）

        var rt = new AcadRuntime();
        rt.EnsureAppTArch("TElec20V5");
        Assert.Empty(VendorInstanceRegistry.Read("acad"));

        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);                    // **拒绝**（不静默、不放行）
        Assert.False(rt.OwnInstanceStopped);
        string refusal = Assert.IsType<string>(rt.OwnInstanceQuitRefusal);
        Assert.Contains("PID 不可判定", refusal, StringComparison.Ordinal);

        string audit = AuditText();
        Assert.Contains("end-without-confirmation", audit, StringComparison.Ordinal);   // **落审计**
        Assert.Contains("exempt=false", audit, StringComparison.Ordinal);
        Assert.Contains("不可判定", audit, StringComparison.Ordinal);
    }

    // ================= T10 修轮2 #4 / 修轮3 A：Quit 被拒且 PID 不可判定 ⇒ 如实报「不可判定」，绝不给出可动作点名 PID =================

    /// <summary>
    /// T10 修轮3 A：真实形态（<c>candidate&gt;0</c> ∧ 只读扫描**非空**）的 TArch 夹具。
    /// <para>零进程：<c>ProcessLauncher</c> 返回**未启动**的 <see cref="Process"/>（<c>SafeProcessId</c> 恒 0）；
    /// <see cref="AcadRuntime.ProcessIdReader"/> 缝让该 fake 句柄返回正整数 <c>7777</c>
    /// ⇒ 启动即登记 ⇒ 本方登记唯一 ⇒ <c>CanQuitOwnApp</c> 的候选 PID=<c>7777</c>&gt;0。</para>
    /// <para>零 COM / 零 ROT / 零真窗口：<see cref="AcadAttach.RotAttachByPid"/>、
    /// <see cref="AcadWindows.WindowsOfProcess"/>、<see cref="AcadWindows.CloseWindow"/> 全部注入。</para>
    /// </summary>
    private (AcadRuntime Rt, GateApp App) TArchLaunchedWithCandidatePid()
    {
        var app = new GateApp();
        AcadRuntime.StartupRetryAttempts = 2;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(10);
        AcadRuntime.ProcessLauncher = _ => new Process();              // **未启动** → 绝不拉起任何进程
        AcadRuntime.ProcessIdReader = _ => CandidatePid;               // 缝：fake 句柄返回正整数 PID
        AcadRuntime.LaunchStartTimeReader = _ => Start;               // 缝：登记用启动时间（不触进程表）
        AcadRuntime.OwnershipMatches = (_, __) => true;
        AcadAttach.RotAttachByPid = (_, __) => app;                   // 缝：零 ROT / 零 COM
        AcadWindows.WindowsOfProcess = _ => Array.Empty<AcadWindows.TopLevelWindow>();   // 零真窗口枚举
        AcadWindows.CloseWindow = _ => throw new InvalidOperationException("测试绝不得触碰真实窗口");
        VendorGuard.ProcessNames = () => Array.Empty<string>();       // 守卫快路径：启动前无本厂商进程
        VendorGuard.InstanceEnumerator = _ => new[] { new VendorProcessSnapshot(CandidatePid, Start, false, null) };
        AcadWindows.HwndReader = _ => 0;                              // **手上实例 PID 不可判定**（全程）

        var rt = new AcadRuntime();
        rt.EnsureAppTArch("TElec20V5");
        return (rt, app);
    }

    [Fact]
    public void QuitRefused_PidIndeterminate_ReportsHonestly_NeverFabricatesPid()
    {
        // **真实形态**（T10 修轮3 A）：candidate>0 ∧ 只读扫描非空。
        // 旧夹具形状（candidate==0 ∧ 扫描为空）下的负向断言
        // `DoesNotMatch(@"PID=[1-9]\d*")` / `DoesNotContain("[PID=")` 在真实形态下**必红**
        // ——`CanQuitOwnApp` 会把 `按候选 PID=7777` 拼进拒绝原文，`BuildQuitRefusal` 还会对
        // 只读扫描到的每个实例 dump `[PID=…，启动时间=…]`，二者都被 `BuildQuitRefusedReport`
        // 经 `OwnInstanceQuitRefusal` **原样嵌入**报告。故本用例改为断言
        // 「**没有可动作点名 PID**」而非「没有任何 PID」。
        (AcadRuntime rt, GateApp app) = TArchLaunchedWithCandidatePid();
        VendorLaunchRecord registered = Assert.Single(VendorInstanceRegistry.Read("acad"));
        Assert.Equal(CandidatePid, registered.Pid);                   // 候选 PID 的来源：本方登记唯一
        Assert.True(registered.LaunchedByProcess);

        // 收尾时只读扫描**非空**且启动时间与登记不一致（PID 复用形态）⇒ 统一判定拒绝。
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            new VendorProcessSnapshot(CandidatePid, Start.AddHours(5), false, null),
        };

        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);                    // **未发出 Quit**
        Assert.False(rt.OwnInstanceStopped);

        string report = Assert.IsType<string>(rt.OwnInstanceStopReport);
        Assert.Contains("PID 不可判定（HWND/窗口→PID 读取失败）", report, StringComparison.Ordinal);
        Assert.Contains("不得编造 PID", report, StringComparison.Ordinal);
        Assert.Contains("用途=", report, StringComparison.Ordinal);                       // 用途（读不到就如实写不可读）
        Assert.Contains("登记文件=", report, StringComparison.Ordinal);
        Assert.Contains(VendorInstanceRegistry.FilePathFor("acad"), report, StringComparison.Ordinal);
        Assert.Contains("启动登记**已保留**", report, StringComparison.Ordinal);

        // T10 修轮3 A①：报告**不得**再写「不给出任何点名 PID」这种在真实形态下为假的绝对断言，
        // 必须改为如实措辞「不给出任何**可动作**点名 PID」+「不得直接用于授权」。
        Assert.DoesNotContain("不给出任何点名 PID", report, StringComparison.Ordinal);
        Assert.Contains("不给出任何可动作点名 PID", report, StringComparison.Ordinal);
        Assert.Contains("**不得**直接用于授权", report, StringComparison.Ordinal);

        // **真实形态下成立的断言**（替换原夹具形状的三条）：
        // ① 报告里**确实**出现正整数 PID（候选 PID + 只读扫描 dump）——如实披露事实，不是可动作 PID；
        Assert.Contains("按候选 PID=" + CandidatePid, report, StringComparison.Ordinal);
        Assert.Contains("[PID=" + CandidatePid, report, StringComparison.Ordinal);
        // ② 但**绝不得**出现「点名=<数字>」形式的可动作指引；
        Assert.DoesNotMatch(@"CADAGENT_ALLOW_KILL_UNPROVEN_INSTANCE=\d", report);
        // ③ 也**绝不得**出现可动作 PID 段（「可动作：设 …」）。
        Assert.DoesNotContain("可动作：设", report, StringComparison.Ordinal);
        // ④ T10 修轮4 N-5（排他性补强）：本夹具的只读扫描**只含** CandidatePid(7777)
        // （`TArchLaunchedWithCandidatePid` 的 `InstanceEnumerator` 与本用例收尾时的覆写都只返回
        // `Snap(CandidatePid, …)`），故报告里除 7777 外**不得**出现任何正整数 PID——
        // 防「可动作点名 PID」借披露事实混入。**已核**：登记文件路径（`cadagent-t10f1-pid-<guid>`，
        // 小写 `pid-` 且无 `=`）、`用途="不可读"`、`StartTimeText` 文案均不产生 `PID=<数字>`。
        // T10 修轮5 F8：原 `(?!7777)` 是**前缀**排除（`PID=77771` 不会被捕获）→ 加 `\b`
        // 使其只排除「恰为 7777」的 PID；断言**只变强**（排除范围收窄）。
        Assert.DoesNotMatch(@"PID=(?!7777\b)[1-9]\d*", report);

        // ⑤ T10 修轮5 F6（本用例的真实形态**恰好走零条登记分支**：候选 PID 已在 `_registeredPids`
        // ⇒ 命中 `BuildQuitRefusal` 的 `_registeredPids.Contains` 门 `continue`）：
        // 拒绝原文尾部必须如实写「本次扫描**未新增登记**任何…」，**绝不得**再写「候选已登记」。
        // 对 BASE `10e537c` **必红**（BASE 该分支写的是「本次扫描**未登记**任何」/ 修轮 3 之前写「候选已登记」）。
        Assert.Contains("本次扫描**未新增登记**任何", report, StringComparison.Ordinal);
        Assert.DoesNotContain("候选已登记", report, StringComparison.Ordinal);
    }

    // ================= T10 修轮3 B：登记文件路径推导失败 ⇒ Dispose 绝不抛 =================

    [Fact]
    public void QuitRefused_RegistryPathDerivationFails_DisposeDoesNotThrow_AndReportsUnreadable()
    {
        // `VendorGuard.RegistryFilePathFor` 直取 `PathProvider()`；同方法的 `ScanInstances` /
        // `PurposeOf` 都有保护，唯独它没有 → 路径推导失败会让 `Dispose` 抛出
        // （改动前该分支只拼字符串、不会抛）。修后必须如实写「登记文件=不可读（路径推导失败）」。
        AcadRuntime.StartupRetryAttempts = 2;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(10);
        AcadRuntime.ProcessLauncher = _ => new Process();   // 未启动 → SafeProcessId 恒 0
        AcadRuntime.OwnershipMatches = (_, __) => true;
        var app = new GateApp();
        AcadAttach.ActiveObjectResolver = _ => app;
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => Array.Empty<VendorProcessSnapshot>();
        AcadWindows.HwndReader = _ => 0;                   // 手上实例 PID 不可判定（全程）

        var rt = new AcadRuntime();
        rt.EnsureAppTArch("TElec20V5");

        // 路径推导缝抛异常（登记读/写/审计都各自有 try/catch，不受影响）。
        VendorInstanceRegistry.PathProvider = () => throw new InvalidOperationException("路径推导失败（测试注入）");

        rt.Dispose();                                      // **绝不得抛**

        Assert.Equal(0, app.QuitCalls);
        Assert.False(rt.OwnInstanceStopped);
        string report = Assert.IsType<string>(rt.OwnInstanceStopReport);
        Assert.Contains("登记文件=不可读（路径推导失败）", report, StringComparison.Ordinal);
    }

    // ================= T10 修轮3 E：陈旧拒绝 / 陈旧手上 PID 不得跨决策配对 =================

    [Fact]
    public void StaleQuitRefusal_IsClearedAtDisposeEntry_NeverPairedAcrossDecisions()
    {
        // 第一次决策（Restart）留下 `OwnInstanceQuitRefusal` + `_lastInHandInstancePid`；
        // 第二次决策（Dispose）在进入 `CanQuitOwnApp` **之前**就抛异常 ⇒ 陈旧值**不得**残留，
        // 更**不得**被 `BuildQuitRefusedReport` 当作同一次决策配对使用。
        (AcadRuntime rt, QuitRecordingApp app) = ActivatedOwnInstance();
        // 条件①不满足（记录不是由本次进程生命周期写下）⇒ 拒绝 Quit。
        VendorInstanceOwnershipClassifier.CurrentProcessStartUtc = () => DateTime.UtcNow.AddHours(9);

        rt.Restart();
        string stale = Assert.IsType<string>(rt.OwnInstanceQuitRefusal);
        Assert.Contains("不得免确认结束", stale, StringComparison.Ordinal);

        AcadRuntime.PreDisposeFaultInjector = () => throw new InvalidOperationException("Dispose 故障注入（测试）");
        Assert.Throws<InvalidOperationException>(() => rt.Dispose());

        Assert.Null(rt.OwnInstanceQuitRefusal);            // 陈旧拒绝不得跨决策残留
        Assert.Null(rt.OwnInstanceStopReport);             // 陈旧值不得被配对成报告
        _ = app;
    }

    // ================= N5：披露值不得跨决策残留 =================

    [Fact]
    public void StaleEndDisclosure_IsResetAtEveryDecisionEntry()
    {
        (AcadRuntime rt, QuitRecordingApp app) = ActivatedOwnInstance();
        VendorLaunchRecord ours = Assert.Single(VendorInstanceRegistry.Read("acad"));
        var foreign = new VendorLaunchRecord(OwnPid, Start, "other-live-task", DateTime.UtcNow, 999)
        {
            Unproven = false,
            LaunchedByProcess = true,
            OwnerStartTimeUtc = DateTime.UtcNow.AddHours(-3),
        };
        WriteRecords(ours, foreign);
        VendorGuard.ProcessAlive = pid => pid == 999;

        rt.Restart();                                      // 第一次决策：条件⑤命中 ⇒ 必须披露
        Assert.NotNull(rt.LastEndDisclosure);

        rt.Restart();                                      // 第二次决策：无实例 ⇒ 陈旧披露**不得**继续暴露
        Assert.Null(rt.LastEndDisclosure);
        _ = app;
    }

    // ================= T10 修轮4 N-4：Restart 入口复位必须在**任何可能抛出的调用之前** =================

    [Fact]
    public void StaleQuitRefusal_IsClearedAtRestartEntry_BeforeAnyThrowingCall()
    {
        // 决策①（Restart）留下陈旧 `OwnInstanceQuitRefusal`；决策②（Restart）在**旧复位点之前**
        // ——即 `RetryBusy(() => { _doc?.Close(false); })` 忙拒绝耗尽——抛出。
        // 旧实现下复位位于该调用**之后** ⇒ 陈旧拒绝原样残留，并可能被 `BuildQuitRefusedReport`
        // 当作**同一次决策**配对使用。修后入口（`Run(...)` 之前）即复位 ⇒ 必须为 null。
        // **全程零 CAD / 零 COM / 零进程 / 零窗口**：忙拒绝由 fake 文档注入，`ProcessLauncher` 不参与。
        var app = new BusyCloseApp();
        bool activated = false;
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => { activated = true; return app; };
        VendorGuard.ProcessNames = () => activated ? new[] { "acad" } : Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { Snap(OwnPid) }
            : Array.Empty<VendorProcessSnapshot>();
        AcadRuntime.StartupRetryAttempts = 2;                     // 有界：2 次后耗尽上抛
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(10);

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");

        // ---- 决策①：条件①不满足（记录不是由本次进程生命周期写下）⇒ 拒绝 Quit ⇒ 留下陈旧拒绝 ----
        VendorInstanceOwnershipClassifier.CurrentProcessStartUtc = () => DateTime.UtcNow.AddHours(9);
        rt.Restart();
        string stale = Assert.IsType<string>(rt.OwnInstanceQuitRefusal);
        Assert.Contains("不得免确认结束", stale, StringComparison.Ordinal);   // **当次**拒绝原文未被入口复位吃掉

        // ---- 重新打开文档（`_doc` 重新非空），并令其 `Close` 抛忙拒绝 ----
        VendorGuard.ProcessNames = () => Array.Empty<string>();   // 守卫快路径：不枚举、不拉起任何进程
        rt.Open("fake.dwg");
        app.RejectCloseAsBusy = true;

        // ---- 决策②：忙拒绝耗尽 ⇒ 在**旧复位点之前**抛出 ----
        Assert.Throws<COMException>(() => rt.Restart());
        Assert.Null(rt.OwnInstanceQuitRefusal);                   // 陈旧拒绝**不得**跨决策残留

        app.RejectCloseAsBusy = false;
        try { rt.Dispose(); } catch { /* 清理 best-effort：断言已完成 */ }
        _ = app;
    }

    // ================= T10 修轮5 F2：`LastEndDisclosure` 也必须纳入入口复位 =================

    /// <summary>
    /// T10 修轮5 F2：`LastEndDisclosure`（条件⑤披露）此前**只在** <c>CanQuitOwnApp</c> 入口复位；
    /// 若在到达它之前抛出（<c>Dispose</c> 的 <c>PreDisposeFaultInjector</c> / <c>Restart</c> 的
    /// <c>RetryBusy(_doc?.Close(false))</c> 忙拒绝耗尽），上一决策的披露会原样残留。
    /// 入口复位后必须为 null；**当次**披露不因此丢失（同一次决策内 <c>CanQuitOwnApp</c> →
    /// <c>AllowEndWithoutConfirmation</c> 仍会写回）。**零 CAD / 零 COM / 零进程 / 零窗口。**
    /// </summary>
    [Fact]
    public void StaleEndDisclosure_IsClearedAtDisposeEntry_BeforePreDisposeFaultInjector()
    {
        (AcadRuntime rt, QuitRecordingApp app) = ActivatedOwnInstance();

        // ---- 决策①（Restart）：条件⑤命中（他方存活任务登记过同一实例）⇒ 必须披露 ----
        VendorLaunchRecord ours = Assert.Single(VendorInstanceRegistry.Read("acad"));
        var foreign = new VendorLaunchRecord(OwnPid, Start, "other-live-task", DateTime.UtcNow, 999)
        {
            Unproven = false,
            LaunchedByProcess = true,
            OwnerStartTimeUtc = DateTime.UtcNow.AddHours(-3),
        };
        WriteRecords(ours, foreign);
        VendorGuard.ProcessAlive = pid => pid == 999;

        rt.Restart();
        Assert.NotNull(rt.LastEndDisclosure);                 // **当次**披露未被入口复位吃掉

        // ---- 决策②（Dispose）：在 `CanQuitOwnApp` **之前**抛出 ----
        AcadRuntime.PreDisposeFaultInjector = () => throw new InvalidOperationException("Dispose 故障注入（测试）");
        Assert.Throws<InvalidOperationException>(() => rt.Dispose());

        Assert.Null(rt.LastEndDisclosure);                    // 陈旧披露**不得**跨决策残留（对 BASE 必红）
        _ = app;
    }

    [Fact]
    public void StaleEndDisclosure_IsClearedAtRestartEntry_BeforeAnyThrowingCall()
    {
        // 与上一条同源，但走 `Restart()` 入口：忙拒绝耗尽在**旧复位点之前**抛出。
        // **全程零 CAD / 零 COM / 零进程 / 零窗口**：忙拒绝由 fake 文档注入，`ProcessLauncher` 不参与。
        var app = new BusyCloseApp();
        bool activated = false;
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => { activated = true; return app; };
        VendorGuard.ProcessNames = () => activated ? new[] { "acad" } : Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { Snap(OwnPid) }
            : Array.Empty<VendorProcessSnapshot>();
        AcadRuntime.StartupRetryAttempts = 2;                     // 有界：2 次后耗尽上抛
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(10);

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");

        // ---- 决策①（Restart）：条件⑤命中 ⇒ 必须披露 ----
        VendorLaunchRecord ours = Assert.Single(VendorInstanceRegistry.Read("acad"));
        var foreign = new VendorLaunchRecord(OwnPid, Start, "other-live-task", DateTime.UtcNow, 999)
        {
            Unproven = false,
            LaunchedByProcess = true,
            OwnerStartTimeUtc = DateTime.UtcNow.AddHours(-3),
        };
        WriteRecords(ours, foreign);
        VendorGuard.ProcessAlive = pid => pid == 999;

        rt.Restart();
        Assert.NotNull(rt.LastEndDisclosure);                     // **当次**披露未被入口复位吃掉

        // ---- 决策②（Restart）：重新打开文档并令其 `Close` 抛忙拒绝 ⇒ 在 `CanQuitOwnApp` 之前抛出 ----
        VendorGuard.ProcessNames = () => Array.Empty<string>();   // 守卫快路径：不枚举、不拉起任何进程
        rt.Open("fake.dwg");
        app.RejectCloseAsBusy = true;

        Assert.Throws<COMException>(() => rt.Restart());
        Assert.Null(rt.LastEndDisclosure);                        // 陈旧披露**不得**跨决策残留（对 BASE 必红）

        app.RejectCloseAsBusy = false;
        try { rt.Dispose(); } catch { /* 清理 best-effort：断言已完成 */ }
    }
}
