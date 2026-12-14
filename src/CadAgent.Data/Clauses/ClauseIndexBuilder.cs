using System.Security.Cryptography;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

/// <summary>
/// 切片#7：索引构建。仓库层 standards-src（extraction-*.md 已核验 + MinerU_*.json 原始）与项目层
/// clauses-src（说明书）→ 条款记录；源哈希键 "{tier}:{fileName}"；条目确定性排序；两源皆缺→拒建空索引。
/// </summary>
public static class ClauseIndexBuilder
{
    public static ClauseIndex Build(string repoStandardsDir, string projectClausesDir)
    {
        bool repoExists = Directory.Exists(repoStandardsDir);
        bool projExists = Directory.Exists(projectClausesDir);
        if (!repoExists && !projExists)
            throw new InvalidOperationException(
                "未找到条文源（standards-src 与 clauses-src 均不存在），不建空索引");

        var entries = new List<ClauseRecord>();
        var skipped = new List<string>();
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);

        if (repoExists)
        {
            foreach (var path in Directory.EnumerateFiles(repoStandardsDir, "extraction-*.md")
                         .OrderBy(p => p, StringComparer.Ordinal))
            {
                string name = Path.GetFileName(path);
                hashes[$"repo:{name}"] = HashFile(path);
                var r = ExtractionMdSegmenter.Segment(File.ReadAllText(path), $"standards-src/{name}");
                entries.AddRange(r.Entries);
                skipped.AddRange(r.Skipped);
            }
            foreach (var path in Directory.EnumerateFiles(repoStandardsDir, "MinerU_*.json")
                         .OrderBy(p => p, StringComparer.Ordinal))
            {
                string name = Path.GetFileName(path);
                hashes[$"repo:{name}"] = HashFile(path);
                var r = MinerUJsonSegmenter.Segment(File.ReadAllText(path), $"standards-src/{name}");
                entries.AddRange(r.Entries);
                skipped.AddRange(r.Skipped);
            }
        }
        if (projExists)
        {
            foreach (var path in Directory.EnumerateFiles(projectClausesDir, "*.md")
                         .OrderBy(p => p, StringComparer.Ordinal))
            {
                string name = Path.GetFileName(path);
                hashes[$"project:{name}"] = HashFile(path);
                var r = ManualDocSegmenter.Segment(File.ReadAllText(path), $"clauses-src/{name}");
                entries.AddRange(r.Entries);
                skipped.AddRange(r.Skipped);
            }
        }

        var marked = ClauseDuplicateMarker.Mark(entries)
            .OrderBy(e => e.StandardKey, StringComparer.Ordinal)
            .ThenBy(e => e.Clause, StringComparer.Ordinal)
            .ThenBy(e => e.Layer.ToString(), StringComparer.Ordinal)
            .ThenBy(e => e.SourceFile, StringComparer.Ordinal)
            .ToList();
        return new ClauseIndex(marked, hashes, skipped);
    }

    /// <summary>当前源文件哈希（stale 判据）；与 Build 同口径。</summary>
    public static IReadOnlyDictionary<string, string> HashSources(string repoStandardsDir, string projectClausesDir)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Directory.Exists(repoStandardsDir))
        {
            foreach (var path in Directory.EnumerateFiles(repoStandardsDir, "extraction-*.md")
                         .Concat(Directory.EnumerateFiles(repoStandardsDir, "MinerU_*.json"))
                         .OrderBy(p => p, StringComparer.Ordinal))
                hashes[$"repo:{Path.GetFileName(path)}"] = HashFile(path);
        }
        if (Directory.Exists(projectClausesDir))
        {
            foreach (var path in Directory.EnumerateFiles(projectClausesDir, "*.md")
                         .OrderBy(p => p, StringComparer.Ordinal))
                hashes[$"project:{Path.GetFileName(path)}"] = HashFile(path);
        }
        return hashes;
    }

    private static string HashFile(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
}
