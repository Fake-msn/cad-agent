using System.Diagnostics;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using CadAgent.Core.Cad;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Adapters.Acad;

/// <summary>
/// 门禁③真机验证的文件基线（我方读侧从待验证 DWG 自身读出，零 COM）：
/// <paramref name="EntityCount"/> = 模型空间实体数（与 AutoCAD COM <c>ModelSpace().Count</c> 同口径）；
/// <paramref name="UnknownEntityCount"/> = 其中未知图元数（TCH 对象在 ACadSharp 里为 UnknownEntity）。
/// </summary>
internal sealed record TchLiveBaseline(int EntityCount, int UnknownEntityCount)
{
    /// <summary>
    /// 句柄抽样（判据补强）：模型空间实体句柄抽样（含天正 UnknownEntity 与常规实体，上限 64 个），
    /// 真机打开后必须逐个可在文档数据库内解析（<c>Document.HandleToObject</c>），证明对象真的进了真机文档。
    /// </summary>
    public IReadOnlyList<ulong> SampledHandles { get; init; } = Array.Empty<ulong>();
}

/// <summary>
/// 写回 P1 Task 7：门禁③（真机验证门，spec §6.1 ③ / §6.3）。
/// 判据（全部满足才 <c>Verified=true</c>）：
/// <list type="number">
/// <item>AutoCAD 打开待验证 DWG 期间及返回后<b>不弹修复框</b>（按标题针轮询该进程顶层窗口）；</item>
/// <item><b>天正对象/实体计数守恒</b>：COM <c>ModelSpace().Count</c> 必须等于文件自身（我方读侧基线）
/// 的模型空间实体数（基线已含 TCH 对象=UnknownEntity；源↔输出守恒由门禁①② 负责）。</item>
/// </list>
/// 门禁不降级（spec §6.3 / §9）：运行时不可用、无基线、修复框检出、计数不符、打开超时/抛错、
/// 修复框探针从未有效观测（ProcessId≤0）或探针持续失败 一律 <c>Verified=false, Blocked=true</c>，
/// 绝不记为通过。
/// 共享判定类型 <see cref="TchLiveVerdict"/> 在 Core（Data 不引用本程序集，服务经委托注入本门）。
/// 绝不关闭/结束任何非本方进程：运行时由 <see cref="AcadRuntime"/> 启动并自带 VendorGuard 守卫与归属校验。
/// </summary>
public static class TchLiveVerifier
{
    /// <summary>
    /// 修复/恢复框标题针（大小写不敏感，<see cref="AcadWindows.TitleMatchesAny"/> 口径）：
    /// AutoCAD 打开损坏 DWG 时弹出「图形修复管理器 / 修复 / Drawing Recovery / corrupt」等框。
    /// 待验证文件名由服务生成（<c>tch-wb-out-{guid}.dwg</c>），不会与这些针撞名。
    /// </summary>
    public static readonly string[] RepairDialogTitleNeedles =
    {
        "修复", "图形修复", "修复管理器", "recovery", "recover", "损坏", "corrupt",
    };

    /// <summary>真机会话缝（单测注入假会话，绝不碰真机；默认真实 <see cref="AcadLiveSession"/>）。</summary>
    internal interface ITchLiveCadSession : IDisposable
    {
        /// <summary>运行时可用性（false → 立即按不可用阻断，不尝试打开图纸）。</summary>
        bool IsAvailable { get; }

        /// <summary>不可用原因（<see cref="IsAvailable"/> 为 false 时入 Notes）。</summary>
        string UnavailableReason { get; }

        /// <summary>AutoCAD 进程 ID（0=不可判定；看门狗只扫描该进程的窗口，绝不跨进程）。</summary>
        int ProcessId { get; }

        /// <summary>打开待验证 DWG（可能阻塞：看门狗在调用线程之外轮询弹框；失败抛异常 → 阻断）。</summary>
        void Open(string dwgPath);

        /// <summary>COM 模型空间实体数（<c>ModelSpace().Count</c>）。</summary>
        int EntityCount();

        /// <summary>句柄抽样对账：返回给定句柄中在真机文档内可解析（<c>HandleToObject</c>）的子集。</summary>
        IReadOnlyList<ulong> ResolveHandles(IReadOnlyList<ulong> handles);

        /// <summary>关闭文档（不存盘）。</summary>
        void Close();

        /// <summary>
        /// 收尾是否**确认**本方 AutoCAD 实例已全部退出（T9 复审 I-3）。
        /// <para>false＝本方 PID 未在收尾上界内退出，或 Quit 因归属无法证明被拒——
        /// **不得**当作已收尾；<see cref="Verify"/> 必须据此把判定降级为阻断，绝不静默通过。
        /// 从未启动实例的会话恒为 true。</para>
        /// </summary>
        bool OwnInstanceStopped { get; }
    }

    /// <summary>会话工厂缝（默认 <see cref="AcadLiveSession"/>；单测注入假会话）。</summary>
    internal static Func<ITchLiveCadSession> SessionFactory = () => new AcadLiveSession();

    /// <summary>修复框探针缝：入参 AutoCAD PID，返回检出的修复框标题（默认枚举该 PID 顶层窗口）。</summary>
    internal static Func<int, IReadOnlyList<string>> RepairDialogProbe = DefaultRepairDialogProbe;

    /// <summary>基线读取缝：入参待验证 DWG 路径，返回文件自身模型空间实体基线（默认我方 ACadSharp 读侧）。</summary>
    internal static Func<string, TchLiveBaseline?> BaselineReader = DefaultBaselineReader;

    /// <summary>看门狗轮询间隔（缝：单测压到毫秒级；默认 250ms）。</summary>
    internal static TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// 门禁③ 适配委托：绑定 deadline 的检出函数，供 <c>TchWritebackService.WriteIdentity/WriteWithPlan</c>
    /// 的 <c>liveVerify</c> 参数注入（Data 不引用本程序集，故由调用方/组合根绑定本委托）。
    /// </summary>
    public static Func<string, TchLiveVerdict> Gate(TimeSpan deadline)
        => dwgPath => Verify(dwgPath, deadline);

    /// <summary>
    /// 真机验证 <paramref name="dwgPath"/>：打开不弹修复框 + 实体计数守恒。不抛异常（fail-closed 成判定）。
    /// <paramref name="deadline"/> 为打开阶段的上界（超时 → 未验证阻断，不无限挂起）。
    /// </summary>
    public static TchLiveVerdict Verify(string dwgPath, TimeSpan deadline)
    {
        if (string.IsNullOrWhiteSpace(dwgPath))
            return TchLiveVerdict.Unverified("门禁③真机验证：待验证 DWG 路径为空，无法验证（未验证即阻断）");
        if (!File.Exists(dwgPath))
            return TchLiveVerdict.Unverified($"门禁③真机验证：待验证 DWG 不存在（{dwgPath}），未验证即阻断");

        TchLiveBaseline? baseline;
        try
        {
            baseline = BaselineReader(dwgPath);
        }
        catch (Exception ex)
        {
            return TchLiveVerdict.Unverified(
                $"门禁③真机验证：无法读取文件基线（{ex.GetType().Name}: {ex.Message}），未验证即阻断");
        }
        if (baseline is null || baseline.EntityCount < 0)
            return TchLiveVerdict.Unverified("门禁③真机验证：无法建立文件基线实体数（fail-closed）");

        var notes = new List<string>
        {
            $"文件基线：模型空间实体 {baseline.EntityCount}（其中未知图元/TCH 对象 {baseline.UnknownEntityCount}）",
        };

        ITchLiveCadSession? session = null;
        bool cleanupScheduled = false;

        // T9 复审 I-3：判定主体抽成局部函数，使收尾（finally）**之后**仍能读
        // session.OwnInstanceStopped 并据此降级判定——旧结构在 finally 里收尾后直接 return，
        // 「本方实例未能停止」在真机流程里完全静默（OwnInstanceStopped 无任何生产消费方）。
        TchLiveVerdict RunCore()
        {
            session = SessionFactory();
            if (session is null)
                return TchLiveVerdict.Unverified("门禁③真机验证：运行时不可用（会话工厂返回空），未验证即阻断");
            if (!session.IsAvailable)
            {
                string reason = string.IsNullOrWhiteSpace(session.UnavailableReason)
                    ? "原因未提供"
                    : session.UnavailableReason;
                return TchLiveVerdict.Unverified($"门禁③真机验证：运行时不可用（{reason}），未验证即阻断");
            }

            var dialogs = new List<string>();
            var coverage = new ProbeCoverage();
            Exception? openError = null;
            var openDone = new ManualResetEventSlim(false);
            // 捕获副本：lambda 不得捕获随后被重新赋值的变量（超时路径不再置空 session）。
            ITchLiveCadSession openSession = session;
            // Open 可能长时间阻塞（COM 忙/模态框/授权提示框）：放到独立线程，看门狗按 deadline
            // 轮询修复框（与 ExplodeOptions 同款 deadline 轮询语义）。
            var openThread = new Thread(() =>
            {
                try { openSession.Open(dwgPath); }
                catch (Exception ex) { openError = ex; }
                finally { openDone.Set(); }
            })
            {
                IsBackground = true,
                Name = "tch-live-verify-open",
            };

            var sw = Stopwatch.StartNew();
            openThread.Start();

            bool timedOut = false;
            while (!openDone.Wait(PollInterval))
            {
                probeRepairDialogs(session, dialogs, coverage);
                if (sw.Elapsed >= deadline)
                {
                    timedOut = true;
                    break;
                }
            }

            if (timedOut)
            {
                notes.Add($"真机打开超时（deadline={deadline}，经过 {sw.Elapsed}）");
                notes.Add("门禁③：打开未在 deadline 内返回（弹框/授权阻塞等），按未验证阻断");
                // Open 仍未返回：COM 线程被占，收口必须延后到 Open 线程返回后再执行——
                // 否则 Close/Dispose 先跑完、随后延迟执行的 Open 会另起运行时打开图纸并泄漏进程。
                // 收口放后台线程，不阻塞判定立即返回 Blocked。
                cleanupScheduled = true;
                cleanupAfterOpen(openDone, session);
                return TchLiveVerdict.Failed(notes, null);
            }

            // Open 返回后再探一轮：修复框可能在 Open 返回时才摆到前台。
            probeRepairDialogs(session, dialogs, coverage);
            notes.Add(
                $"修复框探针：有效观测 {coverage.Observed}/{coverage.Attempts} 轮（失败 {coverage.Failures} 轮）");

            if (dialogs.Count > 0)
            {
                foreach (string title in dialogs)
                    notes.Add($"检出修复框：'{title}'");
                notes.Add("门禁③：打开出现修复框 → 阻断交付");
                return TchLiveVerdict.Failed(notes, null);
            }

            if (openError is not null)
            {
                notes.Add($"真机打开失败：{openError.GetType().Name}: {openError.Message}");
                notes.Add("门禁③：真机不可用/打开失败 → 未验证即阻断");
                return TchLiveVerdict.Failed(notes, null);
            }

            // 判据 1（不弹修复框）必须有观测证据：探针失败或从未拿到 pid>0 的观测轮次
            // 都意味着「未观测」，按门禁不降级一律阻断，绝不以「没记录=没弹框」放行。
            if (coverage.Failures > 0)
            {
                notes.Add(
                    $"修复框探针失败 {coverage.Failures}/{coverage.Attempts} 轮（末次：{coverage.LastFailure}）");
                notes.Add("门禁③：修复框探针不可靠（无法证明未弹修复框）→ 未验证即阻断");
                return TchLiveVerdict.Failed(notes, null);
            }
            if (coverage.Observed == 0)
            {
                notes.Add(
                    $"修复框探针从未有效观测（{coverage.Attempts} 轮均 ProcessId≤0 或未执行）");
                notes.Add("门禁③：缺少「打开无修复框」的观测证据 → 未验证即阻断");
                return TchLiveVerdict.Failed(notes, null);
            }

            int actual = session.EntityCount();
            notes.Add($"真机计数：AutoCAD 模型空间实体 {actual}");
            if (actual != baseline.EntityCount)
            {
                notes.Add(
                    $"门禁③：计数不符（真机 {actual} ≠ 文件基线 {baseline.EntityCount}）→ 阻断交付");
                return TchLiveVerdict.Failed(notes, actual);
            }

            // 判据 3（句柄抽样对账）：抽样句柄必须逐个在真机文档内可解析（HandleToObject），
            // 证明天正对象（UnknownEntity）与常规实体都真的进了 AutoCAD 的文档数据库（计数守恒之外的逐对象证据）。
            // 抽样为空且基线非空 → 无法逐对象对账 → 按「未验证即阻断」fail-closed（判据不得静默失效）。
            if (baseline.SampledHandles.Count == 0)
            {
                if (baseline.EntityCount > 0)
                {
                    notes.Add("门禁③：基线未提供句柄抽样（无法逐对象对账）→ 未验证即阻断");
                    return TchLiveVerdict.Failed(notes, actual);
                }
            }
            else
            {
                IReadOnlyList<ulong> resolved = session.ResolveHandles(baseline.SampledHandles)
                    ?? Array.Empty<ulong>();
                var resolvedSet = new HashSet<ulong>(resolved);
                List<ulong> missingHandles = baseline.SampledHandles.Where(h => !resolvedSet.Contains(h)).ToList();
                notes.Add($"句柄抽样对账：{baseline.SampledHandles.Count - missingHandles.Count}/{baseline.SampledHandles.Count} 命中");
                if (missingHandles.Count > 0)
                {
                    notes.Add(
                        $"门禁③：句柄抽样缺失 {missingHandles.Count} 个（样例 {string.Join(",", missingHandles.Take(5).Select(h => h.ToString("X")))}）→ 阻断交付");
                    return TchLiveVerdict.Failed(notes, actual);
                }
            }

            notes.Add("门禁③通过：打开无修复框且实体计数守恒");
            return TchLiveVerdict.Passed(actual, notes);
        }

        TchLiveVerdict verdict;
        try
        {
            verdict = RunCore();
        }
        catch (Exception ex)
        {
            verdict = TchLiveVerdict.Unverified(
                $"门禁③真机验证异常（{ex.GetType().Name}: {ex.Message}），未验证即阻断");
        }
        finally
        {
            if (!cleanupScheduled && session is not null)
                cleanup(session);
        }

        // T9 复审 I-3：收尾**必须可验证**——本方实例未能停止时，即使三项判据全过也不得记为通过。
        // （超时路径 cleanupScheduled=true：收尾在后台线程延后执行，判定本已 Failed/Blocked，
        //   不存在「静默通过」风险，故此处不介入。）
        if (!cleanupScheduled && session is not null)
        {
            bool ownStopped;
            try { ownStopped = session.OwnInstanceStopped; }
            catch { ownStopped = false; }   // 读不到 → 保守当作未停止（fail-closed）
            if (!ownStopped)
            {
                var downgraded = new List<string>(verdict.Notes)
                {
                    "门禁③：本方 AutoCAD 实例未能停止（收尾等待超时，或 Quit 因归属无法证明被拒）" +
                    "→ 不得当作已收尾，未验证即阻断",
                };
                verdict = new TchLiveVerdict(false, true, downgraded, verdict.EntityCount);
            }
        }

        return verdict;
    }

    /// <summary>修复框探针覆盖统计：用于证明判据 1 确实被观测过（未观测/探针失败 → 阻断）。</summary>
    private sealed class ProbeCoverage
    {
        /// <summary>探针调用总轮数。</summary>
        public int Attempts;

        /// <summary>有效观测轮数（ProcessId&gt;0 且探针成功返回）。</summary>
        public int Observed;

        /// <summary>失败轮数（ProcessId 读取或探针抛异常）。</summary>
        public int Failures;

        /// <summary>末次失败摘要。</summary>
        public string? LastFailure;
    }

    private static void probeRepairDialogs(
        ITchLiveCadSession session, List<string> dialogs, ProbeCoverage coverage)
    {
        coverage.Attempts++;
        try
        {
            int pid = session.ProcessId;
            if (pid <= 0)
                return; // 进程未就绪/不可判定：本轮无观测覆盖，下一轮再探（绝不退回全桌面枚举）
            IReadOnlyList<string> hits = RepairDialogProbe(pid) ?? Array.Empty<string>();
            coverage.Observed++;
            foreach (string title in hits)
            {
                if (!string.IsNullOrWhiteSpace(title) && !dialogs.Contains(title))
                    dialogs.Add(title);
            }
        }
        catch (Exception ex)
        {
            // 探针异常不再静默吞掉：计入覆盖统计，最终按「无法证明未弹修复框」阻断（fail-closed）。
            coverage.Failures++;
            coverage.LastFailure = $"{ex.GetType().Name}: {ex.Message}";
        }
    }

    /// <summary>
    /// 超时收口：等 Open 线程返回后才 Close/Dispose。若在 Open 进行中抢先收口，
    /// 延迟执行的 Open 会另起运行时拉起 AutoCAD，判定已返回 Blocked 却无人 Quit → 孤儿进程。
    /// </summary>
    private static void cleanupAfterOpen(ManualResetEventSlim openDone, ITchLiveCadSession session)
    {
        var t = new Thread(() =>
        {
            try { openDone.Wait(); } catch { /* best-effort */ }
            cleanup(session);
        })
        {
            IsBackground = true,
            Name = "tch-live-verify-cleanup",
        };
        t.Start();
    }

    private static void cleanup(ITchLiveCadSession session)
    {
        try { session.Close(); } catch { /* 收口失败不改变已判定的结果 */ }
        try { session.Dispose(); } catch { /* 同上 */ }
    }

    // —— 默认实现（真机；单测经缝注入，不触达这里） ——

    /// <summary>默认修复框探针：只枚举该 PID 顶层窗口标题，匹配 <see cref="RepairDialogTitleNeedles"/>。</summary>
    private static IReadOnlyList<string> DefaultRepairDialogProbe(int processId)
    {
        if (processId <= 0)
            return Array.Empty<string>();
        AcadWindows.TopLevelWindow[] windows = AcadWindows.WindowsOfProcess(processId)
            ?? Array.Empty<AcadWindows.TopLevelWindow>();
        var hits = new List<string>();
        foreach (AcadWindows.TopLevelWindow w in windows)
        {
            if (AcadWindows.TitleMatchesAny(w.Title, RepairDialogTitleNeedles))
                hits.Add(w.Title);
        }
        return hits;
    }

    /// <summary>
    /// 默认基线：我方读侧（KeepUnknownEntities）读文件自身，统计模型空间实体数与未知图元数，
    /// 并给出句柄抽样（天正 UnknownEntity 与常规实体各最多 32 个，按句柄排序后均匀取）。
    /// internal 以便单测钉住抽样口径（不触达 COM）。
    /// </summary>
    internal static TchLiveBaseline? DefaultBaselineReader(string dwgPath)
    {
        using var reader = new DwgReader(dwgPath);
        reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
        CadDocument doc = reader.Read();
        int total = 0;
        int unknown = 0;
        var unknownHandles = new List<ulong>();
        var otherHandles = new List<ulong>();
        foreach (Entity entity in doc.Entities)
        {
            total++;
            if (entity is UnknownEntity)
            {
                unknown++;
                unknownHandles.Add(entity.Handle);
            }
            else
            {
                otherHandles.Add(entity.Handle);
            }
        }

        unknownHandles.Sort();
        otherHandles.Sort();
        var sampled = new List<ulong>();
        addSpread(sampled, unknownHandles, 32);
        addSpread(sampled, otherHandles, 32);
        return new TchLiveBaseline(total, unknown) { SampledHandles = sampled };
    }

    /// <summary>从有序句柄列表均匀取不超过 <paramref name="max"/> 个（用于句柄抽样对账）。</summary>
    private static void addSpread(List<ulong> target, IReadOnlyList<ulong> source, int max)
    {
        if (source.Count == 0)
            return;
        int take = Math.Min(max, source.Count);
        if (source.Count <= take)
        {
            target.AddRange(source);
            return;
        }

        double step = (double)source.Count / take;
        for (int i = 0; i < take; i++)
        {
            target.Add(source[(int)(i * step)]);
        }
    }

    /// <summary>
    /// 真实真机会话：包 <see cref="AcadRuntime"/>（自带 VendorGuard 既有实例守卫与附着归属校验）。
    /// 可用性只看 ProgID 是否注册（零 COM 激活）；打开失败（守卫拦既有实例/激活失败/授权框）由
    /// <see cref="Open"/> 抛异常 → <see cref="Verify"/> 阻断。PID 取该机上唯一（或带主窗标题的）acad 进程，
    /// 多实例/不可判定 → 0（看门狗不猜、不扫他方窗口）。只读进程列表，绝不结束任何进程。
    /// 生命周期加锁：<see cref="Open"/> 与 <see cref="Close"/>/<see cref="Dispose"/> 不并发——
    /// 已关闭/已释放后到达的延迟 <see cref="Open"/> 直接拒绝（抛异常），不另起运行时。
    /// internal 以便单测钉住「关闭/释放后拒绝延迟 Open」（该路径不触达 COM）。
    /// </summary>
    internal sealed class AcadLiveSession : ITchLiveCadSession
    {
        private readonly object _sync = new();
        private AcadRuntime? _runtime;
        private bool _closed;
        private bool _disposed;
        private bool _ownInstanceStopped = true;

        /// <summary>
        /// T9 复审 I-3：收尾是否确认本方实例已退出（<see cref="Dispose"/> 后才反映真实结果；
        /// 从未启动实例时恒 true）。**必须有生产消费方**——<see cref="Verify"/> 据此把判定降级为阻断。
        /// </summary>
        public bool OwnInstanceStopped
        {
            get { lock (_sync) { return _ownInstanceStopped; } }
        }

        public bool IsAvailable => AcadRuntime.ProgIdResolver(VendorProfiles.Acad.ProgId) != null;

        public string UnavailableReason =>
            $"本机无 AutoCAD ProgID 注册（{VendorProfiles.Acad.ProgId}），COM 无法激活";

        public int ProcessId
        {
            get
            {
                try
                {
                    Process[] procs = Process.GetProcessesByName(VendorProfiles.Acad.ProcessName);
                    try
                    {
                        int titled = 0;
                        foreach (Process p in procs)
                        {
                            int pid = safePid(p);
                            if (pid <= 0)
                                continue;
                            string? title = null;
                            try { title = p.MainWindowTitle; } catch { /* 进程退出竞态 */ }
                            if (!string.IsNullOrEmpty(title))
                            {
                                titled = pid;
                                break;
                            }
                        }
                        if (titled > 0)
                            return titled;
                        return procs.Length == 1 ? safePid(procs[0]) : 0;
                    }
                    finally
                    {
                        foreach (Process p in procs)
                        {
                            try { p.Dispose(); } catch { /* best-effort */ }
                        }
                    }
                }
                catch
                {
                    return 0;
                }
            }
        }

        public void Open(string dwgPath)
        {
            lock (_sync)
            {
                if (_closed || _disposed)
                    throw new CadRuntimeException("门禁③会话已关闭/释放，拒绝延迟打开图纸");
                _runtime ??= new AcadRuntime();
                // 持锁打开：Close/Dispose 必须等本次 Open 返回后再收口，避免竞态泄漏运行时。
                _runtime.Open(dwgPath);
            }
        }

        public int EntityCount()
        {
            AcadRuntime? runtime;
            lock (_sync)
            {
                runtime = _runtime;
            }
            if (runtime is null)
                throw new CadRuntimeException("无打开的图纸");
            return runtime.EntityCount();
        }

        public IReadOnlyList<ulong> ResolveHandles(IReadOnlyList<ulong> handles)
        {
            AcadRuntime? runtime;
            lock (_sync)
            {
                runtime = _runtime;
            }
            if (runtime is null)
                throw new CadRuntimeException("无打开的图纸");
            return runtime.ResolveHandles(handles);
        }

        public void Close()
        {
            AcadRuntime? runtime;
            lock (_sync)
            {
                if (_closed)
                    return;
                _closed = true;
                runtime = _runtime;
            }
            runtime?.Close(false);
        }

        public void Dispose()
        {
            AcadRuntime? runtime;
            lock (_sync)
            {
                if (_disposed)
                    return;
                _disposed = true;
                _closed = true;
                runtime = _runtime;
                _runtime = null;
            }
            // T9 复审第二轮 N-5：Dispose 抛出（含 InvalidateBlockDefCache 等前置步骤）时，
            // 属性可能停在默认 true ⇒ 假「已停止」。**Dispose 与属性读取必须同在一个 try 内**，
            // 任何异常一律 stopped=false（绝不声称已停止）。
            bool stopped;
            try
            {
                runtime?.Dispose();
                // T9 复审 I-3：读 AcadRuntime.OwnInstanceStopped 并如实反映（读不到时保守为 false）。
                stopped = runtime?.OwnInstanceStopped ?? true;
            }
            catch { stopped = false; }
            lock (_sync) { _ownInstanceStopped = stopped; }
        }

        private static int safePid(Process p)
        {
            try { return p.Id; } catch { return 0; }
        }
    }
}
