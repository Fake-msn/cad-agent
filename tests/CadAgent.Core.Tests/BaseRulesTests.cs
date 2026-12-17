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
    // 修复轮 1（Important-2）：TryParse 会把数字/逗号列表解析为数值（"3"→3 越界；
    // "gray, hide"→0|1=1 恰好落在 Hide 上，IsDefined 单独否决不掉）——两者必须与非法名一样抛。
    [InlineData("version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-*\"\n    action: 3\n")]
    [InlineData("version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-*\"\n    action: \"gray, hide\"\n")]
    // 修复轮 1（Important-3）：rules[] 空项经 YamlDotNet 得 null 元素，不得 NRE 穿透 fail-safe。
    [InlineData("version: 1\ndefaultAction: gray\nrules:\n  -\n")]
    public void LoadYaml_Invalid_ThrowsInvalidRuleException_WithLineWhenAvailable(string yaml)
    {
        Assert.Throws<InvalidRuleException>(() => BaseRuleLoader.LoadYaml(yaml));
    }

    // 合并前补测（ISTQB L1）：defaultAction 非 gray（hide/drop）→ InvalidRuleException（只支持 gray）。
    [Theory]
    [InlineData("hide")]
    [InlineData("drop")]
    public void LoadYaml_DefaultActionNotGray_ThrowsInvalidRuleException(string action)
    {
        var ex = Assert.Throws<InvalidRuleException>(() =>
            BaseRuleLoader.LoadYaml($"version: 1\ndefaultAction: {action}\nrules: []\n"));
        Assert.Contains("defaultAction 只支持 gray", ex.Message);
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
    public void TryLoadOrFallback_NullRuleItem_ReturnsFalseWithWarning_NotNre()
    {
        // 修复轮 1（Important-3）：rules:\n  -（空项）→ null 元素；必须走 InvalidRuleException
        // 被 fail-safe 捕获（false+警告），不得以 NullReferenceException 穿透「不抛」契约。
        bool ok = BaseRuleLoader.TryLoadYamlOrFallback("version: 1\ndefaultAction: gray\nrules:\n  -\n",
            out var set, out var warnings);
        Assert.False(ok);
        Assert.Empty(set.Rules);
        Assert.Contains(warnings, w => w.Contains("rules[] 项不可为 null"));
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

    // —— BaseRuleSources.Load 三层文件 fail-safe 分支（修复轮 1：Important-1）——
    // 临时目录用 Guid 命名 + finally 清理；好/坏 YAML 均落盘为真实文件。

    private const string SrcExplicitYaml = "version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-WALL\"\n    action: hide\n";
    private const string SrcProjectYaml = "version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-WALL\"\n    action: drop\n  - pattern: \"A-PROJ\"\n    action: drop\n";
    private const string SrcBadYaml = "version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"\"\n    action: gray\n";

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"baserules-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void Load_ExplicitRulesMissing_ThrowsInvalidRuleException_WithPath()
    {
        string dir = NewTempDir();
        try
        {
            string missing = Path.Combine(dir, "no-such-rules.yaml");
            var ex = Assert.Throws<InvalidRuleException>(() => BaseRuleSources.Load(dir, missing, new List<string>()));
            Assert.Contains("--rules 文件不存在", ex.Message);
            Assert.Contains(missing, ex.Message);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Load_ExplicitRulesBadYaml_ThrowsInvalidRuleException()
    {
        string dir = NewTempDir();
        try
        {
            string rulesPath = Path.Combine(dir, "explicit.yaml");
            File.WriteAllText(rulesPath, SrcBadYaml);
            Assert.Throws<InvalidRuleException>(() => BaseRuleSources.Load(dir, rulesPath, new List<string>()));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Load_ProjectRulesBad_WarnsAndSkips_ExplicitAndBuiltinUnaffected()
    {
        // 项目层坏 → "project base-rules ignored" 警告 + 跳过；显式层规则在场、内置层真实加载（Task 2 嵌入资源后改写：不再断言 builtin 警告）。
        string dir = NewTempDir();
        try
        {
            string rulesPath = Path.Combine(dir, "explicit.yaml");
            File.WriteAllText(rulesPath, SrcExplicitYaml);                              // 好 YAML：显式层
            File.WriteAllText(Path.Combine(dir, "base-rules.yaml"), SrcBadYaml);        // 坏 YAML：项目层
            var warnings = new List<string>();
            var merged = BaseRuleSources.Load(dir, rulesPath, warnings);
            Assert.Contains(warnings, w => w.StartsWith("project base-rules ignored:"));
            Assert.DoesNotContain(warnings, w => w.StartsWith("builtin base-rules ignored")); // 内置层未受项目层波及
            Assert.Contains(merged.Rules, r => r.Pattern == "A-WALL" && r.Action == BaseAction.Hide); // 显式层在场
            // 内置层真实加载（Task 2 嵌入 cadagent.base.default.yaml）：内置规则逐条在场（追加在显式层后）。
            var builtin = BaseRuleLoader.LoadDefault();
            Assert.NotEmpty(builtin.Rules);
            foreach (var br in builtin.Rules)
                Assert.Contains(merged.Rules, r => r.Pattern == br.Pattern && r.Action == br.Action);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Load_GoodExplicitAndProject_MergedInPriorityOrder()
    {
        // 好 YAML：显式 > 项目 的在场性、合并顺序、冲突取首（显式胜出）。
        string dir = NewTempDir();
        try
        {
            string rulesPath = Path.Combine(dir, "explicit.yaml");
            File.WriteAllText(rulesPath, SrcExplicitYaml);
            File.WriteAllText(Path.Combine(dir, "base-rules.yaml"), SrcProjectYaml);
            var warnings = new List<string>();
            var merged = BaseRuleSources.Load(dir, rulesPath, warnings);
            Assert.DoesNotContain(warnings, w => w.StartsWith("project base-rules ignored") || w.StartsWith("--rules"));
            // 各层规则在场且显式层在前（内置层若在场则追加其后，取前 3 条断言不受其影响）
            Assert.Equal(new[] { "A-WALL", "A-WALL", "A-PROJ" },
                merged.Rules.Take(3).Select(r => r.Pattern).ToArray());
            Assert.Equal(BaseAction.Hide, BaseRuleMatcher.Decide(merged, "A-WALL").Action); // 冲突：显式胜出
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Load_BuiltinBad_WarnsAndSkips_AllGrayFallback()
    {
        // 内置坏 → "builtin base-rules ignored (all-gray fallback)" 警告 + 空集（全灰），不抛。
        // Task 2 嵌入好资源后经 DefaultYamlSourceForTests 注入坏内置（口径不变：警告 + 空集全灰）。
        string dir = NewTempDir();
        BaseRuleLoader.DefaultYamlSourceForTests = () => SrcBadYaml;
        try
        {
            var warnings = new List<string>();
            var merged = BaseRuleSources.Load(dir, rulesPath: null, warnings);
            Assert.Contains(warnings, w => w.StartsWith("builtin base-rules ignored (all-gray fallback):"));
            Assert.Empty(merged.Rules); // 全灰回落
            Assert.Equal(BaseAction.Gray, BaseRuleMatcher.Decide(merged, "A-WALL").Action);
        }
        finally
        {
            BaseRuleLoader.DefaultYamlSourceForTests = null;
            Directory.Delete(dir, recursive: true);
        }
    }
}
