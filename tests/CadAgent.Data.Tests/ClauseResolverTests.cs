using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ClauseResolverTests
{
    private static Rule MakeRule(string? clauseRef = "STD#3.1.1", string standard = "GB/T 50786-2012",
        string clause = "3.1.1", string excerpt = "") =>
        new("r-1", new RuleSource(standard, clause, excerpt, "pending-original"), "",
            RuleForce.Recommended, RuleSeverity.Low, new RuleScope(), new CheckSpec("clearance", new()), "",
            clauseRef);

    private static ClauseRecord Verified(string id = "STD#3.1.1", string clause = "3.1.1",
        string text = "图线宽度应根据图纸类型选用", string? standard = "GB/T 50786-2012",
        ClauseFlags flags = ClauseFlags.None) =>
        new(id, "STD", standard, "external-corroborated", clause, "图线", text, "解读", "应",
            ClauseLayer.Verified, "source-text", 7, 4, "standards-src/extraction-electrical.md", flags);

    private static ClauseRecord Raw(string id = "STD#3.1", string clause = "3.1",
        string text = "图线宽度应根据图纸类型选用") =>
        new(id, "STD", null, "pending-original", clause, "图线", text, null, null,
            ClauseLayer.Raw, "pending-original", 7, null, "standards-src/MinerU_x.json",
            ClauseFlags.IdentityPending);

    private static ClauseIndex Index(params ClauseRecord[] entries) =>
        new(entries, new Dictionary<string, string>(), Array.Empty<string>());

    [Fact]
    public void Resolve_LegacyRuleWithoutClauseRef_ReturnsUnchangedEvenWithoutIndex()
    {
        var rule = MakeRule(clauseRef: null);
        var r = ClauseResolver.Resolve(rule, null, false);
        Assert.Null(r.Error);
        Assert.Null(r.Allowance);
        Assert.Same(rule, r.Resolved);
    }

    [Fact]
    public void Resolve_VerifiedEntry_FillsExcerptClauseAndSourceText()
    {
        var r = ClauseResolver.Resolve(MakeRule(), Index(Verified()), false);
        Assert.Null(r.Error);
        Assert.Null(r.Allowance);
        Assert.Equal("图线宽度应根据图纸类型选用", r.Resolved.Source.Excerpt);
        Assert.Equal("3.1.1", r.Resolved.Source.Clause);
        Assert.Equal("GB/T 50786-2012", r.Resolved.Source.Standard);
        Assert.Equal("source-text", r.Resolved.Source.Verification);
        Assert.Equal("r-1", r.Resolved.Id);                      // 规则其余字段不动
    }

    [Fact]
    public void Resolve_RawOnly_DefaultRejects()
    {
        var r = ClauseResolver.Resolve(MakeRule("STD#3.1", clause: "3.1"), Index(Raw()), false);
        Assert.NotNull(r.Error);
        Assert.Contains("原始层", r.Error!);
        Assert.Null(r.Allowance);
    }

    [Fact]
    public void Resolve_RawOnly_AllowUnverified_FillsPendingOriginalWithAllowance()
    {
        var r = ClauseResolver.Resolve(MakeRule("STD#3.1", clause: "3.1"), Index(Raw()), true);
        Assert.Null(r.Error);
        Assert.Equal("图线宽度应根据图纸类型选用", r.Resolved.Source.Excerpt);
        Assert.Equal("pending-original", r.Resolved.Source.Verification);
        Assert.NotNull(r.Allowance);
        Assert.Equal("r-1", r.Allowance!.RuleId);
        Assert.Equal("STD#3.1", r.Allowance.ClauseId);
        Assert.Equal("standards-src/MinerU_x.json", r.Allowance.SourceFile);
    }

    [Fact]
    public void Resolve_NotFound_RejectsEvenWhenUnverifiedAllowed()
    {
        var r = ClauseResolver.Resolve(MakeRule("STD#9.9.9", clause: "9.9.9"), Index(Verified()), true);
        Assert.NotNull(r.Error);
        Assert.Contains("未找到", r.Error!);
    }

    [Fact]
    public void Resolve_Duplicate_Rejects()
    {
        var idx = Index(Verified(), Verified());
        var r = ClauseResolver.Resolve(MakeRule(), idx, false);
        Assert.NotNull(r.Error);
        Assert.Contains("歧义", r.Error!);
    }

    [Fact]
    public void Resolve_DuplicateFlagOnSingleEntry_Rejects()
    {
        var r = ClauseResolver.Resolve(MakeRule(), Index(Verified(flags: ClauseFlags.Duplicate)), false);
        Assert.NotNull(r.Error);
        Assert.Contains("歧义", r.Error!);
    }

    [Fact]
    public void Resolve_YamlStandardMismatch_Rejects()
    {
        var r = ClauseResolver.Resolve(MakeRule(standard: "GB/T 99999-2020"), Index(Verified()), false);
        Assert.NotNull(r.Error);
        Assert.Contains("不一致", r.Error!);
    }

    [Fact]
    public void Resolve_YamlClauseMismatch_Rejects()
    {
        var r = ClauseResolver.Resolve(MakeRule(clause: "3.1.2"), Index(Verified()), false);
        Assert.NotNull(r.Error);
        Assert.Contains("不一致", r.Error!);
    }

    [Fact]
    public void Resolve_YamlExcerptMismatch_Rejects()
    {
        var r = ClauseResolver.Resolve(MakeRule(excerpt: "手写摘录与索引不同"), Index(Verified()), false);
        Assert.NotNull(r.Error);
        Assert.Contains("不一致", r.Error!);
    }

    [Fact]
    public void Resolve_NullIndex_RejectsOnlyWhenClauseRefPresent()
    {
        var withRef = ClauseResolver.Resolve(MakeRule(), null, false);
        Assert.NotNull(withRef.Error);
        Assert.Contains("索引", withRef.Error!);
        Assert.Null(ClauseResolver.Resolve(MakeRule(clauseRef: null), null, false).Error);
    }

    // 索引条目 Standard 为 null 时绑定后保留 YAML 值（Verified 层身份字段回退路径）。
    [Fact]
    public void Resolve_VerifiedEntryWithNullStandard_KeepsYamlStandard()
    {
        var r = ClauseResolver.Resolve(MakeRule(), Index(Verified(standard: null)), false);
        Assert.Null(r.Error);
        Assert.Equal("GB/T 50786-2012", r.Resolved.Source.Standard);   // YAML 值保留
        Assert.Equal("source-text", r.Resolved.Source.Verification);
    }
}
