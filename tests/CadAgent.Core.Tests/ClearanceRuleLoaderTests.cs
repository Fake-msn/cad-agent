using CadAgent.Core;

namespace CadAgent.Core.Tests;

public class ClearanceRuleLoaderTests
{
    private const string ValidYaml = @"
id: clr-test
source:
  standard: project-local
  clause: slice-1-default
  excerpt: 测试用默认净距，非规范条文
  verification: pending-original
modal: 应
force: recommended
severity: medium
check:
  type: clearance
  params:
    minMm: 300
    targets:
      - Wall
      - Column
    kind: ""*""
suggestion: 微调挪位
";

    [Fact]
    public void LoadYaml_ValidRule_ExpandsOneEntryPerTargetAndKeepsSource()
    {
        var rules = ClearanceRuleLoader.LoadYaml(ValidYaml);
        Assert.Equal(2, rules.Count);
        Assert.Equal(SemanticClass.Wall, rules[0].Class);
        Assert.Equal(SemanticClass.Column, rules[1].Class);
        Assert.All(rules, r =>
        {
            Assert.Equal(300, r.MinDistanceMm);
            Assert.Equal("*", r.Kind);
            Assert.Equal("project-local", r.Standard);
            Assert.Equal("slice-1-default", r.Clause);
            Assert.Equal("pending-original", r.Verification);
            Assert.Equal(RuleForce.Recommended, r.Force);
            Assert.Equal("clr-test", r.Id);
            Assert.Equal("测试用默认净距，非规范条文", r.Excerpt);
        });
    }

    [Theory]
    [InlineData("minMm: 0")]
    [InlineData("minMm: -100")]
    public void LoadYaml_NonPositiveMinMm_Throws(string minMmLine)
    {
        string yaml = ValidYaml.Replace("minMm: 300", minMmLine);
        var ex = Assert.Throws<InvalidRuleException>(() => ClearanceRuleLoader.LoadYaml(yaml));
        Assert.Contains("minMm", ex.Message);
    }

    [Fact]
    public void LoadYaml_MissingMinMm_Throws()
    {
        string yaml = ValidYaml.Replace("    minMm: 300\n", "");
        var ex = Assert.Throws<InvalidRuleException>(() => ClearanceRuleLoader.LoadYaml(yaml));
        Assert.Contains("minMm", ex.Message);
    }

    [Fact]
    public void LoadYaml_UnknownTarget_Throws()
    {
        string yaml = ValidYaml.Replace("- Column", "- NotAClass");
        var ex = Assert.Throws<InvalidRuleException>(() => ClearanceRuleLoader.LoadYaml(yaml));
        Assert.Contains("NotAClass", ex.Message);
    }

    [Fact]
    public void LoadYaml_EmptyTargets_Throws()
    {
        string yaml = ValidYaml.Replace("      - Wall\n      - Column\n", "");
        var ex = Assert.Throws<InvalidRuleException>(() => ClearanceRuleLoader.LoadYaml(yaml));
        Assert.Contains("targets", ex.Message);
    }

    [Fact]
    public void LoadYaml_NonClearanceType_ReturnsEmpty()
    {
        string yaml = ValidYaml.Replace("type: clearance", "type: lighting-grid");
        Assert.Empty(ClearanceRuleLoader.LoadYaml(yaml));
    }

    [Fact]
    public void LoadBuiltin_SeedRules_AreThreeHonestDefaults()
    {
        var rules = ClearanceRuleLoader.LoadBuiltin();
        // 偏差修正：brief 断言 Count==3 与同 brief 的种子展开口径矛盾（wall 1 + obstacle 5 targets + luminaire 1 = 7）。
        // 不弱化：既断言 3 份种子文档（按 Id 去重），又断言展开后总条数。
        Assert.Equal(3, rules.Select(r => r.Id).Distinct().Count());
        Assert.Equal(7, rules.Count);
        Assert.All(rules, r =>
        {
            Assert.Equal("project-local", r.Standard);
            Assert.Equal("slice-1-default", r.Clause);
            Assert.Equal("pending-original", r.Verification);
            Assert.Equal(RuleForce.Recommended, r.Force);
            Assert.Contains("非规范条文", r.Excerpt!);
        });
        Assert.Contains(rules, r => r.Class == SemanticClass.Wall && r.MinDistanceMm == 300);
        Assert.Contains(rules, r => r.Class == SemanticClass.Lighting && r.MinDistanceMm == 600);
        Assert.Contains(rules, r => r.Class == SemanticClass.Column && r.MinDistanceMm == 300);
    }

    [Fact]
    public void ParseGridRule_ValidGridRule_KeepsParams()
    {
        var rule = RuleLoader.LoadYaml(@"
id: grid-default
source:
  standard: project-local
  clause: slice-1-default
  excerpt: 测试网格规则
  verification: pending-original
force: recommended
severity: low
check:
  type: lighting-grid
  params:
    spacingMm: 3000
    block: LAMP
    layer: LIGHT
    edgeOffsetMm: 1500
    maxSpacingMm: 3600
    scopeRooms:
      - 商铺
");
        var g = LightingRuleLoader.ParseGridRule(rule)!;
        Assert.Equal(3000, g.SpacingMm);
        Assert.Equal("LAMP", g.Block);
        Assert.Equal("LIGHT", g.Layer);
        Assert.Equal(1500, g.EdgeOffsetMm);
        Assert.Equal(3600, g.MaxSpacingMm);
        Assert.Equal(new[] { "商铺" }, g.ScopeRooms);
    }

    [Fact]
    public void ParseGridRule_NonGridType_ReturnsNull()
    {
        var rule = RuleLoader.LoadYaml(ValidYaml);
        Assert.Null(LightingRuleLoader.ParseGridRule(rule));
    }

    [Fact]
    public void ParseGridRule_MissingBlock_Throws()
    {
        var rule = RuleLoader.LoadYaml(@"
id: grid-bad
source:
  standard: project-local
  clause: slice-1-default
  excerpt: 缺 block
  verification: pending-original
force: recommended
severity: low
check:
  type: lighting-grid
  params:
    spacingMm: 3000
");
        var ex = Assert.Throws<InvalidRuleException>(() => LightingRuleLoader.ParseGridRule(rule));
        Assert.Contains("block", ex.Message);
    }

    [Fact]
    public void LoadGridRules_MissingDirectory_ReturnsEmpty()
    {
        Assert.Empty(LightingRuleLoader.LoadGridRules(
            Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid().ToString("N"))));
    }
}
