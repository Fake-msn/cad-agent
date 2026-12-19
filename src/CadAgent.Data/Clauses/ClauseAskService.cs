using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

public sealed record ClauseAskResult(bool Ok, string? Answer, string? RefusalReason,
    IReadOnlyList<ClauseHit> Recalled, IReadOnlyList<string> CitedIds, string? Model);

/// <summary>
/// ③带引回指问答（spec §6.3）：召回原文→编号条款表 prompt→LLM→强制 [clause:ID] 引用校验 fail-closed。
/// 答案属派生层：只在内存/stdout/审计，不回写 index/Text。
/// </summary>
public static class ClauseAskService
{
    public const string SystemPrompt =
        "你是电气设计规范助手。只依据提供的条款原文回答；引用条款时必须在相应句末标注 [clause:条款ID]，" +
        "ID 必须逐字取自编号表，不得编造条款、ID 或原文未载的数值。";

    // 终审 I1：`[clause:…]` 内容允许空白（StandardKey 可含空格，如「GBT50062-2008 电力装置…#15.1.2」）。
    // 旧 `[^\]\s]+` 令带空格 Id 的标记完全不被提取 → 不进 ValidateCitations，模型可带零校验假引用通过（fail-closed 旁路）。
    private static readonly Regex CitationRx = new(@"\[clause:([^\]]+?)\]", RegexOptions.Compiled);

    public static string BuildPrompt(string question, IReadOnlyList<ClauseHit> hits)
    {
        var sb = new StringBuilder();
        sb.AppendLine("【条款表】");
        for (int i = 0; i < hits.Count; i++)
        {
            var c = hits[i].Clause;
            sb.Append($"[{i + 1}] ID={c.Id} 标准={c.Standard ?? c.StandardKey} 条款={c.Clause}");
            if (!string.IsNullOrEmpty(c.Title)) sb.Append(" 标题=" + c.Title);
            sb.AppendLine();
            sb.AppendLine(c.Text);
        }
        sb.AppendLine("【问题】");
        sb.AppendLine(question);
        sb.AppendLine("请依据以上条款作答，每个结论后用 [clause:ID] 标注出处（ID 取自上表 ID= 后的原文）。");
        return sb.ToString();
    }

    /// <summary>提取 [clause:ID] 引用：group Trim 后 Distinct（终审 I1：带空格 Id 可引，`[clause: ID ]` 填充同样归一）。</summary>
    public static IReadOnlyList<string> ExtractCitations(string answer) =>
        CitationRx.Matches(answer).Select(m => m.Groups[1].Value.Trim()).Distinct(StringComparer.Ordinal).ToList();

    /// <summary>null=通过（≥1 且全部 ∈ 召回集）；否则返回拒答原因。</summary>
    public static string? ValidateCitations(string answer, IReadOnlyList<ClauseHit> hits)
    {
        var cited = ExtractCitations(answer);
        if (cited.Count == 0) return "答案未包含任何 [clause:ID] 引用";
        var allowed = new HashSet<string>(hits.Select(h => h.Clause.Id), StringComparer.Ordinal);
        var bad = cited.Where(c => !allowed.Contains(c)).ToList();
        if (bad.Count > 0) return "答案引用了不在召回集合的条款: " + string.Join(", ", bad);
        return null;
    }

    public static string HashQuestion(string question) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(question))).ToLowerInvariant()[..16];

    /// <summary>LLM 调用最多 2 次（有界重试 1 次）；仍失败/零引用/集外引用 → Ok=false（fail-closed）。</summary>
    public static ClauseAskResult Ask(string question, IReadOnlyList<ClauseHit> hits, ILlmClient client)
    {
        if (hits.Count == 0)
            return new ClauseAskResult(false, null, "召回为空", hits, Array.Empty<string>(), null);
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
            return new ClauseAskResult(false, null, $"LLM 调用失败: {lastErr}", hits, Array.Empty<string>(), null);

        var cited = ExtractCitations(resp.Content);
        string? invalid = ValidateCitations(resp.Content, hits);
        if (invalid is not null)
            return new ClauseAskResult(false, resp.Content, invalid, hits, cited, resp.Model);
        return new ClauseAskResult(true, resp.Content, null, hits, cited, resp.Model);
    }
}
