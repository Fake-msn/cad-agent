using System.Runtime.InteropServices;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// T9 复审修复轮：<see cref="AcadProbe"/> 侧 M⑦（忙拒绝判定必须沿 InnerException 链，与
/// <c>AcadRuntime.IsBusyRejection</c> 口径一致）与 M②（注册表事实不可判定单列第 4 类）。
/// <para>全程零 COM、零真机：只调用纯函数 <c>AcadProbe.ClassifyActivationFailure</c>，
/// 注册表读取缝注入；**不启动 / 附着 / 关闭 / 杀死任何 CAD 进程**。</para>
/// </summary>
public class AcadProbeActivationClassifyFixTests : IDisposable
{
    private readonly Func<string, ProgIdRegistration> _origRegReader = VendorProgIdRegistry.RegistrationReader;

    public void Dispose() => VendorProgIdRegistry.RegistrationReader = _origRegReader;

    private static void RegistryOk() =>
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, true, "{0D327DA6}",
                @"C:\Program Files\Autodesk\AutoCAD 2017\acad.exe /Automation", null);

    // ---- M⑦：被包装的 call-rejected 必须仍判为「已有实例拒绝接收呼叫」 ----

    [Fact]
    public void M7_Probe_WrappedCallRejected_ReportsExistingInstance()
    {
        RegistryOk();
        var inner = new COMException("被呼叫方拒绝接收呼叫。", unchecked((int)0x80010001));
        var wrapped = new InvalidOperationException("外层包装（适配器把 COM 异常包了一层）", inner);

        string reason = AcadProbe.ClassifyActivationFailure(wrapped);

        Assert.Contains("已有实例拒绝接收呼叫", reason);
        Assert.Contains("0x80010001", reason);
        Assert.DoesNotContain("其它原因", reason);
    }

    [Fact]
    public void M7_Probe_WrappedRetryLater_ReportsExistingInstance()
    {
        RegistryOk();
        var inner = new COMException("稍后重试。", unchecked((int)0x8001010A));
        var wrapped = new InvalidOperationException("外层包装", inner);

        string reason = AcadProbe.ClassifyActivationFailure(wrapped);

        Assert.Contains("已有实例拒绝接收呼叫", reason);
        Assert.Contains("0x8001010A", reason);
    }

    [Fact]
    public void M7_Probe_TopLevelCallRejected_StillReportsExistingInstance()
    {
        // 对照：顶层异常形态不得回归。
        RegistryOk();

        string reason = AcadProbe.ClassifyActivationFailure(
            new COMException("被呼叫方拒绝接收呼叫。", unchecked((int)0x80010001)));

        Assert.Contains("已有实例拒绝接收呼叫", reason);
        Assert.DoesNotContain("其它原因", reason);
    }

    // ---- M②：注册表事实不可判定 → 不得断言「注册正常、有 LocalServer32」 ----

    [Fact]
    public void M2_Probe_RegistryUnreadable_ReportsUndeterminable()
    {
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, false, null, null, "UnauthorizedAccessException: 拒绝访问注册表");

        string reason = AcadProbe.ClassifyActivationFailure(
            new COMException("许可验证失败", unchecked((int)0x80040201)));

        Assert.Contains("注册表事实不可判定", reason);
        Assert.DoesNotContain("注册正常", reason);
        Assert.DoesNotContain("孤儿注册", reason);
        Assert.DoesNotContain("已有实例拒绝接收呼叫", reason);
    }

    [Fact]
    public void M2_Probe_ProgIdNotRegistered_ReportsUndeterminable()
    {
        VendorProgIdRegistry.RegistrationReader = progId =>
            new ProgIdRegistration(progId, false, null, null, null);

        string reason = AcadProbe.ClassifyActivationFailure(
            new COMException("没有注册类", unchecked((int)0x80040154)));

        Assert.Contains("注册表事实不可判定", reason);
        Assert.DoesNotContain("注册正常", reason);
    }

    [Fact]
    public void M2_Probe_RegistryOk_StillReportsGenericOther()
    {
        // 对照：注册事实可判定且正常 → 仍走「其它原因」类。
        RegistryOk();

        string reason = AcadProbe.ClassifyActivationFailure(
            new COMException("许可验证失败", unchecked((int)0x80040201)));

        Assert.Contains("其它原因", reason);
        Assert.DoesNotContain("注册表事实不可判定", reason);
    }

    // ---- M④：收尾判定按本方 PID，不得把外人 PID 误报成「本方实例未能停止」 ----

    private static VendorInstanceInfo Info(int pid, VendorInstanceOwnership ownership, bool visible = false, string? title = null) =>
        new(pid, new DateTime(2027, 1, 1, 3, 16, 31, DateTimeKind.Utc), visible, title, ownership);

    private static VendorInstanceScan Scan(params VendorInstanceInfo[] infos) => new(false, null, infos);

    [Fact]
    public void M4_ProbeDecide_OnlyForeignInstanceLeft_NotAttributedToOwn()
    {
        // 本方 4242 已退出；他方 9999 仍在 → 不得把 9999 报成「本方实例未能停止」。
        var (ok, reason) = AcadProbe.DecideAfterQuit(
            exited: true,
            Scan(Info(9999, VendorInstanceOwnership.UserSession, visible: true, title: "user.dwg")),
            ownPids: new[] { 4242 });

        Assert.True(ok);
        Assert.Equal(string.Empty, reason);
    }

    [Fact]
    public void M4_ProbeDecide_OwnPidStillPresent_ReportsOwnPidNotForeign()
    {
        var (ok, reason) = AcadProbe.DecideAfterQuit(
            exited: false,
            Scan(
                Info(4242, VendorInstanceOwnership.Own),
                Info(9999, VendorInstanceOwnership.UserSession, visible: true, title: "user.dwg")),
            ownPids: new[] { 4242 });

        Assert.False(ok);
        // 「本方实例未能停止（PID=…）」这段只许点名本方 PID；9999 只能作为「非本方」附注出现。
        Assert.Contains("本方实例未能停止（PID=4242）", reason);
        Assert.Contains("非本方实例在场", reason);
    }

    [Fact]
    public void M4_ProbeDecide_ExitedButOwnPidStillInScan_ReportsUnavailable()
    {
        var (ok, reason) = AcadProbe.DecideAfterQuit(
            exited: true,
            Scan(Info(4242, VendorInstanceOwnership.Own)),
            ownPids: new[] { 4242 });

        Assert.False(ok);
        Assert.Contains("PID=4242", reason);
    }

    // ---- 收尾文案诚实性（2027-01-01 只读诊断后的修法）：实测等待时长 + 两种形态必须可区分 ----

    [Fact]
    public void StopReason_TimeoutBranch_ReportsMeasuredWait_NotConfiguredBound()
    {
        var (ok, reason) = AcadProbe.DecideAfterQuit(
            exited: false,
            Scan(Info(4242, VendorInstanceOwnership.Own)),
            ownPids: new[] { 4242 },
            waited: TimeSpan.FromSeconds(3.2));

        Assert.False(ok);
        Assert.Contains("实际等待", reason);
        Assert.Contains("3.2", reason);
        Assert.Contains("上界", reason);
        // 旧形态把**配置上界**当**已等待时长**写进文案（「等待 00:00:20」），本轮实测已证伪。
        Assert.DoesNotContain("进程仍在（等待", reason);
        // N-h：报告须给出**实际登记文件路径**（测试宿主登记目录被重定向时操作者才找得到记录）。
        Assert.Contains("登记文件=", reason);
    }

    [Fact]
    public void StopReason_EnumerationFailed_FailsClosed_NeverAvailable()
    {
        // 只读扫描 fail-closed（枚举失败）⇒ 不得判可用。既有盲区：合成项 Pid=0 被 `Pid > 0` 过滤后，
        // exited==true 会落「已停止」。修后必须 fail-closed 并写明「无法确认本方实例已退出」。
        var (ok, reason) = AcadProbe.DecideAfterQuit(
            exited: true,
            new VendorInstanceScan(true, "InvalidOperationException: boom",
                new[] { Info(0, VendorInstanceOwnership.Unknown) }),
            ownPids: new[] { 4242 });

        Assert.False(ok);
        Assert.Contains("fail-closed", reason);
        Assert.Contains("无法确认本方实例已退出", reason);
        Assert.Contains("PID=4242", reason);
        // F1（复审 Minor）：fail-closed 分支同样必须给实际登记文件路径（与 NotStoppedReason 同款）。
        Assert.Contains("登记文件=", reason);

        // F2（复审 Minor）：显式空集合不得写成「PID=不可读」——没有“读”这个动作。
        var (ok2, reason2) = AcadProbe.DecideAfterQuit(
            exited: true,
            new VendorInstanceScan(true, "InvalidOperationException: boom", Array.Empty<VendorInstanceInfo>()),
            ownPids: Array.Empty<int>());

        Assert.False(ok2);
        Assert.Contains("PID=（未提供本方 PID）", reason2);
        Assert.DoesNotContain("PID=不可读", reason2);
    }

    [Fact]
    public void StopReason_ExitedButStillInScan_SaysWaitReturnedEarly_NotTimeoutWording()
    {
        var (ok, reason) = AcadProbe.DecideAfterQuit(
            exited: true,
            Scan(Info(4242, VendorInstanceOwnership.Own)),
            ownPids: new[] { 4242 },
            waited: TimeSpan.FromMilliseconds(250));

        Assert.False(ok);
        Assert.Contains("提前返回", reason);
        Assert.Contains("仍在进程表中见到", reason);
        // 该形态**没有**等满上界，不得复用「Quit 已发出但进程仍在」的等满措辞。
        Assert.DoesNotContain("Quit 已发出但进程仍在", reason);
        // 未传 settledAfter（未进入沉降）⇒ 不得出现沉降措辞。
        Assert.DoesNotContain("沉降", reason);
    }

    [Fact]
    public void StopReason_NoMeasuredWait_NeverClaimsConfiguredBoundAsMeasured()
    {
        var (ok, reason) = AcadProbe.DecideAfterQuit(
            exited: false,
            Scan(Info(4242, VendorInstanceOwnership.Own)),
            ownPids: new[] { 4242 });

        Assert.False(ok);
        Assert.Contains("不可测", reason);
        Assert.DoesNotContain("进程仍在（等待", reason);
    }

    [Fact]
    public void StopReason_RegistrationNotPersisted_DisclosesReadBackMiss()
    {
        var (ok, reason) = AcadProbe.DecideAfterQuit(
            exited: false,
            Scan(Info(4242, VendorInstanceOwnership.Own)),
            ownPids: new[] { 4242 },
            waited: TimeSpan.FromSeconds(20),
            registrationPersisted: false);

        Assert.False(ok);
        Assert.Contains("读回校验未命中", reason);
        Assert.Contains(VendorGuard.KillOptInVariable, reason);
        Assert.Contains(VendorGuard.KillUnprovenOptInVariable, reason);
        Assert.Contains("均不生效", reason);
    }
}
