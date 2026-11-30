using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CadAgent.View.Tests;

public sealed class CorpusTestLocatorTests
{
    [Fact]
    public void EnsureValid_MissingManifest_FailsClosed()
    {
        using var corpus = new SyntheticCorpus(writeManifest: false);
        var error = Assert.Throws<InvalidDataException>(() => CorpusTestLocator.EnsureValid(corpus.Root));
        Assert.Contains("manifest missing", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(11)]
    [InlineData(13)]
    public void EnsureValid_ManifestEntryCountNot12_FailsClosed(int count)
    {
        using var corpus = new SyntheticCorpus();
        corpus.WriteManifest(count);
        var error = Assert.Throws<InvalidDataException>(() => CorpusTestLocator.EnsureValid(corpus.Root));
        Assert.Contains("exactly 12", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnsureValid_DuplicateRelativePath_FailsClosed()
    {
        using var corpus = new SyntheticCorpus();
        JsonArray files = corpus.ManifestFiles()!;
        files[1]!["relativePath"] = files[0]!["relativePath"]!.GetValue<string>();
        corpus.WriteManifest(files);
        var error = Assert.Throws<InvalidDataException>(() => CorpusTestLocator.EnsureValid(corpus.Root));
        Assert.Contains("invalid/duplicate", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnsureValid_RelativePathOutsideRoot_FailsClosed()
    {
        using var corpus = new SyntheticCorpus();
        JsonArray files = corpus.ManifestFiles()!;
        files[0]!["relativePath"] = "../outside.dwg";
        corpus.WriteManifest(files);
        var error = Assert.Throws<InvalidDataException>(() => CorpusTestLocator.EnsureValid(corpus.Root));
        Assert.Contains("outside root", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EnsureValid_WrongFileLength_FailsClosed()
    {
        using var corpus = new SyntheticCorpus();
        JsonArray files = corpus.ManifestFiles()!;
        files[0]!["bytes"] = files[0]!["bytes"]!.GetValue<long>() + 1;
        corpus.WriteManifest(files);
        var error = Assert.Throws<InvalidDataException>(() => CorpusTestLocator.EnsureValid(corpus.Root));
        Assert.Contains("length mismatch", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EnsureValid_WrongSha256_FailsClosed()
    {
        using var corpus = new SyntheticCorpus();
        JsonArray files = corpus.ManifestFiles()!;
        files[0]!["sha256"] = new string('0', 64);
        corpus.WriteManifest(files);
        var error = Assert.Throws<InvalidDataException>(() => CorpusTestLocator.EnsureValid(corpus.Root));
        Assert.Contains("SHA-256 mismatch", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void EnsureValid_ValidRoot_PassesAndLists12Drawings()
    {
        using var corpus = new SyntheticCorpus();
        Assert.True(CorpusTestLocator.EnsureValid(corpus.Root));
        Assert.Equal(12, CorpusTestLocator.Drawings(corpus.Root).Count);
    }

    [Fact]
    public void EnsureValid_TrailingSeparatorUsesSameNormalizedRoot()
    {
        using var corpus = new SyntheticCorpus();
        Assert.True(CorpusTestLocator.EnsureValid(corpus.Root + Path.DirectorySeparatorChar));
        Assert.Equal(12, CorpusTestLocator.Drawings(corpus.Root + Path.DirectorySeparatorChar).Count);
    }

    [Fact]
    public void EnsureValid_ActualDrawingCountMismatch_FailsClosed()
    {
        using var corpus = new SyntheticCorpus();
        File.Delete(Path.Combine(corpus.Root, "drawing-00.dwg"));
        var error = Assert.Throws<InvalidDataException>(() => CorpusTestLocator.EnsureValid(corpus.Root));
        Assert.Contains("expected exactly 12", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnsureValid_DifferentRoots_KeepLazyValidationIndependent()
    {
        using var invalid = new SyntheticCorpus(writeManifest: false);
        using var first = new SyntheticCorpus(seed: 1);
        using var second = new SyntheticCorpus(seed: 2);
        Assert.Throws<InvalidDataException>(() => CorpusTestLocator.EnsureValid(invalid.Root));
        Assert.True(CorpusTestLocator.EnsureValid(first.Root));
        Assert.True(CorpusTestLocator.EnsureValid(second.Root));
        Assert.Equal(12, CorpusTestLocator.Drawings(first.Root).Count);
        Assert.Equal(12, CorpusTestLocator.Drawings(second.Root).Count);
    }

    private sealed class SyntheticCorpus : IDisposable
    {
        private readonly byte[][] _contents = new byte[12][];

        public SyntheticCorpus(bool writeManifest = true, int seed = 0)
        {
            Root = Path.Combine(Path.GetTempPath(), "corpus-locator-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            for (int i = 0; i < 12; i++)
            {
                _contents[i] = System.Text.Encoding.UTF8.GetBytes($"dummy corpus {seed}/{i}");
                File.WriteAllBytes(Path.Combine(Root, $"drawing-{i:00}.dwg"), _contents[i]);
            }
            if (writeManifest) WriteManifest();
        }

        public string Root { get; }

        public JsonArray ManifestFiles()
        {
            using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Root, "manifest.json")));
            return json.RootElement.GetProperty("files").Deserialize<JsonArray>()!;
        }

        public void WriteManifest(int? count = null)
        {
            var files = new JsonArray();
            int n = count ?? 12;
            for (int i = 0; i < n; i++)
            {
                int source = Math.Min(i, 11);
                files.Add(new JsonObject
                {
                    ["relativePath"] = $"drawing-{source:00}.dwg",
                    ["bytes"] = _contents[source].Length,
                    ["sha256"] = Convert.ToHexString(SHA256.HashData(_contents[source])),
                });
            }
            WriteManifest(files);
        }

        public void WriteManifest(JsonArray files) => File.WriteAllText(Path.Combine(Root, "manifest.json"),
            new JsonObject { ["files"] = files }.ToJsonString());

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); }
            catch (IOException ex) { Console.WriteLine($"WARN temp cleanup failed: {Root}: {ex.GetType().Name}: {ex.Message}"); }
        }
    }
}
