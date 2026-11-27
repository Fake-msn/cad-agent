namespace CadAgent.Data.Tests;

/// <summary>
/// 项3泛化 Task 6：语料定位（spec §8：`CADAGENT_GENERALIZATION_CORPUS` 环境变量优先，
/// 缺省 `outputs/perf-baseline/corpus`）。语料不存在 → null/空表，语料 gated 测试静默返回
/// （等价 Skip，CI 不新增失败/skip）。
/// 与 CadAgent.View.Tests 同名 helper 逐字一致（跨测试程序集不能共享 internal，两测试项目
/// 互不能引用→有意双份；差异即缺陷——两处同改）。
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
