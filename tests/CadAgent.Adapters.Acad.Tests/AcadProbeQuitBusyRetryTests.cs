using System.Runtime.InteropServices;
using CadAgent.Adapters.Acad;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// 探针 <c>app.Quit()</c> 的**忙拒绝有界重试**（2027-01-01 只读诊断：真机实测 Quit 抛
/// <c>0x8001010A RPC_E_SERVERCALL_RETRYLATER</c> 后进程一直存活、20s 等待后仍未退出；
/// 生产 <c>AcadRuntime</c> 走 <c>RetryBusy</c>，探针此前**无重试**）。
/// <para>全程零 COM、零真机、零进程启动：ProgID 解析缝 / 注册表读取缝 / 进程枚举缝 / 存活缝 /
/// 当前 PID 缝 / 登记目录缝 / HWND→PID 缝 / 探针激活缝 / 真机通道授权闸 / 忙重试参数全部注入；
/// **不启动、不附着、不关闭、不杀死任何 CAD 进程**（<c>QuitCalls</c> 即「是否发出 Quit」的可断言信号）。</para>
/// </summary>
public class AcadProbeQuitBusyRetryTests : IDisposable
{
    private readonly Func<Type, object?> _origProbeCreate = AcadProbe.CreateComInstance;
    private readonly Func<string, Type?> _origProbeResolver = AcadProbe.ProgIdTypeResolver;
    private readonly Func<string, ProgIdRegistration> _origRegReader = VendorProgIdRegistry.RegistrationReader;
    private readonly Func<string[]> _origNames = VendorGuard.ProcessNames;
    private readonly Func<string, VendorProcessSnapshot[]> _origEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly Func<int> _origCurrentPid = VendorGuard.CurrentProcessId;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly Func<object?, int> _origHwnd = AcadWindows.HwndReader;
    private readonly Func<IntPtr, int> _origWindowPid = AcadWindows.WindowProcessId;
    private readonly TimeSpan _origExit = VendorGuard.ExitWait;
    private readonly TimeSpan _origSettle = AcadProbe.SettleWait;
    private readonly Func<bool> _origLaneAuthorized = LiveLaneGate.Authorized;
    private readonly int _origAttempts = AcadRuntime.StartupRetryAttempts;
    private readonly TimeSpan _origDelay = AcadRuntime.StartupRetryDelay;
    private readonly string _registryDir;

    private const int OwnPid = 4242;
    private static readonly DateTime Start = DateTime.UtcNow.AddHours(1);   // 恒 ≥ 激活前快照取样时刻

    public AcadProbeQuitBusyRetryTests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-quitretry-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_registryDir);
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        VendorProgIdRegistry.RegistrationReader = progId => new ProgIdRegistration(
            progId, true, "{0D327DA6-B4DF-4842-B833-2CFF84F0948F}",
            @"C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation", null);
        AcadProbe.ProgIdTypeResolver = _ => typeof(object);
        // 归属守卫快路径 + 激活前快照恒空（⇒ 本方 PID ∉ 快照，可被证明为本次激活产生）。
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        VendorGuard.ProcessAlive = _ => false;
        VendorGuard.CurrentProcessId = () => OwnPid;
        AcadWindows.HwndReader = _ => 1234;
        AcadWindows.WindowProcessId = _ => OwnPid;
        VendorGuard.ExitWait = TimeSpan.FromMilliseconds(50);
        // 沉降等待上界：要装得下「至少睡 1 次 250ms」的重试路径（300ms < 2×250ms 会被上界截断成假绿），
        // 生产默认 3s。
        AcadProbe.SettleWait = TimeSpan.FromMilliseconds(900);
        LiveLaneGate.Authorized = () => true;
        // 忙重试参数收小（生产默认 60×500ms），用例保持毫秒级；两条调用点（主路径 + 异常收尾）共用同一组。
        AcadRuntime.StartupRetryAttempts = 5;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(1);
    }

    public void Dispose()
    {
        AcadProbe.CreateComInstance = _origProbeCreate;
        AcadProbe.ProgIdTypeResolver = _origProbeResolver;
        VendorProgIdRegistry.RegistrationReader = _origRegReader;
        VendorGuard.ProcessNames = _origNames;
        VendorGuard.InstanceEnumerator = _origEnumerator;
        VendorGuard.ProcessAlive = _origAlive;
        VendorGuard.CurrentProcessId = _origCurrentPid;
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        AcadWindows.HwndReader = _origHwnd;
        AcadWindows.WindowProcessId = _origWindowPid;
        VendorGuard.ExitWait = _origExit;
        AcadProbe.SettleWait = _origSettle;
        LiveLaneGate.Authorized = _origLaneAuthorized;
        AcadRuntime.StartupRetryAttempts = _origAttempts;
        AcadRuntime.StartupRetryDelay = _origDelay;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    /// <summary>假 COM 应用（必须 public：dynamic 绑定从探针所在程序集发起）。</summary>
    public sealed class ScriptedQuitApp
    {
        public int QuitCalls { get; private set; }
        public bool Visible { get; set; }
        /// <summary>第 n 次 Quit 应抛的异常（null＝成功）。</summary>
        public Func<int, Exception?>? QuitFailure { get; set; }
        public Action? OnSuccessfulQuit { get; set; }

        public void Quit()
        {
            QuitCalls++;
            Exception? ex = QuitFailure?.Invoke(QuitCalls);
            if (ex != null) throw ex;
            OnSuccessfulQuit?.Invoke();
        }
    }

    private static COMException Busy() =>
        new("消息筛选器显示应用程序正在使用中。", unchecked((int)0x8001010A));

    /// <summary>装配一次探针求值：Quit 成功后枚举缝转空（模拟本方实例确实退出）。</summary>
    private ScriptedQuitApp Arrange(Func<int, Exception?> quitFailure)
    {
        var app = new ScriptedQuitApp { QuitFailure = quitFailure };
        bool quitDone = false;
        app.OnSuccessfulQuit = () => quitDone = true;
        VendorGuard.InstanceEnumerator = _ => quitDone
            ? Array.Empty<VendorProcessSnapshot>()
            : new[] { new VendorProcessSnapshot(OwnPid, Start, false, null) };
        AcadProbe.CreateComInstance = _ => app;   // 每个用例各自新建 lambda ⇒ 独立激活缝身份，不复用缓存槽
        return app;
    }

    [Fact]
    public void Quit_BusyRejectedTwice_RetriesUntilSuccess_AndProbeBecomesAvailable()
    {
        ScriptedQuitApp app = Arrange(n => n <= 2 ? Busy() : null);

        bool available = AcadProbe.Available;

        Assert.True(available);
        Assert.Equal(3, app.QuitCalls);   // 2 次忙拒绝 + 1 次成功
    }

    [Fact]
    public void Quit_NonBusyError_IsNotRetried_AndProbeReportsUnavailable()
    {
        ScriptedQuitApp app = Arrange(_ => new COMException("非忙错误（不得重试）", unchecked((int)0x80040155)));

        bool available = AcadProbe.Available;
        string reason = AcadProbe.SkipReason;

        Assert.False(available);
        // 非忙错误**立即上抛不吞诊断**：主路径 1 次 + 异常收尾 best-effort 1 次，绝不按忙重试放大。
        Assert.Equal(2, app.QuitCalls);
        Assert.Contains("激活后异常", reason);
        Assert.Contains("非忙错误", reason);
    }

    [Fact]
    public void Quit_BusyRejectedForever_RetriesAreBounded_AndProbeReportsUnavailable()
    {
        ScriptedQuitApp app = Arrange(_ => Busy());

        bool available = AcadProbe.Available;
        string reason = AcadProbe.SkipReason;

        Assert.False(available);
        // 两条调用点各耗尽一次有界重试（主路径 Quit + 异常收尾 Quit），不得无限重试。
        Assert.Equal(2 * AcadRuntime.StartupRetryAttempts, app.QuitCalls);
        Assert.Contains("激活后异常", reason);
    }

    // ---- 登记读回校验的**接线**（端到端）：不得只测纯函数参数 ----

    [Fact]
    public void RegistrationWriteFailed_StillEnumerated_ReasonDisclosesReadBackMiss()
    {
        // 登记目录不可写 ⇒ `Register` 静默降级为未落盘；Quit 成功后进程仍被枚举缝看到
        // ⇒ 收尾判定不得判可用，且必须如实披露「读回校验未命中」+「两个 kill 变量均不生效」。
        VendorInstanceRegistry.PathProvider = () => throw new InvalidOperationException("登记目录不可写（测试注入）");
        var app = new ScriptedQuitApp { QuitFailure = _ => null };
        VendorGuard.InstanceEnumerator = _ => new[] { new VendorProcessSnapshot(OwnPid, Start, false, null) };
        AcadProbe.CreateComInstance = _ => app;

        bool available = AcadProbe.Available;
        string reason = AcadProbe.SkipReason;

        Assert.False(available);
        Assert.Equal(1, app.QuitCalls);
        Assert.Contains("提前返回", reason);
        Assert.Contains("读回校验未命中", reason);
        Assert.Contains("均不生效", reason);
    }

    [Fact]
    public void RegistrationPersisted_StillEnumerated_ReasonDoesNotClaimReadBackMiss()
    {
        // 正向对照：登记**可写**（本类 ctor 的临时目录）时，同一形态**不得**出现「读回校验未命中」披露。
        var app = new ScriptedQuitApp { QuitFailure = _ => null };
        VendorGuard.InstanceEnumerator = _ => new[] { new VendorProcessSnapshot(OwnPid, Start, false, null) };
        AcadProbe.CreateComInstance = _ => app;

        bool available = AcadProbe.Available;
        string reason = AcadProbe.SkipReason;

        Assert.False(available);
        Assert.Equal(1, app.QuitCalls);
        Assert.Contains("提前返回", reason);
        Assert.DoesNotContain("读回校验未命中", reason);
        // 期货沉降排空：枚举恒见本方 PID ⇒ 沉降走到上界才放弃 ⇒ 文案必带「经有界沉降等待」与沉降上界。
        Assert.Contains("经有界沉降等待", reason);
        Assert.Contains($"（上界 {AcadProbe.SettleWait}）", reason);
    }

    // ---- 退出竞态（2027-01-01 真机实测）：HasExited 已翻真但进程表项残留 ~0.5s ----

    [Fact]
    public void ExitedButEnumerationLingers_WithinSettleWait_ProbeBecomesAvailable()
    {
        // 复现真机竞态：存活缝判已退出（ProcessAlive=false，本类 ctor 注入），
        // 但枚举缝在 Quit 之后仍被枚举到两次（~0.5s 窗口）→ 有界沉降等待内消失 ⇒ 必须判「已停止」。
        // **只统计 Quit 之后的枚举**：激活前的 AuditBefore/TryProve/Register 扫描不计入（否则断言无区分力）。
        var app = new ScriptedQuitApp();   // Quit 立即成功（不抛忙拒绝）
        bool quitDone = false;
        app.OnSuccessfulQuit = () => quitDone = true;
        int scansAfterQuit = 0;
        // Quit 后第 1 次（等待后首扫）与第 2 次（沉降首轮）仍见本方 PID，第 3 次起消失
        // ⇒ 沉降至少睡一次 250ms 后才能判「已停止」。
        VendorGuard.InstanceEnumerator = _ =>
        {
            if (!quitDone) return new[] { new VendorProcessSnapshot(OwnPid, Start, false, null) };
            return Interlocked.Increment(ref scansAfterQuit) <= 2
                ? new[] { new VendorProcessSnapshot(OwnPid, Start, false, null) }
                : Array.Empty<VendorProcessSnapshot>();
        };
        AcadProbe.CreateComInstance = _ => app;

        bool available = AcadProbe.Available;

        Assert.True(available);
        Assert.Equal(1, app.QuitCalls);
        Assert.True(scansAfterQuit >= 3, $"沉降须轮询直到枚举消失，Quit 后实测扫描次数 {scansAfterQuit}");
    }

    // ---- 异常收尾路径（N-j）：已确认退出后先让枚举沉降，再记跑后审计 ----

    [Fact]
    public void ExceptionPath_ConfirmedCleanup_SettlesEnumerationBeforeAuditAfter()
    {
        // 非忙错误 ⇒ 异常收尾路径；ProcessAlive=false ⇒ confirmedCleanup=true。
        // Quit 之后枚举仍残留一次（模拟 ~0.5s 窗口）⇒ 沉降后跑后审计不应再见到 acad。
        bool quitTried = false;
        var app = new ScriptedQuitApp
        {
            QuitFailure = _ =>
            {
                quitTried = true;
                return new COMException("非忙错误（不得重试）", unchecked((int)0x80040155));
            },
        };
        int scansAfterQuit = 0;
        VendorGuard.InstanceEnumerator = _ =>
        {
            if (!quitTried) return new[] { new VendorProcessSnapshot(OwnPid, Start, false, null) };
            return Interlocked.Increment(ref scansAfterQuit) <= 1
                ? new[] { new VendorProcessSnapshot(OwnPid, Start, false, null) }
                : Array.Empty<VendorProcessSnapshot>();
        };
        AcadProbe.CreateComInstance = _ => app;

        bool available = AcadProbe.Available;
        string reason = AcadProbe.SkipReason;

        Assert.False(available);
        Assert.Contains("激活后异常", reason);
        Assert.Contains("已确认本方实例退出", reason);
        Assert.NotNull(AcadProbe.AuditAfter);
        Assert.Equal(0, AcadProbe.AuditAfter!.TotalCount);
        Assert.True(scansAfterQuit >= 3, $"异常路径须先沉降再记审计，Quit 后实测枚举次数 {scansAfterQuit}");
    }
}
