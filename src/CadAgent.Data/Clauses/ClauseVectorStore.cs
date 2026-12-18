using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

public sealed record ClauseVector(string ClauseId, int ChunkIndex, string TextHash, float[] Vector);

/// <summary>派生向量文件（spec §4）：无时间戳；IndexHash=clause-index.json 文件字节 SHA256；stale/模型维度守卫。</summary>
public sealed record ClauseVectors(int Version, string Model, int Dimension, int ChunkChars, string IndexHash, IReadOnlyList<ClauseVector> Vectors);

public static class ClauseVectorStore
{
    public const string FileName = "clause-vectors.json";
    public const int Version = 1;

    public static string PathFor(string agentDir) => Path.Combine(agentDir, FileName);

    public static string HashIndexFile(string indexPath) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(indexPath))).ToLowerInvariant();

    public static void Save(string path, ClauseVectors vectors)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(tmp, JsonSerializer.Serialize(vectors)); File.Move(tmp, path, overwrite: true); }
        catch { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } throw; }
    }

    public static ClauseVectors? Load(string path)
    {
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<ClauseVectors>(File.ReadAllText(path))
               ?? throw new InvalidDataException("向量文件为空或无法解析");
    }

    /// <summary>null=通过；否则返回拒用原因（spec §7）。</summary>
    public static string? Validate(ClauseVectors v, string indexHash, EmbeddingProfile profile)
    {
        if (!string.Equals(v.IndexHash, indexHash, StringComparison.Ordinal))
            return "向量索引已过期（clause-index 已变化），请重新 clause embed";
        if (!string.Equals(v.Model, profile.Model, StringComparison.Ordinal) || v.Dimension != profile.Dimension)
            return $"向量与档案不符（{v.Model}/{v.Dimension} vs {profile.Model}/{profile.Dimension}），请重新 clause embed";
        return null;
    }
}

/// <summary>R-3：按 maxChars(=800) 上限切块，优先换行处断、不重叠；超长单行硬切；不丢字。</summary>
public static class ClauseChunker
{
    public const int DefaultChunkChars = 800;

    public static IReadOnlyList<string> Chunk(string text, int maxChars = DefaultChunkChars)
    {
        if (text.Length <= maxChars) return new[] { text };
        var chunks = new List<string>();
        var cur = new StringBuilder();
        foreach (var line in text.Split('\n'))
        {
            if (line.Length > maxChars)
            {
                if (cur.Length > 0) { chunks.Add(cur.ToString()); cur.Clear(); }
                for (int i = 0; i < line.Length; i += maxChars)
                    chunks.Add(line.Substring(i, Math.Min(maxChars, line.Length - i)));
                continue;
            }
            if (cur.Length > 0 && cur.Length + 1 + line.Length > maxChars) { chunks.Add(cur.ToString()); cur.Clear(); }
            if (cur.Length > 0) cur.Append('\n');
            cur.Append(line);
        }
        if (cur.Length > 0) chunks.Add(cur.ToString());
        return chunks;
    }

    public static string HashText(string text) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
}
