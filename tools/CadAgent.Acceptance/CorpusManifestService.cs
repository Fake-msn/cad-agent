using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CadAgent.Acceptance;

public static class CorpusManifestService
{
    private const int ManifestSchemaVersion = 2;
    private const int ExpectedFileCount = 12;
    private const string ManifestFileName = "manifest.json";

    private static readonly string[] Roles = { "design", "structure", "plumbing" };
    private static readonly IReadOnlyDictionary<string, int> ExpectedRoleCounts =
        new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["design"] = 4,
            ["structure"] = 6,
            ["plumbing"] = 2
        };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    public static CorpusManifest Create(string root, string corpusId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(corpusId);
        string fullRoot = Path.GetFullPath(root);
        return Create(fullRoot, corpusId, Path.Combine(fullRoot, ManifestFileName));
    }

    internal static CorpusManifest Create(string root, string corpusId, string manifestPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(corpusId);
        string fullRoot = Path.GetFullPath(root);
        EnsureDirectory(fullRoot, "corpus root");

        var files = new List<CorpusManifestFile>();
        foreach (string role in Roles)
        {
            string roleDirectory = Path.Combine(fullRoot, role);
            EnsureDirectory(roleDirectory, role);
            foreach (string path in Directory.EnumerateFiles(roleDirectory, "*.dwg", SearchOption.TopDirectoryOnly))
            {
                EnsureRegularFile(path);
                string relativePath = ToRelativePath(fullRoot, path);
                var file = new FileInfo(path);
                files.Add(new CorpusManifestFile(
                    relativePath,
                    file.Length,
                    Sha256File(path),
                    role,
                    Required: true));
            }
        }

        var knownPaths = new HashSet<string>(files.Select(file => file.RelativePath), StringComparer.OrdinalIgnoreCase);
        EnsureNoAdditionalDwgFiles(fullRoot, knownPaths);

        var roleCounts = files.GroupBy(file => file.Role, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
        EnsureExactRoleCounts(roleCounts);
        if (files.Count != ExpectedFileCount)
        {
            throw new InvalidDataException($"corpus 必须恰有 {ExpectedFileCount} 个 DWG 文件。");
        }

        var manifest = new CorpusManifest(
            ManifestSchemaVersion,
            corpusId,
            ExpectedFileCount,
            new Dictionary<string, int>(ExpectedRoleCounts, StringComparer.Ordinal),
            files.OrderBy(file => file.RelativePath, StringComparer.Ordinal).ToArray());
        WriteAtomically(Path.GetFullPath(manifestPath), manifest);
        return manifest;
    }

    public static CorpusManifest Verify(string manifestPath, string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        try
        {
            string fullRoot = Path.GetFullPath(root);
            string fullManifestPath = Path.GetFullPath(manifestPath);
            EnsureDirectory(fullRoot, "corpus root");
            EnsureRegularFile(fullManifestPath);
            EnsureNoReparsePoints(fullRoot);

            CorpusManifest manifest = JsonSerializer.Deserialize<CorpusManifest>(
                    File.ReadAllText(fullManifestPath), JsonOptions)
                ?? throw new InvalidDataException("manifest 不得为 null。");
            ValidateManifest(manifest);

            foreach (string role in Roles)
            {
                EnsureDirectory(Path.Combine(fullRoot, role), role);
            }

            string[] actualPaths = Directory.EnumerateFiles(fullRoot, "*.dwg", SearchOption.AllDirectories)
                .Select(path => ToRelativePath(fullRoot, path))
                .ToArray();
            var actualSet = new HashSet<string>(actualPaths, StringComparer.OrdinalIgnoreCase);
            var manifestSet = new HashSet<string>(
                manifest.Files.Select(file => file.RelativePath), StringComparer.OrdinalIgnoreCase);
            if (actualPaths.Length != ExpectedFileCount
                || actualSet.Count != ExpectedFileCount
                || !actualSet.SetEquals(manifestSet))
            {
                throw new InvalidDataException("实际 DWG 文件集合与 manifest 不一致。");
            }

            foreach (CorpusManifestFile file in manifest.Files)
            {
                string path = Path.Combine(fullRoot, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
                EnsureRegularFile(path);
                var info = new FileInfo(path);
                if (info.Length != file.Bytes)
                {
                    throw new InvalidDataException($"文件长度不匹配：{file.RelativePath}");
                }

                string sha256 = Sha256File(path);
                if (!string.Equals(sha256, file.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"文件 SHA-256 不匹配：{file.RelativePath}");
                }
            }

            return manifest;
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("manifest JSON 非法。", ex);
        }
        catch (IOException ex)
        {
            throw new InvalidDataException("无法读取 corpus 或 manifest。", ex);
        }
        catch (UnauthorizedAccessException ex)
        {
            throw new InvalidDataException("无法访问 corpus 或 manifest。", ex);
        }
    }

    public static string Sha256File(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void ValidateManifest(CorpusManifest manifest)
    {
        if (manifest.SchemaVersion != ManifestSchemaVersion)
        {
            throw new InvalidDataException("manifest schemaVersion 必须为 2。");
        }

        if (string.IsNullOrWhiteSpace(manifest.CorpusId))
        {
            throw new InvalidDataException("manifest corpusId 不得为空。");
        }

        if (manifest.ExpectedFileCount != ExpectedFileCount || manifest.Files is null || manifest.Files.Count != ExpectedFileCount)
        {
            throw new InvalidDataException($"manifest 必须恰有 {ExpectedFileCount} 个文件条目。");
        }

        if (manifest.RoleCounts is null || manifest.RoleCounts.Count != Roles.Length)
        {
            throw new InvalidDataException("manifest roleCounts 非法。");
        }

        foreach ((string role, int expected) in ExpectedRoleCounts)
        {
            if (!manifest.RoleCounts.TryGetValue(role, out int actual) || actual != expected)
            {
                throw new InvalidDataException($"manifest 角色计数必须为 {role}={expected}。");
            }
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var actualRoleCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (CorpusManifestFile? file in manifest.Files)
        {
            if (file is null)
            {
                throw new InvalidDataException("manifest files 不得包含 null。");
            }

            string role = ValidateRelativePath(file.RelativePath);
            if (!string.Equals(file.Role, role, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"文件角色与路径不一致：{file.RelativePath}");
            }

            if (!file.Required)
            {
                throw new InvalidDataException("本切片要求所有 manifest 文件均为 required=true。");
            }

            if (file.Bytes < 0 || !IsSha256(file.Sha256))
            {
                throw new InvalidDataException($"文件元数据非法：{file.RelativePath}");
            }

            if (!seen.Add(file.RelativePath))
            {
                throw new InvalidDataException($"manifest 相对路径重复：{file.RelativePath}");
            }

            actualRoleCounts[role] = actualRoleCounts.GetValueOrDefault(role) + 1;
        }

        EnsureExactRoleCounts(actualRoleCounts);
    }

    private static string ValidateRelativePath(string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)
            || relativePath.IndexOf('\\') >= 0
            || Path.IsPathRooted(relativePath))
        {
            throw new InvalidDataException("manifest 相对路径非法。");
        }

        string[] segments = relativePath.Split('/');
        if (segments.Length != 2
            || segments.Any(string.IsNullOrEmpty)
            || segments.Any(segment => segment is "." or ".."))
        {
            throw new InvalidDataException("manifest 相对路径必须为 role/file.dwg。");
        }

        if (!Roles.Contains(segments[0], StringComparer.Ordinal))
        {
            throw new InvalidDataException("manifest 文件角色非法。");
        }

        if (!string.Equals(Path.GetExtension(segments[1]), ".dwg", StringComparison.OrdinalIgnoreCase)
            || segments[1].IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new InvalidDataException("manifest 文件必须为合法 .dwg 文件名。");
        }

        return segments[0];
    }

    private static void EnsureExactRoleCounts(IReadOnlyDictionary<string, int> roleCounts)
    {
        if (roleCounts.Count != Roles.Length)
        {
            throw new InvalidDataException("corpus 角色目录或文件计数非法。");
        }

        foreach ((string role, int expected) in ExpectedRoleCounts)
        {
            if (!roleCounts.TryGetValue(role, out int actual) || actual != expected)
            {
                throw new InvalidDataException($"corpus 角色计数必须为 {role}={expected}。");
            }
        }
    }

    private static void EnsureNoAdditionalDwgFiles(string root, HashSet<string> knownPaths)
    {
        Walk(root);

        void Walk(string directory)
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                FileAttributes attributes = File.GetAttributes(entry);
                bool isDirectory = (attributes & FileAttributes.Directory) != 0;
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    if (!isDirectory)
                    {
                        throw new InvalidDataException("corpus 文件不得为 reparse point。");
                    }

                    continue;
                }

                if (isDirectory)
                {
                    Walk(entry);
                }
                else if (string.Equals(Path.GetExtension(entry), ".dwg", StringComparison.OrdinalIgnoreCase)
                         && !knownPaths.Contains(ToRelativePath(root, entry)))
                {
                    throw new InvalidDataException("corpus 包含 manifest 之外的 DWG 文件。");
                }
            }
        }
    }

    private static void EnsureNoReparsePoints(string root)
    {
        var pending = new Stack<string>();
        pending.Push(root);
        while (pending.TryPop(out string? directory))
        {
            foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
            {
                FileAttributes attributes = File.GetAttributes(entry);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidDataException("corpus 不得包含 reparse point。");
                }

                if ((attributes & FileAttributes.Directory) != 0)
                {
                    pending.Push(entry);
                }
            }
        }
    }

    private static void EnsureDirectory(string path, string label)
    {
        if (!Directory.Exists(path))
        {
            throw new InvalidDataException($"缺少目录：{label}");
        }

        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException($"目录不得为 reparse point：{label}");
        }
    }

    private static void EnsureRegularFile(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new InvalidDataException("缺少文件。");
        }

        if ((info.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException("文件不得为 reparse point。");
        }
    }

    private static bool IsSha256(string? value)
    {
        if (value is null || value.Length != 64)
        {
            return false;
        }

        foreach (char c in value)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }

    private static string ToRelativePath(string root, string path)
        => Path.GetRelativePath(root, path).Replace('\\', '/');

    private static void WriteAtomically(string manifestPath, CorpusManifest manifest)
    {
        string? parent = Path.GetDirectoryName(manifestPath);
        if (string.IsNullOrEmpty(parent))
        {
            throw new InvalidDataException("manifest 输出目录非法。");
        }

        Directory.CreateDirectory(parent);
        string temporaryPath = manifestPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            string json = JsonSerializer.Serialize(manifest, JsonOptions);
            File.WriteAllText(temporaryPath, json, new UTF8Encoding(false));
            File.Move(temporaryPath, manifestPath, overwrite: false);
        }
        catch
        {
            DeleteTemporaryFile(temporaryPath);
            throw;
        }
    }

    private static void DeleteTemporaryFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
