using CadAgent.Core;

namespace CadAgent.Data.Clauses;

public sealed record ClauseResolution(Rule Resolved, string? Error, ClauseAllowance? Allowance);

/// <summary>
/// 切片#7：规则→条款绑定（单一真相）。ClauseRef 命中已核验层→Excerpt/Clause/Verification 由索引填充；
/// 仅原始层→默认拒载，allowUnverified 才降级 pending-original 并返回 Allowance 供记账；
/// 未命中/歧义/Duplicate/YAML 与索引不一致→Error（fail-closed）；无 ClauseRef 的 legacy 规则零影响。
/// </summary>
public static class ClauseResolver
{
    public static ClauseResolution Resolve(Rule rule, ClauseIndex? index, bool allowUnverified)
    {
        if (rule.ClauseRef is null) return new ClauseResolution(rule, null, null);
        if (index is null)
            return new ClauseResolution(rule, $"条款索引未建或不可用（请先 clause index）: {rule.ClauseRef}", null);

        var matches = index.Entries
            .Where(e => string.Equals(e.Id, rule.ClauseRef, StringComparison.Ordinal)).ToList();
        if (matches.Count == 0)
            return new ClauseResolution(rule, $"条款未找到: {rule.ClauseRef}（可用 clause search 检索）", null);
        if (matches.Count > 1 || matches.Any(e => e.Flags.HasFlag(ClauseFlags.Duplicate)))
            return new ClauseResolution(rule, $"条款引用歧义（多条同 Id 或 Duplicate 标志）: {rule.ClauseRef}，须补 extraction 或指定序号", null);

        var entry = matches[0];
        var src = rule.Source;
        if (src.Standard.Length > 0 && entry.Standard is { Length: > 0 } entryStd &&
            !string.Equals(src.Standard, entryStd, StringComparison.OrdinalIgnoreCase))
            return new ClauseResolution(rule, $"YAML source.standard 与索引不一致（YAML={src.Standard}，索引={entryStd}）: {rule.ClauseRef}", null);
        if (src.Clause.Length > 0 && !string.Equals(src.Clause, entry.Clause, StringComparison.Ordinal))
            return new ClauseResolution(rule, $"YAML source.clause 与索引不一致（YAML={src.Clause}，索引={entry.Clause}）: {rule.ClauseRef}", null);
        if (src.Excerpt.Length > 0 && !string.Equals(src.Excerpt, entry.Text, StringComparison.Ordinal))
            return new ClauseResolution(rule, $"YAML source.excerpt 与索引不一致（须以索引为准，删除手写摘录）: {rule.ClauseRef}", null);

        if (entry.Layer == ClauseLayer.Raw)
        {
            if (!allowUnverified)
                return new ClauseResolution(rule,
                    $"条款仅存在于原始层（未核验）: {rule.ClauseRef}；如确需引用请显式 --allow-unverified，或先补 extraction", null);
            var rawResolved = rule with
            {
                Source = src with
                {
                    Clause = entry.Clause,
                    Excerpt = entry.Text,
                    Verification = "pending-original",
                },
            };
            return new ClauseResolution(rawResolved, null,
                new ClauseAllowance(rule.Id, entry.Id, entry.SourceFile));
        }

        var resolved = rule with
        {
            Source = src with
            {
                Standard = entry.Standard ?? src.Standard,
                Clause = entry.Clause,
                Excerpt = entry.Text,
                Verification = entry.Verification,
            },
        };
        return new ClauseResolution(resolved, null, null);
    }
}
