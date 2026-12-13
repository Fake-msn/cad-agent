using CadAgent.Cli;
using CadAgent.Core;          // SqliteAuditStore/AuditEntry 在 CadAgent.Core（brief 仅列 Core.Audit，编译不过——补 using，T7 同先例）
using CadAgent.Core.Audit;
using CadAgent.Data.Clauses;

namespace CadAgent.Cli.Tests;

/// <summary>切片#7 T8：规则消费入口绑定。skill 包夹具须满足 SkillLoader strict schema——
/// 实现者先读 examples/skills/electrical/skill.yaml 的必填字段再写本夹具（Manifest 字段名逐字对齐）。</summary>
public class ClauseBindingTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "clause-bind-" + Guid.NewGuid().ToString("N"));
    private readonly string _proj, _agent, _std, _pkg;

    private const string ExtractionMd = @"
## 1. 标准身份

| 项 | 值 | 依据 |
|---|---|---|
| 源文件 | `standards-src/MinerU_建筑电气制图标准__20261120133023.json` | 源文件名 |
| 标准号/年份 | **转换件内不存在** ⚠ | checks.txt |

## 3. 规则条文清单

| # | 条文 | 情态 | 逐字摘录（节选） | 机器可检解释 | 状态 |
|---|---|---|---|---|---|
| A1 | 3.1.1（JSON页7/正文p4） | 应 | ""图线宽度应根据图纸类型选用"" | 基准线宽 | TEXT |
";

    private const string MinerUJson = @"{ ""pdf_info"": [ { ""page_idx"": 6, ""para_blocks"": [
        { ""type"": ""title"", ""lines"": [ { ""spans"": [ { ""content"": ""3.1 图线"" } ] } ] },
        { ""type"": ""text"",  ""lines"": [ { ""spans"": [ { ""content"": ""图线宽度应根据图纸类型选用"" } ] } ] } ] } ] }";

    private const string Dxf = "0\nSECTION\n2\nENTITIES\n0\nTEXT\n8\n0\n10\n0\n20\n0\n40\n250\n1\n三层平面图\n0\nENDSEC\n0\nEOF\n";

    public ClauseBindingTests()
    {
        _proj = Path.Combine(_root, "proj");
        _agent = Path.Combine(_proj, ".cadagent");
        _std = Path.Combine(_root, "standards-src");
        _pkg = Path.Combine(_root, "pkg");
        Directory.CreateDirectory(_agent);
        Directory.CreateDirectory(_std);
        Directory.CreateDirectory(Path.Combine(_pkg, "rules"));
        File.WriteAllText(Path.Combine(_std, "extraction-electrical.md"), ExtractionMd);
        File.WriteAllText(Path.Combine(_std, "MinerU_建筑电气制图标准__20261120133023.json"), MinerUJson);
        File.WriteAllText(Path.Combine(_root, "plan.dxf"), Dxf);
        // skill.yaml 按 examples/skills/electrical 的必填字段写（strict schema，缺字段会抛）
        File.WriteAllText(Path.Combine(_pkg, "skill.yaml"),
            "name: clause-binding-test\nversion: 1.0.0\ndescription: 条款绑定测试包\n");
        WriteRule("r-verified", "MinerU_建筑电气制图标准#3.1.1");
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch { }
    }

    private void WriteRule(string id, string? clauseRef, string legacyExcerpt = "图线宽度应根据图纸类型选用")
    {
        string refLine = clauseRef is null ? "" : $"clauseRef: {clauseRef}\n";
        // check.type 用仓库真实检查器 kind（brief R2 约定：text-values 不存在于 src/CadAgent.Data/Checks/，
        // 换成 lineweight-group——LineweightChecker，与条文主题「图线宽度/基准线宽」对应）。
        File.WriteAllText(Path.Combine(_pkg, "rules", id + ".yaml"), $@"
id: {id}
source:
  standard: GB/T 50786-2012
  clause: {(clauseRef is null ? "1.0.1" : clauseRef.Split('#')[1])}
  excerpt: {(clauseRef is null ? legacyExcerpt : "")}
  verification: pending-original
force: recommended
severity: low
check:
  type: lineweight-group
  params: {{}}
{refLine}");
    }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.Append("--project").Append(_proj).Append("--standards").Append(_std).ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    private List<string> Kinds() =>
        new SqliteAuditStore(Path.Combine(_agent, "audit.db")).ReadAll().Select(r => r.Entry.Kind).ToList();

    [Fact]
    public void VerifyRule_VerifiedClauseRef_BindsAndAudits()
    {
        Run("clause", "index");
        var (code, stdout, _) = Run("clause", "verify", "--rule", "r-verified", "--skill", _pkg);
        Assert.Equal(0, code);
        Assert.Contains("图线宽度应根据图纸类型选用", stdout);       // Excerpt 由索引填充
        Assert.Contains("source-text", stdout);
        Assert.Contains("clause-verified", Kinds());
    }

    [Fact]
    public void VerifyRule_RawOnlyClauseRef_DefaultRejects()
    {
        WriteRule("r-raw", "MinerU_建筑电气制图标准#3.1");
        Run("clause", "index");
        var (code, _, err) = Run("clause", "verify", "--rule", "r-raw", "--skill", _pkg);
        Assert.Equal(1, code);
        Assert.Contains("原始层", err);
    }

    [Fact]
    public void VerifyRule_RawOnlyClauseRef_AllowUnverified_BindsAndAuditsAllowance()
    {
        WriteRule("r-raw", "MinerU_建筑电气制图标准#3.1");
        Run("clause", "index");
        var (code, stdout, _) = Run("clause", "verify", "--rule", "r-raw", "--skill", _pkg, "--allow-unverified");
        Assert.Equal(0, code);
        Assert.Contains("pending-original", stdout);
        Assert.Contains("clause-unverified-allowed", Kinds());
    }

    [Fact]
    public void VerifyRule_LegacyRuleWithoutClauseRef_WorksWithoutIndex()
    {
        WriteRule("r-legacy", null);
        var (code, stdout, _) = Run("clause", "verify", "--rule", "r-legacy", "--skill", _pkg);
        Assert.Equal(0, code);
        Assert.Contains("legacy", stdout, StringComparison.OrdinalIgnoreCase);   // 报告须点明 legacy 路径
    }

    [Fact]
    public void VerifyRule_ClauseRefWithoutIndex_ExitsOne()
    {
        var (code, _, err) = Run("clause", "verify", "--rule", "r-verified", "--skill", _pkg);
        Assert.Equal(1, code);
        Assert.Contains("索引", err);
    }

    [Fact]
    public void VerifyRule_ClauseRefWithStaleIndex_ExitsOne()
    {
        Run("clause", "index");
        File.AppendAllText(Path.Combine(_std, "extraction-electrical.md"), "\n（源已变）\n");
        var (code, _, err) = Run("clause", "verify", "--rule", "r-verified", "--skill", _pkg);
        Assert.Equal(1, code);
        Assert.Contains("过期", err);
    }

    [Fact]
    public void Check_WithClauseRefRule_BindsWithoutError()
    {
        Run("clause", "index");
        var (code, _, err) = Run("check", "--drawing", Path.Combine(_root, "plan.dxf"), "--skill", _pkg);
        Assert.Equal(0, code);                        // 绑定成功即正常执行（recommended 规则不致 exit 1）
        Assert.DoesNotContain("条款绑定失败", err);
    }

    [Fact]
    public void Check_RawOnlyRuleWithoutFlag_ExitsOneWithRuleId()
    {
        WriteRule("r-raw", "MinerU_建筑电气制图标准#3.1");
        Run("clause", "index");
        var (code, _, err) = Run("check", "--drawing", Path.Combine(_root, "plan.dxf"), "--skill", _pkg);
        Assert.Equal(1, code);
        Assert.Contains("r-raw", err);
    }

    /// <summary>
    /// 终审修复波 R5：legacy 摘录回指同样双侧换行归一——说明书源 CRLF 两行正文（Text 以 \n 连接），
    /// 手写摘录携带 \r\n（Windows 侧 YAML 双引号转义）不得误报「未逐字出现」。
    /// </summary>
    [Fact]
    public void VerifyRule_LegacyExcerptWithCrlfNewlines_MatchesNormalizedText()
    {
        Directory.CreateDirectory(Path.Combine(_agent, "clauses-src"));
        File.WriteAllText(Path.Combine(_agent, "clauses-src", "manual.md"),
            "## 1.0 说明\r\n\r\nline1\r\nline2\r\n");
        // YAML 双引号标量 \r\n 转义 → Source.Excerpt 携带 CRLF（与索引 Text 的 \n 异形同义）
        File.WriteAllText(Path.Combine(_pkg, "rules", "r-legacy-crlf.yaml"), @"
id: r-legacy-crlf
source:
  standard: GB/T 50786-2012
  clause: 1.0.1
  excerpt: ""line1\r\nline2""
  verification: pending-original
force: recommended
severity: low
check:
  type: lineweight-group
  params: {}
");
        Run("clause", "index");
        var (code, _, err) = Run("clause", "verify", "--rule", "r-legacy-crlf", "--skill", _pkg);
        Assert.True(code == 0, err);
    }

    /// <summary>合并前补强 ②-1：legacy 手写摘录未在任何已核验条目 Text 中逐字出现 → exit 1 且 stderr 含「逐字」。</summary>
    [Fact]
    public void VerifyRule_LegacyExcerptNotInAnyVerifiedText_ExitsOneWithVerbatimHint()
    {
        WriteRule("r-legacy-miss", null, "该摘录句未在任何已核验条款中出现。");
        Run("clause", "index");
        var (code, _, err) = Run("clause", "verify", "--rule", "r-legacy-miss", "--skill", _pkg);
        Assert.Equal(1, code);
        Assert.Contains("逐字", err);
    }

    /// <summary>
    /// 合并前补强 ②-2：ClauseRef 命中条目但条目 Text 为空（手写 index JSON 构造，经真实
    /// ClauseIndexStore.Save/Current 哈希门）→ 绑定后 Excerpt 为空 → exit 1 且 stderr 含「Excerpt 为空」。
    /// </summary>
    [Fact]
    public void VerifyRule_ClauseRefEntryWithEmptyText_ExitsOneWithEmptyExcerpt()
    {
        var hashes = ClauseIndexBuilder.HashSources(_std, Path.Combine(_agent, "clauses-src"));
        var emptyText = new ClauseRecord("MinerU_建筑电气制图标准#3.1.1", "MinerU_建筑电气制图标准", null,
            "pending-original", "3.1.1", "图线", "", null, null,
            ClauseLayer.Verified, "source-text", 7, 4, "standards-src/extraction-electrical.md", ClauseFlags.None);
        ClauseIndexStore.Save(ClauseIndexStore.PathFor(_agent),
            new ClauseIndex(new[] { emptyText }, hashes, Array.Empty<string>()));
        var (code, _, err) = Run("clause", "verify", "--rule", "r-verified", "--skill", _pkg);
        Assert.Equal(1, code);
        Assert.Contains("Excerpt 为空", err);
    }
}
