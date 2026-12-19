using CadAgent.Core;

namespace CadAgent.Data.Clauses;

public enum ClauseSearchMode { Bm25, Semantic, Hybrid }

/// <summary>
/// ③混合检索（R-4）：bm25 透传既有 ClauseSearch（逐字不变）；semantic=查询向量与条款各块余弦取最高块分；
/// hybrid=BM25 与语义两路排名 RRF(k=60) 融合，分数 Round(…,9) 后降序、tie→Id Ordinal（确定性）。
/// </summary>
public static class ClauseHybridSearch
{
    public const int RrfK = 60;

    public static IReadOnlyList<ClauseHit> Search(ClauseIndex index, ClauseVectors? vectors, string query,
        float[]? queryVector, ClauseSearchMode mode, string? standardKey = null, ClauseLayer? layer = null, int limit = 20)
    {
        if (mode == ClauseSearchMode.Bm25) return ClauseSearch.Search(index, query, standardKey, layer, limit);
        if (vectors is null) throw new ArgumentException("semantic/hybrid 需要 clause-vectors", nameof(vectors));
        if (queryVector is null) throw new ArgumentException("semantic/hybrid 需要查询向量", nameof(queryVector));

        var entries = index.Entries
            .Where(e => standardKey is null || string.Equals(e.StandardKey, standardKey, StringComparison.Ordinal))
            .Where(e => layer is null || e.Layer == layer)
            .ToList();
        if (entries.Count == 0) return Array.Empty<ClauseHit>();

        // 每条款取最高块余弦；与查询向量维度不符的块不计
        var best = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var v in vectors.Vectors)
        {
            if (v.Vector.Length == 0 || v.Vector.Length != queryVector.Length) continue;
            double sim = Cosine(queryVector, v.Vector);
            if (!best.TryGetValue(v.ClauseId, out double cur) || sim > cur) best[v.ClauseId] = sim;
        }

        List<ClauseHit> ranked;
        if (mode == ClauseSearchMode.Semantic)
        {
            ranked = entries
                .Where(e => best.ContainsKey(e.Id))
                .Select(e => new ClauseHit(e, Math.Round(best[e.Id], 9)))
                .OrderByDescending(h => h.Score)
                .ThenBy(h => h.Clause.Id, StringComparer.Ordinal)
                .ToList();
        }
        else
        {
            // 两路排名池：limit=0（不限）给全量；否则池深至少 50，防池截断歪曲融合
            int pool = limit > 0 ? Math.Max(limit, 50) : 0;
            var bm25 = ClauseSearch.Search(index, query, standardKey, layer, pool);
            var semantic = entries
                .Where(e => best.ContainsKey(e.Id))
                .Select(e => new ClauseHit(e, Math.Round(best[e.Id], 9)))
                .OrderByDescending(h => h.Score)
                .ThenBy(h => h.Clause.Id, StringComparer.Ordinal)
                .ToList();

            var idIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < entries.Count; i++)
                if (!idIndex.ContainsKey(entries[i].Id)) idIndex[entries[i].Id] = i;
            var scores = new double[entries.Count];
            for (int r = 0; r < bm25.Count; r++)
                if (idIndex.TryGetValue(bm25[r].Clause.Id, out int ei)) scores[ei] += 1.0 / (RrfK + r + 1);
            for (int r = 0; r < semantic.Count; r++)
                if (idIndex.TryGetValue(semantic[r].Clause.Id, out int ei)) scores[ei] += 1.0 / (RrfK + r + 1);

            ranked = Enumerable.Range(0, entries.Count)
                .Where(i => scores[i] > 0)
                .Select(i => new ClauseHit(entries[i], Math.Round(scores[i], 9)))
                .OrderByDescending(h => h.Score)
                .ThenBy(h => h.Clause.Id, StringComparer.Ordinal)
                .ToList();
        }
        return limit > 0 ? ranked.Take(limit).ToList() : ranked;
    }

    public static double Cosine(float[] a, float[] b)
    {
        double dot = 0, na = 0, nb = 0;
        for (int i = 0; i < a.Length; i++) { dot += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        if (na <= 0 || nb <= 0) return 0;
        return dot / (Math.Sqrt(na) * Math.Sqrt(nb));
    }
}
