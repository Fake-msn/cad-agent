using System.Reflection;
using System.Runtime.InteropServices;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// AcadRuntime 单元测试（无 COM）：ProgIdResolver/CreateComInstance seam 注入。
/// 本机事实：AutoCAD 孤儿 ProgID 注册（CLSID 无 LocalServer32）→ 激活必败 →
/// GetInfo 必须优雅返回 Available=false（不得抛挂 CLI）。
/// </summary>
public class AcadRuntimeTests : IDisposable
{
    private readonly Func<string, Type?> _originalResolver = AcadRuntime.ProgIdResolver;
    private readonly Func<Type, object?> _originalCreate = AcadRuntime.CreateComInstance;
    private readonly Func<string[]> _originalNames = VendorGuard.ProcessNames;
    // T9：钉版本校验缝（注入「通过」保持确定性——本类不测注册表事实，见 AcadProgIdPinTests）。
    private readonly Func<string, ProgIdValidation> _originalValidator = AcadRuntime.ProgIdValidator;
    // T9 复审 I-1/M④：Quit 归属守卫与按本方 PID 的收尾等待所需的缝（注入固定 PID 与存活结论，
    // 使本类的 Quit/Restart/Dispose 顺序用例走「可证明归属」的正向路径；**断言一字未改**）。
    private readonly Func<object?, int> _originalHwnd = AcadWindows.HwndReader;
    private readonly Func<IntPtr, int> _originalWindowPid = AcadWindows.WindowProcessId;
    private readonly Func<int, bool> _originalAlive = VendorGuard.ProcessAlive;
    private readonly Func<string> _originalRegistryPath = VendorInstanceRegistry.PathProvider;
    private readonly Func<string, VendorProcessSnapshot[]> _originalEnumerator = VendorGuard.InstanceEnumerator;
    private readonly string _registryDir =
        Path.Combine(Path.GetTempPath(), $"cadagent-t9-acadruntime-{Guid.NewGuid():N}");

    public AcadRuntimeTests()
    {
        VendorGuard.ProcessNames = () => Array.Empty<string>();
        AcadRuntime.ProgIdValidator = AcadProgIdSeam.Ok;
        AcadWindows.HwndReader = _ => 1234;
        AcadWindows.WindowProcessId = _ => 4242;
        VendorGuard.ProcessAlive = _ => false;   // 本方 PID 视为已退出（收尾立即确认）
        VendorInstanceRegistry.PathProvider = () => _registryDir;   // 登记文件绝不落用户真实目录
        // T9 复审第二轮 I-1：归属证明要求「复核只读扫描可见该 PID 且 StartTimeUtc ≥ 快照取样时刻」。
        // 本类 fake app 的 PID=4242 不在真实进程表里 → 注入只读枚举缝（**不触碰真实进程表**），
        // 启动时间取枚举时刻（必然晚于快照）。**既有断言一字未改**。
        VendorGuard.InstanceEnumerator = _ => new[]
        {
            new VendorProcessSnapshot(4242, DateTime.UtcNow, false, null),
        };
    }

    public void Dispose()
    {
        AcadRuntime.ProgIdResolver = _originalResolver;
        AcadRuntime.CreateComInstance = _originalCreate;
        VendorGuard.ProcessNames = _originalNames;
        AcadRuntime.ProgIdValidator = _originalValidator;
        AcadWindows.HwndReader = _originalHwnd;
        AcadWindows.WindowProcessId = _originalWindowPid;
        VendorGuard.ProcessAlive = _originalAlive;
        VendorInstanceRegistry.PathProvider = _originalRegistryPath;
        VendorGuard.InstanceEnumerator = _originalEnumerator;
        try { if (Directory.Exists(_registryDir)) Directory.Delete(_registryDir, recursive: true); } catch { /* 清理失败不影响用例 */ }
    }

    [Fact]
    public void GetInfo_ProgIdMissing_ReturnsUnavailable()
    {
        AcadRuntime.ProgIdResolver = _ => null;
        using var rt = new AcadRuntime();
        var info = rt.GetInfo();
        Assert.Equal("AutoCAD", info.Vendor);
        Assert.False(info.Available);
        Assert.Equal("", info.Version);
    }

    [Fact]
    public void GetInfo_ActivationThrows_ReturnsUnavailable()
    {
        // 孤儿注册场景：ProgID 在但 COM 服务器不存在
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => throw new COMException("没有注册类 (0x80040154)");
        using var rt = new AcadRuntime();
        var info = rt.GetInfo();
        Assert.False(info.Available);
    }

    [Fact]
    public void SaveAs_NoOpenDocument_ThrowsCadRuntime()
    {
        using var rt = new AcadRuntime();
        var ex = Assert.Throws<CadRuntimeException>(() => rt.SaveAs("x.dwg"));
        Assert.Contains("无打开的图纸", ex.Message);
    }

    [Fact]
    public void EntityCount_NoOpenDocument_ThrowsCadRuntime()
    {
        using var rt = new AcadRuntime();
        Assert.Throws<CadRuntimeException>(() => rt.EntityCount());
    }

    [Fact]
    public void EnsureBlock_NoOpenDocument_ThrowsCadRuntime()
    {
        using var rt = new AcadRuntime();
        Assert.Throws<CadRuntimeException>(() => rt.EnsureBlock("B", Array.Empty<BlockPrimitive>()));
    }

    [Fact]
    public void Dispose_WaitsForAcadProcessExit()
    {
        // T9 复审 M④：收尾按**本方 PID** 判定（VendorGuard.WaitForPidsExit），
        // 不再按「任意 acad 进程名」——否则他方实例在场会被误报成「本方实例未能停止」。
        // 本用例的判据（Dispose 确实轮询等待直到本方 PID 退出）逐字保留，只换判定维度。
        int aliveChecks = 0;
        var originalAlive = VendorGuard.ProcessAlive;
        var originalExit = VendorGuard.ExitWait;
        var originalResolver = AcadRuntime.ProgIdResolver;
        var originalCreate = AcadRuntime.CreateComInstance;
        VendorGuard.ProcessAlive = _ => ++aliveChecks <= 2;   // 前两轮仍在，第三轮已退出
        VendorGuard.ExitWait = TimeSpan.FromSeconds(5);
        // 零 COM：激活缝注入假 app（**绝不得**用默认 Activator.CreateInstance 去拉起真机 AutoCAD）。
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => new StartupRejectApp(0);
        try
        {
            var rt = new AcadRuntime();
            rt.GetInfo();
            rt.Dispose();
            Assert.True(aliveChecks >= 3, $"Dispose 必须轮询等待本方 PID 退出，实测 {aliveChecks} 次");
            Assert.True(rt.OwnInstanceStopped);
        }
        finally
        {
            VendorGuard.ProcessAlive = originalAlive;
            VendorGuard.ExitWait = originalExit;
            AcadRuntime.ProgIdResolver = originalResolver;
            AcadRuntime.CreateComInstance = originalCreate;
        }
    }

    [Fact]
    public void Dispose_OwnInstanceNeverExits_ReportsNotStopped()
    {
        // 本方 PID 始终存活 → 收尾必须如实反映「未能停止」，且**保留启动登记**（不得静默）。
        var originalAlive = VendorGuard.ProcessAlive;
        var originalExit = VendorGuard.ExitWait;
        var originalResolver = AcadRuntime.ProgIdResolver;
        var originalCreate = AcadRuntime.CreateComInstance;
        VendorGuard.ProcessAlive = _ => true;
        VendorGuard.ExitWait = TimeSpan.FromMilliseconds(120);
        // 零 COM：激活缝注入假 app（**绝不得**用默认 Activator.CreateInstance 去拉起真机 AutoCAD）。
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => new StartupRejectApp(0);
        try
        {
            var rt = new AcadRuntime();
            rt.GetInfo();
            rt.Dispose();
            Assert.False(rt.OwnInstanceStopped);
            Assert.Single(VendorInstanceRegistry.Read("acad"));
        }
        finally
        {
            VendorGuard.ProcessAlive = originalAlive;
            VendorGuard.ExitWait = originalExit;
            AcadRuntime.ProgIdResolver = originalResolver;
            AcadRuntime.CreateComInstance = originalCreate;
        }
    }

    // ---- PR#18 合并前修复波 Important#1：Close COM 失败包装回归钉住 ----
    // ExportService 只捕 CadRuntimeException（Restart 重试 + export-failed 审计依赖此类型契约）；
    // 裸 COMException 逃逸会静默跳过重试与审计。以下测试经 COM 激活 seam 注入假 app/doc，
    // 钉住包装类型 + 消息 + InnerException，顺带钉住 Close-before-Quit 顺序（CUIX 根因 a）。
    // 假类型必须 public：dynamic 绑定从适配器程序集发起，internal 成员不可达。

    /// <summary>假文档：Close 可配置抛 COMException（模拟厂商 COM 崩溃）；记录调用序。</summary>
    public sealed class FakeDoc
    {
        private readonly List<string> _calls;
        private readonly bool _closeThrows;
        public FakeDoc(List<string> calls, bool closeThrows) { _calls = calls; _closeThrows = closeThrows; }
        public void Close(bool save)
        {
            _calls.Add("Doc.Close");
            if (_closeThrows) throw new COMException("文档关闭失败 (0x8000FFFF)");
        }
    }

    /// <summary>假 Documents 集合：Open 返回假文档。</summary>
    public sealed class FakeDocuments
    {
        private readonly FakeDoc _doc;
        public FakeDocuments(FakeDoc doc) => _doc = doc;
        public FakeDoc Open(string path) => _doc;
    }

    /// <summary>假 app：Visible 可写；Quit 记录调用序（钉住 Close-before-Quit）。</summary>
    public sealed class FakeApp
    {
        private readonly List<string> _calls;
        private readonly FakeDoc _doc;
        public FakeApp(List<string> calls, FakeDoc doc) { _calls = calls; _doc = doc; }
        public bool Visible { get; set; }
        public FakeDocuments Documents => new(_doc);
        public void Quit() => _calls.Add("App.Quit");
    }

    [Fact]
    public void Close_ComFailure_ThrowsCadRuntimeException()
    {
        var calls = new List<string>();
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => new FakeApp(calls, new FakeDoc(calls, closeThrows: true));
        using var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        var ex = Assert.Throws<CadRuntimeException>(() => rt.Close(false));
        Assert.Contains("Close 失败", ex.Message);
        var com = Assert.IsType<COMException>(ex.InnerException);
        Assert.Contains("0x8000FFFF", com.Message);
        // Close 失败不得清空文档引用：Restart 仍先尝试 Close 再 Quit（保留引用供重试 + 顺序不变量）。
        rt.Restart();
        Assert.Equal(new[] { "Doc.Close", "Doc.Close", "App.Quit" }, calls);
    }

    [Fact]
    public void Restart_ClosesDocBeforeQuit()
    {
        var calls = new List<string>();
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => new FakeApp(calls, new FakeDoc(calls, closeThrows: false));
        using var rt = new AcadRuntime();
        rt.Open("fake.dwg");
        rt.Restart();
        // 带开文档 Quit 会被判异常终止→下次启动弹 CUIX 修复对话框；顺序不可回退。
        Assert.Equal(new[] { "Doc.Close", "App.Quit" }, calls);
    }

    [Fact]
    public void Dispose_ClosesDocBeforeQuit()
    {
        var calls = new List<string>();
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => new FakeApp(calls, new FakeDoc(calls, closeThrows: false));
        using (var rt = new AcadRuntime())
        {
            rt.Open("fake.dwg");
        }
        Assert.Equal(new[] { "Doc.Close", "App.Quit" }, calls);
    }

    // ---- 真机核定修复（2026-11-24，AutoCAD 2014 R19.1）：启动窗口 COM 拒绝重试 ----
    // 真机诊断实证（outputs/autocad-verify-20261123/r2-diag-activation-steps.txt）：
    // CreateInstance 返回≠初始化完成，紧随的 Visible=false 抛 RPC_E_CALL_REJECTED
    // (0x80010001)，约 0.4s 后调用即恢复。适配器须有界重试等待就绪，而非判不可用。

    /// <summary>假 app：前 N 次 Visible 写入抛 RPC_E_CALL_REJECTED（模拟真机启动窗口）。</summary>
    public sealed class StartupRejectApp
    {
        private int _remaining;
        public StartupRejectApp(int rejects) { _remaining = rejects; }
        public bool Visible
        {
            set
            {
                if (_remaining > 0)
                {
                    _remaining--;
                    throw new COMException("Call was rejected by callee. (0x80010001)", unchecked((int)0x80010001));
                }
            }
        }
        public string Version => "19.1s (LMS Tech)";
        public void Quit() { }
    }

    [Fact]
    public void GetInfo_StartupCallRejected_RetriesUntilReady()
    {
        var originalDelay = AcadRuntime.StartupRetryDelay;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(10);
        try
        {
            AcadRuntime.ProgIdResolver = _ => typeof(object);
            AcadRuntime.CreateComInstance = _ => new StartupRejectApp(3);
            using var rt = new AcadRuntime();
            var info = rt.GetInfo();
            Assert.True(info.Available);
            Assert.Equal("19.1s (LMS Tech)", info.Version);
        }
        finally { AcadRuntime.StartupRetryDelay = originalDelay; }
    }

    [Fact]
    public void GetInfo_StartupRejectionNeverClears_BoundedUnavailable()
    {
        var originalAttempts = AcadRuntime.StartupRetryAttempts;
        var originalDelay = AcadRuntime.StartupRetryDelay;
        AcadRuntime.StartupRetryAttempts = 3;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(10);
        try
        {
            AcadRuntime.ProgIdResolver = _ => typeof(object);
            AcadRuntime.CreateComInstance = _ => new StartupRejectApp(int.MaxValue);
            using var rt = new AcadRuntime();
            var info = rt.GetInfo();
            // 有界重试耗尽→优雅降级 Available=false（不得无限挂起）。
            Assert.False(info.Available);
        }
        finally
        {
            AcadRuntime.StartupRetryAttempts = originalAttempts;
            AcadRuntime.StartupRetryDelay = originalDelay;
        }
    }

    // ---- 真机核定修复（2026-11-24）：消息过滤器双拒绝型有界重试 ----
    // 真机实证（outputs/autocad-verify-20261123/f6-live.txt）：Open DXF 后紧随的 SaveAs
    // 被拒 0x80010001（GetIDsOfNames 层→MissingMemberException），dwRejectType=
    // SERVERCALL_ISHANDLED(0)；旧实现只重试 RETRYLATER(2)→漏掉此形态。钉住判定逻辑。
    [Theory]
    [InlineData(0)] // SERVERCALL_ISHANDLED：拒绝但稍后可能接受（真机 SaveAs 形态）
    [InlineData(2)] // SERVERCALL_RETRYLATER：服务器忙
    public void MessageFilter_Rejection_BothTypes_RetryWithinBound(int rejectType)
    {
        var filter = CreateMessageFilter();
        // 新近调用（tick=现在）→ 返回重试延迟（>0），不得取消。
        int result = InvokeRetryRejectedCall(filter, Environment.TickCount, rejectType);
        Assert.True(result > 0, $"拒绝型 {rejectType} 应有界重试，实际返回 {result}");
    }

    [Fact]
    public void MessageFilter_Rejection_BoundExceeded_Cancels()
    {
        var filter = CreateMessageFilter();
        // 发起 tick 已过去 31s（>30s 上限）→ 取消（-1），拒绝上抛由上层降级。
        int result = InvokeRetryRejectedCall(filter, Environment.TickCount - 31_000, 2);
        Assert.Equal(-1, result);
    }

    private static object CreateMessageFilter()
    {
        var t = typeof(ComMessageFilter).GetNestedType("Filter", BindingFlags.NonPublic)!;
        return Activator.CreateInstance(t)!;
    }

    private static int InvokeRetryRejectedCall(object filter, int tick, int rejectType)
    {
        var m = filter.GetType().GetMethod("RetryRejectedCall")!;
        return (int)m.Invoke(filter, new object[] { IntPtr.Zero, tick, rejectType })!;
    }

    // ---- 真机核定修复（2026-11-24）：Run 调度层应用级忙拒绝有界重试 ----
    // 真机实证（f9-live.txt）：Open 后紧随的 SaveAs 被 AutoCAD IDispatch 以调用结果
    // 形式返回 RPC_E_CALL_REJECTED——消息过滤器（RPC 层）兜不住。Run 层统一重试；
    // 拒绝=调用未执行，重试无副作用重复。非忙错误不得重试（不吞诊断、不放大故障）。

    /// <summary>假文档：前 N 次 SaveAs 抛指定 HRESULT 的 COMException；记录调用次数。</summary>
    public sealed class BusySaveAsDoc
    {
        private int _remaining;
        private readonly int _hresult;
        public int SaveAsCalls;
        public BusySaveAsDoc(int rejects, int hresult) { _remaining = rejects; _hresult = hresult; }
        public void SaveAs(string path)
        {
            SaveAsCalls++;
            if (_remaining > 0) { _remaining--; throw new COMException("忙拒绝模拟", _hresult); }
        }
        public void Close(bool save) { }
    }

    public sealed class BusySaveAsDocuments
    {
        private readonly BusySaveAsDoc _doc;
        public BusySaveAsDocuments(BusySaveAsDoc doc) => _doc = doc;
        public BusySaveAsDoc Open(string path) => _doc;
    }

    public sealed class BusySaveAsApp
    {
        private readonly BusySaveAsDoc _doc;
        public BusySaveAsApp(BusySaveAsDoc doc) => _doc = doc;
        public bool Visible { get; set; }
        public BusySaveAsDocuments Documents => new(_doc);
        public void Quit() { }
    }

    [Fact]
    public void SaveAs_BusyRejected_RetriesUntilAccepted()
    {
        var originalDelay = AcadRuntime.StartupRetryDelay;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(10);
        try
        {
            var doc = new BusySaveAsDoc(3, unchecked((int)0x80010001));
            AcadRuntime.ProgIdResolver = _ => typeof(object);
            AcadRuntime.CreateComInstance = _ => new BusySaveAsApp(doc);
            using var rt = new AcadRuntime();
            rt.Open("fake.dxf");
            rt.SaveAs("out.dwg"); // 前 3 次被拒→第 4 次成功，不得上抛
            Assert.Equal(4, doc.SaveAsCalls);
        }
        finally { AcadRuntime.StartupRetryDelay = originalDelay; }
    }

    [Fact]
    public void SaveAs_NonBusyComFailure_NotRetried()
    {
        var doc = new BusySaveAsDoc(int.MaxValue, unchecked((int)0x8000FFFF));
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => new BusySaveAsApp(doc);
        using var rt = new AcadRuntime();
        rt.Open("fake.dxf");
        var ex = Assert.Throws<CadRuntimeException>(() => rt.SaveAs("out.dwg"));
        Assert.Contains("SaveAs 失败", ex.Message);
        Assert.Equal(1, doc.SaveAsCalls); // 非忙错误一次即止
    }

    /// <summary>假 app：前 N 次 Quit 抛 RPC_E_CALL_REJECTED（模拟退出窗口忙拒绝）。</summary>
    public sealed class BusyQuitApp
    {
        private int _remaining;
        public int QuitCalls;
        public BusyQuitApp(int rejects) { _remaining = rejects; }
        public bool Visible { get; set; }
        public string Version => "19.1s (LMS Tech)";
        public void Quit()
        {
            QuitCalls++;
            if (_remaining > 0) { _remaining--; throw new COMException("忙拒绝模拟", unchecked((int)0x80010001)); }
        }
    }

    [Fact]
    public void Dispose_QuitBusyRejected_RetriesUntilAccepted()
    {
        // 真机实证（f12/f13）：Dispose 内层全吞忙拒绝→Quit 未生效→进程残留→守卫拒绝。
        // 钉住：Quit 忙拒绝必须重试至接受（不得一次即吞）。
        var originalDelay = AcadRuntime.StartupRetryDelay;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(10);
        try
        {
            var app = new BusyQuitApp(2);
            AcadRuntime.ProgIdResolver = _ => typeof(object);
            AcadRuntime.CreateComInstance = _ => app;
            using (var rt = new AcadRuntime()) { rt.GetInfo(); }
            Assert.Equal(3, app.QuitCalls);
        }
        finally { AcadRuntime.StartupRetryDelay = originalDelay; }
    }

    // ---- I2（PR#24 修复波）：重试粒度降单调用 + EnsureBlock 重入补全 + 耗尽边界 ----
    // 整 lambda 忙重试对复合方法（AddX+SetLayer/EnsureBlock 多基元）不成立：后段拒绝→
    // 整段重试→重复实体/静默部分块。钉住：逐基元重试后实体数正确不重复；重入补全；耗尽上抛。

    /// <summary>假实体：Layer 写入前 N 次忙拒绝（模拟复合方法后段拒绝）；记录写入次数。</summary>
    public sealed class BusyLayerEntity
    {
        private int _remaining;
        public int LayerSets;
        public string? LayerValue;
        public BusyLayerEntity(int rejects) { _remaining = rejects; }
        public string Layer
        {
            set
            {
                LayerSets++;
                if (_remaining > 0) { _remaining--; throw new COMException("忙拒绝模拟", unchecked((int)0x80010001)); }
                LayerValue = value;
            }
        }
    }

    /// <summary>假模型空间：AddLine 前 N 次忙拒绝（拒绝=未执行，不产生实体）；记录成功实体数。</summary>
    public sealed class CountingModelSpace
    {
        private int _remaining;
        private readonly BusyLayerEntity _entity;
        public int AddLineAttempts;
        public int EntityCount;
        public CountingModelSpace(int addLineRejects, BusyLayerEntity entity) { _remaining = addLineRejects; _entity = entity; }
        public BusyLayerEntity AddLine(double[] a, double[] b)
        {
            AddLineAttempts++;
            if (_remaining > 0) { _remaining--; throw new COMException("忙拒绝模拟", unchecked((int)0x80010001)); }
            EntityCount++;
            return _entity;
        }
        public int Count => EntityCount;
    }

    /// <summary>假图层集合：Item 恒抛（不存在）；Add 记录。</summary>
    public sealed class FakeLayers
    {
        public List<string> Added { get; } = new();
        public object Item(string name) => throw new COMException("图层不存在 (0x80020006)");
        public void Add(string name) => Added.Add(name);
    }

    /// <summary>假块内实体：Delete 从属块移除（重入补全清除残留通道）。</summary>
    public sealed class FakeBlockEntity
    {
        private readonly FakeBlock _owner;
        public FakeBlockEntity(FakeBlock owner) { _owner = owner; }
        public void Delete() { _owner.DeleteCalls++; _owner.Entities.Remove(this); }
    }

    /// <summary>假块：RejectAfterFirst=true 时首个 AddLine 成功后持续忙拒绝（模拟中途耗尽残留部分块）。</summary>
    public sealed class FakeBlock
    {
        public List<FakeBlockEntity> Entities { get; } = new();
        public bool RejectAfterFirst;
        public int AddLineAttempts;
        public int DeleteCalls;
        public FakeBlock(bool rejectAfterFirst) { RejectAfterFirst = rejectAfterFirst; }
        public int Count => Entities.Count;
        public FakeBlockEntity Item(int index) => Entities[index];
        public FakeBlockEntity AddLine(double[] a, double[] b)
        {
            AddLineAttempts++;
            if (RejectAfterFirst && Entities.Count >= 1)
                throw new COMException("忙拒绝模拟", unchecked((int)0x80010001));
            var e = new FakeBlockEntity(this);
            Entities.Add(e);
            return e;
        }
    }

    /// <summary>假块集合：Add 签名序=(origin, Name)（VendorProfiles.Acad.BlocksAddNameFirst=false 真机核定）。</summary>
    public sealed class FakeBlocks
    {
        private readonly bool _rejectAfterFirst;
        public Dictionary<string, FakeBlock> Map { get; } = new();
        public int AddCalls;
        public FakeBlocks(bool rejectAfterFirst) { _rejectAfterFirst = rejectAfterFirst; }
        public FakeBlock Item(string name) => Map.TryGetValue(name, out var b) ? b : throw new COMException("块不存在");
        public FakeBlock Add(double[] origin, string name) { AddCalls++; var b = new FakeBlock(_rejectAfterFirst); Map[name] = b; return b; }
    }

    public sealed class CompositeDoc
    {
        public CountingModelSpace ModelSpace { get; }
        public FakeLayers Layers { get; } = new();
        public FakeBlocks Blocks { get; }
        public CompositeDoc(CountingModelSpace ms, FakeBlocks blocks) { ModelSpace = ms; Blocks = blocks; }
        public void Close(bool save) { }
    }

    public sealed class CompositeDocuments
    {
        private readonly CompositeDoc _doc;
        public CompositeDocuments(CompositeDoc doc) { _doc = doc; }
        public CompositeDoc Open(string path) => _doc;
    }

    public sealed class CompositeApp
    {
        private readonly CompositeDoc _doc;
        public CompositeApp(CompositeDoc doc) { _doc = doc; }
        public bool Visible { get; set; }
        public CompositeDocuments Documents => new(_doc);
        public void Quit() { }
    }

    private static AcadRuntime CreateCompositeRuntime(CountingModelSpace ms, FakeBlocks blocks)
    {
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => new CompositeApp(new CompositeDoc(ms, blocks));
        var rt = new AcadRuntime();
        rt.Open("fake.dxf");
        return rt;
    }

    [Fact]
    public void AddLine_LayerWriteBusyRejected_NoDuplicateEntity()
    {
        // 后段（SetLayer）忙拒绝→仅重试 Layer 写入，AddLine 不得重复（整 lambda 重试会重复实体）。
        var originalDelay = AcadRuntime.StartupRetryDelay;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(10);
        try
        {
            var entity = new BusyLayerEntity(2);
            var ms = new CountingModelSpace(0, entity);
            using var rt = CreateCompositeRuntime(ms, new FakeBlocks(false));
            rt.AddLine(0, 0, 10, 10, "WALL");
            Assert.Equal(1, ms.EntityCount);          // 实体不重复
            Assert.Equal(1, ms.AddLineAttempts);      // AddLine 仅执行一次
            Assert.Equal(3, entity.LayerSets);        // Layer 写入重试至接受
            Assert.Equal("WALL", entity.LayerValue);
        }
        finally { AcadRuntime.StartupRetryDelay = originalDelay; }
    }

    [Fact]
    public void AddLine_AddCallBusyRejected_RetriesWithoutDuplicate()
    {
        // 前段（AddLine）忙拒绝=调用未执行→重试后实体数正确（拒绝尝试不产生实体）。
        var originalDelay = AcadRuntime.StartupRetryDelay;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(10);
        try
        {
            var ms = new CountingModelSpace(2, new BusyLayerEntity(0));
            using var rt = CreateCompositeRuntime(ms, new FakeBlocks(false));
            rt.AddLine(0, 0, 10, 10, "WALL");
            Assert.Equal(3, ms.AddLineAttempts);
            Assert.Equal(1, ms.EntityCount);
        }
        finally { AcadRuntime.StartupRetryDelay = originalDelay; }
    }

    [Fact]
    public void EnsureBlock_MidBusyExhaustion_ReentryCompletesPartialBlock()
    {
        // 中途忙拒绝耗尽→部分块残留（1/2 基元）；重入不得静默早退——清除残留重建至完整。
        var originalAttempts = AcadRuntime.StartupRetryAttempts;
        var originalDelay = AcadRuntime.StartupRetryDelay;
        AcadRuntime.StartupRetryAttempts = 3;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(1);
        try
        {
            var blocks = new FakeBlocks(rejectAfterFirst: true);
            var ms = new CountingModelSpace(0, new BusyLayerEntity(0));
            using var rt = CreateCompositeRuntime(ms, blocks);
            var prims = new BlockPrimitive[] { new BlockLine(0, 0, 1, 1), new BlockLine(1, 1, 2, 2) };
            var ex = Assert.Throws<CadRuntimeException>(() => rt.EnsureBlock("SYM", prims));
            Assert.Contains("EnsureBlock 失败", ex.Message);
            var partial = blocks.Map["SYM"];
            Assert.Single(partial.Entities);         // 残留部分块
            partial.RejectAfterFirst = false;        // 忙窗口过去
            rt.EnsureBlock("SYM", prims);            // 重入补全
            Assert.Equal(2, partial.Entities.Count); // 基元完整不重复
            Assert.Equal(1, partial.DeleteCalls);    // 残留被清除
            Assert.Equal(1, blocks.AddCalls);        // 块定义复用，不新建
            Assert.Equal(6, partial.AddLineAttempts); // 1 成功 + 3 耗尽 + 2 重建
        }
        finally
        {
            AcadRuntime.StartupRetryAttempts = originalAttempts;
            AcadRuntime.StartupRetryDelay = originalDelay;
        }
    }

    [Fact]
    public void EnsureBlock_ExistingComplete_ReusedIdempotent()
    {
        // 完整块重入→复用（幂等保持，不清除不重建）。
        var blocks = new FakeBlocks(rejectAfterFirst: false);
        var ms = new CountingModelSpace(0, new BusyLayerEntity(0));
        using var rt = CreateCompositeRuntime(ms, blocks);
        var prims = new BlockPrimitive[] { new BlockLine(0, 0, 1, 1), new BlockLine(1, 1, 2, 2) };
        rt.EnsureBlock("SYM", prims);
        rt.EnsureBlock("SYM", prims);
        var block = blocks.Map["SYM"];
        Assert.Equal(2, block.Entities.Count);
        Assert.Equal(2, block.AddLineAttempts); // 第二次未追加
        Assert.Equal(0, block.DeleteCalls);
        Assert.Equal(1, blocks.AddCalls);
    }

    [Fact]
    public void EnsureBlock_PreexistingUserBlock_CountMismatch_ReusedNoDelete()
    {
        // 重名碰撞守卫（复审微修复波）：预存用户块（本会话未经 EnsureBlock 创建）count 与
        // 期望不一致→复用早退（恢复旧非破坏行为），不 Delete 不重建——skill 符号名撞用户
        // 自有块（如 "DOOR"）不得毁用户内容。
        var blocks = new FakeBlocks(rejectAfterFirst: false);
        var userBlock = new FakeBlock(false);
        userBlock.AddLine(new[] { 0.0, 0.0, 0.0 }, new[] { 9.0, 9.0, 0.0 }); // 用户自有内容 1 实体
        blocks.Map["DOOR"] = userBlock;
        var ms = new CountingModelSpace(0, new BusyLayerEntity(0));
        using var rt = CreateCompositeRuntime(ms, blocks);
        var prims = new BlockPrimitive[] { new BlockLine(0, 0, 1, 1), new BlockLine(1, 1, 2, 2) };
        rt.EnsureBlock("DOOR", prims);             // count 1≠2，但非本方创建→复用
        Assert.Equal(1, userBlock.Entities.Count); // 用户内容原样保留
        Assert.Equal(0, userBlock.DeleteCalls);    // 绝不 Delete
        Assert.Equal(1, userBlock.AddLineAttempts); // 未追加基元
        Assert.Equal(0, blocks.AddCalls);           // 未新建块定义
        rt.EnsureBlock("door", prims);             // 块名大小写不敏感（OrdinalIgnoreCase 同口径）
        Assert.Equal(0, userBlock.DeleteCalls);
        Assert.Equal(1, userBlock.Entities.Count);
    }

    /// <summary>假应用：逐次 Open 返回不同假文档（钉住 Open 清空本方创建集合的文档会话口径）。</summary>
    public sealed class SwitchingApp
    {
        private readonly Queue<CompositeDoc> _docs;
        public SwitchingApp(params CompositeDoc[] docs) { _docs = new Queue<CompositeDoc>(docs); }
        public bool Visible { get; set; }
        public SwitchingApp Documents => this;
        public CompositeDoc Open(string path) => _docs.Dequeue();
        public void Quit() { }
    }

    [Fact]
    public void EnsureBlock_DocSwitch_SameNamePreexisting_ReusedNoDelete()
    {
        // Open 换文档→本方创建集合清空：前一文档本方创建的 "SYM" 在新文档是预存块→复用不 Delete。
        var doc1 = new CompositeDoc(new CountingModelSpace(0, new BusyLayerEntity(0)), new FakeBlocks(false));
        var blocks2 = new FakeBlocks(false);
        var preexisting = new FakeBlock(false);
        preexisting.AddLine(new[] { 0.0, 0.0, 0.0 }, new[] { 5.0, 5.0, 0.0 });
        blocks2.Map["SYM"] = preexisting;
        var doc2 = new CompositeDoc(new CountingModelSpace(0, new BusyLayerEntity(0)), blocks2);
        AcadRuntime.ProgIdResolver = _ => typeof(object);
        AcadRuntime.CreateComInstance = _ => new SwitchingApp(doc1, doc2);
        using var rt = new AcadRuntime();
        rt.Open("a.dwg");
        var prims = new BlockPrimitive[] { new BlockLine(0, 0, 1, 1), new BlockLine(1, 1, 2, 2) };
        rt.EnsureBlock("SYM", prims);   // 文档 1 本方创建（2 基元）
        rt.Open("b.dwg");
        rt.EnsureBlock("SYM", prims);   // 文档 2 预存同名（1 实体≠2）→复用非破坏
        Assert.Equal(1, preexisting.Entities.Count);
        Assert.Equal(0, preexisting.DeleteCalls);
        Assert.Equal(0, blocks2.AddCalls);
    }

    [Fact]
    public void Restart_QuitBusyExhaustion_ThrowsBounded()
    {
        // M3 耗尽边界：Quit 持续忙拒绝→有界重试耗尽后上抛（不得静默吞掉致进程残留无诊断）。
        var originalAttempts = AcadRuntime.StartupRetryAttempts;
        var originalDelay = AcadRuntime.StartupRetryDelay;
        AcadRuntime.StartupRetryAttempts = 3;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(1);
        try
        {
            var app = new BusyQuitApp(int.MaxValue);
            AcadRuntime.ProgIdResolver = _ => typeof(object);
            AcadRuntime.CreateComInstance = _ => app;
            using var rt = new AcadRuntime();
            rt.GetInfo();
            Assert.Throws<COMException>(() => rt.Restart());
            Assert.Equal(3, app.QuitCalls); // 有界（=StartupRetryAttempts），非一次即吞非无限
        }
        finally
        {
            AcadRuntime.StartupRetryAttempts = originalAttempts;
            AcadRuntime.StartupRetryDelay = originalDelay;
        }
    }

    [Fact]
    public void Dispose_QuitBusyExhaustion_BoundedAttemptsNoThrow()
    {
        // M3 耗尽边界：Dispose 内 RetryBusy 耗尽上抛→外层 best-effort catch 兜底（Dispose 不抛），
        // 但尝试次数必须有界（=StartupRetryAttempts）——钉住不静默一次即吞、不无限挂起。
        var originalAttempts = AcadRuntime.StartupRetryAttempts;
        var originalDelay = AcadRuntime.StartupRetryDelay;
        AcadRuntime.StartupRetryAttempts = 3;
        AcadRuntime.StartupRetryDelay = TimeSpan.FromMilliseconds(1);
        try
        {
            var app = new BusyQuitApp(int.MaxValue);
            AcadRuntime.ProgIdResolver = _ => typeof(object);
            AcadRuntime.CreateComInstance = _ => app;
            using (var rt = new AcadRuntime()) { rt.GetInfo(); }
            Assert.Equal(3, app.QuitCalls);
        }
        finally
        {
            AcadRuntime.StartupRetryAttempts = originalAttempts;
            AcadRuntime.StartupRetryDelay = originalDelay;
        }
    }
}
