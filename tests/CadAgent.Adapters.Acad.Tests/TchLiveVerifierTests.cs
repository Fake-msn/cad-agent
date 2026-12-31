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
}
