namespace CadAgent.View.Tests;

/// <summary>
/// 项3泛化 Task 6：语料定位（spec §8：`CADAGENT_GENERALIZATION_CORPUS` 环境变量优先，
/// 缺省 `outputs/perf-baseline/corpus`）。语料不存在 → <see cref="Resolve"/> 返回 null、
/// <see cref="Drawings"/> 返回空表——语料 gated 测试据空表**静默返回**（等价 Skip，不
/// Assert.Fail，CI 无语料仍全绿、无新增 skip 计数）。
/// 与 CadAgent.Data.Tests 同名 helper 有意保持逐字一致（跨测试程序集不能共享 internal，
/// 差异即缺陷——两处同改）。
/// </summary>
internal static class CorpusTestLocator
{
    public static string? Resolve()
    {
        string? env = Environment.GetEnvironmentVariable("CADAGENT_GENERALIZATION_CORPUS");
        string path = env ?? Path.Combine(FindRepoRoot(), "outputs", "perf-baseline", "corpus");
        return Directory.Exists(path) ? path : null;
    }

    /// <summary>仓库根（含 CadAgent.sln 的目录）；找不到回落程序集目录。</summary>
    public static string RepoRoot => FindRepoRoot();

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CadAgent.sln"))) dir = dir.Parent;
        return dir?.FullName ?? AppContext.BaseDirectory;
    }

    /// <summary>语料 .dwg 全列表（存在时按相对路径 ordinal 排序；不存在→空）。</summary>
    public static IReadOnlyList<string> Drawings() =>
        Resolve() is { } root
            ? Directory.EnumerateFiles(root, "*.dwg", SearchOption.AllDirectories)
                .OrderBy(f => Path.GetRelativePath(root, f), StringComparer.Ordinal).ToList()
            : Array.Empty<string>();
}
