using System.Globalization;

namespace CadAgent.PerfBaseline;

/// <summary>单指标判定结果（spec §7.2）。Info=仅记录不判定；TargetMiss=绝对目标未达（优先于容差判定）。</summary>
internal enum Verdict { Pass, Regress, Improve, Missing, New, TargetMiss, Info }

/// <summary>一次对比的单指标行：before/after 可空（NEW 无 before，MISSING 无 after）。</summary>
internal sealed record MetricComparison(string Metric, double? Before, double? After, Verdict Verdict);

/// <summary>对比报告：markdown 表 + 汇总行 + 分类计数（计数口径=判定行/指标行，每图 10 行；供 CLI/测试断言，不参与退出码）。</summary>
internal sealed record CompareReport(
    string Markdown, string SummaryLine, int Regress, int Improve, int TargetMiss, int Missing, int Added);

/// <summary>
/// 非门禁基线对比（spec §7.1/§7.2）：容差带判定 + 绝对目标标注 + 仅记录指标。
/// 判定语义：after &gt; before×(1+tol) → Regress；after &lt; before×(1-tol) → Improve；
/// 双侧 +tol/-tol 精确等号边界 → Pass（spec 表「恶化/改善 &gt; tolerance」取严格比较；
/// task-2-brief 的 (100,80)→Improve 行与其自身参考实现矛盾，按 spec 口径归一，见 task-2-report）。
/// before ≤ 0 / 非有限 → 退化只看方向（after&gt;before 即 Regress）。
/// 容差带用 before ± before×tol/100 计算（tol=20、before=100 等常见值在二进制浮点下精确）。
/// </summary>
internal static class Compare
{
    // 绝对目标（spec §2.2 硬目标）：交互帧 <50ms、命中 <2ms/次、Refined 冷帧 <150ms、快照 <150ms。
    private const double FrameTarget = 50, HitTarget = 2, RefinedTarget = 150, SnapshotTarget = 150;

    /// <summary>判定指标（有序，markdown 行序同此）；其余为仅记录（Info）。</summary>
    private static readonly string[] JudgedMetrics = { "frameMs", "hitPerItemMs", "refinedMs", "snapshotMs" };

    private static readonly string[] AllMetrics =
        { "frameMs", "hitPerItemMs", "refinedMs", "snapshotMs", "rebuildMs", "loadMs", "buildMs", "indexMs", "hashMs", "memoryMb" };

    public static Verdict Judge(double before, double after, double tolerancePercent)
    {
        if (!double.IsFinite(before) || before <= 0)
            return after <= before ? Verdict.Pass : Verdict.Regress;
        double band = before * tolerancePercent / 100.0;
        return after > before + band ? Verdict.Regress
            : after < before - band ? Verdict.Improve
            : Verdict.Pass;
    }

    /// <summary>
    /// 单图逐指标对比。before=null → 全指标 New；after=null → 全指标 Missing；
    /// 判定指标先查绝对目标（after &gt; target → TargetMiss，优先于容差），再走 Judge 容差带；
    /// rebuildMs/loadMs/buildMs/indexMs/hashMs/memoryMb 仅记录（Info）。
    /// </summary>
    public static IReadOnlyList<MetricComparison> CompareEntries(
        BaselineEntry? before, BaselineEntry? after, double tolerancePercent)
    {
        if (after is null)
            return AllMetrics
                .Select(name => new MetricComparison(name, before is null ? null : MetricOf(before, name), null, Verdict.Missing))
                .ToList();

        return new List<MetricComparison>
        {
            JudgeEntry("frameMs", before?.FrameMs, after.FrameMs, tolerancePercent, FrameTarget),
            JudgeEntry("hitPerItemMs", before?.HitPerItemMs, after.HitPerItemMs, tolerancePercent, HitTarget),
            JudgeEntry("refinedMs", before?.RefinedMs, after.RefinedMs, tolerancePercent, RefinedTarget),
            JudgeEntry("snapshotMs", before?.SnapshotMs, after.SnapshotMs, tolerancePercent, SnapshotTarget),
            Info("rebuildMs", before?.RebuildMs, after.RebuildMs),
            Info("loadMs", before?.LoadMs, after.LoadMs),
            Info("buildMs", before?.BuildMs, after.BuildMs),
            Info("indexMs", before?.IndexMs, after.IndexMs),
            Info("hashMs", before?.HashMs, after.HashMs),
            Info("memoryMb", before?.MemoryMb, after.MemoryMb),
        };
    }

    /// <summary>
    /// 全量对比报告（spec §7.1 表格式）：current 逐图逐指标（Ordinal 排序），
    /// baseline 独有图补 Missing 行；汇总行恒为 REGRESS=n IMPROVE=n TARGET_MISS=n。
    /// 两侧键都假定已经 BaselineJson.ReadSummary 归一为正斜杠（反斜杠键基线归一后仍可匹配）。
    /// </summary>
    public static CompareReport BuildReport(BaselineFile baseline, BaselineFile current, double tolerancePercent)
    {
        var lines = new List<string> { "| drawing | metric | before | after | verdict |", "|---|---|---|---|---|" };
        int regress = 0, improve = 0, miss = 0, missing = 0, added = 0;
        foreach ((string key, BaselineEntry after) in current.Drawings.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            baseline.Drawings.TryGetValue(key, out BaselineEntry? before);
            foreach (MetricComparison c in CompareEntries(before, after, tolerancePercent))
            {
                if (c.Verdict == Verdict.Regress) regress++;
                if (c.Verdict == Verdict.Improve) improve++;
                if (c.Verdict == Verdict.TargetMiss) miss++;
                if (c.Verdict == Verdict.New) added++;
                lines.Add(Row(key, c));
            }
        }
        foreach ((string key, BaselineEntry before) in baseline.Drawings
                     .Where(k => !current.Drawings.ContainsKey(k.Key))
                     .OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            foreach (MetricComparison c in CompareEntries(before, null, tolerancePercent))
            {
                missing++;
                lines.Add(Row(key, c));
            }
        }
        string summary = $"REGRESS={regress} IMPROVE={improve} TARGET_MISS={miss}";
        lines.Add("");
        lines.Add(summary);
        return new CompareReport(string.Join(Environment.NewLine, lines), summary, regress, improve, miss, missing, added);
    }

    private static string Row(string key, MetricComparison c) =>
        $"| {key} | {c.Metric} | {Fmt(c.Before)} | {Fmt(c.After)} | {c.Verdict} |";

    private static string Fmt(double? v) =>
        v is null ? "-" : v.Value.ToString("0.###", CultureInfo.InvariantCulture);

    private static double MetricOf(BaselineEntry e, string name) => name switch
    {
        "frameMs" => e.FrameMs, "hitPerItemMs" => e.HitPerItemMs, "refinedMs" => e.RefinedMs,
        "snapshotMs" => e.SnapshotMs, "rebuildMs" => e.RebuildMs, "loadMs" => e.LoadMs,
        "buildMs" => e.BuildMs, "indexMs" => e.IndexMs, "hashMs" => e.HashMs,
        _ => e.MemoryMb,
    };

    private static MetricComparison JudgeEntry(string name, double? before, double after,
        double tolerance, double target)
    {
        if (before is null) return new(name, null, after, Verdict.New);
        if (after > target) return new(name, before, after, Verdict.TargetMiss);
        return new(name, before, after, Judge(before.Value, after, tolerance));
    }

    private static MetricComparison Info(string name, double? before, double after) =>
        new(name, before, after, before is null ? Verdict.New : Verdict.Info);
}
