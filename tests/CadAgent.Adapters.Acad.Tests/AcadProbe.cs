using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// AutoCAD 真机可用性探针（Lazy 缓存，整套测试只探一次）。
/// <para>
/// **T9（2027-01-01）改造要点**：
/// </para>
/// <list type="bullet">
/// <item>取消「检出任意 acad 进程即 Skip」的标准降低——改为与产品同一套归属判定
///   （<see cref="VendorGuard.EnsureNoForeignInstance"/>）：<c>Own</c> 需显式授权才清除、
///   <c>Unknown</c> 轮询等待至超时如实报告、<c>UserSession</c> 立即报告且**不代为关闭**。</item>
/// <item>**停止必须可验证**：<c>app.Quit()</c> 之后按**本方 PID** 等待退出；本方实例**确实退出**才可返回可用；
///   未退出必须返回不可用并写明「本方实例未能停止（PID=…）」，**绝不允许**用「可用」掩盖。</item>
/// <item>ProgID 钉版本 + 启动前只读校验（孤儿注册/未注册/版本不符各有独立文案）。</item>
/// <item>激活失败四类可区分（已有实例拒绝呼叫 / 孤儿注册 / 注册表事实不可判定 / 其它）。</item>
/// <item>**T9 复审 I-1 / M① / M④ / M⑦**：Quit 前必须证明手上实例由本次激活产生（无法证明即拒绝 Quit）；
///   激活前快照失败**不得登记任何 PID**；收尾按本方 PID 判定（不把他方 PID 误报成本方）；
///   忙拒绝判定沿 <c>InnerException</c> 链（与 <c>AcadRuntime.IsBusyRejection</c> 同一实现）。</item>
/// </list>
/// </summary>
internal static class AcadProbe
{
    private static int _evaluations;

    /// <summary>
    /// T9 复审第三轮 Important-2：探针的 **COM 激活缝**。默认真实激活；装配级结构性守卫
    /// （<see cref="TestComActivationGuard"/>）把默认值换成 **fail-loud 桩**——任何忘记显式
    /// opt-in 的类读到 <see cref="Available"/> 都只会**变红**，绝不真的拉起 AutoCAD
    /// （旧实现直接 `Activator.CreateInstance(type)`，正是此前事故中拉起实例的路径）。
    /// </summary>
    internal static Func<Type, object?> CreateComInstance = DefaultCreateComInstance;

    /// <summary>
    /// T9 复审第四轮 New-3：生产默认收敛为**具名方法**，使结构性守卫的「身份断言」可与生产默认
    /// 逐字比对 <c>Method</c>（旧 lambda 形态下守卫被摘掉也拿不到可比的参照物）。行为逐字不变。
    /// </summary>
    internal static object? DefaultCreateComInstance(Type t) => Activator.CreateInstance(t);

    /// <summary>
    /// T9 门禁修复：ProgID → <see cref="Type"/> 的**解析缝**（默认逐字等价于
    /// <c>Type.GetTypeFromProgID</c>，生产/真机行为不变）。存在的唯一理由：让「探针缓存按激活缝身份
    /// 分槽」的零 CAD 用例能在**不依赖本机注册表事实**的前提下确定性地走到激活缝——
    /// 否则「本机无 AutoCAD ProgID」时探针在①就早退，fail-loud 断言会因环境而假红。
    /// **只读注册表，绝不激活任何 COM、绝不启动任何进程**。
    /// </summary>
    internal static Func<string, Type?> ProgIdTypeResolver = Type.GetTypeFromProgID;

    /// <summary>
    /// 探针 Lazy 求值次数（**只读计数器：读它不触发求值**）——
    /// 供「未授权时真机探针不被触碰」的用例钉住：先记 before、调用被测入口、再断 unchanged。
    /// 求值即意味着可能 COM 激活 AutoCAD，故该计数是「是否触达真机探针」的可断言信号。
    /// </summary>
    internal static int Evaluations => Volatile.Read(ref _evaluations);

    /// <summary>探针收尾等待本方实例退出的上界。</summary>
    internal static TimeSpan ExitWait = TimeSpan.FromSeconds(20);

    /// <summary>
    /// `WaitForPidsExit` 已判本方 PID 退出后，对枚举缝做**有界沉降等待**的上界。
    /// <para>真机实测（2027-01-01）：`HasExited` 翻真后进程表项仍残留 ~0.5s（`GetProcessesByName` 仍枚举到），
    /// 立即扫描会把「正在退出」误判成「未停止」；上界内等枚举消失即可正确判「已停止」。</para>
    /// </summary>
    internal static TimeSpan SettleWait = TimeSpan.FromSeconds(3);

    // ---- T10：进程数审计（只读；通道侧） ----
    // 真机通道跑**前后**各记录一次 acad 与 ZWCAD 的进程数（附 PID 列表）。
    // **发现非本方登记的进程 → 立即停下报告，不得关闭或杀死**——本探针只读、绝不关闭/杀死任何进程。
    private static VendorProcessAuditSnapshot? _auditBefore;
    private static VendorProcessAuditSnapshot? _auditAfter;

    /// <summary>最近一次探针求值**跑前**的进程数审计快照（只读；未求值/未授权为 null）。</summary>
    internal static VendorProcessAuditSnapshot? AuditBefore => _auditBefore;

    /// <summary>最近一次探针求值**跑后**的进程数审计快照（只读；未跑完为 null）。</summary>
    internal static VendorProcessAuditSnapshot? AuditAfter => _auditAfter;

    /// <summary>记录跑后进程数审计（**只读**；异常一律吞掉并记 null，绝不影响探针结论）。</summary>
    private static void RecordAuditAfter()
    {
        try { _auditAfter = VendorProcessAudit.AuditCadAndZwcad(); }
        catch { _auditAfter = null; }
    }

    /// <summary>
    /// 收尾判定的**纯函数**（单测可钉，不触 COM / 不触进程）：
    /// 只有本方实例**确实全部退出**才判可用；未退出一律不可用并写明 PID。
    /// <para><paramref name="ownPids"/> 非 null 时按**本方 PID** 判定（M④）：只有本方 PID 仍在才算
    /// 「本方实例未能停止」；他方实例在场只作为附注，**不计入本方收尾**（归属误报消除）。
    /// <paramref name="ownPids"/> 为 null 时保留旧口径（任意残留都算未停止）。</para>
    /// </summary>
    internal static (bool Ok, string Reason) DecideAfterQuit(
        bool exited, VendorInstanceScan remaining, IReadOnlyCollection<int>? ownPids = null,
        TimeSpan? waited = null, bool registrationPersisted = true, TimeSpan? settledAfter = null)
    {
        var all = remaining.Instances.Where(i => i.Pid > 0).ToArray();

        // 只读扫描 fail-closed（枚举失败）⇒ **不得**判可用：合成项 Pid=0 会被 `Pid > 0` 过滤掉，
        // 若继续往下走，exited==true 且 ownLeft 为空会落「已停止」——「查不到」不等于「已退出」。
        if (remaining.EnumerationFailed)
        {
            // F2（复审 Minor）：三态——有 PID 就列出；显式传空集合写「（未提供本方 PID）」（无「读」这个动作，
            // 不得写成「不可读」）；只有未传（null）才写「不可读」。
            string ids = ownPids is { Count: > 0 }
                ? string.Join(",", ownPids.OrderBy(p => p))
                : ownPids is null ? "不可读" : "（未提供本方 PID）";
            return (false,
                $"本方实例未能停止（PID={ids}）：只读扫描 fail-closed（{remaining.Error}）⇒ 无法确认本方实例已退出——" +
                "**不得**当作可用；本工具不代为杀死它，请人工确认后重跑（残留实例会被记为本工具残留，授权后可清除）" +
                $"；登记文件={RegistryFilePathText()}。");
        }

        if (ownPids is null)
        {
            if (exited && !remaining.HasAny)
                return (true, string.Empty);

            string pidText = all.Length > 0 ? string.Join(",", all.Select(i => i.Pid.ToString())) : "不可读";
            return (false, NotStoppedReason(pidText, null, exited, waited, registrationPersisted, settledAfter));
        }

        var ownSet = new HashSet<int>(ownPids);
        var ownLeft = all.Where(i => ownSet.Contains(i.Pid)).ToArray();
        var foreign = all.Where(i => !ownSet.Contains(i.Pid)).ToArray();

        if (exited && ownLeft.Length == 0)
            return (true, string.Empty);

        string ownText = ownLeft.Length > 0 ? string.Join(",", ownLeft.Select(i => i.Pid.ToString())) : "不可读";
        string foreignNote = foreign.Length > 0
            ? $"（另有非本方实例在场 PID={string.Join(",", foreign.Select(i => i.Pid.ToString()))}，不计入本方收尾）"
            : null;
        return (false, NotStoppedReason(ownText, foreignNote, exited, waited, registrationPersisted, settledAfter));
    }

    private static string NotStoppedReason(
        string pidText, string? foreignNote, bool exited, TimeSpan? waited, bool registrationPersisted,
        TimeSpan? settledAfter = null)
    {
        string waitedText = waited is TimeSpan w
            ? $"实际等待 {w.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}s（上界 {ExitWait}）"
            : $"实际等待时长不可测（未计时；上界 {ExitWait}）";
        string cause;
        if (exited)
        {
            string settleText = settledAfter is TimeSpan s
                ? $"经有界沉降等待 {s.TotalSeconds.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}s（上界 {SettleWait}）后只读扫描"
                : "但随后的只读扫描";
            cause = $"等待**已提前返回**（本方 PID 被判已退出，{waitedText}），{settleText}**仍在进程表中见到该 PID**" +
                    "（存活缝判已退出、枚举缝仍可见；退出中/僵尸形态为推测）";
        }
        else
        {
            cause = $"Quit 已发出但进程仍在（{waitedText}）";
        }
        string registration = registrationPersisted
            ? string.Empty
            : $"；另：PID={pidText} **读回校验未命中**（登记文件无该 PID 记录，或登记文件不可读）⇒ 后续按 Unknown / 用户会话处置，" +
              $"{VendorGuard.KillOptInVariable} 与 {VendorGuard.KillUnprovenOptInVariable} 对它**均不生效**，须人工关闭";
        return $"本方实例未能停止（PID={pidText}）{foreignNote}：{cause}——" +
               "**不得**当作可用；本工具不代为杀死它，请人工确认后重跑（残留实例会被记为本工具残留，授权后可清除）" +
               registration + $"；登记文件={RegistryFilePathText()}。";
    }

    /// <summary>
    /// **实际**登记文件路径（只读、绝不抛）。
    /// <para>N-h：测试装配的 `TestInstanceRegistryGuard` 会把登记目录重定向到临时目录——报告给出真实路径，
    /// 操作者才能找到记录（否则按默认路径去找会「查无此文件」而以为「可清除」）。</para>
    /// </summary>
    private static string RegistryFilePathText()
    {
        try { return VendorGuard.RegistryFilePathFor(VendorProfiles.Acad.ProcessName); }
        catch { return "不可读（路径推导失败）"; }
    }

    /// <summary>只读扫描结果里是否仍枚举到本方 PID 之一。</summary>
    private static bool OwnPidListed(VendorInstanceScan scan, IReadOnlyCollection<int> ownPids)
    {
        var own = new HashSet<int>(ownPids);
        return scan.Instances.Any(i => own.Contains(i.Pid));
    }

    /// <summary>
    /// 退出竞态的**有界沉降等待**（只读）：<c>exited==true</c> 后进程表项仍残留（实测 ~0.5s）时，
    /// 每 250ms 重扫一次，直到不再枚举到本方 PID 或到达 <see cref="SettleWait"/> 上界。
    /// 返回最后一次扫描结果与沉降耗时（上界内仍见到 ⇒ 调用方按「未停止」如实报告）。
    /// </summary>
    private static (VendorInstanceScan Scan, TimeSpan Waited) WaitEnumerationToSettle(IReadOnlyCollection<int> ownPids)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            VendorInstanceScan scan = VendorGuard.ScanInstances(VendorProfiles.Acad);
            if (!OwnPidListed(scan, ownPids) || sw.Elapsed >= SettleWait)
            {
                sw.Stop();
                return (scan, sw.Elapsed);
            }
            Thread.Sleep(250);
        }
    }

    /// <summary>
    /// 探针 <c>Quit</c> 的**忙拒绝有界重试**（与生产 <c>AcadRuntime.RetryBusy</c> 同一判定
    /// <see cref="IsStartupRejection"/> 与同一组 <c>StartupRetryAttempts</c>/<c>StartupRetryDelay</c>）。
    /// <para>真机实测（2027-01-01）：<c>app.Quit()</c> 抛 <c>0x8001010A RPC_E_SERVERCALL_RETRYLATER</c>
    /// 后进程一直存活——旧实现无重试，异常路径再试一次即吞，20s 等待后仍留残留实例。</para>
    /// </summary>
    private static void QuitWithBusyRetry(dynamic app)
    {
        for (int i = 0; ; i++)
        {
            try { app.Quit(); return; }
            catch (Exception ex) when (IsStartupRejection(ex) && i < AcadRuntime.StartupRetryAttempts - 1)
            {
                Thread.Sleep(AcadRuntime.StartupRetryDelay);
            }
        }
    }

    /// <summary>
    /// 登记**读回校验**（只读）：登记文件中是否存在该 PID 的记录。
    /// <para><c>VendorInstanceRegistry.Read</c> 读失败一律返回空表 ⇒ <c>false</c> 同时覆盖
    /// 「无记录」与「登记文件不可读」——两种形态都**不得**声称已登记。</para>
    /// </summary>
    private static bool HasRegistryRecordFor(int pid)
    {
        if (pid <= 0) return false;
        try
        {
            foreach (VendorLaunchRecord record in VendorInstanceRegistry.Read(VendorProfiles.Acad.ProcessName))
                if (record.Pid == pid) return true;
            return false;
        }
        catch { return false; }
    }

    // T9 复审第四轮 New-2：字段改为**非 readonly** + 可重建，使「经 Available 路径断言 fail-loud」
    // 的用例能在断言后丢弃被缓存的结论，避免进程级 Lazy 把结构性守卫异常缓存下来污染后续真机类
    // （真机类读 Available 时会拿到缓存的异常而不是重新求值）。生产/真机路径从不调用
    // ResetProbeForTests。
    //
    // **T9 门禁修复（2027-01-01，收口后全量门禁暴露的顺序依赖）**：旧的**单槽进程级 Lazy** 会把
    // 「上一轮真机类留下的结论」返回给**未 opt-in** 的读取者——「未显式 opt-in ⇒ 读 Available 必
    // fail-loud」这条结构性保证在全量顺序下**不成立**（缓存 Ok=true ⇒ 后续 Skip.IfNot 静默通过；
    // Ok=false ⇒ 静默 Skip）。现改为**按「产出该结论时的激活缝身份」分槽**：
    //   ① 读 Available / SkipReason 时先取**当前** CreateComInstance 委托，命中同身份槽位即复用其缓存
    //      （**同一真实缝下重复读不产生额外求值**——否则全量门禁会多次拉起 AutoCAD）；
    //   ② 当前缝身份与任何槽位都不同 ⇒ **另起一个槽位并求值一次**（当前缝为 fail-loud 桩时即抛
    //      InvalidOperationException，由既有 `catch (InvalidOperationException) { throw; }` 透出，
    //      **绝不**被 ClassifyActivationFailure 吞成 Available==false）；
    //   ③ 任何槽位的结论都**只**能被同一身份的缝读走，**绝不**跨身份泄漏。
    // 身份判定见 <see cref="IsSameActivationSeam"/>（ReferenceEquals 或同一 Method+Target）。
    private static readonly object _cacheLock = new();

    /// <summary>
    /// 探针缓存槽键：**激活缝身份** + **授权判定结果** + **求值读到的只读环境缝身份与配置值**。
    /// <para>**2027-01-02 立项（槽键硬化）**：旧键只有激活缝身份——同一激活缝下若授权态或环境缝
    /// （ProgID 解析、注册表读取、进程枚举、注册表目录、HWND→PID 等）变了仍复用旧结论：
    /// CI 无 AutoCAD 时默认解析缝早退「无 AutoCAD ProgID 注册」的不抛异常结论被写进 fail-loud 槽，
    /// 后续注入了解析缝的用例读同槽拿到非异常结论而级联红。现任一项变化都另起槽位重新求值。</para>
    /// <para>委托字段按 <see cref="Delegate.Equals"/> 比较（同一 Method+Target 即同身份，覆盖方法组转换
    /// 每次新建委托实例的形态——见 <c>AcadProbeSeamScopedCacheTests.ReOptIn_WithNewDelegateInstanceOfSameSeam_DoesNotReEvaluate</c>；
    /// 否则每个真机类各求值一次=全量门禁多次拉起 AutoCAD）。</para>
    /// <para>**维护约束**：<c>CreateLazy</c> 新读到的任何可注入缝/可变配置都必须同步加进本键，否则会重新打开跨上下文复用。</para>
    /// </summary>
    private readonly record struct ProbeSlotKey(
        Func<Type, object?> Seam,
        bool Authorized,
        Func<string, Type?> ProgIdResolver,
        Func<string, ProgIdRegistration> RegistrationReader,
        Func<string[]> ProcessNames,
        Func<string, VendorProcessSnapshot[]> InstanceEnumerator,
        Func<int, bool> ProcessAlive,
        Func<int> CurrentProcessId,
        Func<string, IReadOnlyList<VendorLaunchRecord>> OwnershipRecordsReader,
        Func<DateTime?> OwnershipCurrentProcessStartUtc,
        Func<string> RegistryPathProvider,
        Func<object?, int> HwndReader,
        Func<IntPtr, int> WindowProcessId,
        Func<string, VendorProcessSnapshot[]> AuditSnapshotReader,
        Action<int> KillOwnInstance,
        Func<int, bool> UnprovenKillAuthorized,
        bool KillOwnInstancesEnabled,
        TimeSpan GuardWait,
        TimeSpan GuardExitWait,
        TimeSpan PollInterval,
        TimeSpan ClearSettleWait,
        TimeSpan ProbeExitWait,
        TimeSpan ProbeSettleWait,
        int StartupRetryAttempts,
        TimeSpan StartupRetryDelay);

    private static readonly List<(ProbeSlotKey Key, Lazy<(bool Ok, string Reason)> Lazy)> _caches = new();

    private static ProbeSlotKey CurrentSlotKey() => new(
        CreateComInstance,
        LiveLaneGate.IsAuthorized,
        ProgIdTypeResolver,
        VendorProgIdRegistry.RegistrationReader,
        VendorGuard.ProcessNames,
        VendorGuard.InstanceEnumerator,
        VendorGuard.ProcessAlive,
        VendorGuard.CurrentProcessId,
        VendorInstanceOwnershipClassifier.RecordsReader,
        VendorInstanceOwnershipClassifier.CurrentProcessStartUtc,
        VendorInstanceRegistry.PathProvider,
        AcadWindows.HwndReader,
        AcadWindows.WindowProcessId,
        VendorProcessAudit.SnapshotReader,
        VendorGuard.KillOwnInstance,
        VendorGuard.UnprovenKillAuthorized,
        VendorGuard.KillOwnInstancesEnabled,
        VendorGuard.GuardWait,
        VendorGuard.ExitWait,
        VendorGuard.PollInterval,
        VendorGuard.ClearSettleWait,
        ExitWait,
        SettleWait,
        AcadRuntime.StartupRetryAttempts,
        AcadRuntime.StartupRetryDelay);

    /// <summary>当前上下文（激活缝 + 授权态 + 环境事实）对应的缓存槽位（不存在即新建一个**未求值**的 Lazy）。</summary>
    private static Lazy<(bool Ok, string Reason)> LazyForCurrentContext()
    {
        ProbeSlotKey key = CurrentSlotKey();
        lock (_cacheLock)
        {
            foreach ((ProbeSlotKey cachedKey, Lazy<(bool Ok, string Reason)> cachedLazy) in _caches)
                if (cachedKey.Equals(key))
                    return cachedLazy;

            var created = CreateLazy(key.Authorized);
            _caches.Add((key, created));
            return created;
        }
    }

    private static (bool Ok, string Reason) CurrentConclusion() => LazyForCurrentContext().Value;

    private static Lazy<(bool Ok, string Reason)> CreateLazy(bool authorized) => new(() =>
    {
        Interlocked.Increment(ref _evaluations);

        // ⓪ T10（2027-01-01）：**真机通道授权闸**——未设 CADAGENT_LIVE_LANE=1 时，
        //    探针**在任何 ProgID 解析 / 归属守卫 / COM 激活之前**即返回显式「未取证」。
        //    这使**全量门禁不得自行拉起 AutoCAD**（R37）；真机用例据此落「未取证」Skip
        //    （**不是通过、不是静默**）。判定缝抛异常一律 fail-closed 当作未授权。
        //    授权判定结果已进槽键（CurrentSlotKey），此处用建槽时捕获的同一判定，避免键与求值不一致。
        if (!authorized)
        {
            // 未授权：仍如实记录跑前/跑后进程数（**只读**），作为「本轮未触碰任何 CAD 进程」的可复核证据。
            try { _auditBefore = VendorProcessAudit.AuditCadAndZwcad(); } catch { _auditBefore = null; }
            RecordAuditAfter();
            return (false, LiveLaneGate.NotTakenReason);
        }

        // 进程数审计（只读；跑前）。发现非本方登记的进程 → 只如实记录，**绝不关闭或杀死**。
        VendorProcessAuditSnapshot auditBefore = VendorProcessAudit.AuditCadAndZwcad();
        _auditBefore = auditBefore;
        _auditAfter = null;

        // ① ProgID 解析（只读注册表，不激活）
        var type = ProgIdTypeResolver(VendorProfiles.Acad.ProgId);
        if (type == null)
        {
            RecordAuditAfter();
            return (false, $"本机无 AutoCAD ProgID 注册（{VendorProfiles.Acad.ProgId}），跳过真机测试");
        }

        // ② 钉版本只读校验（CLSID → LocalServer32 须指向期望版本；孤儿注册在此即被准确点名）
        ProgIdValidation validation = VendorProgIdRegistry.Validate(
            VendorProfiles.Acad.ProgId, VendorProfiles.Acad.ExpectedLocalServerMarker);
        if (!validation.Ok)
        {
            // T10 修轮1 N2：本路径此前**漏记跑后进程数审计**（AuditAfter 为 null），
            // 而「钉版本校验失败」恰是最需要可复核证据的早退分支之一。补记（只读）。
            RecordAuditAfter();
            return (false, $"AutoCAD ProgID 钉版本校验失败（{validation.Problem}）：{validation.Message}");
        }

        // ③ 归属守卫（不再「有 acad 进程就 Skip」）：Own 需显式授权才清除 / Unknown 轮询等待 /
        //    UserSession 立即如实报告且不代为关闭。异常消息即实际现象。
        try
        {
            VendorGuard.EnsureNoForeignInstance(VendorProfiles.Acad);
        }
        catch (CadRuntimeException ex)
        {
            // T10 修轮1 N2：**发现非本方进程**这条路径此前同样漏记跑后审计（AuditAfter 为 null），
            // 而它恰恰是「本轮有 CAD 进程在场」最需要留痕的一条。补记（只读，绝不关闭/杀死）。
            RecordAuditAfter();
            return (false, ex.Message);
        }

        // T9 复审 M①：快照失败（异常 / 枚举 fail-closed）→ null，**不得登记任何 PID**。
        HashSet<int>? beforePids = SnapshotInstancePids();
        dynamic? app = null;
        int ownPid = 0;
        bool mayQuit = false;
        string? proofRefusal = null;
        try
        {
            app = CreateComInstance(type)!;
            // 真机核定（2026-11-24，AutoCAD 2014）：激活返回≠初始化完成，启动窗口内
            // Visible=false 被拒（实测约 0.4s 后恢复）。拒绝有两种包装形态：
            // Invoke 层→COMException(0x80010001)；GetIDsOfNames 层→MissingMemberException
            // （消息含 HRESULT）。xunit 工作线程非 STA，消息过滤器不适用→双形态有界重试。
            // M1（PR#24 修复波）：上限/延迟引用 AcadRuntime 同一 internal 常量
            // （默认 60×500ms=30s，与 SetVisibleStartupReady 同款语义，不再硬编码漂移）。
            for (int i = 0; ; i++)
            {
                try { app!.Visible = false; break; }
                catch (Exception ex) when (IsStartupRejection(ex) && i < AcadRuntime.StartupRetryAttempts - 1)
                {
                    Thread.Sleep(AcadRuntime.StartupRetryDelay);
                }
            }

            // T9 复审 I-1（第二轮收紧）：只登记**能证明由本次激活产生**的 PID——手上 COM 实例自身的
            // PID（HWND→窗口 PID），且必须再过一遍**只读复核证明**（∉ 激活前快照 + 复核扫描可见 +
            // StartTimeUtc ≥ 快照取样时刻 + 登记表无他方存活登记）；证明不了就既不登记也不 Quit。
            ownPid = ReadInstancePid(app);
            mayQuit = TryProveOwnActivation(ownPid, beforePids, _snapshotAtUtc, out proofRefusal);
            if (mayQuit) RegisterOwnInstance(ownPid, "acad-probe");

            if (!mayQuit)
            {
                // T9 复审第三轮 Minor-3：旧实现既不落审计也不登记未证实，且**留下已激活实例**——
                // 操作者拿不到可动作的 PID，残留也无法经精确点名授权恢复。现补：只读披露 + 审计 +
                // 「本方未证实」登记（登记条件与运行时同一套，绝不放宽 kill 安全）。
                RecordAuditAfter();
                return (false, BuildQuitRefusal(proofRefusal ?? "归属无法证明", beforePids, _snapshotAtUtc));
            }

            QuitWithBusyRetry(app);
            // T9 复审 M④：停止必须可验证，且按**本方 PID** 判定（不把他方 acad 进程误报成本方）。
            var ownPids = new[] { ownPid };
            var waited = System.Diagnostics.Stopwatch.StartNew();
            bool exited = VendorGuard.WaitForPidsExit(ownPids, ExitWait);
            waited.Stop();
            VendorInstanceScan remaining = VendorGuard.ScanInstances(VendorProfiles.Acad);
            TimeSpan? settledAfter = null;
            // 2027-01-01 真机实测竞态：HasExited 已翻真（exited=true）后进程表项仍残留 ~0.5s，
            // 立即扫描仍会枚举到本方 PID → 误判「未停止」。对枚举缝做**有界沉降等待**后再判定；
            // 只有上界内仍见到才落「未停止」。
            if (exited && OwnPidListed(remaining, ownPids))
            {
                (remaining, TimeSpan settleWaited) = WaitEnumerationToSettle(ownPids);
                settledAfter = settleWaited;
            }
            (bool ok, string reason) = DecideAfterQuit(
                exited, remaining, ownPids,
                waited.Elapsed, HasRegistryRecordFor(ownPid), settledAfter);
            if (ok) UnregisterOwnInstances();
            RecordAuditAfter();
            return (ok, reason);
        }
        catch (InvalidOperationException)
        {
            // T9 复审第四轮 New-2：**结构性守卫的 fail-loud 必须穿透**，绝不得被本 catch 吞成
            // 「Available==false → Skip.IfNot 静默跳过」。旧实现把它交给下面的通用 catch，
            // 经 ClassifyActivationFailure（只返字符串、从不 rethrow）变成「不可用」→
            // 「忘记注入即变红」这条结构性性质在探针缝上**不成立**。
            // 本层只会收到装配级 fail-loud 桩抛的 InvalidOperationException（真实 COM 激活失败
            // 抛的是 COMException / TargetInvocationException），故此 rethrow 不改变真机语义。
            //
            // T10 修轮1 N2：**重抛前补记跑后进程数审计**（只读）——本路径此前漏记，
            // 使「任一返回路径 AuditAfter 非 null」不成立；重抛语义一字未改。
            RecordAuditAfter();
            throw;
        }
        catch (Exception ex)
        {
            if (app == null)
            {
                // 激活层即失败：区分四类（已有实例拒绝呼叫 / 孤儿注册 / 注册表事实不可判定 / 其它）。
                RecordAuditAfter();
                return (false, ClassifyActivationFailure(ex));
            }

            // 激活成功后异常：best-effort 收尾，不留 acad.exe（探针文档契约"失败不留实例"）。
            // I-1：只有已证明归属才允许 Quit。
            try { if (mayQuit) QuitWithBusyRetry(app); } catch { /* 收尾失败不二次抛（RPC 已断连等） */ }
            // T9 复审第二轮 N-6：ownPid<=0 时 WaitForPidsExit 因 pid<=0 → continue 立即返回 true，
            // 旧文案却称「已 best-effort 收尾」——**不实**。如实区分（见 DescribeCleanupOutcome）。
            bool confirmedCleanup = false;
            try
            {
                if (ownPid > 0) confirmedCleanup = VendorGuard.WaitForPidsExit(new[] { ownPid }, ExitWait);
            }
            catch { confirmedCleanup = false; /* 收尾失败不二次抛 */ }
            if (confirmedCleanup)
            {
                // 与主路径同款（N-j）：HasExited 翻真后进程表项仍残留 ~0.5s；先让枚举沉降再记跑后审计，
                // 否则 AuditAfter 会落在残窗内把「已退出」记成 acad=1。沉降只影响审计观测，不改结论。
                try { WaitEnumerationToSettle(new[] { ownPid }); } catch { /* best-effort */ }
            }
            string registrationNote = ownPid > 0 && !HasRegistryRecordFor(ownPid)
                ? "；另：登记**读回校验未命中**（登记文件无该 PID 记录，或登记文件不可读）⇒ 后续按 Unknown / 用户会话处置，" +
                  $"{VendorGuard.KillOptInVariable} 与 {VendorGuard.KillUnprovenOptInVariable} 对它**均不生效**，须人工关闭"
                : string.Empty;
            RecordAuditAfter();
            return (false,
                $"AutoCAD 探针激活后异常（{DescribeCleanupOutcome(ownPid, confirmedCleanup)}）：{ex.Message}；真机环境须人工排查后重跑{registrationNote}");
        }
    });

    /// <summary>
    /// T9 复审第二轮 N-6：激活后异常分支的收尾结论文案（**纯函数**，可单测）。
    /// <para><paramref name="ownPid"/>&lt;=0 时 <see cref="VendorGuard.WaitForPidsExit"/> 因
    /// <c>pid&lt;=0 → continue</c> 会**立即返回 true**——那不是「已收尾」的证据。
    /// 旧实现无论哪种情况都写「已 best-effort 收尾」，属**不实文案**；现按三种事实分别表述。</para>
    /// </summary>
    internal static string DescribeCleanupOutcome(int ownPid, bool confirmedExit)
    {
        if (ownPid <= 0) return "未能确认收尾（PID 不可判定）";
        return confirmedExit
            ? $"已确认本方实例退出（PID={ownPid}）"
            : $"未能确认收尾（本方 PID={ownPid} 仍在）";
    }

    public static bool Available => CurrentConclusion().Ok;

    /// <summary>
    /// **测试专用**：丢弃**全部**已缓存的探针结论（<see cref="Available"/> / <see cref="SkipReason"/>）。
    /// 语义保持「强制丢弃缓存」（**含**真机缝的结论），故调用它会让后续真机类**重新求值一次**；
    /// 结构性修之后「未 opt-in ⇒ fail-loud」已不再依赖本方法，真机类与产品代码从不调用它。
    /// </summary>
    internal static void ResetProbeForTests()
    {
        lock (_cacheLock) _caches.Clear();
    }

    /// <summary>跳过原因（与 Available 同一次 Lazy 求值记录；先读 Available 再读本属性）。</summary>
    public static string SkipReason => CurrentConclusion().Reason;

    // ---- 本方实例登记（Own 归属依据；登记文件在仓库之外） ----

    private static readonly List<int> _registeredPids = new();

    /// <summary>手上 COM 实例的进程 PID（实例 HWND → 窗口 PID）；0＝不可判定。**只读**。</summary>
    private static int ReadInstancePid(object? app)
    {
        try
        {
            int hwnd = AcadWindows.HwndReader(app);
            if (hwnd == 0) return 0;
            return AcadWindows.WindowProcessId(new IntPtr(hwnd));
        }
        catch { return 0; }
    }

    /// <summary>激活前实例 PID 快照；<c>null</c>＝快照失败 → 不得登记任何 PID（M①）。</summary>
    private static HashSet<int>? SnapshotInstancePids()
    {
        _snapshotAtUtc = DateTime.UtcNow;   // T9 复审第二轮 I-1：取样时刻与快照同批记录
        try
        {
            var pids = new HashSet<int>();
            if (!VendorGuard.AnyInstanceRunning(VendorProfiles.Acad)) return pids;
            VendorInstanceScan scan = VendorGuard.ScanInstances(VendorProfiles.Acad);
            if (scan.EnumerationFailed) return null;
            foreach (VendorInstanceInfo info in scan.Instances)
                if (info.Pid > 0) pids.Add(info.Pid);
            return pids;
        }
        catch { return null; }   // M①：快照失败即跳过登记（绝不退化成空集）
    }

    /// <summary>激活前快照的取样时刻（UTC）——证明「候选实例创建晚于快照」的基准。</summary>
    private static DateTime _snapshotAtUtc;

    /// <summary>
    /// T9 复审第二轮 I-1：探针侧归属证明（与 <c>AcadRuntime.TryProveOwnActivation</c> 同口径）。
    /// 要求：PID&gt;0；激活前快照成功且该 PID ∉ 快照；**再取一次只读扫描**且该 PID 在其中；
    /// <c>StartTimeUtc</c> 可读且 ≥ 快照取样时刻；登记表中不存在同一 PID+启动时间但登记进程非本进程
    /// 且仍存活的记录。任一不成立即返回 false 并写明原因（**不登记、不 Quit**）。
    /// </summary>
    internal static bool TryProveOwnActivation(
        int pid, HashSet<int>? beforePids, DateTime snapshotAtUtc, out string? refusal)
    {
        refusal = null;
        if (pid <= 0) { refusal = "手上 AutoCAD 实例 PID 不可判定（HWND/窗口→PID 读取失败）"; return false; }
        if (beforePids is null) { refusal = "激活前实例快照失败（无法证明手上实例由本次激活产生）"; return false; }
        if (beforePids.Contains(pid)) { refusal = $"手上 AutoCAD 实例 PID={pid} 在本次激活前已存在（可能被他方 acad 抢占）"; return false; }

        VendorInstanceScan rescan;
        try { rescan = VendorGuard.ScanInstances(VendorProfiles.Acad); }
        catch (Exception ex) { refusal = $"复核只读扫描失败（{ex.GetType().Name}），fail-closed"; return false; }
        if (rescan.EnumerationFailed) { refusal = $"复核只读扫描 fail-closed（{rescan.Error}）"; return false; }

        VendorInstanceInfo? now = rescan.Instances.FirstOrDefault(i => i.Pid == pid);
        if (now == null) { refusal = $"复核只读扫描未发现 PID={pid}（无法证明由本次激活产生）"; return false; }
        if (now.StartTimeUtc is not DateTime start) { refusal = $"PID={pid} 启动时间不可读（无法证明创建晚于快照时刻）"; return false; }
        if (start.ToUniversalTime() < snapshotAtUtc)
        {
            refusal = $"PID={pid} 启动时间 {start.ToUniversalTime():yyyy-MM-dd HH:mm:ss}Z 早于激活前快照取样时刻 " +
                      $"{snapshotAtUtc:yyyy-MM-dd HH:mm:ss}Z（进程创建必晚于快照）";
            return false;
        }
        if (VendorGuard.HasForeignLiveOwnerRecord(VendorProfiles.Acad.ProcessName, pid, now.StartTimeUtc))
        {
            refusal = $"登记表中已存在 PID={pid}（同一启动时间）且登记进程非本进程并仍存活的记录（另一任务派发）";
            return false;
        }
        return true;
    }

    /// <summary>
    /// T9 复审第三轮 Minor-3：探针**拒绝 Quit** 分支的只读披露 + 审计 + 「本方未证实」登记
    /// （**只读**：不启动、不附着、不关闭、不杀死任何进程；纯函数式的可单测入口）。
    /// <para>登记条件与运行时 <c>AcadRuntime.BuildQuitRefusal</c> 同一套，**不放宽任何 kill 安全**：
    /// ① 激活前快照必须成功（<paramref name="beforePids"/> 非 null）；② 该 PID ∉ 快照；
    /// ③ 无可见主窗口；④ 启动时间不得**早于**快照取样时刻（Minor-2：早于即被正面证伪）；
    /// ⑤ 登记表中不得存在「同一 PID + 同一启动时间、登记进程非本进程且仍存活」的记录
    /// （Important-1：绝不覆写另一存活任务的已证实登记）。</para>
    /// </summary>
    internal static string BuildQuitRefusal(string reason, HashSet<int>? beforePids, DateTime snapshotAtUtc)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("AutoCAD 探针**拒绝 Quit**（").Append(reason).Append("）：绝不退出他方实例；")
          .Append("**已激活的实例留在场上**（本工具不代为关闭），本轮不判可用。");

        VendorInstanceScan scan;
        try { scan = VendorGuard.ScanInstances(VendorProfiles.Acad); }
        catch (Exception ex)
        {
            scan = new VendorInstanceScan(true, $"{ex.GetType().Name}: {ex.Message}", Array.Empty<VendorInstanceInfo>());
        }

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
            // T10 修轮5 F3（探针侧镜像，与生产侧同源收口）：**只在 `RegisterUnproven` 成功后**自增。
            // **六道登记门、只读扫描 dump、`AppendAudit`、`"acad-probe-unproven:"` 用途串一律不动**。
            int registered = 0;
            foreach (VendorInstanceInfo info in scan.Instances)
            {
                sb.Append("[PID=").Append(info.Pid)
                  .Append("，启动时间=").Append(info.StartTimeUtc is DateTime t ? t.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss") + "Z" : "不可读")
                  .Append(info.HasVisibleWindow ? "，窗口标题=\"" + info.WindowTitle + "\"" : "，无可见窗口")
                  .Append("]；");

                if (beforePids is null) continue;             // 快照失败 → 不登记（不得放宽 kill 安全）
                if (beforePids.Contains(info.Pid)) continue;   // 激活前就在场 → 他方实例
                // T9 复审第四轮（归属分类缺口）④：与 Classify / 两条清除路径**同一最窄例外**——
                // 只有**本进程自己**的已证实启动登记（非 Unproven + 启动时间一致）才算本方实例；
                // 该例外成立时**不再走未证实登记**（已证实记录在册，重复登记只会覆写它）。
                bool ownProven = VendorGuard.HasOwnProvenLaunchRecord(
                    VendorProfiles.Acad.ProcessName, info.Pid, info.StartTimeUtc);
                if (info.HasVisibleWindow && !ownProven) continue;   // 可能是用户会话
                if (ownProven) continue;
                // Minor-2：启动时间早于快照取样时刻 → 已被正面证伪，不得登记为本方未证实残留。
                if (info.StartTimeUtc is DateTime disproven && disproven.ToUniversalTime() < snapshotAtUtc) continue;
                // Important-1：另一活着的任务已证实登记该 PID+启动时间 → 绝不登记（不得覆写）。
                if (VendorGuard.HasForeignLiveOwnerRecord(VendorProfiles.Acad.ProcessName, info.Pid, info.StartTimeUtc)) continue;
                try
                {
                    VendorInstanceRegistry.RegisterUnproven(
                        VendorProfiles.Acad.ProcessName, info.Pid, info.StartTimeUtc, "acad-probe-unproven:" + reason);
                    // T10 断路器裁定 N-1（探针镜像同款）：`RegisterUnproven` 整体包在 try/catch 内
                    // ⇒ **「未抛出」≠「已落盘」**；改为**读回校验**后才计数（`Read` fail-closed 返回空表
                    // ⇒ 不计数，落零登记如实分支）。**未改任何登记门、未新增生产缝。**
                    foreach (VendorLaunchRecord persisted in VendorInstanceRegistry.Read(VendorProfiles.Acad.ProcessName))
                    {
                        if (persisted.Pid == info.Pid && persisted.Unproven) { registered++; break; }
                    }
                }
                catch { /* 登记失败不抛（降级为不可自动恢复） */ }
            }
            // T10 修轮5 F3：零条登记时**不得**再写「候选已登记」。`registered > 0` 时**原样**拼既有句子。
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
                // **三处零登记文案逐字一致**（Acad 生产 / Zwcad 生产 / 本探针镜像）。
                sb.Append("本次扫描**未新增登记**任何「本方未证实」候选（登记门未命中或登记写入失败）⇒ 不可经 ")
                  .Append(VendorGuard.KillUnprovenOptInVariable)
                  .Append(" 自动清除本次扫描到的候选；若登记文件中**已有**未证实记录，仍按其既有精确点名授权规则处置，否则须人工关闭。");
            }
        }

        string text = sb.ToString();
        try { VendorInstanceRegistry.AppendAudit(VendorProfiles.Acad.ProcessName, "probe-quit-refused\t" + text); }
        catch { /* 审计落盘失败不影响主流程 */ }
        return text;
    }

    private static void RegisterOwnInstance(int pid, string purpose)
    {
        if (pid <= 0) return;
        try
        {
            DateTime? start = null;
            try
            {
                VendorInstanceScan scan = VendorGuard.ScanInstances(VendorProfiles.Acad);
                if (!scan.EnumerationFailed)
                    start = scan.Instances.FirstOrDefault(i => i.Pid == pid)?.StartTimeUtc;
            }
            catch { /* 取不到启动时间 → 记 null（后续分类按非 Own 处理，安全侧失败） */ }

            VendorInstanceRegistry.Register(VendorProfiles.Acad.ProcessName, pid, start, purpose);
            if (!_registeredPids.Contains(pid)) _registeredPids.Add(pid);
        }
        catch { /* 登记失败降级为未登记（后续按 Unknown 轮询），安全侧失败 */ }
    }

    private static void UnregisterOwnInstances()
    {
        foreach (int pid in _registeredPids)
        {
            try { VendorInstanceRegistry.Unregister(VendorProfiles.Acad.ProcessName, pid); } catch { /* best-effort */ }
        }
        _registeredPids.Clear();
    }

    /// <summary>
    /// 激活层失败的四类区分（纯函数：只看异常 + 只读注册表事实）。
    /// ① 已有实例拒绝接收呼叫；② 孤儿注册；③ 注册表事实不可判定；④ 其它。
    /// </summary>
    internal static string ClassifyActivationFailure(Exception ex)
    {
        if (IsStartupRejection(ex))
            return "AutoCAD 已有实例拒绝接收呼叫（0x80010001 RPC_E_CALL_REJECTED / 0x8001010A）：" +
                   "通常是既有实例处于启动/模态框状态——本机 ProgID 注册正常（有 LocalServer32），" +
                   "**不是**注册缺失类问题；须先按归属处置既有实例后重跑";

        ProgIdRegistration registration = VendorProgIdRegistry.Read(VendorProfiles.Acad.ProgId);

        // T9 复审 M②：注册表事实不可判定（读取失败 / 未注册）不得断言「注册正常、有 LocalServer32」。
        if (registration.ReadError != null || !registration.Registered)
            return $"AutoCAD COM 激活失败（注册表事实不可判定：ProgID {VendorProfiles.Acad.ProgId} " +
                   (registration.ReadError != null
                       ? $"注册表读取失败 [{registration.ReadError}]"
                       : "在本机未注册") +
                   $"，无法断言 LocalServer32 状态）: {ex.Message}";

        if (string.IsNullOrWhiteSpace(registration.LocalServer32))
            return $"AutoCAD ProgID {VendorProfiles.Acad.ProgId} 为孤儿注册（CLSID {registration.Clsid} 无 LocalServer32）: {ex.Message}";

        return $"AutoCAD COM 激活失败（其它原因；本机 ProgID 注册正常、有 LocalServer32）: {ex.Message}";
    }

    /// <summary>
    /// 启动窗口拒绝判定。**T9 复审 M⑦**：与 <c>AcadRuntime.IsBusyRejection</c> 用**同一实现**
    /// （沿 <c>InnerException</c> 链 + 双形态），两侧口径必须一致——
    /// 旧实现只看顶层异常，被包装的 call-rejected 会误判为「其它原因」。
    /// </summary>
    private static bool IsStartupRejection(Exception ex) => AcadRuntime.IsBusyRejection(ex);
}
