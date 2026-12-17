using CadAgent.Core;

namespace CadAgent.Core.Tests;

public class ArchRulesTests
{
    private const string Sample = """
version: 1
routes:
  - { pattern: "A-WALL", target: wall }
  - { pattern: "HT-A-*", target: ignore }
roomKeywords:
  - { keyword: "变配电", function: electricalRoom, electricalRelevant: true }
""";

    [Fact]
    public void LoadYaml_ParsesRoutesAndKeywords()
    {
        var set = ArchRuleLoader.LoadYaml(Sample);
        Assert.Equal(2, set.Routes.Count);
        Assert.Equal(ArchRouteTarget.Wall, set.Routes[0].Target);
        Assert.False(set.Routes[0].IsGlob);
        Assert.True(set.Routes[1].IsGlob);
        Assert.Single(set.RoomKeywords);
        Assert.True(set.RoomKeywords[0].ElectricalRelevant);
    }

    [Fact]
    public void Match_ExactBeatsGlob_AndIsCaseInsensitive()
    {
        var set = ArchRuleLoader.LoadYaml(Sample);
        Assert.Equal(ArchRouteTarget.Wall, ArchRuleMatcher.Match(set, "a-wall")!.Target);
        Assert.Equal(ArchRouteTarget.Ignore, ArchRuleMatcher.Match(set, "HT-A-Door")!.Target);
        Assert.Null(ArchRuleMatcher.Match(set, "RANDOM_LAYER"));
    }

    [Fact]
    public void LoadYaml_RejectsUnknownTargetAndNumericTargetAndEmptyPattern()
    {
        Assert.Throws<InvalidRuleException>(() => ArchRuleLoader.LoadYaml("routes:\n  - { pattern: X, target: bogus }"));
        Assert.Throws<InvalidRuleException>(() => ArchRuleLoader.LoadYaml("routes:\n  - { pattern: X, target: 3 }"));
        Assert.Throws<InvalidRuleException>(() => ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"\", target: wall }"));
    }

    [Fact]
    public void Merge_KeepsOverrideFirst_ForExactThenGlob()
    {
        var baseSet = ArchRuleLoader.LoadYaml(Sample);
        var over = ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"HT-A-Door\", target: door }");
        var merged = ArchRuleSet.Merge(new[] { over, baseSet });
        Assert.Equal(ArchRouteTarget.Door, ArchRuleMatcher.Match(merged, "HT-A-Door")!.Target);
        Assert.Equal(ArchRouteTarget.Wall, ArchRuleMatcher.Match(merged, "A-WALL")!.Target);
    }

    [Fact]
    public void LoadDefault_ReadsEmbeddedTable_AndCoversReconLayers()
    {
        var set = ArchRuleLoader.LoadDefault();
        Assert.NotEmpty(set.Routes);
        foreach (var layer in new[] { "A-WALL", "A-CURTWALL", "A-STAIR", "A-EVTR", "AXIS", "A-ANN0-ELEV", "A-SPACE", "面积计算", "0-0-BORD" })
            Assert.NotNull(ArchRuleMatcher.Match(set, layer));
    }

    [Fact]
    public void Load_MissingExplicitRules_GoesToWarnings_NotSilent()
    {
        var warnings = new List<string>();
        var set = ArchRuleSources.Load(Directory.GetCurrentDirectory(), Path.Combine(Path.GetTempPath(), "definitely-missing-arch-rules.yaml"), warnings);
        Assert.Contains(warnings, w => w.Contains("--rules 文件不存在"));
        Assert.NotEmpty(set.Routes);   // 回退内置默认表
    }
}
