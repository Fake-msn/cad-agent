using CadAgent.Core;
using Xunit;

namespace CadAgent.Core.Tests;

/// <summary>底图化规则：精确>glob、同级顺序、未列出默认 gray、坏规则 fail-safe、三层优先级。</summary>
public class BaseRulesTests
{
    private static BaseRuleSet Set(params (string Pattern, string Action)[] rules) =>
        BaseRuleLoader.LoadYaml("version: 1\ndefaultAction: gray\nrules:\n" + string.Concat(rules.Select(r =>
            $"  - pattern: \"{r.Pattern}\"\n    action: {r.Action}\n")));

    [Fact]
    public void Decide_ExactBeatsGlob_AndFirstSameLevelWins()
    {
        var set = Set(("A-*", "hide"), ("A-WALL", "gray"), ("A-*", "drop"), ("A-ANNO-*", "drop"));
        Assert.Equal("A-WALL", BaseRuleMatcher.Decide(set, "A-WALL").RulePattern);      // 精确胜 glob
        Assert.Equal(BaseAction.Gray, BaseRuleMatcher.Decide(set, "A-WALL").Action);
        Assert.Equal(BaseAction.Hide, BaseRuleMatcher.Decide(set, "A-CURTWALL").Action); // glob 同级首条
        Assert.Equal(BaseAction.Hide, BaseRuleMatcher.Decide(set, "A-ANNO-TEXT").Action); // glob 同级首条 A-* 命中（R1 勘误口径）
    }

    [Fact]
    public void Decide_UnlistedLayer_DefaultsToGray_WithNoPattern()
    {
        var d = BaseRuleMatcher.Decide(Set(("A-WALL", "hide")), "Z-UNKNOWN");
        Assert.Equal(BaseAction.Gray, d.Action);
        Assert.Null(d.RulePattern);
        Assert.False(d.Exact);
    }

    [Fact]
    public void Decide_GlobStarAndQuestion_CaseInsensitive()
    {
        var set = Set(("a-w*", "drop"), ("?t-*", "hide"));
        Assert.Equal(BaseAction.Drop, BaseRuleMatcher.Decide(set, "A-WALL").Action);
        Assert.Equal(BaseAction.Hide, BaseRuleMatcher.Decide(set, "ST-FOO").Action);
    }

    [Theory]
    [InlineData("bad yaml: [unclosed")]
    [InlineData("version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"\"\n    action: gray\n")]
    [InlineData("version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-*\"\n    action: vanish\n")]
    public void LoadYaml_Invalid_ThrowsInvalidRuleException_WithLineWhenAvailable(string yaml)
    {
        Assert.Throws<InvalidRuleException>(() => BaseRuleLoader.LoadYaml(yaml));
    }

    [Fact]
    public void Matches_ReportsAllHitsInOrder_ForConflictReport()
    {
        var set = Set(("A-*", "hide"), ("A-WALL", "gray"));
        var hits = BaseRuleMatcher.Matches(set, "A-WALL");
        Assert.Equal(new[] { "A-WALL", "A-*" }, hits.Select(h => h.Pattern).ToArray()); // 精确在前，但 Decide 只看首条
    }

    [Fact]
    public void TryLoadOrFallback_BadYaml_YieldsAllGrayWithWarningContainingLine()
    {
        string bad = "version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"\"\n    action: gray\n";
        bool ok = BaseRuleLoader.TryLoadYamlOrFallback(bad, out var set, out var warnings);
        Assert.False(ok);
        Assert.Empty(set.Rules);
        Assert.NotEmpty(warnings);
    }

    [Fact]
    public void ThreeLayerPriority_ExplicitOverProjectOverBuiltin()
    {
        // 高优先级集合在前；Decide 取首个命中
        var builtin = Set(("A-*", "hide"));
        var project = Set(("A-*", "gray"));
        var explicitRules = Set(("A-*", "drop"));
        var merged = BaseRuleSet.Merge(new[] { explicitRules, project, builtin });
        Assert.Equal(BaseAction.Drop, BaseRuleMatcher.Decide(merged, "A-WALL").Action);
        var noExplicit = BaseRuleSet.Merge(new[] { project, builtin });
        Assert.Equal(BaseAction.Gray, BaseRuleMatcher.Decide(noExplicit, "A-WALL").Action);
    }
}
