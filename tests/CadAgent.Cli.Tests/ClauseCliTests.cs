using System.Text.Json;
using CadAgent.Cli;
using CadAgent.Core;          // SqliteAuditStore/AuditRecord 在 CadAgent.Core（brief 仅列 Core.Audit，编译不过——补 using）
using CadAgent.Core.Audit;
using CadAgent.Data.Clauses;

namespace CadAgent.Cli.Tests;

/// <summary>切片#7 T7：clause index/search/show/verify。--standards 显式指源目录（不依赖 CWD）。</summary>
public class ClauseCliTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "clause-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string _proj, _agent, _std;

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

    public ClauseCliTests()
    {
        _proj = Path.Combine(_root, "proj");
        _agent = Path.Combine(_proj, ".cadagent");
        _std = Path.Combine(_root, "standards-src");
        Directory.CreateDirectory(_agent);
        Directory.CreateDirectory(_std);
        File.WriteAllText(Path.Combine(_std, "extraction-electrical.md"), ExtractionMd);
        File.WriteAllText(Path.Combine(_std, "MinerU_建筑电气制图标准__20261120133023.json"), MinerUJson);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch { }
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
    public void Index_BuildsIndexAndAuditsAfterSave()
    {
        var (code, stdout, _) = Run("clause", "index");
        Assert.Equal(0, code);
        Assert.True(File.Exists(Path.Combine(_agent, "clause-index.json")));
        Assert.Contains("clause-index-built", Kinds());
        Assert.Contains("entries", stdout);
    }

    [Fact]
    public void Index_NoSources_ExitsOneWithoutWritingIndex()
    {
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(new[] { "clause", "index", "--project", _proj, "--standards",
            Path.Combine(_root, "nope") }, so, se);
        Assert.Equal(1, code);
        Assert.False(File.Exists(Path.Combine(_agent, "clause-index.json")));
        Assert.DoesNotContain("clause-index-built", Kinds());
    }

    [Fact]
    public void Search_WithoutIndex_ExitsOneWithGuidance()
    {
        var (code, _, err) = Run("clause", "search", "线宽");
        Assert.Equal(1, code);
        Assert.Contains("未建", err);
    }

    [Fact]
    public void Search_ByKeyword_ReturnsHit_JsonCarriesVerbatimText()
    {
        Run("clause", "index");
        var (code, stdout, _) = Run("clause", "search", "线宽", "--json");
        Assert.Equal(0, code);
        Assert.Contains("MinerU_建筑电气制图标准#3.1.1", stdout);
        Assert.Contains("图线宽度应根据图纸类型选用", stdout);
    }

    [Fact]
    public void Search_NoHits_ExitsTwo()
    {
        Run("clause", "index");
        var (code, _, _) = Run("clause", "search", "防雷接地");
        Assert.Equal(2, code);
    }

    [Fact]
    public void Search_LayerFilter_RawOnly()
    {
        Run("clause", "index");
        var (code, stdout, _) = Run("clause", "search", "图线", "--layer", "raw", "--json");
        Assert.Equal(0, code);
        Assert.Contains("\"layer\":\"Raw\"", stdout.Replace(" ", ""));
        Assert.DoesNotContain("\"layer\":\"Verified\"", stdout.Replace(" ", ""));
    }

    [Fact]
    public void Search_StaleIndex_ExitsOneWithRebuildHint()
    {
        Run("clause", "index");
        File.AppendAllText(Path.Combine(_std, "extraction-electrical.md"), "\n（源已变）\n");
        var (code, _, err) = Run("clause", "search", "线宽");
        Assert.Equal(1, code);
        Assert.Contains("过期", err);
    }

    [Fact]
    public void Show_KnownId_PrintsVerbatimText_UnknownExitsOne()
    {
        Run("clause", "index");
        var (code, stdout, _) = Run("clause", "show", "MinerU_建筑电气制图标准#3.1.1");
        Assert.Equal(0, code);
        Assert.Contains("图线宽度应根据图纸类型选用", stdout);
        var (code2, _, err2) = Run("clause", "show", "STD#9.9.9");
        Assert.Equal(1, code2);
        Assert.Contains("不存在", err2);
    }

    [Fact]
    public void Verify_VerifiedEntry_PassesAndAudits()
    {
        Run("clause", "index");
        var (code, stdout, _) = Run("clause", "verify", "MinerU_建筑电气制图标准#3.1.1");
        Assert.Equal(0, code);
        Assert.Contains("clause-verified", Kinds());
        Assert.Contains("通过", stdout);
    }

    [Fact]
    public void Verify_TamperedText_FailsExitOne()
    {
        Run("clause", "index");
        string path = Path.Combine(_agent, "clause-index.json");
        File.WriteAllText(path, File.ReadAllText(path).Replace("图线宽度应根据图纸类型选用", "篡改后的文本"));
        // brief 逐字行在上。但 ClauseIndexStore.Save 用默认 JsonSerializer（非 ASCII 转义为 \uXXXX），
        // 字面替换不命中——补打转义形态（语义不变：篡改已存 Text 使其不再逐字回指）。
        string esc = JsonSerializer.Serialize("图线宽度应根据图纸类型选用").Trim('"');
        File.WriteAllText(path, File.ReadAllText(path).Replace(esc, "篡改后的文本"));
        var (code, _, err) = Run("clause", "verify", "MinerU_建筑电气制图标准#3.1.1");
        Assert.Equal(1, code);
        Assert.Contains("逐字", err);      // 回指失败字样：Text 未在源文件逐字出现
    }

    [Fact]
    public void UnknownSubcommand_ExitsOne()
    {
        var (code, _, err) = Run("clause", "nope");
        Assert.Equal(1, code);
        Assert.Contains("nope", err);
    }

    // ===== 终审修复波 R5/R6 =====

    /// <summary>
    /// R5：CRLF 源多行正文回指不得误报——说明书 md 用 CRLF 行尾（2 行正文），建索引后
    /// `clause verify <id>` 须 exit 0（修复前 Text 以 \n 连接、源文以 \r\n 存在，恒误报）。
    /// </summary>
    [Fact]
    public void Verify_CrlfSourceMultilineText_Passes()
    {
        Directory.CreateDirectory(Path.Combine(_agent, "clauses-src"));
        File.WriteAllText(Path.Combine(_agent, "clauses-src", "manual.md"),
            "## 1.0 说明\r\n\r\n第一行正文。\r\n第二行正文。\r\n");
        Run("clause", "index");
        var (code, _, err) = Run("clause", "verify", "manual#1.0");
        Assert.True(code == 0, err);
    }

    /// <summary>R6：--limit 负值是用法错误（stderr + exit 1）；0=不限是既定语义。</summary>
    [Fact]
    public void Search_NegativeLimit_ExitsOne()
    {
        Run("clause", "index");
        var (code, _, err) = Run("clause", "search", "图线", "--limit", "-1");
        Assert.Equal(1, code);
        Assert.Contains("0=不限", err);
    }

    /// <summary>R6：--limit 0 表示不限（命中数与默认上限一致，且大于显式小上限）。</summary>
    [Fact]
    public void Search_ZeroLimit_MeansUnlimited()
    {
        Run("clause", "index");
        var (code, out0, _) = Run("clause", "search", "图线", "--limit", "0", "--json");
        Assert.Equal(0, code);
        var (code2, outDef, _) = Run("clause", "search", "图线", "--json");
        Assert.Equal(0, code2);
        var (code3, out1, _) = Run("clause", "search", "图线", "--limit", "1", "--json");
        Assert.Equal(0, code3);
        int Count(string s) => s.Split("\"id\":").Length - 1;
        Assert.Equal(Count(outDef), Count(out0));     // 0=不限
        Assert.True(Count(out0) > 1);                 // 夹具至少命中 verified+raw 两条
        Assert.Equal(1, Count(out1));
    }

    // ===== 合并前补强（limit 钉死 / CLI 表层分支）=====

    /// <summary>
    /// limit 语义钉死：程序生成 25 行 extraction md（3.1.1~3.1.25，摘录各异同含「公共」）——
    /// `--limit 0` 命中 25（不限）、缺省命中 20（默认上限 20）、`--limit 21` 命中 21。
    /// 0 若被改作默认 20、或默认被改宽/改窄，三断言必红。
    /// </summary>
    [Fact]
    public void Search_LimitSemantics_ZeroUnlimited_Default20_ExplicitExact()
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("## 3. 规则条文清单\n\n");
        sb.Append("| # | 条文 | 情态 | 逐字摘录（节选） | 机器可检解释 | 状态 |\n");
        sb.Append("|---|---|---|---|---|---|\n");
        for (int i = 1; i <= 25; i++)
            sb.Append($"| A{i} | 3.1.{i} | 应 | \"公共基准条文摘录第{i}条内容各不相同。\" | 解释 | TEXT |\n");
        File.WriteAllText(Path.Combine(_std, "extraction-limit.md"), sb.ToString());
        Run("clause", "index");
        int Count(string s) => s.Split("\"id\":").Length - 1;
        var (c0, out0, _) = Run("clause", "search", "公共", "--limit", "0", "--json");
        var (c1, outDef, _) = Run("clause", "search", "公共", "--json");
        var (c2, out21, _) = Run("clause", "search", "公共", "--limit", "21", "--json");
        Assert.Equal(0, c0);
        Assert.Equal(0, c1);
        Assert.Equal(0, c2);
        Assert.Equal(25, Count(out0));    // 0=不限（25 行全出）
        Assert.Equal(20, Count(outDef));  // 缺省默认 20
        Assert.Equal(21, Count(out21));   // 显式上限逐字生效
    }

    /// <summary>表层分支：--layer 非法值是用法错误（stderr + exit 1，先于索引加载）。</summary>
    [Fact]
    public void Search_InvalidLayer_ExitsOneWithUsage()
    {
        var (code, _, err) = Run("clause", "search", "线宽", "--layer", "bogus");
        Assert.Equal(1, code);
        Assert.Contains("--layer", err);
    }

    /// <summary>表层分支：--limit 非整数是用法错误（stderr + exit 1，先于索引加载）。</summary>
    [Fact]
    public void Search_NonIntegerLimit_ExitsOneWithUsage()
    {
        var (code, _, err) = Run("clause", "search", "线宽", "--limit", "abc");
        Assert.Equal(1, code);
        Assert.Contains("--limit", err);
    }

    /// <summary>表层分支：show 遇两条同 Id（手写 index）→ 歧义标注（多条/引用将被拒载），exit 0。</summary>
    [Fact]
    public void Show_TwoEntriesSameId_PrintsAmbiguityWarning()
    {
        var hashes = ClauseIndexBuilder.HashSources(_std, Path.Combine(_agent, "clauses-src"));
        ClauseRecord Mk(string text) => new("STD#3.1.1", "STD", null, "pending-original", "3.1.1", "图线",
            text, null, null, ClauseLayer.Verified, "source-text", 7, 4,
            "standards-src/extraction-electrical.md", ClauseFlags.Duplicate);
        ClauseIndexStore.Save(ClauseIndexStore.PathFor(_agent),
            new ClauseIndex(new[] { Mk("第一条文本。"), Mk("第二条文本。") }, hashes, Array.Empty<string>()));
        var (code, stdout, _) = Run("clause", "show", "STD#3.1.1");
        Assert.Equal(0, code);
        Assert.Contains("多条", stdout);
        Assert.Contains("歧义", stdout);
    }

    /// <summary>表层分支：无 --standards 时 ResolveStandardsDir 从 CWD 向上查找 standards-src（嵌套目录命中）。</summary>
    [Fact]
    public void Index_WithoutStandardsOption_ResolvesStandardsDirWalkingUp()
    {
        string nested = Path.Combine(_root, "a", "b", "c");
        Directory.CreateDirectory(nested);
        string cwd = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(nested);     // 潜 3 层 → 向上命中 _root/standards-src（夹具已写源）
            var so = new StringWriter(); var se = new StringWriter();
            int code = CommandRouter.Run(new[] { "clause", "index", "--project", _proj }, so, se);
            Assert.Equal(0, code);
            Assert.True(File.Exists(Path.Combine(_agent, "clause-index.json")));
        }
        finally { Directory.SetCurrentDirectory(cwd); }
    }
}
