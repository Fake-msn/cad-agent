using System.Text;
using System.Text.RegularExpressions;
using CadAgent.Core;
using CadAgent.Core.Llm;

namespace CadAgent.Data.Relations;

public sealed record RelationAskResult(bool Ok, string? Answer, string? RefusalReason,
    IReadOnlyList<RelationHit> Recalled, IReadOnlyList<string> CitedIds, string? Model);

/// <summary>relate ask 带引问答（沿 clause ask 先例）：引用 [fact:FactId] 强制 ≥1 且 ∈ 召回集（fail-closed）。</summary>
public static class RelationAskService
{
    public const string SystemPrompt =
        "你是电气设计图纸清册助手。只依据提供的关系事实条目回答；引用事实时必须在相应句末标注 [fact:事实ID]，" +
        "ID 必须逐字取自编号表，不得编造事实、ID 或条目内未载的内容。";

    private static readonly Regex CitationRx = new(@"\[fact:([^\]]+?)\]", RegexOptions.Compiled);

    public static string BuildPrompt(string question, IReadOnlyList<RelationHit> hits)
    {
        var sb = new StringBuilder();
        sb.AppendLine("【关系事实表】");
        for (int i = 0; i < hits.Count; i++) sb.AppendLine($"[{i + 1}] ID={hits[i].FactId} {hits[i].Text}");
        sb.AppendLine("【问题】");
        sb.AppendLine(question);
        sb.AppendLine("请依据以上事实作答，每个结论后用 [fact:ID] 标注出处（ID 取自上表 ID= 后的原文）。");
        return sb.ToString();
    }

    public static IReadOnlyList<string> ExtractCitations(string answer) =>
        CitationRx.Matches(answer).Select(m => m.Groups[1].Value.Trim()).Distinct(StringComparer.Ordinal).ToList();

    public static string? ValidateCitations(string answer, IReadOnlyList<RelationHit> hits)
    {
        var cited = ExtractCitations(answer);
        if (cited.Count == 0) return "答案未包含任何 [fact:ID] 引用";
        var allowed = new HashSet<string>(hits.Select(h => h.FactId), StringComparer.Ordinal);
        var bad = cited.Where(c => !allowed.Contains(c)).ToList();
        if (bad.Count > 0) return "答案引用了不在召回集合的事实: " + string.Join(", ", bad);
        return null;
    }

    public static RelationAskResult Ask(string question, IReadOnlyList<RelationHit> hits, ILlmClient client)
    {
        if (hits.Count == 0)
            return new RelationAskResult(false, null, "召回为空", hits, Array.Empty<string>(), null);
        var req = new ChatRequest(new[]
        {
            new ChatMessage("system", SystemPrompt),
            new ChatMessage("user", BuildPrompt(question, hits)),
        }, MaxTokens: 1024, Temperature: 0.1);

        ChatResponse? resp = null;
        string? lastErr = null;
        for (int attempt = 0; attempt < 2 && resp is null; attempt++)
        {
            try { resp = client.ChatAsync(req).GetAwaiter().GetResult(); }
            catch (Exception ex) { lastErr = ex.Message; }
        }
        if (resp is null)
            return new RelationAskResult(false, null, $"LLM 调用失败: {lastErr}", hits, Array.Empty<string>(), null);
        var cited = ExtractCitations(resp.Content);
        string? invalid = ValidateCitations(resp.Content, hits);
        if (invalid is not null)
            return new RelationAskResult(false, resp.Content, invalid, hits, cited, resp.Model);
        return new RelationAskResult(true, resp.Content, null, hits, cited, resp.Model);
    }
}
