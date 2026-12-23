using CadAgent.Core;
using CadAgent.Data.Relations;

namespace CadAgent.Data.Tests;

public class RelationStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "relstore-" + Guid.NewGuid().ToString("N"));
    public RelationStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static RelationFacts Sample() => new(1, "a.dwg",
        new Dictionary<string, string> { ["semantic"] = "s1", ["archinfo"] = "<absent>", ["rules"] = "r1" },
        new[] { new ComponentFact("comp:S0:H1", "H1", "S0", SemanticClass.Lighting, "照明配电箱", "AL1", 100, 100, Provenance.LayerInference, 0.8, "照明层") },
        new[] { new SystemEdge("rel-sys:S0:H1", "comp:S0:H1", "lighting", "lighting/codePrefix/AL", Provenance.RuleInference, 0.95, "matched:lighting/codePrefix/AL") },
        new[] { new RoomEdge("rel-room:S0:H1", "comp:S0:H1", "R1", "变配电室", true, 1.0, "point-in-polygon(confirmed=true)") },
        new[] { new FloorEdge("rel-floor:S0:H1", "comp:S0:H1", "S0", "floor:1", 1, FloorKind.Upper, 0.95, "图名") },
        Array.Empty<RelationAmbiguity>(),
        new RelationResiduals(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>()),
        Array.Empty<string>());

    [Fact]
    public void Json_RoundTrip_IsCamelCase_EnumString_AndNoTimestamps()
    {
        string json = RelationJson.Serialize(Sample());
        Assert.Contains("\"drawingName\": \"a.dwg\"", json);
        Assert.Contains("\"class\": \"Lighting\"", json);
        Assert.Contains("\"照明配电箱\"", json); // 中文不转义
        Assert.DoesNotContain("Timestamp", json);
        var back = RelationJson.Deserialize(json)!;
        Assert.Equal("comp:S0:H1", back.Components[0].FactId);
        Assert.Equal("lighting", back.SystemEdges[0].System);
        Assert.Equal(FloorKind.Upper, back.FloorEdges[0].Kind);

        var noName = Sample() with
        {
            RoomEdges = new[] { new RoomEdge("rel-room:S0:H1", "comp:S0:H1", "R1", null, true, 1.0, "point-in-polygon(confirmed=true)") },
        };
        Assert.DoesNotContain("\"roomName\"", RelationJson.Serialize(noName)); // WhenWritingNull
    }

    [Fact]
    public void Store_SaveLoad_RoundTrip_AndReport_NoAbsolutePath()
    {
        string path = RelationStore.PathFor(Path.Combine(_dir, ".cadagent"));
        RelationStore.Save(path, Sample());
        var back = RelationStore.Load(path)!;
        Assert.Single(back.Components);
        string md = RelationReport.Render(back, "a.dwg");
        Assert.Contains("a.dwg", md);
        Assert.Contains("lighting", md);
        Assert.Contains("变配电室", md);
        Assert.DoesNotMatch(@"[A-Za-z]:[\\/]", md);
        // I-2：报告尾「## 源哈希」段——三键 kv（与 RelationStore.ComputeSourceHashes 口径一致）。
        Assert.Contains("## 源哈希", md);
        Assert.Contains("- semantic: s1", md);
        Assert.Contains("- archinfo: <absent>", md);
        Assert.Contains("- rules: r1", md);
        // 缺失键显示 <absent>（不猜不隐）。
        var missing = Sample() with { SourceHashes = new Dictionary<string, string> { ["semantic"] = "s1" } };
        string md2 = RelationReport.Render(missing, "a.dwg");
        Assert.Contains("- archinfo: <absent>", md2);
        Assert.Contains("- rules: <absent>", md2);
    }

    [Fact]
    public void ComputeSourceHashes_And_CheckStale()
    {
        string agent = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(agent);
        File.WriteAllText(Path.Combine(agent, "semantic.json"), "{}");
        var w = new List<string>();
        var h = RelationStore.ComputeSourceHashes(agent, null, w);
        Assert.Equal("semantic", h.First(kv => kv.Value == RelationStore.Sha256Hex(Path.Combine(agent, "semantic.json"))).Key);
        Assert.Equal("<absent>", h["archinfo"]);

        var facts = Sample() with { SourceHashes = h };
        Assert.Null(RelationStore.CheckStale(facts, h));

        // 键集变化（Count 不等）→ StaleMessage
        var fewerKeys = Sample() with { SourceHashes = new Dictionary<string, string> { ["semantic"] = "s1" } };
        Assert.Equal(RelationStore.StaleMessage, RelationStore.CheckStale(fewerKeys, h));

        File.WriteAllText(Path.Combine(agent, "semantic.json"), "{\"x\":1}");
        var h2 = RelationStore.ComputeSourceHashes(agent, null, w);
        Assert.Equal(RelationStore.StaleMessage, RelationStore.CheckStale(facts, h2));
    }

    [Fact]
    public void Load_CorruptFile_ThrowsInvalidDataException()
    {
        string path = Path.Combine(_dir, "relations.json");
        File.WriteAllText(path, "{");
        var ex = Assert.Throws<InvalidDataException>(() => RelationStore.Load(path));
        Assert.StartsWith("relations.json 无法解析", ex.Message);
    }

    [Fact]
    public void Load_EmptyShell_ThrowsInvalidDataException()
    {
        string path = Path.Combine(_dir, "relations.json");
        File.WriteAllText(path, "{}");
        Assert.Throws<InvalidDataException>(() => RelationStore.Load(path));
    }

    [Fact]
    public void Load_MissingFile_ReturnsNull()
    {
        Assert.Null(RelationStore.Load(Path.Combine(_dir, "no-such-relations.json")));
    }

    [Fact]
    public void Report_FloorNumbers_SortNumeric_NotStringOrder()
    {
        // I6：楼层 1/2/10/11 按数值序渲染 1,2,10,11——字符串 Ordinal 序会成 1,10,11,2；
        // 输入乱序（11,1,10,2）也不得按插入序。钉 i2 < i10（字符串序下恰好相反）。
        var facts = Sample() with
        {
            FloorEdges = new[]
            {
                new FloorEdge("rel-floor:S0:H1:11", "comp:S0:H1", "S0", "floor:11", 11, FloorKind.Upper, 0.95, "e"),
                new FloorEdge("rel-floor:S0:H1:1", "comp:S0:H1", "S0", "floor:1", 1, FloorKind.Upper, 0.95, "e"),
                new FloorEdge("rel-floor:S0:H1:10", "comp:S0:H1", "S0", "floor:10", 10, FloorKind.Upper, 0.95, "e"),
                new FloorEdge("rel-floor:S0:H1:2", "comp:S0:H1", "S0", "floor:2", 2, FloorKind.Upper, 0.95, "e"),
            },
        };
        string md = RelationReport.Render(facts, "a.dwg");
        int sectionStart = md.IndexOf("## 按楼层", StringComparison.Ordinal);
        int sectionEnd = md.IndexOf("## 歧义", StringComparison.Ordinal);
        Assert.True(sectionStart >= 0 && sectionEnd > sectionStart, "报告缺「## 按楼层」段");
        string section = md[sectionStart..sectionEnd];
        int i1 = section.IndexOf("\n| 1 |", StringComparison.Ordinal);
        int i2 = section.IndexOf("\n| 2 |", StringComparison.Ordinal);
        int i10 = section.IndexOf("\n| 10 |", StringComparison.Ordinal);
        int i11 = section.IndexOf("\n| 11 |", StringComparison.Ordinal);
        Assert.True(i1 >= 0 && i2 >= 0 && i10 >= 0 && i11 >= 0, "楼层行缺失");
        Assert.True(i1 < i2 && i2 < i10 && i10 < i11,
            $"楼层行非数值序（要求 1,2,10,11）: 1@{i1} 2@{i2} 10@{i10} 11@{i11}");
    }

    [Fact]
    public void Report_MdEscapesPipe_InTableCells()
    {
        // I6：Markdown 表格单元 | → \| 脱义（房间名/RoomId/系统码），表格不被竖线切断。
        var facts = Sample() with
        {
            SystemEdges = new[] { new SystemEdge("rel-sys:S0:H1", "comp:S0:H1", "pow|er", "r", Provenance.RuleInference, 0.95, "m") },
            RoomEdges = new[] { new RoomEdge("rel-room:S0:H1", "comp:S0:H1", "R|1", "A|B 房", true, 1.0, "pip") },
        };
        string md = RelationReport.Render(facts, "a.dwg");
        Assert.Contains(@"A\|B 房 (R\|1)", md);
        Assert.Contains(@"pow\|er", md);
        Assert.DoesNotContain("A|B 房", md);   // 原文竖线不得裸奔
    }
}
