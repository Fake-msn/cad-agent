using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Relations;

public sealed record RelationHit(string FactId, string Text, double Score);

/// <summary>关系事实 BM25 召回（口径沿用 ClauseSearch：字母数字词+CJK 二元组；排序 分数降序→FactId Ordinal）。</summary>
public static class RelationRecall
{
    private const double K1 = 1.2;
    private const double B = 0.75;

    public static IReadOnlyList<RelationHit> Search(RelationFacts facts, string query, int topK = 16)
    {
        var qTokens = ClauseSearch.Tokenize(query).ToList();
        if (qTokens.Count == 0) return Array.Empty<RelationHit>();
        var docs = Docs(facts).ToList();
        if (docs.Count == 0) return Array.Empty<RelationHit>();
        var docTokens = docs.Select(d => ClauseSearch.Tokenize(d.Text).ToList()).ToList();
        double avgDl = docTokens.Count == 0 ? 0 : docTokens.Average(t => (double)t.Count);
        if (avgDl <= 0) return Array.Empty<RelationHit>();
        int n = docs.Count;
        var df = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var tokens in docTokens)
            foreach (var t in tokens.Distinct(StringComparer.Ordinal))
                df[t] = df.GetValueOrDefault(t) + 1;
        var hits = new List<RelationHit>();
        for (int di = 0; di < docs.Count; di++)
        {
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
            if (score > 0) hits.Add(new RelationHit(docs[di].FactId, docs[di].Text, score));
        }
        var ordered = hits.OrderByDescending(h => h.Score).ThenBy(h => h.FactId, StringComparer.Ordinal).ToList();
        return topK > 0 ? ordered.Take(topK).ToList() : ordered;
    }

    internal static IEnumerable<(string FactId, string Text)> Docs(RelationFacts f)
    {
        foreach (var c in f.Components)
            yield return (c.FactId, $"{c.FactId} 构件 {c.Class} {c.Name} {c.Code} {c.Evidence}");
        foreach (var e in f.SystemEdges)
            yield return (e.FactId, $"{e.FactId} 系统 {e.System} {e.Evidence}");
        foreach (var e in f.RoomEdges)
            yield return (e.FactId, $"{e.FactId} 房间 {e.RoomName} {e.RoomId}");
        foreach (var e in f.FloorEdges)
            yield return (e.FactId, $"{e.FactId} 楼层 {e.FloorNumber} {e.Kind}");
    }
}
