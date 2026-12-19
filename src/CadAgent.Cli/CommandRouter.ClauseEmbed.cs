using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data.Clauses;
using CadAgent.Llm;

namespace CadAgent.Cli;

public static partial class CommandRouter
{
    internal static Func<EmbeddingProfile, string, EmbeddingClient>? EmbeddingClientFactoryForTests;

    /// <summary>clause embed [--profile <name>] [--resume]：切块→批量嵌入→clause-vectors.json（部分失败落盘可续跑）。</summary>
    private static int ClauseEmbed(string[] args, string agentDir, string session, TextWriter stdout, TextWriter stderr)
    {
        // 终审 I2：local-only 硬闸（起手检查，任何请求之前）——嵌入必出境，local-only 项目直接拒绝。
        if (File.Exists(Path.Combine(agentDir, "local-only.txt")))
        {
            ClauseLog.Write(agentDir, ClauseLogLevel.Error, "clause embed", "embed", "local-only",
                "local-only 约束：嵌入需出境，已拒绝");
            stderr.WriteLine("local-only 约束：嵌入需出境，已拒绝（请移除 <agentDir>/local-only.txt，或在允许出境的环境执行 clause embed）");
            return 1;
        }
        string indexPath = ClauseIndexStore.PathFor(agentDir);
        ClauseIndex? index;
        try { index = ClauseIndexStore.Load(indexPath); }
        catch (Exception ex) { stderr.WriteLine($"条款索引损坏: {ex.Message}"); return 1; }
        if (index is null || !File.Exists(indexPath))
        {
            stderr.WriteLine("条款索引未建，请先 clause index 或 clause chm-ingest");
            return 1;
        }
        string indexHash = ClauseVectorStore.HashIndexFile(indexPath);

        if (!TryResolveEmbedding(args, agentDir, "clause embed", out var profile, out var key, out string? cfgErr))
        {
            stderr.WriteLine(cfgErr);
            return 1;
        }

        // resume：同 IndexHash/Model/Dimension 才继承既有向量；坏文件按「无既有向量」全量重嵌（不裸栈退出）
        ClauseVectors? existing = null;
        if (args.Contains("--resume"))
        {
            try { existing = ClauseVectorStore.Load(ClauseVectorStore.PathFor(agentDir)); }
            catch (Exception ex)
            {
                ClauseLog.Write(agentDir, ClauseLogLevel.Warn, "clause embed", "embed", "resume-base-discard",
                    "既有向量文件损坏，按全量重嵌", new { error = ex.GetType().Name });
            }
        }
        var kept = new List<ClauseVector>();
        var have = new HashSet<string>(StringComparer.Ordinal);
        if (existing is not null && existing.IndexHash == indexHash
            && existing.Model == profile.Model && existing.Dimension == profile.Dimension)
            foreach (var v in existing.Vectors) { kept.Add(v); have.Add(v.ClauseId + "|" + v.ChunkIndex + "|" + v.TextHash); }

        var pending = new List<(string ClauseId, int ChunkIndex, string Text, string Hash)>();
        foreach (var e in index.Entries)
        {
            var chunks = ClauseChunker.Chunk(e.Text);
            for (int i = 0; i < chunks.Count; i++)
            {
                string h = ClauseChunker.HashText(chunks[i]);
                if (!have.Contains(e.Id + "|" + i + "|" + h)) pending.Add((e.Id, i, chunks[i], h));
            }
        }

        var produced = new List<ClauseVector>(kept);
        var failed = new List<string>();
        int batches = 0;
        if (pending.Count > 0)
        {
            using var client = (EmbeddingClientFactoryForTests ?? ((p, k) => new EmbeddingClient(p, k)))(profile, key);
            int batchSize = Math.Max(1, profile.BatchSize);
            for (int off = 0; off < pending.Count; off += batchSize)
            {
                var batch = pending.Skip(off).Take(batchSize).ToList();
                batches++;
                try
                {
                    var vecs = client.EmbedTextsAsync(batch.Select(b => b.Text).ToList()).GetAwaiter().GetResult();
                    for (int i = 0; i < batch.Count; i++)
                        produced.Add(new ClauseVector(batch[i].ClauseId, batch[i].ChunkIndex, batch[i].Hash, vecs[i]));
                    ClauseLog.Write(agentDir, ClauseLogLevel.Info, "clause embed", "embed-batch", "ok",
                        $"batch {batches}", new { count = batch.Count });
                }
                catch (Exception ex)
                {
                    var ee = ex as EmbeddingException;
                    ClauseLog.Write(agentDir, ClauseLogLevel.Error, "clause embed", "embed-batch", "batch-failed",
                        ex.Message, new { batch = batches, status = ee?.Status, requestId = ee?.RequestId,
                            ids = batch.Take(5).Select(b => b.ClauseId + "#" + b.ChunkIndex).ToArray() });
                    failed.AddRange(batch.Select(b => b.ClauseId + "#" + b.ChunkIndex));
                }
            }
        }

        try
        {
            ClauseVectorStore.Save(ClauseVectorStore.PathFor(agentDir), new ClauseVectors(
                ClauseVectorStore.Version, profile.Model, profile.Dimension, ClauseChunker.DefaultChunkChars, indexHash, produced));
        }
        catch (Exception ex)
        {
            ClauseLog.Write(agentDir, ClauseLogLevel.Error, "clause embed", "embed", "save-failed", ex.Message);
            stderr.WriteLine($"向量落盘失败: {ex.Message}");
            return 1;
        }

        using (var audit = OpenAudit(agentDir))
        {
            var op = Identity(agentDir).Current;
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "clause", "clause-embed", ClauseVectorStore.PathFor(agentDir),
                JsonSerializer.Serialize(new { vectors = produced.Count, batches, failed = failed.Count, model = profile.Model }),
                "", "", "", ""));
        }
        stdout.WriteLine(JsonSerializer.Serialize(new { vectors = produced.Count, batches, failed = failed.Count, model = profile.Model, dimension = profile.Dimension }, SemanticJsonOpts));
        foreach (var f in failed) stderr.WriteLine($"miss\t{f}");
        return failed.Count == 0 ? 0 : 1;
    }

    /// <summary>嵌入档案+密钥解析（clause embed/search/ask 共用）：--profile（useProfileOption 时）或 ActiveEmbeddingProfileName；
    /// 失败写诊断日志并给出错误文案（不写 stderr：调用方统一输出一次）。返回 true 时 profile/key 保证非空。
    /// ask 传 useProfileOption:false——它的 --profile 归聊天档案（R-5），嵌入走活动嵌入档案。</summary>
    internal static bool TryResolveEmbedding(string[] args, string agentDir, string cmd,
        out EmbeddingProfile profile, out string key, out string? error, bool useProfileOption = true)
    {
        profile = default!; key = default!; error = null;
        var store = LlmConfigStore.Load(Path.Combine(agentDir, "llm-profiles.json"));
        string? name = (useProfileOption ? GetOption(args, "--profile") : null) ?? store.ActiveEmbeddingProfileName;
        var found = name is null ? null
            : store.EmbeddingProfiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (found is null)
        {
            error = "未配置嵌入档案（llm-profiles.json 的 embeddingProfiles + activeEmbeddingProfile，或 --profile <name>）";
            ClauseLog.Write(agentDir, ClauseLogLevel.Error, cmd, "config", "no-embedding-profile", "未配置嵌入档案");
            return false;
        }
        var protector = new DpapiKeyProtector(Path.Combine(agentDir, "keys"));
        string? k = DpapiKeyProtector.ResolveKey(protector, found.Name);
        if (string.IsNullOrEmpty(k))
        {
            error = $"未找到档案 {found.Name} 的密钥（<agentDir>/keys/ 或 CADAGENT_LLM_API_KEY）";
            ClauseLog.Write(agentDir, ClauseLogLevel.Error, cmd, "config", "no-key", "未找到嵌入档案密钥");
            return false;
        }
        profile = found; key = k;
        return true;
    }
}
