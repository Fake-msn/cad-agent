using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ClauseHybridSearchTests
{
    private static ClauseRecord Rec(string key, string clause, string text) =>
        new(key + "#" + clause, key, null, "pending-original", clause, null, text, null, null,
            ClauseLayer.Verified, "source-text", null, null, "a.htm", ClauseFlags.None);

    private static ClauseIndex Index(params ClauseRecord[] entries) =>
        new(entries, new Dictionary<string, string>(), Array.Empty<string>());

    [Fact]
    public void Bm25Mode_MatchesLegacySearchExactly()
    {
        var idx = Index(Rec("s", "1.1", "变压器应接地"), Rec("s", "1.2", "电缆敷设"));
        var legacy = ClauseSearch.Search(idx, "变压器");
        var got = ClauseHybridSearch.Search(idx, null, "变压器", null, ClauseSearchMode.Bm25);
        Assert.Equal(legacy.Select(h => (h.Clause.Id, h.Score)), got.Select(h => (h.Clause.Id, h.Score)));
    }

    [Fact]
    public void SemanticMode_UsesMaxChunkCosine_SkipsClausesWithoutVectors()
    {
        var idx = Index(Rec("s", "1.1", "甲"), Rec("s", "1.2", "乙"), Rec("s", "1.3", "丙"));
        var vectors = new ClauseVectors(1, "m", 2, 800, "h", new[]
        {
            new ClauseVector("s#1.1", 0, "t", new[] { 1f, 0f }),
            new ClauseVector("s#1.1", 1, "t", new[] { 0f, 1f }),
            new ClauseVector("s#1.2", 0, "t", new[] { 0.8f, 0.6f }),
        });
        var hits = ClauseHybridSearch.Search(idx, vectors, "q", new[] { 1f, 0f }, ClauseSearchMode.Semantic);
        Assert.Equal(new[] { "s#1.1", "s#1.2" }, hits.Select(h => h.Clause.Id));   // 1.3 无向量不入选
        Assert.Equal(1.0, hits[0].Score, 3);   // 取两块中最高余弦
        Assert.Equal(0.8, hits[1].Score, 3);
    }

    [Fact]
    public void SemanticMode_TieBreaksByIdOrdinal()
    {
        var idx = Index(Rec("b", "1.1", "甲"), Rec("a", "1.2", "乙"));
        var vectors = new ClauseVectors(1, "m", 2, 800, "h", new[]
        {
            new ClauseVector("b#1.1", 0, "t", new[] { 1f, 0f }),
            new ClauseVector("a#1.2", 0, "t", new[] { 1f, 0f }),
        });
        var hits = ClauseHybridSearch.Search(idx, vectors, "q", new[] { 1f, 0f }, ClauseSearchMode.Semantic);
        Assert.Equal(new[] { "a#1.2", "b#1.1" }, hits.Select(h => h.Clause.Id));
        Assert.Equal(hits[0].Score, hits[1].Score);
    }

    [Fact]
    public void HybridMode_RrfFusesBothRanks_WithExactScores()
    {
        var idx = Index(Rec("s", "1.1", "谐振 电容 选型"), Rec("s", "1.2", "配电 接地"), Rec("s", "1.3", "插座 安装"));
        var vectors = new ClauseVectors(1, "m", 2, 800, "h", new[]
        {
            new ClauseVector("s#1.1", 0, "t", new[] { 0f, 1f }),   // 余弦 0
            new ClauseVector("s#1.2", 0, "t", new[] { 1f, 0f }),   // 余弦 1.0
            new ClauseVector("s#1.3", 0, "t", new[] { 0.6f, 0.8f }), // 余弦 0.6
        });
        // bm25("谐振 电容") 只命中 1.1（bm25 路 rank1）；semantic 排名 = 1.2(r1), 1.3(r2), 1.1(r3)
        var hits = ClauseHybridSearch.Search(idx, vectors, "谐振 电容", new[] { 1f, 0f }, ClauseSearchMode.Hybrid);
        Assert.Equal(new[] { "s#1.1", "s#1.2", "s#1.3" }, hits.Select(h => h.Clause.Id));
        Assert.Equal(Math.Round(1.0 / 61 + 1.0 / 63, 9), hits[0].Score);
        Assert.Equal(Math.Round(1.0 / 61, 9), hits[1].Score);
        Assert.Equal(Math.Round(1.0 / 62, 9), hits[2].Score);
    }

    [Fact]
    public void Cosine_OrthogonalOrZero_ReturnsZero()
    {
        Assert.Equal(0.0, ClauseHybridSearch.Cosine(new[] { 1f, 0f }, new[] { 0f, 1f }));
        Assert.Equal(0.0, ClauseHybridSearch.Cosine(new[] { 0f, 0f }, new[] { 1f, 0f }));
    }
}
