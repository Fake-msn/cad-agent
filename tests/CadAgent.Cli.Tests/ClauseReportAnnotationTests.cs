using CadAgent.Cli;
using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Cli.Tests;

/// <summary>
/// 合并前补强 ①：R4 报告接线判别——CommandRouter.BuildRuleVerifications（审图报告「核对方式」列填表）。
/// 钉住接线层（不是纯函数层）：条目经真实 ClauseIndexStore.Save 落盘 + Current 哈希门加载后
/// 按 ClauseRef Ordinal 查找，indexAvailable 取自 load.Index——传错 indexAvailable 或改坏条目
/// 查找 lambda，本组必红（纯函数格式护在 CadAgent.Data.Tests.ClauseVerificationAnnotationTests）。
/// </summary>
public class ClauseReportAnnotationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "clause-report-ann-" + Guid.NewGuid().ToString("N"));
    private readonly string _agent, _std;

    public ClauseReportAnnotationTests()
    {
        _agent = Path.Combine(_root, "proj", ".cadagent");
        _std = Path.Combine(_root, "standards-src");
        Directory.CreateDirectory(_agent);
        Directory.CreateDirectory(_std);
        // 一份真实源文件：HashSources 非空、Current 哈希门有实物可比（条目本身手写，不经切分器）。
        File.WriteAllText(Path.Combine(_std, "extraction-electrical.md"), "## 3. 规则条文清单\n");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { }
    }

    private static Rule MakeRule(string id, string? clauseRef, string verification) =>
        new(id, new RuleSource("GB/T 50786-2012", "3.1.1", "图线宽度应根据图纸类型选用", verification),
            "应", RuleForce.Recommended, RuleSeverity.Low, new RuleScope(),
            new CheckSpec("lineweight-group", new()), "", clauseRef);

    /// <summary>Verified 条目：Truncated+IdentityPending（报告注解须逐标志列出）。</summary>
    private static ClauseRecord Verified(string id = "STD#3.1.1") =>
        new(id, "STD", "GB/T 50786-2012", "external-corroborated", "3.1.1", "图线",
            "图线宽度应根据图纸类型选用", "解读", "应",
            ClauseLayer.Verified, "source-text", 7, 4, "standards-src/extraction-electrical.md",
            ClauseFlags.Truncated | ClauseFlags.IdentityPending);

    /// <summary>Raw 条目：基准恒 pending-original（原始层不得冒充已核验）。</summary>
    private static ClauseRecord Raw(string id = "STD#3.1") =>
        new(id, "STD", null, "pending-original", "3.1", "图线",
            "图线宽度应根据图纸类型选用", null, null,
            ClauseLayer.Raw, "pending-original", 7, null, "standards-src/MinerU_x.json",
            ClauseFlags.IdentityPending);

    private void SaveIndex(params ClauseRecord[] entries)
    {
        var hashes = ClauseIndexBuilder.HashSources(_std, Path.Combine(_agent, "clauses-src"));
        ClauseIndexStore.Save(ClauseIndexStore.PathFor(_agent),
            new ClauseIndex(entries, hashes, Array.Empty<string>()));
    }

    private IReadOnlyDictionary<string, string> Build(params Rule[] rules) =>
        CommandRouter.BuildRuleVerifications(rules, new[] { "--standards", _std }, _agent);

    /// <summary>
    /// 接线判别（核心）：命中条目→身份态+两标志全串逐字、Raw→基准恒 pending-original、
    /// legacy→核对方式逐字不变。条目表刻意 Raw 在前——查找 lambda 若丢谓词退回 FirstOrDefault，
    /// r-verified 会拿到 Raw 条目、全串断言必红。
    /// </summary>
    [Fact]
    public void Build_WithSavedIndex_WiresEntryLookup_LiteralsPinned()
    {
        SaveIndex(Raw(), Verified());

        var result = Build(
            MakeRule("r-verified", "STD#3.1.1", "source-text"),
            MakeRule("r-raw", "STD#3.1", "source-text"),
            MakeRule("r-legacy", null, "external-corroborated"));

        Assert.Equal(3, result.Count);
        Assert.Equal("source-text｜身份: external-corroborated｜[Truncated][IdentityPending]", result["r-verified"]);
        // Raw 条目基准恒 pending-original（规则核对方式即使是 source-text 也不得冒充已核验）
        Assert.Equal("pending-original｜身份: pending-original｜[IdentityPending]", result["r-raw"]);
        // legacy（无 ClauseRef）→ 核对方式文本逐字不变（含已加载索引在场）
        Assert.Equal("external-corroborated", result["r-legacy"]);
    }

    /// <summary>legacy 规则零成本：无任何 ClauseRef 时不触索引（索引未建也在场不报不注）→ 值逐字不变。</summary>
    [Fact]
    public void Build_LegacyOnlyRulesWithoutIndex_VerbatimUnchanged()
    {
        var result = Build(
            MakeRule("r-legacy-a", null, "external-corroborated"),
            MakeRule("r-legacy-b", null, "pending-original"));

        Assert.Equal("external-corroborated", result["r-legacy-a"]);
        Assert.Equal("pending-original", result["r-legacy-b"]);
    }

    /// <summary>索引不可用（未建）→ 如实标注「索引不可用，标志未核」——indexAvailable 传错（恒 true）本例必红。</summary>
    [Fact]
    public void Build_IndexUnavailable_LabelsWithUnavailabilityReason()
    {
        var result = Build(MakeRule("r-verified", "STD#3.1.1", "source-text"));

        Assert.Equal("source-text｜索引不可用，标志未核", result["r-verified"]);
    }

    /// <summary>索引可用但条目缺失（查找不命中）→ 「条款未命中，标志未核」——与索引不可用分别如实标注。</summary>
    [Fact]
    public void Build_EntryMissing_LabelsWithMissReason()
    {
        SaveIndex(Raw());   // 条目表无 STD#3.1.1

        var result = Build(MakeRule("r-verified", "STD#3.1.1", "source-text"));

        Assert.Equal("source-text｜条款未命中，标志未核", result["r-verified"]);
    }
}
