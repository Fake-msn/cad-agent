using System.Text;

namespace CadAgent.Core.Cad;

/// <summary>单个厂商进程名的只读进程数事实（附 PID 列表）。</summary>
public sealed record VendorProcessCount(string ProcessName, IReadOnlyList<int> Pids)
{
    /// <summary>该进程名下的进程数。</summary>
    public int Count => Pids.Count;
}

/// <summary>
/// <b>T10（2027-01-01）：进程数审计快照（只读）。</b>
/// <para>
/// 真机用例 / 真机通道跑**前后**各记录一次 <c>acad</c> **与** <c>ZWCAD</c> 的进程数（附 PID 列表）。
/// <b>发现非本方登记的进程 → 立即停下报告，不得关闭或杀死</b>——本类型只提供只读事实与
/// 如实文案，**不含任何关闭 / 杀死 / 启动 / 附着动作**。
/// </para>
/// </summary>
public sealed record VendorProcessAuditSnapshot(
    IReadOnlyList<VendorProcessCount> Counts,
    bool EnumerationFailed,
    string? Error)
{
    /// <summary>两类进程数合计。</summary>
    public int TotalCount => Counts.Sum(c => c.Count);

    /// <summary>是否至少有一个 CAD 进程在场。</summary>
    public bool AnyPresent => TotalCount > 0;

    /// <summary>某进程名的进程数（未审计的名字返回 0）。</summary>
    public int CountOf(string processName) =>
        Counts.FirstOrDefault(c => string.Equals(c.ProcessName, processName, StringComparison.OrdinalIgnoreCase))?.Count ?? 0;

    /// <summary>全部在场 PID（去重、升序）。</summary>
    public IReadOnlyList<int> AllPids =>
        Counts.SelectMany(c => c.Pids).Distinct().OrderBy(p => p).ToArray();

    /// <summary>
    /// 如实文案（可复核证据用）：逐名给出进程数 + PID 列表；枚举失败时如实写明。
    /// <b>不含任何「已清理 / 已关闭」之类的不实表述。</b>
    /// </summary>
    public string Describe()
    {
        var sb = new StringBuilder();
        sb.Append("进程数审计[");
        for (int i = 0; i < Counts.Count; i++)
        {
            VendorProcessCount c = Counts[i];
            if (i > 0) sb.Append("；");
            sb.Append(c.ProcessName).Append('=').Append(c.Count);
            sb.Append(c.Count == 0
                ? "（无）"
                : "（PID=" + string.Join(",", c.Pids.OrderBy(p => p)) + "）");
        }
        sb.Append(']');
        if (EnumerationFailed) sb.Append("；只读枚举 fail-closed：").Append(Error ?? "未知错误");
        if (AnyPresent)
            sb.Append("；**发现 CAD 进程在场 → 立即停下报告，不得关闭或杀死**");
        return sb.ToString();
    }
}

/// <summary>
/// <b>T10：进程数审计（只读）。</b>
/// <para>
/// 走 <see cref="VendorGuard.InstanceEnumerator"/> 缝（默认 <c>Process.GetProcessesByName</c>，**只读**）；
/// **绝不启动 / 附着 / 关闭 / 杀死任何进程**。
/// </para>
/// </summary>
public static class VendorProcessAudit
{
    /// <summary>只读快照读取缝（测试注入；生产恒走 <see cref="VendorGuard.InstanceEnumerator"/>）。</summary>
    internal static Func<string, VendorProcessSnapshot[]> SnapshotReader =
        name => VendorGuard.InstanceEnumerator(name);

    /// <summary>真机通道必须审计的两个进程名（<c>acad</c> 与 <c>ZWCAD</c>）。</summary>
    public static IReadOnlyList<string> DefaultProcessNames { get; } = new[] { "acad", "ZWCAD" };

    /// <summary>审计指定进程名（**只读**）。任一名字枚举失败 → <c>EnumerationFailed=true</c>（fail-closed）。</summary>
    public static VendorProcessAuditSnapshot Audit(params string[] processNames)
    {
        var names = (processNames is { Length: > 0 } ? processNames : DefaultProcessNames.ToArray())
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        var counts = new List<VendorProcessCount>(names.Length);
        bool failed = false;
        string? error = null;
        foreach (string name in names)
        {
            try
            {
                VendorProcessSnapshot[] snapshots = SnapshotReader(name) ?? Array.Empty<VendorProcessSnapshot>();
                counts.Add(new VendorProcessCount(
                    name,
                    snapshots.Where(s => s.Pid > 0).Select(s => s.Pid).Distinct().OrderBy(p => p).ToArray()));
            }
            catch (Exception ex)
            {
                failed = true;
                error = error == null ? $"{name}: {ex.GetType().Name}: {ex.Message}" : error + " | " + $"{name}: {ex.GetType().Name}: {ex.Message}";
                // 枚举失败**不得**当作「无进程」放行：记 0 但整体标记 fail-closed。
                counts.Add(new VendorProcessCount(name, Array.Empty<int>()));
            }
        }
        return new VendorProcessAuditSnapshot(counts, failed, error);
    }

    /// <summary>审计 <c>acad</c> 与 <c>ZWCAD</c>（真机用例 / 通道两侧统一入口）。</summary>
    public static VendorProcessAuditSnapshot AuditCadAndZwcad() => Audit(DefaultProcessNames.ToArray());
}
