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

    // ---- 复审 I-1 / I-4：启动期看门狗进程匹配判定 与 线程启停 ----

    [Fact]
    public void ShouldInspectDialogProcess_ExactPid_MatchesOnlySamePid()
    {
        Assert.True(ExplodeDialogResponder.ShouldInspectDialogProcess(100, 100, null, null));
        Assert.False(ExplodeDialogResponder.ShouldInspectDialogProcess(101, 100, null, null));
        // 精确 PID 路径不受 excludedPids 影响。
        Assert.True(ExplodeDialogResponder.ShouldInspectDialogProcess(100, 100, null, new[] { 100 }));
    }

    [Fact]
    public void ShouldInspectDialogProcess_ByName_ExcludesPreexistingPids()
    {
        Func<int, string, bool> nameMatcher = (_, n) => n == "acad";

        Assert.True(ExplodeDialogResponder.ShouldInspectDialogProcess(200, 0, "acad", new[] { 100 }, nameMatcher));
        // 激活前已存在的 acad（pid 100）弹框不得应答（复审 I-1：防误点他方实例）。
        Assert.False(ExplodeDialogResponder.ShouldInspectDialogProcess(100, 0, "acad", new[] { 100 }, nameMatcher));
        // 进程名不符不匹配。
        Assert.False(ExplodeDialogResponder.ShouldInspectDialogProcess(200, 0, "acad", new[] { 100 },
            (_, n) => n == "other"));
    }

    [Fact]
    public void ShouldInspectDialogProcess_NoPidAndNoName_MatchesNothing()
    {
        Assert.False(ExplodeDialogResponder.ShouldInspectDialogProcess(100, 0, null, null, (_, _) => true));
    }

    [Fact]
    public void PickDialogWatchdogName_PidKnown_ReturnsNull()
    {
        // 复审 Minor-3：PID 已知走精确 PID 路径（不按名匹配）。
        Assert.Null(AcadRuntime.PickDialogWatchdogName(123, new[] { 1 }, "acad"));
        Assert.Null(AcadRuntime.PickDialogWatchdogName(123, null, "acad"));
    }

    [Fact]
    public void PickDialogWatchdogName_PidUnknown_UsesNameOnlyWhenSnapshotSucceeded()
    {
        // PID 未知：快照失败（null）→ fail-closed 不按名匹配；快照成功（含空集）→ 按 profile 进程名匹配。
        Assert.Null(AcadRuntime.PickDialogWatchdogName(0, null, "acad"));
        Assert.Equal("acad", AcadRuntime.PickDialogWatchdogName(0, Array.Empty<int>(), "acad"));
        Assert.Equal("acad", AcadRuntime.PickDialogWatchdogName(0, new[] { 5 }, "acad"));
    }

    [Fact]
    public void StartupDialogWatchdogDefault_ProductionValue_IsTrue()
    {
        // 复审 Minor-1：模块初始化器在测试开始前已把字段置 false，本断言直接钉生产初值常量（误改 false 即红）。
        Assert.True(AcadRuntime.StartupDialogWatchdogDefault);
    }

    [Fact]
    public void StartupDialogWatchdogEnabled_TestAssemblyDefault_IsFalse_AndRestorable()
    {
        // 复审 Minor-1：装配级默认关闭；显式 Allow/Restore 可切换并还原。
        Assert.False(AcadRuntime.StartupDialogWatchdogEnabled);
        TestComActivationGuard.AllowStartupDialogWatchdog();
        try { Assert.True(AcadRuntime.StartupDialogWatchdogEnabled); }
        finally { TestComActivationGuard.RestoreStartupDialogWatchdogDefault(); }
        Assert.False(AcadRuntime.StartupDialogWatchdogEnabled);
    }

    [Fact]
    public void StartStopDialogWatchdog_NoMatch_StopsCleanly_TwiceSafe()
    {
        var audits = new List<string>();
        WithAudit(m => audits.Add(m), () =>
        {
            var w1 = AcadRuntime.StartDialogWatchdog(0, null);
            var w2 = AcadRuntime.StartDialogWatchdog(0, null, new[] { 999999 });
            AcadRuntime.StopDialogWatchdog(w1);
            AcadRuntime.StopDialogWatchdog(w1);   // 重复 Stop 不抛（内部 try/catch）
            AcadRuntime.StopDialogWatchdog(w2);
            return 0;
        });
        Assert.Empty(audits);
    }
}
