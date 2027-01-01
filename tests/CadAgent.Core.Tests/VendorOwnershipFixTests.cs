using System.Reflection;
using System.Runtime.CompilerServices;
using CadAgent.Core.Cad;

namespace CadAgent.Core.Tests;

/// <summary>
/// T9 复审修复轮（2027-01-01）：M③（分类本身必须安全）与 M⑥（产品程序集不得绕过 env 门）的红→绿用例。
/// <para>
/// 全程**只读 + 注入**：枚举缝、存活缝、登记缝全部注入；
/// **绝不启动 / 附着 / 关闭 / 杀死任何真实进程**（<c>KillOwnInstance</c> 缝在本文件内一律注入记录器）。
/// </para>
/// </summary>
[Collection("CadAgentRegistrySeams")]
public class VendorOwnershipFixTests : IDisposable
{
    private readonly Func<string[]> _origNames = VendorGuard.ProcessNames;
    private readonly TimeSpan _origWait = VendorGuard.GuardWait;
    private readonly TimeSpan _origExit = VendorGuard.ExitWait;
    private readonly TimeSpan _origPoll = VendorGuard.PollInterval;
    private readonly Func<string, VendorProcessSnapshot[]> _origEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly Func<int> _origCurrentPid = VendorGuard.CurrentProcessId;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly Action<int> _origKill = VendorGuard.KillOwnInstance;
    private readonly bool _origKillEnabled = VendorGuard.KillOwnInstancesEnabled;
    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly string _registryDir;

    public VendorOwnershipFixTests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t9-fix-{Guid.NewGuid():N}");
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        VendorGuard.PollInterval = TimeSpan.FromMilliseconds(20);
        VendorGuard.CurrentProcessId = () => 42;
        VendorGuard.ProcessAlive = _ => false;
        VendorInstanceOwnershipClassifier.RecordsReader = _ => Array.Empty<VendorLaunchRecord>();
        // 本文件内绝不真杀（即便授权被打开）。
        VendorGuard.KillOwnInstance = _ => throw new InvalidOperationException("单元测试不得真的杀进程");
        VendorGuard.KillOwnInstancesEnabled = false;
    }

    public void Dispose()
    {
        VendorGuard.ProcessNames = _origNames;
        VendorGuard.GuardWait = _origWait;
        VendorGuard.ExitWait = _origExit;
        VendorGuard.PollInterval = _origPoll;
        VendorGuard.InstanceEnumerator = _origEnumerator;
        VendorGuard.ProcessAlive = _origAlive;
        VendorGuard.CurrentProcessId = _origCurrentPid;
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
        VendorGuard.KillOwnInstance = _origKill;
        VendorGuard.KillOwnInstancesEnabled = _origKillEnabled;
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    private static readonly DateTime Start = new(2027, 1, 1, 3, 16, 31, DateTimeKind.Utc);

    private static VendorProcessSnapshot Snap(int pid, bool visible = false, string? title = null, DateTime? start = null) =>
        new(pid, start ?? Start, visible, title);

    // ================= M③：分类本身必须安全（有可见主窗口即 UserSession，不得判 Own） =================

    [Fact]
    public void M3_Classify_RegisteredButVisibleWindow_IsUserSessionNotOwn()
    {
        // 登记命中（本进程登记）+ 有可见主窗口 → 分类必须是 UserSession（绝不得判 Own 而被清除）。
        var records = new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 42) };

        var ownership = VendorInstanceOwnershipClassifier.Classify(
            Snap(2852, visible: true, title: "Drawing1.dwg - AutoCAD 2017"),
            records, currentProcessId: 42, ownerProcessAlive: _ => true);

        Assert.Equal(VendorInstanceOwnership.UserSession, ownership);
    }

    [Fact]
    public void M3_Classify_RegisteredDeadOwnerButVisibleWindow_IsUserSessionNotOwn()
    {
        // 登记进程已不在（崩溃残留登记）+ 有可见主窗口 → 仍必须是 UserSession。
        var records = new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 999) };

        var ownership = VendorInstanceOwnershipClassifier.Classify(
            Snap(2852, visible: true, title: "user.dwg"),
            records, currentProcessId: 42, ownerProcessAlive: _ => false);

        Assert.Equal(VendorInstanceOwnership.UserSession, ownership);
    }

    [Fact]
    public void M3_ScanInstances_RegisteredAndVisibleWindow_NeverYieldsOwn()
    {
        // 走完整扫描接线（不只是被调函数）：登记命中 + 可见窗口 → 扫描结论里不得出现 Own。
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(2852, visible: true, title: "user.dwg") };
        VendorInstanceOwnershipClassifier.RecordsReader = _ =>
            new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 42) };

        VendorInstanceScan scan = VendorGuard.ScanInstances(VendorProfiles.Acad);

        Assert.False(scan.EnumerationFailed);
        Assert.False(scan.Has(VendorInstanceOwnership.Own), "有可见主窗口的实例绝不得被判为本工具残留");
        Assert.True(scan.Has(VendorInstanceOwnership.UserSession));
    }

    [Fact]
    public void M3_Guard_RegisteredButWindowAppears_NeverKillsAndReportsUserSession()
    {
        // 端到端：登记命中、授权已开，但实例有可见主窗口 → 绝不杀，且必须按用户会话如实报告。
        var killed = new List<int>();
        VendorGuard.KillOwnInstance = killed.Add;
        VendorGuard.KillOwnInstancesEnabled = true;
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(2852, visible: true, title: "user.dwg") };
        VendorInstanceOwnershipClassifier.RecordsReader = _ =>
            new[] { new VendorLaunchRecord(2852, Start, "acad-com", DateTime.UtcNow, OwnerProcessId: 42) };
        VendorGuard.GuardWait = TimeSpan.FromSeconds(30);

        var ex = Assert.Throws<CadRuntimeException>(() => VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad));

        Assert.Empty(killed);
        Assert.Contains("用户会话", ex.Message);
        Assert.Contains("不代为关闭", ex.Message);
        // 分类结论本身（不是拒绝文案）必须钉住：扫描里该实例就是 UserSession。
        VendorInstanceScan scan = VendorGuard.ScanInstances(VendorProfiles.Acad);
        var only = Assert.Single(scan.Instances);
        Assert.Equal(VendorInstanceOwnership.UserSession, only.Ownership);
    }

    // ================= M⑥：产品程序集不得能绕过 env 门直接开杀 =================

    [Fact]
    public void M6_Core_InternalsVisibleTo_ExcludesProductAssemblies()
    {
        var names = typeof(VendorGuard).Assembly
            .GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(a => a.AssemblyName)
            .ToArray();

        // 产品程序集一旦在 InternalsVisibleTo 里，就能直接写 KillOwnInstancesEnabled / KillOwnInstance
        // 绕过 env 授权门 —— 必须排除。
        Assert.DoesNotContain("CadAgent.Adapters.Acad", names);
        Assert.DoesNotContain("CadAgent.Adapters.Zwcad", names);
        // 测试程序集的缝必须保留（既有测试依赖可注入）。
        Assert.Contains("CadAgent.Core.Tests", names);
        Assert.Contains("CadAgent.Adapters.Acad.Tests", names);
        Assert.Contains("CadAgent.Adapters.Zwcad.Tests", names);
    }

    [Fact]
    public void M6_KillGate_IsNotPubliclyWritable()
    {
        // 清除授权门与清除动作缝不得是 public 可写成员（产品/外部代码不得绕过 env 门）。
        Type t = typeof(VendorGuard);

        Assert.Null(t.GetProperty("KillOwnInstancesEnabled", BindingFlags.Public | BindingFlags.Static));
        Assert.Null(t.GetField("KillOwnInstancesEnabled", BindingFlags.Public | BindingFlags.Static));
        Assert.Null(t.GetProperty("KillOwnInstance", BindingFlags.Public | BindingFlags.Static));
        Assert.Null(t.GetField("KillOwnInstance", BindingFlags.Public | BindingFlags.Static));

        // env 变量名本身是公开常量（调用方/文档需要），且默认门关闭。
        Assert.Equal("CADAGENT_ALLOW_KILL_OWN_INSTANCE", VendorGuard.KillOptInVariable);
    }
}
