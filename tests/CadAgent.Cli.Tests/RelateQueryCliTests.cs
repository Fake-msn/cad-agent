using System.Text.Json;
using CadAgent.Cli;
using CadAgent.Core;
using CadAgent.Data.Relations;

namespace CadAgent.Cli.Tests;

public class RelateQueryCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("relate-q-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private void Seed()
    {
        var agent = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(Path.Combine(agent, "relations"));
        var hashes = RelationStore.ComputeSourceHashes(agent, null, new List<string>());
        var f = new RelationFacts(1, "a.dwg", hashes,
            new[]
            {
                new ComponentFact("comp:S0:H1", "H1", "S0", SemanticClass.Lighting, "照明配电箱", "AL1", 100, 100, Provenance.LayerInference, 0.8, "照明层"),
                new ComponentFact("comp:S0:H2", "H2", "S0", SemanticClass.Equipment, "无名", null, 200, 100, Provenance.LayerInference, 0.8, "设备"),
            },
            new[] { new SystemEdge("rel-sys:S0:H1", "comp:S0:H1", "lighting", "lighting/codePrefix/AL", Provenance.RuleInference, 0.95, "m") },
            new[] { new RoomEdge("rel-room:S0:H1", "comp:S0:H1", "R1", "变配电室", true, 1.0, "pip") },
            new[] { new FloorEdge("rel-floor:S0:H1", "comp:S0:H1", "S0", "floor:1", 1, FloorKind.Upper, 0.95, "e") },
            Array.Empty<RelationAmbiguity>(),
            new RelationResiduals(new[] { "comp:S0:H2" }, new[] { "comp:S0:H2" }, new[] { "comp:S0:H2" }),
            Array.Empty<string>());
        RelationStore.Save(RelationStore.PathFor(agent), f);
    }

    [Fact]
    public void List_BySystem_Json_ReturnsRow()
    {
        Seed();
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "list", "--system", "lighting", "--json", "--project", _dir }, sw, ew);
        Assert.Equal(0, rc);
        using var d = JsonDocument.Parse(sw.ToString());
        Assert.Equal(1, d.RootElement.GetProperty("count").GetInt32());
        Assert.Equal("AL1", d.RootElement.GetProperty("rows")[0].GetProperty("code").GetString());
    }

    [Fact]
    public void List_NoHit_Exit2()
    {
        Seed();
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "list", "--system", "fire", "--project", _dir }, sw, ew);
        Assert.Equal(2, rc);
    }

    [Fact]
    public void Room_And_System_ShowRowsWithCount()
    {
        Seed();
        var sw = new StringWriter(); var ew = new StringWriter();
        Assert.Equal(0, CommandRouter.Run(new[] { "relate", "room", "R1", "--project", _dir }, sw, ew));
        Assert.Contains("变配电室", sw.ToString());
        Assert.Contains("计数: 1", sw.ToString());
        sw = new StringWriter(); ew = new StringWriter();
        Assert.Equal(0, CommandRouter.Run(new[] { "relate", "system", "lighting", "--project", _dir }, sw, ew));
        Assert.Contains("计数: 1", sw.ToString());
    }

    [Fact]
    public void Show_Detail_And_Unknown_Exit2()
    {
        Seed();
        var sw = new StringWriter(); var ew = new StringWriter();
        Assert.Equal(0, CommandRouter.Run(new[] { "relate", "show", "comp:S0:H1", "--project", _dir }, sw, ew));
        Assert.Contains("lighting", sw.ToString());
        Assert.Contains("R1", sw.ToString());
        sw = new StringWriter(); ew = new StringWriter();
        Assert.Equal(2, CommandRouter.Run(new[] { "relate", "show", "nope", "--project", _dir }, sw, ew));
    }

    /// <summary>楼层过滤夹具：H1 在 1 层、H2 在 2 层（各带 FloorEdge），供命中/排除行配对断言。</summary>
    private void SeedTwoFloors()
    {
        var agent = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(Path.Combine(agent, "relations"));
        var hashes = RelationStore.ComputeSourceHashes(agent, null, new List<string>());
        var f = new RelationFacts(1, "a.dwg", hashes,
            new[]
            {
                new ComponentFact("comp:S0:H1", "H1", "S0", SemanticClass.Lighting, "一层箱", "AL1", 100, 100, Provenance.LayerInference, 0.8, "照明层"),
                new ComponentFact("comp:S0:H2", "H2", "S0", SemanticClass.Lighting, "二层箱", "AL2", 200, 100, Provenance.LayerInference, 0.8, "照明层"),
            },
            Array.Empty<SystemEdge>(),
            Array.Empty<RoomEdge>(),
            new[]
            {
                new FloorEdge("rel-floor:S0:H1", "comp:S0:H1", "S0", "floor:1", 1, FloorKind.Upper, 0.95, "e"),
                new FloorEdge("rel-floor:S0:H2", "comp:S0:H2", "S0", "floor:2", 2, FloorKind.Upper, 0.95, "e"),
            },
            Array.Empty<RelationAmbiguity>(),
            new RelationResiduals(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>()),
            Array.Empty<string>());
        RelationStore.Save(RelationStore.PathFor(agent), f);
    }

    /// <summary>I2①：--class 过滤——命中行（Lighting）保留、排除行（Equipment）不出现。</summary>
    [Fact]
    public void List_ByClass_IncludesMatchingClass_ExcludesOthers()
    {
        Seed();
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "list", "--class", "Lighting", "--project", _dir }, sw, ew);
        Assert.Equal(0, rc);
        Assert.Contains("comp:S0:H1", sw.ToString());
        Assert.DoesNotContain("comp:S0:H2", sw.ToString());
    }

    /// <summary>I2②：--floor 过滤——按楼层命中/排除行配对（1 层命中 H1 排除 H2；2 层反之）。</summary>
    [Fact]
    public void List_ByFloor_IncludesMatchingFloor_ExcludesOthers()
    {
        SeedTwoFloors();
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "list", "--floor", "1", "--project", _dir }, sw, ew);
        Assert.Equal(0, rc);
        Assert.Contains("comp:S0:H1", sw.ToString());
        Assert.DoesNotContain("comp:S0:H2", sw.ToString());

        sw = new StringWriter(); ew = new StringWriter();
        rc = CommandRouter.Run(new[] { "relate", "list", "--floor", "2", "--project", _dir }, sw, ew);
        Assert.Equal(0, rc);
        Assert.Contains("comp:S0:H2", sw.ToString());
        Assert.DoesNotContain("comp:S0:H1", sw.ToString());
    }

    /// <summary>I2③：--floor 非整数 → exit 1 + 参数错误文案。</summary>
    [Fact]
    public void List_FloorNotInteger_ExitOne()
    {
        Seed();
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "list", "--floor", "abc", "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("--floor 不是整数", ew.ToString());
    }

    /// <summary>I7：relations.json 损坏 → CLI exit 1 干净文案（InvalidDataException 前缀
    /// 「relations.json 无法解析」经 LoadRelationsOrFail 面出为「relations.json 损坏」，无堆栈）。</summary>
    [Fact]
    public void List_CorruptRelationsJson_ExitOne_CleanMessage_NoStack()
    {
        var agent = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(Path.Combine(agent, "relations"));
        File.WriteAllText(RelationStore.PathFor(agent), "{");
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "list", "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("relations.json 损坏", ew.ToString());
        Assert.Contains("relations.json 无法解析", ew.ToString());   // Load_CorruptFile 文案前缀
        Assert.DoesNotContain("   at ", ew.ToString());             // 干净文案：无堆栈追踪
    }

    [Fact]
    public void Stale_SourceChanged_Exit1()
    {
        Seed();
        File.WriteAllText(Path.Combine(_dir, ".cadagent", "semantic.json"), "{\"changed\":1}");
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "list", "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("过期", ew.ToString());
    }
}
