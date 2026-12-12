using System.Text.Json;
using System.Text.Json.Serialization;

namespace CadAgent.Core;

/// <summary>跨 DWG 聚合 schema 预留（切片#6 D6-1）：仅记录 + 读写器，**无跑批命令**。</summary>
public static class ProjectAggregateStore
{
    private static readonly JsonSerializerOptions Opts = new()
    { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };

    public static ProjectAggregate Load(string path)
    {
        if (!File.Exists(path))
            return new ProjectAggregate(Array.Empty<ProjectAggregateEntry>(), DateTimeOffset.UtcNow);
        try
        {
            return JsonSerializer.Deserialize<ProjectAggregate>(File.ReadAllText(path), Opts)
                   ?? new ProjectAggregate(Array.Empty<ProjectAggregateEntry>(), DateTimeOffset.UtcNow);
        }
        catch (Exception)
        {
            // 损坏文件→不崩、视为未录入（与 building.json 同口径）；本读写器无审计通道，静默空聚合。
            return new ProjectAggregate(Array.Empty<ProjectAggregateEntry>(), DateTimeOffset.UtcNow);
        }
    }

    public static void Save(string path, ProjectAggregate agg)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(agg, Opts));
        File.Move(tmp, path, overwrite: true);
    }
}
