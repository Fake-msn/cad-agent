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
                ["a.dwg"] = new("a", "drawing", 10, 2, 1, 0.1, 2, 3, 33, 4, 5, 6, 7, 8, 9, null),
            });

        var back = JsonSerializer.Deserialize<BaselineFile>(JsonSerializer.Serialize(file))!;

        Assert.Equal("a.dwg", Assert.Single(back.Drawings).Key);
        Assert.Equal(1, back.Drawings["a.dwg"].FrameMs);
    }

    [Fact]
    public void BaselineFile_SerializesWithCamelCaseKeys_AndRoundTrips()
    {
        // spec §7.3：基线 JSON 键必须 camelCase（drawings/frameMs…），且经同配置可完整往返。
        var file = new BaselineFile(1, "m", new DateTime(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc),
            "net8.0", "win", 3, new Dictionary<string, BaselineEntry>
            {
                ["a.dwg"] = new("a", "drawing", 10, 2, 1.5, 0.1, 2, 3, 33, 4, 5, 6, 7, 8, 9, "ABCD"),
            });

        string json = JsonSerializer.Serialize(file, BaselineJson.Options);

        Assert.Contains("\"drawings\"", json);
        Assert.Contains("\"frameMs\"", json);
        Assert.Contains("\"schemaVersion\"", json);
        Assert.Contains("\"hitPerItemMs\"", json);
        Assert.Contains("\"snapshotColdMs\"", json); // 冷快照仅记录列（spec §2.2 判定用暖值 snapshotMs）
        Assert.DoesNotContain("\"Drawings\"", json);
        Assert.DoesNotContain("\"FrameMs\"", json);
        Assert.DoesNotContain("\"SchemaVersion\"", json);

        var back = JsonSerializer.Deserialize<BaselineFile>(json, BaselineJson.Options)!;
        var entry = Assert.Single(back.Drawings).Value;
        Assert.Equal(1, back.SchemaVersion);
        Assert.Equal(1.5, back.Drawings["a.dwg"].FrameMs);
        Assert.Equal(0.1, entry.HitPerItemMs);
        Assert.Equal("ABCD", entry.Sha256);
        Assert.Equal(file.Drawings["a.dwg"], entry);
    }

    // ---- Task1 评审前置：相对路径键归一为正斜杠 + reserialize 先校验后写出 ----

    /// <summary>带反斜杠相对键的历史 summary（--reserialize 迁移输入样例）。</summary>
    private const string LegacyBackslashSummary =
        """
        {"schemaVersion":1,"machineTag":"m","capturedAtUtc":"2026-11-27T00:00:00.1234567Z",
         "framework":"net8","os":"win","samples":3,
         "drawings":{"design\\sub\\a.dwg":{"name":"a.dwg","kind":"drawing","sourceBytes":10,"itemCount":2,
           "frameMs":1.5,"hitPerItemMs":0.25,"refinedMs":2,"snapshotMs":3,"rebuildMs":4,
           "loadMs":5,"buildMs":6,"indexMs":7,"hashMs":8,"memoryMb":9,"sha256":null}}}
        """;

    [Fact]
    public void BuildManifest_KeysUseForwardSlashes()
    {
        Directory.CreateDirectory(Path.Combine(_root, "sub"));
        File.WriteAllText(Path.Combine(_root, "sub", "a.dwg"), "a");
        File.WriteAllText(Path.Combine(_root, "b.dxf"), "b");

        var manifest = Corpus.BuildManifest(_root, recursive: true);

        Assert.Equal(new[] { "b.dxf", "sub/a.dwg" },
            manifest.Files.Select(e => e.RelativePath));
        Assert.All(manifest.Files, e => Assert.DoesNotContain('\\', e.RelativePath));
    }

    [Fact]
    public void ReadSummary_NormalizesBackslashKeys_AndRejectsInvalid()
    {
        var file = BaselineJson.ReadSummary(LegacyBackslashSummary, "test");

        Assert.Equal("design/sub/a.dwg", Assert.Single(file.Drawings).Key);
        Assert.Equal(1.5, file.Drawings["design/sub/a.dwg"].FrameMs);

        // schemaVersion 非 1 → 拒绝
        Assert.Throws<InvalidOperationException>(() => BaselineJson.ReadSummary(
            LegacyBackslashSummary.Replace("\"schemaVersion\":1", "\"schemaVersion\":2"), "test"));
        // drawings 为 null → 拒绝
        Assert.Throws<InvalidOperationException>(() => BaselineJson.ReadSummary(
            """{"schemaVersion":1,"machineTag":"m","capturedAtUtc":"2026-11-27T00:00:00Z","framework":"f","os":"o","samples":3,"drawings":null}""",
            "test"));
        // 空键 → 拒绝
        Assert.Throws<InvalidOperationException>(() => BaselineJson.ReadSummary(
            LegacyBackslashSummary.Replace("design\\\\sub\\\\a.dwg", ""), "test"));
    }

    [Fact]
    public void Reserialize_NormalizesKeys_InPlace_ValuesPreserved()
    {
        string file = Path.Combine(_root, "summary.json");
        File.WriteAllText(file, LegacyBackslashSummary);

        Program.Reserialize(file, file); // 同路径原地重写

        string outText = File.ReadAllText(file);
        Assert.DoesNotContain("\\\\", outText); // JSON 文本中不再有反斜杠转义
        var back = BaselineJson.ReadSummary(outText, file);
        var entry = Assert.Single(back.Drawings).Value;
        Assert.Equal("design/sub/a.dwg", back.Drawings.Keys.First());
        Assert.Equal(1.5, entry.FrameMs);
        Assert.Equal(0.25, entry.HitPerItemMs);
        Assert.Equal(9, entry.MemoryMb);
        Assert.Equal(new DateTime(2026, 11, 27, 0, 0, 0, 123, DateTimeKind.Utc).AddTicks(4567),
            back.CapturedAtUtc);
    }

    [Fact]
    public void Reserialize_ManifestShape_NormalizesRelativePaths()
    {
        string file = Path.Combine(_root, "manifest.json");
        File.WriteAllText(file,
            """
            {"capturedAtUtc":"2026-11-27T00:00:00.0000000Z","files":[
              {"relativePath":"design\\a.dwg","bytes":3,"sha256":"AA","mtimeUtc":"2026-11-27T00:00:01.0000000Z"}]}
            """);

        Program.Reserialize(file, file);

        var manifest = BaselineJson.ReadManifest(File.ReadAllText(file), file);
        Assert.Equal("design/a.dwg", Assert.Single(manifest.Files).RelativePath);
        Assert.Equal("AA", manifest.Files[0].Sha256);
    }

    [Fact]
    public void Reserialize_MalformedJson_ThrowsJsonException_AndLeavesOutputUntouched()
    {
        string infile = Path.Combine(_root, "bad.json");
        string outfile = Path.Combine(_root, "out.json");
        File.WriteAllText(infile, "not json at all {{{");
        File.WriteAllText(outfile, "SENTINEL-KEEP-ME");
        Assert.IsAssignableFrom<JsonException>(Record.Exception(() => Program.Reserialize(infile, outfile)));
        Assert.Equal("SENTINEL-KEEP-ME", File.ReadAllText(outfile));
    }

    [Theory]
    [InlineData("{\"schemaVersion\":9,\"drawings\":{}}")]  // schemaVersion 不符
    [InlineData("{\"schemaVersion\":1,\"machineTag\":\"m\",\"capturedAtUtc\":\"2026-11-27T00:00:00Z\",\"framework\":\"f\",\"os\":\"o\",\"samples\":3,\"drawings\":null}")] // drawings 缺失
    [InlineData("{\"schemaVersion\":1,\"machineTag\":\"m\",\"capturedAtUtc\":\"2026-11-27T00:00:00Z\",\"framework\":\"f\",\"os\":\"o\",\"samples\":3,\"drawings\":{\"\":{\"name\":\"x\",\"kind\":\"drawing\",\"sourceBytes\":1,\"itemCount\":1,\"frameMs\":1,\"hitPerItemMs\":1,\"refinedMs\":1,\"snapshotMs\":1,\"rebuildMs\":1,\"loadMs\":1,\"buildMs\":1,\"indexMs\":1,\"hashMs\":1,\"memoryMb\":1,\"sha256\":null}}}")] // 空键
    [InlineData("{\"files\":[null]}")] // null 清单条目
    [InlineData("{\"files\":[{\"relativePath\":\"a\\\\b.dwg\",\"bytes\":1,\"sha256\":\"AA\"},{\"relativePath\":\"a/b.dwg\",\"bytes\":1,\"sha256\":\"AA\"}]}")] // 归一后碰撞
    [InlineData("{\"machineTag\":\"m\",\"capturedAtUtc\":\"2026-11-27T00:00:00Z\",\"framework\":\"f\",\"os\":\"o\",\"samples\":3,\"drawings\":{\"a.dwg\":{\"kind\":\"drawing\",\"sourceBytes\":1,\"itemCount\":1,\"frameMs\":1,\"hitPerItemMs\":1,\"refinedMs\":1,\"snapshotMs\":1,\"rebuildMs\":1,\"loadMs\":1,\"buildMs\":1,\"indexMs\":1,\"hashMs\":1,\"memoryMb\":1,\"sha256\":null}}}")] // 缺必填 schemaVersion
    public void Reserialize_InvalidShape_ThrowsInvalidOperation_AndLeavesOutputUntouched(string badInput)
    {
        string infile = Path.Combine(_root, "bad.json");
        string outfile = Path.Combine(_root, "out.json");
        File.WriteAllText(infile, badInput);
        File.WriteAllText(outfile, "SENTINEL-KEEP-ME");

        Assert.Throws<InvalidOperationException>(() => Program.Reserialize(infile, outfile));

        Assert.Equal("SENTINEL-KEEP-ME", File.ReadAllText(outfile));
    }
}
