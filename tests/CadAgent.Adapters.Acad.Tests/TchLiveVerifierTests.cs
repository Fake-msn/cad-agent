using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CadAgent.Core.Cad;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tests.Tarch;
using CadAgent.Data.Writeback;
using CSMath;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// 写回 P1 Task 7：门禁③（真机验证门）单元测试。
/// 全部经 seam 注入假会话/假弹框探针，<b>不碰真机</b>（不激活 COM、不启停任何 acad 进程）。
/// 判据：
/// - 不可用运行时 → Verified=false 且 Blocked=true（门禁不降级：未验证即阻断）；
/// - 检出修复框 → Blocked=true；
/// - 计数守恒（与文件自身基线一致）→ Verified=true；计数不符 → Blocked=true；
/// - Open 抛异常 / 超 deadline → Blocked=true；
/// - 服务层注入门禁③：Blocked → Ok=false + Reason 含「门禁③」+ 不产出输出文件；
///   Verified → Ok=true + 输出存在；不注入（既有两参调用）行为不变。
/// 真机路径见 <see cref="TchLiveVerifierRealAutoCadTests"/>（SkippableFact + 守卫链）。
/// </summary>
public class TchLiveVerifierTests : IDisposable
{
    private readonly Func<TchLiveVerifier.ITchLiveCadSession> _origFactory = TchLiveVerifier.SessionFactory;
    private readonly Func<int, IReadOnlyList<string>> _origProbe = TchLiveVerifier.RepairDialogProbe;
    private readonly Func<string, TchLiveBaseline?> _origBaseline = TchLiveVerifier.BaselineReader;
    private readonly TimeSpan _origPoll = TchLiveVerifier.PollInterval;

    public void Dispose()
    {
        TchLiveVerifier.SessionFactory = _origFactory;
        TchLiveVerifier.RepairDialogProbe = _origProbe;
        TchLiveVerifier.BaselineReader = _origBaseline;
        TchLiveVerifier.PollInterval = _origPoll;
    }

    // —— 假会话（不碰真机） ——

    private sealed class FakeSession : TchLiveVerifier.ITchLiveCadSession
    {
        public bool IsAvailable { get; init; } = true;
        public string UnavailableReason { get; init; } = "注入：运行时不可用";
        public int ProcessId { get; init; } = 4242;
        public int Count { get; init; }
        public Exception? OpenThrows { get; init; }
        public ManualResetEventSlim? OpenGate { get; init; }
        public Func<IReadOnlyList<ulong>, IReadOnlyList<ulong>> Resolve { get; init; } = handles => handles;

        public bool OwnInstanceStopped { get; init; } = true;

        public bool OpenCalled { get; private set; }
        public bool CloseCalled { get; private set; }
        public bool Disposed { get; private set; }

        public void Open(string dwgPath)
        {
            OpenCalled = true;
            OpenGate?.Wait();
            if (OpenThrows is not null)
                throw OpenThrows;
        }

        public int EntityCount() => Count;

        public IReadOnlyList<ulong> ResolveHandles(IReadOnlyList<ulong> handles) => this.Resolve(handles);

        public void Close() => CloseCalled = true;

        public void Dispose() => Disposed = true;
    }

    /// <summary>记录生命周期的假会话：用于钉住「超时收口必须等 Open 返回后再 Close/Dispose」。</summary>
    private sealed class OrderedFakeSession : TchLiveVerifier.ITchLiveCadSession
    {
        private readonly List<string> _events;
        private readonly object _sync;
        private readonly ManualResetEventSlim _gate;

        public OrderedFakeSession(List<string> events, object sync, ManualResetEventSlim gate)
        {
            _events = events;
            _sync = sync;
            _gate = gate;
        }

        public bool IsAvailable => true;
        public string UnavailableReason => "";
        public int ProcessId => 4242;
        public int Count { get; init; } = 5;
        public bool OwnInstanceStopped { get; init; } = true;

        public bool OpenStarted { get; private set; }
        public bool OpenEnded { get; private set; }
        public bool CloseCalled { get; private set; }
        public bool Disposed { get; private set; }
        public ManualResetEventSlim CleanupDone { get; } = new(false);

        public void Open(string dwgPath)
        {
            Record("open-start");
            OpenStarted = true;
            _gate.Wait();
            OpenEnded = true;
            Record("open-end");
        }

        public int EntityCount() => Count;

        public IReadOnlyList<ulong> ResolveHandles(IReadOnlyList<ulong> handles) => handles;

        public void Close()
        {
            CloseCalled = true;
            Record("close");
        }

        public void Dispose()
        {
            Disposed = true;
            Record("dispose");
            CleanupDone.Set();
        }

        private void Record(string evt)
        {
            lock (_sync)
                _events.Add(evt);
        }
    }

    // 门禁③ 判据 3（句柄抽样）：默认假会话把抽样句柄原样解析回来（全命中）
    private static readonly ulong[] SampleHandles = { 0x10, 0x20 };

    private FakeSession? _session;

    private string SetupSeams(TchLiveVerifier.ITchLiveCadSession session, TchLiveBaseline? baseline, Func<int, IReadOnlyList<string>>? probe = null)
    {
        _session = session as FakeSession;
        TchLiveVerifier.SessionFactory = () => session;
        TchLiveVerifier.BaselineReader = _ => baseline;
        TchLiveVerifier.RepairDialogProbe = probe ?? (_ => Array.Empty<string>());
        TchLiveVerifier.PollInterval = TimeSpan.FromMilliseconds(20);
        return TempFile();
    }

    private static string TempFile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"tch-live-gate-{Guid.NewGuid():N}.dwg");
        File.WriteAllBytes(path, new byte[] { 0x41 });
        return path;
    }

    // —— 验真门单元用例 ——

    /// <summary>brief Step 1：注入不可用运行时 → Verified=false 且 Blocked=true（未验证即阻断）。</summary>
    [Fact]
    public void Verify_NoRuntime_ReturnsBlockedUnverified()
    {
        var fake = new FakeSession { IsAvailable = false, UnavailableReason = "注入：本机无 AutoCAD 运行时" };
        string dwg = SetupSeams(fake, new TchLiveBaseline(3, 1) { SampledHandles = SampleHandles });
        try
        {
            TchLiveVerdict verdict = TchLiveVerifier.Verify(dwg, TimeSpan.FromSeconds(5));

            Assert.False(verdict.Verified);
            Assert.True(verdict.Blocked);
            Assert.Null(verdict.EntityCount);
            Assert.Contains(verdict.Notes, n => n.Contains("不可用", StringComparison.Ordinal));
            Assert.False(fake.OpenCalled, "运行时不可用时不得尝试打开图纸");
        }
        finally
        {
            File.Delete(dwg);
        }
    }

    /// <summary>brief Step 1：注入「发现修复框」→ Blocked=true（不得记为通过）。</summary>
    [Fact]
    public void Verify_RepairDialogDetected_ReturnsBlocked()
    {
        var fake = new FakeSession { ProcessId = 4242, Count = 7 };
        string dwg = SetupSeams(
            fake,
            new TchLiveBaseline(7, 2) { SampledHandles = SampleHandles },
            pid => pid == 4242 ? new[] { "AutoCAD 2017 - 图形修复管理器" } : Array.Empty<string>());
        try
        {
            TchLiveVerdict verdict = TchLiveVerifier.Verify(dwg, TimeSpan.FromSeconds(5));

            Assert.False(verdict.Verified);
            Assert.True(verdict.Blocked);
            Assert.Contains(verdict.Notes, n => n.Contains("修复", StringComparison.Ordinal));
            Assert.Contains(verdict.Notes, n => n.Contains("图形修复管理器", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(dwg);
        }
    }

    /// <summary>正对照：打开无修复框且计数守恒 → Verified=true 且不阻断，Close/Dispose 收口。</summary>
    [Fact]
    public void Verify_CountsPreserved_ReturnsVerified()
    {
        var fake = new FakeSession { Count = 5 };
        string dwg = SetupSeams(fake, new TchLiveBaseline(5, 2) { SampledHandles = SampleHandles });
        try
        {
            TchLiveVerdict verdict = TchLiveVerifier.Verify(dwg, TimeSpan.FromSeconds(5));

            Assert.True(verdict.Verified, string.Join("；", verdict.Notes));
            Assert.False(verdict.Blocked);
            Assert.Equal(5, verdict.EntityCount);
            Assert.True(fake.OpenCalled);
            Assert.True(fake.CloseCalled, "验证后须 Close（不存盘）");
            Assert.True(fake.Disposed, "验证后须释放运行时会话");
        }
        finally
        {
            File.Delete(dwg);
        }
    }

    /// <summary>
    /// T9 复审 I-3：收尾**必须可验证**——本方 AutoCAD 实例未能停止时，
    /// 即使三项判据全过也不得记为通过（<c>OwnInstanceStopped</c> 此前无任何生产消费方，
    /// 真机流程里「未能停止」依旧静默）。
    /// </summary>
    [Fact]
    public void Verify_OwnInstanceNotStopped_DowngradesToBlocked()
    {
        var fake = new FakeSession { Count = 5, OwnInstanceStopped = false };
        string dwg = SetupSeams(fake, new TchLiveBaseline(5, 2) { SampledHandles = SampleHandles });
        try
        {
            TchLiveVerdict verdict = TchLiveVerifier.Verify(dwg, TimeSpan.FromSeconds(5));

            Assert.False(verdict.Verified, "本方实例未能停止时绝不得记为通过");
            Assert.True(verdict.Blocked);
            Assert.Contains(verdict.Notes, n => n.Contains("未能停止", StringComparison.Ordinal));
            Assert.True(fake.Disposed, "收尾必须真的发生过（判定在收尾之后）");
        }
        finally
        {
            File.Delete(dwg);
        }
    }

    /// <summary>T9 复审 I-3 正对照：本方实例已确认停止 → 判定不受影响（仍可通过）。</summary>
    [Fact]
    public void Verify_OwnInstanceStopped_KeepsVerified()
    {
        var fake = new FakeSession { Count = 5, OwnInstanceStopped = true };
        string dwg = SetupSeams(fake, new TchLiveBaseline(5, 2) { SampledHandles = SampleHandles });
        try
        {
            TchLiveVerdict verdict = TchLiveVerifier.Verify(dwg, TimeSpan.FromSeconds(5));

            Assert.True(verdict.Verified, string.Join("；", verdict.Notes));
            Assert.False(verdict.Blocked);
            Assert.DoesNotContain(verdict.Notes, n => n.Contains("未能停止", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(dwg);
        }
    }

    /// <summary>计数不符（AutoCAD 模型空间计数 ≠ 文件基线）→ Blocked=true。</summary>
    [Fact]
    public void Verify_CountMismatch_ReturnsBlocked()    {
        var fake = new FakeSession { Count = 4 };
        string dwg = SetupSeams(fake, new TchLiveBaseline(5, 2) { SampledHandles = SampleHandles });
        try
        {
            TchLiveVerdict verdict = TchLiveVerifier.Verify(dwg, TimeSpan.FromSeconds(5));

            Assert.False(verdict.Verified);
            Assert.True(verdict.Blocked);
            Assert.Contains(verdict.Notes, n => n.Contains("计数", StringComparison.Ordinal));
            Assert.True(fake.CloseCalled);
            Assert.True(fake.Disposed);
        }
        finally
        {
            File.Delete(dwg);
        }
    }

    /// <summary>Open 抛异常（如既有 AutoCAD 实例守卫/COM 激活失败）→ 未验证 + 阻断，异常消息入 Notes。</summary>
    [Fact]
    public void Verify_OpenThrows_ReturnsBlockedUnverified()
    {
        var fake = new FakeSession
        {
            OpenThrows = new InvalidOperationException("检测到已有 AutoCAD 进程：请关闭已有 AutoCAD 后重试"),
        };
        string dwg = SetupSeams(fake, new TchLiveBaseline(5, 2) { SampledHandles = SampleHandles });
        try
        {
            TchLiveVerdict verdict = TchLiveVerifier.Verify(dwg, TimeSpan.FromSeconds(5));

            Assert.False(verdict.Verified);
            Assert.True(verdict.Blocked);
            Assert.Contains(verdict.Notes, n => n.Contains("已有 AutoCAD 进程", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(dwg);
        }
    }

    /// <summary>Open 超过 deadline 未返回（弹框/授权阻塞）→ 按未验证阻断，且验证调用及时返回不挂死。</summary>
    [Fact]
    public void Verify_OpenExceedsDeadline_ReturnsBlocked()
    {
        using var gate = new ManualResetEventSlim(false);
        var fake = new FakeSession { OpenGate = gate };
        string dwg = SetupSeams(fake, new TchLiveBaseline(5, 2) { SampledHandles = SampleHandles });
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            TchLiveVerdict verdict = TchLiveVerifier.Verify(dwg, TimeSpan.FromMilliseconds(200));
            sw.Stop();

            Assert.False(verdict.Verified);
            Assert.True(verdict.Blocked);
            Assert.Contains(verdict.Notes, n => n.Contains("超时", StringComparison.Ordinal));
            Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"deadline 语义失效：Verify 耗时 {sw.Elapsed}");
        }
        finally
        {
            gate.Set();
            File.Delete(dwg);
        }
    }

    /// <summary>
    /// 修复框探针持续抛异常（如窗口枚举被拒绝）→ 判据 1 从未被观测，不得以「没记录=没弹框」放行：
    /// Verified=false 且 Blocked=true（即使计数守恒）。
    /// </summary>
    [Fact]
    public void Verify_ProbeThrowsConsistently_ReturnsBlocked()
    {
        var fake = new FakeSession { ProcessId = 4242, Count = 5 };
        string dwg = SetupSeams(
            fake,
            new TchLiveBaseline(5, 2) { SampledHandles = SampleHandles },
            _ => throw new InvalidOperationException("EnumWindows 拒绝访问"));
        try
        {
            TchLiveVerdict verdict = TchLiveVerifier.Verify(dwg, TimeSpan.FromSeconds(5));

            Assert.False(verdict.Verified);
            Assert.True(verdict.Blocked);
            Assert.Null(verdict.EntityCount);
            Assert.Contains(verdict.Notes, n => n.Contains("探针", StringComparison.Ordinal));
            Assert.Contains(verdict.Notes, n => n.Contains("拒绝访问", StringComparison.Ordinal));
            Assert.True(fake.CloseCalled);
            Assert.True(fake.Disposed);
        }
        finally
        {
            File.Delete(dwg);
        }
    }

    /// <summary>
    /// 每轮 ProcessId≤0（进程不可判定/未就绪）→ 探针从未有效观测 → Blocked=true（即使计数守恒）。
    /// </summary>
    [Fact]
    public void Verify_ProcessIdNeverIdentified_ReturnsBlocked()
    {
        var fake = new FakeSession { ProcessId = 0, Count = 5 };
        string dwg = SetupSeams(fake, new TchLiveBaseline(5, 2) { SampledHandles = SampleHandles });
        try
        {
            TchLiveVerdict verdict = TchLiveVerifier.Verify(dwg, TimeSpan.FromSeconds(5));

            Assert.False(verdict.Verified);
            Assert.True(verdict.Blocked);
            Assert.Null(verdict.EntityCount);
            Assert.Contains(verdict.Notes, n => n.Contains("有效观测", StringComparison.Ordinal));
            Assert.Contains(verdict.Notes, n => n.Contains("观测证据", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(dwg);
        }
    }

    /// <summary>
    /// 超时路径不得与进行中的 Open 竞态收口：Verify 返回 Blocked 时 Open 仍未返回，Close/Dispose
    /// 必须延后到 Open 返回之后（顺序 open-start → open-end → close → dispose），
    /// 否则延迟 Open 会另起运行时打开图纸并泄漏 AutoCAD 进程。
    /// </summary>
    [Fact]
    public void Verify_OpenTimeout_CleanupDeferredUntilOpenReturns_NoLateOpenAfterClose()
    {
        using var gate = new ManualResetEventSlim(false);
        var events = new List<string>();
        var sync = new object();
        var ordered = new OrderedFakeSession(events, sync, gate);
        string dwg = SetupSeams(ordered, new TchLiveBaseline(5, 2) { SampledHandles = SampleHandles });
        try
        {
            TchLiveVerdict verdict = TchLiveVerifier.Verify(dwg, TimeSpan.FromMilliseconds(150));

            Assert.False(verdict.Verified);
            Assert.True(verdict.Blocked);
            Assert.Contains(verdict.Notes, n => n.Contains("超时", StringComparison.Ordinal));
            // Open 仍阻塞：收口不得抢先 Close/Dispose（否则造成 Close 后仍有 Open 迟到）。
            Assert.False(ordered.CloseCalled, "Open 未返回前不得 Close");
            Assert.False(ordered.Disposed, "Open 未返回前不得 Dispose");

            gate.Set(); // 放行 Open
            Assert.True(ordered.CleanupDone.Wait(TimeSpan.FromSeconds(5)), "Open 返回后收口应在后台完成");

            Assert.True(ordered.OpenStarted);
            Assert.True(ordered.OpenEnded);
            Assert.True(ordered.CloseCalled);
            Assert.True(ordered.Disposed);
            lock (sync)
            {
                Assert.Equal(
                    new[] { "open-start", "open-end", "close", "dispose" },
                    events.ToArray());
            }
        }
        finally
        {
            gate.Set();
            File.Delete(dwg);
        }
    }

    /// <summary>
    /// 真机会话生命周期守卫：Close/Dispose 之后到达的延迟 Open 被拒绝（不触达 COM、不另起运行时）。
    /// </summary>
    [Fact]
    public void AcadLiveSession_OpenAfterCloseOrDispose_IsRejected()
    {
        string dwg = Path.Combine(Path.GetTempPath(), $"tch-live-never-{Guid.NewGuid():N}.dwg");

        var closed = new TchLiveVerifier.AcadLiveSession();
        closed.Close();
        CadRuntimeException closeEx = Assert.Throws<CadRuntimeException>(() => closed.Open(dwg));
        Assert.Contains("关闭", closeEx.Message, StringComparison.Ordinal);
        closed.Dispose(); // 幂等

        var disposed = new TchLiveVerifier.AcadLiveSession();
        disposed.Dispose();
        CadRuntimeException disposeEx = Assert.Throws<CadRuntimeException>(() => disposed.Open(dwg));
        Assert.Contains("关闭", disposeEx.Message, StringComparison.Ordinal);
    }

    // —— 服务层：注入门禁③ ——

    private static string SyntheticDwg()
    {
        string path = Path.Combine(Path.GetTempPath(), $"tch-live-svc-{Guid.NewGuid():N}.dwg");
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1018;
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0) });
        using (var fs = File.Create(path))
            new DwgWriter(fs, doc).Write();
        return path;
    }

    /// <summary>注入 Blocked 门禁③ → WriteIdentity（带 gate 重载）Ok=false、Reason 含门禁③、不产出输出文件。</summary>
    [Fact]
    public void WriteIdentity_LiveGateBlocked_FailsClosed_NoOutputFile()
    {
        string src = SyntheticDwg();
        string output = Path.Combine(Path.GetTempPath(), $"tch-live-out-{Guid.NewGuid():N}.dwg");
        int calls = 0;
        string? seenPath = null;
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(src, output, path =>
            {
                calls++;
                seenPath = path;
                return TchLiveVerdict.Failed(new[] { "真机修复框检出：AutoCAD 2017 - 图形修复管理器" }, null);
            });

            Assert.False(outcome.Ok);
            Assert.Contains("门禁③", outcome.Reason!, StringComparison.Ordinal);
            Assert.Equal(1, calls);
            Assert.NotNull(seenPath);
            Assert.False(File.Exists(output), "门禁③ 阻断时不得产出输出文件");
        }
        finally
        {
            if (File.Exists(output)) File.Delete(output);
            File.Delete(src);
        }
    }

    /// <summary>注入 Verified 门禁③ → Ok=true 且输出文件存在；门禁看到的是即将交付的临时输出（存在）。</summary>
    [Fact]
    public void WriteIdentity_LiveGateVerified_Succeeds_OutputExists()
    {
        string src = SyntheticDwg();
        string output = Path.Combine(Path.GetTempPath(), $"tch-live-out-{Guid.NewGuid():N}.dwg");
        int calls = 0;
        bool seenExists = false;
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(src, output, path =>
            {
                calls++;
                seenExists = File.Exists(path);
                return TchLiveVerdict.Passed(1, new[] { "注入：真机打开无修复框，计数守恒" });
            });

            Assert.True(outcome.Ok, outcome.Reason);
            Assert.Equal(1, calls);
            Assert.True(seenExists, "门禁③ 须在临时输出落定后、File.Move 之前判定");
            Assert.True(File.Exists(output), "通过全部门禁必须产出输出文件");
        }
        finally
        {
            if (File.Exists(output)) File.Delete(output);
            File.Delete(src);
        }
    }

    /// <summary>不注入门禁③（既有两参调用）行为不变：不调用真机、正常产出。</summary>
    [Fact]
    public void WriteIdentity_NoLiveGate_BehaviorUnchanged()
    {
        string src = SyntheticDwg();
        string output = Path.Combine(Path.GetTempPath(), $"tch-live-out-{Guid.NewGuid():N}.dwg");
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(src, output);

            Assert.True(outcome.Ok, outcome.Reason);
            Assert.True(File.Exists(output));
        }
        finally
        {
            if (File.Exists(output)) File.Delete(output);
            File.Delete(src);
        }
    }

    private static TchWritebackPlan? FindOriginXPlan(string dwgPath)
    {
        using var reader = new DwgReader(dwgPath);
        reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
        reader.Read();
        foreach (TchRawPayload p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_DIMENSION2", StringComparison.OrdinalIgnoreCase))
                continue;
            byte[]? main = p.ClassBytes is { Length: > 0 } c ? c : p.RawBytes;
            if (main is null || main.Length == 0 || p.TextBytes is { Length: > 0 })
                continue;
            TchDim2V5Result? v5 = TchDim2V5Decoder.Decode(main);
            if (v5 is null)
                continue;
            IReadOnlyList<TchFieldSpan> spans = TchFieldTrace.FromV5(v5, main);
            if (spans.Any(s => s.Field == "origin.x" && s.Selector == 0))
            {
                return new TchWritebackPlan(
                    p.Handle.ToString("X"), new[] { new TchFieldEdit("origin.x", 0, v5.Origin.X + 1.0) });
            }
        }
        return null;
    }

    /// <summary>WriteWithPlan（带 gate 重载）：门禁③ 阻断 → Ok=false + Reason 含门禁③ + 不产出输出文件。</summary>
    [SkippableFact]
    public void WriteWithPlan_LiveGateBlocked_FailsClosed_NoOutputFile()
    {
        string? src = TarchSpecimens.ArchS3();
        Skip.If(src is null, "标本不在场");
        TchWritebackPlan? plan = FindOriginXPlan(src!);
        Skip.If(plan is null, "s3 上找不到含可改 origin.x 的 dim2 载荷");

        string tmpSrc = Path.Combine(Path.GetTempPath(), $"tch-live-src-{Guid.NewGuid():N}.dwg");
        string tmpOut = Path.Combine(Path.GetTempPath(), $"tch-live-out-{Guid.NewGuid():N}.dwg");
        File.Copy(src!, tmpSrc);
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteWithPlan(
                tmpSrc, tmpOut, new[] { plan! },
                _ => TchLiveVerdict.Failed(new[] { "注入：真机打开弹出修复框" }, null));

            Assert.False(outcome.Ok);
            Assert.Contains("门禁③", outcome.Reason!, StringComparison.Ordinal);
            Assert.False(File.Exists(tmpOut), "门禁③ 阻断时不得产出输出文件");
        }
        finally
        {
            File.Delete(tmpSrc);
            if (File.Exists(tmpOut)) File.Delete(tmpOut);
        }
    }

    // —— 判据补强：句柄抽样对账（天正对象/常规实体句柄必须在真机文档中可解析）——

    [Fact]
    public void Verify_SampledHandlesAllResolved_Passes()
    {
        var fake = new FakeSession { Count = 5 };
        string dwg = SetupSeams(fake, new TchLiveBaseline(5, 2) { SampledHandles = new ulong[] { 0x10, 0x20 } });

        TchLiveVerdict verdict = TchLiveVerifier.Verify(dwg, TimeSpan.FromSeconds(5));

        Assert.True(verdict.Verified, string.Join("；", verdict.Notes));
        Assert.Contains(verdict.Notes, n => n.Contains("句柄抽样对账", StringComparison.Ordinal));
        Assert.Contains(verdict.Notes, n => n.Contains("2/2", StringComparison.Ordinal));
    }

    [Fact]
    public void Verify_SampledHandleMissing_FailsClosed()
    {
        var fake = new FakeSession
        {
            Count = 5,
            Resolve = handles => handles.Where(h => h != 0x20UL).ToArray(),
        };
        string dwg = SetupSeams(fake, new TchLiveBaseline(5, 2) { SampledHandles = new ulong[] { 0x10, 0x20 } });

        TchLiveVerdict verdict = TchLiveVerifier.Verify(dwg, TimeSpan.FromSeconds(5));

        Assert.False(verdict.Verified);
        Assert.True(verdict.Blocked);
        Assert.Contains(verdict.Notes, n => n.Contains("句柄抽样缺失", StringComparison.Ordinal));
        Assert.Contains(verdict.Notes, n => n.Contains("20", StringComparison.Ordinal));
    }

    /// <summary>判据 3 fail-closed：基线有实体但未提供句柄抽样 → 无法逐对象对账，按未验证阻断。</summary>
    [Fact]
    public void Verify_EmptySampledHandlesWithEntities_FailsClosed()
    {
        var fake = new FakeSession { Count = 5 };
        string dwg = SetupSeams(fake, new TchLiveBaseline(5, 2));

        TchLiveVerdict verdict = TchLiveVerifier.Verify(dwg, TimeSpan.FromSeconds(5));

        Assert.False(verdict.Verified);
        Assert.True(verdict.Blocked);
        Assert.Contains(verdict.Notes, n => n.Contains("句柄抽样", StringComparison.Ordinal));
    }

    /// <summary>空文档（基线 0 实体）→ 无句柄可抽，不因抽样为空阻断。</summary>
    [Fact]
    public void Verify_EmptySampledHandlesWithZeroEntities_Passes()
    {
        var fake = new FakeSession { Count = 0 };
        string dwg = SetupSeams(fake, new TchLiveBaseline(0, 0));

        TchLiveVerdict verdict = TchLiveVerifier.Verify(dwg, TimeSpan.FromSeconds(5));

        Assert.True(verdict.Verified, string.Join("；", verdict.Notes));
    }

    /// <summary>默认基线必须给出非空句柄抽样（含天正 UnknownEntity 与常规实体），且全部来自模型空间。</summary>
    [SkippableFact]
    public void DefaultBaselineReader_SamplesModelSpaceHandles_IncludingUnknownEntities()
    {
        string? src = TarchSpecimens.ArchS1();
        Skip.If(src is null, "标本不在场");

        TchLiveBaseline? baseline = TchLiveVerifier.DefaultBaselineReader(src!);

        Assert.NotNull(baseline);
        Assert.NotEmpty(baseline!.SampledHandles);
        Assert.True(baseline.SampledHandles.Count <= 64);

        using var reader = new DwgReader(src!);
        reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
        CadDocument doc = reader.Read();
        var modelHandles = new HashSet<ulong>(doc.Entities.Select(e => e.Handle));
        var unknownHandles = new HashSet<ulong>(doc.Entities.OfType<UnknownEntity>().Select(e => e.Handle));
        Assert.All(baseline.SampledHandles, h => Assert.Contains(h, modelHandles));
        Assert.Contains(baseline.SampledHandles, h => unknownHandles.Contains(h));
    }

    // —— G3-11 s1 交付取证：非真机路径（零 COM、绝不启停任何 CAD 进程） ——

    /// <summary>
    /// s1 门禁③ 假会话：<see cref="Open"/> 时用我方读侧（<see cref="TchLiveVerifier.DefaultBaselineReader"/>，零 COM）
    /// 从**待验证 DWG 自身**取真实文件基线，再按真机语义回放「模型空间计数」与「抽样句柄逐个可解析」。
    /// <see cref="CountOffset"/> 用于制造计数不符（负向）。不激活 COM、不启停任何进程。
    /// </summary>
    private sealed class BaselineEchoSession : TchLiveVerifier.ITchLiveCadSession
    {
        private TchLiveBaseline? _baseline;

        public int CountOffset { get; init; }

        public bool IsAvailable => true;

        public string UnavailableReason => string.Empty;

        public int ProcessId => 4242;

        public bool OwnInstanceStopped { get; init; } = true;

        public bool OpenCalled { get; private set; }

        public bool CloseCalled { get; private set; }

        public bool Disposed { get; private set; }

        public void Open(string dwgPath)
        {
            OpenCalled = true;
            _baseline = TchLiveVerifier.DefaultBaselineReader(dwgPath)
                ?? throw new InvalidOperationException("注入：无法建立文件基线");
        }

        public int EntityCount() => _baseline!.EntityCount + CountOffset;

        public IReadOnlyList<ulong> ResolveHandles(IReadOnlyList<ulong> handles) => handles;

        public void Close() => CloseCalled = true;

        public void Dispose() => Disposed = true;
    }

    /// <summary>把门禁③ 的三个缝换成假会话 + 真实文件基线（我方读侧，零 COM）；Dispose 由测试类还原。</summary>
    private static BaselineEchoSession SetupBaselineEchoSeams(int countOffset = 0)
    {
        var session = new BaselineEchoSession { CountOffset = countOffset };
        TchLiveVerifier.SessionFactory = () => session;
        TchLiveVerifier.BaselineReader = TchLiveVerifier.DefaultBaselineReader;
        TchLiveVerifier.RepairDialogProbe = _ => Array.Empty<string>();
        TchLiveVerifier.PollInterval = TimeSpan.FromMilliseconds(20);
        return session;
    }

    private static string CopySpecimen(string src, string tag)
    {
        string path = Path.Combine(Path.GetTempPath(), $"tch-live-s1-{tag}-{Guid.NewGuid():N}.dwg");
        File.Copy(src, path);
        return path;
    }

    /// <summary>
    /// ① 未注入 <c>liveVerify</c> → 交付入口立即 Rejected（门禁不降级），不产出目标文件；
    /// 该路径在门禁③ 之前返回，绝不触真机。
    /// </summary>
    [SkippableFact]
    public void WriteForDelivery_ArchS1_WithoutLiveVerify_IsRejected_NoOutputFile()
    {
        string? src = TarchSpecimens.ArchS1();
        Skip.If(src is null, "标本不在场");
        string tmpSrc = CopySpecimen(src!, "nogate");
        string tmpOut = Path.Combine(Path.GetTempPath(), $"tch-live-s1-out-{Guid.NewGuid():N}.dwg");
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteForDelivery(
                tmpSrc, tmpOut, null, null, allowRegisteredLoss: false);

            Assert.False(outcome.Ok);
            Assert.Equal(TchLiveGateState.Rejected, outcome.LiveGate);
            Assert.Contains("门禁③", outcome.Reason!, StringComparison.Ordinal);
            Assert.False(File.Exists(tmpOut), "未注入门禁③ 时不得产出目标文件");
        }
        finally
        {
            File.Delete(tmpSrc);
            if (File.Exists(tmpOut)) File.Delete(tmpOut);
        }
    }

    /// <summary>
    /// ② 注入假 verifier（假会话 + 真实文件基线，零 COM）→ s1 真能走到门禁③ 判定并放行：
    /// 证明 s1 不被读侧重复句柄闸 / 写前闸（双向载荷、写侧丢弃、类号）/ 交付闸（登记放行未确认）任一先拒，
    /// 且门禁③ 三判据各留下观测证据（修复框探针有效观测 / 真机计数 / 句柄抽样对账）。
    /// </summary>
    [SkippableFact]
    public void WriteForDelivery_ArchS1_FakeLiveSession_ReachesGate3_AndDelivers()
    {
        string? src = TarchSpecimens.ArchS1();
        Skip.If(src is null, "标本不在场");
        BaselineEchoSession session = SetupBaselineEchoSeams();
        string tmpSrc = CopySpecimen(src!, "ok");
        string tmpOut = Path.Combine(Path.GetTempPath(), $"tch-live-s1-out-{Guid.NewGuid():N}.dwg");
        TchLiveVerdict? verdict = null;
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteForDelivery(
                tmpSrc, tmpOut, null,
                path =>
                {
                    verdict = TchLiveVerifier.Gate(TimeSpan.FromSeconds(5))(path);
                    return verdict;
                },
                allowRegisteredLoss: false);

            Assert.True(outcome.Ok, outcome.Reason);
            Assert.Equal(TchLiveGateState.Verified, outcome.LiveGate);
            Assert.Equal(outcome.TchExpected, outcome.TchWritten);
            Assert.Empty(outcome.Dropped);
            Assert.True(session.OpenCalled, "门禁③ 判定路径必须真的被执行（不得被更早的闸口抢先拒）");

            Assert.NotNull(verdict);
            Assert.True(verdict!.Verified, string.Join("；", verdict.Notes));
            Assert.False(verdict.Blocked, string.Join("；", verdict.Notes));
            // 三判据各留观测证据（不是「没记录=没弹框」）
            Assert.Contains(verdict.Notes, n => n.Contains("修复框探针：有效观测", StringComparison.Ordinal));
            Assert.Contains(verdict.Notes, n => n.Contains("真机计数", StringComparison.Ordinal));
            Assert.Contains(verdict.Notes, n => n.Contains("句柄抽样对账", StringComparison.Ordinal));

            Assert.True(File.Exists(tmpOut), "通过全部门禁必须产出目标文件");
        }
        finally
        {
            File.Delete(tmpSrc);
            if (File.Exists(tmpOut)) File.Delete(tmpOut);
        }
    }

    /// <summary>
    /// 负向（隔离分支）：假会话报计数不符 → 门禁③ 阻断、不产出文件；
    /// 拒绝必须**来自门禁③**（Reason 含「门禁③」与「计数不符」），不得被更早的闸口抢先拒。
    /// </summary>
    [SkippableFact]
    public void WriteForDelivery_ArchS1_FakeLiveSessionCountMismatch_BlockedByGate3_NoOutputFile()
    {
        string? src = TarchSpecimens.ArchS1();
        Skip.If(src is null, "标本不在场");
        BaselineEchoSession session = SetupBaselineEchoSeams(countOffset: 1);
        string tmpSrc = CopySpecimen(src!, "mismatch");
        string tmpOut = Path.Combine(Path.GetTempPath(), $"tch-live-s1-out-{Guid.NewGuid():N}.dwg");
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteForDelivery(
                tmpSrc, tmpOut, null,
                TchLiveVerifier.Gate(TimeSpan.FromSeconds(5)),
                allowRegisteredLoss: false);

            Assert.False(outcome.Ok);
            Assert.Equal(TchLiveGateState.Rejected, outcome.LiveGate);
            Assert.Contains("门禁③", outcome.Reason!, StringComparison.Ordinal);
            Assert.Contains("计数不符", outcome.Reason!, StringComparison.Ordinal);
            // 隔离分支：拒绝来自门禁③，不是更早的闸口
            Assert.DoesNotContain("写前闸", outcome.Reason!);
            Assert.DoesNotContain("读侧重复句柄闸", outcome.Reason!);
            Assert.DoesNotContain("门禁①②", outcome.Reason!);
            Assert.True(session.OpenCalled, "门禁③ 必须真的执行到（否则负向不成立）");
            Assert.False(File.Exists(tmpOut), "门禁③ 阻断时不得产出目标文件");
        }
        finally
        {
            File.Delete(tmpSrc);
            if (File.Exists(tmpOut)) File.Delete(tmpOut);
        }
    }

    // —— 证据归档诚实性（纯字符串/文件，零 CAD） ——

    private static TchWritebackOutcome BlockedOutcome(string reason) =>
        new(false, reason, 0, 2302) { LiveGate = TchLiveGateState.Rejected };

    /// <summary>
    /// Blocked 情形必须落**原文**且结论写「未通过」——不得把未验证改写成通过。
    /// </summary>
    [Fact]
    public void S1Evidence_BlockedOutcome_KeepsOriginalText_AndDoesNotClaimVerified()
    {
        const string reason = "门禁③失败（真机验证门，未通过即阻断交付）：检出修复框：'AutoCAD 2017 - 图形修复管理器'";
        TchWritebackOutcome outcome = BlockedOutcome(reason);
        TchLiveVerdict verdict = TchLiveVerdict.Failed(
            new[] { "检出修复框：'AutoCAD 2017 - 图形修复管理器'", "门禁③：打开出现修复框 → 阻断交付" }, null);

        string report = TchLiveS1DeliveryEvidence.Compose(
            "specimen.dwg", TimeSpan.FromMinutes(3), outcome, verdict, "no-such-artifact.dwg");

        Assert.Contains(reason, report, StringComparison.Ordinal);
        Assert.Contains("检出修复框：'AutoCAD 2017 - 图形修复管理器'", report, StringComparison.Ordinal);
        Assert.Contains(TchLiveS1DeliveryEvidence.NotVerifiedMarker, report, StringComparison.Ordinal);
        Assert.DoesNotContain(TchLiveS1DeliveryEvidence.VerifiedMarker, report, StringComparison.Ordinal);
        Assert.Contains("无：", report, StringComparison.Ordinal);
    }

    /// <summary>
    /// 结论只能由实际信号推出：交付未过 / 门禁③ 未执行 / 判定 Blocked 任一情形都不得写「通过」。
    /// </summary>
    [Theory]
    [InlineData(false, TchLiveGateState.Verified, true, false)]   // 交付未过
    [InlineData(true, TchLiveGateState.NotInjected, true, false)] // 门禁③ 未注入
    [InlineData(true, TchLiveGateState.Verified, false, true)]    // 判定 Blocked
    [InlineData(true, TchLiveGateState.Verified, false, false)]   // 判定既非 Verified 也非 Blocked
    public void S1Evidence_NeverClaimsVerified_UnlessAllSignalsAgree(
        bool ok, TchLiveGateState gate, bool verdictVerified, bool verdictBlocked)
    {
        TchWritebackOutcome outcome = new(ok, ok ? null : "阻断原文", 0, 2302) { LiveGate = gate };
        TchLiveVerdict verdict = new(verdictVerified, verdictBlocked, Array.Empty<string>(), null);

        string report = TchLiveS1DeliveryEvidence.Compose(
            "specimen.dwg", TimeSpan.FromMinutes(3), outcome, verdict, "no-such-artifact.dwg");

        Assert.Contains(TchLiveS1DeliveryEvidence.NotVerifiedMarker, report, StringComparison.Ordinal);
        Assert.DoesNotContain(TchLiveS1DeliveryEvidence.VerifiedMarker, report, StringComparison.Ordinal);
    }

    /// <summary>门禁③ 未执行（更早闸口已阻断）时报告必须写明「未执行」，且结论仍为未通过。</summary>
    [Fact]
    public void S1Evidence_GateNeverRan_ReportSaysNotExecuted_AndNotVerified()
    {
        TchWritebackOutcome outcome = BlockedOutcome("写前闸失败：写侧会丢弃 3 项内容（整文件重写不可挽回）：…");

        string report = TchLiveS1DeliveryEvidence.Compose(
            "specimen.dwg", TimeSpan.FromMinutes(3), outcome, null, "no-such-artifact.dwg");

        Assert.Contains("未执行", report, StringComparison.Ordinal);
        Assert.Contains("写前闸失败", report, StringComparison.Ordinal);
        Assert.Contains(TchLiveS1DeliveryEvidence.NotVerifiedMarker, report, StringComparison.Ordinal);
        Assert.DoesNotContain(TchLiveS1DeliveryEvidence.VerifiedMarker, report, StringComparison.Ordinal);
    }

    /// <summary>三判据全过 + 交付成功 + LiveGate=Verified → 才允许写「通过」。</summary>
    [Fact]
    public void S1Evidence_AllSignalsVerified_ClaimsVerified()
    {
        TchWritebackOutcome outcome = new(true, null, 2302, 2302) { LiveGate = TchLiveGateState.Verified };
        TchLiveVerdict verdict = TchLiveVerdict.Passed(22633, new[] { "门禁③通过：打开无修复框且实体计数守恒" });

        string report = TchLiveS1DeliveryEvidence.Compose(
            "specimen.dwg", TimeSpan.FromMinutes(3), outcome, verdict, "no-such-artifact.dwg");

        Assert.Contains(TchLiveS1DeliveryEvidence.VerifiedMarker, report, StringComparison.Ordinal);
        Assert.DoesNotContain(TchLiveS1DeliveryEvidence.NotVerifiedMarker, report, StringComparison.Ordinal);
        Assert.Contains("门禁③通过：打开无修复框且实体计数守恒", report, StringComparison.Ordinal);
    }

    /// <summary>归档落盘：报告写入指定目录、UTF-8 无 BOM、LF 行尾（证据必须真落盘，不只存在于内存）。</summary>
    [Fact]
    public void S1Evidence_Write_ArchivesReportToDisk_WithLfLineEndings()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"tch-live-s1-evidence-{Guid.NewGuid():N}");
        try
        {
            string path = TchLiveS1DeliveryEvidence.Write(
                dir, "specimen.dwg", TimeSpan.FromMinutes(3),
                BlockedOutcome("门禁③失败（真机验证门，未通过即阻断交付）：真机不可用"), null,
                TchLiveS1DeliveryEvidence.ArtifactPath(dir));

            Assert.True(File.Exists(path));
            byte[] bytes = File.ReadAllBytes(path);
            Assert.DoesNotContain((byte)'\r', bytes);
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF,
                "报告不得带 UTF-8 BOM");
            string text = File.ReadAllText(path);
            Assert.Contains(TchLiveS1DeliveryEvidence.NotVerifiedMarker, text, StringComparison.Ordinal);
            Assert.Contains("真机不可用", text, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// 已授权但前置条件不满足（标本缺席 / 探针不可用）时落「未取证」诊断：
    /// 原文照抄、结论不得写「通过」，并清掉上一轮遗留产物（避免残留 dwg 被误读成本轮产物）。
    /// </summary>
    [Fact]
    public void S1Evidence_WriteNotTaken_KeepsReason_NeverClaimsVerified_AndClearsStaleArtifact()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"tch-live-s1-nottaken-{Guid.NewGuid():N}");
        const string reason = "已有 AutoCAD 实例运行，须关闭后重跑（CUIX 竞态守卫）";
        try
        {
            Directory.CreateDirectory(dir);
            string stale = TchLiveS1DeliveryEvidence.ArtifactPath(dir);
            File.WriteAllBytes(stale, new byte[] { 0x41, 0x43 });

            string path = TchLiveS1DeliveryEvidence.WriteNotTaken(dir, reason);

            Assert.True(File.Exists(path));
            string text = File.ReadAllText(path);
            Assert.Contains(reason, text, StringComparison.Ordinal);
            Assert.Contains(TchLiveS1DeliveryEvidence.NotTakenMarker, text, StringComparison.Ordinal);
            Assert.DoesNotContain(TchLiveS1DeliveryEvidence.VerifiedMarker, text, StringComparison.Ordinal);
            Assert.DoesNotContain(TchLiveS1DeliveryEvidence.NotVerifiedMarker, text, StringComparison.Ordinal);
            Assert.Contains("上一轮遗留产物已清除", text, StringComparison.Ordinal);
            Assert.False(File.Exists(stale), "未取证轮次必须清掉上一轮遗留产物");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// 遗留产物清不掉（被占用）时必须 fail-closed：<c>ClearStaleArtifact</c> 返回 false，
    /// 「未取证」报告必须点名残留文件并明说**不是本轮产物**——不得让残留 dwg 被读成本轮证据。
    /// </summary>
    [SkippableFact]
    public void S1Evidence_StaleArtifactNotClearable_ReportsItAsNotThisRun()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "文件占用语义按 Windows 口径");
        string dir = Path.Combine(Path.GetTempPath(), $"tch-live-s1-locked-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(dir);
            string stale = TchLiveS1DeliveryEvidence.ArtifactPath(dir);
            using (FileStream _ = File.Create(stale))
            {
                Assert.False(TchLiveS1DeliveryEvidence.ClearStaleArtifact(stale),
                    "被占用的遗留产物必须报告为清不掉");

                string text = File.ReadAllText(TchLiveS1DeliveryEvidence.WriteNotTaken(dir, "注入：前置条件不满足"));
                Assert.Contains("不是本轮产物", text, StringComparison.Ordinal);
                Assert.Contains(TchLiveS1DeliveryEvidence.NotTakenMarker, text, StringComparison.Ordinal);
                Assert.DoesNotContain(TchLiveS1DeliveryEvidence.VerifiedMarker, text, StringComparison.Ordinal);
            }
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// I1(b)：遗留产物「清不掉」且路径上**没有普通文件**（此处以同名目录占用路径：<c>File.Exists</c>=false、
    /// <c>File.Delete</c> 抛）时，<c>WriteNotTaken</c> 仍必须写出如实报告——
    /// 不得因读产物大小抛 <c>FileNotFoundException</c> 而落成「没有证据」。
    /// </summary>
    [Fact]
    public void S1Evidence_WriteNotTaken_ArtifactPathNotAFile_StillWritesHonestReport()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"tch-live-s1-notafile-{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(dir);
            string artifact = TchLiveS1DeliveryEvidence.ArtifactPath(dir);
            Directory.CreateDirectory(artifact); // 产物路径被同名目录占用
            Assert.False(
                TchLiveS1DeliveryEvidence.ClearStaleArtifact(artifact),
                "前置：路径被目录占用时 ClearStaleArtifact 必须报告为清不掉");

            string path = TchLiveS1DeliveryEvidence.WriteNotTaken(dir, "注入：前置条件不满足");

            Assert.True(File.Exists(path), "清不掉且路径上无普通文件时仍必须落报告");
            string text = File.ReadAllText(path);
            Assert.Contains("注入：前置条件不满足", text, StringComparison.Ordinal);
            Assert.Contains("不是本轮产物", text, StringComparison.Ordinal);
            Assert.Contains(TchLiveS1DeliveryEvidence.NotTakenMarker, text, StringComparison.Ordinal);
            Assert.DoesNotContain(TchLiveS1DeliveryEvidence.VerifiedMarker, text, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// I1(a)：交付调用抛异常时**仍必须落如实证据**（异常原文 + 未通过结论），
    /// 且不得留下无说明的半截产物（能清则清）。
    /// </summary>
    [Fact]
    public void S1Evidence_DeliverAndArchive_DeliveryThrows_StillWritesHonestEvidence()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"tch-live-s1-throw-{Guid.NewGuid():N}");
        string artifact = TchLiveS1DeliveryEvidence.ArtifactPath(dir);
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(artifact, new byte[] { 0x41, 0x43, 0x41, 0x44 }); // 模拟写盘中途崩溃留下的半截产物

            var boom = new InvalidOperationException("注入：交付调用崩溃（模拟写盘中途异常）");
            TchLiveS1DeliveryEvidence.S1DeliveryRun run = TchLiveS1DeliveryEvidence.DeliverAndArchive(
                dir, "specimen.dwg", TimeSpan.FromMinutes(3), artifact,
                () => throw boom,
                () => null);

            Assert.Same(boom, run.Error);
            Assert.Null(run.Outcome);
            Assert.Null(run.Verdict);
            Assert.True(File.Exists(run.ReportPath), "异常路径必须仍落证据报告");

            string text = File.ReadAllText(run.ReportPath);
            Assert.Contains("注入：交付调用崩溃", text, StringComparison.Ordinal);
            Assert.Contains(nameof(InvalidOperationException), text, StringComparison.Ordinal);
            Assert.Contains(TchLiveS1DeliveryEvidence.NotVerifiedMarker, text, StringComparison.Ordinal);
            Assert.DoesNotContain(TchLiveS1DeliveryEvidence.VerifiedMarker, text, StringComparison.Ordinal);
            Assert.False(File.Exists(artifact), "异常路径的半截产物必须被清除（不得无说明地留下）");
            Assert.Contains("异常路径下未留下任何产物", text, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// I1(a) 续：异常路径下半截产物**清不掉**（被占用）时，报告必须点名并声明不是已验证交付物——
    /// 「清不掉」同样不得变成「没有证据」。
    /// </summary>
    [SkippableFact]
    public void S1Evidence_DeliverAndArchive_ThrowsWithUnclearableArtifact_ReportDisclosesIt()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "文件占用语义按 Windows 口径");
        string dir = Path.Combine(Path.GetTempPath(), $"tch-live-s1-throwlocked-{Guid.NewGuid():N}");
        string artifact = TchLiveS1DeliveryEvidence.ArtifactPath(dir);
        try
        {
            Directory.CreateDirectory(dir);
            using (FileStream _ = File.Create(artifact))
            {
                TchLiveS1DeliveryEvidence.S1DeliveryRun run = TchLiveS1DeliveryEvidence.DeliverAndArchive(
                    dir, "specimen.dwg", TimeSpan.FromMinutes(3), artifact,
                    () => throw new InvalidOperationException("注入：交付调用崩溃"),
                    () => null);

                Assert.NotNull(run.Error);
                Assert.True(File.Exists(run.ReportPath), "异常路径必须仍落证据报告");
                string text = File.ReadAllText(run.ReportPath);
                Assert.Contains("注入：交付调用崩溃", text, StringComparison.Ordinal);
                Assert.Contains("不是已验证交付物", text, StringComparison.Ordinal);
                Assert.Contains(TchLiveS1DeliveryEvidence.NotVerifiedMarker, text, StringComparison.Ordinal);
                Assert.DoesNotContain(TchLiveS1DeliveryEvidence.VerifiedMarker, text, StringComparison.Ordinal);
            }
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>正对照：交付未抛异常时 <c>DeliverAndArchive</c> 照常归档并回传 outcome / 判定。</summary>
    [Fact]
    public void S1Evidence_DeliverAndArchive_NoThrow_ArchivesAndReturnsOutcome()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"tch-live-s1-ok-{Guid.NewGuid():N}");
        string artifact = TchLiveS1DeliveryEvidence.ArtifactPath(dir);
        try
        {
            TchWritebackOutcome outcome = BlockedOutcome("门禁③失败（真机验证门，未通过即阻断交付）：真机不可用");
            TchLiveVerdict verdict = TchLiveVerdict.Failed(new[] { "真机打开失败：CadRuntimeException: 注入" }, null);

            TchLiveS1DeliveryEvidence.S1DeliveryRun run = TchLiveS1DeliveryEvidence.DeliverAndArchive(
                dir, "specimen.dwg", TimeSpan.FromMinutes(3), artifact,
                () => outcome,
                () => verdict);

            Assert.Null(run.Error);
            Assert.Same(outcome, run.Outcome);
            Assert.Same(verdict, run.Verdict);
            Assert.True(File.Exists(run.ReportPath));
            string text = File.ReadAllText(run.ReportPath);
            Assert.Contains("真机不可用", text, StringComparison.Ordinal);
            Assert.Contains("真机打开失败：CadRuntimeException: 注入", text, StringComparison.Ordinal);
            Assert.Contains(TchLiveS1DeliveryEvidence.NotVerifiedMarker, text, StringComparison.Ordinal);
            Assert.DoesNotContain(TchLiveS1DeliveryEvidence.VerifiedMarker, text, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// 降级回落不得掩盖失败：交付调用**未抛异常**（成功路径）但证据落盘自身抛错时，
    /// <c>DeliverAndArchive</c> 会回落到 <c>WriteNotTaken</c>（报告写「未取证」）——
    /// 此时 <c>Error</c> 仍为 null，<see cref="TchLiveS1DeliveryHarness.Run"/> 的
    /// <c>Assert.True(run.Error is null)</c> 放行，结果是「测试可绿而 report.md 写未取证」。
    /// 本用例钉住：证据落盘失败必须经 <c>EvidenceError</c> 可观察（<c>Run()</c> 断言它为 null）。
    /// 注入方式：<c>outcome.Notes = null</c> → <c>Compose</c> 读 <c>outcome.Notes.Count</c> 抛
    /// <see cref="NullReferenceException"/>（成功路径证据写入抛错），而 <c>WriteNotTaken</c> 不读它。
    /// </summary>
    [Fact]
    public void S1Evidence_DeliverAndArchive_SuccessPathEvidenceWriteFails_SurfacesEvidenceError()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"tch-live-s1-eviderr-{Guid.NewGuid():N}");
        string artifact = TchLiveS1DeliveryEvidence.ArtifactPath(dir);
        try
        {
            Directory.CreateDirectory(dir);
            TchWritebackOutcome outcome = BlockedOutcome("注入：成功路径证据落盘失败") with { Notes = null! };
            TchLiveVerdict verdict = TchLiveVerdict.Failed(new[] { "注入" }, null);

            TchLiveS1DeliveryEvidence.S1DeliveryRun run = TchLiveS1DeliveryEvidence.DeliverAndArchive(
                dir, "specimen.dwg", TimeSpan.FromMinutes(3), artifact,
                () => outcome,
                () => verdict);

            // 交付本身没抛：旧断言（run.Error is null）确实会放行——所以必须有独立通道。
            Assert.Null(run.Error);
            Assert.NotNull(run.Outcome);
            // 新断言：证据落盘失败必须可观察，不得被 WriteNotTaken 回落静默降级。
            Assert.NotNull(run.EvidenceError);
            Assert.IsType<NullReferenceException>(run.EvidenceError!);

            Assert.True(File.Exists(run.ReportPath), "回落仍必须落报告");
            string text = File.ReadAllText(run.ReportPath);
            Assert.Contains("证据报告落盘失败", text, StringComparison.Ordinal);
            Assert.Contains(nameof(NullReferenceException), text, StringComparison.Ordinal);
            Assert.Contains(TchLiveS1DeliveryEvidence.NotTakenMarker, text, StringComparison.Ordinal);
            Assert.DoesNotContain(TchLiveS1DeliveryEvidence.VerifiedMarker, text, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// D1：交付调用时证据目录必须**已存在**。写回成功路径以
    /// <c>File.Move(tempOutput, outputDwg)</c> 落目标路径，目标目录不存在时抛
    /// <see cref="DirectoryNotFoundException"/>，产品按 fail-closed 记为失败——
    /// 那是**正确的产品行为**，交付方负责建目录（<c>TchWritebackService</c> 全程不建目录）。
    /// 首轮真机取证就是这样红的：目录只在报告写入时才被创建，晚于交付。
    /// </summary>
    [Fact]
    public void S1Evidence_DeliverAndArchive_EvidenceDirectoryExistsBeforeDelivery()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"tch-live-s1-d1-{Guid.NewGuid():N}");
        string artifact = TchLiveS1DeliveryEvidence.ArtifactPath(dir);
        try
        {
            Assert.False(Directory.Exists(dir), "前置：证据目录尚未创建");

            bool? dirExistedAtDelivery = null;
            TchWritebackOutcome outcome = BlockedOutcome("注入：交付未过（仅用于观察目录状态）");
            TchLiveS1DeliveryEvidence.S1DeliveryRun run = TchLiveS1DeliveryEvidence.DeliverAndArchive(
                dir, "specimen.dwg", TimeSpan.FromMinutes(3), artifact,
                () =>
                {
                    dirExistedAtDelivery = Directory.Exists(dir);
                    return outcome;
                },
                () => null);

            Assert.True(
                dirExistedAtDelivery is true,
                "交付调用时证据目录必须已存在——否则写回成功路径的 File.Move 必然 DirectoryNotFoundException");
            Assert.True(File.Exists(run.ReportPath), "证据报告必须落盘");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// D1 边界：建**父**目录不得让「产物路径被同名目录占用」的遗留产物情形静默通过——
    /// <c>ClearStaleArtifact</c> 对目录占用必须仍报「清不掉」，交付前也不得把它清掉。
    /// </summary>
    [Fact]
    public void S1Evidence_DeliverAndArchive_CreatingParentDirectory_DoesNotMaskStaleArtifactPath()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"tch-live-s1-d1stale-{Guid.NewGuid():N}");
        string artifact = TchLiveS1DeliveryEvidence.ArtifactPath(dir);
        try
        {
            Directory.CreateDirectory(dir);
            Directory.CreateDirectory(artifact); // 产物路径被同名目录占用
            Assert.False(
                TchLiveS1DeliveryEvidence.ClearStaleArtifact(artifact),
                "前置：路径被目录占用时 ClearStaleArtifact 必须报告为清不掉");

            bool? staleStillThere = null;
            TchWritebackOutcome outcome = BlockedOutcome("注入：交付未过");
            TchLiveS1DeliveryEvidence.DeliverAndArchive(
                dir, "specimen.dwg", TimeSpan.FromMinutes(3), artifact,
                () =>
                {
                    staleStillThere = Directory.Exists(artifact);
                    return outcome;
                },
                () => null);

            Assert.True(staleStillThere is true, "建父目录不得清掉/掩盖产物路径上的遗留占用");
            Assert.False(
                TchLiveS1DeliveryEvidence.ClearStaleArtifact(artifact),
                "调用后遗留占用仍必须报告为清不掉");
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// D2：判定非空时报告必须**明说门禁③ 已执行**，不得让人把
    /// <c>LiveGate=NotInjected</c>（fail-closed 异常路径的默认值——成功赋值只在成功路径）
    /// 读成「门禁③ 没跑」。同时不得反向过度声称：结论仍为未通过，
    /// 门禁③ 判定通过**不构成**已验证交付，G3-11 仍未闭合。
    /// </summary>
    [Fact]
    public void S1Evidence_Compose_VerdictPresentWithNotInjectedLiveGate_ReportStatesGate3Ran()
    {
        TchWritebackOutcome outcome = new(
            false,
            "写回失败（fail-closed）：DirectoryNotFoundException: Could not find a part of the path.",
            0, 2287)
        {
            LiveGate = TchLiveGateState.NotInjected,
        };
        TchLiveVerdict verdict = TchLiveVerdict.Passed(
            6628, new[] { "门禁③通过：打开无修复框且实体计数守恒" });

        string report = TchLiveS1DeliveryEvidence.Compose(
            "specimen.dwg", TimeSpan.FromMinutes(3), outcome, verdict, "no-such-artifact.dwg");

        Assert.Contains("门禁③ 执行状态：**已执行**", report, StringComparison.Ordinal);
        // 门禁③ 相关的任何一处都不得再出现「未执行」口径（产物行的「本轮未执行」说的是产物，不是门禁③）。
        Assert.DoesNotContain("门禁③ 执行状态：**未执行**", report, StringComparison.Ordinal);
        Assert.DoesNotContain(
            "未执行：交付入口在门禁③ 之前已被更早的闸口阻断", report, StringComparison.Ordinal);
        Assert.Contains("不构成已验证交付", report, StringComparison.Ordinal);
        // 不得反向过度声称：交付未完成 → 结论仍为未通过，且不得出现「通过」结论标记。
        Assert.Contains(TchLiveS1DeliveryEvidence.NotVerifiedMarker, report, StringComparison.Ordinal);
        Assert.DoesNotContain(TchLiveS1DeliveryEvidence.VerifiedMarker, report, StringComparison.Ordinal);
    }

    /// <summary>
    /// D2 续：交付方回传了门禁③ 回调入参路径时，报告必须**原文照抄该路径**并说明它是写回后的临时产物、
    /// 不是最终交付路径——不得让读者以为门禁③ 验的是最终交付物。
    /// </summary>
    [Fact]
    public void S1Evidence_DeliverAndArchive_RecordedGateTargetPath_IsStatedVerbatim_NotTheArtifactPath()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"tch-live-s1-d2path-{Guid.NewGuid():N}");
        string artifact = TchLiveS1DeliveryEvidence.ArtifactPath(dir);
        const string tempOutput = @"C:\Temp\tch-wb-out-injected.dwg";
        try
        {
            TchWritebackOutcome outcome = new(
                false,
                "写回失败（fail-closed）：DirectoryNotFoundException: Could not find a part of the path.",
                0, 2287)
            {
                LiveGate = TchLiveGateState.NotInjected,
            };
            TchLiveVerdict verdict = TchLiveVerdict.Passed(
                6628, new[] { "门禁③通过：打开无修复框且实体计数守恒" });

            TchLiveS1DeliveryEvidence.S1DeliveryRun run = TchLiveS1DeliveryEvidence.DeliverAndArchive(
                dir, "specimen.dwg", TimeSpan.FromMinutes(3), artifact,
                () => outcome,
                () => verdict,
                () => tempOutput);

            string text = File.ReadAllText(run.ReportPath);
            Assert.Contains("门禁③ 执行状态：**已执行**", text, StringComparison.Ordinal);
            Assert.Contains(tempOutput, text, StringComparison.Ordinal);
            Assert.Contains("写回后的临时产物", text, StringComparison.Ordinal);
            Assert.Contains("**不是**最终交付路径", text, StringComparison.Ordinal);
            Assert.Contains(TchLiveS1DeliveryEvidence.NotVerifiedMarker, text, StringComparison.Ordinal);
            Assert.DoesNotContain(TchLiveS1DeliveryEvidence.VerifiedMarker, text, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// D2 续（异常路径）：门禁③ 已跑完、交付调用才抛异常时，报告不得沿用「也未取得门禁③ 判定」
    /// 把门禁③ 说成没跑；同时 <c>run.Verdict</c> 仍为 null（既有语义不变）、结论仍为未通过。
    /// </summary>
    [Fact]
    public void S1Evidence_DeliverAndArchive_ThrowsAfterGateRan_ReportStatesGate3Ran()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"tch-live-s1-d2throw-{Guid.NewGuid():N}");
        string artifact = TchLiveS1DeliveryEvidence.ArtifactPath(dir);
        const string tempOutput = @"C:\Temp\tch-wb-out-thrown.dwg";
        try
        {
            Directory.CreateDirectory(dir);
            TchLiveVerdict verdict = TchLiveVerdict.Passed(
                6628, new[] { "门禁③通过：打开无修复框且实体计数守恒" });

            TchLiveS1DeliveryEvidence.S1DeliveryRun run = TchLiveS1DeliveryEvidence.DeliverAndArchive(
                dir, "specimen.dwg", TimeSpan.FromMinutes(3), artifact,
                () => throw new InvalidOperationException("注入：门禁③ 之后交付崩溃"),
                () => verdict,
                () => tempOutput);

            Assert.NotNull(run.Error);
            Assert.Null(run.Verdict); // 既有语义不变：异常路径不回传判定
            string text = File.ReadAllText(run.ReportPath);
            Assert.Contains("门禁③ 执行状态：**已执行**", text, StringComparison.Ordinal);
            Assert.Contains(tempOutput, text, StringComparison.Ordinal);
            Assert.DoesNotContain("也未取得门禁③ 判定", text, StringComparison.Ordinal);
            Assert.Contains(TchLiveS1DeliveryEvidence.NotVerifiedMarker, text, StringComparison.Ordinal);
            Assert.DoesNotContain(TchLiveS1DeliveryEvidence.VerifiedMarker, text, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// R-A：母表 G3-11 行与写回 spec §17.3 发布的「written 2287 / expected 2287」必须被测试钉住——
    /// 只断 <c>TchWritten == TchExpected</c> 会让回归成 0/0 仍绿而文档错。标本缺席按既有 Skip 口径。
    /// </summary>
    [SkippableFact]
    public void WriteForDelivery_ArchS1_FakeLiveSession_PinsDocumentedTchCounts()
    {
        string? src = TarchSpecimens.ArchS1();
        Skip.If(src is null, "标本不在场");
        SetupBaselineEchoSeams();
        string tmpSrc = CopySpecimen(src!, "counts");
        string tmpOut = Path.Combine(Path.GetTempPath(), $"tch-live-s1-out-{Guid.NewGuid():N}.dwg");
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteForDelivery(
                tmpSrc, tmpOut, null, TchLiveVerifier.Gate(TimeSpan.FromSeconds(5)),
                allowRegisteredLoss: false);

            Assert.True(outcome.Ok, outcome.Reason);
            Assert.Equal(2287, outcome.TchExpected);
            Assert.Equal(2287, outcome.TchWritten);
        }
        finally
        {
            File.Delete(tmpSrc);
            if (File.Exists(tmpOut)) File.Delete(tmpOut);
        }
    }
}

/// <summary>
/// 门禁③ 真机用例（AutoCAD 2017 + 天正 V10 在场才跑）：
/// 守卫链照同目录 live 测试惯例（CADAGENT_RUNTIME=acad 授权门 → 标本 → AcadProbe 四态）。
/// 既有 acad 实例/授权提示框阻挡 → 如实 Skip（原因即实际现象），绝不伪造通过。
/// </summary>
[Trait("Category", "RequiresAutoCAD")]
[Collection("AcadLive")]
public class TchLiveVerifierRealAutoCadTests : IDisposable
{
    public TchLiveVerifierRealAutoCadTests()
    {
        // T9 复审第二轮结构性守卫：真机类**显式**声明需要真实 COM 激活（Dispose 还原 fail-loud）。
        AcadRuntime.CreateComInstance = TestComActivationGuard.AllowRealComActivation();
        // T9 复审第三轮 Important-2：真机类同时显式声明「真实进程启动」与「真实探针求值」。
        AcadRuntime.ProcessLauncher = TestComActivationGuard.AllowRealProcessLaunch();
        TestComActivationGuard.AllowRealProbeActivation();
    }

    public void Dispose()
    {
        // T9 复审第二轮结构性守卫：还原 fail-loud 默认（不得把真实激活泄漏给后续单测）。
        TestComActivationGuard.RestoreFailLoudDefault();
        TestComActivationGuard.RestoreProcessLaunchFailLoudDefault();
        TestComActivationGuard.RestoreProbeFailLoudDefault();
    }

    [LiveLaneSkippableFact]
    public void Verify_RealAutoCad_NoRepairDialog_CountsPreserved()
    {
        // ⓪ 真机授权门（不设环境变量绝不拉起 AutoCAD 实例；探针本身会 COM 激活）
        Skip.IfNot(Environment.GetEnvironmentVariable("CADAGENT_RUNTIME") == "acad",
            "未设 CADAGENT_RUNTIME=acad：真机授权门");
        // ① 标本在场（Skip 原因写出实际路径）
        string? src = TarchSpecimens.ArchS3();
        Skip.If(src is null, "标本不在场（outputs/spike-xindu/.../公交停车楼-平面图_t8.dwg）");
        // ② AutoCAD 探针（四态原因如实；既有实例由探针第四态守卫，不并发激活）
        Skip.IfNot(AcadProbe.Available, AcadProbe.SkipReason);

        string tmpSrc = Path.Combine(Path.GetTempPath(), $"tch-live-real-src-{Guid.NewGuid():N}.dwg");
        string tmpOut = Path.Combine(Path.GetTempPath(), $"tch-live-real-out-{Guid.NewGuid():N}.dwg");
        File.Copy(src!, tmpSrc);
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);
            Assert.True(outcome.Ok, outcome.Reason);

            TchLiveVerdict verdict = TchLiveVerifier.Verify(tmpOut, TimeSpan.FromMinutes(3));
            Assert.False(verdict.Blocked, string.Join("；", verdict.Notes));
            Assert.True(verdict.Verified, string.Join("；", verdict.Notes));
            Assert.NotNull(verdict.EntityCount);
        }
        finally
        {
            File.Delete(tmpSrc);
            if (File.Exists(tmpOut)) File.Delete(tmpOut);
        }
    }

    /// <summary>
    /// G3-11 s1（AC1027）真机交付取证 harness：走交付入口 <c>WriteForDelivery</c> +
    /// <c>TchLiveVerifier.Gate(deadline)</c>（既有 s3 真机用例只跑 <c>WriteIdentity</c>，不覆盖交付入口）。
    /// 证据（报告 + 产物 dwg）落 <c>outputs/tch-writeback-acceptance/live-s1/</c>（<c>outputs/</c> 已 gitignore）。
    /// <para/>
    /// **默认 Skip**：必须同时给出 <c>CADAGENT_RUNTIME=acad</c> 与本 harness 的显式开关
    /// <c>CADAGENT_LIVE_S1_DELIVERY=1</c>，缺一即 Skip（不激活 COM、不启停任何 CAD 进程）。
    /// 授权已给但前置条件不满足（标本缺席 / 既有 AutoCAD 实例在场 / 探针四态不可用）时，
    /// 先落「未取证」诊断（原文）再如实 Skip。证据**先落盘再断言**：Blocked / 未取证 / 异常一律落原文，
    /// 绝不把未验证改写成通过。
    /// <para/>
    /// 本用例体全部委托给 <see cref="TchLiveS1DeliveryHarness.Run"/>——授权门是该方法的**第一条语句**，
    /// 由 <c>TchLiveS1DeliveryEvidenceTests</c> 钉住（未授权：不进入真机路径、不创建证据目录、不求值 <c>AcadProbe</c>）。
    /// </summary>
    [LiveLaneSkippableFact]
    public void Deliver_ArchS1_WriteForDelivery_LiveGate_ArchivesEvidence()
        => TchLiveS1DeliveryHarness.Run();
}

/// <summary>
/// G3-11 s1 真机取证 harness 本体（异常安全 + 授权门前置）。
/// <para/>
/// **R-B（对既有 AutoCAD 实例的行为，读码结论；未在本机验证过真机路径）**：
/// <list type="bullet">
/// <item>真机路径 = <c>TchLiveVerifier.AcadLiveSession.Open</c> → <c>AcadRuntime.Open</c> →
/// <c>EnsureApp()</c>（<c>src/CadAgent.Adapters.Acad/AcadRuntime.cs:860/412</c>），
/// **不走** <c>EnsureAppTArch</c>（故 <c>ProcessLauncher</c>/<c>CleanupTArchFailure</c>/
/// <c>DefaultTarchProcessCleanup</c>（CloseMainWindow→Kill，<c>AcadRuntime.cs:736-808</c>）在本路径**不可达**）。</item>
/// <item><c>EnsureApp</c> 第一步即 <c>VendorGuard.EnsureNoForeignInstance</c>（<c>AcadRuntime.cs</c> →
/// <c>src/CadAgent.Core/Cad/VendorGuard.cs</c>）：**T9 起按归属处置**——<c>Own</c>（本工具残留）需
/// 显式授权才清除、<c>Unknown</c>（无窗口且未登记，可能是另一任务派发）轮询等待至超时、
/// <c>UserSession</c> **立即**抛可区分异常且**不代为关闭**。旧口径「存在任何 acad 进程即等 10s 后抛
/// 同一句文案」已被用户判定为不可接受的标准降低。异常经 <c>Open</c> 上抛后由
/// <c>TchLiveVerifier.Verify</c> 收成 <c>Blocked</c>（<c>TchLiveVerifier.cs:196-201</c>）。</item>
/// <item>守卫通过（干净窗口）时 <c>Activator.CreateInstance</c> **启动新实例**；
/// 收尾 <c>AcadRuntime.Dispose</c> 对本方实例 <c>Quit</c> 并按**本方 PID** 等待退出
/// （<c>VendorGuard.WaitForPidsExit</c>；超时未退出即 <c>OwnInstanceStopped=false</c> 且保留启动登记；只等不杀）。
/// **T9 复审 I-3 起 <c>TchLiveVerifier.Verify</c> 会读该属性并把判定降级为阻断**（此前无任何生产消费方）。</item>
/// <item>**竞态窗口（T9 复审 I-1 已闭合）**：守卫检查与 <c>CreateInstance</c> 之间存在窗口，
/// 窗口内若出现他方 acad 进程，COM 激活可能返回**既有实例**。旧实现随后无条件 <c>Quit</c> 会**退出既有实例**。
/// 现产品侧已改为：登记与 Quit 前都必须证明「手上实例由本次激活产生」（手上实例 PID ∉ 激活前快照 /
/// ∈ 本方登记 / == 本方 /p 启动进程），证明不了即**拒绝 Quit 并如实报告**；
/// 激活前快照失败时**不登记任何 PID**（M①）。本 harness 仍在进入 <c>AcadProbe</c> 之前先做
/// **归属判定**（<c>TchLiveS1DeliveryEvidence.DecideExistingInstances</c> / <c>WaitForCleanInstanceOrDecide</c>，
/// 与产品同一套 <c>VendorGuard.ScanInstances</c> 分类，只读）：<c>UserSession</c>/<c>Own</c>/枚举失败
/// → 落「未取证」并 Skip；<c>Unknown</c> → 轮询等待至超时。**T9 起不再「检出既有实例即拒绝」**，
/// 也不因「有 CAD 进程」静默跳过——每一类都落如实结论。</item>
/// <item>只读面：<c>AcadLiveSession.ProcessId</c>（<c>TchLiveVerifier.cs:429-469</c>）与修复框探针
/// <c>AcadWindows.WindowsOfProcess</c>（EnumWindows + GetWindowTextW）**只读**；
/// 发 WM_CLOSE 的 <c>AcadWindows.DismissDialogs</c> 在本路径不可达（<c>_launchedProc</c> 为 null → PID 0 早退）。</item>
/// </list>
/// </summary>
internal static class TchLiveS1DeliveryHarness
{
    public static void Run()
    {
        // ⓪ 授权门（**第一条语句**）：真机授权门 + 本 harness 显式开关，两者缺一即 Skip。
        //    纯读环境变量：未授权时不触碰 TchLiveVerifier / AcadProbe，也不创建证据目录。
        TchLiveS1DeliveryEvidence.EnsureAuthorizedOrSkip();

        string dir = TchLiveS1DeliveryEvidence.EvidenceDirectory();
        string artifact = TchLiveS1DeliveryEvidence.ArtifactPath(dir);
        // deadline 沿用既有 s3 真机用例口径（3 分钟），不另设魔法超时。
        TimeSpan deadline = TimeSpan.FromMinutes(3);

        // ① 标本在场（Skip 原因写出实际路径）
        string? src = TarchSpecimens.ArchS1();
        if (src is null)
        {
            const string why = "标本不在场（outputs/spike-xindu/drawings/arch/1114-建施-低碳中心+洗车房__t8_t8_t8.dwg）";
            TchLiveS1DeliveryEvidence.WriteNotTaken(dir, why);
            Skip.If(true, why);
            return;
        }

        // ② 既有 AutoCAD 实例**归属判定**（T9：不再「检出既有实例即拒绝」）。
        //    与产品同一套归属分类（VendorGuard.ScanInstances）：UserSession → 立即如实报告且不代为关闭；
        //    Own（本工具残留）→ 未获显式授权不代为清除；Unknown（可能是另一任务派发）→ 轮询等待至超时。
        //    任何一类未消失都落「未取证」并 Skip——**不得**静默跳过，也**不得**写成通过。
        TchLiveS1DeliveryEvidence.ExistingInstanceDecision decision =
            TchLiveS1DeliveryEvidence.WaitForCleanInstanceOrDecide();
        if (decision.MustStop)
        {
            string why = decision.Reason;
            TchLiveS1DeliveryEvidence.WriteNotTaken(dir, why);
            Skip.If(true, why);
            return;
        }

        // ③ AutoCAD 探针（四态原因如实；无既有实例时探针会激活并收尾**本方**实例）
        if (!AcadProbe.Available)
        {
            string why = AcadProbe.SkipReason;
            TchLiveS1DeliveryEvidence.WriteNotTaken(dir, why);
            Skip.If(true, why);
            return;
        }

        // 本轮证据独占：先清掉上一轮遗留产物；清不掉即拒绝执行（阻断轮次里残留的 dwg 会被误读成本轮产物）。
        if (!TchLiveS1DeliveryEvidence.ClearStaleArtifact(artifact))
        {
            const string why = "上一轮遗留产物无法清除（证据可能混淆），本轮不执行";
            TchLiveS1DeliveryEvidence.WriteNotTaken(dir, why);
            Skip.If(true, why);
            return;
        }

        string tmpSrc = Path.Combine(Path.GetTempPath(), $"tch-live-s1-real-src-{Guid.NewGuid():N}.dwg");
        TchLiveVerdict? verdict = null;
        // D2：记录门禁③ 回调实际收到的入参路径（写回后的临时产物），供报告如实写明门禁③ 跑在什么上。
        string? gateTargetPath = null;
        TchLiveS1DeliveryEvidence.S1DeliveryRun run;
        try
        {
            // 异常安全：File.Copy 与交付调用都在 DeliverAndArchive 的 try 内——
            // 任何异常都必须仍落如实证据（异常原文 + 未通过结论 + 半截产物处置），不得出现「无报告却留半截 dwg」。
            // D1：证据目录由 DeliverAndArchive 在**交付前**创建（授权门之后），成功写回才能真的落产物。
            run = TchLiveS1DeliveryEvidence.DeliverAndArchive(
                dir, src!, deadline, artifact,
                () =>
                {
                    File.Copy(src!, tmpSrc);
                    return TchWritebackService.WriteForDelivery(
                        tmpSrc, artifact, null,
                        path =>
                        {
                            gateTargetPath = path;
                            verdict = TchLiveVerifier.Gate(deadline)(path);
                            return verdict;
                        },
                        allowRegisteredLoss: false);
                },
                () => verdict,
                () => gateTargetPath);
        }
        finally
        {
            try { File.Delete(tmpSrc); } catch { /* 临时副本清理失败不改变证据 */ }
        }

        // 证据已先落盘（Blocked / 异常一律落原文），再由断言决定红绿——断言不得反过来改写证据。
        Assert.True(File.Exists(run.ReportPath), "证据报告必须落盘");
        Assert.True(
            run.Error is null,
            $"写回调用抛异常（证据已落盘 {run.ReportPath}）：{run.Error}");
        // 证据落盘自身失败会回落「未取证」报告；此时 Error 仍为 null，不得被当成通过——
        // 否则测试可绿而 report.md 写的是「未取证」（回落掩盖失败）。
        Assert.True(
            run.EvidenceError is null,
            $"证据报告落盘失败（已回落未取证报告 {run.ReportPath}，本轮取证无效）：{run.EvidenceError}");
        Assert.NotNull(run.Outcome);
        TchWritebackOutcome outcome = run.Outcome!;
        Assert.True(outcome.Ok, outcome.Reason);
        Assert.Equal(TchLiveGateState.Verified, outcome.LiveGate);
        Assert.NotNull(run.Verdict);
        TchLiveVerdict gate3 = run.Verdict!;
        Assert.False(gate3.Blocked, string.Join("；", gate3.Notes));
        Assert.True(gate3.Verified, string.Join("；", gate3.Notes));
        Assert.NotNull(gate3.EntityCount);
        // 三判据各留观测证据（判据 1 的探针有效观测、判据 2 的计数、判据 3 的句柄抽样对账）
        Assert.Contains(gate3.Notes, n => n.Contains("修复框探针：有效观测", StringComparison.Ordinal));
        Assert.Contains(gate3.Notes, n => n.Contains("真机计数", StringComparison.Ordinal));
        Assert.Contains(gate3.Notes, n => n.Contains("句柄抽样对账", StringComparison.Ordinal));
        Assert.True(File.Exists(artifact), "门禁③ 通过必须产出交付产物");
    }
}

/// <summary>
/// G3-11 s1 取证证据归档（纯字符串/文件写入，零 CAD、零 COM）。
/// 报告必须落**原文**（<c>Reason</c> / <c>Notes</c> / 门禁③ 判定逐条照抄），
/// 结论只能由 <see cref="TchWritebackOutcome"/> 与 <see cref="TchLiveVerdict"/> 的实际值推出：
/// 任一信号不成立即写「未通过」，**绝不把未验证写成通过**（写回 spec §9 红线）。
/// </summary>
internal static class TchLiveS1DeliveryEvidence
{
    /// <summary>真机授权门环境变量（与同目录既有 live 用例同一口径）。</summary>
    public const string RuntimeEnvVar = "CADAGENT_RUNTIME";

    /// <summary>真机授权门取值。</summary>
    public const string RuntimeEnvValue = "acad";

    /// <summary>本 harness 的显式开关（默认 Skip；与真机授权门同时满足才执行）。</summary>
    public const string SwitchEnvVar = "CADAGENT_LIVE_S1_DELIVERY";

    /// <summary>显式开关取值。</summary>
    public const string SwitchEnvValue = "1";

    /// <summary>结论标记：仅当交付成功 + LiveGate=Verified + 门禁③ 判定 Verified 且未 Blocked 时才写。</summary>
    public const string VerifiedMarker = "取证结论：通过（门禁③ 三判据全过）";

    /// <summary>结论标记：任一信号不成立（未验证 / 阻断 / 门禁③ 未执行）。</summary>
    public const string NotVerifiedMarker = "取证结论：未通过（未验证即阻断，原文见上）";

    /// <summary>结论标记：已授权但前置条件不满足，本轮未执行门禁③（未取证，不是通过）。</summary>
    public const string NotTakenMarker = "取证结论：未取证（前置条件不满足，未执行门禁③，原文见上）";

    /// <summary>证据目录（<c>outputs/</c> 已 gitignore，不入库）。</summary>
    public static string EvidenceDirectory() => Path.Combine(
        TarchGolden.RepoRoot(), "outputs", "tch-writeback-acceptance", "live-s1");

    /// <summary>证据报告路径。</summary>
    public static string ReportPath(string directory) => Path.Combine(directory, "report.md");

    /// <summary>交付产物路径（门禁③ 未通过时服务不落任何文件）。</summary>
    public static string ArtifactPath(string directory) => Path.Combine(directory, "live-delivered-s1.dwg");

    /// <summary>
    /// 授权判定（本 harness 的**唯一**真机入口条件）：真机授权门与本 harness 显式开关必须**同时**满足。
    /// 纯读环境变量——不触碰 <see cref="TchLiveVerifier"/> / <see cref="AcadProbe"/> 类型，
    /// 不创建证据目录，不启动/附着/结束任何进程。
    /// </summary>
    public static bool IsAuthorized() =>
        Environment.GetEnvironmentVariable(RuntimeEnvVar) == RuntimeEnvValue
        && Environment.GetEnvironmentVariable(SwitchEnvVar) == SwitchEnvValue;

    /// <summary>未授权原因（原文；缺哪一门说哪一门，与既有 Skip 文案逐字一致）。</summary>
    public static string UnauthorizedReason() =>
        Environment.GetEnvironmentVariable(RuntimeEnvVar) != RuntimeEnvValue
            ? $"未设 {RuntimeEnvVar}={RuntimeEnvValue}：真机授权门"
            : $"未设 {SwitchEnvVar}={SwitchEnvValue}：s1 交付取证显式开关（默认 Skip）";

    /// <summary>
    /// 授权门（harness 的第一条语句）：未授权即抛 <see cref="SkipException"/>。
    /// 结构保证：本方法只读环境变量，故未授权时既不进入真机路径、不创建证据目录，
    /// 也不触发 <see cref="AcadProbe"/> 的 Lazy 求值（=不 COM 激活 AutoCAD）。
    /// </summary>
    public static void EnsureAuthorizedOrSkip()
    {
        if (!IsAuthorized())
            throw new SkipException(UnauthorizedReason());
    }

    /// <summary>
    /// 既有实例处置结论（纯数据）。<see cref="Retryable"/>=true 仅用于 <c>Unknown</c>
    /// （可能是另一任务派发）——调用方据此**轮询等待**而不是立即停手。
    /// </summary>
    public sealed record ExistingInstanceDecision(bool MustStop, bool Retryable, string Reason);

    /// <summary>
    /// 既有 AutoCAD 实例的**归属判定**（纯函数：只看一次只读扫描结论，不启动/附着/关闭/杀死任何进程）。
    /// <list type="bullet">
    /// <item>无实例 → 放行。</item>
    /// <item>枚举失败 → fail-closed 停手（无法证明干净窗口）。</item>
    /// <item><c>UserSession</c> → **立即**停手并如实报告「用户会话在场，未代为关闭」。</item>
    /// <item><c>Own</c>（本工具残留）→ 停手并如实报告「未获显式授权，本轮不代为清除」。</item>
    /// <item><c>Unknown</c>（无可见窗口且未登记，可能是另一任务派发）→ 可重试，由调用方轮询等待。</item>
    /// </list>
    /// </summary>
    public static ExistingInstanceDecision DecideExistingInstances(VendorInstanceScan scan)
    {
        if (scan.EnumerationFailed)
            return new ExistingInstanceDecision(true, false,
                $"未取证（实例枚举失败，无法证明干净窗口，fail-closed 不执行）：{scan.Error}");

        if (!scan.HasAny)
            return new ExistingInstanceDecision(false, false, "无既有 AutoCAD 实例");

        if (scan.Has(VendorInstanceOwnership.UserSession))
            return new ExistingInstanceDecision(true, false,
                $"未取证（用户会话在场，未代为关闭）：{DescribeInstances(scan, VendorInstanceOwnership.UserSession)}");

        if (scan.Has(VendorInstanceOwnership.Own))
            return new ExistingInstanceDecision(true, false,
                "未取证（本工具残留实例在场，未获显式授权，本轮不代为清除）："
                + DescribeInstances(scan, VendorInstanceOwnership.Own));

        return new ExistingInstanceDecision(true, true,
            "未取证（无可见窗口且未登记的实例在场，可能是另一任务派发）："
            + DescribeInstances(scan, VendorInstanceOwnership.Unknown));
    }

    private static string DescribeInstances(VendorInstanceScan scan, VendorInstanceOwnership ownership)
    {
        var parts = scan.Instances
            .Where(i => i.Ownership == ownership)
            .Select(i => $"PID={i.Pid}"
                + (i.StartTimeUtc is DateTime t ? $"，启动时间={t:yyyy-MM-dd HH:mm:ss}Z" : "，启动时间不可读")
                + (i.HasVisibleWindow ? $"，窗口标题=\"{i.WindowTitle}\"" : "，无可见窗口"));
        return string.Join("；", parts);
    }

    /// <summary>
    /// 轮询等待至干净窗口或得出停手结论（**只读扫描**：不启动/附着/关闭/杀死任何进程）。
    /// <c>Unknown</c> 按 <see cref="VendorGuard.GuardWait"/> 有界轮询；<c>UserSession</c>/<c>Own</c>/
    /// 枚举失败**立即**返回（等也不会变，且绝不代为关闭）。
    /// </summary>
    public static ExistingInstanceDecision WaitForCleanInstanceOrDecide()
    {
        var deadline = DateTime.UtcNow + VendorGuard.GuardWait;
        while (true)
        {
            ExistingInstanceDecision decision = DecideExistingInstances(
                VendorGuard.ScanInstances(VendorProfiles.Acad));
            if (!decision.MustStop || !decision.Retryable)
                return decision;
            if (DateTime.UtcNow >= deadline)
                return decision with { Retryable = false, Reason = decision.Reason + $"（已轮询等待 {VendorGuard.GuardWait} 仍未消失）" };
            Thread.Sleep(VendorGuard.PollInterval);
        }
    }

    /// <summary>结论判定：全部信号一致为真才允许写「通过」。</summary>
    public static bool IsVerified(TchWritebackOutcome outcome, TchLiveVerdict? verdict)
        => outcome.Ok
           && outcome.LiveGate == TchLiveGateState.Verified
           && verdict is { Verified: true, Blocked: false };

    /// <summary>
    /// 清除上一轮遗留产物（本轮证据独占）。返回是否已确保「无遗留产物」——
    /// 清不掉时返回 false，调用方必须据此拒绝执行本轮（否则阻断轮次里残留的 dwg 会被误读成本轮产物）。
    /// 产物路径被**同名目录**占用时同样按「清不掉」处理（fail-closed）：
    /// <c>File.Exists</c> 对目录恒为 false，故原实现会误报「已清除」，而后续落盘必然失败。
    /// </summary>
    public static bool ClearStaleArtifact(string artifactPath)
    {
        try
        {
            if (File.Exists(artifactPath))
                File.Delete(artifactPath);
            return !File.Exists(artifactPath) && !Directory.Exists(artifactPath);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 拼装取证报告（纯函数；LF 行尾）。
    /// <paramref name="gateTargetPath"/>：门禁③ 回调（<c>liveVerify</c>）**实际收到的入参路径**
    /// （写回流程内部的临时产物 <c>tempOutput</c>），由交付方记录后回传；未记录时报告如实写「未记录」，
    /// **不**据此推断门禁③ 跑在最终交付路径上。
    /// </summary>
    public static string Compose(
        string specimenPath,
        TimeSpan deadline,
        TchWritebackOutcome outcome,
        TchLiveVerdict? verdict,
        string artifactPath,
        string? gateTargetPath = null)
    {
        var lines = new List<string>
        {
            "# G3-11 s1 真机取证报告（门禁③ / WriteForDelivery）",
            string.Empty,
            $"- 取证时间（UTC）：{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}",
            $"- 标本：{specimenPath}",
            $"- 门禁③ deadline：{deadline}",
            "- 交付入口：TchWritebackService.WriteForDelivery(source, output, plans: null, liveVerify: TchLiveVerifier.Gate(deadline), allowRegisteredLoss: false)",
            string.Empty,
            "## 写回结果（原文）",
            string.Empty,
            $"- Ok：{outcome.Ok}",
            $"- LiveGate：{outcome.LiveGate}",
            $"- TchWritten / TchExpected：{outcome.TchWritten} / {outcome.TchExpected}",
            $"- Reason（原文）：{outcome.Reason ?? "<null>"}",
            $"- Dropped（{outcome.Dropped.Count} 项）：",
        };
        foreach (TchDroppedItem drop in outcome.Dropped)
            lines.Add($"  - {drop.Layer} {drop.TypeFullName}#{drop.Handle:X}：{drop.Reason}");

        lines.Add($"- Notes（原文，{outcome.Notes.Count} 项）：");
        foreach (string note in outcome.Notes)
            lines.Add($"  - {note}");

        lines.Add(string.Empty);
        lines.Add("## 门禁③ 判定（原文）");
        lines.Add(string.Empty);
        if (verdict is null)
        {
            lines.Add(string.IsNullOrWhiteSpace(gateTargetPath)
                ? "- 未执行：交付入口在门禁③ 之前已被更早的闸口阻断（原文见上），门禁③ 判定为空。"
                : $"- 判定为空：门禁③ 回调入参（原文）：{gateTargetPath}；调用未返回判定（抛异常），执行状态见下节。");
        }
        else
        {
            lines.Add($"- Verified：{verdict.Verified}");
            lines.Add($"- Blocked：{verdict.Blocked}");
            lines.Add($"- EntityCount：{(verdict.EntityCount is int count ? count.ToString() : "<null>")}");
            lines.Add($"- Notes（原文，{verdict.Notes.Count} 项）：");
            foreach (string note in verdict.Notes)
                lines.Add($"  - {note}");
        }

        // D2：门禁③ 是否执行**只看判定是否为空**——不看 outcome.LiveGate
        //（成功赋值只在成功路径；fail-closed / 异常路径一律回落默认 NotInjected）。
        lines.Add(string.Empty);
        lines.Add("## 门禁③ 执行状态与结论依据");
        lines.Add(string.Empty);
        lines.Add(GateExecutionLine(verdict, gateTargetPath));
        lines.Add(GateTargetLine(verdict, gateTargetPath, artifactPath));
        lines.Add(LiveGateCaveatLine(outcome, verdict));
        lines.Add(ConclusionBasisLine(outcome, verdict));

        lines.Add(string.Empty);
        lines.Add("## 产物");
        lines.Add(string.Empty);
        lines.Add(ArtifactLine(artifactPath, "- 无：目标路径不落任何文件（闸口未全过 / 本轮未执行）"));

        lines.Add(string.Empty);
        lines.Add(IsVerified(outcome, verdict) ? VerifiedMarker : NotVerifiedMarker);
        lines.Add(string.Empty);
        return string.Join("\n", lines);
    }

    /// <summary>
    /// D2：门禁③ 执行状态行。判定非空 ⇒ **已执行**（原文照抄在前节）；
    /// 判定为空但回调入参已记录 ⇒ **已调用但未取得判定**；两者皆空 ⇒ **未执行**。
    /// </summary>
    private static string GateExecutionLine(TchLiveVerdict? verdict, string? gateTargetPath)
    {
        if (verdict is not null)
            return "- 门禁③ 执行状态：**已执行**（本轮门禁③ 判定非空，原文见「门禁③ 判定」节）——不得读作「门禁③ 没跑」。";
        if (!string.IsNullOrWhiteSpace(gateTargetPath))
            return $"- 门禁③ 执行状态：**已调用但未取得判定**（回调入参原文：{gateTargetPath}）——"
                + "不得读作「门禁③ 通过」，也不得读作「门禁③ 没跑」。";
        return "- 门禁③ 执行状态：**未执行**（本轮未触达门禁③ 回调，判定为空）。";
    }

    /// <summary>D2：门禁③ 判定对象行——记录了就写原文路径；没记录就如实写「未记录」，不得推断成最终交付路径。</summary>
    private static string GateTargetLine(TchLiveVerdict? verdict, string? gateTargetPath, string artifactPath)
    {
        if (string.IsNullOrWhiteSpace(gateTargetPath))
        {
            return verdict is null
                ? "- 门禁③ 判定对象：无（本轮无判定）。"
                : $"- 门禁③ 判定对象：调用方未回传门禁③ 回调入参路径（未记录）——"
                    + $"不得据此认为门禁③ 判定针对最终交付路径 {artifactPath}。";
        }

        if (verdict is null)
            return $"- 门禁③ 判定对象：回调入参（原文）{gateTargetPath}；未取得判定。";

        return string.Equals(gateTargetPath, artifactPath, StringComparison.OrdinalIgnoreCase)
            ? $"- 门禁③ 判定对象（原文）：{gateTargetPath}（即最终交付路径）。"
            : $"- 门禁③ 判定对象（原文）：{gateTargetPath}——写回流程内部 liveVerify 的入参（写回后的临时产物），"
                + $"**不是**最终交付路径 {artifactPath}。";
    }

    /// <summary>D2：LiveGate 口径行——成功赋值只在成功路径，故它不足以说明门禁③ 有没有跑。</summary>
    private static string LiveGateCaveatLine(TchWritebackOutcome outcome, TchLiveVerdict? verdict)
    {
        if (verdict is null)
            return $"- LiveGate 口径：outcome.LiveGate={outcome.LiveGate}；本轮无门禁③ 判定，结论以写回结果为准。";
        return $"- LiveGate 口径：outcome.LiveGate={outcome.LiveGate} 只说明交付结果有没有带上「门禁③ 通过」状态"
            + "（成功赋值只在成功路径），**不说明门禁③ 有没有跑**；门禁③ 是否执行以判定是否为空为准。";
    }

    /// <summary>D2：结论依据行——门禁③ 判定通过**不构成**已验证交付；G3-11 未闭合。</summary>
    private static string ConclusionBasisLine(TchWritebackOutcome outcome, TchLiveVerdict? verdict)
    {
        if (IsVerified(outcome, verdict))
            return "- 结论依据：交付成功（Ok=True）+ LiveGate=Verified + 门禁③ 判定 Verified 且未 Blocked，三者一致。";
        return "- 结论依据：交付未完成或门禁③ 判定未放行（原文见上）；门禁③ 判定结果**不构成已验证交付**，"
            + "G3-11 仍未闭合。";
    }

    /// <summary>把报告落盘（UTF-8 无 BOM、LF），返回报告路径。</summary>
    public static string Write(
        string directory,
        string specimenPath,
        TimeSpan deadline,
        TchWritebackOutcome outcome,
        TchLiveVerdict? verdict,
        string artifactPath,
        string? gateTargetPath = null)
    {
        Directory.CreateDirectory(directory);
        string path = ReportPath(directory);
        File.WriteAllText(
            path, normalize(Compose(specimenPath, deadline, outcome, verdict, artifactPath, gateTargetPath)));
        return path;
    }

    /// <summary>
    /// 已授权但前置条件不满足：落「未取证」诊断（原文），并清掉上一轮遗留产物。
    /// **绝不抛异常**：<see cref="ClearStaleArtifact"/> 在 <c>File.Delete</c> 因任何原因抛错时返回 false
    /// （含「路径上根本没有普通文件」的情形：目录占用 / ACL / 超长路径），此时必须仍写出如实报告，
    /// 不得因读产物大小失败而落成「没有证据」。
    /// </summary>
    public static string WriteNotTaken(string directory, string reason)
    {
        Directory.CreateDirectory(directory);
        string artifact = ArtifactPath(directory);
        bool cleared = ClearStaleArtifact(artifact);
        var lines = new List<string>
        {
            "# G3-11 s1 真机取证报告（门禁③ / WriteForDelivery）",
            string.Empty,
            $"- 取证时间（UTC）：{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}",
            "- 本轮未执行门禁③：前置条件不满足（原文见下）。",
            $"- 前置条件未满足原因（原文）：{reason}",
            string.Empty,
            "## 产物",
            string.Empty,
            cleared
                ? "- 无：本轮未执行，上一轮遗留产物已清除。"
                : $"- 上一轮遗留产物仍在（清除失败）：{artifact}（{ArtifactSizeText(artifact)}）——**不是本轮产物**。",
            string.Empty,
            NotTakenMarker,
            string.Empty,
        };
        string path = ReportPath(directory);
        File.WriteAllText(path, normalize(string.Join("\n", lines)));
        return path;
    }

    /// <summary>
    /// 异常路径取证：交付调用抛异常时**仍必须落如实证据**（异常原文 + 未通过结论），
    /// 且不得留下无说明的半截产物——先尝试清除；清不掉则在报告里点名并声明**不是已验证交付物**。
    /// <para/>
    /// D2：异常抛出**前**若门禁③ 已被调用（<paramref name="gateTargetPath"/> 有记录）或已取得判定
    /// （<paramref name="verdict"/> 非空），报告必须明说「已执行 / 已调用」，不得沿用
    /// 「也未取得门禁③ 判定」的旧措辞把门禁③ 说成没跑；反之也不得据此声称已验证交付。
    /// </summary>
    public static string WriteFailed(
        string directory,
        string specimenPath,
        TimeSpan deadline,
        string artifactPath,
        Exception error,
        TchLiveVerdict? verdict = null,
        string? gateTargetPath = null)
    {
        Directory.CreateDirectory(directory);
        bool cleared = ClearStaleArtifact(artifactPath);
        bool gateTouched = verdict is not null || !string.IsNullOrWhiteSpace(gateTargetPath);
        var lines = new List<string>
        {
            "# G3-11 s1 真机取证报告（门禁③ / WriteForDelivery）",
            string.Empty,
            $"- 取证时间（UTC）：{DateTime.UtcNow:yyyy-MM-dd HH:mm:ss}",
            $"- 标本：{specimenPath}",
            $"- 门禁③ deadline：{deadline}",
            gateTouched
                ? "- 本轮交付调用**抛出异常**：未取得写回结果（原文见下）；门禁③ 执行状态见「门禁③ 执行状态与结论依据」节。"
                : "- 本轮交付调用**抛出异常**：未取得写回结果，也未取得门禁③ 判定（原文见下）。",
            string.Empty,
            "## 异常（原文）",
            string.Empty,
            "```",
            error.ToString(),
            "```",
            string.Empty,
            "## 门禁③ 执行状态与结论依据",
            string.Empty,
            GateExecutionLine(verdict, gateTargetPath),
            GateTargetLine(verdict, gateTargetPath, artifactPath),
            "- 结论依据：交付调用抛异常（原文见上）；门禁③ 判定结果**不构成已验证交付**，G3-11 仍未闭合。",
        };
        if (verdict is not null)
        {
            lines.Add($"- Verified：{verdict.Verified}");
            lines.Add($"- Blocked：{verdict.Blocked}");
            lines.Add($"- EntityCount：{(verdict.EntityCount is int count ? count.ToString() : "<null>")}");
            lines.Add($"- Notes（原文，{verdict.Notes.Count} 项）：");
            foreach (string note in verdict.Notes)
                lines.Add($"  - {note}");
        }

        lines.Add(string.Empty);
        lines.Add("## 产物");
        lines.Add(string.Empty);
        lines.Add(cleared
            ? "- 无：异常路径下未留下任何产物（半截产物已清除）。"
            : $"- 异常路径残留产物仍在（清除失败）：{artifactPath}（{ArtifactSizeText(artifactPath)}）——**未经门禁③ 验证，不是已验证交付物**。");
        lines.Add(string.Empty);
        lines.Add(NotVerifiedMarker);
        lines.Add(string.Empty);

        string path = ReportPath(directory);
        File.WriteAllText(path, normalize(string.Join("\n", lines)));
        return path;
    }

    /// <summary>
    /// 交付 + 取证一次跑完的结果（异常路径 Outcome/Verdict 为 null，Error 非空）。
    /// <paramref name="EvidenceError"/>：证据落盘自身失败（成功路径或异常路径均可能）时捕获到的异常——
    /// 回落 <c>WriteNotTaken</c> 只保证「仍有报告」，**不得**把它当成「没有失败」：
    /// <c>Error</c> 为 null 只说明交付调用没抛，证据是否按预期落盘必须看本字段。
    /// </summary>
    internal sealed record S1DeliveryRun(
        TchWritebackOutcome? Outcome, TchLiveVerdict? Verdict, string ReportPath, Exception? Error,
        Exception? EvidenceError = null);

    /// <summary>
    /// 异常安全的「交付 + 取证」：<paramref name="deliver"/> 抛任何异常都必须**仍写出如实证据**
    /// （异常原文 + 未通过结论 + 半截产物处置），绝不允许出现「没有 report.md 却留下半截 dwg」。
    /// 证据落盘自身失败时退一步落「未取证」诊断（原文为落盘失败原因），**并把该异常经
    /// <see cref="S1DeliveryRun.EvidenceError"/> 回传**（回落不得静默降级）；再失败才上抛（无证据即测试红）。
    /// <para/>
    /// D1：**交付前**必须确保证据目录存在。写回成功路径以 <c>File.Move(tempOutput, outputDwg)</c>
    /// 落目标路径，目标目录缺失时抛 <see cref="DirectoryNotFoundException"/>，产品按 fail-closed 记为失败
    /// （正确的产品行为——<c>TchWritebackService</c> 全程不建目录，交付方负责建目录）。
    /// 目录建不出来即**不交付**（交付必然失败），按异常路径落证据。
    /// <para/>
    /// D2：<paramref name="gateTargetReader"/> 回传门禁③ 回调实际收到的入参路径（写回后的临时产物），
    /// 供报告如实写明门禁③ 跑在什么上；回传失败不改变证据（按未记录处理）。
    /// </summary>
    public static S1DeliveryRun DeliverAndArchive(
        string directory,
        string specimenPath,
        TimeSpan deadline,
        string artifactPath,
        Func<TchWritebackOutcome> deliver,
        Func<TchLiveVerdict?> verdictReader,
        Func<string?>? gateTargetReader = null)
    {
        // D1：先建证据目录，再交付。只建**父**目录——产物路径上的遗留占用（同名目录）不动，
        // 「清不掉」的语义由 ClearStaleArtifact 保持，不因建父目录而静默放行。
        Exception? error = null;
        try
        {
            Directory.CreateDirectory(directory);
        }
        catch (Exception ex)
        {
            error = ex;
        }

        TchWritebackOutcome? outcome = null;
        if (error is null)
        {
            try
            {
                outcome = deliver();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        }

        string? gateTargetPath = null;
        try
        {
            gateTargetPath = gateTargetReader?.Invoke();
        }
        catch
        {
            gateTargetPath = null; // 记录判定对象失败不得改变证据（按未记录如实写）
        }

        string reportPath;
        Exception? evidenceError = null;
        try
        {
            reportPath = error is null
                ? Write(directory, specimenPath, deadline, outcome!, verdictReader(), artifactPath, gateTargetPath)
                : WriteFailed(
                    directory, specimenPath, deadline, artifactPath, error,
                    SafeReadVerdict(verdictReader), gateTargetPath);
        }
        catch (Exception ex)
        {
            evidenceError = ex;
            reportPath = WriteNotTaken(
                directory,
                $"证据报告落盘失败（{ex.GetType().Name}: {ex.Message}）");
        }

        return new S1DeliveryRun(
            outcome, error is null ? verdictReader() : null, reportPath, error, evidenceError);
    }

    /// <summary>读判定（仅用于异常路径的报告披露）：读失败按「未取得判定」处理，绝不牵连证据落盘。</summary>
    private static TchLiveVerdict? SafeReadVerdict(Func<TchLiveVerdict?> reader)
    {
        try
        {
            return reader();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 产物行（绝不抛异常）：存在给字节数；不存在给 <paramref name="absentText"/>；
    /// 大小读不到（占用 / ACL / 超长路径 / 已消失）给异常原文——证据写入路径不得因读产物而失败。
    /// </summary>
    private static string ArtifactLine(string artifactPath, string absentText)
    {
        try
        {
            var info = new FileInfo(artifactPath);
            if (!info.Exists)
                return absentText;
            return $"- {artifactPath}（{info.Length} 字节）";
        }
        catch (Exception ex)
        {
            return $"- {artifactPath}（大小不可读：{ex.GetType().Name}: {ex.Message}）";
        }
    }

    /// <summary>产物大小描述（绝不抛异常；读不到就写原文）。</summary>
    private static string ArtifactSizeText(string artifactPath)
    {
        try
        {
            var info = new FileInfo(artifactPath);
            return info.Exists ? $"{info.Length} 字节" : "路径上无普通文件";
        }
        catch (Exception ex)
        {
            return $"大小不可读：{ex.GetType().Name}: {ex.Message}";
        }
    }

    private static string normalize(string text) => text.Replace("\r\n", "\n").Replace("\r", "\n");
}

/// <summary>
/// 授权门钉住（I2）：harness 的「默认 Skip / 绝不触碰 CAD」是本任务最承重的性质，必须由测试钉住，
/// 不能只靠代码审查 + 一次手工实跑。
/// <para/>
/// **必须与真机用例同属 <c>AcadLive</c> 集合**：本类会临时改写进程级环境变量；若与
/// <see cref="TchLiveVerifierRealAutoCadTests"/> 并行，可能把真机 harness 误判成「已授权」而触碰 CAD。
/// </summary>
[Trait("Category", "RequiresAutoCAD")]
[Collection("AcadLive")]
public class TchLiveS1DeliveryEvidenceTests : IDisposable
{
    // T9 复审第三轮 Minor-6：本类**从不激活**——授权门在 harness 第一条语句拦下，且只读
    // AcadProbe.Evaluations 计数器（读计数器不触发求值）。故**不得** opt-in 真实 COM 激活：
    // 那等于对本类撤掉 fail-loud 结构性保护（忘记注入即变红），而本类根本不需要它。
    // 构造函数已删除（不再改写任何全局缝）。
    //
    // T9 复审第四轮 Minor-7：本类既已不再 opt-in，Dispose 就**不得**再无条件 Restore* 三条缝——
    // 那会跨类覆盖他人**显式**的 opt-in（并行/串行交错的真机类会被静默打回 fail-loud）。
    // 本类从不改写任何缝，故 Dispose 为空（保持 IDisposable 以兼容既有 pin 用例的 `pin.Dispose()`）。

    public void Dispose()
    {
        // 无条件 Restore* 已移除（Minor-7）：本类从不 opt-in，不得覆盖他人显式 opt-in。
    }

    /// <summary>证据现状快照（目录存在性 + report.md 存在性/字节/写入时间）：未授权调用前后必须完全一致。</summary>
    private static (bool DirExists, bool ReportExists, byte[]? ReportBytes, DateTime ReportWriteUtc) Snapshot(
        string evidenceDir)
    {
        string reportPath = TchLiveS1DeliveryEvidence.ReportPath(evidenceDir);
        bool reportExists = File.Exists(reportPath);
        return (
            Directory.Exists(evidenceDir),
            reportExists,
            reportExists ? File.ReadAllBytes(reportPath) : null,
            File.GetLastWriteTimeUtc(reportPath));
    }

    private static bool SameBytes(byte[]? a, byte[]? b)
        => a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);

    /// <summary>
    /// 四种组合：双门齐备 / 仅真机授权门 / 仅本 harness 开关 / 都无。
    /// 未授权时调用 harness 本体，必须在**第一条语句**被授权门拦下：
    /// 不进入真机路径、不创建/改写证据、不求值 <see cref="AcadProbe"/>（=不 COM 激活 AutoCAD）。
    /// </summary>
    [Theory]
    [InlineData(null, null, false, "未设 CADAGENT_RUNTIME=acad：真机授权门")]
    [InlineData("acad", null, false, "未设 CADAGENT_LIVE_S1_DELIVERY=1：s1 交付取证显式开关（默认 Skip）")]
    [InlineData(null, "1", false, "未设 CADAGENT_RUNTIME=acad：真机授权门")]
    [InlineData("acad", "1", true, "")]
    public void Authorization_RequiresBothEnvVars_AndUnauthorizedRunTouchesNothing(
        string? runtimeValue, string? switchValue, bool expectedAuthorized, string expectedSkipReason)
    {
        string? prevRuntime = Environment.GetEnvironmentVariable(TchLiveS1DeliveryEvidence.RuntimeEnvVar);
        string? prevSwitch = Environment.GetEnvironmentVariable(TchLiveS1DeliveryEvidence.SwitchEnvVar);
        string evidenceDir = TchLiveS1DeliveryEvidence.EvidenceDirectory();
        (bool DirExists, bool ReportExists, byte[]? ReportBytes, DateTime ReportWriteUtc) before = Snapshot(evidenceDir);
        int probeEvaluationsBefore = AcadProbe.Evaluations;
        try
        {
            Environment.SetEnvironmentVariable(TchLiveS1DeliveryEvidence.RuntimeEnvVar, runtimeValue);
            Environment.SetEnvironmentVariable(TchLiveS1DeliveryEvidence.SwitchEnvVar, switchValue);

            Assert.Equal(expectedAuthorized, TchLiveS1DeliveryEvidence.IsAuthorized());

            if (expectedAuthorized)
                return; // 已授权：此处**不得**调用 harness 本体（会触碰真机）

            SkipException skip = Assert.Throws<SkipException>(() => TchLiveS1DeliveryHarness.Run());
            Assert.Equal(expectedSkipReason, skip.Message);

            (bool DirExists, bool ReportExists, byte[]? ReportBytes, DateTime ReportWriteUtc) after = Snapshot(evidenceDir);
            Assert.True(before.DirExists == after.DirExists, "未授权时不得创建证据目录");
            Assert.True(before.ReportExists == after.ReportExists, "未授权时不得产出报告");
            Assert.True(SameBytes(before.ReportBytes, after.ReportBytes), "未授权时不得改写已有报告");
            Assert.True(
                before.ReportWriteUtc == after.ReportWriteUtc,
                "未授权时不得重写已有报告（写入时间变了）");
            Assert.True(
                probeEvaluationsBefore == AcadProbe.Evaluations,
                "未授权时不得触达真机探针（AcadProbe 求值会 COM 激活 AutoCAD）");
        }
        finally
        {
            Environment.SetEnvironmentVariable(TchLiveS1DeliveryEvidence.RuntimeEnvVar, prevRuntime);
            Environment.SetEnvironmentVariable(TchLiveS1DeliveryEvidence.SwitchEnvVar, prevSwitch);
        }
    }

    /// <summary>
    /// 授权门不得被后续代码越过：即使前置条件全部不满足（标本缺席 / 既有实例在场），未授权时也不得写任何证据
    /// （授权门在「标本 / 既有实例 / 探针 / 清遗留」全部检查之前）。
    /// </summary>
    [Fact]
    public void Unauthorized_NeverWritesEvidence_EvenWhenPreconditionsWouldFail()
    {
        string? prevRuntime = Environment.GetEnvironmentVariable(TchLiveS1DeliveryEvidence.RuntimeEnvVar);
        string? prevSwitch = Environment.GetEnvironmentVariable(TchLiveS1DeliveryEvidence.SwitchEnvVar);
        string evidenceDir = TchLiveS1DeliveryEvidence.EvidenceDirectory();
        (bool DirExists, bool ReportExists, byte[]? ReportBytes, DateTime ReportWriteUtc) before = Snapshot(evidenceDir);
        int probeEvaluationsBefore = AcadProbe.Evaluations;
        try
        {
            Environment.SetEnvironmentVariable(TchLiveS1DeliveryEvidence.RuntimeEnvVar, null);
            Environment.SetEnvironmentVariable(TchLiveS1DeliveryEvidence.SwitchEnvVar, null);

            Assert.Throws<SkipException>(() => TchLiveS1DeliveryHarness.Run());

            (bool DirExists, bool ReportExists, byte[]? ReportBytes, DateTime ReportWriteUtc) after = Snapshot(evidenceDir);
            Assert.True(before.DirExists == after.DirExists, "未授权时不得创建证据目录");
            Assert.True(before.ReportExists == after.ReportExists, "未授权时不得产出报告");
            Assert.True(SameBytes(before.ReportBytes, after.ReportBytes), "未授权时不得改写已有报告");
            Assert.True(
                before.ReportWriteUtc == after.ReportWriteUtc,
                "未授权时不得重写已有报告（写入时间变了）");
            Assert.True(
                probeEvaluationsBefore == AcadProbe.Evaluations,
                "未授权时不得触达真机探针");
        }
        finally
        {
            Environment.SetEnvironmentVariable(TchLiveS1DeliveryEvidence.RuntimeEnvVar, prevRuntime);
            Environment.SetEnvironmentVariable(TchLiveS1DeliveryEvidence.SwitchEnvVar, prevSwitch);
        }
    }
}
