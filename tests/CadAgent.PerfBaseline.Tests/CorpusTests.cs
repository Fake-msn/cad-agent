using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CadAgent.PerfBaseline;
using Xunit;

namespace CadAgent.PerfBaseline.Tests;

public class CorpusTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "corpus-tests-" + Guid.NewGuid().ToString("N"));
    public CorpusTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void Discover_SortsByRelativePath_AndSkipsWorkingSidecars()
    {
        Directory.CreateDirectory(Path.Combine(_root, "b"));
        File.WriteAllText(Path.Combine(_root, "b", "z.dwg"), "z");
        File.WriteAllText(Path.Combine(_root, "a.dwg"), "a");
        File.WriteAllText(Path.Combine(_root, "a.dwg.working.dxf"), "w");

        var files = Corpus.Discover(_root, recursive: true);

        Assert.Equal(new[] { "a.dwg", Path.Combine("b", "z.dwg") },
            files.Select(f => Path.GetRelativePath(_root, f)));
    }

    [Fact]
    public void Discover_NonRecursive_IgnoresSubdirectories()
    {
        Directory.CreateDirectory(Path.Combine(_root, "sub"));
        File.WriteAllText(Path.Combine(_root, "sub", "x.dwg"), "x");
        File.WriteAllText(Path.Combine(_root, "top.dxf"), "t");

        var files = Corpus.Discover(_root, recursive: false);

        Assert.Single(files);
        Assert.EndsWith("top.dxf", files[0]);
    }

    [Fact]
    public void Manifest_RecordsSha256AndLength()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("hello corpus");
        string p = Path.Combine(_root, "hello.dwg");
        File.WriteAllBytes(p, bytes);

        var manifest = Corpus.BuildManifest(_root, recursive: false);
        var e = Assert.Single(manifest.Files);

        Assert.Equal("hello.dwg", e.RelativePath);
        Assert.Equal(bytes.Length, e.Bytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), e.Sha256);
    }

    [Fact]
    public void BaselineFile_RoundTripsThroughJson()
    {
        var file = new BaselineFile(1, "m", new DateTime(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc),
            "net8.0", "win", 3, new Dictionary<string, BaselineEntry>
            {
                ["a.dwg"] = new("a", "drawing", 10, 2, 1, 0.1, 2, 3, 4, 5, 6, 7, 8, 9, null),
            });

        var back = JsonSerializer.Deserialize<BaselineFile>(JsonSerializer.Serialize(file))!;

        Assert.Equal("a.dwg", Assert.Single(back.Drawings).Key);
        Assert.Equal(1, back.Drawings["a.dwg"].FrameMs);
    }
}
