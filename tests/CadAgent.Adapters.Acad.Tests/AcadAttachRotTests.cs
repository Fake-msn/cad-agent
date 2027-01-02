using System.Diagnostics;
using CadAgent.Adapters.Acad;
using CadAgent.Core.Cad;
using Xunit;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// fix/acad-rot-pid-filter：ROT 附着按**本方进程 PID** 过滤。
/// 根因（真机实证 3/4 全量失败）：类间交接时，前一真机类刚 Quit 的 AutoCAD 实例注册可能仍在
/// ROT 里——<c>GetActiveObject</c> 取"当前活动对象"会拿到该已退出/他方实例 → 归属校验伪失败
/// "ROT 附着实例非本方启动（归属校验失败）"。改为枚举 ROT、按"实例窗口所属 PID == 本方 PID
/// 且进程存活"过滤后附着。本文件只用缝（无 COM、无真机、不拉起 acad.exe）。
/// 失败用例 maxAttempts:2 → 2s 内必然终局（生产轮询常量 1000ms，确定性）。
/// </summary>
public class AcadAttachRotTests : IDisposable
{
    private readonly Func<string, int, object?> _origRot = AcadAttach.RotAttachByPid;
    // B5（技术债批次B）：窗口句柄/窗口→PID 缝已统一到 AcadWindows（AcadAttach 与 AcadRuntime
    // 共用同一生产实现与同一注入点；本类只保存/还原这一对）。
    private readonly Func<object?, int> _origHwnd = AcadWindows.HwndReader;
    private readonly Func<IntPtr, int> _origWindowPid = AcadWindows.WindowProcessId;
    private readonly Func<int, bool> _origAlive = AcadAttach.PidAlive;
    // C-I2（技术债批次C）：显示名预过滤跳过诊断缝（默认 noop；宿主可注入日志）。
    private readonly Action<string> _origSkipDiag = AcadAttach.RotSkipDiagnostics;

    public void Dispose()
    {
        AcadAttach.RotAttachByPid = _origRot;
        AcadWindows.HwndReader = _origHwnd;
        AcadWindows.WindowProcessId = _origWindowPid;
        AcadAttach.PidAlive = _origAlive;
        AcadAttach.RotSkipDiagnostics = _origSkipDiag;
    }

    private const int OurPid = 4242;
    private const int ForeignPid = 1111;

    // I-2（PR#31 评审）：该用例只钉住 PID 透传（AttachByPid → RotAttachByPid 的 pid 实参）；
    // 多候选在 ROT 层的选择由 DefaultRotAttachByPid（私有+P/Invoke，结构性不可单测）承担，
    // 由真机轮次覆盖。故不得据此宣称"他方实例并存时只认本方"——那是过滤器内部的职责。
    [Fact]
    public void AttachByPid_PassesOwnPidToFilter()
    {
        var oursApp = new object();
        var askedPids = new List<int>();
        AcadAttach.RotAttachByPid = (progId, pid) =>
        {
            askedPids.Add(pid);
            return pid == OurPid ? oursApp : null;
        };

        var app = AcadAttach.AttachByPid("AutoCAD.Application", OurPid, maxAttempts: 1);

        Assert.Same(oursApp, app);
        Assert.Equal(new[] { OurPid }, askedPids);   // 过滤器收到的恰是本方 PID（不写死、不透传 0）
    }

    // 只有他方/已退出实例注册（过滤器恒无本方候选）→ 有界轮询耗尽→响亮拒绝（CLI 据此降级）。
    // M-4：末轮不 Sleep ⇒ maxAttempts=2 只有 1 个节拍（≈1s）。阈值取 1800ms 而非 2500ms：
    // 后者放过"末轮仍 Sleep"的回归（=2 个节拍≈2s 也判绿），1800ms 才有判别力。
    [Fact]
    public void AttachByPid_OnlyForeignRegistration_ThrowsAfterExhaustion()
    {
        int calls = 0;
        AcadAttach.RotAttachByPid = (_, _) =>
        {
            calls++;
            return null;   // 过滤后无本方候选（他方/已退出实例不算）
        };
        var sw = Stopwatch.StartNew();

        // B7（技术债批次B）：耗尽按**内部终局类型**上抛（不再靠消息子串判定可回退）；
        // 文案逐字不变（真机排障口径保持）。
        var ex = Assert.Throws<RotFilterExhaustedException>(
            () => AcadAttach.AttachByPid("AutoCAD.Application", OurPid, maxAttempts: 2));

        sw.Stop();
        Assert.Contains("未见本方 AutoCAD 实例注册", ex.Message);
        Assert.Contains(OurPid.ToString(), ex.Message);
        Assert.Equal(2, calls);
        Assert.True(sw.Elapsed < TimeSpan.FromMilliseconds(1800), $"耗尽耗时 {sw.ElapsedMilliseconds}ms");
    }

    // M-1：某轮过滤器返回 null（如该轮的 GetObject 查表对全部 moniker 都判负）→ 下一轮命中本方实例：
    // 证明"单轮无候选"不会终止整个附着轮询。注意此处语义是 **IRunningObjectTable.GetObject 查表**
    // （不是 IMoniker.BindToObject 绑定——绑定语义已在评审 follow-up 1 移除）。
    [Fact]
    public void AttachByPid_FirstPollNullThenMatch_PicksLaterCandidate()
    {
        var oursApp = new object();
        int calls = 0;
        AcadAttach.RotAttachByPid = (_, pid) =>
        {
            calls++;
            if (calls == 1) return null;            // 该轮查表无有效候选（模型：全部判负被跳过）
            return pid == OurPid ? oursApp : null;
        };

        var app = AcadAttach.AttachByPid("AutoCAD.Application", OurPid, maxAttempts: 3);

        Assert.Same(oursApp, app);
        Assert.Equal(2, calls);
    }

    // I2（评审 follow-up 1）：本方进程已退出 → 立即中止，不空转满轮询上界；消息精确钉住。
    // abortIf 首轮即真 ⇒ 一次 ROT 枚举都不该做（连 1s 节拍都不该等）。
    // M-2：maxAttempts 由 1000 收至 5——首轮即中止时轮询上界无关紧要，5 已足够区分"中止 vs 空转"。
    [Fact]
    public void AttachByPid_AbortIfTrue_ThrowsExitedMessageOnFirstPoll()
    {
        int rotCalls = 0;
        AcadAttach.RotAttachByPid = (_, _) =>
        {
            rotCalls++;
            return null;
        };
        var sw = Stopwatch.StartNew();

        var ex = Assert.Throws<CadRuntimeException>(() => AcadAttach.AttachByPid(
            "AutoCAD.Application", OurPid, maxAttempts: 5, abortIf: () => true));

        sw.Stop();
        Assert.Equal("本方 AutoCAD 进程已退出（附着中止）", ex.Message);
        Assert.Equal(0, rotCalls);                             // 首轮即中止：未做无意义的 ROT 枚举
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2));     // 不等 1s 节拍（更不空转 5s 上界）
    }

    // I-1（PR#31 评审）：abortIf **每轮都要问**——不只首轮。场景：首轮进程尚在（abortIf=false）
    // → 该轮过滤器无候选 → 1 个节拍后进程已退出（abortIf=true）→ 立刻中止，不再做第二轮枚举。
    // 若把 abortIf 判定提到循环外（只问一次），该用例即退化为满 5 轮 polling（rotCalls=5、≈4s）。
    [Fact]
    public void AttachByPid_AbortIfTurnsTrueOnSecondPoll_ThrowsExitedMessage()
    {
        int rotCalls = 0;
        AcadAttach.RotAttachByPid = (_, _) =>
        {
            rotCalls++;
            return null;   // 首轮：本方实例尚未注册（/p 启动慢）
        };
        int abortCalls = 0;
        var sw = Stopwatch.StartNew();

        var ex = Assert.Throws<CadRuntimeException>(() => AcadAttach.AttachByPid(
            "AutoCAD.Application", OurPid, maxAttempts: 5,
            abortIf: () => ++abortCalls > 1));   // 第 1 问 false；第 2 问起 true

        sw.Stop();
        Assert.Equal("本方 AutoCAD 进程已退出（附着中止）", ex.Message);
        Assert.Equal(1, rotCalls);                // 第二轮判定为"已退出"→ 中止，不再枚举
        Assert.Equal(2, abortCalls);              // 确实问了两轮（不是首轮就中止）
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"中止耗时 {sw.ElapsedMilliseconds}ms");
    }

    // 进程已死 → 候选被排除（ROT 残留的退出实例注册不得被认成本方实例）。
    [Fact]
    public void OwnedByPid_DeadProcess_Excluded()
    {
        AcadWindows.HwndReader = _ => 7777;
        AcadWindows.WindowProcessId = _ => OurPid;
        AcadAttach.PidAlive = _ => false;

        Assert.False(AcadAttach.OwnedByPid(new object(), OurPid));

        AcadAttach.PidAlive = _ => true;
        Assert.True(AcadAttach.OwnedByPid(new object(), OurPid));   // 对照：存活即认
    }

    // 不可判定 / 他方窗口 → 一律排除（错认会把 Quit 打到他方实例上）。
    [Fact]
    public void OwnedByPid_ForeignWindowOrUnreadableHwnd_Excluded()
    {
        AcadAttach.PidAlive = _ => true;

        AcadWindows.HwndReader = _ => 7777;
        AcadWindows.WindowProcessId = _ => ForeignPid;
        Assert.False(AcadAttach.OwnedByPid(new object(), OurPid));   // 窗口属他方 PID

        AcadWindows.WindowProcessId = _ => OurPid;
        AcadWindows.HwndReader = _ => throw new InvalidOperationException("HWND 不可读");
        Assert.False(AcadAttach.OwnedByPid(new object(), OurPid));   // 读不出窗口

        AcadWindows.HwndReader = _ => 0;
        Assert.False(AcadAttach.OwnedByPid(new object(), OurPid));   // 无窗口句柄

        AcadWindows.HwndReader = _ => 7777;
        Assert.False(AcadAttach.OwnedByPid(null, OurPid));           // 无候选
        Assert.False(AcadAttach.OwnedByPid(new object(), 0));        // 无目标 PID
    }

    // M-3（PR#31 评审）：归属判定的**两个**下游查询各自抛异常时均 fail-closed——
    // 候选被排除且异常不得逃逸到轮询（否则单轮 COM/系统错误会被当成"附着失败"打死整个进程等待）。
    [Fact]
    public void OwnedByPid_WindowProcessIdThrows_Excluded()
    {
        AcadWindows.HwndReader = _ => 7777;
        AcadAttach.PidAlive = _ => true;
        AcadWindows.WindowProcessId = _ => throw new InvalidOperationException("窗口→PID 查询失败");

        Assert.False(AcadAttach.OwnedByPid(new object(), OurPid));   // 不抛，且不认
    }

    // M-3：存活判定抛异常（进程查询竞态/无权限）→ 同样 fail-closed。
    [Fact]
    public void OwnedByPid_PidAliveThrows_Excluded()
    {
        AcadWindows.HwndReader = _ => 7777;
        AcadWindows.WindowProcessId = _ => OurPid;
        AcadAttach.PidAlive = _ => throw new InvalidOperationException("存活判定失败");

        Assert.False(AcadAttach.OwnedByPid(new object(), OurPid));   // 不抛，且不认
    }

    // 默认存活判定缝（无 COM、无 acad.exe）：非法 PID=false，宿主自身 PID=true。
    [Fact]
    public void DefaultPidAlive_InvalidAndLivePids()
    {
        Assert.False(AcadAttach.PidAlive(0));
        Assert.False(AcadAttach.PidAlive(-1));
        using var self = Process.GetCurrentProcess();
        Assert.True(AcadAttach.PidAlive(self.Id));
    }

    // 缝注入后 Dispose 必须还原默认实现（跨测试类不串味）。
    [Fact]
    public void Seams_RestoredToDefaults_AfterDispose()
    {
        AcadWindows.HwndReader = _ => 1;
        AcadAttach.PidAlive = _ => false;
        AcadWindows.WindowProcessId = _ => 1;
        AcadAttach.RotAttachByPid = (_, _) => null;
        AcadAttach.RotSkipDiagnostics = _ => { };

        Dispose();

        Assert.Same(_origHwnd, AcadWindows.HwndReader);
        Assert.Same(_origAlive, AcadAttach.PidAlive);
        Assert.Same(_origWindowPid, AcadWindows.WindowProcessId);
        Assert.Same(_origRot, AcadAttach.RotAttachByPid);
        Assert.Same(_origSkipDiag, AcadAttach.RotSkipDiagnostics);
    }

    // ---- C-I2（技术债批次C）：显示名预过滤的安全阀与跳过诊断 ----

    // 混合名单：正常路径逐条按策略判定（含 null=不可判定仍考虑）；跳过项逐条发诊断。
    [Fact]
    public void PrefilterDisplayNames_MixedList_NormalPathUnchanged()
    {
        var skipped = new List<string>();
        AcadAttach.RotSkipDiagnostics = s => skipped.Add(s);

        var decided = AcadAttach.ResolveDisplayNameConsiderations(
            new string?[] { @"C:\dwg\Drawing1.dwg", "AutoCAD.Application", null, "!{00020906-0000-0000-C000-000000000046}" });

        Assert.Equal(new[] { true, false, true, true }, decided);
        Assert.Equal(new[] { "skip:AutoCAD.Application" }, skipped);
    }

    // 安全阀：整轮**零** moniker 通过策略 → 全部按"考虑"处理（不逐条 skip）。
    // 防的是策略判据失灵（如显示名布局变化）把本方实例整轮漏掉、回退路径又恰好不可用。
    // D（微修复波D）：安全阀触发须**一次留痕** "valve:all-rejected"——排障者要能区分
    // "预过滤整轮放行（策略失灵）"与"根本没有候选（ROT 空）"。
    [Fact]
    public void PrefilterDisplayNames_AllRejected_SafetyValveConsidersAllAndTracesOnce()
    {
        var skipped = new List<string>();
        AcadAttach.RotSkipDiagnostics = s => skipped.Add(s);

        var decided = AcadAttach.ResolveDisplayNameConsiderations(
            new string?[] { "AutoCAD.Application", @"C:\Program Files\Autodesk\AutoCAD 2014\acad.exe", "TypeLib" });

        Assert.All(decided, Assert.True);
        Assert.Equal(new[] { "valve:all-rejected" }, skipped);   // 一次留痕，不逐条 skip
    }

    // D（微修复波D）：跳过诊断节流——每轮至多首 3 条 "skip:{name}"（ROT 杂项多时不刷屏）；
    // 第 4 条起仅省略诊断，被拒项仍按"考虑"=false 处理（诊断节流不改变判定语义）。
    [Fact]
    public void PrefilterDisplayNames_ManySkips_EmitsAtMostThreePerRound()
    {
        var skipped = new List<string>();
        AcadAttach.RotSkipDiagnostics = s => skipped.Add(s);

        var decided = AcadAttach.ResolveDisplayNameConsiderations(new string?[]
        {
            "AutoCAD.Application", "TypeLib", "Ole", "ProgID4", "ProgID5", @"C:\dwg\Drawing1.dwg"
        });

        Assert.Equal(new[] { false, false, false, false, false, true }, decided);
        Assert.Equal(new[] { "skip:AutoCAD.Application", "skip:TypeLib", "skip:Ole" }, skipped);
    }

    // 空轮：无 moniker → 空判定（不触发安全阀、不迭代）。
    [Fact]
    public void PrefilterDisplayNames_EmptyRound_NoDecisions()
    {
        Assert.Empty(AcadAttach.ResolveDisplayNameConsiderations(Array.Empty<string?>()));
    }
}

/// <summary>
/// EnsureAppTArch 接线（fix/acad-rot-pid-filter）：本方 PID 可判定 → 走 <see cref="AcadAttach.AttachByPid"/>
/// 过滤路径；PID 不可判定（fake/未启动进程）→ 回退既有 <see cref="AcadAttach.AttachOnly"/> 路径
/// （旧测试缝口径不变）。归属校验 + 有界重试保留为纵深防御。全部缝注入，无 COM、无真机。
/// </summary>
public class EnsureAppTArchPidFilterTests : IDisposable
{
    private readonly Func<string, Process?> _origLauncher = AcadRuntime.ProcessLauncher;
    private readonly Func<Process, int> _origProcessId = AcadRuntime.ProcessIdReader;
    private readonly Func<string, object?> _origActive = AcadAttach.ActiveObjectResolver;
    private readonly Func<string, int, object?> _origRot = AcadAttach.RotAttachByPid;
    private readonly Func<string[]> _origNames = VendorGuard.ProcessNames;
    // T9：钉版本校验缝（注入「通过」保持确定性）。
    private readonly Func<string, ProgIdValidation> _origValidator = AcadRuntime.ProgIdValidator;
    private readonly Func<int, AcadWindows.TopLevelWindow[]> _origWindows = AcadWindows.WindowsOfProcess;
    private readonly Action<IntPtr> _origClose = AcadWindows.CloseWindow;
    private readonly Func<dynamic, Process, bool> _origOwnership = AcadRuntime.OwnershipMatches;
    private readonly Func<Process, bool> _origCleanup = AcadRuntime.TarchProcessCleanup;
    private readonly Func<Process, bool> _origProcExited = AcadRuntime.ProcExitedReader;
    private readonly int _origPidAttachAttempts = AcadRuntime.PidAttachAttempts;
    private readonly int _origPidFallbackAttempts = AcadRuntime.PidFallbackAttempts;
    private readonly int _origAttempts = AcadRuntime.StartupRetryAttempts;
    private readonly TimeSpan _origDelay = AcadRuntime.StartupRetryDelay;
    private readonly TimeSpan? _origOwnershipWindow = AcadRuntime.OwnershipRetryWindowOverride;
    private readonly TimeSpan? _origAttachDeadline = AcadRuntime.AttachTotalDeadlineOverride;
    // C-I1（技术债批次C）：回退保留预算测试缝（相位预算：总时限 - 保留 = PID 相位上界）。
    private readonly TimeSpan? _origFallbackReserve = AcadRuntime.AttachFallbackReserveOverride;

    public EnsureAppTArchPidFilterTests()
    {
        // 守卫缝：本机 acad 进程存在与否不影响单测；关窗缝全 fake（绝不枚举/投递真实窗口）。
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        AcadRuntime.ProgIdValidator = AcadProgIdSeam.Ok;
        AcadWindows.WindowsOfProcess = _ => Array.Empty<AcadWindows.TopLevelWindow>();
        AcadWindows.CloseWindow = _ => { };
        AcadRuntime.StartupRetryAttempts = 2;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(10);
        // T9 复审第二轮 N-4：登记目录与存活缝必须注入——否则本类会写用户真实
        // %LOCALAPPDATA%\CadAgent\instances\acad.json，且 ProcessIdReader 注入的 4242 若恰好存在
        // 会让 Dispose 等满 ExitWait（15s）。
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        VendorGuard.ProcessAlive = _ => false;
        // T9 复审第二轮 N-1：DefaultOwnershipMatches 已改 fail-closed；fake app 无 HWND →
        // 本类测的是「按 PID 过滤的 ROT 附着」而非归属判定，显式注入相符（各用例可再覆盖为 false）。
        AcadRuntime.OwnershipMatches = (_, __) => true;
    }

    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly string _registryDir =
        Path.Combine(Path.GetTempPath(), $"cadagent-t9-rotpid-{Guid.NewGuid():N}");

    public void Dispose()
    {
        AcadRuntime.ProcessLauncher = _origLauncher;
        AcadRuntime.ProcessIdReader = _origProcessId;
        AcadAttach.ActiveObjectResolver = _origActive;
        AcadAttach.RotAttachByPid = _origRot;
        VendorGuard.ProcessNames = _origNames;
        AcadRuntime.ProgIdValidator = _origValidator;
        AcadWindows.WindowsOfProcess = _origWindows;
        AcadWindows.CloseWindow = _origClose;
        AcadRuntime.OwnershipMatches = _origOwnership;
        AcadRuntime.TarchProcessCleanup = _origCleanup;
        AcadRuntime.ProcExitedReader = _origProcExited;
        AcadRuntime.PidAttachAttempts = _origPidAttachAttempts;
        AcadRuntime.PidFallbackAttempts = _origPidFallbackAttempts;
        AcadRuntime.StartupRetryAttempts = _origAttempts;
        AcadRuntime.StartupRetryDelay = _origDelay;
        AcadRuntime.OwnershipRetryWindowOverride = _origOwnershipWindow;
        AcadRuntime.AttachTotalDeadlineOverride = _origAttachDeadline;
        AcadRuntime.AttachFallbackReserveOverride = _origFallbackReserve;
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        VendorGuard.ProcessAlive = _origAlive;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    private const int LaunchedPid = 4242;

    // 接线主场景：ProcessLauncher 给的是 fake Process（真实 PID 不可得）→ ProcessIdReader 缝
    // 注入 4242 → EnsureAppTArch 必须以 4242 走 AttachByPid，且绝不再触 GetActiveObject。
    [Fact]
    public void EnsureAppTArch_LaunchedPidKnown_AttachesByPid()
    {
        AcadRuntime.ProcessLauncher = _ => new Process();
        AcadRuntime.ProcessIdReader = _ => LaunchedPid;
        var fake = new PidFilterGateApp();
        var askedPids = new List<int>();
        AcadAttach.ActiveObjectResolver = _ => throw new InvalidOperationException("PID 路径不得触 GetActiveObject");
        AcadAttach.RotAttachByPid = (progId, pid) =>
        {
            // T9：ProgID 已钉版本（AutoCAD.Application.21）；断言仍钉住「ROT 附着用的就是
            // VendorProfiles.Acad.ProgId 本身」，避免与 profile 漂移（判据未弱化：仍断言精确来源）。
            Assert.Equal(VendorProfiles.Acad.ProgId, progId);
            askedPids.Add(pid);
            return pid == LaunchedPid ? fake : null;
        };
        using var rt = new AcadRuntime();

        var app = (object)rt.EnsureAppTArch("TElec20V5");

        Assert.Same(fake, app);
        Assert.Equal(new[] { LaunchedPid }, askedPids);   // 附着按本方 PID 过滤
    }

    // 接线对照：PID 不可判定（0）→ 回退既有 AttachOnly 路径（真实 PID 拿不到的测试/未启动进程）。
    [Fact]
    public void EnsureAppTArch_LaunchedPidUnknown_FallsBackToActiveObjectPath()
    {
        AcadRuntime.ProcessLauncher = _ => new Process();
        AcadRuntime.ProcessIdReader = _ => 0;
        bool rotCalled = false;
        AcadAttach.RotAttachByPid = (_, _) => { rotCalled = true; return null; };
        var fake = new PidFilterGateApp();
        AcadAttach.ActiveObjectResolver = _ => fake;
        using var rt = new AcadRuntime();

        var app = (object)rt.EnsureAppTArch("TElec20V5");

        Assert.Same(fake, app);
        Assert.False(rotCalled);   // 零 PID 不走 ROT 过滤
    }

    // 纵深防御：PID 过滤后归属校验仍保留——不符→有界重试→窗口耗尽仍不符→原响亮拒绝，
    // 且绝不 Quit 附着实例、只清理本方启动进程。
    [Fact]
    public void EnsureAppTArch_PidPathOwnershipMismatch_StillRejectsAndCleansOwnProcess()
    {
        AcadRuntime.OwnershipRetryWindowOverride = TimeSpan.FromMilliseconds(120);
        Process? launched = null;
        AcadRuntime.ProcessLauncher = _ => launched = new Process();
        AcadRuntime.ProcessIdReader = _ => LaunchedPid;
        Process? cleaned = null;
        AcadRuntime.TarchProcessCleanup = p => { cleaned = p; return true; };
        var fake = new PidFilterGateApp();
        AcadAttach.RotAttachByPid = (_, _) => fake;
        AcadRuntime.OwnershipMatches = (_, __) => false;   // 注入：归属恒不符
        using var rt = new AcadRuntime();

        var ex = Assert.Throws<CadRuntimeException>(() => { rt.EnsureAppTArch("TElec20V5"); });

        Assert.Contains("归属校验失败", ex.Message);
        Assert.Equal(0, fake.QuitCalls);      // 绝不 Quit 附着实例
        Assert.Same(launched, cleaned);       // 只清理本方启动进程
    }

    // I3（评审 follow-up 1）：ROT 过滤**耗尽**（非进程退出）→ 单次回退既有 GetActiveObject 通道，
    // 回退命中后照常过归属校验并继续（构建可继续，不因一次过滤耗尽整体失败）。
    [Fact]
    public void EnsureAppTArch_RotFilterExhausted_FallsBackToActiveObjectOnce()
    {
        AcadRuntime.ProcessLauncher = _ => new Process();
        AcadRuntime.ProcessIdReader = _ => LaunchedPid;
        AcadRuntime.PidAttachAttempts = 1;      // 一轮即耗尽（单测不真轮询 180s）
        AcadRuntime.PidFallbackAttempts = 1;
        int rotCalls = 0;
        AcadAttach.RotAttachByPid = (_, _) => { rotCalls++; return null; };   // 过滤恒无本方候选
        var fake = new PidFilterGateApp();
        int activeCalls = 0;
        AcadAttach.ActiveObjectResolver = _ => { activeCalls++; return fake; };
        using var rt = new AcadRuntime();

        var app = (object)rt.EnsureAppTArch("TElec20V5");

        Assert.Same(fake, app);       // 回退命中→过归属校验→返回（构建继续）
        Assert.Equal(1, rotCalls);    // ROT 过滤只耗尽一次
        Assert.Equal(1, activeCalls); // 回退只做一次
    }

    // I3：回退也失败 → 原错误链路上抛（保留"未见本方 AutoCAD 实例注册"根因文案，不吞诊断）。
    [Fact]
    public void EnsureAppTArch_RotFilterExhaustedAndFallbackEmpty_Throws()
    {
        AcadRuntime.ProcessLauncher = _ => new Process();
        AcadRuntime.ProcessIdReader = _ => LaunchedPid;
        AcadRuntime.PidAttachAttempts = 1;
        AcadRuntime.PidFallbackAttempts = 1;
        AcadAttach.RotAttachByPid = (_, _) => null;
        AcadAttach.ActiveObjectResolver = _ => null;
        using var rt = new AcadRuntime();

        var ex = Assert.Throws<CadRuntimeException>(() => { rt.EnsureAppTArch("TElec20V5"); });

        Assert.Contains("未见本方 AutoCAD 实例注册", ex.Message);   // 原根因
        Assert.Contains("ROT 附着超时", ex.Message);               // 回退失败一并披露
    }

    // M-5（PR#31 评审）：ROT 过滤耗尽 + 回退亦耗尽 → 上抛必须是**耗尽**文案，不是"归属校验失败"。
    // 两类失败不同源（"根本没附上" vs "附上了但不属于本方"），混同会误导真机排障。
    // 同时钉住"回退恰发起一次"：PidFallbackAttempts=2 ⇒ ActiveObjectResolver 恰被问 2 次
    // （即一次 AttachOnly 的完整小预算，而不是两次回退各问 1 次）。
    [Fact]
    public void EnsureAppTArch_RotAndFallbackBothExhausted_ReportsExhaustionNotOwnership()
    {
        AcadRuntime.ProcessLauncher = _ => new Process();
        AcadRuntime.ProcessIdReader = _ => LaunchedPid;
        AcadRuntime.PidAttachAttempts = 1;      // 一轮即耗尽
        AcadRuntime.PidFallbackAttempts = 2;    // 回退小预算（1 个节拍，单测快）
        AcadAttach.RotAttachByPid = (_, _) => null;
        int activeCalls = 0;
        AcadAttach.ActiveObjectResolver = _ => { activeCalls++; return null; };   // 回退亦恒空
        using var rt = new AcadRuntime();

        var ex = Assert.Throws<CadRuntimeException>(() => { rt.EnsureAppTArch("TElec20V5"); });

        Assert.Contains("未见本方 AutoCAD 实例注册", ex.Message);   // 根因=耗尽
        Assert.Contains("ROT 过滤", ex.Message);
        Assert.DoesNotContain("归属校验失败", ex.Message);          // 不是归属判定结论
        Assert.Equal(2, activeCalls);                              // 回退恰一次（一次预算 = 2 次轮询）
    }

    // 评审 follow-up 2（守卫）：回退**全局至多一次**——归属不符会再进一轮附着，若闸门每轮重置，
    // 回退就会在嵌套重试里反复追加（反复持有他方实例）。场景：首轮过滤"命中"（对象属他方，
    // AttachByPid 如实返回）→ 归属不符 → 重试轮过滤耗尽 → 回退一次（仍是他方实例）→ 归属不符 →
    // 窗口耗尽 → 响亮拒绝。钉住：回退计数恒 1、轮次有界、绝不 Quit 他方实例。
    [Fact]
    public void EnsureAppTArch_OwnershipMismatchAcrossRetry_FallbackAtMostOnce()
    {
        // 窗口=1 个归属重试节拍（OwnershipRetryDelay 1s）：首轮 mismatch 后 Sleep 填满窗口 ⇒
        // 第 2 轮必为末轮（rotCalls 恒 2）。旧 120ms 窗口在满载机上会被首轮耗时吃掉→只走 1 轮，
        // activeCalls=0 翻车 exact 计数（本地实证：3m35s 慢跑轮红、单跑 173ms 绿）。
        // 上界 1s 不得更大：睡眠节拍封顶 1s，窗口 > 1s+首轮耗时 会追加第 3 轮。
        AcadRuntime.OwnershipRetryWindowOverride = TimeSpan.FromSeconds(1);
        AcadRuntime.ProcessLauncher = _ => new Process();
        AcadRuntime.ProcessIdReader = _ => LaunchedPid;
        AcadRuntime.PidAttachAttempts = 1;      // 每轮只枚举一次（单测不真轮询 180s）
        AcadRuntime.PidFallbackAttempts = 1;
        var foreign = new PidFilterGateApp();
        int rotCalls = 0;
        // 首轮"命中"他方实例（AttachByPid 因此如实返回对象，不耗尽、不回退）；其后过滤恒无候选。
        // 5ms 缝内垫片：模拟真实 ROT 枚举毫秒级耗时，同时保证每轮工作量 ≥1ms ——
        // 消 Thread.Sleep 毫秒截断欠睡 <1ms 时第 2 轮末检未满窗口而追加第 3 轮的竞态。
        AcadAttach.RotAttachByPid = (_, _) =>
        {
            Thread.Sleep(5);
            rotCalls++;
            return rotCalls == 1 ? foreign : null;
        };
        int activeCalls = 0;
        AcadAttach.ActiveObjectResolver = _ => { activeCalls++; return foreign; };
        AcadRuntime.OwnershipMatches = (_, __) => false;   // 注入：归属恒不符（附到的是他方实例）
        AcadRuntime.TarchProcessCleanup = _ => true;
        using var rt = new AcadRuntime();

        var ex = Assert.Throws<CadRuntimeException>(() => { rt.EnsureAppTArch("TElec20V5"); });

        Assert.Contains("归属校验失败", ex.Message);   // 归属不符响亮拒绝（不静默放行他方实例）
        Assert.Equal(1, activeCalls);                  // 回退全程只做一次（嵌套重试不重复回退）
        Assert.Equal(2, rotCalls);                     // 有限轮次：首轮 + 一轮重试即终局（不追加循环）
        Assert.Equal(0, foreign.QuitCalls);            // 绝不 Quit 他方实例
    }

    // I2：本方进程已退出（fake Process 的 HasExited 经缝注入）→ 附着首轮即中止，
    // 不空转轮询、不回退 GetActiveObject，失败清理仍只处置本方启动进程。
    [Fact]
    public void EnsureAppTArch_LaunchedProcessExited_AbortsAttachOnFirstPoll()
    {
        Process? launched = null;
        AcadRuntime.ProcessLauncher = _ => launched = new Process();
        AcadRuntime.ProcessIdReader = _ => LaunchedPid;
        AcadRuntime.ProcExitedReader = _ => true;   // 真实 Process 上 HasExited 无法置位 → 注入
        int rotCalls = 0;
        AcadAttach.RotAttachByPid = (_, _) => { rotCalls++; return null; };
        AcadAttach.ActiveObjectResolver = _ =>
            throw new InvalidOperationException("本方进程已退出：不得回退 GetActiveObject");
        Process? cleaned = null;
        AcadRuntime.TarchProcessCleanup = p => { cleaned = p; return true; };
        using var rt = new AcadRuntime();

        var ex = Assert.Throws<CadRuntimeException>(() => { rt.EnsureAppTArch("TElec20V5"); });

        Assert.Contains("已退出", ex.Message);
        Assert.Equal(0, rotCalls);            // 首轮即中止：未做 ROT 枚举
        Assert.Same(launched, cleaned);       // 失败清理仍只针对本方进程
    }

    // B8（技术债批次B）+ C-I1/I5（技术债批次C）：附着总时限（PID 路径）——相位1 无候选即耗尽时
    // **不得**再发起回退（回退预算已被总时限吃掉）；文案按 I5 逐字：PID 过滤 Xs 已耗 + 回退未完成。
    // 失败清理仍只处置本方进程。
    [Fact]
    public void EnsureAppTArch_AttachTotalDeadlineExceeded_ThrowsDeadlineMessageAndCleansOwnProcess()
    {
        AcadRuntime.AttachTotalDeadlineOverride = TimeSpan.FromMilliseconds(50);
        Process? launched = null;
        AcadRuntime.ProcessLauncher = _ => launched = new Process();
        AcadRuntime.ProcessIdReader = _ => LaunchedPid;
        AcadRuntime.PidAttachAttempts = 10;   // 轮询上界远大于总时限：钉住"总时限先生效"
        // 慢扫描：相位1 唯一一轮即耗尽总时限（相位1 不带 deadline 中止，靠相位预算兜底）。
        AcadAttach.RotAttachByPid = (_, _) => { Thread.Sleep(120); return null; };
        AcadAttach.ActiveObjectResolver = _ =>
            throw new InvalidOperationException("总时限耗尽：不得回退 GetActiveObject");
        Process? cleaned = null;
        AcadRuntime.TarchProcessCleanup = p => { cleaned = p; return true; };
        using var rt = new AcadRuntime();
        var sw = Stopwatch.StartNew();

        var ex = Assert.Throws<CadRuntimeException>(() => { rt.EnsureAppTArch("TElec20V5"); });

        sw.Stop();
        Assert.Contains("附着总时限", ex.Message);
        Assert.Contains("耗尽：PID 过滤", ex.Message);
        Assert.Contains("回退未完成", ex.Message);   // 回退根本没跑：不得写成"回退失败"
        Assert.Same(launched, cleaned);              // 失败清理仍只针对本方进程
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"总时限中止耗时 {sw.ElapsedMilliseconds}ms");
    }

    // B8 + I5：PID 不可判定（AttachOnly 路径）同样受总时限约束——旧语义（无进程退出早退）不变，
    // 只叠加共享的 Stopwatch；文案**不含**回退措辞（该路径没有回退相位）。
    [Fact]
    public void EnsureAppTArch_PidUnknown_AttachTotalDeadlineExceeded_ThrowsDeadlineMessage()
    {
        AcadRuntime.AttachTotalDeadlineOverride = TimeSpan.FromMilliseconds(50);
        AcadRuntime.ProcessLauncher = _ => new Process();
        AcadRuntime.ProcessIdReader = _ => 0;
        AcadAttach.ActiveObjectResolver = _ => null;
        AcadRuntime.TarchProcessCleanup = _ => true;
        using var rt = new AcadRuntime();
        var sw = Stopwatch.StartNew();

        var ex = Assert.Throws<CadRuntimeException>(() => { rt.EnsureAppTArch("TElec20V5"); });

        sw.Stop();
        Assert.Contains("附着总时限", ex.Message);
        Assert.Contains("GetActiveObject 附着未完成", ex.Message);
        Assert.DoesNotContain("回退", ex.Message);   // pid=0 路径无回退相位
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"总时限中止耗时 {sw.ElapsedMilliseconds}ms");
    }

    // C-I1：相位预算的核心承诺——180 轮常量不再是"附着总时限"内的真实上界：
    // 生产默认 120s - 15s 保留 = 105 轮（回退留 15s）。
    [Fact]
    public void ComputeEffectivePidAttachAttempts_ProductionConstants_LeaveFallbackReserve()
    {
        Assert.Equal(105, AcadRuntime.ComputeEffectivePidAttachAttempts(
            180, TimeSpan.FromSeconds(120), TimeSpan.FromSeconds(15)));
        // 预算被保留吃掉（<=0）→ 夹到 1 轮（仍给相位1 一次机会，不出现 0/负数）。
        Assert.Equal(1, AcadRuntime.ComputeEffectivePidAttachAttempts(
            180, TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(15)));
    }

    // D（微修复波D）：相位（重）入按**剩余预算**夹取——总时限 - 已耗时 - 保留，向上取整；
    // 剩余不足 1s 仍保底 1 轮（不出现 0/负数轮）。首入（elapsed=0）与旧口径一致。
    [Fact]
    public void ComputeEffectivePidAttachAttempts_ElapsedClampsToRemainingBudget()
    {
        var total = TimeSpan.FromSeconds(4);
        var reserve = TimeSpan.FromSeconds(2);
        Assert.Equal(2, AcadRuntime.ComputeEffectivePidAttachAttempts(
            180, total, TimeSpan.Zero, reserve));                       // 首入：4-0-2
        Assert.Equal(2, AcadRuntime.ComputeEffectivePidAttachAttempts(
            180, total, TimeSpan.FromSeconds(0.5), reserve));           // 4-0.5-2=1.5→向上取整 2
        Assert.Equal(1, AcadRuntime.ComputeEffectivePidAttachAttempts(
            180, total, TimeSpan.FromSeconds(2), reserve));             // 4-2-2=0 → 保底 1
        Assert.Equal(1, AcadRuntime.ComputeEffectivePidAttachAttempts(
            180, total, TimeSpan.FromSeconds(3.5), reserve));           // 剩余为负 → 保底 1
        Assert.Equal(1, AcadRuntime.ComputeEffectivePidAttachAttempts(
            180, total, TimeSpan.FromSeconds(1.6), reserve));           // 4-1.6-2=0.4→1（向上取整）
    }

    // C-I1：3s 总时限 + 1s 保留 ⇒ effective=2（不是 180）：相位1 恰好两轮后耗尽，
    // 回退恰发起一次并成功——旧实现（180 轮 > 120s 时限）会让回退永远不可达（dead code）。
    [Fact]
    public void EnsureAppTArch_PhaseBudget_PidExhausts_TwoAttemptsThenFallbackOnce()
    {
        AcadRuntime.AttachTotalDeadlineOverride = TimeSpan.FromSeconds(3);
        AcadRuntime.AttachFallbackReserveOverride = TimeSpan.FromSeconds(1);
        AcadRuntime.ProcessLauncher = _ => new Process();
        AcadRuntime.ProcessIdReader = _ => LaunchedPid;
        Assert.Equal(2, AcadRuntime.EffectivePidAttachAttempts());   // 180 → 2（3s-1s）
        int rotCalls = 0;
        AcadAttach.RotAttachByPid = (_, _) => { rotCalls++; return null; };   // 过滤恒无本方候选
        var fake = new PidFilterGateApp();
        int activeCalls = 0;
        AcadAttach.ActiveObjectResolver = _ => { activeCalls++; return fake; };
        using var rt = new AcadRuntime();

        var app = (object)rt.EnsureAppTArch("TElec20V5");

        Assert.Same(fake, app);       // 回退命中→过归属校验→返回
        Assert.Equal(2, rotCalls);    // 相位1 恰两轮（预算收敛，不是 180）
        Assert.Equal(1, activeCalls); // 回退恰一次
    }

    // D（微修复波D）：相位**重入**预算收敛——归属重试再次进入相位1 时，轮询上界按**剩余预算**
    // 重新夹取，不得沿用首轮满预算（否则各轮预算相加越过总时限）。
    // 场景：总时限 4s、保留 2s ⇒ 首轮 effective=2（1s 节拍后耗尽）→ 归属不符 → 1s 重试等待
    // → 次轮剩余 0s ⇒ effective=1。钉住：次轮耗尽文案为"ROT 过滤 1s 超时"（旧实现沿用 2s），
    // ROT 枚举总数 3（旧实现 2+2=4）。
    [Fact]
    public void EnsureAppTArch_Reentry_ClampsPidAttemptsToRemainingBudget()
    {
        AcadRuntime.AttachTotalDeadlineOverride = TimeSpan.FromSeconds(4);
        AcadRuntime.AttachFallbackReserveOverride = TimeSpan.FromSeconds(2);
        AcadRuntime.OwnershipRetryWindowOverride = TimeSpan.FromSeconds(5);   // 覆盖 1 个重试节拍
        AcadRuntime.PidAttachAttempts = 180;   // 配置夹取不参与收敛（剩余预算才是真实上界）
        AcadRuntime.PidFallbackAttempts = 1;
        AcadRuntime.ProcessLauncher = _ => new Process();
        AcadRuntime.ProcessIdReader = _ => LaunchedPid;
        int rotCalls = 0;
        AcadAttach.RotAttachByPid = (_, _) => { rotCalls++; return null; };    // 过滤恒无本方候选
        var foreign = new PidFilterGateApp();
        int activeCalls = 0;
        AcadAttach.ActiveObjectResolver = _ => { activeCalls++; return foreign; };  // 回退命中他方实例
        AcadRuntime.OwnershipMatches = (_, __) => false;   // 归属恒不符 → 重入相位1
        AcadRuntime.TarchProcessCleanup = _ => true;
        using var rt = new AcadRuntime();

        var ex = Assert.Throws<CadRuntimeException>(() => { rt.EnsureAppTArch("TElec20V5"); });

        Assert.Contains("未见本方 AutoCAD 实例注册", ex.Message);
        Assert.Contains("ROT 过滤 1s 超时", ex.Message);   // 次轮剩余预算不足 1s → 保底 1 轮
        Assert.Equal(3, rotCalls);                        // 首轮 2 + 次轮 1（不沿用满预算 2+2）
        Assert.Equal(1, activeCalls);                     // 回退全局至多一次
    }

    // C-I1/I5：相位1 正常耗尽（未超时）→ 回退相位内超时：文案须是"回退失败"
    //（与"回退未完成"区分：后者是回退根本没跑）。
    [Fact]
    public void EnsureAppTArch_DeadlineDuringFallback_ReportsFallbackFailed()
    {
        AcadRuntime.AttachTotalDeadlineOverride = TimeSpan.FromMilliseconds(300);
        AcadRuntime.AttachFallbackReserveOverride = TimeSpan.FromMilliseconds(100);
        AcadRuntime.PidFallbackAttempts = 3;   // 回退 3 轮：第 2 轮轮询前总时限（300ms）已耗尽
        Process? launched = null;
        AcadRuntime.ProcessLauncher = _ => launched = new Process();
        AcadRuntime.ProcessIdReader = _ => LaunchedPid;
        AcadAttach.RotAttachByPid = (_, _) => null;   // 相位1 立即耗尽（effective=1）
        int activeCalls = 0;
        AcadAttach.ActiveObjectResolver = _ => { activeCalls++; return null; };
        Process? cleaned = null;
        AcadRuntime.TarchProcessCleanup = p => { cleaned = p; return true; };
        using var rt = new AcadRuntime();

        var ex = Assert.Throws<CadRuntimeException>(() => { rt.EnsureAppTArch("TElec20V5"); });

        Assert.Contains("附着总时限", ex.Message);
        Assert.Contains("回退失败", ex.Message);
        Assert.DoesNotContain("回退未完成", ex.Message);
        Assert.Equal(1, activeCalls);   // 回退第 1 轮之后即被时限中止（第 2 轮未发起 resolver）
        Assert.Same(launched, cleaned);
    }
}

/// <summary>假天正实例：满足 Gate1（Version 非空 + 1 文档）。**必须 public**——
/// dynamic 绑定按调用方（产品程序集）判可见性。</summary>
public sealed class PidFilterGateApp
{
    public string Version => "19.1s (LMS Tech)";
    public PidFilterGateDocs Documents => new();
    public bool Visible { get; set; }
    public int QuitCalls { get; private set; }
    public void Quit() => QuitCalls++;
}

public sealed class PidFilterGateDocs
{
    public int Count => 1;
}
