using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CadAgent.Core;

namespace CadAgent.Data.Relations;

/// <summary>relations.json 序列化（沿 ArchInfoJson 口径：camelCase + 枚举字符串 + WhenWritingNull + 中文不转义）。</summary>
public static class RelationJson
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize(RelationFacts facts) => JsonSerializer.Serialize(facts, Opts);

    public static RelationFacts? Deserialize(string json) => JsonSerializer.Deserialize<RelationFacts>(json, Opts);
}

/// <summary>relations.json / relations-report.md 落盘 + 源哈希 stale 守卫。</summary>
public static class RelationStore
{
    public const string FileName = "relations.json";
    public const string ReportFileName = "relations-report.md";
    public static string DirFor(string agentDir) => Path.Combine(agentDir, "relations");
    public static string PathFor(string agentDir) => Path.Combine(DirFor(agentDir), FileName);
    public static string ReportPathFor(string agentDir) => Path.Combine(DirFor(agentDir), ReportFileName);

    public static void Save(string path, RelationFacts facts)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(tmp, RelationJson.Serialize(facts)); File.Move(tmp, path, overwrite: true); }
        catch { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } throw; }
    }

    public static RelationFacts? Load(string path)
    {
        if (!File.Exists(path)) return null;
        var f = RelationJson.Deserialize(File.ReadAllText(path));
        if (f is null) throw new InvalidDataException("relations.json 为空或无法解析");
        return f;
    }

    public static string Sha256Hex(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    /// <summary>当前源哈希（stale 比较基准）：semantic / archinfo（无则 &lt;absent&gt;）/ rules（生效规则 sha256）。</summary>
    public static Dictionary<string, string> ComputeSourceHashes(string agentDir, string? rulesPath, List<string> warnings)
    {
        string semanticPath = Path.Combine(agentDir, "semantic.json");
        string archPath = Path.Combine(agentDir, "archinfo", "arch-info.json");
        RelationRuleSources.Load(agentDir, rulesPath, warnings, out string rulesHash);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["semantic"] = File.Exists(semanticPath) ? Sha256Hex(semanticPath) : "<absent>",
            ["archinfo"] = File.Exists(archPath) ? Sha256Hex(archPath) : "<absent>",
            ["rules"] = rulesHash,
        };
    }

    public static string? CheckStale(RelationFacts facts, IReadOnlyDictionary<string, string> current)
    {
        if (facts.SourceHashes.Count != current.Count) return "关系事实已过期，请重新 relate extract";
        foreach (var kv in current)
            if (!facts.SourceHashes.TryGetValue(kv.Key, out var old) || !string.Equals(old, kv.Value, StringComparison.Ordinal))
                return "关系事实已过期，请重新 relate extract";
        return null;
    }
}
