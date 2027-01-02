using System.Diagnostics;
using CadAgent.Adapters.Acad;
using CadAgent.Core.Cad;
using Xunit;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// 崩溃取证（2026-12-23 tch_public.arx 崩溃分析处理意见 #2/#5）：附着中止时把进程事实
/// （起止时间/退出码）与 Windows 事件 1000 快照随异常消息带进测试输出；分类谓词供 live 用例
/// 把「环境性启动崩溃」与「附着超时」区分（仅前者自动重试一次）。
/// 全部缝注入：EventSnapshotReader 不默认跑 wevtutil；fake Process 不触真机。
/// </summary>
public class StartupCrashForensicsTests : IDisposable
{
    private readonly Func<string, string?> _origSnapshot = StartupCrashForensics.EventSnapshotReader;
    private readonly Func<string, Process?> _origLauncher = AcadRuntime.ProcessLauncher;
    private readonly Func<Process, int> _origProcessId = AcadRuntime.ProcessIdReader;
    private readonly Func<Process, bool> _origProcExited = AcadRuntime.ProcExitedReader;
    private readonly Func<Process, bool> _origCleanup = AcadRuntime.TarchProcessCleanup;
    private readonly Func<string[]> _origNames = VendorGuard.ProcessNames;
    // T9：钉版本校验缝（注入「通过」保持确定性）。
    private readonly Func<string, ProgIdValidation> _origValidator = AcadRuntime.ProgIdValidator;
    private readonly Func<int, AcadWindows.TopLevelWindow[]> _origWindows = AcadWindows.WindowsOfProcess;
    private readonly Action<IntPtr> _origClose = AcadWindows.CloseWindow;

    public StartupCrashForensicsTests()
    {
        AcadRuntime.ProgIdValidator = AcadProgIdSeam.Ok;
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        AcadWindows.WindowsOfProcess = _ => Array.Empty<AcadWindows.TopLevelWindow>();
        AcadWindows.CloseWindow = _ => { };
        AcadRuntime.TarchProcessCleanup = _ => true;
        // T9 复审第二轮 N-4：登记目录与存活缝必须注入（绝不写用户真实目录、不等满 ExitWait）。
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        VendorGuard.ProcessAlive = _ => false;
        // T9 复审第二轮 N-1：DefaultOwnershipMatches 已改 fail-closed；fake app 无 HWND → 显式注入相符。
        AcadRuntime.OwnershipMatches = (_, __) => true;
    }

    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly Func<dynamic, Process, bool> _origOwnership = AcadRuntime.OwnershipMatches;
    private readonly string _registryDir =
        Path.Combine(Path.GetTempPath(), $"cadagent-t9-forensics-{Guid.NewGuid():N}");

    public void Dispose()
    {
        StartupCrashForensics.EventSnapshotReader = _origSnapshot;
        AcadRuntime.ProcessLauncher = _origLauncher;
        AcadRuntime.ProcessIdReader = _origProcessId;
        AcadRuntime.ProcExitedReader = _origProcExited;
        AcadRuntime.TarchProcessCleanup = _origCleanup;
        VendorGuard.ProcessNames = _origNames;
        AcadRuntime.ProgIdValidator = _origValidator;
        AcadWindows.WindowsOfProcess = _origWindows;
        AcadWindows.CloseWindow = _origClose;
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        VendorGuard.ProcessAlive = _origAlive;
        AcadRuntime.OwnershipMatches = _origOwnership;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    [Theory]
    [InlineData(unchecked((int)0xC0000005), "ACCESS_VIOLATION")]
    [InlineData(unchecked((int)0xE0434352), "CLR 托管异常")]
    [InlineData(unchecked((int)0xC00000FD), "STACK_OVERFLOW")]
    [InlineData(unchecked((int)0xC0000409), "FAST_FAIL")]
    [InlineData(unchecked((int)0xC0000417), "INVALID_PARAMETER")]
    [InlineData(0, "正常退出")]
    [InlineData(1, "未知")]
    public void DescribeExitCode_MapsKnownCodes(int code, string expected)
    {
        Assert.Equal(expected, StartupCrashForensics.DescribeExitCode(code));
    }

    [Fact]
    public void Format_IncludesPidTimesExitCodeAndSnapshot()
    {
        var start = new DateTime(2026, 12, 22, 23, 56, 25);
        string s = StartupCrashForensics.Format(22688, start, start.AddSeconds(8),
            unchecked((int)0xC0000005), "事件1000: acad.exe 0xc0000005");
        Assert.Contains("PID=22688", s);
        Assert.Contains("启动=2026-12-22 23:56:25", s);
        Assert.Contains("退出=2026-12-22 23:56:33", s);
        Assert.Contains("退出码=0xC0000005（ACCESS_VIOLATION）", s);
        Assert.Contains("事件1000: acad.exe 0xc0000005", s);
    }

    [Fact]
    public void Format_NullFacts_ReportsUnknown_NotThrow()
    {
        string s = StartupCrashForensics.Format(null, null, null, null, null);
        Assert.Contains("启动=未知", s);
        Assert.Contains("退出码=未知", s);
        Assert.Contains("事件快照: 无记录", s);
    }

    [Fact]
    public void BuildSnapshot_ReaderThrows_DegradedNotThrow()
    {
        StartupCrashForensics.EventSnapshotReader = _ => throw new InvalidOperationException("no evt");
        string s = StartupCrashForensics.BuildSnapshot("acad.exe");
        Assert.StartsWith("事件快照不可用: ", s);
    }

    [Fact]
    public void CollectSafe_FakeProcess_AllFactsUnknown_NotThrow()
    {
        StartupCrashForensics.EventSnapshotReader = _ => null;
        string s = StartupCrashForensics.CollectSafe(new Process());   // 未启动进程：全部事实读取失败
        Assert.Contains("启动=未知", s);
        Assert.Contains("事件快照: 无记录", s);
    }

    // 处理意见 #5 分类面：仅「附着中止（附着前进程崩溃）」可重试；超时/归属失败不得重试。
    [Theory]
    [InlineData("本方 AutoCAD 进程已退出（附着中止）", true)]
    [InlineData("本方 AutoCAD 进程已退出（附着中止）\n取证: PID=1", true)]
    [InlineData("天正实例 ROT 附着超时（180s）：AutoCAD.Application 未就绪", false)]
    [InlineData("ROT 附着实例非本方启动（归属校验失败）", false)]
    public void IsProcessExitedMessage_Classifies(string msg, bool expected)
    {
        Assert.Equal(expected, AcadAttach.IsProcessExitedMessage(msg));
    }

    // 接线回归：EnsureAppTArch 失败路径把取证行追加到消息（原文案保持逐字前缀，不破坏既有钉）。
    [Fact]
    public void EnsureAppTArch_ProcessExited_AppendsForensicsToMessage()
    {
        AcadRuntime.ProcessLauncher = _ => new Process();
        AcadRuntime.ProcessIdReader = _ => 4242;
        AcadRuntime.ProcExitedReader = _ => true;   // 首轮 abortIf 即中止
        StartupCrashForensics.EventSnapshotReader = _ => "事件1000: acad.exe 0xc0000005 @fake";
        using var rt = new AcadRuntime();

        var ex = Assert.Throws<CadRuntimeException>(() => rt.EnsureAppTArch("TElec20V5"));

        Assert.StartsWith("本方 AutoCAD 进程已退出（附着中止）", ex.Message);
        Assert.Contains("取证: ", ex.Message);
        Assert.Contains("事件1000: acad.exe 0xc0000005 @fake", ex.Message);
    }
}
