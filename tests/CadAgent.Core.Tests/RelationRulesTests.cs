using CadAgent.Core;

namespace CadAgent.Core.Tests;

public class RelationRulesTests
{
    [Fact]
    public void LoadDefault_HasFourSeedSystems_AndDefaultComponentClasses()
    {
        var r = RelationRuleLoader.LoadDefault();
        Assert.Equal(new[] { SemanticClass.Lighting, SemanticClass.Equipment, SemanticClass.Device }, r.ComponentClasses);
        Assert.Contains(r.Systems, s => s.Code == "lighting" && s.CodePrefix.Contains("AL") && s.Classes.Contains(SemanticClass.Lighting));
        Assert.Contains(r.Systems, s => s.Code == "fire" && s.NameKeywords.Contains("消防"));
        Assert.Equal(4, r.Systems.Count);
    }

    [Fact]
    public void Match_Priority_CodePrefixBeatsKeywordBeatsClass()
    {
        var r = RelationRuleLoader.LoadDefault();
        // 编号前缀（AL→照明）优先于 Name 关键词（"消防"会分给 fire 但 codePrefix 先定）
        var (m, amb) = RelationSystemMatcher.Match(r, "AL1", new[] { "消防" }, SemanticClass.Equipment);
        Assert.NotNull(m);
        Assert.Equal("lighting", m!.System);
        Assert.Equal("lighting/codePrefix/AL", m.RuleId);
        Assert.Equal(0.95, m.Confidence, 3);
        Assert.Empty(amb);

        // 无前缀 → 关键词
        var (m2, _) = RelationSystemMatcher.Match(r, null, new[] { "排风机" }, SemanticClass.Equipment);
        Assert.Equal("power", m2!.System);
        Assert.Equal(0.85, m2.Confidence, 3);

        // 都无 → 类
        var (m3, _) = RelationSystemMatcher.Match(r, null, new[] { "无名件" }, SemanticClass.Lighting);
        Assert.Equal("lighting", m3!.System);
        Assert.Equal("lighting/classes/Lighting", m3.RuleId);
        Assert.Equal(0.70, m3.Confidence, 3);
    }

    [Fact]
    public void Match_MultipleSystemsAtSameTier_IsAmbiguous()
    {
        var r = RelationRuleLoader.LoadDefault();
        // 关键词命中 power(风机) 与 fire(消防) 两个系统 → 不猜
        var (m, amb) = RelationSystemMatcher.Match(r, null, new[] { "消防风机" }, SemanticClass.Equipment);
        Assert.Null(m);
        Assert.Equal(new[] { "fire", "power" }, amb);
    }

    [Fact]
    public void Match_NoHit_ReturnsNullEmpty()
    {
        var r = RelationRuleLoader.LoadDefault();
        var (m, amb) = RelationSystemMatcher.Match(r, null, new[] { "zzz" }, SemanticClass.Auxiliary);
        Assert.Null(m);
        Assert.Empty(amb);
    }

    [Fact]
    public void LoadYaml_BadClassOrDuplicateCode_Throws()
    {
        Assert.Throws<InvalidRuleException>(() => RelationRuleLoader.LoadYaml("version: 1\nsystems:\n  - { code: a, classes: [NotAClass] }\n"));
        Assert.Throws<InvalidRuleException>(() => RelationRuleLoader.LoadYaml("version: 1\nsystems:\n  - { code: a }\n  - { code: A }\n"));
    }

    [Fact]
    public void LoadYaml_EmptyDocument_Throws()
    {
        // 空字符串 / 空文档（仅文档标记）→ dto 为 null → 守卫抛 InvalidRuleException
        Assert.Throws<InvalidRuleException>(() => RelationRuleLoader.LoadYaml(""));
        Assert.Throws<InvalidRuleException>(() => RelationRuleLoader.LoadYaml("---"));
    }

    [Fact]
    public void LoadYaml_NullSystemItem_Throws()
    {
        Assert.Throws<InvalidRuleException>(() => RelationRuleLoader.LoadYaml("version: 1\nsystems: [~]\n"));
        Assert.Throws<InvalidRuleException>(() => RelationRuleLoader.LoadYaml("version: 1\nsystems:\n  - null\n"));
    }

    [Fact]
    public void LoadYaml_BlankCode_Throws()
    {
        Assert.Throws<InvalidRuleException>(() => RelationRuleLoader.LoadYaml("version: 1\nsystems:\n  - { code: \"\" }\n"));
        Assert.Throws<InvalidRuleException>(() => RelationRuleLoader.LoadYaml("version: 1\nsystems:\n  - { code: \"   \" }\n"));
    }

    [Fact]
    public void LoadYaml_ConfidenceOutOfRange_Throws()
    {
        Assert.Throws<InvalidRuleException>(() => RelationRuleLoader.LoadYaml("version: 1\nsystems:\n  - { code: a, confidence: 0 }\n"));
        Assert.Throws<InvalidRuleException>(() => RelationRuleLoader.LoadYaml("version: 1\nsystems:\n  - { code: a, confidence: 1.5 }\n"));
    }

    [Fact]
    public void Match_SameSystemMultiplePrefixRules_TakesFirst_NotAmbiguous()
    {
        // 同 code 两条不同 codePrefix（AL、AL1 都能命中 "AL12"）→ 取首条、不歧义，RuleId 用首个 prefix
        var rules = RelationRuleLoader.LoadYaml("version: 1\nsystems:\n  - { code: lighting, label: 照明, codePrefix: [\"AL\", \"AL1\"] }\n");
        var (m, amb) = RelationSystemMatcher.Match(rules, "AL12", Array.Empty<string>(), SemanticClass.Auxiliary);
        Assert.NotNull(m);
        Assert.Empty(amb);
        Assert.Equal("lighting/codePrefix/AL", m!.RuleId);
    }

    [Fact]
    public void Match_PerSystemConfidence_OverridesTierDefault()
    {
        // per-system confidence 覆写该系统所有档位（含 codePrefix）：0.6 ≠ 档位默认 0.95
        var rules = RelationRuleLoader.LoadYaml("version: 1\nsystems:\n  - { code: lighting, codePrefix: [\"AL\"], confidence: 0.6 }\n");
        var (m, amb) = RelationSystemMatcher.Match(rules, "AL1", Array.Empty<string>(), SemanticClass.Auxiliary);
        Assert.NotNull(m);
        Assert.Empty(amb);
        Assert.Equal("lighting/codePrefix/AL", m!.RuleId);
        Assert.Equal(0.6, m.Confidence, 3);
    }

    [Fact]
    public void Merge_ComponentClasses_UpperNonEmptyReplacesNotUnion()
    {
        var lower = new RelationRuleSet(
            new[] { SemanticClass.Lighting, SemanticClass.Equipment },
            new[] { new RelationSystemSpec("lighting", "照明", new[] { SemanticClass.Lighting }, Array.Empty<string>(), new[] { "AL" }) });
        // 上层显式给 classes → 整体替换（不与下层并集）
        var upper = new RelationRuleSet(
            new[] { SemanticClass.Device },
            Array.Empty<RelationSystemSpec>());
        var merged = RelationRuleSources.Merge(lower, upper);
        Assert.Equal(new[] { SemanticClass.Device }, merged.ComponentClasses);
        // 上层为空 → 保留下层
        var merged2 = RelationRuleSources.Merge(lower, RelationRuleSet.Empty);
        Assert.Equal(lower.ComponentClasses, merged2.ComponentClasses);
    }

    [Fact]
    public void Sources_Merge_LaterSameCodeOverrides_AndHashChanges()
    {
        var dir = Path.Combine(Path.GetTempPath(), "relrules-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, ".cadagent"));
        var w = new List<string>();
        var r1 = RelationRuleSources.Load(Path.Combine(dir, ".cadagent"), null, w, out var h1);
        Assert.Equal(4, r1.Systems.Count);
        // 项目层覆写 lighting（换前缀），追加 hvac
        File.WriteAllText(Path.Combine(dir, ".cadagent", "relations.yaml"),
            "version: 1\nsystems:\n  - { code: lighting, label: 照明, classes: [Lighting], nameKeywords: [照明], codePrefix: [\"LGT\"] }\n  - { code: hvac, label: 暖通, nameKeywords: [风管] }\n");
        var r2 = RelationRuleSources.Load(Path.Combine(dir, ".cadagent"), null, w, out var h2);
        Assert.NotEqual(h1, h2);
        Assert.Contains(r2.Systems, s => s.Code == "lighting" && s.CodePrefix.Contains("LGT") && !s.CodePrefix.Contains("AL"));
        Assert.Contains(r2.Systems, s => s.Code == "hvac");
        Assert.Equal(5, r2.Systems.Count);
        Assert.Empty(w); // 零 warning 约束：合法三层来源不应产生任何告警
        try { Directory.Delete(dir, true); }
        catch (Exception) { /* 清理失败（如句柄占用）不掩测试结果 */ }
    }
}
