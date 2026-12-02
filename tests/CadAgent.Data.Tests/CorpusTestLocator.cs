using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;

namespace CadAgent.Data.Tests;

/// <summary>
/// 项3泛化语料定位。根目录缺失由测试入口显式 Skip；根目录存在则必须通过 manifest
/// 的 12 图、长度与 SHA-256 校验，拒绝把部分/污染语料当作完整语料执行。
/// </summary>
internal static class CorpusTestLocator
{
    private const int ExpectedDrawingCount = 12;
    private static readonly ConcurrentDictionary<string, Lazy<bool>> Validations = new(StringComparer.OrdinalIgnoreCase);

    public static string? Resolve()
    {
        string? env = Environment.GetEnvironmentVariable("CADAGENT_GENERALIZATION_CORPUS");
        string path = env ?? Path.Combine(FindRepoRoot(), "outputs", "perf-baseline", "corpus");
        return Directory.Exists(path) ? Path.GetFullPath(path) : null;
    }

    public static bool Exists
    {
        get
        {
            string? root = Resolve();
            return root is not null && EnsureValid(root);
        }
    }

    public static string RepoRoot => FindRepoRoot();

    /// <summary>每个根目录每进程至多校验一次（Lazy 同时缓存校验异常）。无根目录时返回 true，由调用方先判定缺失。</summary>
    public static bool EnsureValid() => Resolve() is not { } root || EnsureValid(root);

    /// <summary>显式根目录校验入口；Lazy 缓存以完整路径为键，测试之间不共享校验结果。</summary>
    internal static bool EnsureValid(string root) => Validation(NormalizeRoot(root)).Value;

    private static Lazy<bool> Validation(string root) => Validations.GetOrAdd(NormalizeRoot(root),
        static r => new(() => Validate(r)));

    private static string NormalizeRoot(string root) => Path.GetFullPath(root)
        .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool Validate(string root)
    {
        string manifestPath = Path.Combine(root, "manifest.json");
        if (!File.Exists(manifestPath))
            throw new InvalidDataException($"Corpus manifest missing: {manifestPath}; refusing partial corpus (expected {ExpectedDrawingCount} DWG entries).");

        using var document = JsonDocument.Parse(File.ReadAllText(manifestPath));
        JsonElement files = document.RootElement.GetProperty("files");
        if (files.ValueKind != JsonValueKind.Array || files.GetArrayLength() != ExpectedDrawingCount)
            throw new InvalidDataException($"Corpus manifest must contain exactly {ExpectedDrawingCount} DWG entries: {manifestPath}");

        var expected = new Dictionary<string, (long Bytes, string Sha256)>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonElement entry in files.EnumerateArray())
        {
            string? relative = entry.GetProperty("relativePath").GetString();
            long bytes = entry.GetProperty("bytes").GetInt64();
            string? sha = entry.GetProperty("sha256").GetString();
            if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || !relative.EndsWith(".dwg", StringComparison.OrdinalIgnoreCase)
                || bytes <= 0 || string.IsNullOrWhiteSpace(sha) || sha.Length != 64
                || !expected.TryAdd(relative.Replace('\\', '/'), (bytes, sha)))
                throw new InvalidDataException($"Corpus manifest contains invalid/duplicate DWG entry: {relative ?? "<null>"}.");
        }

        string[] actual = Directory.EnumerateFiles(root, "*.dwg", SearchOption.AllDirectories).ToArray();
        if (actual.Length != ExpectedDrawingCount)
            throw new InvalidDataException($"Corpus contains {actual.Length} DWG files, expected exactly {ExpectedDrawingCount}: {root}");
        foreach ((string relative, (long bytes, string sha)) in expected)
        {
            string path = Path.GetFullPath(Path.Combine(root, relative));
            if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
                throw new InvalidDataException($"Corpus manifest drawing missing or outside root: {relative}");
            var info = new FileInfo(path);
            if (info.Length != bytes)
                throw new InvalidDataException($"Corpus drawing length mismatch: {relative} (expected {bytes}, actual {info.Length}).");
            using var stream = File.OpenRead(path);
            string actualSha = Convert.ToHexString(SHA256.HashData(stream));
            if (!actualSha.Equals(sha, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Corpus drawing SHA-256 mismatch: {relative} (expected {sha}, actual {actualSha}).");
        }
        return true;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CadAgent.sln"))) dir = dir.Parent;
        return dir?.FullName ?? AppContext.BaseDirectory;
    }

    /// <summary>校验通过后按相对路径 ordinal 排序；根目录缺失返回空表（测试入口必须先 Skip）。</summary>
    public static IReadOnlyList<string> Drawings()
    {
        if (Resolve() is not { } root || !EnsureValid()) return Array.Empty<string>();
        return Drawings(root);
    }

    internal static IReadOnlyList<string> Drawings(string root)
    {
        string fullRoot = NormalizeRoot(root);
        if (!EnsureValid(fullRoot)) return Array.Empty<string>();
        return Directory.EnumerateFiles(fullRoot, "*.dwg", SearchOption.AllDirectories)
            .OrderBy(f => Path.GetRelativePath(fullRoot, f), StringComparer.Ordinal).ToList();
    }
}
