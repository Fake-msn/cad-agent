using System.Diagnostics;

namespace CadAgent.Core.Cad;

/// <summary>
/// 厂商实例生命周期守卫（PR#17 CUIX 竞态修复泛化，2026-11-22 事故；T9 归属判定改造，2027-01-01）。
/// <para>
/// 旧口径「检出任意本厂商进程 → 等 10s → 抛『请关闭已有 AutoCAD（含人工会话）』」把
/// 「收尾没真正停掉实例」这个真缺陷掩盖成了「环境不干净」，并导致一批真机用例静默 Skip。
/// 用户裁定：<b>因有 CAD 进程就降低执行标准不可接受</b>。现按归属分别处置：
/// </para>
/// <list type="bullet">
/// <item><c>Own</c>（本工具残留）→ 允许清除后重启，但**清除必须显式授权**（默认不杀；
///   仅在 opt-in 且二次校验 PID+StartTime+无可见窗口+归属 Own 全部一致时执行）；未授权即如实报告。</item>
/// <item><c>Unknown</c>（无窗口且未登记，可能是另一任务派发）→ **轮询等待**至超时，然后如实报告。</item>
/// <item><c>UserSession</c>（有可见主窗口）→ **立即**以可区分的异常报告，**绝不代为关闭**。</item>
/// </list>
/// 机制厂商无关，差异经 <see cref="VendorProfile"/> 参数化。
/// </summary>
public static class VendorGuard
{
    internal static Func<string[]> ProcessNames =
        () => Process.GetProcesses().Select(p => p.ProcessName).ToArray();
    internal static TimeSpan GuardWait = TimeSpan.FromSeconds(10);

    /// <summary>
    /// 收尾等待本厂商进程退出的上界（**public**：产品程序集已从 <c>InternalsVisibleTo</c> 移除，
    /// 收尾方需要读它；它只是等待时长，不是安全门）。
    /// </summary>
    public static TimeSpan ExitWait = TimeSpan.FromSeconds(15);

    /// <summary>轮询节拍（缝：单测压到毫秒级保持确定性）。</summary>
    internal static TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// 清除后**退出窗口**沉降等待的上界（N-k，2027-01-02）。真机实测：进程终结后进程表项仍残留
    /// ~0.5s（枚举仍可见），清除后立即重扫会误报「已发出清除但进程仍在」。以本值为上界、
    /// <see cref="PollInterval"/> 为步进轮询枚举直到该 PID 消失；上界内仍见才如实报「未能停止」。
    /// </summary>
    internal static TimeSpan ClearSettleWait = TimeSpan.FromSeconds(3);

    /// <summary>
    /// 只读实例详情枚举缝（默认真实进程枚举）。**只读**：不启动、不附着、不关闭、不杀死任何进程。
    /// </summary>
    internal static Func<string, VendorProcessSnapshot[]> InstanceEnumerator = DefaultInstanceEnumerator;

    /// <summary>进程存活判定缝（默认按 PID 查进程表；查不到=已不在）。</summary>
    internal static Func<int, bool> ProcessAlive = DefaultProcessAlive;

    /// <summary>当前进程 PID 缝（默认 <see cref="Environment.ProcessId"/>）。</summary>
    internal static Func<int> CurrentProcessId = () => Environment.ProcessId;

    /// <summary>
    /// 清除动作缝（默认按 PID <c>Kill</c>）。**单元测试必须注入记录器，绝不真的杀进程。**
    /// 仅在 <see cref="KillOwnInstancesEnabled"/> 为真且二次校验全部一致时才会被调用。
    /// </summary>
    internal static Action<int> KillOwnInstance = DefaultKillOwnInstance;

    /// <summary>
    /// T9 复审第二轮 N-7：**只读观测**——本进程自启动以来经归属守卫实际**发出**清除动作的次数
    /// （含 Own 与「本方未证实」两条路径）。**不可写**：产品/外部代码只能读，不能改。
    /// 用于让 <c>DeepReadPreflight</c> / <c>CommandRouter</c> 的审计如实反映
    /// 「是否调用了归属守卫 / 是否发生了清除」——旧审计只有一个 <c>foreignInstance</c> 布尔，
    /// 掩盖了「只读探测」与「经守卫清除本工具残留」这两种语义。
    /// </summary>
    public static int ClearedInstanceCount => System.Threading.Volatile.Read(ref _clearedCount);
    private static int _clearedCount;

    /// <summary>清除本工具残留实例的显式授权环境变量（默认关闭）。</summary>
    public const string KillOptInVariable = "CADAGENT_ALLOW_KILL_OWN_INSTANCE";

    /// <summary>
    /// T9 复审第二轮 N-3：清除**本方未证实**残留的显式授权环境变量（默认关闭）。
    /// <para>与 <see cref="KillOptInVariable"/> **完全独立**：设 <c>1</c> **不够**，值必须是
    /// **精确的 PID**（可逗号/分号分隔多个），即操作者必须点名授权要清除哪个进程——
    /// 不存在「一键全清未证实实例」的开关。清除条件在 <see cref="TryClearUnprovenInstance"/>，
    /// 逐条**严格多于** <see cref="TryClearOwnInstance"/>（不放宽任何既有 kill 安全校验）。</para>
    /// </summary>
    public const string KillUnprovenOptInVariable = "CADAGENT_ALLOW_KILL_UNPROVEN_INSTANCE";

    /// <summary>未证实清除的授权判定缝（默认按 <see cref="KillUnprovenOptInVariable"/> 的精确 PID 值）。</summary>
    internal static Func<int, bool> UnprovenKillAuthorized = DefaultUnprovenKillAuthorized;

    private static bool DefaultUnprovenKillAuthorized(int pid)
    {
        if (pid <= 0) return false;
        string? raw = Environment.GetEnvironmentVariable(KillUnprovenOptInVariable);
        if (string.IsNullOrWhiteSpace(raw)) return false;
        foreach (string part in raw.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (int.TryParse(part, out int authorized) && authorized == pid) return true;
        return false;
    }

    /// <summary>默认授权判定的**只读取用**（测试据此钉住「仅设 1 无效 / 必须精确点名 PID」）。</summary>
    internal static Func<int, bool> DefaultUnprovenKillAuthorizedForTest() => DefaultUnprovenKillAuthorized;

    /// <summary>
    /// 清除授权（**默认 false**）：仅当显式设 <see cref="KillOptInVariable"/>=1 时为真。
    /// 缝：单测可覆盖（须自行还原）。
    /// </summary>
    internal static bool KillOwnInstancesEnabled = DefaultKillOptIn();

    private static bool DefaultKillOptIn() =>
        string.Equals(Environment.GetEnvironmentVariable(KillOptInVariable)?.Trim(), "1", StringComparison.Ordinal);

    /// <summary>
    /// 启动时间一致性（±1s 容差；任一侧不可读即**不**一致）。**public** 供适配器侧归属证明复用
    /// 同一口径（产品程序集已从 <c>InternalsVisibleTo</c> 移除，无法直取 classifier 的 internal 成员）。
    /// 纯比较，不触碰任何进程。
    /// </summary>
    public static bool StartTimeMatches(DateTime? a, DateTime? b) =>
        VendorInstanceOwnershipClassifier.StartTimeMatches(a, b);

    /// <summary>
    /// T9 复审第二轮 I-1：登记表中是否存在「同一 PID + 同一启动时间，但登记进程**非本进程且仍存活**」
    /// 的记录——即该实例已被**另一个活着的 CadAgent 任务**登记为它自己的实例。
    /// <para>**fail-closed**：<paramref name="pid"/>&lt;=0、启动时间不可读、登记读失败、
    /// 存活判定抛异常，一律返回 <c>true</c>（视为冲突 → 调用方必须拒绝登记/拒绝 Quit）。</para>
    /// </summary>
    public static bool HasForeignLiveOwnerRecord(string processName, int pid, DateTime? startTimeUtc)
    {
        if (pid <= 0 || startTimeUtc is null) return true;
        IReadOnlyList<VendorLaunchRecord> records;
        try { records = VendorInstanceOwnershipClassifier.RecordsReader(processName) ?? Array.Empty<VendorLaunchRecord>(); }
        catch { return true; }   // 读失败 → 不可判定 → 冲突（拒绝）

        int current;
        try { current = CurrentProcessId(); } catch { current = -1; }

        foreach (VendorLaunchRecord record in records)
        {
            if (record.Pid != pid) continue;
            if (!VendorInstanceOwnershipClassifier.StartTimeMatches(record.StartTimeUtc, startTimeUtc)) continue;
            if (record.OwnerProcessId == current) continue;
            bool alive;
            try { alive = ProcessAlive(record.OwnerProcessId); }
            catch { alive = true; }   // 存活不可判定 → 保守当作仍在跑 → 冲突
            if (alive) return true;
        }
        return false;
    }

    /// <summary>
    /// <b>T9 复审第四轮（归属分类缺口）</b>：该 PID 是否存在**本进程自己**写下的**已证实**启动登记
    /// （非 <c>Unproven</c> + <c>OwnerProcessId == 本进程</c> + 启动时间一致）。
    /// <para>这是「可见主窗口 ⇒ 用户会话」规则的**唯一**最窄例外，供两条清除路径
    /// （<see cref="TryClearOwnInstance"/> / <see cref="TryClearUnprovenInstance"/>）与三处
    /// <c>BuildQuitRefusal</c> 的 <c>HasVisibleWindow</c> 判断**同口径**复用。</para>
    /// <para>**fail-closed**：<paramref name="pid"/>&lt;=0、启动时间不可读、登记读失败、
    /// 当前进程号读失败，一律返回 <c>false</c>（即「不得覆盖可见窗口规则」）。</para>
    /// </summary>
    public static bool HasOwnProvenLaunchRecord(string processName, int pid, DateTime? startTimeUtc)
    {
        if (pid <= 0 || startTimeUtc is null) return false;
        IReadOnlyList<VendorLaunchRecord> records;
        try { records = VendorInstanceOwnershipClassifier.RecordsReader(processName) ?? Array.Empty<VendorLaunchRecord>(); }
        catch { return false; }   // 读失败 → 不得判本方已证实（安全侧）

        int current;
        try { current = CurrentProcessId(); } catch { return false; }

        return VendorInstanceOwnershipClassifier.HasOwnProvenLaunchRecord(pid, startTimeUtc, records, current);
    }

    /// <summary>
    /// <b>T10（2027-01-01）：免确认结束判定（5 条件逐条；任一不满足即不得免确认）。</b>
    /// <para>缝全部走本类既有缝（<see cref="VendorInstanceOwnershipClassifier.RecordsReader"/> /
    /// <see cref="CurrentProcessId"/> / <see cref="ProcessAlive"/>），与
    /// <see cref="HasForeignLiveOwnerRecord"/> **同一口径**；**纯只读**：不启动、不附着、不关闭、不杀死任何进程。</para>
    /// <para><b>fail-closed</b>：登记读失败 / 当前进程号读失败 / 他方存活判定不可用，一律**不得免确认**。</para>
    /// </summary>
    /// <param name="processName">厂商进程名。</param>
    /// <param name="pid">目标实例 PID。</param>
    /// <param name="actualStartTimeUtc">**放行前再取一次只读扫描**得到的该 PID 启动时间（null＝不可见/不可读）。</param>
    /// <param name="comActivationCreatedProof">调用方按 <see cref="VendorEndConfirmation.AcadActivationCreatedProof"/>
    /// 判定的「本进程 COM 激活期证明」。<b>附着既有实例必须传 false。</b></param>
    public static VendorEndDecision DecideEndWithoutConfirmation(
        string processName, int pid, DateTime? actualStartTimeUtc, bool comActivationCreatedProof)
    {
        IReadOnlyList<VendorLaunchRecord> records;
        try { records = VendorInstanceOwnershipClassifier.RecordsReader(processName) ?? Array.Empty<VendorLaunchRecord>(); }
        catch
        {
            return new VendorEndDecision(false, false,
                $"PID={pid} 的启动登记读失败（fail-closed）：不得免确认", null);
        }

        // T10 修轮1 N8：旧实现此处读了一次 `CurrentProcessId()` 存进 `current` 却**从未使用**
        // （条件⑤的「他方存活」判定由下面的 `HasForeignLiveOwnerRecord` 内部按同一口径重算，
        // 「本进程号读不到 → 任何记录都算他方」的 fail-closed 语义**不变**）。删除死变量。
        bool foreignLive = HasForeignLiveOwnerRecord(processName, pid, actualStartTimeUtc);

        return VendorEndConfirmation.Decide(
            pid, actualStartTimeUtc, comActivationCreatedProof, foreignLive, records);
    }

    /// <summary>
    /// <b>T10：把免确认结束结论落审计（只追加、best-effort、绝不抛）。</b>
    /// 条件⑤成立（他方存活任务登记过同一实例）时**必须**调用——不得静默结束。
    /// </summary>
    public static void AppendEndAudit(string processName, int pid, VendorEndDecision decision)
    {
        if (decision == null) return;
        try
        {
            VendorInstanceRegistry.AppendAudit(
                processName,
                "end-without-confirmation\tPID=" + pid +
                "\texempt=" + (decision.Exempt ? "true" : "false") +
                "\tauditRequired=" + (decision.RequiresAudit ? "true" : "false") +
                "\t" + decision.Reason);
        }
        catch { /* 审计落盘失败不影响主流程（判定本身已如实反映在返回值与消息里） */ }
    }

    /// <summary>查某 PID 的**本方未证实**登记（无则 null）。**只读**。</summary>
    public static VendorLaunchRecord? FindUnprovenRecord(string processName, int pid)
    {
        if (pid <= 0) return null;
        IReadOnlyList<VendorLaunchRecord> records;
        try { records = VendorInstanceOwnershipClassifier.RecordsReader(processName) ?? Array.Empty<VendorLaunchRecord>(); }
        catch { return null; }
        foreach (VendorLaunchRecord record in records)
            if (record.Pid == pid && record.Unproven) return record;
        return null;
    }

    /// <summary>
    /// 只读扫描并按归属分类当前本厂商实例。
    /// <para>枚举失败一律 fail-closed：返回 <c>EnumerationFailed=true</c> + 一条合成 <c>Unknown</c> 项，
    /// **绝不抛异常掩盖**，也绝不当作「无实例」放行。</para>
    /// </summary>
    public static VendorInstanceScan ScanInstances(VendorProfile profile)
    {
        VendorProcessSnapshot[] snapshots;
        try
        {
            snapshots = InstanceEnumerator(profile.ProcessName) ?? Array.Empty<VendorProcessSnapshot>();
        }
        catch (Exception ex)
        {
            return new VendorInstanceScan(
                true,
                $"{ex.GetType().Name}: {ex.Message}",
                new[] { new VendorInstanceInfo(0, null, false, null, VendorInstanceOwnership.Unknown) });
        }

        IReadOnlyList<VendorLaunchRecord> records;
        try { records = VendorInstanceOwnershipClassifier.RecordsReader(profile.ProcessName) ?? Array.Empty<VendorLaunchRecord>(); }
        catch { records = Array.Empty<VendorLaunchRecord>(); }   // 登记读失败 → 不得判 Own（fail-closed）

        int current;
        try { current = CurrentProcessId(); } catch { current = -1; }

        var infos = snapshots
            .Select(s => new VendorInstanceInfo(
                s.Pid,
                s.StartTimeUtc,
                s.HasVisibleWindow,
                s.WindowTitle,
                VendorInstanceOwnershipClassifier.Classify(s, records, current, ProcessAlive)))
            .ToArray();
        return new VendorInstanceScan(false, null, infos);
    }

    /// <summary>
    /// 本厂商进程是否存在（**只读**，走既有 <see cref="ProcessNames"/> 缝；不做详情枚举）。
    /// </summary>
    public static bool AnyInstanceRunning(VendorProfile profile) =>
        ProcessNames().Any(n => n.Equals(profile.ProcessName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 启动前守卫：按归属分别处置（见类型注释）。无本厂商进程时立即放行。
    /// </summary>
    public static void EnsureNoForeignInstance(VendorProfile profile)
    {
        var deadline = DateTime.UtcNow + GuardWait;
        var cleared = new HashSet<int>();
        var clearedUnproven = new HashSet<int>();

        while (true)
        {
            // 存在性快路径（既有可注入点 ProcessNames 必须保留）：无本厂商进程名即放行，不做详情枚举。
            if (!AnyInstanceRunning(profile))
                return;

            VendorInstanceScan scan = ScanInstances(profile);
            if (!scan.HasAny) return;   // 详情枚举与存在性缝不一致（进程刚退出）→ 放行

            if (scan.Has(VendorInstanceOwnership.UserSession))
                throw new CadRuntimeException(UserSessionMessage(profile, scan));

            VendorInstanceInfo? own = scan.Instances.FirstOrDefault(i => i.Ownership == VendorInstanceOwnership.Own);
            if (own != null)
            {
                if (!KillOwnInstancesEnabled)
                    throw new CadRuntimeException(OwnNotAuthorizedMessage(profile, own));
                if (cleared.Contains(own.Pid))
                {
                    // N-k（2027-01-02）：清除已发出，进程可能仍在退出中（表项残留 ~0.5s 实测）——
                    // 有界沉降等待后再判；上界内仍见才如实报「未能停止」。
                    // 复审 Minor-1：沉降受总预算约束（超 GuardWait 不再沉降，直接如实报未停止）——
                    // 防枚举在「消失/重现」间抖动时反复沉降、循环次数无上界。
                    if (DateTime.UtcNow < deadline && WaitEnumerationGone(profile, own.Pid)) continue;   // 已消失 → 回主循环
                    throw new CadRuntimeException(OwnNotStoppedMessage(profile, own));
                }
                if (!TryClearOwnInstance(profile, own, out string? refusal, out bool killIssued))
                {
                    // 二次校验不符（窗口已出现 / 启动时间变了 / 归属变了）→ **不清除**，
                    // 回到主循环按最新归属处置（下一轮会如实报用户会话或继续轮询）。
                    if (DateTime.UtcNow >= deadline)
                        throw new CadRuntimeException(OwnNotStoppedMessage(profile, own) + $"（二次校验拒绝清除：{refusal}）");
                    Thread.Sleep(PollInterval);
                    continue;
                }
                cleared.Add(own.Pid);
                // 复审 Minor-2：只有真的发出 kill 才写审计（二次校验发现已自行退出 → now==null → 未 kill，不得记 cleared-*）。
                if (killIssued) AppendClearAudit(profile.ProcessName, "cleared-own", own.Pid, "own-residue");
                continue;   // 清除后复核：仍存在则由 cleared 集合拦成「未能停止」（含 N-k 沉降等待）
            }

            // T9 复审第二轮 N-3：**本方未证实**残留（上一轮退出归属守卫拒绝 Quit 时登记）。
            // 它按 Unknown 分类（绝不被既有 Own 门清除），故此前只能永久轮询超时；
            // 现提供一条**条件严格更严**的独立 opt-in 清除路径（精确点名 PID），使残留可恢复。
            VendorInstanceInfo? unproven = scan.Instances.FirstOrDefault(
                i => i.Ownership == VendorInstanceOwnership.Unknown && FindUnprovenRecord(profile.ProcessName, i.Pid) != null);
            if (unproven != null)
            {
                VendorLaunchRecord record = FindUnprovenRecord(profile.ProcessName, unproven.Pid)!;
                if (!UnprovenKillAuthorized(unproven.Pid))
                    throw new CadRuntimeException(UnprovenNotAuthorizedMessage(profile, unproven, record));
                if (clearedUnproven.Contains(unproven.Pid))
                {
                    // N-k：同一退出窗口沉降；复审 Minor-1：同上受 GuardWait 总预算约束。
                    if (DateTime.UtcNow < deadline && WaitEnumerationGone(profile, unproven.Pid)) continue;
                    throw new CadRuntimeException(UnprovenNotStoppedMessage(profile, unproven));
                }
                if (!TryClearUnprovenInstance(profile, unproven, record, out string? unprovenRefusal, out bool killIssued))
                {
                    if (DateTime.UtcNow >= deadline)
                        throw new CadRuntimeException(
                            UnprovenNotStoppedMessage(profile, unproven) + $"（二次校验拒绝清除：{unprovenRefusal}）");
                    Thread.Sleep(PollInterval);
                    continue;
                }
                clearedUnproven.Add(unproven.Pid);
                // N-l（2027-01-02）：该路径此前无审计行（④ 实测 auditFileExists=False）——仅在真的发出 kill 时补一条
                //（复审 Minor-2：二次校验发现已自行退出 ⇒ 未 kill，不得记 cleared-*）。
                if (killIssued) AppendClearAudit(profile.ProcessName, "cleared-unproven", unproven.Pid, "unproven-residue");
                continue;
            }

            // 只剩 Unknown（无窗口且未登记，可能是另一任务派发）→ 轮询等待至超时，如实报告。
            if (DateTime.UtcNow >= deadline)
                throw new CadRuntimeException(UnknownTimeoutMessage(profile, scan));
            Thread.Sleep(PollInterval);
        }
    }

    /// <summary>
    /// 清除本工具残留实例（**二次校验**：重新只读枚举，PID + 启动时间 + 无可见窗口 + 归属 Own
    /// 全部一致才动手）。返回 false 时 <paramref name="refusal"/> 写明拒绝原因。
    /// </summary>
    private static bool TryClearOwnInstance(VendorProfile profile, VendorInstanceInfo first, out string? refusal, out bool killIssued)
    {
        refusal = null;
        killIssued = false;
        VendorInstanceScan rescan = ScanInstances(profile);
        if (rescan.EnumerationFailed)
        {
            refusal = $"二次校验枚举失败（{rescan.Error}），fail-closed 不清除";
            return false;
        }

        VendorInstanceInfo? now = rescan.Instances.FirstOrDefault(i => i.Pid == first.Pid);
        if (now == null) return true;   // 已自行退出，无需清除
        if (now.Ownership != VendorInstanceOwnership.Own)
        {
            refusal = $"二次校验归属已变为 {now.Ownership}（不代为关闭/清除）";
            return false;
        }
        // T9 复审第四轮（归属分类缺口）：本方 ProcessLauncher 拉起的实例**必然带可见主窗口**，
        // 旧实现在此一律拒绝清除 → 自己拉起的实例永久不可清理。改用与 Classify **同一最窄例外**
        // （本进程自己的已证实启动登记 + 启动时间一致）；其余校验一条不动。
        if (now.HasVisibleWindow &&
            !HasOwnProvenLaunchRecord(profile.ProcessName, now.Pid, now.StartTimeUtc))
        {
            refusal = "二次校验发现可见窗口（可能是用户会话），不清除";
            return false;
        }
        if (!VendorInstanceOwnershipClassifier.StartTimeMatches(now.StartTimeUtc, first.StartTimeUtc))
        {
            refusal = "二次校验启动时间不符（PID 复用窗口），不清除";
            return false;
        }

        KillOwnInstance(now.Pid);
        killIssued = true;
        System.Threading.Interlocked.Increment(ref _clearedCount);   // N-7 只读观测
        return true;
    }

    /// <summary>
    /// T9 复审第二轮 N-3：清除**本方未证实**残留。条件**逐条严格多于**
    /// <see cref="TryClearOwnInstance"/>（不放宽任何既有 kill 安全校验，反而全部保留并再加码）：
    /// <list type="number">
    /// <item>重新只读枚举不得 fail-closed；</item>
    /// <item>该 PID 仍在；</item>
    /// <item>**无可见主窗口**（与 Own 路径同款）；</item>
    /// <item>归属必须仍是 <c>Unknown</c>——**绝不得**是 <c>UserSession</c>，也**不得**是 <c>Own</c>
    ///   （是 Own 就该走 Own 门，不在此处绕过）；</item>
    /// <item>启动时间与**未证实登记**一致（PID 复用窗口关闭）；</item>
    /// <item>登记仍是**未证实**记录，且登记进程是本进程或已不在（另一活着的任务登记的实例绝不清）；</item>
    /// <item>授权仍成立且**精确点名该 PID**（<see cref="KillUnprovenOptInVariable"/>）。</item>
    /// </list>
    /// </summary>
    private static bool TryClearUnprovenInstance(
        VendorProfile profile, VendorInstanceInfo first, VendorLaunchRecord record, out string? refusal, out bool killIssued)
    {
        refusal = null;
        killIssued = false;
        VendorInstanceScan rescan = ScanInstances(profile);
        if (rescan.EnumerationFailed)
        {
            refusal = $"二次校验枚举失败（{rescan.Error}），fail-closed 不清除";
            return false;
        }

        VendorInstanceInfo? now = rescan.Instances.FirstOrDefault(i => i.Pid == first.Pid);
        if (now == null) return true;   // 已自行退出，无需清除
        // T9 复审第四轮（归属分类缺口）：与 Own 路径**同一最窄例外**（本进程自己的已证实启动登记
        // + 启动时间一致）；其余校验一条不动。注意：本方已证实登记的实例会被 Classify 判成 Own，
        // 随后由下面的「归属必须仍是 Unknown」条件拒绝——本路径**不因此获得**任何清除能力。
        if (now.HasVisibleWindow &&
            !HasOwnProvenLaunchRecord(profile.ProcessName, now.Pid, now.StartTimeUtc))
        {
            refusal = "二次校验发现可见窗口（可能是用户会话），不清除";
            return false;
        }
        if (now.Ownership != VendorInstanceOwnership.Unknown)
        {
            refusal = $"二次校验归属为 {now.Ownership}（不是 Unknown：不得在此路径清除）";
            return false;
        }
        if (record.StartTimeUtc is null || !VendorInstanceOwnershipClassifier.StartTimeMatches(now.StartTimeUtc, record.StartTimeUtc))
        {
            refusal = "二次校验启动时间与未证实登记不符（PID 复用窗口），不清除";
            return false;
        }

        VendorLaunchRecord? fresh = FindUnprovenRecord(profile.ProcessName, now.Pid);
        if (fresh == null || !fresh.Unproven)
        {
            refusal = "二次校验时未证实登记已不存在（可能已被正常收尾注销），不清除";
            return false;
        }
        if (!VendorInstanceOwnershipClassifier.StartTimeMatches(fresh.StartTimeUtc, now.StartTimeUtc))
        {
            refusal = "二次校验未证实登记启动时间不符，不清除";
            return false;
        }

        int current;
        try { current = CurrentProcessId(); } catch { current = -1; }
        if (fresh.OwnerProcessId != current)
        {
            bool alive;
            try { alive = ProcessAlive(fresh.OwnerProcessId); }
            catch { alive = true; }   // 存活不可判定 → 保守当作仍在 → 不清除
            if (alive)
            {
                refusal = $"未证实登记的登记进程 PID={fresh.OwnerProcessId} 仍存活且非本进程（另一任务派发），不清除";
                return false;
            }
        }

        if (!UnprovenKillAuthorized(now.Pid))
        {
            refusal = $"未获针对 PID={now.Pid} 的精确授权（{KillUnprovenOptInVariable}），不清除";
            return false;
        }

        // T9 复审第三轮 Important-1：发出清除动作前**再查一次**登记表中是否存在
        // 「同一 PID + 同一启动时间、登记进程非本进程且仍存活」的记录——那是另一个活着的
        // CadAgent 任务已证实登记的实例，**绝不得**被本路径清除（上面的 `fresh` 只看了
        // 第一条未证实记录，条件⑥因此会被我们自己的未证实记录绕过）。
        if (HasForeignLiveOwnerRecord(profile.ProcessName, now.Pid, now.StartTimeUtc))
        {
            refusal = $"登记表中存在 PID={now.Pid}（同一启动时间）且登记进程非本进程并仍存活的记录（另一任务派发），不清除";
            return false;
        }

        KillOwnInstance(now.Pid);
        killIssued = true;
        System.Threading.Interlocked.Increment(ref _clearedCount);   // N-7 只读观测
        return true;
    }

    /// <summary>
    /// <b>N-k（2027-01-02）</b>：清除后**退出窗口**的有界沉降等待（只读）。
    /// <para>真机实测：进程终结后进程表项仍残留 ~0.5s（枚举仍可见），清除后立即重扫会误报
    /// 「已发出清除但进程仍在」。以 <see cref="ClearSettleWait"/> 为上界、<see cref="PollInterval"/>
    /// 为步进轮询枚举，直到该 PID 不再出现（返回 true）或到达上界（返回 false）。
    /// <c>EnumerationFailed</c>/异常一律按「仍见」fail-closed，直至上界。</para>
    /// <para>**只读**：仅调用只读扫描；不新增任何清除/杀死能力。</para>
    /// </summary>
    private static bool WaitEnumerationGone(VendorProfile profile, int pid)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            bool stillSeen;
            try
            {
                VendorInstanceScan scan = ScanInstances(profile);
                stillSeen = scan.EnumerationFailed || scan.Instances.Any(i => i.Pid == pid);
            }
            catch { stillSeen = true; }
            if (!stillSeen) return true;
            if (sw.Elapsed >= ClearSettleWait) return false;
            // 复审 Minor-3：步进不超过剩余预算（上界不越界）。
            TimeSpan remaining = ClearSettleWait - sw.Elapsed;
            Thread.Sleep(remaining < PollInterval ? remaining : PollInterval);
        }
    }

    /// <summary>清除动作的审计行（N-l，只追加、best-effort、绝不抛）。</summary>
    private static void AppendClearAudit(string processName, string kind, int pid, string what)
    {
        try { VendorInstanceRegistry.AppendAudit(processName, kind + "\tPID=" + pid + "\t" + what); }
        catch { /* 审计落盘失败不影响主流程 */ }
    }

    private static string Describe(VendorInstanceInfo info) =>
        $"PID={info.Pid}，启动时间={(info.StartTimeUtc is DateTime t ? t.ToString("yyyy-MM-dd HH:mm:ss") + "Z" : "不可读")}" +
        $"{(info.HasVisibleWindow ? $"，窗口标题=\"{info.WindowTitle}\"" : "，无可见窗口")}";

    /// <summary>
    /// <b>T10（停止可验证 + 可动作）</b>：某 PID 的登记用途（只读；读不到 → 「不可读」）。
    /// 未停止时必须报出**可动作 PID + StartTime + 用途**，使操作者能直接照着处理。
    /// </summary>
    public static string PurposeOf(string processName, int pid)
    {
        if (pid <= 0) return "不可读";
        IReadOnlyList<VendorLaunchRecord> records;
        try { records = VendorInstanceOwnershipClassifier.RecordsReader(processName) ?? Array.Empty<VendorLaunchRecord>(); }
        catch { return "不可读（登记读失败）"; }
        foreach (VendorLaunchRecord record in records)
            if (record.Pid == pid) return string.IsNullOrWhiteSpace(record.Purpose) ? "（空）" : record.Purpose;
        return "无登记";
    }

    /// <summary>
    /// <b>T10 修轮2 #4</b>：本厂商登记文件路径（**只读**；不读内容、不写、不触碰任何进程）。
    /// <para>用途：PID **不可判定**时的「未停止可动作报告」必须点名登记文件，供操作者人工核对
    /// 目标 PID 后再走精确点名授权（<see cref="KillUnprovenOptInVariable"/>）。</para>
    /// <para>之所以在 <c>VendorGuard</c> 上开一个**只读**公开入口：<c>VendorInstanceRegistry.FilePathFor</c>
    /// 是 internal，而 <c>CadAgent.Core.csproj</c> 有意**不把产品程序集**放进
    /// <c>InternalsVisibleTo</c>（T9 复审 M⑥），适配器无法直取；本方法只暴露路径字符串，
    /// 不引入任何清除/杀死能力，方向只收紧。</para>
    /// </summary>
    public static string RegistryFilePathFor(string processName) => VendorInstanceRegistry.FilePathFor(processName);

    private static string UserSessionMessage(VendorProfile profile, VendorInstanceScan scan)
    {
        var sessions = scan.Instances.Where(i => i.Ownership == VendorInstanceOwnership.UserSession);
        return $"检测到用户 {profile.Vendor} 会话在场（{string.Join("；", sessions.Select(Describe))}）：" +
               $"本工具**不代为关闭**用户会话，也不静默跳过。请先自行关闭该会话（或改在无界面实例上运行）后重试。";
    }

    private static string OwnNotAuthorizedMessage(VendorProfile profile, VendorInstanceInfo own) =>
        $"检测到本工具残留 {profile.Vendor} 实例（{Describe(own)}）：清除需**显式授权**" +
        $"（设 {KillOptInVariable}=1）；未授权不代为清除，也不静默跳过。";

    private static string OwnNotStoppedMessage(VendorProfile profile, VendorInstanceInfo own) =>
        $"本工具残留 {profile.Vendor} 实例未能停止（{Describe(own)}，登记用途=\"{PurposeOf(profile.ProcessName, own.Pid)}\"）：" +
        "已发出清除但进程仍在，**启动登记已保留**（下次仍按本工具残留处置）；" +
        "不得当作干净窗口继续；请人工确认后重试。";

    private static string UnknownTimeoutMessage(VendorProfile profile, VendorInstanceScan scan)
    {
        var unknown = scan.Instances.Where(i => i.Ownership == VendorInstanceOwnership.Unknown);
        return $"轮询等待超时（{GuardWait}）：仍有未登记且无可见窗口的 {profile.Vendor} 实例" +
               $"（{string.Join("；", unknown.Select(Describe))}），可能是另一任务派发；" +
               "不静默跳过——请待其结束后重试。";
    }

    private static string UnprovenNotAuthorizedMessage(VendorProfile profile, VendorInstanceInfo info, VendorLaunchRecord record) =>
        $"检测到**本方未证实**残留 {profile.Vendor} 实例（{Describe(info)}；登记用途=\"{record.Purpose}\"，" +
        $"登记于 {(record.RecordedAtUtc is DateTime t ? t.ToString("yyyy-MM-dd HH:mm:ss") + "Z" : "未知")}）：" +
        $"清除需**精确点名授权**（设 {KillUnprovenOptInVariable}={info.Pid}；仅设 1 无效）；" +
        $"**点名与实际目标 PID 不一致 → 不动作并报错（绝不「就近取一个」）**；" +
        "未授权不代为清除，也不静默跳过。";

    private static string UnprovenNotStoppedMessage(VendorProfile profile, VendorInstanceInfo info) =>
        $"**本方未证实**残留 {profile.Vendor} 实例未能停止（{Describe(info)}，" +
        $"登记用途=\"{PurposeOf(profile.ProcessName, info.Pid)}\"）：已发出清除但进程仍在，" +
        "**登记已保留**；不得当作干净窗口继续；请人工确认后重试。";

    /// <summary>
    /// 等待本厂商进程全部退出。**返回 bool**：true＝已全部退出；false＝超时仍有进程。
    /// 旧实现超时静默 return（调用方据此误判「已停止」），本方法不再静默。
    /// <para>**T9 复审 M④**：本方法按「任意本厂商进程名」判定，**不能**用来判定「本方实例是否停止」
    /// ——他方 acad 进程在场时会把外人 PID 误报成「本方实例未能停止」。判定本方收尾必须用
    /// <see cref="WaitForPidsExit"/>（按本方 PID）。</para>
    /// </summary>
    public static bool WaitForProcessExit(VendorProfile profile, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            if (!ProcessNames().Any(n => n.Equals(profile.ProcessName, StringComparison.OrdinalIgnoreCase)))
                return true;
            if (sw.Elapsed >= timeout) return false;
            Thread.Sleep(250);
        }
    }

    /// <summary>
    /// 等待**指定 PID**（本方实例）全部退出。**返回 bool**：true＝全部已退出；false＝超时仍有存活。
    /// <para>T9 复审 M④：按本方 PID 判定，彻底消除「他方 acad 进程被误报成本方实例未能停止」的归属误报。
    /// 存活判定走 <see cref="ProcessAlive"/> 缝；**判定抛异常一律保守当作「仍在」**（fail-closed：
    /// 不可判定绝不声称已停止）。空集合立即返回 true（调用方须自行保证「无本方实例」这一前提）。</para>
    /// </summary>
    public static bool WaitForPidsExit(IReadOnlyCollection<int> pids, TimeSpan timeout)
    {
        if (pids == null || pids.Count == 0) return true;
        var sw = Stopwatch.StartNew();
        while (true)
        {
            bool anyAlive = false;
            foreach (int pid in pids)
            {
                if (pid <= 0) continue;
                bool alive;
                try { alive = ProcessAlive(pid); }
                catch { alive = true; }   // 存活不可判定 → 保守当作仍在（绝不声称已停止）
                if (alive) { anyAlive = true; break; }
            }
            if (!anyAlive) return true;
            if (sw.Elapsed >= timeout) return false;
            Thread.Sleep(250);
        }
    }

    private static VendorProcessSnapshot[] DefaultInstanceEnumerator(string processName)
    {
        Process[] processes = Process.GetProcessesByName(processName);
        var list = new List<VendorProcessSnapshot>(processes.Length);
        try
        {
            foreach (Process p in processes)
            {
                int pid = 0;
                DateTime? start = null;
                bool visible = false;
                string? title = null;
                try { pid = p.Id; } catch { /* 进程已退出 → PID 不可读（0） */ }
                try { start = p.StartTime.ToUniversalTime(); } catch { /* 权限/已退出 → 不可读 */ }
                try { visible = p.MainWindowHandle != IntPtr.Zero; } catch { /* 不可判定 → 保守当作无窗口 */ }
                try { title = p.MainWindowTitle; } catch { /* 不可读 */ }
                list.Add(new VendorProcessSnapshot(pid, start, visible, string.IsNullOrEmpty(title) ? null : title));
            }
        }
        finally
        {
            foreach (Process p in processes)
            {
                try { p.Dispose(); } catch { /* best-effort */ }
            }
        }
        return list.ToArray();
    }

    private static bool DefaultProcessAlive(int pid)
    {
        try
        {
            using Process p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch
        {
            return false;   // 查不到 = 已不在
        }
    }

    private static void DefaultKillOwnInstance(int pid)
    {
        using Process p = Process.GetProcessById(pid);
        p.Kill();
    }
}
