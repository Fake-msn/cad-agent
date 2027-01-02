using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace CadAgent.Core.Cad;

/// <summary>
/// 实例归属分类（T9，2027-01-01 用户裁定）。
/// <list type="bullet">
/// <item><c>Own</c>——命中本工具启动登记（登记进程＝本进程，或登记进程已不在）；</item>
/// <item><c>UserSession</c>——有可见主窗口（用户在用）；</item>
/// <item><c>Unknown</c>——无可见窗口且未登记（可能是另一任务派发 / 不可判定）。</item>
/// </list>
/// 判定优先级固定为 <c>UserSession → Own → Unknown</c>（T9 复审 M③ 收紧）：
/// **有可见主窗口即用户会话，绝不得被判 <c>Own</c>**（<c>Own</c> 是唯一可被清除的类别，
/// 把可见会话判成 <c>Own</c> 等于给「误杀用户会话」开了一道口子——分类本身必须安全，
/// 不能只靠清除前的二次校验兜底）；无可见窗口且登记命中才判 <c>Own</c>；
/// 其余一律 <c>Unknown</c>（**fail-closed**：不可判定绝不判成可清除）。
/// </summary>
public enum VendorInstanceOwnership
{
    Own,
    UserSession,
    Unknown,
}

/// <summary>只读进程快照（PID / 启动时间 / 是否有可见主窗口 / 窗口标题）。</summary>
public sealed record VendorProcessSnapshot(int Pid, DateTime? StartTimeUtc, bool HasVisibleWindow, string? WindowTitle);

/// <summary>带归属结论的只读实例事实。</summary>
public sealed record VendorInstanceInfo(
    int Pid,
    DateTime? StartTimeUtc,
    bool HasVisibleWindow,
    string? WindowTitle,
    VendorInstanceOwnership Ownership);

/// <summary>
/// 一次只读实例扫描的结论。<see cref="EnumerationFailed"/>=true 时 <see cref="Instances"/>
/// 含**一条合成的 <c>Unknown</c> 项**（fail-closed：无法证明干净即不得当"无实例"放行，
/// 也不得抛异常掩盖）。
/// </summary>
public sealed record VendorInstanceScan(bool EnumerationFailed, string? Error, IReadOnlyList<VendorInstanceInfo> Instances)
{
    public static VendorInstanceScan Empty { get; } = new(false, null, Array.Empty<VendorInstanceInfo>());

    public bool HasAny => Instances.Count > 0;

    public bool Has(VendorInstanceOwnership ownership) => Instances.Any(i => i.Ownership == ownership);
}

/// <summary>
/// 本工具启动登记项：<c>{Pid, StartTime, 用途, 记录时间}</c> + 登记进程 PID
/// （后者用于区分「本工具残留」与「另一任务派发」——登记进程仍活着且不是本进程时，
/// 该实例属于正在跑的另一个任务，**不得**判为本工具残留）。
/// <para><b>T9 复审第二轮 N-3</b>：<see cref="Unproven"/>=true 表示「本方**未证实**残留」——
/// 退出归属守卫拒绝 Quit 时，把窗口内出现的候选实例登记下来，使残留**可恢复**（不再永久卡在
/// <c>Unknown</c>）。<b>未证实记录绝不参与 <c>Own</c> 分类</b>（见
/// <see cref="VendorInstanceOwnershipClassifier.Classify"/>），因此**不会**经既有
/// <c>CADAGENT_ALLOW_KILL_OWN_INSTANCE</c> 门被清除；它只走一条**条件严格更严**的独立
/// opt-in 清除路径（见 <see cref="VendorGuard"/>）。</para>
/// </summary>
public sealed record VendorLaunchRecord(
    int Pid,
    DateTime? StartTimeUtc,
    string Purpose,
    DateTime RecordedAtUtc,
    int OwnerProcessId)
{
    /// <summary>本方**未证实**残留标记（默认 false＝已证实的本工具启动登记）。</summary>
    public bool Unproven { get; init; }

    /// <summary>
    /// <b>T9 复审第四轮（归属分类缺口）</b>：该记录是否由本方 <c>ProcessLauncher</c>
    /// （<c>acad.exe /p …</c>，<c>UseShellExecute=true</c>、无 <c>WindowStyle=Hidden</c> →
    /// **必然带可见主窗口**）在**启动时**写下。
    /// <para>这是「可见主窗口 ⇒ 用户会话」规则的**唯一**豁免凭据：只有这类记录（且
    /// <c>OwnerProcessId == 本进程</c>、非 <c>Unproven</c>、启动时间一致）才允许把带可见窗口的实例
    /// 判成 <c>Own</c>。**COM 激活路径写下的登记一律不带此标记**——COM 激活得到的是无窗口实例，
    /// 一旦出现可见窗口就说明用户接管了它，必须仍判 <c>UserSession</c>。</para>
    /// <para>默认 <c>false</c>（旧 JSON 缺该字段时反序列化取默认，既有语义完全不变）。</para>
    /// </summary>
    public bool LaunchedByProcess { get; init; }

    /// <summary>
    /// <b>T9 收口轮（第五轮）Important-1</b>：写下这条记录的**进程自身的启动时间（UTC）**。
    /// <para>它回答的问题是「这条记录是否由**本次进程生命周期**写下」——只比
    /// <see cref="OwnerProcessId"/> 的 PID 号是**不够**的：上一 CadAgent 进程崩溃未
    /// <c>Unregister</c> → 新进程复用到同一 PID → 陈旧的 <c>LaunchedByProcess=true</c> 记录
    /// 会被误当成「本进程自己写的」，其残留实例（已被用户接管出窗口）即可被判 <c>Own</c>，
    /// 在 <c>CADAGENT_ALLOW_KILL_OWN_INSTANCE=1</c> 下可被清除。</para>
    /// <para><b>fail-closed</b>：旧登记（缺该字段）反序列化得 <c>null</c> → **一律不得判
    /// <c>Own</c>**（方向只收紧）；写侧缝读不到本进程启动时间时同样写 <c>null</c>。</para>
    /// </summary>
    public DateTime? OwnerStartTimeUtc { get; init; }
}

/// <summary>
/// 启动登记（工具自己启动实例时记录；正常收尾后移除）。
/// <para/>
/// 存放位置：默认 <c>%LOCALAPPDATA%\CadAgent\instances\&lt;进程名&gt;.json</c>——
/// **在仓库之外**，结构上不可能入库（且 <c>outputs/</c> 亦已 gitignore）。
/// 读写一律 best-effort：登记读失败 → 空表（**fail-closed**：不得判 Own，即绝不会被清除）；
/// 登记写失败 → 静默降级为"未登记"（后续按 Unknown 轮询等待，安全侧失败）。
/// </para>
/// </summary>
public static class VendorInstanceRegistry
{
    /// <summary>登记目录缝（测试注入临时目录，绝不写用户真实目录）。</summary>
    internal static Func<string> PathProvider = DefaultDirectory;

    private static string DefaultDirectory()
    {
        string root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(root)) root = Path.GetTempPath();
        return Path.Combine(root, "CadAgent", "instances");
    }

    /// <summary>某进程名的登记文件路径（internal：测试据此落损坏夹具）。</summary>
    internal static string FilePathFor(string processName)
    {
        var sb = new StringBuilder();
        foreach (char c in processName ?? "unknown")
            sb.Append(char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_' ? c : '_');
        return Path.Combine(PathProvider(), sb.ToString() + ".json");
    }

    // T9 复审第二轮 N-3：DTO 末尾追加 Unproven；第四轮再追加 LaunchedByProcess
    // （旧 JSON 缺这两个字段时反序列化取默认 false，已证实登记的语义完全不变）。
    // 第五轮再追加 OwnerStartTimeUtc（旧 JSON 缺该字段时反序列化取默认 null → fail-closed，不得判 Own）。
    private sealed record Dto(int Pid, DateTime? StartTimeUtc, string? Purpose, DateTime RecordedAtUtc, int OwnerProcessId, bool Unproven, bool LaunchedByProcess, DateTime? OwnerStartTimeUtc);

    /// <summary>读登记（绝不抛；文件缺失/损坏/不可读一律返回空表）。</summary>
    public static IReadOnlyList<VendorLaunchRecord> Read(string processName)
    {
        try
        {
            string path = FilePathFor(processName);
            if (!File.Exists(path)) return Array.Empty<VendorLaunchRecord>();
            var dtos = JsonSerializer.Deserialize<List<Dto>>(File.ReadAllText(path));
            if (dtos == null) return Array.Empty<VendorLaunchRecord>();
            return dtos
                .Select(d => new VendorLaunchRecord(d.Pid, d.StartTimeUtc, d.Purpose ?? string.Empty, d.RecordedAtUtc, d.OwnerProcessId)
                {
                    Unproven = d.Unproven,
                    LaunchedByProcess = d.LaunchedByProcess,
                    OwnerStartTimeUtc = d.OwnerStartTimeUtc,
                })
                .ToArray();
        }
        catch
        {
            // 读失败不得判 Own（fail-closed）：返回空表 → 该实例按 UserSession/Unknown 处置，绝不会被清除。
            return Array.Empty<VendorLaunchRecord>();
        }
    }

    /// <summary>
    /// 登记本工具启动的实例（同 PID 覆盖旧记录）。写失败不抛（降级为未登记）。
    /// <para><b>T9 复审第四轮 New-1</b>：旧实现是无条件 <c>RemoveAll(r =&gt; r.Pid == pid)</c>，
    /// 会把「另一个**仍存活的** CadAgent 任务刚写下的已证实记录」一并删掉——对方随即失去
    /// <c>Own</c> 分类、无法再经授权清除自己的残留。该窗口不是理论 TOCTOU：
    /// <c>EnsureNoForeignInstance</c> 在启动**之前**跑（此时无进程，立即放行），窗口 =
    /// 启动到登记之间的整个附着 + Gate1（数十秒至 180s）。且 TArch 路径以
    /// <c>provenByAttach:true</c> 调用 <c>RegisterOwnInstance</c>，**跳过</c>了
    /// <c>TryProveOwnActivation</c>（其中的 <c>HasForeignLiveOwnerRecord</c> 才是唯一护栏），
    /// 直达本方法。现与 <see cref="RegisterUnproven"/> 同款：<b>绝不移除他方存活记录</b>。</para>
    /// </summary>
    public static void Register(string processName, int pid, DateTime? startTimeUtc, string purpose, bool launchedByProcess = false)
    {
        try
        {
            var list = new List<VendorLaunchRecord>(Read(processName));
            // New-1：同 PID 但登记进程**非本进程且仍存活**的记录绝不得移除（另一活着的任务）。
            list.RemoveAll(r => r.Pid == pid && !IsForeignLiveOwnerRecord(r));
            list.Add(new VendorLaunchRecord(pid, startTimeUtc, purpose ?? string.Empty, DateTime.UtcNow, Environment.ProcessId)
            {
                LaunchedByProcess = launchedByProcess,
                OwnerStartTimeUtc = ReadWriterProcessStartUtc(),
            });
            Write(processName, list);
        }
        catch
        {
            // 登记失败 → 该实例后续按 Unknown 处置（轮询等待），安全侧失败。
        }
    }

    /// <summary>
    /// T9 复审第二轮 N-3：登记一条**本方未证实**残留（退出归属守卫拒绝 Quit 时调用）。
    /// <para>该记录**不参与** <c>Own</c> 分类（<see cref="VendorInstanceOwnershipClassifier.Classify"/>
    /// 显式跳过 <c>Unproven</c>），因此绝不会被既有 <c>CADAGENT_ALLOW_KILL_OWN_INSTANCE</c> 门清除；
    /// 它只使残留**可被识别/可恢复**（走条件严格更严的独立 opt-in 路径）。
    /// 写失败不抛（降级为不可恢复——如实反映，不伪造）。</para>
    /// </summary>
    public static void RegisterUnproven(string processName, int pid, DateTime? startTimeUtc, string purpose)
    {
        if (pid <= 0) return;
        try
        {
            var list = new List<VendorLaunchRecord>(Read(processName));
            // T9 复审第三轮 Important-1：**绝不得**移除「登记进程非本进程且仍存活」的记录
            // ——那可能是另一个活着的 CadAgent 任务刚写下的**已证实**记录。旧实现
            // `RemoveAll(r => r.Pid == pid)` 会把它一并删掉：① 另一任务失去 Own 分类，
            // 无法再经授权清除自己的残留；② 其后设 CADAGENT_ALLOW_KILL_UNPROVEN_INSTANCE=<pid>
            // 时条件⑥被我们自己的覆写绕过，**可能杀掉另一存活任务的实例**。
            list.RemoveAll(r => r.Pid == pid && !IsForeignLiveOwnerRecord(r));
            list.Add(new VendorLaunchRecord(pid, startTimeUtc, purpose ?? string.Empty, DateTime.UtcNow, Environment.ProcessId)
            {
                Unproven = true,
                OwnerStartTimeUtc = ReadWriterProcessStartUtc(),
            });
            Write(processName, list);
        }
        catch
        {
            // 写失败 → 残留不可自动恢复（安全侧失败；调用方另有只读披露与审计）。
        }
    }

    /// <summary>
    /// <b>T9 收口轮（第五轮）Important-1</b>：读「写下本记录的进程自身的启动时间（UTC）」。
    /// <para>缝抛异常 / 读不到 → <c>null</c>；写下的记录因此**永不可能**被判 <c>Own</c>
    /// （<see cref="VendorInstanceOwnershipClassifier.WrittenByCurrentProcessLifetime"/> 对 <c>null</c> 恒 false）
    /// ——**fail-closed**，方向只收紧。</para>
    /// </summary>
    private static DateTime? ReadWriterProcessStartUtc()
    {
        try { return VendorInstanceOwnershipClassifier.CurrentProcessStartUtc(); }
        catch { return null; }
    }

    /// <summary>
    /// 该记录是否由「**另一个仍存活的** CadAgent 任务」登记（<c>OwnerProcessId</c> 非本进程且仍存活）。
    /// <para>存活判定复用 <see cref="VendorGuard.ProcessAlive"/> 缝（单测注入一处即全覆盖）；
    /// **fail-closed**：判定抛异常一律保守当作「仍在跑」→ 记录受保护、不得被移除。</para>
    /// <para><b>T9 复审第四轮 Minor-5</b>：本进程判定原先用 <see cref="Environment.ProcessId"/>，
    /// 而 <see cref="VendorGuard"/> 各处（<c>HasForeignLiveOwnerRecord</c> / <c>ScanInstances</c> /
    /// <c>TryClearUnprovenInstance</c>）用 <see cref="VendorGuard.CurrentProcessId"/> 缝——
    /// 生产两者相等，**测试里分裂**（单测把缝注入成 42 时，本进程自己刚写的记录会被误判成他方）。
    /// 现统一走缝；缝抛异常时 fail-closed 退化为 <see cref="Environment.ProcessId"/>。</para>
    /// </summary>
    private static bool IsForeignLiveOwnerRecord(VendorLaunchRecord record)
    {
        int current;
        try { current = VendorGuard.CurrentProcessId(); }
        catch { current = Environment.ProcessId; }
        if (record.OwnerProcessId == current) return false;
        try { return VendorGuard.ProcessAlive(record.OwnerProcessId); }
        catch { return true; }   // 存活不可判定 → 保守当作仍在跑 → 不得移除
    }

    /// <summary>移除登记（正常收尾）。返回是否确有记录被移除。</summary>
    public static bool Unregister(string processName, int pid)
    {
        try
        {
            var list = new List<VendorLaunchRecord>(Read(processName));
            int removed = list.RemoveAll(r => r.Pid == pid);
            if (removed == 0) return false;
            Write(processName, list);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// T9 复审第二轮 N-3：归属决策审计落盘（**只追加、best-effort、绝不抛**）。
    /// 落点与登记文件同目录（<c>%LOCALAPPDATA%\CadAgent\instances\&lt;进程名&gt;-audit.log</c>，
    /// **在仓库之外**）。用于在拒绝 Quit / 拒绝登记时留下可核查的操作者指引与实例事实。
    /// </summary>
    public static void AppendAudit(string processName, string line)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(line)) return;
            string path = FilePathFor(processName) + "-audit.log";
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.AppendAllText(path,
                DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ") + "\t" +
                Environment.ProcessId.ToString() + "\t" +
                line.Replace("\r", " ").Replace("\n", " ") + Environment.NewLine);
        }
        catch
        {
            // 审计落盘失败不得影响主流程（拒绝/登记决策本身仍如实反映在返回值与消息里）。
        }
    }

    private static void Write(string processName, IReadOnlyList<VendorLaunchRecord> records)
    {
        string path = FilePathFor(processName);
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var dtos = records
            .Select(r => new Dto(r.Pid, r.StartTimeUtc, r.Purpose, r.RecordedAtUtc, r.OwnerProcessId, r.Unproven, r.LaunchedByProcess, r.OwnerStartTimeUtc))
            .ToList();
        File.WriteAllText(path, JsonSerializer.Serialize(dtos));
    }
}

/// <summary>
/// 归属分类（纯函数；枚举/存活/登记全部经缝注入，单元测试不触碰真实进程表）。
/// </summary>
public static class VendorInstanceOwnershipClassifier
{
    /// <summary>登记读取缝（默认走 <see cref="VendorInstanceRegistry.Read"/>）。</summary>
    internal static Func<string, IReadOnlyList<VendorLaunchRecord>> RecordsReader = VendorInstanceRegistry.Read;

    /// <summary>
    /// <b>T9 收口轮（第五轮）Important-1</b>：**本进程自身的启动时间（UTC）**读取缝
    /// （默认 <c>Process.GetCurrentProcess().StartTime.ToUniversalTime()</c>；取不到返回 <c>null</c>）。
    /// <para>只读本进程自身——**不枚举进程表、不启动 / 附着 / 关闭 / 杀死任何进程**。</para>
    /// <para>用途：证明「这条登记确实由**本次进程生命周期**写下」（只比 PID 号不足以排除 PID 复用）。
    /// 缝抛异常 / 返回 <c>null</c> → fail-closed，不得判 <c>Own</c>。</para>
    /// </summary>
    internal static Func<DateTime?> CurrentProcessStartUtc = DefaultCurrentProcessStartUtc;

    private static DateTime? DefaultCurrentProcessStartUtc()
    {
        try
        {
            using Process self = Process.GetCurrentProcess();
            return self.StartTime.ToUniversalTime();
        }
        catch
        {
            return null;   // 读不到本进程启动时间 → fail-closed（不得判 Own）
        }
    }

    /// <summary>
    /// <b>T9 收口轮（第五轮）Important-1</b>：该记录是否由**本次进程生命周期**写下。
    /// <para>判据：<c>OwnerStartTimeUtc != null</c> 且与 <see cref="CurrentProcessStartUtc"/>（±1s）一致。
    /// 旧登记缺该字段（<c>null</c>）→ 恒 false（fail-closed）；缝抛异常 → false。</para>
    /// <para><b>方向只收紧</b>：本方法只会让原本判 <c>Own</c> 的记录退化为不判 <c>Own</c>，
    /// 绝不新增任何 <c>Own</c>。</para>
    /// </summary>
    internal static bool WrittenByCurrentProcessLifetime(VendorLaunchRecord record)
    {
        if (record.OwnerStartTimeUtc is null) return false;
        DateTime? current;
        try { current = CurrentProcessStartUtc(); }
        catch { return false; }   // 缝抛异常 → 不可判定 → fail-closed
        return StartTimeMatches(record.OwnerStartTimeUtc, current);
    }

    /// <summary>启动时间一致性（±1s 容差；任一侧不可读即**不**一致 → 不得判 Own）。</summary>
    internal static bool StartTimeMatches(DateTime? a, DateTime? b)
    {
        if (a is null || b is null) return false;
        return (a.Value.ToUniversalTime() - b.Value.ToUniversalTime()).Duration() <= TimeSpan.FromSeconds(1);
    }

    /// <summary>
    /// <b>T9 复审第四轮（归属分类缺口）</b>：**本进程自己**经 <c>ProcessLauncher</c>（/p）写下、
    /// 且**已证实**的启动记录是否存在
    /// （<c>Pid</c> 相同 + <b>非</b> <c>Unproven</c> + <c>LaunchedByProcess</c>
    /// + <c>OwnerProcessId == currentProcessId</c> + 启动时间一致）。
    /// <para>这是「可见主窗口 ⇒ 用户会话」规则的**唯一**最窄例外：只有**本进程自己**用
    /// <c>ProcessLauncher</c> 拉起并在**启动时**即登记的实例（<c>UseShellExecute=true</c>、
    /// 无 <c>WindowStyle=Hidden</c> → 必然带可见主窗口）才允许判 <c>Own</c>。</para>
    /// <para><b>绝不放宽</b>：① <c>Unproven</c> 记录不参与；② **非 ProcessLauncher 登记**
    /// （COM 激活路径）不参与——COM 激活得到无窗口实例，出现可见窗口即用户接管；
    /// ③ **登记进程已死**的记录<b>绝不得</b>覆盖可见窗口规则（无法区分 PID 复用后的真用户会话）；
    /// ④ 启动时间必须 ±1s 一致（PID 复用窗口关闭）；⑤ 他方存活任务的记录不参与；
    /// ⑥ <b>第五轮收紧</b>：记录必须由**本次进程生命周期**写下
    /// （<c>OwnerStartTimeUtc != null</c> 且与 <see cref="CurrentProcessStartUtc"/> ±1s 一致）——
    /// 只比 PID 号无法排除「上一进程崩溃未 Unregister + 新进程复用同一 PID」的陈旧记录。</para>
    /// </summary>
    internal static bool HasOwnProvenLaunchRecord(
        int pid,
        DateTime? startTimeUtc,
        IReadOnlyList<VendorLaunchRecord>? records,
        int currentProcessId)
    {
        if (records == null) return false;
        foreach (VendorLaunchRecord record in records)
        {
            if (record.Pid != pid) continue;
            if (record.Unproven) continue;
            if (!record.LaunchedByProcess) continue;   // 仅本方 ProcessLauncher（/p）启动时写下的记录
            if (record.OwnerProcessId != currentProcessId) continue;   // 仅本进程自己写的
            if (!StartTimeMatches(record.StartTimeUtc, startTimeUtc)) continue;
            // 第五轮 Important-1：还必须证明「这条记录出自本次进程生命周期」（PID 复用窗口）。
            if (!WrittenByCurrentProcessLifetime(record)) continue;
            return true;
        }
        return false;
    }

    /// <summary>
    /// 分类一个只读快照。判定优先级 <c>UserSession → Own → Unknown</c>（M③ 收紧）：
    /// 有可见主窗口即 <c>UserSession</c>（**绝不得**判 <c>Own</c>——<c>Own</c> 是唯一可被清除的类别）。
    /// <para><b>T9 复审第四轮（归属分类缺口）</b>：本方 <c>ProcessLauncher</c> 走
    /// <c>UseShellExecute=true</c>、无 <c>WindowStyle=Hidden</c> → **必然带可见主窗口**
    /// （事故实例已证）。旧实现把这类本方实例一律判 <c>UserSession</c>，导致
    /// 「自己拉起的实例永久不可清理，且与真用户会话不可区分」。现只加**一条最窄例外**：
    /// 见 <see cref="HasOwnProvenLaunchRecord"/>。</para>
    /// </summary>
    public static VendorInstanceOwnership Classify(
        VendorProcessSnapshot snapshot,
        IReadOnlyList<VendorLaunchRecord>? records,
        int currentProcessId,
        Func<int, bool> ownerProcessAlive)
    {
        // M③：分类本身必须安全——可见主窗口 = 用户会话，先于任何登记命中判定。
        // （旧实现 Own 优先：已登记实例一旦变成可见用户会话仍判 Own，只靠清除前二次校验兜底。）
        // 第四轮最窄例外：**本进程自己**的已证实启动登记 + 启动时间一致 → 才允许判 Own。
        if (snapshot.HasVisibleWindow)
            return HasOwnProvenLaunchRecord(snapshot.Pid, snapshot.StartTimeUtc, records, currentProcessId)
                ? VendorInstanceOwnership.Own
                : VendorInstanceOwnership.UserSession;

        if (records != null)
        {
            foreach (VendorLaunchRecord record in records)
            {
                if (record.Pid != snapshot.Pid) continue;
                // T9 复审第二轮 N-3：**本方未证实**登记绝不参与 Own 分类——它只让残留可识别/可恢复，
                // 清除必须走条件严格更严的独立 opt-in 路径（见 VendorGuard），不得经既有 Own 门。
                if (record.Unproven) continue;
                if (!StartTimeMatches(record.StartTimeUtc, snapshot.StartTimeUtc)) continue;
                if (record.OwnerProcessId == currentProcessId)
                {
                    // 第五轮 Important-1：PID 号命中**还不够**——必须同时证明「这条记录由本次进程
                    // 生命周期写下」（OwnerStartTimeUtc 与本进程启动时间 ±1s 一致）。
                    // 旧记录缺该字段（null）/ PID 复用后的陈旧记录 → **不得判 Own**（fail-closed，
                    // 方向只收紧）：本记录到此为止，绝不退到下面「登记进程已死 → Own」的残留清理路径
                    // （该路径本轮不动，但本进程号命中的陈旧记录不得经它复活）。
                    if (WrittenByCurrentProcessLifetime(record)) return VendorInstanceOwnership.Own;
                    break;
                }
                bool alive;
                try { alive = ownerProcessAlive(record.OwnerProcessId); }
                catch { alive = true; }   // 存活不可判定 → 保守当作"仍在跑"（不判 Own，绝不误清）
                if (!alive) return VendorInstanceOwnership.Own;
                break;   // 登记进程仍活着且非本进程 → 属另一任务派发，不判 Own
            }
        }
        return VendorInstanceOwnership.Unknown;
    }
}
