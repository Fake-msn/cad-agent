using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CadAgent.Core;

namespace CadAgent.Data.Relations;

/// <summary>relations.json 序列化（同 ArchInfoJson 的 camelCase/枚举字符串/WhenWritingNull，另加中文不转义（改进））。</summary>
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
        RelationFacts? f;
        try { f = RelationJson.Deserialize(File.ReadAllText(path)); }
        catch (JsonException ex) { throw new InvalidDataException($"relations.json 无法解析: {ex.Message}"); }
        if (f is null
            || f.SourceHashes is null || f.Components is null || f.SystemEdges is null || f.RoomEdges is null
            || f.FloorEdges is null || f.Ambiguities is null || f.Residuals is null || f.Warnings is null)
            throw new InvalidDataException("relations.json 为空或无法解析");
        return f;
    }

    public static string Sha256Hex(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    /// <summary>当前源哈希（stale 比较基准）：semantic / archinfo（无则 &lt;absent&gt;）/ rules = 规则层原文拼接哈希（解析失败层亦计入，保守误报 stale）。</summary>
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

    public const string StaleMessage = "关系事实已过期，请重新 relate extract";

    public static string? CheckStale(RelationFacts facts, IReadOnlyDictionary<string, string> current)
    {
        if (facts.SourceHashes.Count != current.Count) return StaleMessage;
        foreach (var kv in current)
            if (!facts.SourceHashes.TryGetValue(kv.Key, out var old) || !string.Equals(old, kv.Value, StringComparison.Ordinal))
                return StaleMessage;
        return null;
    }
}
