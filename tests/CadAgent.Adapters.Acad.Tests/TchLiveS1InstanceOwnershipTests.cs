using System.Runtime.InteropServices;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// T9：s1 harness 的既有实例**归属判定**与 <see cref="AcadProbe"/> 收尾判定的单元测试。
/// <para>
/// 全程**零 COM、零真机**：只调用纯函数（<c>DecideExistingInstances</c> / <c>DecideAfterQuit</c> /
/// <c>ClassifyActivationFailure</c>），枚举与注册表读取全部经缝注入；
/// **不启动、不附着、不关闭、不杀死任何 CAD 进程**。
/// </para>
/// <para>本类**不**带 <c>RequiresAutoCAD</c> trait（不触真机），故可在排除真机用例的 filter 下运行。</para>
/// </summary>
public class TchLiveS1InstanceOwnershipTests : IDisposable
{
    private readonly Func<string, ProgIdRegistration> _origRegReader = VendorProgIdRegistry.RegistrationReader;

    public void Dispose() => VendorProgIdRegistry.RegistrationReader = _origRegReader;

    private static VendorInstanceInfo Info(int pid, VendorInstanceOwnership ownership, bool visible = false, string? title = null) =>
        new(pid, new DateTime(2027, 1, 1, 3, 16, 31, DateTimeKind.Utc), visible, title, ownership);

    private static VendorInstanceScan Scan(params VendorInstanceInfo[] infos) => new(false, null, infos);

    // ---- harness 归属判定：四类各有非空断言 ----

    [Fact]
    public void Decide_NoInstance_Proceeds()
    {
        var decision = TchLiveS1DeliveryEvidence.DecideExistingInstances(VendorInstanceScan.Empty);

        Assert.False(decision.MustStop);
        Assert.False(decision.Retryable);
    }

    [Fact]
    public void Decide_UserSession_StopsImmediatelyAndSaysNotClosedForUser()
    {
        var decision = TchLiveS1DeliveryEvidence.DecideExistingInstances(
            Scan(Info(555, VendorInstanceOwnership.UserSession, visible: true, title: "Drawing1.dwg - AutoCAD 2017")));

        Assert.True(decision.MustStop);
        Assert.False(decision.Retryable);   // 立即停手，不得轮询
        Assert.Contains("用户会话在场，未代为关闭", decision.Reason);
        Assert.Contains("555", decision.Reason);
        Assert.Contains("Drawing1.dwg", decision.Reason);
    }

    [Fact]
    public void Decide_Own_StopsAndSaysNotAuthorizedToClear()
    {
        var decision = TchLiveS1DeliveryEvidence.DecideExistingInstances(
            Scan(Info(2852, VendorInstanceOwnership.Own)));

        Assert.True(decision.MustStop);
        Assert.False(decision.Retryable);
        Assert.Contains("本工具残留", decision.Reason);
        Assert.Contains("未获显式授权", decision.Reason);
        Assert.Contains("2852", decision.Reason);
    }

    [Fact]
    public void Decide_Unknown_IsRetryableForPolling()
    {
        var decision = TchLiveS1DeliveryEvidence.DecideExistingInstances(
            Scan(Info(777, VendorInstanceOwnership.Unknown)));

        Assert.True(decision.MustStop);
        Assert.True(decision.Retryable);   // 另一任务派发 → 轮询等待，而不是立即停手
        Assert.Contains("另一任务派发", decision.Reason);
        Assert.Contains("777", decision.Reason);
    }

    [Fact]
    public void Decide_EnumerationFailed_FailsClosedAndStops()
    {
        var decision = TchLiveS1DeliveryEvidence.DecideExistingInstances(
            new VendorInstanceScan(true, "InvalidOperationException: boom",
                new[] { Info(0, VendorInstanceOwnership.Unknown) }));

        Assert.True(decision.MustStop);
        Assert.False(decision.Retryable);
        Assert.Contains("fail-closed", decision.Reason);
        Assert.Contains("boom", decision.Reason);
    }

    [Fact]
    public void Decide_UserSessionWinsOverUnknown()
    {
        var decision = TchLiveS1DeliveryEvidence.DecideExistingInstances(Scan(
            Info(777, VendorInstanceOwnership.Unknown),
            Info(555, VendorInstanceOwnership.UserSession, visible: true, title: "user.dwg")));

        Assert.True(decision.MustStop);
        Assert.False(decision.Retryable);
        Assert.Contains("用户会话在场，未代为关闭", decision.Reason);
    }

    // ---- AcadProbe 收尾判定：停止必须可验证 ----

    [Fact]
    public void ProbeDecide_OwnInstanceExited_ReturnsAvailable()
    {
        var (ok, reason) = AcadProbe.DecideAfterQuit(exited: true, VendorInstanceScan.Empty);

        Assert.True(ok);
        Assert.Equal(string.Empty, reason);
    }

    [Fact]
    public void ProbeDecide_ExitTimeout_ReturnsUnavailableWithPid()
    {
        var (ok, reason) = AcadProbe.DecideAfterQuit(
            exited: false, Scan(Info(2852, VendorInstanceOwnership.Own)));

        Assert.False(ok);   // 绝不允许用「可用」掩盖
        Assert.Contains("本方实例未能停止", reason);
        Assert.Contains("PID=2852", reason);
    }

    [Fact]
    public void ProbeDecide_ExitedButInstanceStillVisibleInScan_ReturnsUnavailable()
    {
        // 进程名枚举与详情枚举不一致（进程仍在）时同样不得判可用。
        var (ok, reason) = AcadProbe.DecideAfterQuit(
            exited: true, Scan(Info(4242, VendorInstanceOwnership.Unknown)));

        Assert.False(ok);
        Assert.Contains("PID=4242", reason);
    }

    // ---- AcadProbe 激活失败三类可区分 ----

    [Fact]
    public void ProbeActivationFailure_CallRejected_NotOrphan()
    {
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, true, "{0D327DA6}", @"C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation", null);

        string reason = AcadProbe.ClassifyActivationFailure(
            new COMException("被呼叫方拒绝接收呼叫。", unchecked((int)0x80010001)));

        Assert.Contains("已有实例拒绝接收呼叫", reason);
        Assert.Contains("0x80010001", reason);
        Assert.DoesNotContain("孤儿注册", reason);
    }

    [Fact]
    public void ProbeActivationFailure_OrphanRegistration()
    {
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, true, "{363E5B47-885D-44C3-89EB-A2AB2129B57E}", null, null);

        string reason = AcadProbe.ClassifyActivationFailure(
            new COMException("没有注册类", unchecked((int)0x80040154)));

        Assert.Contains("孤儿注册", reason);
        Assert.Contains("{363E5B47-885D-44C3-89EB-A2AB2129B57E}", reason);
        Assert.DoesNotContain("已有实例拒绝接收呼叫", reason);
    }

    [Fact]
    public void ProbeActivationFailure_Other_IsNeitherOrphanNorCallRejected()
    {
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, true, "{0D327DA6}", @"C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation", null);

        string reason = AcadProbe.ClassifyActivationFailure(
            new COMException("许可验证失败", unchecked((int)0x80040201)));

        Assert.Contains("其它原因", reason);
        Assert.Contains("许可验证失败", reason);
        Assert.DoesNotContain("孤儿注册", reason);
        Assert.DoesNotContain("已有实例拒绝接收呼叫", reason);
    }
}
