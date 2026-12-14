using System.Text.Json;
using CadAgent.Core;

namespace CadAgent.Core.Tests;

public class ClauseModelTests
{
    private static ClauseRecord Rec(string id, ClauseFlags flags = ClauseFlags.None) =>
        new(id, "MinerU_建筑电气制图标准", "GB/T 50786-2012", "external-corroborated",
            "3.1.1", "图线", "图线宽度（b）应根据图纸的类型、比例和复杂程度",
            "基准线宽 b ∈ {0.5, 0.7, 1.0} mm", "应+宜", ClauseLayer.Verified, "source-text",
            7, 4, "standards-src/extraction-electrical.md", flags);

    [Fact]
    public void ClauseRecord_JsonRoundTrip_PreservesAllFieldsAndFlags()
    {
        var r = Rec("MinerU_建筑电气制图标准#3.1.1", ClauseFlags.Truncated | ClauseFlags.OcrSuspect);
        var back = JsonSerializer.Deserialize<ClauseRecord>(JsonSerializer.Serialize(r))!;
        Assert.Equal(r.Id, back.Id);
        Assert.Equal(r.StandardKey, back.StandardKey);
        Assert.Equal("GB/T 50786-2012", back.Standard);
        Assert.Equal("external-corroborated", back.StandardVerification);
        Assert.Equal("3.1.1", back.Clause);
        Assert.Equal(r.Text, back.Text);
        Assert.Equal(r.Interpretation, back.Interpretation);
        Assert.Equal("应+宜", back.Modal);
        Assert.Equal(ClauseLayer.Verified, back.Layer);
        Assert.Equal("source-text", back.Verification);
        Assert.Equal(7, back.PageJson);
        Assert.Equal(4, back.PageText);
        Assert.Equal(r.SourceFile, back.SourceFile);
        Assert.Equal(ClauseFlags.Truncated | ClauseFlags.OcrSuspect, back.Flags);
    }

    [Fact]
    public void ClauseIndex_JsonRoundTrip_PreservesEntriesHashesAndSkipped()
    {
        var idx = new ClauseIndex(new[] { Rec("A#1.1") },
            new Dictionary<string, string> { ["standards-src/extraction-electrical.md"] = "abc123" },
            new[] { "extraction-x.md:12: 条文列无条款号" });
        var back = JsonSerializer.Deserialize<ClauseIndex>(JsonSerializer.Serialize(idx))!;
        Assert.Single(back.Entries);
        Assert.Equal("abc123", back.SourceHashes["standards-src/extraction-electrical.md"]);
        Assert.Single(back.Skipped);
    }

    [Fact]
    public void Mark_SameIdTwice_FlagsBothAsDuplicate()
    {
        var marked = ClauseDuplicateMarker.Mark(new[]
        {
            Rec("A#3.1.5"), Rec("A#3.1.5"), Rec("A#3.1.6"),
        });
        Assert.Equal(2, marked.Count(e => e.Id == "A#3.1.5"));
        Assert.All(marked.Where(e => e.Id == "A#3.1.5"), e => Assert.True(e.Flags.HasFlag(ClauseFlags.Duplicate)));
        Assert.False(marked.Single(e => e.Id == "A#3.1.6").Flags.HasFlag(ClauseFlags.Duplicate));
    }

    [Fact]
    public void Rule_LegacyEightArgConstruction_StillCompilesWithNullClauseRef()
    {
        var r = new Rule("id-1", new RuleSource("S", "C", "E", "pending-original"), "",
            RuleForce.Recommended, RuleSeverity.Low, new RuleScope(), new CheckSpec("t", new()), "");
        Assert.Null(r.ClauseRef);
    }

    [Fact]
    public void RuleLoader_ParsesClauseRef_AndLegacyYamlUnchanged()
    {
        var withRef = RuleLoader.LoadYaml(@"
id: r-ref
source:
  standard: GB/T 50786-2012
  clause: 3.1.1
  excerpt: """"
  verification: pending-original
force: recommended
severity: low
check:
  type: clearance
  params: {}
clauseRef: MinerU_建筑电气制图标准#3.1.1
");
        Assert.Equal("MinerU_建筑电气制图标准#3.1.1", withRef.ClauseRef);

        var legacy = RuleLoader.LoadYaml(@"
id: r-legacy
source:
  standard: S
  clause: C
  excerpt: E
  verification: pending-original
force: recommended
severity: low
check:
  type: t
  params: {}
");
        Assert.Null(legacy.ClauseRef);
    }

    [Fact]
    public void RuleLoader_ClauseRefWithOmittedExcerpt_LoadsWithEmptyExcerpt()
    {
        var r = RuleLoader.LoadYaml(@"
id: r-ref-noexcerpt
source:
  standard: GB/T 50786-2012
  clause: 3.1.1
  verification: pending-original
force: recommended
severity: low
check:
  type: clearance
  params: {}
clauseRef: MinerU_建筑电气制图标准#3.1.1
");
        Assert.Equal("MinerU_建筑电气制图标准#3.1.1", r.ClauseRef);
        Assert.Equal("", r.Source.Excerpt);           // 摘录由索引运行时填充（非 null，防 NRE）
    }

    [Fact]
    public void RuleLoader_EmptyExcerptWithoutClauseRef_StillRejected()
    {
        var ex = Assert.Throws<InvalidRuleException>(() => RuleLoader.LoadYaml(@"
id: r-legacy-empty
source:
  standard: S
  clause: C
  excerpt: """"
  verification: pending-original
force: recommended
severity: low
check:
  type: t
  params: {}
"));
        Assert.Contains("source.excerpt", ex.Message);   // legacy 严格性不放宽
    }
}
