using System.Text.Json;

namespace CadAgent.Data.Clauses;

/// <summary>CHM 入库输入（解包树 + 原 CHM 路径用于哈希）。</summary>
public sealed record ChmIngestInput(string UnpackDir, string ChmPath);

/// <summary>chm-source.json（&lt;agentDir&gt;）：记 CHM 路径供 HashSources 重算 stale（R-2 裁定）。</summary>
public static class ChmSourceStore
{
    public const string FileName = "chm-source.json";
    public static string PathFor(string agentDir) => Path.Combine(agentDir, FileName);

    public static void Save(string agentDir, string chmPath)
    {
        Directory.CreateDirectory(agentDir);
        File.WriteAllText(PathFor(agentDir), JsonSerializer.Serialize(new { chmPath }));
    }

    public static string? Load(string agentDir)
    {
        try
        {
            string p = PathFor(agentDir);
            if (!File.Exists(p)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(p));
            return doc.RootElement.TryGetProperty("chmPath", out var v) ? v.GetString() : null;
        }
        catch { return null; }
    }
}
