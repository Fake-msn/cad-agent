using CadAgent.Core.Cad;

namespace CadAgent.Core.Tests;

/// <summary>
/// T9 复审修复轮 M④：停止判定必须按**本方 PID**，不得把外人 PID 误报成「本方实例未能停止」。
/// <para>全程只读 + 注入（<c>ProcessAlive</c> 缝）；**不启动 / 附着 / 关闭 / 杀死任何真实进程**。</para>
/// </summary>
public class VendorGuardOwnPidExitTests : IDisposable
{
    private readonly Func<string[]> _origNames = VendorGuard.ProcessNames;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;

    public void Dispose()
    {
        VendorGuard.ProcessNames = _origNames;
        VendorGuard.ProcessAlive = _origAlive;
    }

    [Fact]
    public void WaitForPidsExit_OwnPidsGone_ReturnsTrueEvenIfForeignVendorProcessAlive()
    {
        // 他方 acad 进程仍在（进程名缝恒返回 acad），但**本方** PID 已退出 → 必须判已停止。
        VendorGuard.ProcessNames = () => new[] { "acad" };
        VendorGuard.ProcessAlive = pid => pid != 4242;   // 4242（本方）已退出；其它 PID 视为仍在

        Assert.True(VendorGuard.WaitForPidsExit(new[] { 4242 }, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void WaitForPidsExit_OwnPidStillAlive_ReturnsFalseNotSilent()
    {
        VendorGuard.ProcessAlive = _ => true;

        Assert.False(VendorGuard.WaitForPidsExit(new[] { 4242 }, TimeSpan.FromMilliseconds(120)));
    }

    [Fact]
    public void WaitForPidsExit_EmptyPids_ReturnsTrueImmediately()
    {
        VendorGuard.ProcessAlive = _ => throw new InvalidOperationException("无本方 PID 时不得查进程表");

        Assert.True(VendorGuard.WaitForPidsExit(Array.Empty<int>(), TimeSpan.FromSeconds(30)));
    }

    [Fact]
    public void WaitForPidsExit_LivenessUndeterminable_FailsClosedToNotStopped()
    {
        // 存活判定抛异常 → 保守当作「仍在」→ 不得声称已停止（fail-closed）。
        VendorGuard.ProcessAlive = _ => throw new InvalidOperationException("进程表不可读");

        Assert.False(VendorGuard.WaitForPidsExit(new[] { 4242 }, TimeSpan.FromMilliseconds(120)));
    }

    [Fact]
    public void WaitForPidsExit_NeverQueriesNameBasedProcessList()
    {
        // 按 PID 判定不得退化成「任意 acad 进程名」判定（那正是归属误报的根因）。
        VendorGuard.ProcessNames = () => throw new InvalidOperationException("按 PID 判定不得查进程名表");
        VendorGuard.ProcessAlive = _ => false;

        Assert.True(VendorGuard.WaitForPidsExit(new[] { 4242 }, TimeSpan.FromSeconds(5)));
    }
}
