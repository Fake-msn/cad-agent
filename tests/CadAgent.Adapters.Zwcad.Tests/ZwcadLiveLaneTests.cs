using System.Reflection;
using CadAgent.Adapters.Zwcad;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Zwcad.Tests;

/// <summary>
/// <b>T10（2027-01-01）：真机通道授权闸（ZWCAD 侧）+ 收尾 bool 收口的非空断言用例。</b>
/// <para>
/// 口径：授权闸默认关；未授权时**所有**真机用例落显式「未取证」Skip（不是通过、不是静默），
/// 且**门禁不得自行拉起 ZWCAD**。
/// </para>
/// <para>
/// 本类**全程零 COM、零真机、零进程启动**：COM 激活缝 / 进程枚举缝 / 存活缝 / 登记目录缝全部注入；
/// **不启动、不附着、不关闭、不杀死任何 CAD 进程**。
/// </para>
/// </summary>
public class ZwcadLiveLaneTests : IDisposable
{
    private readonly Func<bool> _origLaneAuthorized = LiveLaneGate.Authorized;
    private readonly Func<string, Type?> _origResolver = ZwcadRuntime.ProgIdResolver;
    private readonly Func<Type, object?> _origCreate = ZwcadRuntime.CreateComInstance;
    private readonly Func<object?, int> _origHwnd = ZwcadRuntime.HwndReader;
    private readonly Func<IntPtr, int> _origWindowPid = ZwcadRuntime.WindowProcessId;
    private readonly Func<string, VendorProcessSnapshot[]> _origEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly Func<string[]> _origNames = VendorGuard.ProcessNames;
    private readonly TimeSpan _origExit = VendorGuard.ExitWait;
    private readonly string _registryDir;

    public ZwcadLiveLaneTests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t10-zwlane-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_registryDir);
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        VendorInstanceOwnershipClassifier.RecordsReader = _ => Array.Empty<VendorLaunchRecord>();
        VendorGuard.ProcessAlive = _ => false;
        VendorGuard.ExitWait = TimeSpan.FromMilliseconds(120);
    }

    public void Dispose()
    {
        LiveLaneGate.Authorized = _origLaneAuthorized;
        ZwcadRuntime.ProgIdResolver = _origResolver;
        ZwcadRuntime.CreateComInstance = _origCreate;
        ZwcadRuntime.HwndReader = _origHwnd;
        ZwcadRuntime.WindowProcessId = _origWindowPid;
        VendorGuard.InstanceEnumerator = _origEnumerator;
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        VendorGuard.ProcessAlive = _origAlive;
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
        VendorGuard.ProcessNames = _origNames;
        VendorGuard.ExitWait = _origExit;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    // ================= ① 授权闸默认关 + 属性行为 =================

    [Fact]
    public void GateDefaultsToOff_UnlessExactOne()
    {
        string? prev = Environment.GetEnvironmentVariable(LiveLaneGate.Variable);
        try
        {
            Environment.SetEnvironmentVariable(LiveLaneGate.Variable, null);
            Assert.False(LiveLaneGate.IsAuthorized);

            Environment.SetEnvironmentVariable(LiveLaneGate.Variable, "0");
            Assert.False(LiveLaneGate.IsAuthorized);

            Environment.SetEnvironmentVariable(LiveLaneGate.Variable, "1");
            Assert.True(LiveLaneGate.IsAuthorized);
        }
        finally
        {
            Environment.SetEnvironmentVariable(LiveLaneGate.Variable, prev);
        }
    }

    [Fact]
    public void LiveLaneAttributes_SkipWithNotTaken_WhenUnauthorized()
    {
        LiveLaneGate.Authorized = () => false;

        Assert.Equal(LiveLaneGate.NotTakenReason, new LiveLaneFactAttribute().Skip);
        Assert.Equal(LiveLaneGate.NotTakenReason, new LiveLaneTheoryAttribute().Skip);
        Assert.Contains("未取证", new LiveLaneFactAttribute().Skip!, StringComparison.Ordinal);
    }

    [Fact]
    public void LiveLaneAttributes_NoSkip_WhenAuthorized()
    {
        LiveLaneGate.Authorized = () => true;

        Assert.Null(new LiveLaneFactAttribute().Skip);
        Assert.Null(new LiveLaneTheoryAttribute().Skip);
    }

    // ================= 结构钉住：所有 RequiresZwcad 用例都带授权闸属性 =================

    [Fact]
    public void EveryRequiresZwcadTestMethod_CarriesLiveLaneAttribute()
    {
        var offenders = new List<string>();
        foreach (Type type in typeof(ZwcadLiveLaneTests).Assembly.GetTypes())
        {
            bool live = type.GetCustomAttributesData().Any(a =>
                a.AttributeType.Name == "TraitAttribute" &&
                a.ConstructorArguments.Count == 2 &&
                a.ConstructorArguments[0].Value as string == "Category" &&
                a.ConstructorArguments[1].Value as string == "RequiresZwcad");
            if (!live) continue;

            foreach (MethodInfo m in type.GetMethods(
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (m.GetCustomAttributes(typeof(FactAttribute), inherit: true).Length == 0) continue;
                bool gated = m.GetCustomAttributes(inherit: true)
                    .Any(a => a.GetType().Name.StartsWith("LiveLane", StringComparison.Ordinal));
                if (!gated) offenders.Add(type.Name + "." + m.Name);
            }
        }

        Assert.Empty(offenders);
    }

    // ================= ⑥ ZwcadRuntime.Dispose 不得忽略退出等待的 bool =================

    [Fact]
    public void Dispose_HonoursExitWaitBool_NotStoppedIsReportedNotSilentlyIgnored()
    {
        // 未停止 ⇒ OwnInstanceStopped=false 且登记保留；已停止 ⇒ true 且登记注销。
        // 这正是「不得忽略 WaitForPidsExit 的 bool」的钉子（ZWCAD 侧）。
        ZwcadRuntime.ProgIdResolver = _ => typeof(object);
        ZwcadRuntime.CreateComInstance = _ => new FakeApp();
        ZwcadRuntime.HwndReader = _ => 1234;
        ZwcadRuntime.WindowProcessId = _ => 4242;
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            new VendorProcessSnapshot(4242, DateTime.UtcNow, false, null),
        };

        VendorGuard.ProcessAlive = _ => true;   // 本方 PID 始终存活
        var rt = new ZwcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.False(rt.OwnInstanceStopped, "本方 PID 未退出必须如实反映为「未能停止」，不得静默当已停止");
    }

    [Fact]
    public void Dispose_WhenOwnPidExited_ReportsStoppedAndUnregisters()
    {
        ZwcadRuntime.ProgIdResolver = _ => typeof(object);
        ZwcadRuntime.CreateComInstance = _ => new FakeApp();
        ZwcadRuntime.HwndReader = _ => 1234;
        ZwcadRuntime.WindowProcessId = _ => 4242;
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            new VendorProcessSnapshot(4242, DateTime.UtcNow, false, null),
        };
        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        VendorGuard.ProcessAlive = _ => false;

        var rt = new ZwcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.True(rt.OwnInstanceStopped);
        Assert.Empty(VendorInstanceRegistry.Read("ZWCAD"));
    }

    /// <summary>假 app：只暴露 Visible / Version / Documents（Gate 与 Open 编排所需）。</summary>
    public sealed class FakeApp
    {
        public bool Visible { get; set; }
        public string Version => "2025";
        public FakeDocuments Documents => new();
        public void Quit() { }
    }

    public sealed class FakeDocuments
    {
        public FakeDoc Open(string path) => new();
    }

    public sealed class FakeDoc
    {
        public void Close(bool save) { }
    }
}
