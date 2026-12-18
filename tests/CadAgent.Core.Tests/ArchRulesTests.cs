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

    [Fact]
    public void LoadYaml_MalformedYaml_ThrowsInvalidRuleException_WrappingYamlException()
    {
        // YamlException → InvalidRuleException 包装（line 信息进 Message，InnerException 留原始异常）。
        var ex = Assert.Throws<InvalidRuleException>(() => ArchRuleLoader.LoadYaml("::bad::"));
        Assert.IsType<YamlDotNet.Core.YamlException>(ex.InnerException);
    }

    [Fact]
    public void TryLoadYamlOrFallback_BadYaml_FallsBackToBuiltinTable_WithWarning()
    {
        var warnings = new List<string>();
        var set = ArchRuleLoader.TryLoadYamlOrFallback("::bad::", warnings);
        Assert.NotEmpty(set.Routes);                                    // 回退内置默认表
        Assert.Contains(warnings, w => w.Contains("已回退内置默认表"));
    }

    [Fact]
    public void Load_ProjectThenRules_LaterLayerWins_AndNoWarnings()
    {
        // 三层合成：默认 ← 项目 <agentDir>/arch-rules.yaml ← --rules，后层优先——
        // 两层都路由 A-WALL 时 --rules 的 window 必须压过项目的 door，且全合法不产 warnings。
        var dir = Directory.CreateTempSubdirectory("archrules-src").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "arch-rules.yaml"), "routes:\n  - { pattern: \"A-WALL\", target: door }");
            var rulesPath = Path.Combine(dir, "explicit-rules.yaml");
            File.WriteAllText(rulesPath, "routes:\n  - { pattern: \"A-WALL\", target: window }");
            var warnings = new List<string>();
            var set = ArchRuleSources.Load(dir, rulesPath, warnings);
            Assert.Equal(ArchRouteTarget.Window, ArchRuleMatcher.Match(set, "A-WALL")!.Target);   // 后层（--rules）优先
            Assert.Empty(warnings);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Load_ProjectAndRulesFilesBothInvalid_BothIgnoredWithWarnings()
    {
        // 项目与 --rules 两处文件都非法 → 各自忽略并上浮两条警告，兜底内置默认表（不静默）。
        var dir = Directory.CreateTempSubdirectory("archrules-bad").FullName;
        try
        {
            File.WriteAllText(Path.Combine(dir, "arch-rules.yaml"), "::bad::");
            var rulesPath = Path.Combine(dir, "explicit-rules.yaml");
            File.WriteAllText(rulesPath, "::bad::");
            var warnings = new List<string>();
            var set = ArchRuleSources.Load(dir, rulesPath, warnings);
            Assert.Contains(warnings, w => w.Contains("项目") && w.Contains("忽略"));
            Assert.Contains(warnings, w => w.Contains("--rules 忽略"));
            Assert.NotEmpty(set.Routes);   // 内置默认表兜底
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
