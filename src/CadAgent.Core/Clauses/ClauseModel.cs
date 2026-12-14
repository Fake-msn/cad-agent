namespace CadAgent.Core;

/// <summary>条款层：Verified=已核验（可进引用链）；Raw=原始转换件（仅可检索）。</summary>
public enum ClauseLayer { Verified, Raw }

[Flags]
public enum ClauseFlags
{
    None = 0,
    OcrSuspect = 1,       // ⚠ OCR/转换存疑
    Truncated = 2,        // 摘录含 …（节选）
    IdentityPending = 4,  // 标准身份（标准号等）待原件确认
    TablePresent = 8,     // 条款依赖表格/图形（不可作几何依据）
    Duplicate = 16,       // 同 Id 多条（条文被拆块等）
}

/// <summary>
/// 切片#7：条款记录。Text 是唯一可进 Rule.Source.Excerpt 的字段（逐字原文）；
/// Interpretation 是解读，绝不进 Excerpt（不变量 3）。
/// </summary>
public sealed record ClauseRecord(
    string Id, string StandardKey, string? Standard, string StandardVerification,
    string Clause, string? Title, string Text, string? Interpretation, string? Modal,
    ClauseLayer Layer, string Verification, int? PageJson, int? PageText,
    string SourceFile, ClauseFlags Flags);

/// <summary>派生索引：条目 + 源哈希（stale 判据）+ 跳过清单（披露，不静默丢）。无时间戳。</summary>
public sealed record ClauseIndex(
    IReadOnlyList<ClauseRecord> Entries,
    IReadOnlyDictionary<string, string> SourceHashes,
    IReadOnlyList<string> Skipped);

/// <summary>未核验放行记账载荷（ruleId + clauseId + 来源文件）。</summary>
public sealed record ClauseAllowance(string RuleId, string ClauseId, string SourceFile);

/// <summary>同 Id 多条标记（拆块等）：全部打 Duplicate，ClauseRef 解析遇之拒载（歧义不猜）。</summary>
public static class ClauseDuplicateMarker
{
    public static IReadOnlyList<ClauseRecord> Mark(IReadOnlyList<ClauseRecord> entries)
    {
        var dup = entries.GroupBy(e => e.Id, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);
        return entries
            .Select(e => dup.Contains(e.Id) ? e with { Flags = e.Flags | ClauseFlags.Duplicate } : e)
            .ToList();
    }
}
