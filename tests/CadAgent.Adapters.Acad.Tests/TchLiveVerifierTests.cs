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

    /// <summary>计数不符（AutoCAD 模型空间计数 ≠ 文件基线）→ Blocked=true。</summary>
    [Fact]
    public void Verify_CountMismatch_ReturnsBlocked()
    {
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
}

/// <summary>
/// 门禁③ 真机用例（AutoCAD 2017 + 天正 V10 在场才跑）：
/// 守卫链照同目录 live 测试惯例（CADAGENT_RUNTIME=acad 授权门 → 标本 → AcadProbe 四态）。
/// 既有 acad 实例/授权提示框阻挡 → 如实 Skip（原因即实际现象），绝不伪造通过。
/// </summary>
[Trait("Category", "RequiresAutoCAD")]
[Collection("AcadLive")]
public class TchLiveVerifierRealAutoCadTests
{
    [SkippableFact]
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
    /// 授权已给但前置条件不满足（标本缺席 / AutoCAD 探针四态不可用）时，先落「未取证」诊断（原文）再如实 Skip。
    /// 证据**先落盘再断言**：Blocked / 未取证一律落原文，绝不把未验证改写成通过。
    /// </summary>
    [SkippableFact]
    public void Deliver_ArchS1_WriteForDelivery_LiveGate_ArchivesEvidence()
    {
        // ⓪ 真机授权门 + 本 harness 显式开关（两者缺一即 Skip；两门都在任何 CAD 触碰之前）
        Skip.IfNot(
            Environment.GetEnvironmentVariable(TchLiveS1DeliveryEvidence.RuntimeEnvVar)
                == TchLiveS1DeliveryEvidence.RuntimeEnvValue,
            "未设 CADAGENT_RUNTIME=acad：真机授权门");
        Skip.IfNot(
            Environment.GetEnvironmentVariable(TchLiveS1DeliveryEvidence.SwitchEnvVar)
                == TchLiveS1DeliveryEvidence.SwitchEnvValue,
            $"未设 {TchLiveS1DeliveryEvidence.SwitchEnvVar}=1：s1 交付取证显式开关（默认 Skip）");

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

        // ② AutoCAD 探针（四态原因如实；既有实例由探针第四态守卫，不并发激活）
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
        File.Copy(src!, tmpSrc);
        TchLiveVerdict? verdict = null;
        TchWritebackOutcome outcome;
        try
        {
            outcome = TchWritebackService.WriteForDelivery(
                tmpSrc, artifact, null,
                path =>
                {
                    verdict = TchLiveVerifier.Gate(deadline)(path);
                    return verdict;
                },
                allowRegisteredLoss: false);
        }
        finally
        {
            File.Delete(tmpSrc);
        }

        // 证据先落盘（Blocked 落原文），再由断言决定红绿——断言不得反过来改写证据。
        string reportPath = TchLiveS1DeliveryEvidence.Write(dir, src!, deadline, outcome, verdict, artifact);

        Assert.True(File.Exists(reportPath), "证据报告必须落盘");
        Assert.True(outcome.Ok, outcome.Reason);
        Assert.Equal(TchLiveGateState.Verified, outcome.LiveGate);
        Assert.NotNull(verdict);
        Assert.False(verdict!.Blocked, string.Join("；", verdict.Notes));
        Assert.True(verdict.Verified, string.Join("；", verdict.Notes));
        Assert.NotNull(verdict.EntityCount);
        // 三判据各留观测证据（判据 1 的探针有效观测、判据 2 的计数、判据 3 的句柄抽样对账）
        Assert.Contains(verdict.Notes, n => n.Contains("修复框探针：有效观测", StringComparison.Ordinal));
        Assert.Contains(verdict.Notes, n => n.Contains("真机计数", StringComparison.Ordinal));
        Assert.Contains(verdict.Notes, n => n.Contains("句柄抽样对账", StringComparison.Ordinal));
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

    /// <summary>结论判定：全部信号一致为真才允许写「通过」。</summary>
    public static bool IsVerified(TchWritebackOutcome outcome, TchLiveVerdict? verdict)
        => outcome.Ok
           && outcome.LiveGate == TchLiveGateState.Verified
           && verdict is { Verified: true, Blocked: false };

    /// <summary>
    /// 清除上一轮遗留产物（本轮证据独占）。返回是否已确保「无遗留产物」——
    /// 清不掉时返回 false，调用方必须据此拒绝执行本轮（否则阻断轮次里残留的 dwg 会被误读成本轮产物）。
    /// </summary>
    public static bool ClearStaleArtifact(string artifactPath)
    {
        try
        {
            if (File.Exists(artifactPath))
                File.Delete(artifactPath);
            return !File.Exists(artifactPath);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>拼装取证报告（纯函数；LF 行尾）。</summary>
    public static string Compose(
        string specimenPath,
        TimeSpan deadline,
        TchWritebackOutcome outcome,
        TchLiveVerdict? verdict,
        string artifactPath)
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
            lines.Add("- 未执行：交付入口在门禁③ 之前已被更早的闸口阻断（原文见上），门禁③ 判定为空。");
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

        lines.Add(string.Empty);
        lines.Add("## 产物");
        lines.Add(string.Empty);
        lines.Add(File.Exists(artifactPath)
            ? $"- {artifactPath}（{new FileInfo(artifactPath).Length} 字节）"
            : "- 无：目标路径不落任何文件（闸口未全过 / 本轮未执行）");

        lines.Add(string.Empty);
        lines.Add(IsVerified(outcome, verdict) ? VerifiedMarker : NotVerifiedMarker);
        lines.Add(string.Empty);
        return string.Join("\n", lines);
    }

    /// <summary>把报告落盘（UTF-8 无 BOM、LF），返回报告路径。</summary>
    public static string Write(
        string directory,
        string specimenPath,
        TimeSpan deadline,
        TchWritebackOutcome outcome,
        TchLiveVerdict? verdict,
        string artifactPath)
    {
        Directory.CreateDirectory(directory);
        string path = ReportPath(directory);
        File.WriteAllText(path, normalize(Compose(specimenPath, deadline, outcome, verdict, artifactPath)));
        return path;
    }

    /// <summary>已授权但前置条件不满足：落「未取证」诊断（原文），并清掉上一轮遗留产物。</summary>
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
                : $"- 上一轮遗留产物仍在（清除失败）：{artifact}（{new FileInfo(artifact).Length} 字节）——**不是本轮产物**。",
            string.Empty,
            NotTakenMarker,
            string.Empty,
        };
        string path = ReportPath(directory);
        File.WriteAllText(path, normalize(string.Join("\n", lines)));
        return path;
    }

    private static string normalize(string text) => text.Replace("\r\n", "\n").Replace("\r", "\n");
}
