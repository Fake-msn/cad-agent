using System.Security.Cryptography;
using System.Text.Json;

namespace CadAgent.PerfBaseline;

/// <summary>语料清单单文件条目：相对路径、字节数、SHA-256（大写十六进制）、mtime。</summary>
internal sealed record CorpusManifestEntry(string RelativePath, long Bytes, string Sha256, DateTime MtimeUtc);

/// <summary>语料清单（spec §2.1）：捕获时间 + 逐文件指纹，用于复制校验与基线 JSON 关联。</summary>
internal sealed record CorpusManifest(DateTime CapturedAtUtc, IReadOnlyList<CorpusManifestEntry> Files);

/// <summary>
/// 语料发现与清单：递归/顶层发现 .dwg/.dxf，跳过 *.working.dxf 侧车，按相对路径（Ordinal）排序；
/// 只读访问语料目录，任何写入仅发生在 --manifest-out 指定路径。
/// </summary>
internal static class Corpus
{
    /// <summary>
    /// 相对路径键归一（spec §7.3）：JSON 中一切相对路径键统一正斜杠，
    /// 跨平台字节稳定（Windows 下 Path.GetRelativePath 返回反斜杠）。
    /// </summary>
    public static string NormalizeRelativePath(string relative) => relative.Replace('\\', '/');

    public static IReadOnlyList<string> Discover(string root, bool recursive)
    {
        var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        return Directory.EnumerateFiles(root, "*", option)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".dwg" or ".dxf")
            .Where(f => !f.EndsWith(".working.dxf", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFullPath)
            .OrderBy(f => NormalizeRelativePath(Path.GetRelativePath(root, f)), StringComparer.Ordinal)
            .ToList();
    }

    public static CorpusManifest BuildManifest(string root, bool recursive)
    {
        var entries = Discover(root, recursive).Select(f =>
        {
            var fi = new FileInfo(f);
            using FileStream fs = File.OpenRead(f);
            return new CorpusManifestEntry(
                NormalizeRelativePath(Path.GetRelativePath(root, f)), fi.Length,
                Convert.ToHexString(SHA256.HashData(fs)), fi.LastWriteTimeUtc);
        }).ToList();
        return new CorpusManifest(DateTime.UtcNow, entries);
    }

    public static void WriteManifest(CorpusManifest manifest, string outPath)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(outPath, JsonSerializer.Serialize(manifest, BaselineJson.Options));
    }
}
