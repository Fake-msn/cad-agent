using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Zwcad;

/// <summary>
/// 中望 CAD COM 适配器（spec §3/§9）：dynamic COM（ProgID ZWCAD.Application，
/// 不编译期引用厂商 interop DLL——版本碎片化隔离）；所有 COM 调用经专用 STA 线程
/// 任务队列串行化；崩溃→CadRuntimeException，Restart 重建。
/// 真机验证：ZWCAD 2025（2026-11-20 探针 + 本适配器集成测试）。
/// <para>T9 复审第二轮 N-2：与 Acad 侧同款收口——激活后按 HWND→PID 登记本方 PID，
/// Quit 前过归属守卫（绝不退出他方实例），收尾按**本方 PID** 判定
/// （<see cref="VendorGuard.WaitForPidsExit"/>），不再按进程名误报他方实例。</para>
/// </summary>
public sealed class ZwcadRuntime : ICadRuntime
{
    private const string ProgId = "ZWCAD.Application";

    private static readonly VendorProfile Profile = VendorProfiles.Zwcad;

    // COM 激活 seam（与 AcadRuntime 同款，PR#18 修复波 Important#1 回归测试注入点）：
    // 生产默认真实反射/激活，行为不变；测试注入假 app/doc 钉住 Close 包装契约。
    internal static Func<string, Type?> ProgIdResolver = Type.GetTypeFromProgID;

    // T9 复审第四轮 New-4：默认值收敛为**具名方法**（与 Acad 侧 DefaultProcessLauncher 同款），
    // 使装配级结构性守卫的「身份断言」可与生产默认逐字比对 Method。生产行为逐字不变。
    internal static Func<Type, object?> CreateComInstance = DefaultCreateComInstance;

    internal static object? DefaultCreateComInstance(Type t) => Activator.CreateInstance(t);

    // T9 复审第二轮 N-2：手上实例 HWND / 窗口→PID 读取缝（与 Acad 侧 AcadWindows 同款口径）。
    // **只读**：不启动、不附着、不关闭、不杀死任何进程。
    internal static Func<object?, int> HwndReader = DefaultHwndReader;
    internal static Func<IntPtr, int> WindowProcessId = DefaultWindowProcessId;

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    private static int DefaultHwndReader(object? app)
    {
        try { return (int)((dynamic)app!).HWND; }
        catch { return 0; }   // 无该属性面/实例退出中 → 不可判定
    }

    private static int DefaultWindowProcessId(IntPtr hWnd)
    {
        if (hWnd == IntPtr.Zero) return 0;
        try { return GetWindowThreadProcessId(hWnd, out uint pid) != 0 && pid != 0 ? (int)pid : 0; }
        catch { return 0; }   // 会话无桌面/句柄失效 → 不可判定
    }

    private readonly BlockingCollection<Action> _queue = new();
    private readonly Thread _staThread;
    private dynamic? _app;
    private dynamic? _doc;
    private bool _disposed;

    // ---- T9 复审第二轮 N-2：本方实例启动登记 + 退出归属守卫 ----
    private readonly List<int> _registeredPids = new();
    // T9 复审第三轮 Minor-1（与 Acad 侧同款）：按 PID 记住登记时的启动时间，放行 Quit 前复核。
    private readonly Dictionary<int, DateTime?> _registeredStartTimes = new();
    private HashSet<int>? _beforePids;
    private DateTime _snapshotAtUtc;
    private bool _appOwnershipProven;
    private string? _lastProofRefusal;

    /// <summary>最近一次 Dispose/Restart 因归属无法证明而**拒绝 Quit** 的原因原文（null＝未拒绝）。</summary>
    public string? OwnInstanceQuitRefusal { get; private set; }

    // 重名碰撞守卫（对齐 AcadRuntime 已审查语义）：本文档会话经 EnsureBlock 成功创建的块名集合。
    // 重入补全只对"本方创建"的块清除重建；预存用户块（名不在集合）一律复用早退——
    // skill 符号名与用户图纸自有块重名（如 "DOOR"）时不得删除用户内容（非破坏）。
    // ZWCAD 块名大小写不敏感（与 insert-symbol 符号匹配同口径 OrdinalIgnoreCase）；
    // Open 换文档即清空：跨文档同名块不属于本文档会话的"本方残留"。
    private readonly HashSet<string> _createdBlocks = new(StringComparer.OrdinalIgnoreCase);

    public ZwcadRuntime()
    {
        _staThread = new Thread(() =>
        {
            foreach (var action in _queue.GetConsumingEnumerable())
                action();
        });
        _staThread.SetApartmentState(ApartmentState.STA);
        _staThread.IsBackground = true;
        _staThread.Start();
    }

    private T Run<T>(Func<T> f)
    {
        var tcs = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Add(() =>
        {
            try { tcs.SetResult(f()); }
            catch (Exception ex) { tcs.SetException(ex); }
        });
        return tcs.Task.GetAwaiter().GetResult();
    }

    private void Run(Action a) => Run<object?>(() => { a(); return null; });

    private dynamic EnsureApp()
    {
        if (_app == null)
        {
            VendorGuard.EnsureNoForeignInstance(Profile);
            _appOwnershipProven = false;
            _lastProofRefusal = null;
            _beforePids = SnapshotInstancePids();
            var type = ProgIdResolver(ProgId)
                ?? throw new CadRuntimeException($"ZWCAD COM 未注册: {ProgId}");
            _app = CreateComInstance(type)
                ?? throw new CadRuntimeException("ZWCAD COM 实例创建失败");
            _app.Visible = false;
            RegisterOwnInstance("zwcad-com");
        }
        return _app;
    }

    // ---- T9 复审第二轮 N-2：本方实例登记 + 归属证明 + 退出守卫（与 Acad 侧同款口径） ----

    private static int ReadInstancePid(object? app)
    {
        try
        {
            int hwnd = HwndReader(app);
            if (hwnd == 0) return 0;
            return WindowProcessId(new IntPtr(hwnd));
        }
        catch { return 0; }
    }

    private HashSet<int>? SnapshotInstancePids()
    {
        _snapshotAtUtc = DateTime.UtcNow;
        try
        {
            var pids = new HashSet<int>();
            if (!VendorGuard.AnyInstanceRunning(Profile)) return pids;
            VendorInstanceScan scan = VendorGuard.ScanInstances(Profile);
            if (scan.EnumerationFailed) return null;
            foreach (VendorInstanceInfo info in scan.Instances)
                if (info.Pid > 0) pids.Add(info.Pid);
            return pids;
        }
        catch { return null; }   // 快照失败 → 不得登记任何 PID
    }

    /// <summary>
    /// 归属证明（登记与放行 Quit 的唯一依据）。要求：激活前快照成功且 PID ∉ 快照；
    /// **再取一次只读扫描**且该 PID 在其中；<c>StartTimeUtc</c> 可读且 ≥ 快照取样时刻；
    /// 登记表中不存在同一 PID+启动时间但登记进程非本进程且仍存活的记录。任一不成立即拒绝。
    /// </summary>
    private bool TryProveOwnActivation(int pid, out string? refusal)
    {
        refusal = null;
        if (_beforePids is null) { refusal = "激活前实例快照失败（无法证明手上实例由本次激活产生）"; return false; }
        if (_beforePids.Contains(pid)) { refusal = $"PID={pid} 在本次激活前已存在（可能被他方 ZWCAD 抢占）"; return false; }

        VendorInstanceScan rescan;
        try { rescan = VendorGuard.ScanInstances(Profile); }
        catch (Exception ex) { refusal = $"复核只读扫描失败（{ex.GetType().Name}），fail-closed"; return false; }
        if (rescan.EnumerationFailed) { refusal = $"复核只读扫描 fail-closed（{rescan.Error}）"; return false; }

        VendorInstanceInfo? now = rescan.Instances.FirstOrDefault(i => i.Pid == pid);
        if (now == null) { refusal = $"复核只读扫描未发现 PID={pid}（无法证明由本次激活产生）"; return false; }
        if (now.StartTimeUtc is not DateTime start) { refusal = $"PID={pid} 启动时间不可读（无法证明创建晚于快照时刻）"; return false; }
        if (start.ToUniversalTime() < _snapshotAtUtc)
        {
            refusal = $"PID={pid} 启动时间 {start.ToUniversalTime():yyyy-MM-dd HH:mm:ss}Z 早于激活前快照取样时刻 " +
                      $"{_snapshotAtUtc:yyyy-MM-dd HH:mm:ss}Z（进程创建必晚于快照）";
            return false;
        }
        if (VendorGuard.HasForeignLiveOwnerRecord(Profile.ProcessName, pid, now.StartTimeUtc))
        {
            refusal = $"登记表中已存在 PID={pid}（同一启动时间）且登记进程非本进程并仍存活的记录（另一任务派发）";
            return false;
        }
        return true;
    }

    private void RegisterOwnInstance(string purpose)
    {
        if (_app == null) return;
        int pid = ReadInstancePid(_app);
        if (pid <= 0)
        {
            _lastProofRefusal = "手上实例 PID 不可判定（HWND/窗口→PID 读取失败）";
            return;
        }
        if (!TryProveOwnActivation(pid, out string? refusal))
        {
            _lastProofRefusal = refusal;
            return;   // 证明不了 → **不登记、后续拒绝 Quit**
        }

        _appOwnershipProven = true;
        try
        {
            DateTime? start = null;
            try
            {
                VendorInstanceScan scan = VendorGuard.ScanInstances(Profile);
                if (!scan.EnumerationFailed)
                    start = scan.Instances.FirstOrDefault(i => i.Pid == pid)?.StartTimeUtc;
            }
            catch { /* 取不到启动时间 → 记 null（后续分类按非 Own 处理，安全侧失败） */ }

            VendorInstanceRegistry.Register(Profile.ProcessName, pid, start, purpose);
            if (!_registeredPids.Contains(pid)) _registeredPids.Add(pid);
            _registeredStartTimes[pid] = start;   // Minor-1：放行 Quit 前据此复核启动时间
        }
        catch { /* 登记失败降级为未登记（后续按 Unknown 轮询），安全侧失败 */ }
    }

    /// <summary>拒绝分支：把**只读**扫描到的本厂商实例事实写进文案、落审计，并登记「本方未证实」候选。</summary>
    private string BuildQuitRefusal(string reason)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append(reason).Append("：**拒绝 Quit**（绝不退出他方实例）。");

        VendorInstanceScan scan;
        try { scan = VendorGuard.ScanInstances(Profile); }
        catch (Exception ex) { scan = new VendorInstanceScan(true, $"{ex.GetType().Name}: {ex.Message}", Array.Empty<VendorInstanceInfo>()); }

        if (scan.EnumerationFailed)
        {
            sb.Append("当前只读扫描 fail-closed（").Append(scan.Error).Append("）：无法列举实例事实。");
        }
        else if (scan.Instances.Count == 0)
        {
            sb.Append("当前只读扫描未发现本厂商实例。");
        }
        else
        {
            sb.Append("当前只读扫描到的本厂商实例（只读，不杀不关）：");
            // T10 修轮5 F3（与 Acad 侧同源收口）：**只在 `RegisterUnproven` 成功后**自增——尾部文案
            // 必须如实区分「确有登记」与「一条都没登记」。**六道登记门、只读扫描 dump、`AppendAudit`、
            // `"zwcad-unproven:"` 用途串一律不动**。
            int registered = 0;
            foreach (VendorInstanceInfo info in scan.Instances)
            {
                sb.Append("[PID=").Append(info.Pid)
                  .Append("，启动时间=").Append(info.StartTimeUtc is DateTime t ? t.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss") + "Z" : "不可读")
                  .Append(info.HasVisibleWindow ? "，窗口标题=\"" + info.WindowTitle + "\"" : "，无可见窗口")
                  .Append("]；");

                if (_beforePids is null) continue;      // 快照失败 → 不登记（不得放宽 kill 安全）
                if (_beforePids.Contains(info.Pid)) continue;
                // T9 复审第四轮（归属分类缺口）④：与 Classify / 两条清除路径**同一最窄例外**——
                // 只有**本进程自己**的已证实启动登记（非 Unproven + 启动时间一致）才算本方实例；
                // 该例外成立时**不再走未证实登记**（已证实记录在册，重复登记只会覆写它）。
                bool ownProven = VendorGuard.HasOwnProvenLaunchRecord(
                    Profile.ProcessName, info.Pid, info.StartTimeUtc);
                if (info.HasVisibleWindow && !ownProven) continue;   // 可能是用户会话
                if (ownProven) continue;
                if (_registeredPids.Contains(info.Pid)) continue;
                // T9 复审第三轮 Minor-2：启动时间**早于**快照取样时刻 = 已被正面证伪
                // （进程创建必晚于快照），不得登记为「本方未证实」残留。
                if (info.StartTimeUtc is DateTime disproven && disproven.ToUniversalTime() < _snapshotAtUtc) continue;
                // T9 复审第三轮 Important-1：登记表中已有「同一 PID + 同一启动时间、登记进程非本进程
                // 且仍存活」的记录（另一活着的任务已证实登记）→ 绝不登记（不得覆写对方的已证实记录）。
                if (VendorGuard.HasForeignLiveOwnerRecord(Profile.ProcessName, info.Pid, info.StartTimeUtc)) continue;
                try
                {
                    VendorInstanceRegistry.RegisterUnproven(Profile.ProcessName, info.Pid, info.StartTimeUtc, "zwcad-unproven:" + reason);
                    // T10 断路器裁定 N-1（与 Acad 侧同款）：`RegisterUnproven` 整体包在 try/catch 内
                    // ⇒ **「未抛出」≠「已落盘」**；写盘失败时它仍正常返回，据此计数会谎称「候选已登记」。
                    // 改为**读回校验**后才计数；`Read` 读失败返回空表 ⇒ 不计数（落零登记如实分支）。
                    foreach (VendorLaunchRecord persisted in VendorInstanceRegistry.Read(Profile.ProcessName))
                    {
                        if (persisted.Pid == info.Pid && persisted.Unproven) { registered++; break; }
                    }
                }
                catch { /* 登记失败不抛 */ }
            }
            // T10 修轮5 F3：零条登记时**不得**再写「候选已登记」（那在真实形态下为假、
            // 会让操作者以为设了变量就能清）。`registered > 0` 时**原样**拼既有句子。
            if (registered > 0)
            {
                sb.Append("其中「本方未证实」候选已登记（只读，不杀不关）；清除需**精确点名授权**（设 ")
                  .Append(VendorGuard.KillUnprovenOptInVariable)
                  .Append("=<PID>；仅设 1 无效），且仍须过二次校验（无可见窗口 + 启动时间一致 + 归属仍为 Unknown）。");
            }
            else
            {
                // 零条登记的**两种归因**都覆盖（登记门未命中 **或** `RegisterUnproven` 抛异常导致
                // **登记写入失败**），并保留「登记文件里可能**已有**历史未证实记录」这一既有记录路径。
                // **三处零登记文案逐字一致**（Acad 生产 / Zwcad 生产 / `AcadProbe` 探针镜像）；
                // 未改任何判定条件或清除条件。
                sb.Append("本次扫描**未新增登记**任何「本方未证实」候选（登记门未命中或登记写入失败）⇒ 不可经 ")
                  .Append(VendorGuard.KillUnprovenOptInVariable)
                  .Append(" 自动清除本次扫描到的候选；若登记文件中**已有**未证实记录，仍按其既有精确点名授权规则处置，否则须人工关闭。");
            }
        }

        string text = sb.ToString();
        try { VendorInstanceRegistry.AppendAudit(Profile.ProcessName, "quit-refused\t" + text); }
        catch { /* 审计落盘失败不影响主流程 */ }
        return text;
    }

    /// <summary>退出归属守卫：手上实例是否可由本方 Quit（**绝不放行「∉ 激活前快照」**）。</summary>
    private bool CanQuitOwnApp(out string? refusal)
    {
        refusal = null;
        var app = _app;
        if (app == null) return true;   // 无实例可退

        int pid = ReadInstancePid(app);
        if (pid > 0)
        {
            if (_registeredPids.Contains(pid))
            {
                // T9 复审第三轮 Minor-1（与 Acad 侧同款）：仅凭 PID 号放行不够，必须复核启动时间。
                if (RegisteredStartTimeStillMatches(pid, out string? startRefusal)) return true;
                refusal = BuildQuitRefusal(
                    $"手上 ZWCAD 实例 PID={pid} 已登记但放行 Quit 前复核启动时间失败（{startRefusal}）");
                return false;
            }
            refusal = BuildQuitRefusal(
                $"手上 ZWCAD 实例 PID={pid} 未能证明由本次激活产生" +
                (_lastProofRefusal != null ? $"（{_lastProofRefusal}）" : "（无本方登记）"));
            return false;
        }

        if (_appOwnershipProven) return true;
        refusal = BuildQuitRefusal(
            "手上 ZWCAD 实例 PID 不可判定（HWND/窗口→PID 读取失败）且激活期未能证明归属" +
            (_lastProofRefusal != null ? $"（{_lastProofRefusal}）" : ""));
        return false;
    }

    /// <summary>
    /// T9 复审第三轮 Minor-1：放行 Quit 前的**启动时间复核**（只读，fail-closed）。
    /// 要求：登记表里记着该 PID 的启动时间；再取一次只读扫描且该 PID 仍可见；启动时间一致（±1s）。
    /// </summary>
    private bool RegisteredStartTimeStillMatches(int pid, out string? refusal)
    {
        refusal = null;
        if (!_registeredStartTimes.TryGetValue(pid, out DateTime? registered))
        {
            refusal = $"未记录 PID={pid} 登记时的启动时间，无法复核";
            return false;
        }

        VendorInstanceScan rescan;
        try { rescan = VendorGuard.ScanInstances(Profile); }
        catch (Exception ex)
        {
            refusal = $"复核只读扫描失败（{ex.GetType().Name}），fail-closed";
            return false;
        }
        if (rescan.EnumerationFailed)
        {
            refusal = $"复核只读扫描 fail-closed（{rescan.Error}）";
            return false;
        }

        VendorInstanceInfo? now = rescan.Instances.FirstOrDefault(i => i.Pid == pid);
        if (now == null)
        {
            refusal = $"复核只读扫描未发现 PID={pid}（无法证明仍是登记时的那个进程）";
            return false;
        }
        if (!VendorGuard.StartTimeMatches(registered, now.StartTimeUtc))
        {
            refusal = $"PID={pid} 当前启动时间与登记时不一致（PID 复用窗口），不得凭 PID 号放行";
            return false;
        }
        return true;
    }

    private void UnregisterOwnInstances()
    {
        foreach (int pid in _registeredPids)
        {
            try { VendorInstanceRegistry.Unregister(Profile.ProcessName, pid); } catch { /* best-effort */ }
        }
        _registeredPids.Clear();
        _registeredStartTimes.Clear();
    }

    /// <summary>收尾如实判定：Quit 被拒 / 本方 PID 未全部退出 / 持有过实例却证明不了归属 → false。</summary>
    private bool VerifyOwnInstancesStopped(bool hadApp)
    {
        if (OwnInstanceQuitRefusal != null) return false;
        if (_registeredPids.Count > 0)
            return VendorGuard.WaitForPidsExit(_registeredPids, VendorGuard.ExitWait);
        return !hadApp;
    }

    public RuntimeInfo GetInfo() => Run(() =>
    {
        if (ProgIdResolver(ProgId) == null)
            return new RuntimeInfo("ZWCAD", "", false);
        string version = EnsureApp().Version;
        return new RuntimeInfo("ZWCAD", version, true);
    });

    public void Open(string drawingPath) => Run(() =>
    {
        try
        {
            _doc = EnsureApp().Documents.Open(drawingPath);
            // 换文档即失效本方创建块名集合（重名碰撞守卫按文档会话口径，防跨文档误清，镜像 Acad）。
            _createdBlocks.Clear();
        }
        catch (Exception ex) when (ex is not CadRuntimeException)
        { throw new CadRuntimeException($"打开图纸失败: {ex.Message}", ex); }
    });

    public void SaveAs(string outputPath) => Run(() =>
    {
        if (_doc == null) throw new CadRuntimeException("无打开的图纸");
        try { _doc.SaveAs(outputPath); }
        catch (Exception ex) when (ex is not CadRuntimeException)
        { throw new CadRuntimeException($"SaveAs 失败: {ex.Message}", ex); }
    });

    public void Close(bool save) => Run(() =>
    {
        // 与 AcadRuntime.Close 同款：COM 失败统一 CadRuntimeException（ExportService 只捕该型，
        // 裸 COMException 逃逸会跳过 Restart 重试与 export-failed 审计）；
        // 仅 Close 成功后清空 _doc——失败时文档可能仍开，保留引用供重试/Restart。
        try { if (_doc != null) { _doc.Close(save); _doc = null; } }
        catch (Exception ex) when (ex is not CadRuntimeException)
        { throw new CadRuntimeException($"Close 失败: {ex.Message}", ex); }
    });

    public void Restart()
    {
        bool hadApp = false;
        Run(() =>
        {
            // 先关文档再 Quit：带开文档 Quit 会被 ZWCAD 判异常终止→下次启动弹修复对话框
            try { _doc?.Close(false); } catch { /* 崩溃后 Close 可能失败，忽略 */ }
            _doc = null;
            // T9 复审第二轮 N-2：Quit 前必须过归属守卫（绝不退出他方实例）。
            OwnInstanceQuitRefusal = null;
            hadApp = _app != null;
            if (CanQuitOwnApp(out string? refusal))
            {
                try { _app?.Quit(); } catch { /* 崩溃后 Quit 可能失败，忽略 */ }
            }
            else
            {
                OwnInstanceQuitRefusal = refusal;
            }
            _app = null;
            _appOwnershipProven = false;
        });
        // T9 复审第三轮 Minor-5：Restart 与 Dispose 必须同口径收尾——旧实现既不等待本方 PID 退出、
        // 也不注销登记、不清 `_registeredPids`，会留下「登记仍在但运行时已放手」的悬挂状态
        // （下一次 EnsureApp 的激活前快照把它算成既有实例，或让收尾判定误等一个已无关的 PID）。
        // 等待放在 STA 队列**之外**（与 Dispose 同口径），避免占用串行队列。
        OwnInstanceStopped = VerifyOwnInstancesStopped(hadApp);
        if (OwnInstanceStopped) UnregisterOwnInstances();   // 注销 + 清 _registeredPids/_registeredStartTimes
    }

    // 3j 绘制操作：ModelSpace dynamic COM（ZWCAD 镜像 AutoCAD API）；
    // 点以 double[3] variant 数组传递；失败统一 CadRuntimeException。
    private dynamic ModelSpace()
    {
        if (_doc == null) throw new CadRuntimeException("无打开的图纸");
        return _doc.ModelSpace;
    }

    private static double[] Pt(double x, double y) => new[] { x, y, 0.0 };

    /// <summary>图层幂等确保（镜像影子侧 ResolveLayer；厂商文档赋不存在层会 COM 报错）。</summary>
    private void EnsureLayer(string layer)
    {
        try { dynamic l = _doc.Layers.Item(layer); if (l != null) return; }
        catch { /* 不存在→创建 */ }
        _doc.Layers.Add(layer);
    }

    private void SetLayer(dynamic e, string? layer)
    {
        if (layer == null) return;
        EnsureLayer(layer);
        e.Layer = layer;
    }

    public void AddLine(double x1, double y1, double x2, double y2, string? layer = null) => Run(() =>
    {
        try
        {
            dynamic e = ModelSpace().AddLine(Pt(x1, y1), Pt(x2, y2));
            SetLayer(e, layer);
        }
        catch (Exception ex) when (ex is not CadRuntimeException)
        { throw new CadRuntimeException($"AddLine 失败: {ex.Message}", ex); }
    });

    public void AddText(double x, double y, string text, double height, string? layer = null) => Run(() =>
    {
        try
        {
            dynamic e = ModelSpace().AddText(text, Pt(x, y), height);
            SetLayer(e, layer);
        }
        catch (Exception ex) when (ex is not CadRuntimeException)
        { throw new CadRuntimeException($"AddText 失败: {ex.Message}", ex); }
    });

    public void AddCircle(double x, double y, double radius, string? layer = null) => Run(() =>
    {
        try
        {
            dynamic e = ModelSpace().AddCircle(Pt(x, y), radius);
            SetLayer(e, layer);
        }
        catch (Exception ex) when (ex is not CadRuntimeException)
        { throw new CadRuntimeException($"AddCircle 失败: {ex.Message}", ex); }
    });

    public void AddInsert(string blockName, double x, double y, double scale = 1, double rotation = 0, string? layer = null) => Run(() =>
    {
        try
        {
            dynamic e = ModelSpace().InsertBlock(Pt(x, y), blockName, scale, scale, scale, rotation);
            SetLayer(e, layer);
        }
        catch (Exception ex) when (ex is not CadRuntimeException)
        { throw new CadRuntimeException($"AddInsert 失败: {ex.Message}", ex); }
    });

    public void EnsureBlock(string blockName, IReadOnlyList<BlockPrimitive> primitives) => Run(() =>
    {
        if (_doc == null) throw new CadRuntimeException("无打开的图纸");
        try
        {
            dynamic blocks = _doc.Blocks;
            dynamic? existing = null;
            // Item 宽 catch 与 Acad 现状一致（收窄 tracked 不扩）：不存在/COM 探测失败均走创建通道。
            try { existing = blocks.Item(blockName); }
            catch { existing = null; /* 不存在→创建 */ }
            if (existing != null)
            {
                // 重名碰撞守卫（对齐 Acad）：名不在本方创建集合=预存用户块（skill 符号名
                // 撞用户自有块）→复用早退（非破坏），绝不 Delete 用户内容。
                if (!_createdBlocks.Contains(blockName)) return;
                // 重入补全（对齐 Acad）：本方先前失败可能残留部分块（中途 COM 失败）——
                // 静默早退会留下静默部分块（读回计数闸只数模型空间，兜不住块内容）。
                // 比对块内实体数与期望基元数：完整→复用（幂等保持）；不一致（不足=残留）→
                // 倒序清除残留基元再重建。仅本方创建块（_createdBlocks 守卫）清除安全；
                // 块定义本身保留（origin 不变，引用不受影响）。
                // ZWCAD COM 与 AutoCAD 同构：block.Count/.Item(i)/.Delete()（真机测试核定）。
                int count = (int)existing.Count;
                if (count == primitives.Count) return;
                for (int i = count - 1; i >= 0; i--)
                {
                    dynamic item = existing.Item(i);
                    item.Delete();
                }
                AddBlockPrimitives(existing, primitives);
                return;
            }
            // Blocks.Add 签名序按厂商 profile 分支（ZWCAD 实测 origin 先；AutoCAD 文档 Name 先）
            dynamic block = VendorProfiles.Zwcad.BlocksAddNameFirst
                ? blocks.Add(blockName, Pt(0, 0))
                : blocks.Add(Pt(0, 0), blockName);
            // 创建成功即入本方集合（先于基元填充）：中途失败残留的部分块也属"本方"，
            // 重入走补全重建通道；预存用户块永不入集合。
            _createdBlocks.Add(blockName);
            AddBlockPrimitives(block, primitives);
        }
        catch (Exception ex) when (ex is not CadRuntimeException)
        { throw new CadRuntimeException($"EnsureBlock 失败: {ex.Message}", ex); }
    });

    // 块基元填充（创建与重入补全共用；Zwcad 无忙重试基础设施，单次 COM 失败即上抛）。
    private static void AddBlockPrimitives(dynamic block, IReadOnlyList<BlockPrimitive> primitives)
    {
        foreach (var p in primitives)
        {
            switch (p)
            {
                case BlockLine l: block.AddLine(Pt(l.X1, l.Y1), Pt(l.X2, l.Y2)); break;
                case BlockCircle c: block.AddCircle(Pt(c.X, c.Y), c.Radius); break;
                case BlockText t: block.AddText(t.Value, Pt(t.X, t.Y), t.Height); break;
                default: throw new CadRuntimeException($"不支持的块基元: {p.GetType().Name}");
            }
        }
    }

    public int EntityCount() => Run(() =>
    {
        try { return (int)ModelSpace().Count; }
        catch (Exception ex) when (ex is not CadRuntimeException)
        { throw new CadRuntimeException($"EntityCount 失败: {ex.Message}", ex); }
    });

    /// <summary>
    /// T9 复审 I-3：最近一次 <see cref="Dispose"/> 收尾是否**确认**本厂商实例已全部退出。
    /// false＝本方 PID 未在 <see cref="VendorGuard.ExitWait"/> 内全部退出，或 Quit 因归属无法证明被拒——**不得**当作已停止。
    /// <para>T9 复审第二轮 N-2：按**本方 PID** 判定（<see cref="VendorGuard.WaitForPidsExit"/>），
    /// 不再按「任意 ZWCAD 进程名」——他方实例在场不得被误报成「本方实例未能停止」。</para>
    /// </summary>
    public bool OwnInstanceStopped { get; private set; } = true;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        bool hadApp = _app != null;
        try
        {
            Run(() =>
            {
                try { _doc?.Close(false); } catch { /* 退出时忽略 */ }
                _doc = null;
                // T9 复审第二轮 N-2：Quit 前必须过归属守卫（绝不退出他方实例）。
                OwnInstanceQuitRefusal = null;
                if (CanQuitOwnApp(out string? refusal))
                {
                    try { _app?.Quit(); } catch { /* 退出时忽略 */ }
                }
                else
                {
                    OwnInstanceQuitRefusal = refusal;
                }
                _app = null;
                _appOwnershipProven = false;
            });
        }
        catch { /* 队列已关闭等 */ }
        _queue.CompleteAdding();
        _staThread.Join(TimeSpan.FromSeconds(10));
        // Quit 返回≠进程退出：CUIX 回写发生在退出尾段；测试宿主若先退出会留下
        // 不完整收尾（ZCR 残留簇证据）。等待进程退出闭合该窗口（2026-11-22 复现分析）。
        // T9 复审 I-3/N-2：**接住 bool** 且按**本方 PID** 判定——超时未退出必须如实反映为
        // 「未能停止」，绝不静默；也绝不把他方 ZWCAD 进程误报成本方。
        OwnInstanceStopped = VerifyOwnInstancesStopped(hadApp);
        if (OwnInstanceStopped) UnregisterOwnInstances();
    }
}
