using System.Text.Json;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

public sealed record ClauseIndexLoad(ClauseIndex? Index, string? Error);

/// <summary>
/// 切片#7：派生索引存取。原子写（tmp+GUID+Move，失败清 tmp）；Load 缺文件→null、损坏→抛；
/// Current 把「未建/损坏/源缺失/stale」统一成 Error（调用方一律拒用并提示 clause index）。
/// </summary>
public static class ClauseIndexStore
{
    public const string FileName = "clause-index.json";

    public static string PathFor(string agentDir) => Path.Combine(agentDir, FileName);

    public static void Save(string path, ClauseIndex index)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);   // 裸文件名/根路径不抛
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(index));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    public static ClauseIndex? Load(string path)
    {
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<ClauseIndex>(File.ReadAllText(path))
               ?? throw new InvalidDataException($"条款索引为空或无法解析: {path}");
    }

    public static ClauseIndexLoad Current(string agentDir, string repoStandardsDir, string projectClausesDir)
    {
        if (!Directory.Exists(repoStandardsDir) && !Directory.Exists(projectClausesDir))
            return new ClauseIndexLoad(null, "未找到条文源（standards-src 与 clauses-src 均不存在）");

        ClauseIndex? index;
        try { index = Load(PathFor(agentDir)); }
        catch (Exception ex) { return new ClauseIndexLoad(null, $"条款索引损坏: {ex.Message}"); }
        if (index is null) return new ClauseIndexLoad(null, "条款索引未建，请先 clause index");

        var current = ClauseIndexBuilder.HashSources(repoStandardsDir, projectClausesDir, ChmSourceStore.Load(agentDir));
        if (current.Count != index.SourceHashes.Count ||
            current.Any(kv => !index.SourceHashes.TryGetValue(kv.Key, out var old) ||
                              !string.Equals(old, kv.Value, StringComparison.Ordinal)))
            return new ClauseIndexLoad(null, "条款索引已过期（源文件已变化），请重新 clause index");

        return new ClauseIndexLoad(index, null);
    }
}
