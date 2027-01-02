using CadAgent.Adapters.Acad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// <b>C（2027-01-02，复审 I2）</b>：打开看门狗核心 <c>RunOpenDialogWatchdog</c> 的降级/留痕/收尾。
/// 纯逻辑（无效 PID 无弹框可扫），零 COM、零进程。
/// </summary>
public class DialogWatchdogAuditTests
{
    private static T WithAudit<T>(Action<string> audit, Func<T> body)
    {
        Action<string> orig = AcadRuntime.DialogWatchdogAudit;
        AcadRuntime.DialogWatchdogAudit = audit;
        try { return body(); }
        finally { AcadRuntime.DialogWatchdogAudit = orig; }
    }

    [Fact]
    public void RunOpenDialogWatchdog_PidUnavailable_DegradesToDirectOpen_AndAudits()
    {
        var audits = new List<string>();

        object? result = WithAudit(m => audits.Add(m),
            () => AcadRuntime.RunOpenDialogWatchdog(0, () => (object?)"doc"));

        Assert.Equal("doc", result);
        Assert.Single(audits);
        Assert.Contains("PID 不可得", audits[0]);
    }

    [Fact]
    public void RunOpenDialogWatchdog_NoDialogs_ReturnsOpenResult_WithoutAudit()
    {
        var audits = new List<string>();
        int openCalls = 0;

        object? result = WithAudit(m => audits.Add(m),
            () => AcadRuntime.RunOpenDialogWatchdog(0x7FFFFFFF, () =>
            {
                openCalls++;
                return (object?)"doc";
            }));

        Assert.Equal("doc", result);
        Assert.Equal(1, openCalls);
        Assert.Empty(audits);
    }

    [Fact]
    public void RunOpenDialogWatchdog_OpenThrows_Propagates_NotSwallowed()
    {
        var audits = new List<string>();
        Func<object?> open = () => throw new InvalidOperationException("open-fail");

        var ex = Assert.Throws<InvalidOperationException>(() =>
            WithAudit<object?>(m => audits.Add(m), () => AcadRuntime.RunOpenDialogWatchdog(0x7FFFFFFF, open)));

        Assert.Equal("open-fail", ex.Message);
        Assert.Empty(audits);
    }

    [Fact]
    public void RunOpenDialogWatchdog_AuditThrows_DoesNotBreakOpenResult()
    {
        object? result = WithAudit<object?>(_ => throw new InvalidOperationException("audit-fail"),
            () => AcadRuntime.RunOpenDialogWatchdog(0, () => (object?)"doc"));

        Assert.Equal("doc", result);
    }

    [Fact]
    public void UiaTextReader_ZeroHandle_ReturnsEmpty_NoThrow()
    {
        // C 真机补读的 fail-closed：无效句柄/UIA 不可用 → 空表，不抛、不影响原判定。
        Assert.Empty(UiaTextReader.ReadTexts(IntPtr.Zero));
    }
}
