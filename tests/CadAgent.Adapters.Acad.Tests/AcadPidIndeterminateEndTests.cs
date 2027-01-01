using System.Diagnostics;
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
    private readonly int _origAttempts = AcadRuntime.StartupRetryAttempts;
    private readonly TimeSpan _origDelay = AcadRuntime.StartupRetryDelay;
    private readonly string _registryDir;

    private const int OwnPid = 4242;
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

    // ================= T10 修轮2 #4：Quit 被拒且 PID 不可判定 ⇒ 如实报「不可判定」，绝不编造 PID =================

    [Fact]
    public void QuitRefused_PidIndeterminate_ReportsHonestly_NeverFabricatesPid()
    {
        // TArch 形态：本方 /p 启动进程句柄在手（创建证明成立）但句柄 PID 不可读（未启动的 fake），
        // 本方登记为空 ⇒ **候选 PID 判不出**；手上实例 PID 不可判定（HWND 不可读，全程）。
        // ⇒ Quit 被拒，未停止报告必须**如实**写「PID 不可判定」+ 用途 + 登记文件路径，
        //   且**不得**出现任何编造/代理 PID。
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

        Assert.Equal(0, app.QuitCalls);                    // **未发出 Quit**
        Assert.False(rt.OwnInstanceStopped);

        string report = Assert.IsType<string>(rt.OwnInstanceStopReport);
        Assert.Contains("PID 不可判定（HWND/窗口→PID 读取失败）", report, StringComparison.Ordinal);
        Assert.Contains("不得编造 PID", report, StringComparison.Ordinal);
        Assert.Contains("用途=", report, StringComparison.Ordinal);                       // 用途（读不到就如实写不可读）
        Assert.Contains("登记文件=", report, StringComparison.Ordinal);
        Assert.Contains(VendorInstanceRegistry.FilePathFor("acad"), report, StringComparison.Ordinal);
        Assert.Contains("启动登记**已保留**", report, StringComparison.Ordinal);

        // **绝不编造 PID**：报告里不得出现任何正整数 PID，也不得出现「点名=<数字>」形式的可动作指引，
        // 更不得出现可动作 PID 段（`[PID=`）。
        Assert.DoesNotMatch(@"PID=[1-9]\d*", report);
        Assert.DoesNotMatch(@"CADAGENT_ALLOW_KILL_UNPROVEN_INSTANCE=\d", report);
        Assert.DoesNotContain("[PID=", report, StringComparison.Ordinal);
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
}
