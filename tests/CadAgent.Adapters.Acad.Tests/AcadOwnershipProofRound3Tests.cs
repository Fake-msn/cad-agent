using System.Diagnostics;
using CadAgent.Adapters.Acad;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// T9 复审第三轮（2027-01-01）：Important-1（未证实登记覆写他方存活任务的已证实记录 / 清除路径不复查）、
/// Important-2（结构性守卫未覆盖 <c>AcadProbe</c> 激活缝与 <c>ProcessLauncher</c>）、
/// Minor-1（放行 Quit 前复核启动时间）、Minor-2（被正面证伪的实例不得登记为未证实）、
/// Minor-3（探针拒绝分支补只读披露 / 审计 / 未证实登记）的红→绿用例。
/// <para>
/// 全程**零 COM、零真机、零进程启动**：ProgIdResolver / CreateComInstance / ProgIdValidator /
/// 进程枚举缝 / 存活缝 / 登记目录缝 / HWND→PID 缝 / 探针激活缝全部注入或处于 fail-loud 默认；
/// **不启动、不附着、不关闭、不杀死任何 CAD 进程**。
/// </para>
/// <para>
/// **Important-1 的用例必须能看见真实登记文件**：本类把
/// <see cref="VendorInstanceOwnershipClassifier.RecordsReader"/> 指向
/// <see cref="VendorInstanceRegistry.Read"/>（真实文件读取），并直接读文件内容断言——
/// 只有这样「覆写」才是**可观测**的（上一轮用例用解耦的内存 reader，测试看不见破坏）。
/// </para>
/// </summary>
public class AcadOwnershipProofRound3Tests : IDisposable
{
    private readonly Func<string, Type?> _origResolver = AcadRuntime.ProgIdResolver;
    private readonly Func<Type, object?> _origCreate = AcadRuntime.CreateComInstance;
    private readonly Func<string, ProgIdValidation> _origValidator = AcadRuntime.ProgIdValidator;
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
    private readonly Func<string, Process?> _origLauncher = AcadRuntime.ProcessLauncher;
    private readonly Func<Type, object?> _origProbeCreate = AcadProbe.CreateComInstance;
    private readonly Func<bool> _origLaneAuthorized = LiveLaneGate.Authorized;
    private readonly string _registryDir;

    /// <summary>候选实例的启动时间：取**未来**时刻，确保恒 ≥ 激活前快照取样时刻
    /// （否则会被 Minor-2 的「正面证伪」分支先拦下，Important-1 的红证据就不干净）。</summary>
    private static readonly DateTime Start = DateTime.UtcNow.AddHours(1);

    public AcadOwnershipProofRound3Tests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t9r3-acad-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_registryDir);
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        // **真实登记文件**（不是解耦 reader）——覆写必须可观测。
        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        AcadRuntime.ProgIdValidator = AcadProgIdSeam.Ok;
        VendorGuard.CurrentProcessId = () => 42;
        VendorGuard.ProcessAlive = _ => false;
        VendorGuard.ExitWait = TimeSpan.FromMilliseconds(120);
        AcadWindows.HwndReader = _ => 1234;
        AcadWindows.WindowProcessId = _ => 4242;
        // T10：本类的结构性守卫用例要断言「未 opt-in ⇒ 读 Available 必 fail-loud」，
        // 这条只有在**真机通道已授权**时才测得到（未授权时探针在授权闸处即返回「未取证」）。
        // 其余缝全部注入/为 fail-loud ⇒ **绝不启动、不附着、不关闭、不杀死任何 CAD 进程**。
        LiveLaneGate.Authorized = () => true;
    }

    public void Dispose()
    {
        AcadRuntime.ProgIdResolver = _origResolver;
        AcadRuntime.CreateComInstance = _origCreate;
        AcadRuntime.ProgIdValidator = _origValidator;
        VendorGuard.ProcessNames = _origNames;
        VendorGuard.InstanceEnumerator = _origEnumerator;
        VendorGuard.ProcessAlive = _origAlive;
        VendorGuard.CurrentProcessId = _origCurrentPid;
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        VendorGuard.ExitWait = _origExit;
        AcadWindows.HwndReader = _origHwnd;
        AcadWindows.WindowProcessId = _origWindowPid;
        AcadRuntime.ProcessLauncher = _origLauncher;
        AcadProbe.CreateComInstance = _origProbeCreate;
        LiveLaneGate.Authorized = _origLaneAuthorized;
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
        new(pid, start ?? Start, visible, title);

    /// <summary>把一条「登记进程＝<paramref name="owner"/>」的**已证实**记录写进**真实登记文件**。</summary>
    private void SeedProvenRecordInFile(int pid, DateTime start, int owner)
    {
        string path = VendorInstanceRegistry.FilePathFor("acad");
        string json =
            "[{\"Pid\":" + pid +
            ",\"StartTimeUtc\":\"" + start.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") + "\"" +
            ",\"Purpose\":\"acad-com-other-task\"" +
            ",\"RecordedAtUtc\":\"" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") + "\"" +
            ",\"OwnerProcessId\":" + owner +
            ",\"Unproven\":false}]";
        File.WriteAllText(path, json);
    }

    // ================= Important-1：未证实登记不得覆写他方存活任务的已证实记录 =================

    [Fact]
    public void I1R3_ForeignLiveProvenRecord_IsNotOverwrittenByOurUnprovenRegistration()
    {
        // 另一活着的 CadAgent 任务（PID 999）已把 PID=4242 登记为**它自己的已证实**实例。
        // 本进程激活后证明不了归属 → 拒绝 Quit → BuildQuitRefusal 走「登记本方未证实」分支。
        // 旧实现 `RegisterUnproven` 的 `RemoveAll(r => r.Pid == pid)` 会**删掉对方的已证实记录**。
        var app = new QuitRecordingApp();
        SeedProvenRecordInFile(4242, Start, owner: 999);
        VendorGuard.ProcessAlive = pid => pid == 999;   // 登记进程 999 仍存活
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => app;
        VendorGuard.ProcessNames = () => Array.Empty<string>();   // 快照快路径 → 空集
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(4242) };

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);
        Assert.False(rt.OwnInstanceStopped);
        Assert.Contains("另一任务派发", rt.OwnInstanceQuitRefusal);

        // **直接读真实登记文件**：对方的已证实记录必须原封不动，且我们一条未证实记录都不许写。
        var records = VendorInstanceRegistry.Read("acad");
        var foreign = Assert.Single(records);
        Assert.Equal(4242, foreign.Pid);
        Assert.False(foreign.Unproven);
        Assert.Equal(999, foreign.OwnerProcessId);
        Assert.Equal("acad-com-other-task", foreign.Purpose);
    }

    [Fact]
    public void I1R3_NoForeignRecord_StillRegistersUnprovenResidue()
    {
        // 负向对照：无他方存活登记时，N-3 的可恢复性**不得**被 Important-1 的收紧误伤。
        // （走「PID 不可判定」拒绝路径，与既有 N3 用例同款夹具。）
        var app = new QuitRecordingApp();
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => app;
        AcadWindows.HwndReader = _ => 0;                        // PID 不可判定
        VendorGuard.ProcessNames = () => Array.Empty<string>();  // 快照快路径 → 空集
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(7777) };

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);
        var unproven = Assert.Single(VendorInstanceRegistry.Read("acad"));
        Assert.True(unproven.Unproven);
        Assert.Equal(7777, unproven.Pid);
    }

    // ================= Minor-2：被正面证伪（启动时间早于快照）的实例不得登记为未证实 =================

    [Fact]
    public void Minor2_StartTimeBeforeSnapshot_IsNotRegisteredAsUnproven()
    {
        // 启动时间早于激活前快照取样时刻 = 该进程**不可能**由本次激活产生（已被正面证伪）。
        // 登记它等于把他方实例标记成本方可清除候选。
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
        Assert.Contains("早于激活前快照取样时刻", rt.OwnInstanceQuitRefusal);
        Assert.Empty(VendorInstanceRegistry.Read("acad"));   // 一条都不许登记（已证实与未证实都不许）
        Assert.Contains("PID=4242", rt.OwnInstanceQuitRefusal);   // 但只读披露必须保留
    }

    // ================= Minor-1：放行 Quit 前必须复核启动时间（PID 复用窗口） =================

    [Fact]
    public void Minor1_RegisteredPid_StartTimeChangedOnRescan_RefusesQuit()
    {
        // 本方登记成功（PID=4242 + 启动时间 T1），但放行 Quit 前再扫一次时同号进程的启动时间
        // 已变成 T2（PID 复用）→ 不得凭 PID 号放行。
        var app = new QuitRecordingApp();
        bool activated = false;
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => { activated = true; return app; };
        VendorGuard.ProcessNames = () => activated ? new[] { "acad" } : Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { Snap(4242, Start) }
            : Array.Empty<VendorProcessSnapshot>();

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        Assert.Single(VendorInstanceRegistry.Read("acad"));   // 本方登记确实成立

        // 放行 Quit 前的那次只读复核：同号 PID 的启动时间已变（PID 复用窗口）。
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(4242, Start.AddMinutes(30)) };
        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);
        Assert.False(rt.OwnInstanceStopped);
        Assert.Contains("复核启动时间失败", rt.OwnInstanceQuitRefusal);
    }

    [Fact]
    public void Minor1_RegisteredPid_StartTimeUnchanged_StillQuits()
    {
        // 正向对照：启动时间未变 → 仍须放行（收紧不得把本方实例也拒掉）。
        var app = new QuitRecordingApp();
        bool activated = false;
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => { activated = true; return app; };
        VendorGuard.ProcessNames = () => activated ? new[] { "acad" } : Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { Snap(4242, Start) }
            : Array.Empty<VendorProcessSnapshot>();

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.Equal(1, app.QuitCalls);
        Assert.True(rt.OwnInstanceStopped);
        Assert.Empty(VendorInstanceRegistry.Read("acad"));
    }

    // ================= Important-2：结构性守卫必须覆盖探针激活缝与 ProcessLauncher =================

    [Fact]
    public void StructuralGuard_ForgettingToInjectProcessLauncher_FailsLoudInsteadOfStartingAcad()
    {
        // 结构性守卫（Important-2）：未注入 ProcessLauncher 时**绝不得**真的 Process.Start(acad.exe /p …)。
        //
        // **先做身份断言（不调用被测委托）**：若默认不是 fail-loud 桩，本行即红、后面的行为断言
        // **不会执行** —— 即使守卫被人摘掉，本用例也**绝不会真的拉起 AutoCAD**
        // （本轮探针曾因「先调用后断言」而在守卫被摘掉时真实启动了一个 acad.exe，见报告事故披露）。
        TestComActivationGuard.InstallFailLoudDefault();
        Assert.NotEqual(
            ((Func<string, Process?>)AcadRuntime.DefaultProcessLauncher).Method,
            AcadRuntime.ProcessLauncher.Method);

        var ex = Assert.Throws<InvalidOperationException>(() => AcadRuntime.ProcessLauncher("TElec20V5"));
        Assert.Contains("结构性守卫", ex.Message);
        Assert.Contains("未注入 AcadRuntime.ProcessLauncher", ex.Message);
    }

    [Fact]
    public void StructuralGuard_ProbeActivationSeam_DefaultsToFailLoud()
    {
        // 结构性守卫（Important-2）：读 AcadProbe.Available 会走 Activator.CreateInstance——
        // 正是此前事故中拉起实例的路径；未显式 opt-in 时必须是 fail-loud。
        //
        // **T9 复审第四轮 New-2**：旧用例**直调委托**，绕过了 `AcadProbe._probe` 里那条
        // `catch (Exception ex)`——守卫的 fail-loud `InvalidOperationException` 被
        // `ClassifyActivationFailure`（只返字符串、从不 rethrow）吞成 `Available==false`，
        // 再被 `Skip.IfNot(...)` **静默跳过**而非变红。旧用例因此**测不到**这条。
        // 现改为**经 `Available` 路径**断言。
        //
        // **先做身份断言（不求值探针、不调用任何被测委托）**：守卫被摘掉时本行即红，
        // 后续**不会**求值 `Available`，因此本用例**绝不可能**拉起 AutoCAD。
        // （身份参照物用 `AllowRealProbeActivation()` 返回的**真实委托**——取委托不调用、不激活。）
        Assert.NotEqual(
            TestComActivationGuard.RealProbeActivationDelegate().Method,
            AcadProbe.CreateComInstance.Method);

        // 归属守卫快路径放行（只读，不启动）
        VendorGuard.ProcessNames = () => Array.Empty<string>();

        // **2027-01-02 CI 顺序依赖修复**：此前本用例未注入只读解析缝——本机装有 AutoCAD 时
        // ProgID 解析返回非 null 才能走到激活缝；CI runner 无 AutoCAD，解析返回 null 即早退
        // （Available=false、不抛），把「不抛」结论缓存进 fail-loud 槽并连带 3 条同类用例。
        // 现注入与 AcadLiveLaneTests / AcadProbeSeamScopedCacheTests 同款的只读缝（注册表事实 +
        // 解析缝 + 空进程名），使求值必然走到 fail-loud 激活缝；全程零 COM、零进程启动。
        Func<string, Type?> origResolver = AcadProbe.ProgIdTypeResolver;
        Func<string, ProgIdRegistration> origRegReader = VendorProgIdRegistry.RegistrationReader;
        Func<string[]> origNames = VendorGuard.ProcessNames;
        Func<string, VendorProcessSnapshot[]> origEnumerator = VendorGuard.InstanceEnumerator;
        try
        {
            VendorProgIdRegistry.RegistrationReader = progId => new ProgIdRegistration(
                progId, true, "{0D327DA6-B4DF-4842-B833-2CFF84F0948F}",
                @"C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation", null);
            AcadProbe.ProgIdTypeResolver = _ => typeof(object);
            VendorGuard.ProcessNames = () => Array.Empty<string>();
            VendorGuard.InstanceEnumerator = _ => Array.Empty<VendorProcessSnapshot>();

            // **T9 门禁修复**：本用例**不再**依赖「断言前/后调用 ResetProbeForTests() 把缓存清空」这条
            // 其它类的纪律——探针缓存已按**激活缝身份**分槽：此刻当前缝是 fail-loud 桩，
            // 任何真机类留下的结论都**只**属于真实缝那一槽，本用例读不到它 ⇒ 必然重新求值并 fail-loud。
            // （证明见 `AcadProbeSeamScopedCacheTests`：「已存在缓存结论 + 缝还原为 fail-loud ⇒ 必抛」。）
            // 旧的 `finally { ResetProbeForTests(); }` 同时被移除：它会**清掉真机缝的结论**，
            // 使其后的真机类再求值一次（=全量门禁多拉起一次 AutoCAD），而结构性修之后它已无必要。
            var ex = Assert.Throws<InvalidOperationException>(() => { _ = AcadProbe.Available; });
            Assert.Contains("结构性守卫", ex.Message);
            Assert.Contains("AcadProbe", ex.Message);
        }
        finally
        {
            AcadProbe.ProgIdTypeResolver = origResolver;
            VendorProgIdRegistry.RegistrationReader = origRegReader;
            VendorGuard.ProcessNames = origNames;
            VendorGuard.InstanceEnumerator = origEnumerator;
        }
    }

    [Fact]
    public void StructuralGuard_RealOptIns_AreExplicitAndRestorable()
    {
        TestComActivationGuard.InstallFailLoudDefault();

        // T9 复审第四轮 Minor-6：装回真实缝后必须 try/finally 还原——旧实现只靠类 Dispose 兜底，
        // 中途断言失败会把真实激活泄漏给同进程后续用例。
        try
        {
            // 显式 opt-in 后三条缝都必须真的换成真实实现……
            AcadRuntime.CreateComInstance = TestComActivationGuard.AllowRealComActivation();
            AcadRuntime.ProcessLauncher = TestComActivationGuard.AllowRealProcessLaunch();
            TestComActivationGuard.AllowRealProbeActivation();
            Assert.Equal(((Func<string, Process?>)AcadRuntime.DefaultProcessLauncher).Method,
                AcadRuntime.ProcessLauncher.Method);
            // typeof(object) 不是 COM 类型：Activator.CreateInstance 只造一个普通对象，不激活任何 CAD。
            Assert.NotNull(AcadRuntime.CreateComInstance(typeof(object)));
            Assert.NotNull(AcadProbe.CreateComInstance(typeof(object)));

            // ……且可还原回 fail-loud（不得把真实激活泄漏给后续单测）。
            TestComActivationGuard.RestoreFailLoudDefault();
            TestComActivationGuard.RestoreProcessLaunchFailLoudDefault();
            TestComActivationGuard.RestoreProbeFailLoudDefault();
            Assert.Throws<InvalidOperationException>(() => AcadRuntime.CreateComInstance(typeof(object)));
            Assert.Throws<InvalidOperationException>(() => AcadRuntime.ProcessLauncher("TElec20V5"));
            Assert.Throws<InvalidOperationException>(() => AcadProbe.CreateComInstance(typeof(object)));
        }
        finally
        {
            // Minor-6：无论中途断言成败，三条缝都必须回到 fail-loud（安全方向）。
            TestComActivationGuard.RestoreFailLoudDefault();
            TestComActivationGuard.RestoreProcessLaunchFailLoudDefault();
            TestComActivationGuard.RestoreProbeFailLoudDefault();
        }
    }

    // ================= Minor-6：授权门钉子类不得 opt-in 真实激活 =================

    [Fact]
    public void Minor6_S1DeliveryEvidenceTests_DoesNotOptIntoRealActivation()
    {
        // 授权门钉子类**从不激活**（授权门在 harness 第一条语句拦下；只读 AcadProbe.Evaluations 计数器）。
        // 若它 opt-in 真实激活，等于对该类撤掉 fail-loud 结构性保护。
        TestComActivationGuard.InstallFailLoudDefault();

        var pin = new TchLiveS1DeliveryEvidenceTests();
        try
        {
            // 先做身份断言（不调用被测委托）：若默认不是 fail-loud 桩，本行即红、后续行为断言不执行，
            // 即使守卫被摘掉也**绝不会真的拉起 AutoCAD**。
            Assert.NotEqual(
                ((Func<string, Process?>)AcadRuntime.DefaultProcessLauncher).Method,
                AcadRuntime.ProcessLauncher.Method);
            Assert.Throws<InvalidOperationException>(() => AcadRuntime.CreateComInstance(typeof(object)));
            Assert.Throws<InvalidOperationException>(() => AcadRuntime.ProcessLauncher("TElec20V5"));
            Assert.Throws<InvalidOperationException>(() => AcadProbe.CreateComInstance(typeof(object)));
        }
        finally { pin.Dispose(); }
    }

    // ================= Minor-3：探针拒绝分支必须披露 + 审计 + 登记未证实（且留下已激活实例） =================

    [Fact]
    public void Minor3_ProbeQuitRefusal_DisclosesAuditsAndRegistersUnproven()
    {
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            Snap(7777),
            Snap(8888, visible: true, title: "user.dwg - AutoCAD 2017"),
        };

        string text = AcadProbe.BuildQuitRefusal("归属无法证明", new HashSet<int>(), snapshotAtUtc: DateTime.UtcNow.AddMinutes(-5));

        Assert.Contains("已激活的实例留在场上", text);   // 如实说明残留，不谎称已收尾
        Assert.Contains("PID=7777", text);
        Assert.Contains("PID=8888", text);
        Assert.Contains("user.dwg - AutoCAD 2017", text);
        Assert.Contains(VendorGuard.KillUnprovenOptInVariable, text);

        var unproven = Assert.Single(VendorInstanceRegistry.Read("acad"));
        Assert.True(unproven.Unproven);
        Assert.Equal(7777, unproven.Pid);   // 有可见窗口的绝不登记

        string audit = File.ReadAllText(VendorInstanceRegistry.FilePathFor("acad") + "-audit.log");
        Assert.Contains("probe-quit-refused", audit);
    }

    [Fact]
    public void Minor3_ProbeQuitRefusal_SnapshotFailed_DisclosesButRegistersNothing()
    {
        // 快照失败（beforePids=null）→ 不得登记任何记录（否则等于放宽 kill 安全），但披露与审计必须落。
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(7777) };

        string text = AcadProbe.BuildQuitRefusal("激活前实例快照失败", beforePids: null, snapshotAtUtc: DateTime.UtcNow.AddMinutes(-5));

        Assert.Contains("PID=7777", text);
        Assert.Empty(VendorInstanceRegistry.Read("acad"));
        // T10 修轮5 F3（探针镜像）：零登记形态 ⇒ 尾部必须如实写「本次扫描**未新增登记**任何…」，
        // **绝不得**再写「候选已登记」（对 BASE 必红）。既有断言一条未删、只增。
        Assert.Contains("本次扫描**未新增登记**任何", text);
        Assert.DoesNotContain("候选已登记", text);
        Assert.Contains("probe-quit-refused",
            File.ReadAllText(VendorInstanceRegistry.FilePathFor("acad") + "-audit.log"));
    }

    [Fact]
    public void Minor3_ProbeQuitRefusal_ForeignLiveOwnerRecord_IsNotRegistered()
    {
        // 探针侧同样不得覆写另一存活任务的已证实登记（Important-1 在探针侧的对应约束）。
        SeedProvenRecordInFile(7777, Start, owner: 999);
        VendorGuard.ProcessAlive = pid => pid == 999;
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(7777, Start) };

        AcadProbe.BuildQuitRefusal("归属无法证明", new HashSet<int>(), snapshotAtUtc: DateTime.UtcNow.AddMinutes(-5));

        var foreign = Assert.Single(VendorInstanceRegistry.Read("acad"));
        Assert.False(foreign.Unproven);
        Assert.Equal(999, foreign.OwnerProcessId);
    }

    // ================= T10 断路器裁定 N-1：`RegisterUnproven` 未抛出 ≠ 已落盘 =================

    [Fact]
    public void T10Breaker_RegistryWriteFails_RefusalNeverClaimsCandidatesRegistered()
    {
        // `RegisterUnproven` 整体包在 try/catch 内（`Read` 自身 fail-closed 返回空表、写盘异常被吞）
        // ⇒ 写盘失败时它**仍正常返回**。仅凭「未抛出」计数会让 `>0` 分支谎称「候选已登记」，
        // 而磁盘上一条都没有 ⇒ 操作者照做设变量也清不掉任何东西。
        // 修后必须**读回校验**才计数 ⇒ 落零登记如实分支（对 BASE `4e8b0bb` 必红）。
        // 全程零 COM / 零进程 / 零窗口：只注入既有缝。
        const int pid = 7791;
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(pid, Start) };
        VendorInstanceRegistry.PathProvider = () => throw new InvalidOperationException("登记目录不可写（测试注入）");

        string text = AcadProbe.BuildQuitRefusal("写盘失败形态", new HashSet<int>(), snapshotAtUtc: DateTime.UtcNow.AddMinutes(-5));

        Assert.Contains("PID=" + pid, text);
        Assert.Contains("本次扫描**未新增登记**任何", text);
        Assert.DoesNotContain("候选已登记", text);
        Assert.Empty(VendorInstanceRegistry.Read("acad"));
    }

    [Fact]
    public void T10Breaker_RegistryWriteSucceeds_RefusalStillClaimsCandidatesRegistered()
    {
        // 正向对照：写盘成功时读回校验必须**仍计入** ⇒ 「候选已登记」文案不得被读回校验误伤。
        const int pid = 7792;
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(pid, Start) };

        string text = AcadProbe.BuildQuitRefusal("写盘成功形态", new HashSet<int>(), snapshotAtUtc: DateTime.UtcNow.AddMinutes(-5));

        Assert.Contains("候选已登记", text);
        VendorLaunchRecord record = Assert.Single(VendorInstanceRegistry.Read("acad"));
        Assert.Equal(pid, record.Pid);
        Assert.True(record.Unproven);
    }
}
