using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Zwcad.Tests;

/// <summary>
/// T9 复审 I-3：ZWCAD 侧收尾**必须接住** <c>VendorGuard.WaitForProcessExit</c> 的 bool
/// （旧实现直接丢弃返回值 → 「未能停止」在 ZWCAD 路径完整保留同一缺陷类）。
/// <para>seam 注入，不触 COM、不启动/附着/关闭/杀死任何进程。</para>
/// </summary>
public class ZwcadOwnInstanceStoppedTests : IDisposable
{
    private readonly Func<string[]> _originalNames = VendorGuard.ProcessNames;
    private readonly TimeSpan _originalExit = VendorGuard.ExitWait;

    public void Dispose()
    {
        VendorGuard.ProcessNames = _originalNames;
        VendorGuard.ExitWait = _originalExit;
    }

    [Fact]
    public void Dispose_ProcessNeverExits_OwnInstanceStoppedIsFalse()
    {
        VendorGuard.ProcessNames = () => new[] { "ZWCAD" };
        VendorGuard.ExitWait = TimeSpan.FromMilliseconds(120);

        var rt = new ZwcadRuntime();
        rt.Dispose();

        Assert.False(rt.OwnInstanceStopped, "超时未退出必须如实反映为「未能停止」，不得静默当已停止");
    }

    [Fact]
    public void Dispose_ProcessExits_OwnInstanceStoppedIsTrue()
    {
        int calls = 0;
        VendorGuard.ProcessNames = () => ++calls <= 2 ? new[] { "ZWCAD" } : Array.Empty<string>();
        VendorGuard.ExitWait = TimeSpan.FromSeconds(5);

        var rt = new ZwcadRuntime();
        rt.Dispose();

        Assert.True(rt.OwnInstanceStopped);
    }

    [Fact]
    public void OwnInstanceStopped_DefaultsToTrueBeforeDispose()
    {
        // 从未启动实例时不得声称「未能停止」。
        using var rt = new ZwcadRuntime();
        Assert.True(rt.OwnInstanceStopped);
    }
}
