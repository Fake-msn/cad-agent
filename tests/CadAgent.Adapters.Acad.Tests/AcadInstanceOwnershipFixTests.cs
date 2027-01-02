using System.Runtime.InteropServices;
using CadAgent.Adapters.Acad;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// T9 复审修复轮（2027-01-01）：I-1（附着-退出竞态）/ M①（快照失败不得登记）/ M②（第 4 类注册表事实不可判定）/
/// M④（收尾按本方 PID 判定，不得把外人 PID 误报成本方）的红→绿用例。
/// <para>
/// 全程**零 COM、零真机**：ProgIdResolver / CreateComInstance / ProgIdValidator / 注册表读取缝 /
/// 进程枚举缝 / 存活缝 / 登记目录缝 / HWND→PID 缝全部注入；
/// **不启动、不附着、不关闭、不杀死任何 CAD 进程**。
/// </para>
/// </summary>
public class AcadInstanceOwnershipFixTests : IDisposable
{
    private readonly Func<string, Type?> _origResolver = AcadRuntime.ProgIdResolver;
    private readonly Func<Type, object?> _origCreate = AcadRuntime.CreateComInstance;
    private readonly Func<string, ProgIdValidation> _origValidator = AcadRuntime.ProgIdValidator;
    private readonly Func<string, ProgIdRegistration> _origRegReader = VendorProgIdRegistry.RegistrationReader;
    private readonly Func<string[]> _origNames = VendorGuard.ProcessNames;
    private readonly Func<string, VendorProcessSnapshot[]> _origEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly TimeSpan _origExit = VendorGuard.ExitWait;
    private readonly Func<object?, int> _origHwnd = AcadWindows.HwndReader;
    private readonly Func<IntPtr, int> _origWindowPid = AcadWindows.WindowProcessId;
    private readonly string _registryDir;

    public AcadInstanceOwnershipFixTests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t9-fix-acad-{Guid.NewGuid():N}");
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        AcadRuntime.ProgIdValidator = AcadProgIdSeam.Ok;
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, true, "{0D327DA6-B4DF-4842-B833-2CFF84F0948F}",
                @"C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation", null);
        // T10（免确认结束判定）：必须读**真实登记文件**——解耦的内存 reader 会让「本方刚写下的记录」
        // 不可见，等于让正向路径（免确认结束）永远不可达。断言一字未改。
        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        VendorGuard.ProcessAlive = _ => false;
        VendorGuard.ExitWait = TimeSpan.FromMilliseconds(120);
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
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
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

    // T9 复审第二轮 I-1：归属证明要求候选实例 StartTimeUtc **≥ 激活前快照取样时刻**
    // （进程创建必晚于快照）。固定的历史时刻不再满足该口径——夹具改为「枚举时刻的现在」
    // （枚举发生在激活之后，故必然晚于快照）。**断言一字未改**。
    private static VendorProcessSnapshot Snap(int pid) => new(pid, DateTime.UtcNow, false, null);

    /// <summary>守卫快路径放行（第 1 次进程名查询为空），其后进程名查询返回 acad。</summary>
    private static Func<string[]> GuardPassesThenAcad()
    {
        int calls = 0;
        return () => (++calls == 1) ? Array.Empty<string>() : new[] { "acad" };
    }

    // ================= I-1：COM 返回既有（他方）实例 → 绝不 Quit、绝不登记 =================

    [Fact]
    public void I1_ComReturnedPreExistingInstance_RefusesQuitAndRegistersNothing()
    {
        // 守卫与 CreateComInstance 之间的窗口内出现他方 acad（PID 9999），COM 返回了那个既有实例。
        // 手上实例 PID=9999 ∈ 激活前快照 → 不得登记为 Own，Dispose 也不得 Quit 它。
        var app = new QuitRecordingApp();
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => app;
        VendorGuard.ProcessNames = GuardPassesThenAcad();
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(9999) };
        AcadWindows.HwndReader = _ => 1234;
        AcadWindows.WindowProcessId = _ => 9999;

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);   // 绝不退出他方实例
        Assert.Empty(VendorInstanceRegistry.Read("acad"));
        Assert.False(rt.OwnInstanceStopped);   // 不得声称已停止
    }

    [Fact]
    public void I1_OwnInstance_QuitsAndReportsStopped()
    {
        // 正向对照：激活前窗口干净、激活后出现本方实例 → 手上实例 PID ∉ 激活前快照 → 登记、Quit、如实报已停止。
        var app = new QuitRecordingApp();
        bool activated = false;
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => { activated = true; return app; };
        VendorGuard.ProcessNames = () => activated ? new[] { "acad" } : Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { Snap(4242) }
            : Array.Empty<VendorProcessSnapshot>();
        AcadWindows.HwndReader = _ => 1234;
        AcadWindows.WindowProcessId = _ => 4242;
        VendorGuard.ProcessAlive = _ => false;   // 本方 PID 已退出

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        Assert.Single(VendorInstanceRegistry.Read("acad"));
        rt.Dispose();

        Assert.Equal(1, app.QuitCalls);
        Assert.True(rt.OwnInstanceStopped);
        Assert.Empty(VendorInstanceRegistry.Read("acad"));
    }

    // ================= M①：激活前快照失败 → 不得登记任何 PID =================

    [Fact]
    public void M1_SnapshotFails_RegistersNothingAndRefusesQuit()
    {
        // 快照抛异常 → 旧实现退化成空集，会把当前所有 acad PID 登记成 Own（可被清除）。
        // 必须改为「快照失败即跳过登记」，且 Quit 无归属证明一律拒绝。
        var app = new QuitRecordingApp();
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => app;
        int names = 0;
        VendorGuard.ProcessNames = () =>
        {
            names++;
            if (names == 1) return Array.Empty<string>();          // 守卫快路径放行
            if (names == 2) throw new InvalidOperationException("快照失败");   // 激活前快照失败
            return new[] { "acad" };
        };
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(4242) };
        AcadWindows.HwndReader = _ => 1234;
        AcadWindows.WindowProcessId = _ => 4242;

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.Empty(VendorInstanceRegistry.Read("acad"));   // 一个 PID 都不许登记
        Assert.Equal(0, app.QuitCalls);
        Assert.False(rt.OwnInstanceStopped);
    }

    // ================= M④：收尾按本方 PID 判定，不得把外人 PID 误报成本方 =================

    [Fact]
    public void M4_Dispose_ForeignAcadStillRunning_DoesNotAttributeToOwn()
    {
        // 本方 PID 已退出，但本机仍有他方 acad 进程 → 不得把外人 PID 误报成「本方实例未能停止」。
        var app = new QuitRecordingApp();
        bool activated = false;
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => { activated = true; return app; };
        VendorGuard.ProcessNames = () => activated ? new[] { "acad" } : Array.Empty<string>();   // 他方 acad 一直在
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { Snap(4242) }
            : Array.Empty<VendorProcessSnapshot>();
        AcadWindows.HwndReader = _ => 1234;
        AcadWindows.WindowProcessId = _ => 4242;
        VendorGuard.ProcessAlive = pid => pid != 4242;   // 本方 4242 已退出；其它 PID 视为仍在

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.Equal(1, app.QuitCalls);
        Assert.True(rt.OwnInstanceStopped);
        Assert.Empty(VendorInstanceRegistry.Read("acad"));
    }

    // ================= M②：注册表事实不可判定 → 不得断言「注册正常、有 LocalServer32」 =================

    [Fact]
    public void M2_ActivationFailure_RegistryUnreadable_ReportsUndeterminable()
    {
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, false, null, null, "UnauthorizedAccessException: 拒绝访问注册表");
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => throw new COMException("许可验证失败", unchecked((int)0x80040201));

        using var rt = new AcadRuntime();
        var ex = Assert.Throws<CadRuntimeException>(() => rt.Open("fake.dwg"));

        Assert.Contains("注册表事实不可判定", ex.Message);
        Assert.DoesNotContain("注册正常", ex.Message);
        Assert.DoesNotContain("孤儿注册", ex.Message);
        Assert.DoesNotContain("已有实例拒绝接收呼叫", ex.Message);
    }

    [Fact]
    public void M2_ActivationFailure_ProgIdNotRegistered_ReportsUndeterminable()
    {
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, false, null, null, null);
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => throw new COMException("没有注册类", unchecked((int)0x80040154));

        using var rt = new AcadRuntime();
        var ex = Assert.Throws<CadRuntimeException>(() => rt.Open("fake.dwg"));

        Assert.Contains("注册表事实不可判定", ex.Message);
        Assert.DoesNotContain("注册正常", ex.Message);
    }

    [Fact]
    public void M2_ActivationFailure_RegistryOk_StillReportsGenericOther()
    {
        // 对照：注册事实可判定且正常 → 仍走「其它原因」类（不得被第 4 类吞掉）。
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => throw new COMException("许可验证失败", unchecked((int)0x80040201));

        using var rt = new AcadRuntime();
        var ex = Assert.Throws<CadRuntimeException>(() => rt.Open("fake.dwg"));

        Assert.Contains("其它原因", ex.Message);
        Assert.DoesNotContain("注册表事实不可判定", ex.Message);
    }
}
