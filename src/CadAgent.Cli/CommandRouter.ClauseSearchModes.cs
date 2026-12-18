using CadAgent.Core;
using CadAgent.Data.Clauses;
using CadAgent.Llm;

namespace CadAgent.Cli;

public static partial class CommandRouter
{
    /// <summary>semantic/hybrid 查询路径：TryResolveEmbedding→向量守卫（加载/IndexHash/模型维度）→嵌入查询→ClauseHybridSearch。
    /// 返回 Error 非空时调用方写 stderr 并 exit 1。</summary>
    private static (IReadOnlyList<ClauseHit>? Hits, string? Error) ClauseSearchWithVectors(string[] args, string query,
        ClauseIndex index, string agentDir, ClauseSearchMode mode, ClauseLayer? layer, int limit)
    {
        if (!TryResolveEmbedding(args, agentDir, "clause search", out var profile, out var key, out string? cfgErr))
            return (null, cfgErr);
        var vectors = ClauseVectorStore.Load(ClauseVectorStore.PathFor(agentDir));
        if (vectors is null)
            return (null, "无 clause-vectors.json（请先 clause embed）");
        string indexHash = ClauseVectorStore.HashIndexFile(ClauseIndexStore.PathFor(agentDir));
        string? invalid = ClauseVectorStore.Validate(vectors, indexHash, profile);
        if (invalid is not null)
        {
            ClauseLog.Write(agentDir, ClauseLogLevel.Warn, "clause search", "search", "vectors-invalid", invalid);
            return (null, invalid);
        }
        float[] qv;
        try
        {
            using var client = (EmbeddingClientFactoryForTests ?? ((p, k) => new EmbeddingClient(p, k)))(profile, key);
            qv = client.EmbedTextsAsync(new[] { query }).GetAwaiter().GetResult()[0];
        }
        catch (EmbeddingException ex)
        {
            ClauseLog.Write(agentDir, ClauseLogLevel.Error, "clause search", "search", "query-embed-failed", ex.Message,
                new { status = ex.Status, requestId = ex.RequestId });
            return (null, $"查询嵌入失败: {ex.Message}");
        }
        var hits = ClauseHybridSearch.Search(index, vectors, query, qv, mode, GetOption(args, "--standard"), layer, limit);
        ClauseLog.Write(agentDir, ClauseLogLevel.Info, "clause search", "search", "ok", $"mode={mode} hits={hits.Count}",
            new { mode = mode.ToString(), hits = hits.Count, limit });
        return (hits, null);
    }
}
