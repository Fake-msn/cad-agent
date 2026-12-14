using System.Text.RegularExpressions;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

public sealed record ClauseHit(ClauseRecord Clause, double Score);

/// <summary>
/// 切片#7：纯检索（BM25，零模型、零网络）。文档=Clause+Title+Text；分词=条款号/字母数字词/CJK 二元组；
/// 排序确定性：分数降序 → Id Ordinal。返回记录逐字透传（不改写不截断）。
/// </summary>
public static class ClauseSearch
{
    private const double K1 = 1.2;
    private const double B = 0.75;

    private static readonly Regex ClauseTokenRx = new(@"\d+(?:\.\d+)+", RegexOptions.Compiled);
    private static readonly Regex WordRx = new(@"[A-Za-z0-9]+", RegexOptions.Compiled);

    public static IReadOnlyList<ClauseHit> Search(ClauseIndex index, string query,
        string? standardKey = null, ClauseLayer? layer = null, int limit = 20)
    {
        var qTokens = Tokenize(query).ToList();
        if (qTokens.Count == 0) return Array.Empty<ClauseHit>();

        var docs = index.Entries
            .Where(e => standardKey is null || string.Equals(e.StandardKey, standardKey, StringComparison.Ordinal))
            .Where(e => layer is null || e.Layer == layer)
            .ToList();
        if (docs.Count == 0) return Array.Empty<ClauseHit>();

        // 索引数组而非按记录字典：完全相同的 ClauseRecord（重复内容）不得抛异常
        var docTokens = docs.Select(d => Tokenize(DocText(d)).ToList()).ToList();
        double avgDl = docTokens.Count == 0 ? 0 : docTokens.Average(t => (double)t.Count);
        if (avgDl <= 0) return Array.Empty<ClauseHit>();     // 全空文档：无可检索内容（防除零）
        int n = docs.Count;
        var df = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var tokens in docTokens)
            foreach (var t in tokens.Distinct(StringComparer.Ordinal))
                df[t] = df.GetValueOrDefault(t) + 1;

        var hits = new List<ClauseHit>();
        for (int di = 0; di < docs.Count; di++)
        {
            var doc = docs[di];
            var tokens = docTokens[di];
            var tf = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var t in tokens) tf[t] = tf.GetValueOrDefault(t) + 1;
            double score = 0;
            foreach (var qt in qTokens.Distinct(StringComparer.Ordinal))
            {
                if (!tf.TryGetValue(qt, out int f) || f == 0) continue;
                int docFreq = df.GetValueOrDefault(qt);
                double idf = Math.Log(1 + (n - docFreq + 0.5) / (docFreq + 0.5));
                double denom = f + K1 * (1 - B + B * tokens.Count / avgDl);
                score += idf * (f * (K1 + 1)) / denom;
            }
            if (score > 0) hits.Add(new ClauseHit(doc, score));
        }

        var ordered = hits
            .OrderByDescending(h => h.Score)
            .ThenBy(h => h.Clause.Id, StringComparer.Ordinal)
            .ToList();
        return limit > 0 ? ordered.Take(limit).ToList() : ordered;
    }

    private static string DocText(ClauseRecord c) =>
        c.Clause + " " + (c.Title ?? "") + " " + c.Text;

    /// <summary>条款号整串、字母数字词、CJK 二元组（单字串退化为单字）。确定性、无外部词典。</summary>
    internal static IEnumerable<string> Tokenize(string text)
    {
        var result = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            char ch = text[i];
            if (IsCjk(ch))   // 必须先于 IsLetter：CJK 表意文字属 Letter(Lo)，否则二元组分支不可达
            {
                int start = i;
                while (i < text.Length && IsCjk(text[i])) i++;
                string run = text[start..i];
                if (run.Length == 1) result.Add(run);
                else for (int k = 0; k + 1 < run.Length; k++) result.Add(run.Substring(k, 2));
            }
            else if (char.IsDigit(ch) || char.IsLetter(ch))
            {
                var clauseMatch = ClauseTokenRx.Match(text, i);
                if (clauseMatch.Success && clauseMatch.Index == i)
                { result.Add(clauseMatch.Value.ToLowerInvariant()); i = clauseMatch.Index + clauseMatch.Length; continue; }
                var wordMatch = WordRx.Match(text, i);
                if (wordMatch.Success && wordMatch.Index == i)
                { result.Add(wordMatch.Value.ToLowerInvariant()); i = wordMatch.Index + wordMatch.Length; continue; }
                i++;
            }
            else i++;
        }
        return result;
    }

    private static bool IsCjk(char c) =>
        (c >= '\u4E00' && c <= '\u9FFF') || (c >= '\u3400' && c <= '\u4DBF');
}
