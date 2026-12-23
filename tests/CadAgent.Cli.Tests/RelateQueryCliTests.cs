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
