using System.Text.Json;

namespace CadAgent.Data.Tests.Tarch;

public sealed record TarchGoldenSample(
    string Handle, string? DxfClass, string? TarchKind, int? RawBytesLen,
    string? Label, IReadOnlyList<string> TextItems);

public sealed record TarchGolden(
    string Name, int MatchedTotal, bool Truncated, IReadOnlyList<TarchGoldenSample> Samples)
{
    private static readonly JsonSerializerOptions Opts = new() { PropertyNameCaseInsensitive = true };

    public static TarchGolden Load(string name)
    {
        var path = Path.Combine(RepoRoot(), "tests", "fixtures", "tarch-golden", name + ".json");
        return JsonSerializer.Deserialize<TarchGolden>(File.ReadAllText(path), Opts)
            ?? throw new InvalidDataException("golden fixture empty: " + name);
    }

    public static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CadAgent.sln"))) dir = dir.Parent;
        return dir?.FullName ?? AppContext.BaseDirectory;
    }
}

/// <summary>本机标本定位（不入库；缺失返回 null 由 SkippableFact Skip）。</summary>
public static class TarchSpecimens
{
    private static string? Exists(params string[] rel)
    {
        var p = Path.Combine(new[] { TarchGolden.RepoRoot() }.Concat(rel).ToArray());
        return File.Exists(p) ? p : null;
    }

    public static string? ElecTdbe01() => Exists("outputs", "specimens", "elec-tdbe", "elec-tdbe-01.dwg");
    public static string? ElecTdbe02() => Exists("outputs", "specimens", "elec-tdbe", "elec-tdbe-02.dwg");
    public static string? ArchS1() => Exists("outputs", "spike-xindu", "drawings", "arch", "1114-建施-低碳中心+洗车房__t8_t8_t8.dwg");
    public static string? ArchS2() => Exists("outputs", "spike-xindu", "drawings", "arch", "20240927-建筑-总平面图_t8.dwg");
    public static string? ArchS3() => Exists("outputs", "spike-xindu", "drawings", "arch", "20241031-建筑-公交停车楼-平面图_t8.dwg");
}
