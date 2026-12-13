using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

/// <summary>
/// 终审修复波 R4：审图报告「核对方式」注解（BuildVerificationAnnotation）。含 ClauseRef 的规则
/// 追加身份态+Flags；索引不可用/条目缺失如实标注「标志未核」；legacy 规则文本逐字不变。
/// </summary>
public class ClauseVerificationAnnotationTests
{
    private static Rule MakeRule(string? clauseRef = "STD#3.1.1", string verification = "source-text") =>
        new("r-1", new RuleSource("GB/T 50786-2012", "3.1.1", "图线宽度应根据图纸类型选用", verification), "应",
            RuleForce.Recommended, RuleSeverity.Low, new RuleScope(), new CheckSpec("lineweight-group", new()), "",
            clauseRef);

    private static ClauseRecord Verified(ClauseFlags flags = ClauseFlags.None,
        string standardVerification = "external-corroborated") =>
        new("STD#3.1.1", "STD", "GB/T 50786-2012", standardVerification, "3.1.1", "图线",
            "图线宽度应根据图纸类型选用", "解读", "应",
            ClauseLayer.Verified, "source-text", 7, 4, "standards-src/extraction-electrical.md", flags);

    private static ClauseRecord Raw(ClauseFlags flags = ClauseFlags.IdentityPending) =>
        new("STD#3.1", "STD", null, "pending-original", "3.1", "图线",
            "图线宽度应根据图纸类型选用", null, null,
            ClauseLayer.Raw, "pending-original", 7, null, "standards-src/MinerU_x.json", flags);

    /// <summary>Verified 条目（Truncated+IdentityPending）→文本含身份态与两标志（确定性全串断言）。</summary>
    [Fact]
    public void Build_VerifiedEntryWithTwoFlags_AppendsIdentityAndBothFlags()
    {
        string text = ClauseVerificationAnnotation.BuildVerificationAnnotation(
            MakeRule(),
            Verified(ClauseFlags.Truncated | ClauseFlags.IdentityPending));

        Assert.Equal("source-text｜身份: external-corroborated｜[Truncated][IdentityPending]", text);
        Assert.Contains("external-corroborated", text);
        Assert.Contains("[Truncated]", text);
        Assert.Contains("[IdentityPending]", text);
    }

    /// <summary>Raw 条目 → 基准恒为 pending-original（原始层不冒充已核验）并带标志。</summary>
    [Fact]
    public void Build_RawEntry_AppendsPendingOriginalAndFlags()
    {
        string text = ClauseVerificationAnnotation.BuildVerificationAnnotation(
            MakeRule(verification: "pending-original"),
            Raw(ClauseFlags.IdentityPending | ClauseFlags.TablePresent));

        Assert.Contains("pending-original", text);
        Assert.Contains("身份: pending-original", text);
        Assert.Contains("[IdentityPending]", text);
        Assert.Contains("[TablePresent]", text);
    }

    /// <summary>索引不可用 → 如实标注「索引不可用，标志未核」（不省略不假装）。</summary>
    [Fact]
    public void Build_IndexUnavailable_LabelsFlagsUnchecked()
    {
        string text = ClauseVerificationAnnotation.BuildVerificationAnnotation(
            MakeRule(verification: "pending-original"), record: null, indexAvailable: false);

        Assert.Contains("索引不可用", text);
        Assert.Contains("标志未核", text);
    }

    /// <summary>索引可用但条目缺失 → 同样如实标注「标志未核」。</summary>
    [Fact]
    public void Build_EntryMissing_LabelsFlagsUnchecked()
    {
        string text = ClauseVerificationAnnotation.BuildVerificationAnnotation(
            MakeRule(), record: null, indexAvailable: true);

        Assert.Contains("标志未核", text);
    }

    /// <summary>legacy（无 ClauseRef）→ 核对方式文本逐字不变（即使误传条目也不追加）。</summary>
    [Fact]
    public void Build_LegacyRuleWithoutClauseRef_KeepsVerificationUnchanged()
    {
        var rule = MakeRule(clauseRef: null, verification: "external-corroborated");
        Assert.Equal("external-corroborated",
            ClauseVerificationAnnotation.BuildVerificationAnnotation(rule, record: null));
        Assert.Equal("external-corroborated",
            ClauseVerificationAnnotation.BuildVerificationAnnotation(rule, Verified()));
    }

    /// <summary>无标志条目 → 不追加空标志段（格式不留悬空分隔符）。</summary>
    [Fact]
    public void Build_EntryWithoutFlags_AppendsIdentityOnly()
    {
        string text = ClauseVerificationAnnotation.BuildVerificationAnnotation(
            MakeRule(), Verified(ClauseFlags.None));

        Assert.Equal("source-text｜身份: external-corroborated", text);
    }
}
