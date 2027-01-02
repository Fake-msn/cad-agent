using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Zwcad.Tests;

/// <summary>
/// T9 复审第二轮 N-2：ZWCAD 路径的 I-1/M④ 同类收口——激活后按 HWND→PID 登记本方 PID，
/// Quit 前过归属守卫（**绝不退出他方实例**），收尾按本方 PID 判定。
/// <para>全程零 COM、零真机：全部缝注入；**不启动、不附着、不关闭、不杀死任何进程**。</para>
/// </summary>
public class ZwcadOwnershipGuardTests : IDisposable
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
    private readonly Func<string, IReadOnlyList<VendorLaunchRecord>> _origRecords =
        VendorInstanceOwnershipClassifier.RecordsReader;
    private readonly string _registryDir =
        Path.Combine(Path.GetTempPath(), $"cadagent-t9-zwcadown-{Guid.NewGuid():N}");

    public ZwcadOwnershipGuardTests()
    {
        VendorInstanceRegistry.PathProvider = () => _registryDir;
        VendorInstanceOwnershipClassifier.RecordsReader = _ => Array.Empty<VendorLaunchRecord>();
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

    [Fact]
    public void N2_ComReturnedPreExistingInstance_RefusesQuitAndRegistersNothing()
    {
        // 守卫与 CreateComInstance 之间的窗口内出现他方 ZWCAD（PID 4242）→ COM 返回了那个既有实例。
        // 手上实例 PID ∈ 激活前快照 → 不得登记为 Own，Dispose 也不得 Quit 它。
        var app = new QuitRecordingApp();
        ZwcadRuntime.CreateComInstance = _ => app;
        int names = 0;
        VendorGuard.ProcessNames = () => (++names == 1) ? Array.Empty<string>() : new[] { "ZWCAD" };
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            new VendorProcessSnapshot(4242, DateTime.UtcNow, false, null),
        };

        var rt = new ZwcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);                       // 绝不退出他方实例
        Assert.Empty(VendorInstanceRegistry.Read("ZWCAD"));    // 一个 PID 都不许登记为已证实
        Assert.False(rt.OwnInstanceStopped);                   // 不得声称已停止
        Assert.NotNull(rt.OwnInstanceQuitRefusal);
    }

    [Fact]
    public void N2_OwnInstance_QuitsAndReportsStopped()
    {
        // 正向对照：激活前窗口干净、激活后出现本方实例 → 登记、Quit、如实报已停止。
        var app = new QuitRecordingApp();
        bool activated = false;
        ZwcadRuntime.CreateComInstance = _ => { activated = true; return app; };
        VendorGuard.ProcessNames = () => activated ? new[] { "ZWCAD" } : Array.Empty<string>();
        VendorGuard.InstanceEnumerator = _ => activated
            ? new[] { new VendorProcessSnapshot(4242, DateTime.UtcNow, false, null) }
            : Array.Empty<VendorProcessSnapshot>();

        var rt = new ZwcadRuntime();
        rt.Open("fake.dwg");
        Assert.Single(VendorInstanceRegistry.Read("ZWCAD"));
        rt.Dispose();

        Assert.Equal(1, app.QuitCalls);
        Assert.True(rt.OwnInstanceStopped);
        Assert.Empty(VendorInstanceRegistry.Read("ZWCAD"));     // 确认停止才注销
    }

    [Fact]
    public void N2_StartTimeBeforeSnapshot_RefusesQuitAndRegistersNothing()
    {
        // 「∉ 激活前快照」不足以证明归属（窗口内出现的他方进程同样 ∉ 快照）：
        // 复核扫描显示该 PID 的启动时间**早于**快照取样时刻 → 拒绝登记 + 拒绝 Quit。
        //
        // **T9 复审第三轮 Minor-2（本用例被点名修改）**：旧断言
        // `Assert.Empty(Read("ZWCAD").Where(r => !r.Unproven))` 只禁「已证实登记」，等于**钉住**
        // 「被正面证伪的实例仍被登记为本方未证实」这一**不正确行为**——启动时间早于快照取样时刻
        // 证明该进程不可能由本次激活产生，登记它等于把他方实例标记成本方可清除候选。
        // 现改为**一条记录都不许登记**（已证实与未证实都不许）。断言只**变强**。
        var app = new QuitRecordingApp();
        ZwcadRuntime.CreateComInstance = _ => app;
        VendorGuard.ProcessNames = () => Array.Empty<string>();   // 快照快路径 → 空集
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            new VendorProcessSnapshot(4242, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), false, null),
        };

        var rt = new ZwcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);
        Assert.Empty(VendorInstanceRegistry.Read("ZWCAD"));
        Assert.False(rt.OwnInstanceStopped);
        Assert.Contains("早于激活前快照取样时刻", rt.OwnInstanceQuitRefusal);
    }

    [Fact]
    public void N2_UnprovablePid_RegistersUnprovenResidueAndDisclosesScannedFacts()
    {
        // N-3 同款：PID 不可判定（HWND=0）→ 拒绝 Quit，但必须把只读扫描到的实例事实写进拒绝文案，
        // 并把窗口内出现且无可见窗口的候选登记为「本方未证实」残留（使残留可恢复）。
        var app = new QuitRecordingApp();
        ZwcadRuntime.CreateComInstance = _ => app;
        ZwcadRuntime.HwndReader = _ => 0;                        // PID 不可判定
        VendorGuard.ProcessNames = () => Array.Empty<string>();  // 快照快路径 → 空集
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            new VendorProcessSnapshot(7777, DateTime.UtcNow, false, null),
        };

        var rt = new ZwcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);
        Assert.False(rt.OwnInstanceStopped);
        string refusal = Assert.IsType<string>(rt.OwnInstanceQuitRefusal);
        Assert.Contains("PID=7777", refusal);                    // 只读披露：操作者拿到可动作的 PID
        Assert.Contains("无可见窗口", refusal);
        var unproven = Assert.Single(VendorInstanceRegistry.Read("ZWCAD"));
        Assert.True(unproven.Unproven);                         // 未证实登记（绝不被既有 Own 门清除）
        Assert.Equal(7777, unproven.Pid);
    }

    [Fact]
    public void T10F3_ZeroRegistration_RefusalIsHonest_NeverClaimsCandidatesRegistered()
    {
        // T10 修轮5 F3：**零登记形态**——只读扫描非空，但候选被某道登记门 `continue`
        // （本用例用「有可见窗口且非 ownProven」这道门）⇒ 拒绝文案必须如实写
        // 「本次扫描**未新增登记**任何…」，**绝不得**再写「候选已登记」（那在真实形态下为假）。
        // 全程零 COM / 零真机 / 零进程：ProgIdResolver / CreateComInstance / HwndReader /
        // 进程枚举缝 / 登记目录缝 / 存活缝全部注入；**未新增任何生产缝**。
        var app = new QuitRecordingApp();
        ZwcadRuntime.CreateComInstance = _ => app;
        ZwcadRuntime.HwndReader = _ => 0;                        // PID 不可判定 ⇒ 拒绝 Quit（进 BuildQuitRefusal）
        VendorGuard.ProcessNames = () => Array.Empty<string>();  // 快照快路径 → 空集（快照**成功**，非 null）
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            new VendorProcessSnapshot(7777, DateTime.UtcNow, true, "他方 ZWCAD 会话"),   // 带可见窗口 ⇒ 登记门 continue
        };

        var rt = new ZwcadRuntime();
        rt.Open("fake.dwg");
        rt.Dispose();

        Assert.Equal(0, app.QuitCalls);                          // 绝不退出他方实例
        Assert.False(rt.OwnInstanceStopped);
        string refusal = Assert.IsType<string>(rt.OwnInstanceQuitRefusal);
        Assert.Contains("PID=7777", refusal);                    // 只读披露仍须如实（未改 dump）
        Assert.Contains("本次扫描**未新增登记**任何", refusal);   // 零登记如实文案
        Assert.DoesNotContain("候选已登记", refusal);            // **绝不得**再写「候选已登记」
        Assert.Empty(VendorInstanceRegistry.Read("ZWCAD"));      // 一条登记都没有
    }
}
