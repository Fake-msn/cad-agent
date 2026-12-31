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

    /// <summary>清除本工具残留实例的显式授权环境变量（默认关闭）。</summary>
    public const string KillOptInVariable = "CADAGENT_ALLOW_KILL_OWN_INSTANCE";

    /// <summary>
    /// 清除授权（**默认 false**）：仅当显式设 <see cref="KillOptInVariable"/>=1 时为真。
    /// 缝：单测可覆盖（须自行还原）。
    /// </summary>
    internal static bool KillOwnInstancesEnabled = DefaultKillOptIn();

    private static bool DefaultKillOptIn() =>
        string.Equals(Environment.GetEnvironmentVariable(KillOptInVariable)?.Trim(), "1", StringComparison.Ordinal);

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
                    throw new CadRuntimeException(OwnNotStoppedMessage(profile, own));
                if (!TryClearOwnInstance(profile, own, out string? refusal))
                {
                    // 二次校验不符（窗口已出现 / 启动时间变了 / 归属变了）→ **不清除**，
                    // 回到主循环按最新归属处置（下一轮会如实报用户会话或继续轮询）。
                    if (DateTime.UtcNow >= deadline)
                        throw new CadRuntimeException(OwnNotStoppedMessage(profile, own) + $"（二次校验拒绝清除：{refusal}）");
                    Thread.Sleep(PollInterval);
                    continue;
                }
                cleared.Add(own.Pid);
                continue;   // 清除后复核：仍存在则由 cleared 集合拦成「未能停止」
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
    private static bool TryClearOwnInstance(VendorProfile profile, VendorInstanceInfo first, out string? refusal)
    {
        refusal = null;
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
        if (now.HasVisibleWindow)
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
        return true;
    }

    private static string Describe(VendorInstanceInfo info) =>
        $"PID={info.Pid}，启动时间={(info.StartTimeUtc is DateTime t ? t.ToString("yyyy-MM-dd HH:mm:ss") + "Z" : "不可读")}" +
        $"{(info.HasVisibleWindow ? $"，窗口标题=\"{info.WindowTitle}\"" : "，无可见窗口")}";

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
        $"本工具残留 {profile.Vendor} 实例未能停止（{Describe(own)}）：已发出清除但进程仍在，" +
        "不得当作干净窗口继续；请人工确认后重试。";

    private static string UnknownTimeoutMessage(VendorProfile profile, VendorInstanceScan scan)
    {
        var unknown = scan.Instances.Where(i => i.Ownership == VendorInstanceOwnership.Unknown);
        return $"轮询等待超时（{GuardWait}）：仍有未登记且无可见窗口的 {profile.Vendor} 实例" +
               $"（{string.Join("；", unknown.Select(Describe))}），可能是另一任务派发；" +
               "不静默跳过——请待其结束后重试。";
    }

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
