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
internal sealed record TchLiveBaseline(int EntityCount, int UnknownEntityCount);

/// <summary>
/// 写回 P1 Task 7：门禁③（真机验证门，spec §6.1 ③ / §6.3）。
/// 判据（全部满足才 <c>Verified=true</c>）：
/// <list type="number">
/// <item>AutoCAD 打开待验证 DWG 期间及返回后<b>不弹修复框</b>（按标题针轮询该进程顶层窗口）；</item>
/// <item><b>天正对象/实体计数守恒</b>：COM <c>ModelSpace().Count</c> 必须等于文件自身（我方读侧基线）
/// 的模型空间实体数（基线已含 TCH 对象=UnknownEntity；源↔输出守恒由门禁①② 负责）。</item>
/// </list>
/// 门禁不降级（spec §6.3 / §9）：运行时不可用、无基线、修复框检出、计数不符、打开超时/抛错
/// 一律 <c>Verified=false, Blocked=true</c>，绝不记为通过。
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

        /// <summary>关闭文档（不存盘）。</summary>
        void Close();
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
        try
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
            Exception? openError = null;
            var openDone = new ManualResetEventSlim(false);
            // Open 可能长时间阻塞（COM 忙/模态框/授权提示框）：放到独立线程，看门狗按 deadline
            // 轮询修复框（与 ExplodeOptions 同款 deadline 轮询语义）。
            var openThread = new Thread(() =>
            {
                try { session.Open(dwgPath); }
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
                probeRepairDialogs(session, dialogs);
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
                // Open 仍未返回：COM 线程被占，Close/Dispose 可能永久阻塞——放后台 best-effort，不阻塞判定返回。
                cleanup(session, background: true);
                session = null;
                return TchLiveVerdict.Failed(notes, null);
            }

            // Open 返回后再探一轮：修复框可能在 Open 返回时才摆到前台。
            probeRepairDialogs(session, dialogs);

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

            int actual = session.EntityCount();
            notes.Add($"真机计数：AutoCAD 模型空间实体 {actual}");
            if (actual != baseline.EntityCount)
            {
                notes.Add(
                    $"门禁③：计数不符（真机 {actual} ≠ 文件基线 {baseline.EntityCount}）→ 阻断交付");
                return TchLiveVerdict.Failed(notes, actual);
            }

            notes.Add("门禁③通过：打开无修复框且实体计数守恒");
            return TchLiveVerdict.Passed(actual, notes);
        }
        catch (Exception ex)
        {
            return TchLiveVerdict.Unverified(
                $"门禁③真机验证异常（{ex.GetType().Name}: {ex.Message}），未验证即阻断");
        }
        finally
        {
            if (session is not null)
                cleanup(session, background: false);
        }
    }

    private static void probeRepairDialogs(ITchLiveCadSession session, List<string> dialogs)
    {
        try
        {
            int pid = session.ProcessId;
            if (pid <= 0)
                return; // 进程未就绪/不可判定：下一轮再探（绝不退回全桌面枚举）
            IReadOnlyList<string> hits = RepairDialogProbe(pid) ?? Array.Empty<string>();
            foreach (string title in hits)
            {
                if (!string.IsNullOrWhiteSpace(title) && !dialogs.Contains(title))
                    dialogs.Add(title);
            }
        }
        catch
        {
            // 探针异常（窗口枚举瞬态失败等）：按本轮未检出处理，不影响 deadline 主路径。
        }
    }

    private static void cleanup(ITchLiveCadSession session, bool background)
    {
        if (background)
        {
            var t = new Thread(() =>
            {
                try { session.Close(); } catch { /* best-effort */ }
                try { session.Dispose(); } catch { /* best-effort */ }
            })
            {
                IsBackground = true,
                Name = "tch-live-verify-cleanup",
            };
            t.Start();
            return;
        }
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

    /// <summary>默认基线：我方读侧（KeepUnknownEntities）读文件自身，统计模型空间实体数与未知图元数。</summary>
    private static TchLiveBaseline? DefaultBaselineReader(string dwgPath)
    {
        using var reader = new DwgReader(dwgPath);
        reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
        CadDocument doc = reader.Read();
        int total = 0;
        int unknown = 0;
        foreach (Entity entity in doc.Entities)
        {
            total++;
            if (entity is UnknownEntity)
                unknown++;
        }
        return new TchLiveBaseline(total, unknown);
    }

    /// <summary>
    /// 真实真机会话：包 <see cref="AcadRuntime"/>（自带 VendorGuard 既有实例守卫与附着归属校验）。
    /// 可用性只看 ProgID 是否注册（零 COM 激活）；打开失败（守卫拦既有实例/激活失败/授权框）由
    /// <see cref="Open"/> 抛异常 → <see cref="Verify"/> 阻断。PID 取该机上唯一（或带主窗标题的）acad 进程，
    /// 多实例/不可判定 → 0（看门狗不猜、不扫他方窗口）。只读进程列表，绝不结束任何进程。
    /// </summary>
    private sealed class AcadLiveSession : ITchLiveCadSession
    {
        private AcadRuntime? _runtime;
        private bool _closed;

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
            _runtime ??= new AcadRuntime();
            _runtime.Open(dwgPath);
        }

        public int EntityCount()
        {
            if (_runtime is null)
                throw new CadRuntimeException("无打开的图纸");
            return _runtime.EntityCount();
        }

        public void Close()
        {
            if (_closed)
                return;
            _closed = true;
            _runtime?.Close(false);
        }

        public void Dispose()
        {
            try { _runtime?.Dispose(); } catch { /* 收口 best-effort */ }
            _runtime = null;
        }

        private static int safePid(Process p)
        {
            try { return p.Id; } catch { return 0; }
        }
    }
}
