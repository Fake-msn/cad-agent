using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Zwcad.Tests;

/// <summary>
/// T9 复审第三轮（ZWCAD 侧）：Important-1（未证实登记不得覆写他方存活任务的已证实记录）、
/// Minor-1（放行 Quit 前复核启动时间，与 Acad 侧同款）、Minor-5（<c>Restart</c> 必须等待本方 PID 退出、
/// 注销登记并清 <c>_registeredPids</c>）的红→绿用例。
/// <para>全程零 COM、零真机：全部缝注入；**不启动、不附着、不关闭、不杀死任何进程**。</para>
/// </summary>
public class ZwcadOwnershipRound3Tests : IDisposable
{
    private readonly Func<string[]> _origNames = VendorGuard.ProcessNames;
    private readonly TimeSpan _origExit = VendorGuard.ExitWait;
    private readonly Func<string, Type?> _origResolver = ZwcadRuntime.ProgIdResolver;
    private readonly Func<Type, object?> _origCreate = ZwcadRuntime.CreateComInstance;
    private readonly Func<object?, int> _origHwnd = ZwcadRuntime.HwndReader;
    private readonly Func<IntPtr, int> _origWindowPid = ZwcadRuntime.WindowProcessId;
    private readonly Func<string, VendorProcessSnapshot[]> _origEnumerator = VendorGuard.InstanceEnumerator;
    private readonly Func<string> _origRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly Func<int, bool> _origAlive = VendorGuard.ProcessAlive;
    private readonly Func<int> _origCurrentPid = VendorGuard.CurrentProcessId;
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly string _registryDir;

    /// <summary>候选实例启动时间：取**未来**时刻（恒 ≥ 激活前快照取样时刻，避免被 Minor-2 证伪分支先拦下）。</summary>
    private static readonly DateTime Start = DateTime.UtcNow.AddHours(1);

    public ZwcadOwnershipRound3Tests()
    {
        _registryDir = Path.Combine(Path.GetTempPath(), $"cadagent-t9r3-zwcad-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_registryDir);
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        // **真实登记文件**（不是解耦 reader）——覆写必须可观测。
        VendorInstanceOwnershipClassifier.RecordsReader = VendorInstanceRegistry.Read;
        VendorGuard.CurrentProcessId = () => 42;
        VendorGuard.ProcessAlive = _ => false;
        VendorGuard.ExitWait = TimeSpan.FromMilliseconds(120);
        ZwcadRuntime.ProgIdResolver = _ => typeof(object);
        ZwcadRuntime.HwndReader = _ => 1234;
        ZwcadRuntime.WindowProcessId = _ => 4242;
    }

    public void Dispose()
    {
        VendorGuard.ProcessNames = _origNames;
        VendorGuard.ExitWait = _origExit;
        ZwcadRuntime.ProgIdResolver = _origResolver;
        ZwcadRuntime.CreateComInstance = _origCreate;
        ZwcadRuntime.HwndReader = _origHwnd;
        ZwcadRuntime.WindowProcessId = _origWindowPid;
        VendorGuard.InstanceEnumerator = _origEnumerator;
        VendorInstanceRegistry.PathProvider = _origRegistryPath;
        VendorGuard.ProcessAlive = _origAlive;
        VendorGuard.CurrentProcessId = _origCurrentPid;
        VendorInstanceOwnershipClassifier.RecordsReader = _origRecords;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    /// <summary>假 app：记录 Quit 次数（必须 public：dynamic 绑定从适配器程序集发起）。</summary>
    public sealed class QuitRecordingApp
    {
        public int QuitCalls { get; private set; }
        public bool Visible { get; set; }
        public string Version => "2025";
        public FakeDocuments Documents => new();
        public void Quit() => QuitCalls++;
    }

    public sealed class FakeDocuments
    {
        public FakeDoc Open(string path) => new();
    }

    public sealed class FakeDoc
    {
        public void Close(bool save) { }
    }

    private static VendorProcessSnapshot Snap(int pid, DateTime? start = null, bool visible = false) =>
        new(pid, start ?? Start, visible, null);

    private static void SeedProvenRecordInFile(int pid, DateTime start, int owner)
    {
        File.WriteAllText(VendorInstanceRegistry.FilePathFor("ZWCAD"),
            "[{\"Pid\":" + pid +
            ",\"StartTimeUtc\":\"" + start.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") + "\"" +
            ",\"Purpose\":\"zwcad-com-other-task\"" +
            ",\"RecordedAtUtc\":\"" + DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ") + "\"" +
            ",\"OwnerProcessId\":" + owner +
            ",\"Unproven\":false}]");
    }

    // ================= Important-1（ZWCAD 侧同款） =================

    [Fact]
    public void I1R3_ForeignLiveProvenRecord_IsNotOverwrittenByOurUnprovenRegistration()
    {
        var app = new QuitRecordingApp();
        SeedProvenRecordInFile(4242, Start, owner: 999);
        VendorGuard.ProcessAlive = pid => pid == 999;   // 登记进程 999 仍存活
        ZwcadRuntime.CreateComInstance = _ => app;
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(4242) };

        var rt = new ZwcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);
        Assert.False(rt.OwnInstanceStopped);
        Assert.Contains("另一任务派发", rt.OwnInstanceQuitRefusal);

        var foreign = Assert.Single(VendorInstanceRegistry.Read("ZWCAD"));
        Assert.Equal(4242, foreign.Pid);
        Assert.False(foreign.Unproven);
        Assert.Equal(999, foreign.OwnerProcessId);
        Assert.Equal("zwcad-com-other-task", foreign.Purpose);
    }

    // ================= Minor-1：放行 Quit 前复核启动时间 =================

    [Fact]
    public void Minor1_RegisteredPid_StartTimeChangedOnRescan_RefusesQuit()
    {
        var app = new QuitRecordingApp();
        bool activated = false;
        ZwcadRuntime.CreateComInstance = _ => { activated = true; return app; };
        VendorGuard.ProcessNames = () => activated ? new[] { "ZWCAD" } : Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { Snap(4242, Start) }
            : Array.Empty<VendorProcessSnapshot>();

        var rt = new ZwcadRuntime();
        rt.Open("fake.dwg");
        Assert.Single(VendorInstanceRegistry.Read("ZWCAD"));   // 本方登记确实成立

        // 放行 Quit 前的那次只读复核：同号 PID 的启动时间已变（PID 复用窗口）。
        VendorGuard.InstanceEnumerator = _ => new[] { Snap(4242, Start.AddMinutes(30)) };
        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);
        Assert.False(rt.OwnInstanceStopped);
        Assert.Contains("复核启动时间失败", rt.OwnInstanceQuitRefusal);
    }

    [Fact]
    public void Minor1_RegisteredPid_StartTimeUnchanged_StillQuits()
    {
        var app = new QuitRecordingApp();
        bool activated = false;
        ZwcadRuntime.CreateComInstance = _ => { activated = true; return app; };
        VendorGuard.ProcessNames = () => activated ? new[] { "ZWCAD" } : Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { Snap(4242, Start) }
            : Array.Empty<VendorProcessSnapshot>();

        var rt = new ZwcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.Equal(1, app.QuitCalls);
        Assert.True(rt.OwnInstanceStopped);
        Assert.Empty(VendorInstanceRegistry.Read("ZWCAD"));
    }

    // ================= Minor-5：Restart 必须等待 + 注销 + 清 _registeredPids =================

    [Fact]
    public void Minor5_Restart_WaitsUnregistersAndClearsRegisteredPids()
    {
        var app = new QuitRecordingApp();
        bool activated = false;
        ZwcadRuntime.CreateComInstance = _ => { activated = true; return app; };
        VendorGuard.ProcessNames = () => activated ? new[] { "ZWCAD" } : Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { Snap(4242, Start) }
            : Array.Empty<VendorProcessSnapshot>();
        VendorGuard.ProcessAlive = _ => false;   // 本方 PID 已退出

        var rt = new ZwcadRuntime();
        rt.Open("fake.dwg");
        Assert.Single(VendorInstanceRegistry.Read("ZWCAD"));

        rt.Restart();

        Assert.Equal(1, app.QuitCalls);
        Assert.True(rt.OwnInstanceStopped, "Restart 收尾必须如实反映本方 PID 已退出");
        Assert.Empty(VendorInstanceRegistry.Read("ZWCAD"));   // 注销登记

        // `_registeredPids` 已清：Restart 之后 Dispose 不得再等一个已无关的 PID（否则会误判「未能停止」）。
        VendorGuard.ProcessAlive = _ => true;
        rt.Dispose();
        Assert.True(rt.OwnInstanceStopped, "Restart 已清空登记，Dispose 不得再把已无关的 PID 算成本方未停止");
    }

    [Fact]
    public void Minor5_Restart_OwnPidNeverExits_ReportsNotStoppedAndKeepsRegistration()
    {
        var app = new QuitRecordingApp();
        bool activated = false;
        ZwcadRuntime.CreateComInstance = _ => { activated = true; return app; };
        VendorGuard.ProcessNames = () => activated ? new[] { "ZWCAD" } : Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { Snap(4242, Start) }
            : Array.Empty<VendorProcessSnapshot>();
        VendorGuard.ProcessAlive = _ => true;    // 本方 PID 始终存活
        VendorGuard.ExitWait = TimeSpan.FromMilliseconds(120);

        var rt = new ZwcadRuntime();
        rt.Open("fake.dwg");
        rt.Restart();

        Assert.Equal(1, app.QuitCalls);
        Assert.False(rt.OwnInstanceStopped, "Restart 收尾必须如实反映本方 PID 未退出，不得静默当已停止");
        Assert.Single(VendorInstanceRegistry.Read("ZWCAD"));   // 登记保留供下次按 Own 处置
    }
}
