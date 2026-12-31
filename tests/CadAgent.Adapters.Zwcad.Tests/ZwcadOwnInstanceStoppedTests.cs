using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Zwcad.Tests;

/// <summary>
/// T9 复审 I-3 + 第二轮 N-2：ZWCAD 侧收尾**必须接住**退出等待的 bool（旧实现直接丢弃返回值 →
/// 「未能停止」在 ZWCAD 路径完整保留同一缺陷类），且必须按**本方 PID** 判定
/// （<see cref="VendorGuard.WaitForPidsExit"/>）——**不得**按「任意 ZWCAD 进程名」判定，
/// 否则他方 ZWCAD 进程会被误报成「本方未能停止」（M④ 已在 Acad 侧判为缺陷）。
/// <para>seam 注入，不触 COM、不启动/附着/关闭/杀死任何进程。</para>
/// </summary>
/// <remarks>
/// 既有断言改动（逐条）：旧 <c>Dispose_ProcessNeverExits_OwnInstanceStoppedIsFalse</c> /
/// <c>Dispose_ProcessExits_OwnInstanceStoppedIsTrue</c> 用**进程名缝**驱动
/// <c>WaitForProcessExit</c>——那正是 N-2 判定为缺陷的口径（他方进程在场即误报本方未能停止）。
/// 现改为：先激活 fake app 并登记本方 PID，再按本方 PID 存活缝驱动。
/// 判据「本方实例未退出 ⇒ OwnInstanceStopped=false」「本方实例已退出 ⇒ true」**保留且更强**
/// （多了「不得把他方进程算进来」的负向断言）。
/// </remarks>
public class ZwcadOwnInstanceStoppedTests : IDisposable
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
        Path.Combine(Path.GetTempPath(), $"cadagent-t9-zwcadstop-{Guid.NewGuid():N}");

    public ZwcadOwnInstanceStoppedTests()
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

    private static ZwcadRuntime Activated()
    {
        ZwcadRuntime.ProgIdResolver = _ => typeof(object);
        ZwcadRuntime.CreateComInstance = _ => new FakeApp();
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        var rt = new ZwcadRuntime();
        rt.Open("fake.dwg");   // 触发 EnsureApp → 登记本方 PID=4242
        return rt;
    }

    [Fact]
    public void Dispose_OwnPidNeverExits_OwnInstanceStoppedIsFalse()
    {
        VendorGuard.ProcessAlive = _ => true;                 // 本方 PID 始终存活
        VendorGuard.ExitWait = TimeSpan.FromMilliseconds(120);

        var rt = Activated();
        rt.Dispose();

        Assert.False(rt.OwnInstanceStopped, "本方 PID 未退出必须如实反映为「未能停止」，不得静默当已停止");
    }

    [Fact]
    public void Dispose_OwnPidExits_OwnInstanceStoppedIsTrue()
    {
        VendorGuard.ProcessAlive = _ => false;                // 本方 PID 已退出
        VendorGuard.ExitWait = TimeSpan.FromSeconds(5);

        var rt = Activated();
        rt.Dispose();

        Assert.True(rt.OwnInstanceStopped);
        Assert.Empty(VendorInstanceRegistry.Read("ZWCAD"));   // 确认停止才注销登记
    }

    [Fact]
    public void Dispose_ForeignZwcadStillRunning_DoesNotAttributeToOwn()
    {
        // 他方 ZWCAD 进程一直在（进程名缝恒命中），但**本方 PID 已退出** →
        // 不得把他方进程误报成「本方实例未能停止」（N-2 的核心）。
        VendorGuard.ProcessNames = () => new[] { "ZWCAD" };
        VendorGuard.ProcessAlive = pid => pid != 4242;        // 只有他方 PID 存活
        VendorGuard.ExitWait = TimeSpan.FromSeconds(5);

        var rt = Activated();
        rt.Dispose();

        Assert.True(rt.OwnInstanceStopped, "他方 ZWCAD 在场不得被误报成本方未能停止");
    }

    [Fact]
    public void OwnInstanceStopped_DefaultsToTrueBeforeDispose()
    {
        // 从未启动实例时不得声称「未能停止」。
        using var rt = new ZwcadRuntime();
        Assert.True(rt.OwnInstanceStopped);
    }
}
