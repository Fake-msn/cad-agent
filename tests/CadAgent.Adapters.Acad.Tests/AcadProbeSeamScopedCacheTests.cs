using System.Reflection;
using CadAgent.Adapters.Acad;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// T9 门禁修复（2027-01-01，收口后**全量门禁**暴露的顺序依赖）：探针结论缓存按
/// 「产出该结论时的**激活缝身份**」分槽。
/// <para>
/// 缺陷形状（控制器已核）：<c>AcadProbe</c> 的 <c>_probe</c> 原是**进程级单槽 Lazy**——任何真机类
/// 求值过一次之后，**未 opt-in** 的类读 <see cref="AcadProbe.Available"/> 会直接拿到上一轮真实求值的
/// 缓存结论（Ok=true ⇒ <c>Skip.IfNot</c> 静默通过；Ok=false ⇒ 静默 Skip）。「未显式 opt-in ⇒ 读
/// <c>Available</c> 必 fail-loud」这条结构性保证因此在全量顺序下**不成立**。
/// </para>
/// <para>
/// 本类**全程零 COM、零真机、零进程启动**：ProgID 解析缝 / 注册表读取缝 / 进程枚举缝 / 存活缝 /
/// 当前 PID 缝 / 登记目录缝 / HWND→PID 缝 / 探针激活缝全部注入；探针走「PID 不可判定 → 拒绝 Quit」
/// 分支，**不启动、不附着、不关闭、不杀死任何 CAD 进程**（并由 <c>QuitCalls == 0</c> 钉住）。
/// </para>
/// </summary>
public class AcadProbeSeamScopedCacheTests : IDisposable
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
    private readonly Func<bool> _origLaneAuthorized = LiveLaneGate.Authorized;
    private readonly string _registryDir;

    public AcadProbeSeamScopedCacheTests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t9gf-acad-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_registryDir);
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        // 注册表事实注入（不读本机注册表 → 探针必然走到激活缝，用例不依赖本机是否装了 AutoCAD）。
        VendorProgIdRegistry.RegistrationReader = progId => new ProgIdRegistration(
            progId, true, "{0D327DA6-B4DF-4842-B833-2CFF84F0948F}",
            @"C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation", null);
        AcadProbe.ProgIdTypeResolver = _ => typeof(object);
        // 归属守卫快路径（只读，不启动任何进程）；实例枚举恒空 → 探针不碰真实进程表。
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => Array.Empty<VendorProcessSnapshot>();
        VendorGuard.ProcessAlive = _ => false;
        VendorGuard.CurrentProcessId = () => 4242;
        // HWND 读取失败 ⇒ PID 不可判定 ⇒ 探针**拒绝 Quit**（绝不退出任何实例）。
        AcadWindows.HwndReader = _ => 0;
        AcadWindows.WindowProcessId = _ => 0;
        VendorGuard.ExitWait = TimeSpan.FromMilliseconds(50);
        // T10：本类测的是**探针本身**（分槽缓存 / fail-loud 透出），必须先把真机通道授权闸打开，
        // 否则探针在授权闸处即返回「未取证」、根本走不到激活缝与分槽缓存（那是另一组用例的职责）。
        // 其余缝全部注入/为 fail-loud ⇒ **绝不启动、不附着、不关闭、不杀死任何 CAD 进程**。
        LiveLaneGate.Authorized = () => true;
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
        LiveLaneGate.Authorized = _origLaneAuthorized;
        // **故意不调用** AcadProbe.ResetProbeForTests()：它会连带清掉**真机缝**那一槽的结论，
        // 使其后的真机类再求值一次（=全量门禁多拉起一次 AutoCAD）。本类留下的槽位全部按
        // **本进程内唯一**的假缝身份分槽，任何其它类都读不到，无需清理。
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    /// <summary>假 COM 应用（必须 public：dynamic 绑定从探针所在程序集发起）。</summary>
    public sealed class FakeProbeApp
    {
        public int QuitCalls { get; private set; }
        public bool Visible { get; set; }
        public void Quit() => QuitCalls++;
    }

    /// <summary>承载「同一实例方法被转成两个不同委托实例」的缝持有者（必须 public：供反射建委托）。</summary>
    public sealed class SeamHolder
    {
        public int Calls;
        public object? Create(Type t) { Calls++; return new FakeProbeApp(); }
    }

    [Fact]
    public void CachedConclusion_UnderFakeSeam_IsNeverReturnedAfterSeamRestoredToFailLoud()
    {
        // 反向（结构性保证）：**已存在缓存结论**（由注入的假缝产出，零 COM、零进程）之后，
        // 把缝还原为装配级 fail-loud 桩 ⇒ 读 Available **必须抛 InvalidOperationException**，
        // **绝不得**把上一槽位的结论继续返回（旧单槽实现正是这样静默通过的）。
        int seamCalls = 0;
        var app = new FakeProbeApp();
        Func<Type, object?> fakeSeam = _ => { seamCalls++; return app; };
        AcadProbe.CreateComInstance = fakeSeam;

        int before = AcadProbe.Evaluations;
        bool available = AcadProbe.Available;   // 第一次求值（假缝）
        string reason = AcadProbe.SkipReason;   // 同槽位复用，不得二次求值
        Assert.Equal(before + 1, AcadProbe.Evaluations);
        Assert.Equal(1, seamCalls);
        Assert.False(available);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Equal(0, app.QuitCalls);   // 拒绝 Quit 分支：绝不退出任何实例

        // 缝还原为 fail-loud（真机类 Dispose 同款），且身份断言先成立（守卫被摘掉即红、后续不执行）。
        TestComActivationGuard.RestoreProbeFailLoudDefault();
        Assert.NotEqual(
            TestComActivationGuard.RealProbeActivationDelegate().Method,
            AcadProbe.CreateComInstance.Method);

        var ex = Assert.Throws<InvalidOperationException>(() => { _ = AcadProbe.Available; });
        Assert.Contains("结构性守卫", ex.Message);
        Assert.Contains("AcadProbe", ex.Message);

        // 还原后假缝**不得**被再次调用（结论没有跨身份泄漏回旧缝）。
        Assert.Equal(1, seamCalls);
    }

    [Fact]
    public void SameSeam_RepeatedReads_DoNotReEvaluate()
    {
        // 正向（硬约束）：缝未变时重复读**不得**重新求值——否则全量门禁会多次拉起 AutoCAD。
        int seamCalls = 0;
        var app = new FakeProbeApp();
        Func<Type, object?> fakeSeam = _ => { seamCalls++; return app; };
        AcadProbe.CreateComInstance = fakeSeam;

        int before = AcadProbe.Evaluations;
        bool first = AcadProbe.Available;
        bool second = AcadProbe.Available;
        string reason = AcadProbe.SkipReason;

        Assert.Equal(before + 1, AcadProbe.Evaluations);
        Assert.Equal(1, seamCalls);
        Assert.Equal(first, second);
        Assert.False(string.IsNullOrWhiteSpace(reason));
        Assert.Equal(0, app.QuitCalls);
    }

    [Fact]
    public void ReOptIn_WithNewDelegateInstanceOfSameSeam_DoesNotReEvaluate()
    {
        // 正向（硬约束的**全量门禁形态**）：每个真机类都在构造函数里重新执行
        // `AcadProbe.CreateComInstance = AcadProbe.DefaultCreateComInstance`——方法组转换**每次都新建
        // 委托实例**。若身份判定只看 ReferenceEquals，第二个真机类会被判成新身份 ⇒ 每个真机类各
        // 求值一次 ⇒ **多次拉起 AutoCAD**。本用例钉住「同一 Method + 同一 Target = 同一身份 ⇒ 不重新求值」。
        var holder = new SeamHolder();
        MethodInfo create = typeof(SeamHolder).GetMethod(nameof(SeamHolder.Create))!;
        var s1 = (Func<Type, object?>)Delegate.CreateDelegate(typeof(Func<Type, object?>), holder, create);
        var s2 = (Func<Type, object?>)Delegate.CreateDelegate(typeof(Func<Type, object?>), holder, create);
        Assert.False(ReferenceEquals(s1, s2));   // 两个**不同**的委托实例……
        Assert.True(s1.Equals(s2));               // ……但同一 Method + 同一 Target = 同一激活缝身份

        int before = AcadProbe.Evaluations;
        AcadProbe.CreateComInstance = s1;
        _ = AcadProbe.Available;
        int afterFirst = AcadProbe.Evaluations;
        Assert.Equal(before + 1, afterFirst);
        Assert.Equal(1, holder.Calls);

        AcadProbe.CreateComInstance = s2;   // 「第二个真机类重新 opt-in」的形态
        _ = AcadProbe.Available;
        _ = AcadProbe.SkipReason;

        Assert.Equal(afterFirst, AcadProbe.Evaluations);   // 不得重新求值
        Assert.Equal(1, holder.Calls);                     // 缝只被调用过一次
    }

    // ---- 2027-01-02 立项：槽键须含授权态与环境事实（防早退结论跨上下文复用） ----

    [Fact]
    public void SameSeam_ProgIdResolverChanged_EvaluatesFreshInsteadOfReusingEarlyReturn()
    {
        Func<Type, object?> seam = _ => throw new InvalidOperationException("【结构性守卫】本用例不得真的激活");
        AcadProbe.CreateComInstance = seam;
        int before = AcadProbe.Evaluations;

        AcadProbe.ProgIdTypeResolver = _ => null;
        Assert.False(AcadProbe.Available);
        Assert.Contains("无 AutoCAD ProgID 注册", AcadProbe.SkipReason, StringComparison.Ordinal);

        AcadProbe.ProgIdTypeResolver = _ => typeof(object);
        var ex = Assert.Throws<InvalidOperationException>(() => { _ = AcadProbe.Available; });
        Assert.Contains("结构性守卫", ex.Message);
        Assert.Equal(before + 2, AcadProbe.Evaluations);
    }

    [Fact]
    public void SameSeam_AuthorizationFlipped_EvaluatesFreshInsteadOfReusingUnauthorizedConclusion()
    {
        Func<Type, object?> seam = _ => throw new InvalidOperationException("【结构性守卫】本用例不得真的激活");
        AcadProbe.CreateComInstance = seam;
        LiveLaneGate.Authorized = () => false;
        int before = AcadProbe.Evaluations;

        Assert.False(AcadProbe.Available);
        Assert.Contains("未取证", AcadProbe.SkipReason, StringComparison.Ordinal);

        LiveLaneGate.Authorized = () => true;
        var ex = Assert.Throws<InvalidOperationException>(() => { _ = AcadProbe.Available; });
        Assert.Contains("结构性守卫", ex.Message);
        Assert.Equal(before + 2, AcadProbe.Evaluations);
    }

    [Fact]
    public void SameSeam_ProcessGuardSeamsChanged_EvaluatesFreshInsteadOfReusingCachedException()
    {
        Func<Type, object?> seam = _ => throw new InvalidOperationException("【结构性守卫】本用例不得真的激活");
        AcadProbe.CreateComInstance = seam;
        int before = AcadProbe.Evaluations;

        Assert.Throws<InvalidOperationException>(() => { _ = AcadProbe.Available; });

        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            new VendorProcessSnapshot(8888, new DateTime(2027, 1, 2, 0, 0, 0, DateTimeKind.Utc), true, "user.dwg - AutoCAD 2017"),
        };
        Assert.False(AcadProbe.Available);
        Assert.Contains("用户 AutoCAD 会话在场", AcadProbe.SkipReason, StringComparison.Ordinal);
        Assert.Equal(before + 2, AcadProbe.Evaluations);
    }

    [Fact]
    public void SameSeam_RegistrationReaderChanged_EvaluatesFreshInsteadOfReusingValidationEarlyReturn()
    {
        Func<Type, object?> seam = _ => throw new InvalidOperationException("【结构性守卫】本用例不得真的激活");
        AcadProbe.CreateComInstance = seam;
        AcadProbe.ProgIdTypeResolver = _ => typeof(object);
        int before = AcadProbe.Evaluations;

        VendorProgIdRegistry.RegistrationReader = progId => new ProgIdRegistration(
            progId, true, "{0D327DA6-B4DF-4842-B833-2CFF84F0948F}",
            @"C:\Program Files\Autodesk\AutoCAD 2014\acad.exe /Automation", null);
        Assert.False(AcadProbe.Available);
        Assert.Contains("钉版本校验失败", AcadProbe.SkipReason, StringComparison.Ordinal);

        VendorProgIdRegistry.RegistrationReader = progId => new ProgIdRegistration(
            progId, true, "{0D327DA6-B4DF-4842-B833-2CFF84F0948F}",
            @"C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation", null);
        var ex = Assert.Throws<InvalidOperationException>(() => { _ = AcadProbe.Available; });
        Assert.Contains("结构性守卫", ex.Message);
        Assert.Equal(before + 2, AcadProbe.Evaluations);
    }
}
