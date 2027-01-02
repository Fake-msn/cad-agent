using System.Runtime.InteropServices;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// T9：ProgID 钉版本校验缝的测试用「通过」结论（**不读本机注册表**，保持确定性）。
/// </summary>
internal static class AcadProgIdSeam
{
    public static ProgIdValidation Ok(string progId) => new(
        true, progId, "{0D327DA6-B4DF-4842-B833-2CFF84F0948F}",
        @"C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation", "ok", "测试注入：钉版本校验通过");
}

/// <summary>
/// T9：ProgID 钉版本 + 启动前只读校验 + 三类激活失败文案 + 本方实例启动登记/收尾如实的单元测试。
/// <para>全程**零 COM、零真机**：ProgIdResolver / CreateComInstance / ProgIdValidator /
/// 注册表读取缝 / 进程枚举缝 / 登记目录缝全部注入；**不启动、不附着、不关闭、不杀死任何 CAD 进程**。</para>
/// </summary>
public class AcadProgIdPinTests : IDisposable
{
    private readonly Func<string, Type?> _origResolver = AcadRuntime.ProgIdResolver;
    private readonly Func<Type, object?> _origCreate = AcadRuntime.CreateComInstance;
    private readonly Func<string, ProgIdValidation> _origValidator = AcadRuntime.ProgIdValidator;
    private readonly Func<string, ProgIdRegistration> _origRegReader = VendorProgIdRegistry.RegistrationReader;
    private readonly Func<string[]> _origNames = VendorGuard.ProcessNames;
    private readonly Func<string, VendorProcessSnapshot[]> _origEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly TimeSpan _origExit = VendorGuard.ExitWait;
    // T9 复审 I-1/M④：手上实例 PID 读取缝 + 本方 PID 存活缝（登记与 Quit 归属守卫、按 PID 的收尾等待）。
    private readonly Func<object?, int> _origHwnd = AcadWindows.HwndReader;
    private readonly Func<IntPtr, int> _origWindowPid = AcadWindows.WindowProcessId;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly string _registryDir;

    public AcadProgIdPinTests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t9-acad-{Guid.NewGuid():N}");
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => Array.Empty<VendorProcessSnapshot>();
        VendorInstanceOwnershipClassifier.RecordsReader = _ => Array.Empty<VendorLaunchRecord>();
        AcadRuntime.ProgIdValidator = AcadProgIdSeam.Ok;
        // 默认：手上实例 PID 不可判定（0）→ 不登记、拒绝 Quit——各用例按需显式注入可判定的 PID。
        AcadWindows.HwndReader = _ => 0;
        AcadWindows.WindowProcessId = _ => 0;
        VendorGuard.ProcessAlive = _ => false;
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, true, "{0D327DA6-B4DF-4842-B833-2CFF84F0948F}",
                @"C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation", null);
    }

    public void Dispose()
    {
        AcadRuntime.ProgIdResolver = _origResolver;
        AcadRuntime.CreateComInstance = _origCreate;
        AcadRuntime.ProgIdValidator = _origValidator;
        VendorProgIdRegistry.RegistrationReader = _origRegReader;
        VendorGuard.ProcessNames = _origNames;
        VendorGuard.InstanceEnumerator = _origEnumerator;
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        VendorGuard.ExitWait = _origExit;
        AcadWindows.HwndReader = _origHwnd;
        AcadWindows.WindowProcessId = _origWindowPid;
        VendorGuard.ProcessAlive = _origAlive;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    // ---- 假 COM 对象（必须 public：dynamic 绑定从适配器程序集发起，internal 成员不可达） ----

    public sealed class FakeDoc
    {
        public void Close(bool save) { }
    }

    public sealed class FakeDocuments
    {
        public FakeDoc Open(string path) => new();
    }

    public sealed class FakeApp
    {
        public bool Visible { get; set; }
        public FakeDocuments Documents => new();
        public void Quit() { }
    }

    // T9 复审第二轮 I-1：归属证明要求候选实例 StartTimeUtc **≥ 激活前快照取样时刻**；
    // 固定的历史时刻不再满足该口径——夹具改为「枚举时刻的现在」。**断言一字未改**。
    private static DateTime Start => DateTime.UtcNow;

    // ---- 钉版本事实 ----

    [Fact]
    public void AcadProfile_ProgIdIsPinnedToVersion21()
    {
        Assert.Equal("AutoCAD.Application.21", VendorProfiles.Acad.ProgId);
    }

    // ---- 校验通过：正常激活，且按钉版本 ProgID 解析 ----

    [Fact]
    public void EnsureApp_ValidationPasses_ActivatesWithPinnedProgId()
    {
        var asked = new List<string>();
        var validated = new List<string>();
        AcadRuntime.ProgIdResolver = progId => { asked.Add(progId); return typeof(object); };
        AcadRuntime.ProgIdValidator = progId => { validated.Add(progId); return AcadProgIdSeam.Ok(progId); };
        AcadRuntime.CreateComInstance = _ => new FakeApp();

        using var rt = new AcadRuntime();
        rt.Open("fake.dwg");

        Assert.Equal(new[] { "AutoCAD.Application.21" }, asked);
        Assert.Equal(new[] { "AutoCAD.Application.21" }, validated);
    }

    // ---- 校验失败：准确报错，且**不得**激活 ----

    [Fact]
    public void EnsureApp_ValidationFails_ThrowsAccurateErrorAndNeverActivates()
    {
        bool activated = false;
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.ProgIdValidator = progId => new ProgIdValidation(
            false, progId, "{363E5B47-885D-44C3-89EB-A2AB2129B57E}", null, "orphan-registration",
            $"ProgID {progId} 为孤儿注册：CLSID {{363E5B47-885D-44C3-89EB-A2AB2129B57E}} 存在但无 LocalServer32（COM 服务器路径缺失），激活必然失败。");
        AcadRuntime.CreateComInstance = _ => { activated = true; return new FakeApp(); };

        using var rt = new AcadRuntime();
        var ex = Assert.Throws<CadRuntimeException>(() => rt.Open("fake.dwg"));

        Assert.False(activated, "钉版本校验不过时不得激活 COM");
        Assert.Contains("orphan-registration", ex.Message);
        Assert.Contains("孤儿注册", ex.Message);
        Assert.Contains("LocalServer32", ex.Message);
    }

    // ---- 钉版本未注册 → 兜底无版本 ProgID（同样过校验） ----

    [Fact]
    public void EnsureApp_PinnedProgIdMissing_FallsBackToUnversionedAndStillValidates()
    {
        var asked = new List<string>();
        var validated = new List<string>();
        AcadRuntime.ProgIdResolver = progId =>
        {
            asked.Add(progId);
            return progId == "AutoCAD.Application" ? typeof(object) : null;
        };
        AcadRuntime.ProgIdValidator = progId => { validated.Add(progId); return AcadProgIdSeam.Ok(progId); };
        AcadRuntime.CreateComInstance = _ => new FakeApp();

        using var rt = new AcadRuntime();
        rt.Open("fake.dwg");

        Assert.Equal(new[] { "AutoCAD.Application.21", "AutoCAD.Application" }, asked);
        Assert.Equal(new[] { "AutoCAD.Application" }, validated);
    }

    // ---- 三类激活失败文案可区分 ----

    [Fact]
    public void ActivationFailure_CallRejected_ReportsExistingInstanceNotOrphan()
    {
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => throw new COMException(
            "被呼叫方拒绝接收呼叫。", unchecked((int)0x80010001));
        // 2027-01-01：激活忙拒绝现做有界重试；本用例收小重试参数保持毫秒级（断言一字未改）。
        int oldAttempts = AcadRuntime.StartupRetryAttempts;
        TimeSpan oldDelay = AcadRuntime.StartupRetryDelay;
        AcadRuntime.StartupRetryAttempts = 2;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(1);
        try
        {
            using var rt = new AcadRuntime();
            var ex = Assert.Throws<CadRuntimeException>(() => rt.Open("fake.dwg"));

            Assert.Contains("已有实例拒绝接收呼叫", ex.Message);
            Assert.Contains("0x80010001", ex.Message);
            Assert.DoesNotContain("孤儿注册", ex.Message);
        }
        finally
        {
            AcadRuntime.StartupRetryAttempts = oldAttempts;
            AcadRuntime.StartupRetryDelay = oldDelay;
        }
    }

    [Fact]
    public void ActivationFailure_OrphanRegistration_ReportsOrphan()
    {
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, true, "{363E5B47-885D-44C3-89EB-A2AB2129B57E}", null, null);
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => throw new COMException("没有注册类", unchecked((int)0x80040154));

        using var rt = new AcadRuntime();
        var ex = Assert.Throws<CadRuntimeException>(() => rt.Open("fake.dwg"));

        Assert.Contains("孤儿注册", ex.Message);
        Assert.Contains("{363E5B47-885D-44C3-89EB-A2AB2129B57E}", ex.Message);
        Assert.DoesNotContain("已有实例拒绝接收呼叫", ex.Message);
    }

    [Fact]
    public void ActivationFailure_Other_ReportsGenericNotOrphanNotCallRejected()
    {
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => throw new COMException("许可验证失败", unchecked((int)0x80040201));

        using var rt = new AcadRuntime();
        var ex = Assert.Throws<CadRuntimeException>(() => rt.Open("fake.dwg"));

        Assert.Contains("其它原因", ex.Message);
        Assert.Contains("许可验证失败", ex.Message);
        Assert.DoesNotContain("孤儿注册", ex.Message);
        Assert.DoesNotContain("已有实例拒绝接收呼叫", ex.Message);
    }

    // ---- 本方实例启动登记：接线 + 收尾如实 ----

    [Fact]
    public void EnsureApp_RegistersOwnInstance_AndFailedStopKeepsRegistration()
    {
        bool activated = false;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { new VendorProcessSnapshot(4242, Start, false, null) }
            : Array.Empty<VendorProcessSnapshot>();
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => { activated = true; return new FakeApp(); };
        VendorGuard.ExitWait = TimeSpan.FromMilliseconds(120);
        // T9 复审 I-1/M④：手上实例 PID=4242（本次激活产生）+ 本方 PID 始终存活 → 收尾如实「未能停止」。
        AcadWindows.HwndReader = _ => 1234;
        AcadWindows.WindowProcessId = _ => 4242;
        VendorGuard.ProcessAlive = _ => true;

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");

        var records = VendorInstanceRegistry.Read("acad");
        var record = Assert.Single(records);
        Assert.Equal(4242, record.Pid);
        Assert.Equal("acad-com", record.Purpose);

        rt.Dispose();

        // 本方 PID 仍在 → 收尾必须如实反映「未能停止」，且登记保留供下次按 Own 处置。
        Assert.False(rt.OwnInstanceStopped);
        Assert.Single(VendorInstanceRegistry.Read("acad"));
    }

    [Fact]
    public void EnsureApp_RegistersOwnInstance_AndConfirmedStopRemovesRegistration()
    {
        bool activated = false;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { new VendorProcessSnapshot(4242, Start, false, null) }
            : Array.Empty<VendorProcessSnapshot>();
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => { activated = true; return new FakeApp(); };
        // T9 复审 I-1/M④：手上实例 PID=4242（本次激活产生）+ 收尾时本方 PID 已退出。
        AcadWindows.HwndReader = _ => 1234;
        AcadWindows.WindowProcessId = _ => 4242;
        VendorGuard.ProcessAlive = _ => false;
        // T10（免确认结束判定）：必须读**真实登记文件**——类级解耦 reader 会让本方刚写下的记录不可见。
        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;

        var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        Assert.Single(VendorInstanceRegistry.Read("acad"));

        // 收尾时本方 PID 已退出 → WaitForPidsExit 返回 true → 登记移除。
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        rt.Dispose();

        Assert.True(rt.OwnInstanceStopped);
        Assert.Empty(VendorInstanceRegistry.Read("acad"));
    }

    [Fact]
    public void Dispose_WithoutLaunch_ReportsStopped()
    {
        var rt = new AcadRuntime();
        rt.Dispose();
        Assert.True(rt.OwnInstanceStopped);
    }

    // ---- 2027-01-01 授权门禁回归：激活忙拒绝（0x80010001）有界重试 + 失败孤儿登记 ----

    [Fact]
    public void Activation_BusyRejectedTwice_RetriesUntilSuccess()
    {
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        int calls = 0;
        AcadRuntime.CreateComInstance = _ =>
        {
            calls++;
            if (calls <= 2) throw new COMException("被呼叫方拒绝接收呼叫。", unchecked((int)0x80010001));
            return new FakeApp();
        };
        int oldAttempts = AcadRuntime.StartupRetryAttempts;
        TimeSpan oldDelay = AcadRuntime.StartupRetryDelay;
        AcadRuntime.StartupRetryAttempts = 5;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(1);
        try
        {
            using var rt = new AcadRuntime();
            rt.Open("fake.dwg");
            Assert.Equal(3, calls);
        }
        finally
        {
            AcadRuntime.StartupRetryAttempts = oldAttempts;
            AcadRuntime.StartupRetryDelay = oldDelay;
        }
    }

    [Fact]
    public void Activation_BusyForever_RegistersOrphanAsUnproven()
    {
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => throw new COMException(
            "被呼叫方拒绝接收呼叫。", unchecked((int)0x80010001));
        // 激活失败后枚举缝看到「∉ 激活前快照、无可见窗口」的新 PID（模拟被本次激活拉起的孤儿）。
        VendorGuard.InstanceEnumerator = _ => new[] { new VendorProcessSnapshot(7777, DateTime.UtcNow, false, null) };
        int oldAttempts = AcadRuntime.StartupRetryAttempts;
        TimeSpan oldDelay = AcadRuntime.StartupRetryDelay;
        AcadRuntime.StartupRetryAttempts = 2;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(1);
        try
        {
            using var rt = new AcadRuntime();
            var ex = Assert.Throws<CadRuntimeException>(() => rt.Open("fake.dwg"));
            Assert.Contains("7777", ex.Message);
            VendorLaunchRecord rec = Assert.Single(VendorInstanceRegistry.Read("acad"));
            Assert.Equal(7777, rec.Pid);
            Assert.True(rec.Unproven);
        }
        finally
        {
            AcadRuntime.StartupRetryAttempts = oldAttempts;
            AcadRuntime.StartupRetryDelay = oldDelay;
        }
    }
}
