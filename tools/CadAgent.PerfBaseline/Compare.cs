using System.Globalization;

namespace CadAgent.PerfBaseline;

/// <summary>单指标判定结果（spec §7.2）。Info=仅记录不判定；绝对目标未达不再占用判定值，
/// 由 <see cref="MetricComparison.TargetMiss"/> 标志并行表达（spec §7.2：TARGET_MISS 不覆盖判定）。</summary>
internal enum Verdict { Pass, Regress, Improve, Missing, New, Info }

/// <summary>
/// 一次对比的单指标行：before/after 可空（NEW 无 before，MISSING 无 after）。
/// Verdict=容差带判定结果（spec §7.2 表），TargetMiss=绝对目标未达标志（spec §2.2 硬目标，
/// 与 Verdict 并存互不覆盖）；非判定指标与 Missing 行恒 false。
/// </summary>
internal sealed record MetricComparison(string Metric, double? Before, double? After, Verdict Verdict, bool TargetMiss = false);

/// <summary>对比报告：markdown 表 + 汇总行 + 分类计数（REGRESS/IMPROVE 按 Verdict、TARGET_MISS 按
/// 标志并行计数；口径=判定行/指标行，每图 15 行；供 CLI/测试断言，不参与退出码）。
/// ContentMismatch=SHA-256 缺失/不匹配的共有图数；EnvironmentMismatches=仅观察的环境字段。</summary>
internal sealed record CompareReport(
    string Markdown, string SummaryLine, int Regress, int Improve, int TargetMiss, int Missing, int Added,
    int ContentMismatch, IReadOnlyList<string> EnvironmentMismatches);

/// <summary>
/// 非门禁基线对比（spec §7.1/§7.2）：容差带判定 + 绝对目标标注（并存） + 仅记录指标。
/// 判定语义：after &gt; before×(1+tol) → Regress；after &lt; before×(1-tol) → Improve；
/// 双侧 +tol/-tol 精确等号边界 → Pass（spec 表「恶化/改善 &gt; tolerance」取严格比较；
/// task-2-brief 的 (100,80)→Improve 行与其自身参考实现矛盾，按 spec 口径归一，见 task-2-report）。
/// before ≤ 0 / 非有限 → 退化只看方向（after&gt;before 即 Regress）。
/// 容差带用 before ± before×tol/100 计算（tol=20、before=100 等常见值在二进制浮点下精确）。
/// 绝对目标（spec §2.2 硬目标写作严格小于）：after ≥ target（1ulp 余量）即 TargetMiss，
/// 与容差判定并行标注、互不覆盖（spec §7.2「TARGET_MISS 不覆盖上述判定」）。
/// </summary>
internal static class Compare
{
    // 绝对目标（spec §2.2 硬目标）：交互帧 <50ms、命中 <2ms/次、Refined 冷帧 <150ms、快照（暖）<150ms。
    private const double FrameTarget = 50, HitTarget = 2, RefinedTarget = 150, SnapshotTarget = 150;

    // 目标比较的浮点余量：测量值在二进制浮点下可能比 target 小 1ulp（如 1.9999999999999998 < 2），
    // 按 spec「< target 达标」的严格口径，等于（含 1ulp 内）target 一律计未达。
    private const double TargetEpsilon = 1e-9;

    /// <summary>判定指标（有序，markdown 行序同此）；其余为仅记录（Info）。</summary>
    private static readonly string[] JudgedMetrics = { "frameMs", "hitPerItemMs", "refinedMs", "snapshotMs" };

    private static readonly string[] AllMetrics =
        { "frameMs", "hitPerItemMs", "refinedMs", "snapshotMs", "snapshotColdMs", "rebuildMs", "loadMs", "buildMs", "indexMs", "hashMs", "memoryMb",
          "snapshotCropMs", "snapshotDrawMs", "snapshotEncodeMs", "maxInsertDepth" };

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
    /// 单图逐指标对比。before=null → 全指标 New（可空诊断字段恒 Info）；after=null → 全指标 Missing；
    /// 判定指标同时给出容差带 Verdict 与 TargetMiss 标志（after ≥ target，spec §2.2 严格小于口径；
    /// 二者并存互不覆盖）；snapshotColdMs/rebuildMs/loadMs/buildMs/indexMs/hashMs/memoryMb 仅记录（Info）；
    /// snapshotCropMs/snapshotDrawMs/snapshotEncodeMs/maxInsertDepth 为可空诊断字段，任一侧缺失只记录 Info。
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
            Info("snapshotColdMs", before?.SnapshotColdMs, after.SnapshotColdMs),
            Info("rebuildMs", before?.RebuildMs, after.RebuildMs),
            Info("loadMs", before?.LoadMs, after.LoadMs),
            Info("buildMs", before?.BuildMs, after.BuildMs),
            Info("indexMs", before?.IndexMs, after.IndexMs),
            Info("hashMs", before?.HashMs, after.HashMs),
            Info("memoryMb", before?.MemoryMb, after.MemoryMb),
            InfoNullable("snapshotCropMs", before?.SnapshotCropMs, after.SnapshotCropMs),
            InfoNullable("snapshotDrawMs", before?.SnapshotDrawMs, after.SnapshotDrawMs),
            InfoNullable("snapshotEncodeMs", before?.SnapshotEncodeMs, after.SnapshotEncodeMs),
            InfoNullable("maxInsertDepth", before?.MaxInsertDepth, after.MaxInsertDepth),
        };
    }

    /// <summary>
    /// 全量对比报告（spec §7.1 表格式）：current 逐图逐指标（Ordinal 排序），
    /// baseline 独有图补 Missing 行；汇总行恒为 REGRESS=n IMPROVE=n TARGET_MISS=n。
    /// 两侧键都假定已经 BaselineJson.ReadSummary 归一为正斜杠（反斜杠键基线归一后仍可匹配）。
    /// 共有图必须先通过 SHA-256 内容校验；缺失/不匹配时只输出 CONTENT_MISMATCH，不产生计时判定。
    /// MachineTag/framework/samples 差异只输出 ENV_MISMATCH 观察行，不阻断计时判定且不影响退出码。
    /// </summary>
    public static CompareReport BuildReport(BaselineFile baseline, BaselineFile current, double tolerancePercent)
    {
        var lines = new List<string> { "| drawing | metric | before | after | verdict |", "|---|---|---|---|---|" };
        int regress = 0, improve = 0, miss = 0, missing = 0, added = 0, contentMismatch = 0;
        var environmentMismatches = EnvironmentMismatches(baseline, current);
        foreach (string field in environmentMismatches)
        {
            string before = field switch
            {
                "machineTag" => baseline.MachineTag,
                "framework" => baseline.Framework,
                _ => baseline.Samples.ToString(CultureInfo.InvariantCulture),
            };
            string after = field switch
            {
                "machineTag" => current.MachineTag,
                "framework" => current.Framework,
                _ => current.Samples.ToString(CultureInfo.InvariantCulture),
            };
            lines.Add(ObservationRow("*", field, before, after, "ENV_MISMATCH"));
        }
        foreach ((string key, BaselineEntry after) in current.Drawings.OrderBy(k => k.Key, StringComparer.Ordinal))
        {
            baseline.Drawings.TryGetValue(key, out BaselineEntry? before);
            if (before is not null && !SameSha256(before.Sha256, after.Sha256))
            {
                contentMismatch++;
                lines.Add(ObservationRow(key, "sha256", before.Sha256 ?? "missing", after.Sha256 ?? "missing",
                    "CONTENT_MISMATCH"));
                continue; // 内容身份未确认前不得输出任何 REGRESS/IMPROVE/TARGET_MISS
            }
            foreach (MetricComparison c in CompareEntries(before, after, tolerancePercent))
            {
                if (c.Verdict == Verdict.Regress) regress++;
                if (c.Verdict == Verdict.Improve) improve++;
                if (c.TargetMiss) miss++;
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
        var observations = new List<string>();
        if (contentMismatch > 0) observations.Add($"CONTENT_MISMATCH={contentMismatch}");
        if (environmentMismatches.Count > 0)
            observations.Add($"ENV_MISMATCH={string.Join('+', environmentMismatches)}");
        if (observations.Count > 0) summary = string.Join(' ', observations) + " " + summary;
        lines.Add("");
        lines.Add(summary);
        return new CompareReport(string.Join(Environment.NewLine, lines), summary, regress, improve, miss, missing, added,
            contentMismatch, environmentMismatches);
    }

    private static IReadOnlyList<string> EnvironmentMismatches(BaselineFile baseline, BaselineFile current)
    {
        var fields = new List<string>(3);
        if (!string.Equals(baseline.MachineTag, current.MachineTag, StringComparison.Ordinal)) fields.Add("machineTag");
        if (!string.Equals(baseline.Framework, current.Framework, StringComparison.Ordinal)) fields.Add("framework");
        if (baseline.Samples != current.Samples) fields.Add("samples");
        return fields;
    }

    private static bool SameSha256(string? before, string? after) =>
        IsSha256(before) && IsSha256(after)
        && string.Equals(before, after, StringComparison.OrdinalIgnoreCase);

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(Uri.IsHexDigit);

    private static string ObservationRow(string key, string metric, string before, string after, string verdict) =>
        $"| {Cell(key)} | {Cell(metric)} | {Cell(before)} | {Cell(after)} | {verdict} |";

    private static string Cell(string value) => value
        .Replace("|", "\\|", StringComparison.Ordinal)
        .Replace("\r", " ", StringComparison.Ordinal)
        .Replace("\n", " ", StringComparison.Ordinal);

    private static string Row(string key, MetricComparison c) =>
        $"| {key} | {c.Metric} | {Fmt(c.Before)} | {Fmt(c.After)} | {c.Verdict}{(c.TargetMiss ? "+TARGET_MISS" : "")} |";

    private static string Fmt(double? v) =>
        v is null ? "-" : v.Value.ToString("0.###", CultureInfo.InvariantCulture);

    private static double? MetricOf(BaselineEntry e, string name) => name switch
    {
        "frameMs" => e.FrameMs, "hitPerItemMs" => e.HitPerItemMs, "refinedMs" => e.RefinedMs,
        "snapshotMs" => e.SnapshotMs, "snapshotColdMs" => e.SnapshotColdMs,
        "rebuildMs" => e.RebuildMs, "loadMs" => e.LoadMs,
        "buildMs" => e.BuildMs, "indexMs" => e.IndexMs, "hashMs" => e.HashMs,
        "memoryMb" => e.MemoryMb,
        "snapshotCropMs" => e.SnapshotCropMs, "snapshotDrawMs" => e.SnapshotDrawMs,
        "snapshotEncodeMs" => e.SnapshotEncodeMs, "maxInsertDepth" => e.MaxInsertDepth,
        _ => null,
    };

    private static MetricComparison JudgeEntry(string name, double? before, double after,
        double tolerance, double target)
    {
        // spec §7.2：TARGET_MISS 不覆盖容差判定 —— Verdict 恒由 Judge 给出，
        // 目标未达（spec §2.2 严格 <，1ulp 余量内等于即未达）以标志并行标注。
        bool miss = after >= target - TargetEpsilon;
        if (before is null) return new(name, null, after, Verdict.New, miss);
        return new(name, before, after, Judge(before.Value, after, tolerance), miss);
    }

    private static MetricComparison Info(string name, double? before, double after) =>
        new(name, before, after, before is null ? Verdict.New : Verdict.Info);

    /// <summary>新增诊断指标（可空）：任一侧缺失→只记录 Info（不进容差判定），旧基线缺字段因此
    /// 不产生假 REGRESS/IMPROVE；markdown 缺失侧显示 "-"（横向兼容，纵向新增如实）。</summary>
    private static MetricComparison InfoNullable(string name, double? before, double? after) =>
        new(name, before, after, Verdict.Info);
}
