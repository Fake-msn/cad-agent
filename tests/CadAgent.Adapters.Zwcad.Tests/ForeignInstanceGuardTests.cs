using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Zwcad.Tests;

/// <summary>
/// ZwcadRuntime.Dispose → 退出等待委托集成测试（seam 注入，不触 COM）。
/// 守卫行为本身见 Core.Tests/VendorGuardTests（双厂商参数化）。
/// </summary>
/// <remarks>
/// 既有断言改动（逐条）：旧 <c>Dispose_WaitsForProcessExit</c> 断言「进程名缝被查询 ≥3 次」——
/// 那是按**进程名**判定本方收尾的口径，已被 T9 复审第二轮 N-2 判定为缺陷（他方 ZWCAD 在场即误报）。
/// 现改为断言「**本方 PID** 存活缝被轮询 ≥3 次」，判据「Dispose 必须轮询等待本方实例退出」
/// **保留且更强**（不再受他方进程影响）。
/// </remarks>
public class ForeignInstanceGuardTests : IDisposable
{
    private readonly Func<string[]> _originalNames = VendorGuard.ProcessNames;
    private readonly TimeSpan _originalExit = VendorGuard.ExitWait;
    private readonly Func<string, Type?> _originalResolver = ZwcadRuntime.ProgIdResolver;
    private readonly Func<Type, object?> _originalCreate = ZwcadRuntime.CreateComInstance;
    private readonly Func<object?, int> _originalHwnd = ZwcadRuntime.HwndReader;
    private readonly Func<IntPtr, int> _originalWindowPid = ZwcadRuntime.WindowProcessId;
    private readonly Func<string, VendorProcessSnapshot[]> _originalEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<string> _originalRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly Func<int, bool> _originalAlive = VendorGuard.ProcessAlive;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _originalRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly string _registryDir =
        Path.Combine(Path.GetTempPath(), $"cadagent-t9-zwcadguard-{Guid.NewGuid():N}");

    public ForeignInstanceGuardTests()
    {
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        VendorInstanceOwnershipClassifier.RecordsReader = _ => Array.Empty<VendorLaunchRecord>();
        ZwcadRuntime.HwndReader = _ => 1234;
        ZwcadRuntime.WindowProcessId = _ => 4242;
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            new VendorProcessSnapshot(4242, DateTime.UtcNow, false, null),
        };
    }

    public void Dispose()
    {
        VendorGuard.ProcessNames = _originalNames;
        VendorGuard.ExitWait = _originalExit;
        ZwcadRuntime.ProgIdResolver = _originalResolver;
        ZwcadRuntime.CreateComInstance = _originalCreate;
        ZwcadRuntime.HwndReader = _originalHwnd;
        ZwcadRuntime.WindowProcessId = _originalWindowPid;
        VendorGuard.InstanceEnumerator = _originalEnumerator;
        VendorInstanceRegistry.PathProvider = _originalRegistryPath;
        VendorGuard.ProcessAlive = _originalAlive;
        VendorInstanceOwnershipClassifier.RecordsReader = _originalRecords;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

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

    [Fact]
    public void Dispose_WaitsForOwnPidExit()
    {
        int aliveChecks = 0;
        VendorGuard.ProcessAlive = _ => ++aliveChecks <= 2;   // 前两轮仍在，第三轮已退出
        VendorGuard.ExitWait = TimeSpan.FromSeconds(5);
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        ZwcadRuntime.ProgIdResolver = _ => typeof(object);
        ZwcadRuntime.CreateComInstance = _ => new FakeApp();

        var rt = new ZwcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.True(aliveChecks >= 3, $"Dispose 必须轮询等待本方 PID 退出，实测 {aliveChecks} 次");
        Assert.True(rt.OwnInstanceStopped);
    }
}
