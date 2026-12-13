# 规范条文文本知识面（切片 #7）实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 把 `standards-src` 的双层语料与项目说明书切成条款级索引，提供纯检索（无 LLM/零出境）与规则侧 `ClauseRef` 引用绑定，使审图引用链单一真相且逐字可核。

**Architecture:** Core 纯记录（ClauseRecord/ClauseIndex/ClauseAllowance）+ Data 引擎（三个切分器、索引构建/存取、BM25 检索、ClauseResolver）+ CLI（`clause index/search/show/verify`）+ 规则消费入口绑定（`LoadRuleSet` 扩展）。派生 JSON 索引落 `agentDir/clause-index.json`，源哈希守卫 stale。

**Tech Stack:** .NET 8 / C# / xUnit / System.Text.Json（沿用既有依赖，不新增包；无嵌入、无网络）。

**Spec:** `docs/superpowers/specs/2026-12-13-clause-knowledge-surface-design.md`（已提交 68bf86f；与本计划冲突以 spec 为准）。

## Global Constraints

- 冻结契约不得改语义：RoomCandidate/ObstacleItem/SemanticOverlay/**Rule 既有 8 参构造逐字兼容**、SkillSet/SkillPackage 形状不改（SkillPackage 是 sealed class，重建而非 `with`）。
- `Rule` 只加**可选尾参** `string? ClauseRef = null`；`RuleLoader` DTO 加 `clauseRef` 解析；无 ClauseRef 的 legacy 规则路径零成本、零行为变化。
- **逐字保真**：`Text` 仅剥外层引号；截断 `…`→`Truncated`、⚠→`OcrSuspect`；**`Interpretation`（机器可检解释）绝不进 `Text`/`Excerpt`**。
- **引用链只用已核验层**：原始层（Raw）仅在 `--allow-unverified` 显式放行时填充且标 `pending-original` + 记审计；完全未命中始终拒载。
- **歧义/缺失 fail-closed**：Duplicate、未命中、索引 stale、YAML `Source.Standard/Clause` 与索引不一致 → 拒载（stderr 明文 + exit 1，不记账）。
- 确定性：索引 JSON **无时间戳**；条目按 `(StandardKey, Clause, Layer, SourceFile)` Ordinal 排序；BM25 同分按 Id Ordinal；无 LLM、无网络、无嵌入。
- ID 归一：`StandardKey` = 源文件 stem 去掉 `__<数字>` 后缀（如 `MinerU_建筑电气制图标准__20261120133023` → `MinerU_建筑电气制图标准`）；`Clause` 款归一 `3.4.1 款1` → `3.4.1-1`；`Id = "{StandardKey}#{Clause}"`。
- 源位置：仓库级 `standards-src/`（`extraction-*.md` 已核验层 + `MinerU_*.json` 原始层）；项目级 `agentDir/clauses-src/*.md`（说明书，人工锚点）；索引 `agentDir/clause-index.json`。
- CLI 惯例：agentDir 由 `--project` 派生（无 `--agent-dir`）；**先落盘后审计**；exit 0/1/2（2=无命中）；审计 kind `clause-index-built` / `clause-verified` / `clause-unverified-allowed`（AuditEntry 的 source 字段用 `"clause"`）；`clause` 子命令**无 `--drawing`**（纯文本面，不碰图纸）。
- 测试基线：以 worktree 创建后**实跑**为准（预期 Core≈345、Data≈1049、Cli≈460，0 失败；跳过数以主检出实跑为准——主检出有真实语料，语料门控用例会转真执行）。每个任务报告须写实际基线数字，后续任务以「上一任务报告的实跑基线」为准，不采信本文件的预期值。
- worktree 门禁：跑全量前确认根目录 `standards-src` 在（不在则从主检出 `E:\随机任务 ·Qoder·\standards-src` 复制，不入 git）。
- 提交身份用环境变量（不改 git config）：`GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com`；绝不 `git push`。

---

### Task 1: Core 记录 + Rule.ClauseRef 加性

**Files:**
- Create: `src/CadAgent.Core/Clauses/ClauseModel.cs`
- Modify: `src/CadAgent.Core/Rules/RuleModel.cs`（Rule 加可选尾参）
- Modify: `src/CadAgent.Core/Rules/RuleLoader.cs`（RuleDto 加 `clauseRef`；Validate 传参）
- Test: `tests/CadAgent.Core.Tests/ClauseModelTests.cs`

**Interfaces:**
- Consumes: 既有 `Rule`/`RuleSource`/`RuleForce`/`RuleSeverity`/`RuleScope`/`CheckSpec`（namespace `CadAgent.Core`）。
- Produces（后续任务逐字依赖）：
  - `enum ClauseLayer { Verified, Raw }`
  - `[Flags] enum ClauseFlags { None=0, OcrSuspect=1, Truncated=2, IdentityPending=4, TablePresent=8, Duplicate=16 }`
  - `ClauseRecord(string Id, string StandardKey, string? Standard, string StandardVerification, string Clause, string? Title, string Text, string? Interpretation, string? Modal, ClauseLayer Layer, string Verification, int? PageJson, int? PageText, string SourceFile, ClauseFlags Flags)`
  - `ClauseIndex(IReadOnlyList<ClauseRecord> Entries, IReadOnlyDictionary<string,string> SourceHashes, IReadOnlyList<string> Skipped)`
  - `ClauseAllowance(string RuleId, string ClauseId, string SourceFile)`（未核验放行记账载荷）
  - `static class ClauseDuplicateMarker { public static IReadOnlyList<ClauseRecord> Mark(IReadOnlyList<ClauseRecord> entries) }`（同 Id 多条 → 全部 `Flags |= Duplicate`）
  - `Rule(..., string Suggestion, string? ClauseRef = null)`（第 9 参可选尾参）

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Core.Tests/ClauseModelTests.cs`：

```csharp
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
  excerpt: ""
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
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --nologo -v q`
Expected: FAIL（CS0246 `ClauseRecord`/`ClauseIndex`/`ClauseDuplicateMarker` 未定义；`ClauseRef` 不存在）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Core/Clauses/ClauseModel.cs`：

```csharp
namespace CadAgent.Core;

/// <summary>条款层：Verified=已核验（可进引用链）；Raw=原始转换件（仅可检索）。</summary>
public enum ClauseLayer { Verified, Raw }

[Flags]
public enum ClauseFlags
{
    None = 0,
    OcrSuspect = 1,       // ⚠ OCR/转换存疑
    Truncated = 2,        // 摘录含 …（节选）
    IdentityPending = 4,  // 标准身份（标准号等）待原件确认
    TablePresent = 8,     // 条款依赖表格/图形（不可作几何依据）
    Duplicate = 16,       // 同 Id 多条（条文被拆块等）
}

/// <summary>
/// 切片#7：条款记录。Text 是唯一可进 Rule.Source.Excerpt 的字段（逐字原文）；
/// Interpretation 是解读，绝不进 Excerpt（不变量 3）。
/// </summary>
public sealed record ClauseRecord(
    string Id, string StandardKey, string? Standard, string StandardVerification,
    string Clause, string? Title, string Text, string? Interpretation, string? Modal,
    ClauseLayer Layer, string Verification, int? PageJson, int? PageText,
    string SourceFile, ClauseFlags Flags);

/// <summary>派生索引：条目 + 源哈希（stale 判据）+ 跳过清单（披露，不静默丢）。无时间戳。</summary>
public sealed record ClauseIndex(
    IReadOnlyList<ClauseRecord> Entries,
    IReadOnlyDictionary<string, string> SourceHashes,
    IReadOnlyList<string> Skipped);

/// <summary>未核验放行记账载荷（ruleId + clauseId + 来源文件）。</summary>
public sealed record ClauseAllowance(string RuleId, string ClauseId, string SourceFile);

/// <summary>同 Id 多条标记（拆块等）：全部打 Duplicate，ClauseRef 解析遇之拒载（歧义不猜）。</summary>
public static class ClauseDuplicateMarker
{
    public static IReadOnlyList<ClauseRecord> Mark(IReadOnlyList<ClauseRecord> entries)
    {
        var dup = entries.GroupBy(e => e.Id, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToHashSet(StringComparer.Ordinal);
        return entries
            .Select(e => dup.Contains(e.Id) ? e with { Flags = e.Flags | ClauseFlags.Duplicate } : e)
            .ToList();
    }
}
```

`src/CadAgent.Core/Rules/RuleModel.cs` 的 `Rule` 记录改为（既有 8 参构造逐字兼容）：

```csharp
public sealed record Rule(
    string Id,
    RuleSource Source,
    string Modal,
    RuleForce Force,
    RuleSeverity Severity,
    RuleScope Scope,
    CheckSpec Check,
    string Suggestion,
    // 切片#7 加性尾参：条款引用（"{StandardKey}#{Clause}"）；非空时 Excerpt 由索引运行时填充。
    string? ClauseRef = null);
```

`src/CadAgent.Core/Rules/RuleLoader.cs`：`RuleDto` 加 `public string? ClauseRef { get; set; }`；`Validate` 的 `new Rule(...)` 末尾加 `dto.ClauseRef`（其余逐字不动）。

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --nologo -v q`
Expected: PASS（5 新例全绿；既有 Core 用例 0 失败——加性契约验证）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Core/Clauses/ClauseModel.cs src/CadAgent.Core/Rules/RuleModel.cs src/CadAgent.Core/Rules/RuleLoader.cs tests/CadAgent.Core.Tests/ClauseModelTests.cs
git commit -m "feat(core): 条款记录模型与 Rule.ClauseRef 加性尾参"
```

### Task 2: ExtractionMdSegmenter（已核验层切分）

**Files:**
- Create: `src/CadAgent.Data/Clauses/ExtractionMdSegmenter.cs`
- Test: `tests/CadAgent.Data.Tests/ExtractionMdSegmenterTests.cs`

**Interfaces:**
- Consumes: Task 1 的 `ClauseRecord`/`ClauseFlags`/`ClauseLayer`/`ClauseDuplicateMarker`。
- Produces:
  - `ExtractionSegmentResult(IReadOnlyList<ClauseRecord> Entries, IReadOnlyList<string> Skipped)`
  - `ExtractionMdSegmenter.Segment(string markdown, string sourceFile) → ExtractionSegmentResult`
  - 语义：`sourceFile` 传**仓库相对路径**（如 `standards-src/extraction-electrical.md`）；两遍扫描（先身份段后规则段，与出现次序无关）；`## 3. 规则条文清单` 段内 6 列表格行→条目；条文列 `^(?<clause>\d+(?:\.\d+)+)(?:\s*款\s*(?<kuan>\d+))?`→`Clause`（款归一 `-N`）；页码 `JSON页(\d+)`/`正文p(\d+)`；摘录列取**首个 ASCII 引号片段**为 `Text`（无引号→Skipped，不猜）；`⚠`→`OcrSuspect`、`…`→`Truncated`、状态含 `VISUAL`→`TablePresent`；情态列→`Modal`；**解释列→`Interpretation`（绝不进 Text）**；`StandardKey` 取身份段「源文件」行的 `MinerU_*.json` stem 去 `__<数字>`；标准号在源内→`StandardVerification=source-text`，仅外部核对→`external-corroborated`+`IdentityPending`，皆无→`pending-original`；条目按文件内标记 Duplicate（`ClauseDuplicateMarker.Mark`）。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/ExtractionMdSegmenterTests.cs`：

```csharp
using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ExtractionMdSegmenterTests
{
    private const string Source = "standards-src/extraction-electrical.md";

    private const string Md = @"
# 《建筑电气制图标准》制图规则清单

## 1. 标准身份

| 项 | 值 | 依据 |
|---|---|---|
| 标题 | 建筑电气制图标准 | 源文件名 |
| 源文件 | `E:\x\standards-src\MinerU_建筑电气制图标准__20261120133023.json`（MinerU 转换，76 页） | 源文件名 |
| 标准号/年份 | **转换件内不存在** ⚠（全文检索 0 命中） | checks.txt |
| 外部核对（非源内证据） | GB/T 50786-2012，2012-05-28 发布 | 公开书目 |

## 2. 章节骨架

| 项 | 值 |
|---|---|
| 3.1 图线 | 正文p4 |

## 3. 规则条文清单

### A. 图线 / 线宽（3.1）

| # | 条文 | 情态 | 逐字摘录（节选） | 机器可检解释 | 状态 |
|---|---|---|---|---|---|
| A1 | 3.1.1（JSON页7/正文p4） | 应+宜 | ""图线宽度（b）应根据图纸的类型"" | 基准线宽 b ∈ {0.5, 0.7, 1.0} mm | TEXT |
| D1 | 3.4.1 款1（JSON页9） | 宜 | ""宜在用电设备的图形符号附近标注其额定功率"" | 邻域存在性 | TEXT |
| A5 | 3.1.5（JSON页7–8，表3.1.5+续表） | 宜 | ""建筑电气专业常用的制图图线…规定""（⚠ 句号缺失、条文被拆为两块） | 线宽比例组 {b, 0.7b} | SEMI+VISUAL |
| A5b | 3.1.5（JSON页8） | 宜 | ""续表内容"" | 解释 | VISUAL |
| X | 无条款号 | 宜 | ""x"" | y | TEXT |
| Y | 3.9.9 | 宜 |
";

    private static ExtractionSegmentResult Seg() => ExtractionMdSegmenter.Segment(Md, Source);

    [Fact]
    public void Segment_ParsesClauseKuanAndPageAnchors()
    {
        var r = Seg();
        var a1 = r.Entries.Single(e => e.Clause == "3.1.1");
        Assert.Equal("MinerU_建筑电气制图标准#3.1.1", a1.Id);
        Assert.Equal("MinerU_建筑电气制图标准", a1.StandardKey);
        Assert.Equal(7, a1.PageJson);
        Assert.Equal(4, a1.PageText);
        Assert.Equal("应+宜", a1.Modal);
        Assert.Equal(ClauseLayer.Verified, a1.Layer);
        Assert.Equal("source-text", a1.Verification);
        Assert.Equal(Source, a1.SourceFile);

        var d1 = r.Entries.Single(e => e.Clause == "3.4.1-1");     // 款归一
        Assert.Equal(9, d1.PageJson);
        Assert.Null(d1.PageText);
    }

    [Fact]
    public void Segment_TextIsVerbatimQuoteAndNeverContainsInterpretation()
    {
        var a1 = Seg().Entries.Single(e => e.Clause == "3.1.1");
        Assert.Equal("图线宽度（b）应根据图纸的类型", a1.Text);          // 逐字、剥外层引号
        Assert.Equal("基准线宽 b ∈ {0.5, 0.7, 1.0} mm", a1.Interpretation);
        Assert.DoesNotContain("基准线宽", a1.Text);
        Assert.DoesNotContain("b ∈", a1.Text);
    }

    [Fact]
    public void Segment_FlagsOcrTruncatedVisualAndIdentityPending()
    {
        var r = Seg();
        var a5 = r.Entries.First(e => e.Clause == "3.1.5");
        Assert.True(a5.Flags.HasFlag(ClauseFlags.OcrSuspect));
        Assert.True(a5.Flags.HasFlag(ClauseFlags.Truncated));
        Assert.True(a5.Flags.HasFlag(ClauseFlags.TablePresent));
        Assert.True(a5.Flags.HasFlag(ClauseFlags.IdentityPending));
        Assert.All(r.Entries, e => Assert.True(e.Flags.HasFlag(ClauseFlags.IdentityPending)));   // 源内无标准号
    }

    [Fact]
    public void Segment_Identity_StandardOnlyExternallyCorroborated()
    {
        var a1 = Seg().Entries.Single(e => e.Clause == "3.1.1");
        Assert.Equal("GB/T 50786-2012", a1.Standard);
        Assert.Equal("external-corroborated", a1.StandardVerification);
    }

    [Fact]
    public void Segment_DuplicateClause_MarksBothEntries()
    {
        var r = Seg();
        var dup = r.Entries.Where(e => e.Clause == "3.1.5").ToList();
        Assert.Equal(2, dup.Count);
        Assert.All(dup, e => Assert.True(e.Flags.HasFlag(ClauseFlags.Duplicate)));
    }

    [Fact]
    public void Segment_MalformedRows_GoToSkippedWithReasons()
    {
        var r = Seg();
        Assert.Equal(2, r.Skipped.Count);
        Assert.Contains(r.Skipped, s => s.Contains("条文列无条款号"));
        Assert.Contains(r.Skipped, s => s.Contains("列数"));
        Assert.DoesNotContain(r.Entries, e => e.Clause == "3.9.9");
    }

    [Fact]
    public void Segment_RowsOutsideRulesSection_NotCollected()
    {
        var r = Seg();
        Assert.DoesNotContain(r.Entries, e => e.Text.Contains("正文p4") && e.Clause == "3.1");
        Assert.All(r.Entries, e => Assert.NotEqual("3.1", e.Clause));   // §2 骨架行不进条目
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q`
Expected: FAIL（CS0246 `ExtractionMdSegmenter`/`ExtractionSegmentResult` 未定义）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Data/Clauses/ExtractionMdSegmenter.cs`：

```csharp
using System.Text.RegularExpressions;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

public sealed record ExtractionSegmentResult(IReadOnlyList<ClauseRecord> Entries, IReadOnlyList<string> Skipped);

/// <summary>
/// 切片#7：已核验层切分（extraction-*.md）。两遍扫描：先身份段（标准身份表），再规则段
/// （## 3. 规则条文清单 的 6 列表格）。Text 只取摘录列首个引号片段（逐字）；解释列进
/// Interpretation（不变量 3）；⚠/…/VISUAL/身份待确认 记 Flags；解析失败行入 Skipped 披露。
/// </summary>
public static class ExtractionMdSegmenter
{
    private static readonly Regex ClauseRx = new(@"^(?<clause>\d+(?:\.\d+)+)(?:\s*款\s*(?<kuan>\d+))?", RegexOptions.Compiled);
    private static readonly Regex JsonPageRx = new(@"JSON页\s*(?<n>\d+)", RegexOptions.Compiled);
    private static readonly Regex TextPageRx = new(@"正文p\s*(?<n>\d+)", RegexOptions.Compiled);
    private static readonly Regex QuotedRx = new("\"(?<t>[^\"]*)\"", RegexOptions.Compiled);
    private static readonly Regex SourceJsonRx = new(@"(?<name>MinerU_[^`\s\\/]+\.json)", RegexOptions.Compiled);
    private static readonly Regex StdNoRx = new(@"GB(?:/T)?\s*\d+[-—]\d{4}", RegexOptions.Compiled);
    private static readonly Regex StampRx = new(@"__\d+$", RegexOptions.Compiled);

    public static ExtractionSegmentResult Segment(string markdown, string sourceFile)
    {
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var skipped = new List<string>();

        // —— 第一遍：身份段 ——
        string standardKey = Path.GetFileNameWithoutExtension(sourceFile);
        string? standard = null;
        bool sourceHasStdNo = false, external = false;
        for (int i = 0; i < lines.Length; i++)
        {
            if (!lines[i].StartsWith("## ", StringComparison.Ordinal)) continue;
            bool inIdentity = lines[i].Contains("标准身份", StringComparison.Ordinal);
            for (int j = i + 1; j < lines.Length && !lines[j].StartsWith("## ", StringComparison.Ordinal); j++)
            {
                if (!inIdentity || !lines[j].StartsWith("|", StringComparison.Ordinal)) continue;
                var cells = SplitRow(lines[j]);
                if (cells.Count < 2 || IsSeparator(cells)) continue;
                if (cells[0].Contains("源文件", StringComparison.Ordinal))
                {
                    var m = SourceJsonRx.Match(cells[1]);
                    if (m.Success)
                        standardKey = StampRx.Replace(Path.GetFileNameWithoutExtension(m.Groups["name"].Value), "");
                }
                else if (cells[0].Contains("标准号", StringComparison.Ordinal))
                {
                    if (!cells[1].Contains("⚠") && !cells[1].Contains("不存在"))
                    {
                        var m = StdNoRx.Match(cells[1]);
                        if (m.Success) { standard = m.Value; sourceHasStdNo = true; }
                    }
                }
                else if (cells[0].Contains("外部核对", StringComparison.Ordinal))
                {
                    var m = StdNoRx.Match(cells[1]);
                    if (m.Success) { standard ??= m.Value; external = true; }
                }
            }
        }
        string stdVerification = sourceHasStdNo ? "source-text" : external ? "external-corroborated" : "pending-original";
        var identityFlag = sourceHasStdNo ? ClauseFlags.None : ClauseFlags.IdentityPending;

        // —— 第二遍：规则段 ——
        var entries = new List<ClauseRecord>();
        bool inRules = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                inRules = line.Contains("规则条文清单", StringComparison.Ordinal);
                continue;
            }
            if (!inRules || !line.StartsWith("|", StringComparison.Ordinal)) continue;
            var cells = SplitRow(line);
            if (cells.Count == 0 || IsSeparator(cells)) continue;
            if (cells[0] == "#" || cells[0].Contains("条文", StringComparison.Ordinal)) continue;   // 表头
            if (cells.Count != 6) { skipped.Add($"{sourceFile}:{i + 1}: 列数 {cells.Count}≠6"); continue; }
            var cm = ClauseRx.Match(cells[1]);
            if (!cm.Success) { skipped.Add($"{sourceFile}:{i + 1}: 条文列无条款号"); continue; }
            string clause = cm.Groups["clause"].Value +
                            (cm.Groups["kuan"].Success ? "-" + cm.Groups["kuan"].Value : "");
            var qm = QuotedRx.Match(cells[3]);
            if (!qm.Success || qm.Groups["t"].Value.Length == 0)
            { skipped.Add($"{sourceFile}:{i + 1}: 摘录列无引号片段"); continue; }
            string text = qm.Groups["t"].Value;

            var flags = identityFlag;
            if (cells[3].Contains("⚠")) flags |= ClauseFlags.OcrSuspect;
            if (text.Contains("…")) flags |= ClauseFlags.Truncated;
            if (cells[5].Contains("VISUAL")) flags |= ClauseFlags.TablePresent;

            entries.Add(new ClauseRecord(
                $"{standardKey}#{clause}", standardKey, standard, stdVerification,
                clause, null, text, cells[4], cells[2],
                ClauseLayer.Verified, "source-text",
                TryInt(JsonPageRx, cells[1]), TryInt(TextPageRx, cells[1]),
                sourceFile, flags));
        }
        return new ExtractionSegmentResult(ClauseDuplicateMarker.Mark(entries), skipped);
    }

    private static List<string> SplitRow(string line)
    {
        var parts = line.Trim().Trim('|').Split('|');
        return parts.Select(p => p.Trim()).ToList();
    }

    private static bool IsSeparator(List<string> cells) =>
        cells.Count > 0 && cells.All(c => c.Length > 0 && c.All(ch => ch == '-' || ch == ':'));

    private static int? TryInt(Regex rx, string cell)
    {
        var m = rx.Match(cell);
        return m.Success && int.TryParse(m.Groups["n"].Value, out int v) ? v : null;
    }
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q`
Expected: PASS（7 新例全绿）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Clauses/ExtractionMdSegmenter.cs tests/CadAgent.Data.Tests/ExtractionMdSegmenterTests.cs
git commit -m "feat(clauses): 已核验层切分（extraction 表格→条款记录）"
```

### Task 3: MinerUJsonSegmenter + ManualDocSegmenter（原始层与说明书层）

**Files:**
- Create: `src/CadAgent.Data/Clauses/MinerUJsonSegmenter.cs`
- Create: `src/CadAgent.Data/Clauses/ManualDocSegmenter.cs`
- Test: `tests/CadAgent.Data.Tests/MinerUJsonSegmenterTests.cs`
- Test: `tests/CadAgent.Data.Tests/ManualDocSegmenterTests.cs`

**Interfaces:**
- Consumes: Task 1 记录；Task 2 的 `ExtractionSegmentResult`（同形状复用）。
- Produces:
  - `MinerUJsonSegmenter.Segment(string json, string sourceFile) → ExtractionSegmentResult`——`pdf_info[].para_blocks[]` 顺序扫描：带条款号的 `title` 块开启条款（`Title`=条款号后余文），其后 `text` 块逐字追加（块间 `\n`），`table` 块打 `TablePresent`，非条款号 `title`（前言/目次/Contents）**结束当前条款**；`PageJson = page_idx + 1`；全部 `Layer=Raw`、`Verification=pending-original`、`Standard=null`、`StandardVerification=pending-original`、`Flags|=IdentityPending`；`StandardKey` = 文件 stem 去 `__<数字>`；条款无正文→Skipped。
  - `ManualDocSegmenter.Segment(string markdown, string sourceFile) → ExtractionSegmentResult`——`## <章节号> <标题>` 开启条款（章节号正则 `^\d+(?:\.\d+)*`），紧随其后的 `<!-- page: N -->` 行取 `PageText`，正文为至下一个 `## ` 之前的所有行（逐字，去尾部空行）；无章节号的 `## ` 标题→Skipped；`Layer=Verified`、`Verification=source-text`、`StandardVerification=source-text`（该文件即源）、`StandardKey`=文件 stem、`Interpretation/Modal=null`。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/MinerUJsonSegmenterTests.cs`：

```csharp
using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class MinerUJsonSegmenterTests
{
    private const string Source = "standards-src/MinerU_建筑电气制图标准__20261120133023.json";

    private const string Json = @"{
      ""pdf_info"": [
        { ""page_idx"": 0, ""para_blocks"": [
            { ""type"": ""title"", ""lines"": [ { ""spans"": [ { ""content"": ""前言"" } ] } ] },
            { ""type"": ""text"",  ""lines"": [ { ""spans"": [ { ""content"": ""本标准的主要技术内容是"" } ] } ] }
        ] },
        { ""page_idx"": 6, ""para_blocks"": [
            { ""type"": ""title"", ""lines"": [ { ""spans"": [ { ""content"": ""3.1 图线"" } ] } ] },
            { ""type"": ""text"",  ""lines"": [ { ""spans"": [ { ""content"": ""图线宽度应根据图纸类型选用"" } ] } ] },
            { ""type"": ""text"",  ""lines"": [ { ""spans"": [ { ""content"": ""并宜为0.5mm、0.7mm、1.0mm"" } ] } ] },
            { ""type"": ""table"", ""lines"": [] },
            { ""type"": ""title"", ""lines"": [ { ""spans"": [ { ""content"": ""3.2 比例"" } ] } ] },
            { ""type"": ""text"",  ""lines"": [ { ""spans"": [ { ""content"": ""采用的比例宜符合表 3.2.1 的规定"" } ] } ] }
        ] },
        { ""page_idx"": 9, ""para_blocks"": [
            { ""type"": ""title"", ""lines"": [ { ""spans"": [ { ""content"": ""4.2.8 导体的颜色标识宜按表 4.2.8 执行。"" } ] } ] },
            { ""type"": ""title"", ""lines"": [ { ""spans"": [ { ""content"": ""5 图样画法"" } ] } ] }
        ] }
      ],
      ""_backend"": ""hybrid""
    }";

    private static ExtractionSegmentResult Seg() => MinerUJsonSegmenter.Segment(Json, Source);

    [Fact]
    public void Segment_ClauseTitleStartsEntry_TextBlocksAccumulateVerbatim()
    {
        var e = Seg().Entries.Single(x => x.Clause == "3.1");
        Assert.Equal("图线", e.Title);
        Assert.Equal("图线宽度应根据图纸类型选用\n并宜为0.5mm、0.7mm、1.0mm", e.Text);
        Assert.Equal(7, e.PageJson);                    // page_idx 6 + 1
    }

    [Fact]
    public void Segment_NonClauseTitleEndsAccumulation()
    {
        var r = Seg();
        Assert.DoesNotContain(r.Entries, x => x.Text.Contains("本标准的主要技术内容是"));
        Assert.Single(r.Entries, x => x.Clause == "3.2");
    }

    [Fact]
    public void Segment_AllEntriesAreRawPendingOriginalWithIdentityPending()
    {
        var r = Seg();
        Assert.All(r.Entries, e =>
        {
            Assert.Equal(ClauseLayer.Raw, e.Layer);
            Assert.Equal("pending-original", e.Verification);
            Assert.Equal("pending-original", e.StandardVerification);
            Assert.Null(e.Standard);
            Assert.Null(e.Interpretation);
            Assert.Null(e.Modal);
            Assert.True(e.Flags.HasFlag(ClauseFlags.IdentityPending));
        });
    }

    [Fact]
    public void Segment_TableBlockFlagsTablePresent()
    {
        var e = Seg().Entries.Single(x => x.Clause == "3.1");
        Assert.True(e.Flags.HasFlag(ClauseFlags.TablePresent));
        Assert.False(Seg().Entries.Single(x => x.Clause == "3.2").Flags.HasFlag(ClauseFlags.TablePresent));
    }

    [Fact]
    public void Segment_StandardKeyStripsTimestampSuffix()
    {
        var e = Seg().Entries.Single(x => x.Clause == "3.1");
        Assert.Equal("MinerU_建筑电气制图标准", e.StandardKey);
        Assert.Equal("MinerU_建筑电气制图标准#3.1", e.Id);
        Assert.Equal(Source, e.SourceFile);
    }

    [Fact]
    public void Segment_ClauseTitleWithoutBody_IsSkipped()
    {
        var r = Seg();
        Assert.DoesNotContain(r.Entries, x => x.Clause == "4.2.8");
        Assert.Contains(r.Skipped, s => s.Contains("4.2.8"));
    }
}
```

`tests/CadAgent.Data.Tests/ManualDocSegmenterTests.cs`：

```csharp
using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ManualDocSegmenterTests
{
    private const string Source = ".cadagent/clauses-src/设计说明.md";

    private const string Md = @"
# 某项目设计说明

## 1 总则

本说明适用于本项目施工图设计。

## 3.2 灯具布置

<!-- page: 12 -->

灯具宜按房间均匀布置，间距不大于 3.0m。

## 附则

无编号章节不入索引。
";

    private static ExtractionSegmentResult Seg() => ManualDocSegmenter.Segment(Md, Source);

    [Fact]
    public void Segment_ParsesClauseTitleAndVerbatimBody()
    {
        var r = Seg();
        var e = r.Entries.Single(x => x.Clause == "3.2");
        Assert.Equal("灯具布置", e.Title);
        Assert.Equal("灯具宜按房间均匀布置，间距不大于 3.0m。", e.Text);
        Assert.Equal(12, e.PageText);
        Assert.Null(e.PageJson);
        Assert.Equal(ClauseLayer.Verified, e.Layer);
        Assert.Equal("source-text", e.Verification);
        Assert.Equal("source-text", e.StandardVerification);
        Assert.Null(e.Standard);
        Assert.Equal("设计说明", e.StandardKey);
        Assert.Equal("设计说明#3.2", e.Id);
        Assert.Equal(Source, e.SourceFile);
        Assert.Equal(ClauseFlags.None, e.Flags);
    }

    [Fact]
    public void Segment_HeadingWithoutNumber_IsSkippedWithReason()
    {
        var r = Seg();
        Assert.DoesNotContain(r.Entries, x => x.Title == "附则");
        Assert.Contains(r.Skipped, s => s.Contains("无章节号"));
    }

    [Fact]
    public void Segment_NoPageComment_PageTextNull()
    {
        var e = Seg().Entries.Single(x => x.Clause == "1");
        Assert.Null(e.PageText);
        Assert.Equal("本说明适用于本项目施工图设计。", e.Text);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q`
Expected: FAIL（CS0246 两个切分器未定义）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Data/Clauses/MinerUJsonSegmenter.cs`：

```csharp
using System.Text.Json;
using System.Text.RegularExpressions;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

/// <summary>
/// 切片#7：原始层切分（MinerU JSON）。按带条款号的 title 块切条款，其后 text 块逐字追加；
/// 非条款号 title 结束当前条款；table 块打 TablePresent。全部 Raw+pending-original（不可进引用链）。
/// </summary>
public static class MinerUJsonSegmenter
{
    private static readonly Regex ClauseRx = new(@"^(?<clause>\d+(?:\.\d+)+)(?:\s*款\s*(?<kuan>\d+))?", RegexOptions.Compiled);
    private static readonly Regex StampRx = new(@"__\d+$", RegexOptions.Compiled);

    public static ExtractionSegmentResult Segment(string json, string sourceFile)
    {
        string standardKey = StampRx.Replace(Path.GetFileNameWithoutExtension(sourceFile), "");
        var skipped = new List<string>();
        var entries = new List<ClauseRecord>();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("pdf_info", out var pages))
            return new ExtractionSegmentResult(entries, new[] { $"{sourceFile}: 无 pdf_info" });

        string? clause = null, title = null;
        var buffer = new List<string>();
        int pageJson = 0;
        ClauseFlags flags = ClauseFlags.None;

        void Flush()
        {
            if (clause is null) return;
            if (buffer.Count == 0) { skipped.Add($"{sourceFile}: 条款 {clause} 无正文"); }
            else
            {
                entries.Add(new ClauseRecord(
                    $"{standardKey}#{clause}", standardKey, null, "pending-original",
                    clause, title, string.Join("\n", buffer), null, null,
                    ClauseLayer.Raw, "pending-original", pageJson, null, sourceFile,
                    flags | ClauseFlags.IdentityPending));
            }
            clause = null; title = null; buffer.Clear(); flags = ClauseFlags.None;
        }

        foreach (var page in pages.EnumerateArray())
        {
            pageJson = page.TryGetProperty("page_idx", out var pi) && pi.TryGetInt32(out int idx) ? idx + 1 : pageJson;
            if (!page.TryGetProperty("para_blocks", out var blocks)) continue;
            foreach (var block in blocks.EnumerateArray())
            {
                string type = block.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
                string text = BlockText(block);
                if (type == "title")
                {
                    Flush();
                    var m = ClauseRx.Match(text);
                    if (!m.Success) continue;                 // 非条款 title：结束当前条款
                    clause = m.Groups["clause"].Value +
                             (m.Groups["kuan"].Success ? "-" + m.Groups["kuan"].Value : "");
                    title = text[m.Length..].Trim();
                }
                else if (type == "text")
                {
                    if (clause is not null && text.Length > 0) buffer.Add(text);
                }
                else if (type == "table")
                {
                    if (clause is not null) flags |= ClauseFlags.TablePresent;
                }
            }
        }
        Flush();
        return new ExtractionSegmentResult(ClauseDuplicateMarker.Mark(entries), skipped);
    }

    private static string BlockText(JsonElement block)
    {
        if (!block.TryGetProperty("lines", out var lines)) return "";
        var parts = new List<string>();
        foreach (var line in lines.EnumerateArray())
        {
            if (!line.TryGetProperty("spans", out var spans)) continue;
            foreach (var span in spans.EnumerateArray())
                if (span.TryGetProperty("content", out var c) && c.GetString() is { Length: > 0 } s)
                    parts.Add(s);
        }
        return string.Concat(parts);       // 块内逐字拼接（不插分隔符）
    }
}
```

`src/CadAgent.Data/Clauses/ManualDocSegmenter.cs`：

```csharp
using System.Text.RegularExpressions;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

/// <summary>
/// 切片#7：说明书层切分（agentDir/clauses-src/*.md，人工锚点）。`## <章节号> <标题>` 开启条款，
/// **正文开始前**的 `<!-- page: N -->` 取页码（正文已出现后不再解析，避免注释混进 Text），
/// 正文逐字（去首尾空行）。无章节号标题→Skipped（无锚点不猜）。
/// </summary>
public static class ManualDocSegmenter
{
    private static readonly Regex HeadingRx = new(@"^##\s+(?<no>\d+(?:\.\d+)*)\s*(?<title>.*)$", RegexOptions.Compiled);
    private static readonly Regex PageRx = new(@"^<!--\s*page:\s*(?<n>\d+)\s*-->$", RegexOptions.Compiled);

    public static ExtractionSegmentResult Segment(string markdown, string sourceFile)
    {
        string standardKey = Path.GetFileNameWithoutExtension(sourceFile);
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var skipped = new List<string>();
        var entries = new List<ClauseRecord>();

        string? clause = null, title = null;
        int? page = null;
        var buffer = new List<string>();

        void Flush()
        {
            if (clause is null) return;
            while (buffer.Count > 0 && buffer[0].Trim().Length == 0) buffer.RemoveAt(0);
            while (buffer.Count > 0 && buffer[^1].Trim().Length == 0) buffer.RemoveAt(buffer.Count - 1);
            string text = string.Join("\n", buffer);
            if (text.Length == 0) skipped.Add($"{sourceFile}: 章节 {clause} 无正文");
            else
                entries.Add(new ClauseRecord(
                    $"{standardKey}#{clause}", standardKey, null, "source-text",
                    clause, title, text, null, null,
                    ClauseLayer.Verified, "source-text", null, page, sourceFile, ClauseFlags.None));
            clause = null; title = null; page = null; buffer.Clear();
        }

        foreach (var raw in lines)
        {
            if (raw.StartsWith("## ", StringComparison.Ordinal))
            {
                Flush();
                var m = HeadingRx.Match(raw);
                if (!m.Success) { skipped.Add($"{sourceFile}: 标题无章节号: {raw.Trim()}"); continue; }
                clause = m.Groups["no"].Value;
                title = m.Groups["title"].Value.Trim();
                if (title.Length == 0) title = null;
                continue;
            }
            if (clause is null) continue;
            // 页码指令只在正文开始前生效（正文已出现后不再解析，避免注释混进 Text）
            if (buffer.All(l => l.Trim().Length == 0))
            {
                var pm = PageRx.Match(raw.Trim());
                if (pm.Success) { page = int.Parse(pm.Groups["n"].Value); continue; }
            }
            buffer.Add(raw);
        }
        Flush();
        return new ExtractionSegmentResult(ClauseDuplicateMarker.Mark(entries), skipped);
    }
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q`
Expected: PASS（9 新例全绿）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Clauses/MinerUJsonSegmenter.cs src/CadAgent.Data/Clauses/ManualDocSegmenter.cs tests/CadAgent.Data.Tests/MinerUJsonSegmenterTests.cs tests/CadAgent.Data.Tests/ManualDocSegmenterTests.cs
git commit -m "feat(clauses): 原始层与说明书层切分"
```

### Task 4: ClauseIndexBuilder + ClauseIndexStore（构建/存取/stale）

**Files:**
- Create: `src/CadAgent.Data/Clauses/ClauseIndexBuilder.cs`
- Create: `src/CadAgent.Data/Clauses/ClauseIndexStore.cs`
- Test: `tests/CadAgent.Data.Tests/ClauseIndexStoreTests.cs`

**Interfaces:**
- Consumes: Task 1 记录；Task 2 `ExtractionMdSegmenter`；Task 3 `MinerUJsonSegmenter`/`ManualDocSegmenter`。
- Produces（T6/T7/T8 逐字依赖）：
  - `ClauseIndexBuilder.Build(string repoStandardsDir, string projectClausesDir) → ClauseIndex`（两目录皆不存在→`InvalidOperationException`，**不建空索引**）
  - `ClauseIndexBuilder.HashSources(repoStandardsDir, projectClausesDir) → IReadOnlyDictionary<string,string>`（键 `"{tier}:{fileName}"`，tier∈{repo,project}；值 SHA-256 小写 hex）
  - `ClauseIndexStore.FileName = "clause-index.json"`；`PathFor(agentDir)`；`Save(path, index)`（tmp+GUID+Move，失败清 tmp）；`Load(path) → ClauseIndex?`（缺文件→null；损坏→抛）
  - `ClauseIndexStore.Current(agentDir, repoStandardsDir, projectClausesDir) → ClauseIndexLoad(ClauseIndex? Index, string? Error)`——Error 覆盖：未建 / 损坏 / 源缺失 / **stale（源哈希不符）**；Index 非空即代表可用
  - `SourceFile` 稳定写法：仓库层 `"standards-src/{name}"`、项目层 `"clauses-src/{name}"`（与实际目录路径无关，保证跨机索引 diff 稳定）

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/ClauseIndexStoreTests.cs`：

```csharp
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ClauseIndexStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "clause-idx-" + Guid.NewGuid().ToString("N"));
    private readonly string _repo, _proj, _agent;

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

    private const string ManualMd = @"
## 3.2 灯具布置

<!-- page: 12 -->

灯具宜按房间均匀布置。
";

    public ClauseIndexStoreTests()
    {
        _repo = Path.Combine(_root, "standards-src");
        _proj = Path.Combine(_root, "agent", "clauses-src");
        _agent = Path.Combine(_root, "agent");
        Directory.CreateDirectory(_repo);
        Directory.CreateDirectory(_proj);
        File.WriteAllText(Path.Combine(_repo, "extraction-electrical.md"), ExtractionMd);
        File.WriteAllText(Path.Combine(_repo, "MinerU_建筑电气制图标准__20261120133023.json"), MinerUJson);
        File.WriteAllText(Path.Combine(_proj, "设计说明.md"), ManualMd);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void Build_ProducesVerifiedAndRawEntriesWithStableSourceFiles()
    {
        var idx = ClauseIndexBuilder.Build(_repo, _proj);
        Assert.Contains(idx.Entries, e => e.Layer == ClauseLayer.Verified && e.Clause == "3.1.1"
            && e.SourceFile == "standards-src/extraction-electrical.md");
        Assert.Contains(idx.Entries, e => e.Layer == ClauseLayer.Raw && e.Clause == "3.1"
            && e.SourceFile == "standards-src/MinerU_建筑电气制图标准__20261120133023.json");
        Assert.Contains(idx.Entries, e => e.SourceFile == "clauses-src/设计说明.md" && e.Clause == "3.2");
        Assert.Equal(3, idx.SourceHashes.Count);
        Assert.Contains("repo:extraction-electrical.md", idx.SourceHashes.Keys);
        Assert.Contains("project:设计说明.md", idx.SourceHashes.Keys);
    }

    [Fact]
    public void Build_EntriesSortedDeterministically()
    {
        var idx = ClauseIndexBuilder.Build(_repo, _proj);
        var keys = idx.Entries
            .Select(e => (e.StandardKey, e.Clause, e.Layer.ToString(), e.SourceFile)).ToList();
        var sorted = keys.OrderBy(k => k.StandardKey, StringComparer.Ordinal)
            .ThenBy(k => k.Clause, StringComparer.Ordinal)
            .ThenBy(k => k.Layer, StringComparer.Ordinal)
            .ThenBy(k => k.SourceFile, StringComparer.Ordinal).ToList();
        Assert.Equal(sorted, keys);
    }

    [Fact]
    public void Build_NoSources_ThrowsAndWritesNothing()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            ClauseIndexBuilder.Build(Path.Combine(_root, "nope1"), Path.Combine(_root, "nope2")));
        Assert.Contains("不建空索引", ex.Message);
    }

    [Fact]
    public void SaveThenLoad_RoundTrip_LeavesNoTmp()
    {
        string path = ClauseIndexStore.PathFor(_agent);
        ClauseIndexStore.Save(path, ClauseIndexBuilder.Build(_repo, _proj));
        var back = ClauseIndexStore.Load(path)!;
        Assert.NotEmpty(back.Entries);
        Assert.Equal(3, back.SourceHashes.Count);
        Assert.Empty(Directory.GetFiles(_agent, "*.tmp"));
    }

    [Fact]
    public void Save_SerializedIndex_HasNoTimestampFields()
    {
        string path = ClauseIndexStore.PathFor(_agent);
        ClauseIndexStore.Save(path, ClauseIndexBuilder.Build(_repo, _proj));
        string json = File.ReadAllText(path);
        Assert.DoesNotContain("builtAt", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("timestamp", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_MissingFile_ReturnsNull_CorruptThrows()
    {
        Assert.Null(ClauseIndexStore.Load(Path.Combine(_agent, "nope.json")));
        string bad = ClauseIndexStore.PathFor(_agent);
        File.WriteAllText(bad, "{ not json");
        Assert.ThrowsAny<Exception>(() => ClauseIndexStore.Load(bad));
    }

    [Fact]
    public void Current_NotBuilt_ReturnsError()
    {
        var load = ClauseIndexStore.Current(_agent, _repo, _proj);
        Assert.Null(load.Index);
        Assert.Contains("未建", load.Error!);
    }

    [Fact]
    public void Current_FreshIndex_ReturnsIndexWithoutError()
    {
        ClauseIndexStore.Save(ClauseIndexStore.PathFor(_agent), ClauseIndexBuilder.Build(_repo, _proj));
        var load = ClauseIndexStore.Current(_agent, _repo, _proj);
        Assert.NotNull(load.Index);
        Assert.Null(load.Error);
    }

    [Fact]
    public void Current_SourceChanged_ReturnsStaleError()
    {
        ClauseIndexStore.Save(ClauseIndexStore.PathFor(_agent), ClauseIndexBuilder.Build(_repo, _proj));
        File.AppendAllText(Path.Combine(_repo, "extraction-electrical.md"), "\n（源文件已变）\n");
        var load = ClauseIndexStore.Current(_agent, _repo, _proj);
        Assert.Null(load.Index);
        Assert.Contains("过期", load.Error!);
    }

    [Fact]
    public void Current_CorruptIndex_ReturnsErrorNotThrow()
    {
        File.WriteAllText(ClauseIndexStore.PathFor(_agent), "{ not json");
        var load = ClauseIndexStore.Current(_agent, _repo, _proj);
        Assert.Null(load.Index);
        Assert.Contains("损坏", load.Error!);
    }

    [Fact]
    public void Build_CrossFileDuplicateId_MarksDuplicate()
    {
        // 两个 extraction 文件指向同一 MinerU 源（同一 StandardKey）且含同一条款 → 同 Id → Duplicate
        File.WriteAllText(Path.Combine(_repo, "extraction-electrical-copy.md"), ExtractionMd);
        var idx = ClauseIndexBuilder.Build(_repo, _proj);
        var dup = idx.Entries.Where(e => e.Clause == "3.1.1" && e.Layer == ClauseLayer.Verified).ToList();
        Assert.Equal(2, dup.Count);
        Assert.All(dup, e => Assert.True(e.Flags.HasFlag(ClauseFlags.Duplicate)));
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q`
Expected: FAIL（CS0246 `ClauseIndexBuilder`/`ClauseIndexStore` 未定义）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Data/Clauses/ClauseIndexBuilder.cs`：

```csharp
using System.Security.Cryptography;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

/// <summary>
/// 切片#7：索引构建。仓库层 standards-src（extraction-*.md 已核验 + MinerU_*.json 原始）与项目层
/// clauses-src（说明书）→ 条款记录；源哈希键 "{tier}:{fileName}"；条目确定性排序；两源皆缺→拒建空索引。
/// </summary>
public static class ClauseIndexBuilder
{
    public static ClauseIndex Build(string repoStandardsDir, string projectClausesDir)
    {
        bool repoExists = Directory.Exists(repoStandardsDir);
        bool projExists = Directory.Exists(projectClausesDir);
        if (!repoExists && !projExists)
            throw new InvalidOperationException(
                "未找到条文源（standards-src 与 clauses-src 均不存在），不建空索引");

        var entries = new List<ClauseRecord>();
        var skipped = new List<string>();
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);

        if (repoExists)
        {
            foreach (var path in Directory.EnumerateFiles(repoStandardsDir, "extraction-*.md")
                         .OrderBy(p => p, StringComparer.Ordinal))
            {
                string name = Path.GetFileName(path);
                hashes[$"repo:{name}"] = HashFile(path);
                var r = ExtractionMdSegmenter.Segment(File.ReadAllText(path), $"standards-src/{name}");
                entries.AddRange(r.Entries);
                skipped.AddRange(r.Skipped);
            }
            foreach (var path in Directory.EnumerateFiles(repoStandardsDir, "MinerU_*.json")
                         .OrderBy(p => p, StringComparer.Ordinal))
            {
                string name = Path.GetFileName(path);
                hashes[$"repo:{name}"] = HashFile(path);
                var r = MinerUJsonSegmenter.Segment(File.ReadAllText(path), $"standards-src/{name}");
                entries.AddRange(r.Entries);
                skipped.AddRange(r.Skipped);
            }
        }
        if (projExists)
        {
            foreach (var path in Directory.EnumerateFiles(projectClausesDir, "*.md")
                         .OrderBy(p => p, StringComparer.Ordinal))
            {
                string name = Path.GetFileName(path);
                hashes[$"project:{name}"] = HashFile(path);
                var r = ManualDocSegmenter.Segment(File.ReadAllText(path), $"clauses-src/{name}");
                entries.AddRange(r.Entries);
                skipped.AddRange(r.Skipped);
            }
        }

        var marked = ClauseDuplicateMarker.Mark(entries)
            .OrderBy(e => e.StandardKey, StringComparer.Ordinal)
            .ThenBy(e => e.Clause, StringComparer.Ordinal)
            .ThenBy(e => e.Layer.ToString(), StringComparer.Ordinal)
            .ThenBy(e => e.SourceFile, StringComparer.Ordinal)
            .ToList();
        return new ClauseIndex(marked, hashes, skipped);
    }

    /// <summary>当前源文件哈希（stale 判据）；与 Build 同口径。</summary>
    public static IReadOnlyDictionary<string, string> HashSources(string repoStandardsDir, string projectClausesDir)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Directory.Exists(repoStandardsDir))
        {
            foreach (var path in Directory.EnumerateFiles(repoStandardsDir, "extraction-*.md")
                         .Concat(Directory.EnumerateFiles(repoStandardsDir, "MinerU_*.json"))
                         .OrderBy(p => p, StringComparer.Ordinal))
                hashes[$"repo:{Path.GetFileName(path)}"] = HashFile(path);
        }
        if (Directory.Exists(projectClausesDir))
        {
            foreach (var path in Directory.EnumerateFiles(projectClausesDir, "*.md")
                         .OrderBy(p => p, StringComparer.Ordinal))
                hashes[$"project:{Path.GetFileName(path)}"] = HashFile(path);
        }
        return hashes;
    }

    private static string HashFile(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
}
```

`src/CadAgent.Data/Clauses/ClauseIndexStore.cs`：

```csharp
using System.Text.Json;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

public sealed record ClauseIndexLoad(ClauseIndex? Index, string? Error);

/// <summary>
/// 切片#7：派生索引存取。原子写（tmp+GUID+Move，失败清 tmp）；Load 缺文件→null、损坏→抛；
/// Current 把「未建/损坏/源缺失/stale」统一成 Error（调用方一律拒用并提示 clause index）。
/// </summary>
public static class ClauseIndexStore
{
    public const string FileName = "clause-index.json";

    public static string PathFor(string agentDir) => Path.Combine(agentDir, FileName);

    public static void Save(string path, ClauseIndex index)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(index));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    public static ClauseIndex? Load(string path)
    {
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<ClauseIndex>(File.ReadAllText(path))
               ?? throw new InvalidDataException($"条款索引为空或无法解析: {path}");
    }

    public static ClauseIndexLoad Current(string agentDir, string repoStandardsDir, string projectClausesDir)
    {
        if (!Directory.Exists(repoStandardsDir) && !Directory.Exists(projectClausesDir))
            return new ClauseIndexLoad(null, "未找到条文源（standards-src 与 clauses-src 均不存在）");

        ClauseIndex? index;
        try { index = Load(PathFor(agentDir)); }
        catch (Exception ex) { return new ClauseIndexLoad(null, $"条款索引损坏: {ex.Message}"); }
        if (index is null) return new ClauseIndexLoad(null, "条款索引未建，请先 clause index");

        var current = ClauseIndexBuilder.HashSources(repoStandardsDir, projectClausesDir);
        if (current.Count != index.SourceHashes.Count ||
            current.Any(kv => !index.SourceHashes.TryGetValue(kv.Key, out var old) ||
                              !string.Equals(old, kv.Value, StringComparison.Ordinal)))
            return new ClauseIndexLoad(null, "条款索引已过期（源文件已变化），请重新 clause index");

        return new ClauseIndexLoad(index, null);
    }
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q`
Expected: PASS（11 新例全绿）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Clauses/ClauseIndexBuilder.cs src/CadAgent.Data/Clauses/ClauseIndexStore.cs tests/CadAgent.Data.Tests/ClauseIndexStoreTests.cs
git commit -m "feat(clauses): 索引构建与存取（源哈希 stale/原子写/确定性排序）"
```

### Task 5: ClauseSearch（BM25 纯检索，确定性）

**Files:**
- Create: `src/CadAgent.Data/Clauses/ClauseSearch.cs`
- Test: `tests/CadAgent.Data.Tests/ClauseSearchTests.cs`

**Interfaces:**
- Consumes: Task 1 记录；Task 4 的 `ClauseIndex`。
- Produces:
  - `ClauseHit(ClauseRecord Clause, double Score)`
  - `ClauseSearch.Search(ClauseIndex index, string query, string? standardKey = null, ClauseLayer? layer = null, int limit = 20) → IReadOnlyList<ClauseHit>`
  - 语义：文档 = `Clause + " " + Title + " " + Text`；分词 = 条款号（`\d+(?:\.\d+)+`）+ 字母数字词 + **CJK 二元组**（单字串退化为单字）；BM25（k1=1.2、b=0.75、idf=`ln(1+(N-df+0.5)/(df+0.5))`）；过滤 `standardKey`（Ordinal 相等）与 `layer`；**排序 = 分数降序 → Id Ordinal**（同分确定）；`limit<=0` 视为不限；无命中→空列表；返回的 `Clause.Text` **逐字透传**（不做改写/截断）。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/ClauseSearchTests.cs`：

```csharp
using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ClauseSearchTests
{
    private static ClauseRecord Rec(string id, string clause, string text,
        ClauseLayer layer = ClauseLayer.Verified, string? title = null, string standardKey = "STD") =>
        new(id, standardKey, "GB/T 50786-2012", "external-corroborated", clause, title, text,
            null, "应", layer, layer == ClauseLayer.Verified ? "source-text" : "pending-original",
            7, 4, "standards-src/extraction-electrical.md", ClauseFlags.None);

    private static ClauseIndex Index(params ClauseRecord[] entries) =>
        new(entries, new Dictionary<string, string>(), Array.Empty<string>());

    [Fact]
    public void Search_ByClauseNumber_FindsEntry()
    {
        var idx = Index(Rec("STD#3.1.1", "3.1.1", "图线宽度应根据图纸类型选用"),
                        Rec("STD#3.2.1", "3.2.1", "采用的比例宜符合表的规定"));
        var hits = ClauseSearch.Search(idx, "3.1.1");
        Assert.Single(hits);
        Assert.Equal("STD#3.1.1", hits[0].Clause.Id);
    }

    [Fact]
    public void Search_ByKeyword_FindsEntry()
    {
        var idx = Index(Rec("STD#3.1.1", "3.1.1", "图线宽度应根据图纸类型选用"),
                        Rec("STD#3.2.1", "3.2.1", "采用的比例宜符合表的规定"));
        var hits = ClauseSearch.Search(idx, "线宽");
        Assert.Single(hits);
        Assert.Equal("STD#3.1.1", hits[0].Clause.Id);
    }

    [Fact]
    public void Search_TieScore_OrdersByIdOrdinal()
    {
        // 文本完全相同 → 词频/长度/df 相同 → 分数相等 → 必须按 Id Ordinal
        var idx = Index(
            Rec("B#1.1", "1.1", "灯具宜均匀布置"),
            Rec("A#1.1", "1.1", "灯具宜均匀布置"));
        var hits = ClauseSearch.Search(idx, "灯具");
        Assert.Equal(2, hits.Count);
        Assert.Equal("A#1.1", hits[0].Clause.Id);
        Assert.Equal("B#1.1", hits[1].Clause.Id);
    }

    [Fact]
    public void Search_FiltersByLayer()
    {
        var idx = Index(
            Rec("STD#3.1.1", "3.1.1", "图线宽度", ClauseLayer.Verified),
            Rec("STD#3.1", "3.1", "图线宽度", ClauseLayer.Raw));
        Assert.Single(ClauseSearch.Search(idx, "图线", layer: ClauseLayer.Verified));
        Assert.Single(ClauseSearch.Search(idx, "图线", layer: ClauseLayer.Raw));
        Assert.Equal(2, ClauseSearch.Search(idx, "图线").Count);
    }

    [Fact]
    public void Search_FiltersByStandardKey()
    {
        var idx = Index(
            Rec("STD#3.1.1", "3.1.1", "图线宽度", standardKey: "STD"),
            Rec("OTHER#3.1.1", "3.1.1", "图线宽度", standardKey: "OTHER"));
        var hits = ClauseSearch.Search(idx, "图线", standardKey: "OTHER");
        Assert.Single(hits);
        Assert.Equal("OTHER#3.1.1", hits[0].Clause.Id);
    }

    [Fact]
    public void Search_NoMatch_ReturnsEmpty()
    {
        var idx = Index(Rec("STD#3.1.1", "3.1.1", "图线宽度应根据图纸类型选用"));
        Assert.Empty(ClauseSearch.Search(idx, "防雷接地"));
    }

    [Fact]
    public void Search_ReturnedTextIsVerbatim()
    {
        const string text = "图线宽度（b）应根据图纸的类型、比例和复杂程度…并宜为0.5mm";
        var idx = Index(Rec("STD#3.1.1", "3.1.1", text));
        Assert.Equal(text, ClauseSearch.Search(idx, "图线")[0].Clause.Text);
    }

    [Fact]
    public void Search_LimitApplied_NonPositiveMeansUnlimited()
    {
        var idx = Index(
            Rec("STD#1.1", "1.1", "灯具宜均匀布置"),
            Rec("STD#1.2", "1.2", "灯具宜均匀布置"),
            Rec("STD#1.3", "1.3", "灯具宜均匀布置"));
        Assert.Single(ClauseSearch.Search(idx, "灯具", limit: 1));
        Assert.Equal(3, ClauseSearch.Search(idx, "灯具", limit: 0).Count);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q`
Expected: FAIL（CS0246 `ClauseSearch`/`ClauseHit` 未定义）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Data/Clauses/ClauseSearch.cs`：

```csharp
using System.Text.RegularExpressions;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

public sealed record ClauseHit(ClauseRecord Clause, double Score);

/// <summary>
/// 切片#7：纯检索（BM25，零模型、零网络）。文档=Clause+Title+Text；分词=条款号/字母数字词/CJK 二元组；
/// 排序确定性：分数降序 → Id Ordinal。返回记录逐字透传（不改写不截断）。
/// </summary>
public static class ClauseSearch
{
    private const double K1 = 1.2;
    private const double B = 0.75;

    private static readonly Regex ClauseTokenRx = new(@"\d+(?:\.\d+)+", RegexOptions.Compiled);
    private static readonly Regex WordRx = new(@"[A-Za-z0-9]+", RegexOptions.Compiled);

    public static IReadOnlyList<ClauseHit> Search(ClauseIndex index, string query,
        string? standardKey = null, ClauseLayer? layer = null, int limit = 20)
    {
        var qTokens = Tokenize(query).ToList();
        if (qTokens.Count == 0) return Array.Empty<ClauseHit>();

        var docs = index.Entries
            .Where(e => standardKey is null || string.Equals(e.StandardKey, standardKey, StringComparison.Ordinal))
            .Where(e => layer is null || e.Layer == layer)
            .ToList();
        if (docs.Count == 0) return Array.Empty<ClauseHit>();

        var docTokens = docs.ToDictionary(d => d, d => Tokenize(DocText(d)).ToList());
        double avgDl = docTokens.Values.Average(t => (double)t.Count);
        if (avgDl <= 0) return Array.Empty<ClauseHit>();     // 全空文档：无可检索内容（防除零）
        int n = docs.Count;
        var df = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var tokens in docTokens.Values)
            foreach (var t in tokens.Distinct(StringComparer.Ordinal))
                df[t] = df.GetValueOrDefault(t) + 1;

        var hits = new List<ClauseHit>();
        foreach (var doc in docs)
        {
            var tokens = docTokens[doc];
            var tf = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var t in tokens) tf[t] = tf.GetValueOrDefault(t) + 1;
            double score = 0;
            foreach (var qt in qTokens.Distinct(StringComparer.Ordinal))
            {
                if (!tf.TryGetValue(qt, out int f) || f == 0) continue;
                int docFreq = df.GetValueOrDefault(qt);
                double idf = Math.Log(1 + (n - docFreq + 0.5) / (docFreq + 0.5));
                double denom = f + K1 * (1 - B + B * tokens.Count / avgDl);
                score += idf * (f * (K1 + 1)) / denom;
            }
            if (score > 0) hits.Add(new ClauseHit(doc, score));
        }

        var ordered = hits
            .OrderByDescending(h => h.Score)
            .ThenBy(h => h.Clause.Id, StringComparer.Ordinal)
            .ToList();
        return limit > 0 ? ordered.Take(limit).ToList() : ordered;
    }

    private static string DocText(ClauseRecord c) =>
        c.Clause + " " + (c.Title ?? "") + " " + c.Text;

    /// <summary>条款号整串、字母数字词、CJK 二元组（单字串退化为单字）。确定性、无外部词典。</summary>
    internal static IEnumerable<string> Tokenize(string text)
    {
        var result = new List<string>();
        int i = 0;
        while (i < text.Length)
        {
            char ch = text[i];
            if (char.IsDigit(ch) || char.IsLetter(ch))
            {
                var clauseMatch = ClauseTokenRx.Match(text, i);
                if (clauseMatch.Success && clauseMatch.Index == i)
                { result.Add(clauseMatch.Value.ToLowerInvariant()); i = clauseMatch.End(); continue; }
                var wordMatch = WordRx.Match(text, i);
                if (wordMatch.Success && wordMatch.Index == i)
                { result.Add(wordMatch.Value.ToLowerInvariant()); i = wordMatch.End(); continue; }
                i++;
            }
            else if (IsCjk(ch))
            {
                int start = i;
                while (i < text.Length && IsCjk(text[i])) i++;
                string run = text[start..i];
                if (run.Length == 1) result.Add(run);
                else for (int k = 0; k + 1 < run.Length; k++) result.Add(run.Substring(k, 2));
            }
            else i++;
        }
        return result;
    }

    private static bool IsCjk(char c) =>
        (c >= '\u4E00' && c <= '\u9FFF') || (c >= '\u3400' && c <= '\u4DBF');
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q`
Expected: PASS（8 新例全绿）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Clauses/ClauseSearch.cs tests/CadAgent.Data.Tests/ClauseSearchTests.cs
git commit -m "feat(clauses): BM25 纯检索（确定性排序/逐字透传）"
```

### Task 6: ClauseResolver（规则引用绑定）

**Files:**
- Create: `src/CadAgent.Data/Clauses/ClauseResolver.cs`
- Test: `tests/CadAgent.Data.Tests/ClauseResolverTests.cs`

**Interfaces:**
- Consumes: Task 1 的 `ClauseRecord`/`ClauseAllowance`/Rule（`ClauseRef` 尾参）；Task 4 的 `ClauseIndex`。
- Produces（T8 逐字依赖）：
  - `ClauseResolution(Rule Resolved, string? Error, ClauseAllowance? Allowance)`
  - `ClauseResolver.Resolve(Rule rule, ClauseIndex? index, bool allowUnverified) → ClauseResolution`
  - 语义：`ClauseRef` 为 null→原样返回（legacy 零影响）；索引为 null→Error「未建/不可用」；按 Id Ordinal 查：0 条→Error（放行也不填）；多条或任一 `Duplicate`→Error（歧义）；已核验层命中→`Excerpt=entry.Text`、`Verification=entry.Verification`、`Clause=entry.Clause`、`Standard=entry.Standard ?? 原值`，且 YAML 侧 `Source.Standard`/`Source.Clause`/`Source.Excerpt` 非空时**必须与索引一致否则 Error**（单一真相）；仅原始层命中→默认 Error，`allowUnverified=true` 才填（`Verification=pending-original`）并返回 `Allowance`（供消费命令记 `clause-unverified-allowed`）。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/ClauseResolverTests.cs`：

```csharp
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
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q`
Expected: FAIL（CS0246 `ClauseResolver`/`ClauseResolution` 未定义）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Data/Clauses/ClauseResolver.cs`：

```csharp
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

public sealed record ClauseResolution(Rule Resolved, string? Error, ClauseAllowance? Allowance);

/// <summary>
/// 切片#7：规则→条款绑定（单一真相）。ClauseRef 命中已核验层→Excerpt/Clause/Verification 由索引填充；
/// 仅原始层→默认拒载，allowUnverified 才降级 pending-original 并返回 Allowance 供记账；
/// 未命中/歧义/Duplicate/YAML 与索引不一致→Error（fail-closed）；无 ClauseRef 的 legacy 规则零影响。
/// </summary>
public static class ClauseResolver
{
    public static ClauseResolution Resolve(Rule rule, ClauseIndex? index, bool allowUnverified)
    {
        if (rule.ClauseRef is null) return new ClauseResolution(rule, null, null);
        if (index is null)
            return new ClauseResolution(rule, $"条款索引未建或不可用（请先 clause index）: {rule.ClauseRef}", null);

        var matches = index.Entries
            .Where(e => string.Equals(e.Id, rule.ClauseRef, StringComparison.Ordinal)).ToList();
        if (matches.Count == 0)
            return new ClauseResolution(rule, $"条款未找到: {rule.ClauseRef}（可用 clause search 检索）", null);
        if (matches.Count > 1 || matches.Any(e => e.Flags.HasFlag(ClauseFlags.Duplicate)))
            return new ClauseResolution(rule, $"条款引用歧义（多条同 Id）: {rule.ClauseRef}，须补 extraction 或指定序号", null);

        var entry = matches[0];
        var src = rule.Source;
        if (src.Standard.Length > 0 && entry.Standard is { Length: > 0 } entryStd &&
            !string.Equals(src.Standard, entryStd, StringComparison.OrdinalIgnoreCase))
            return new ClauseResolution(rule, $"YAML source.standard 与索引不一致（YAML={src.Standard}，索引={entryStd}）: {rule.ClauseRef}", null);
        if (src.Clause.Length > 0 && !string.Equals(src.Clause, entry.Clause, StringComparison.Ordinal))
            return new ClauseResolution(rule, $"YAML source.clause 与索引不一致（YAML={src.Clause}，索引={entry.Clause}）: {rule.ClauseRef}", null);
        if (src.Excerpt.Length > 0 && !string.Equals(src.Excerpt, entry.Text, StringComparison.Ordinal))
            return new ClauseResolution(rule, $"YAML source.excerpt 与索引不一致（须以索引为准，删除手写摘录）: {rule.ClauseRef}", null);

        if (entry.Layer == ClauseLayer.Raw)
        {
            if (!allowUnverified)
                return new ClauseResolution(rule,
                    $"条款仅存在于原始层（未核验）: {rule.ClauseRef}；如确需引用请显式 --allow-unverified，或先补 extraction", null);
            var rawResolved = rule with
            {
                Source = src with
                {
                    Clause = entry.Clause,
                    Excerpt = entry.Text,
                    Verification = "pending-original",
                },
            };
            return new ClauseResolution(rawResolved, null,
                new ClauseAllowance(rule.Id, entry.Id, entry.SourceFile));
        }

        var resolved = rule with
        {
            Source = src with
            {
                Standard = entry.Standard ?? src.Standard,
                Clause = entry.Clause,
                Excerpt = entry.Text,
                Verification = entry.Verification,
            },
        };
        return new ClauseResolution(resolved, null, null);
    }
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q`
Expected: PASS（11 新例全绿）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Clauses/ClauseResolver.cs tests/CadAgent.Data.Tests/ClauseResolverTests.cs
git commit -m "feat(clauses): 规则条款绑定（填充/拒载/放行/歧义与不一致 fail-closed）"
```

### Task 7: CLI `clause index/search/show/verify`

**Files:**
- Create: `src/CadAgent.Cli/CommandRouter.Clauses.cs`
- Modify: `src/CadAgent.Cli/CommandRouter.cs`（switch 加一行 `case "clause":`）
- Test: `tests/CadAgent.Cli.Tests/ClauseCliTests.cs`

**Interfaces:**
- Consumes: Task 4 `ClauseIndexBuilder`/`ClauseIndexStore`；Task 5 `ClauseSearch`；Task 1 记录；既有 `OpenAudit`/`Identity`/`GetOption`/`SemanticJsonOpts`/`AuditEntry`。
- Produces:
  - `internal static string? ResolveStandardsDir(string[] args)`——`--standards <dir>` 优先；否则自 `Directory.GetCurrentDirectory()` 向上最多 8 层找名为 `standards-src` 的目录；找不到返回 null
  - `private static int Clause(string[] args, string[] positional, string agentDir, string session, TextWriter stdout, TextWriter stderr)`（子命令 `index|search|show|verify`；未知→exit 1）
  - 语义：`index` 构建+Save+**先落盘后审计** `clause-index-built`（源缺失/落盘失败→stderr+exit 1，失败不记账）；`search <query> [--standard <key>] [--layer verified|raw|all] [--limit N] [--json]` 只读（`Current` 有 Error→stderr+exit 1；无命中 exit 2）；`show <clauseId>`（未知→exit 1；多条/带 Duplicate→全部列出并标注歧义，exit 0）；`verify <clauseId>` 机器核验（Id 自洽=StandardKey#Clause、Text 非空、**已核验层 Text 须在 SourceFile 原文逐字出现**；原始层不做逐字回指并如实说明）→ 全通过 exit 0 否则 exit 1，记 `clause-verified`（含 pass/fail 载荷；本命令无落盘产物，直接记账）。
  - 文本模式显示截断必须显式标注（`…(截断显示，用 --json 取全文)`）；`--json` 输出完整 `Text`（逐字）。
  - `clause` 子命令**无 `--drawing`**。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Cli.Tests/ClauseCliTests.cs`：

```csharp
using System.Text.Json;
using CadAgent.Cli;
using CadAgent.Core.Audit;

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
        var (code, _, _) = Run("clause", "verify", "MinerU_建筑电气制图标准#3.1.1");
        Assert.Equal(1, code);
    }

    [Fact]
    public void UnknownSubcommand_ExitsOne()
    {
        var (code, _, err) = Run("clause", "nope");
        Assert.Equal(1, code);
        Assert.Contains("nope", err);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --nologo -v q`
Expected: FAIL（`clause` 走未知命令 → exit 1 与期望不符）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Cli/CommandRouter.cs` 的 switch 加一行（`case "building":` 之后）：

```csharp
                case "clause": return Clause(args, positional, agentDir, session, stdout, stderr);
```

新建 `src/CadAgent.Cli/CommandRouter.Clauses.cs`：

```csharp
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Cli;

/// <summary>
/// 切片#7：条款知识面 CLI（index/search/show/verify）。纯本地、零模型、零出境；
/// 索引落 agentDir/clause-index.json，先落盘后审计；源目录 --standards 或向上查找 standards-src。
/// </summary>
public static partial class CommandRouter
{
    internal static string? ResolveStandardsDir(string[] args)
    {
        if (GetOption(args, "--standards") is { Length: > 0 } explicitDir) return explicitDir;
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        for (int i = 0; i < 8 && dir is not null; i++, dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "standards-src");
            if (Directory.Exists(candidate)) return candidate;
        }
        return null;
    }

    private static string ProjectClausesDir(string agentDir) => Path.Combine(agentDir, "clauses-src");

    private static int Clause(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 2)
        {
            stderr.WriteLine("clause 需要子命令: index|search|show|verify");
            return 1;
        }
        return positional[1] switch
        {
            "index" => ClauseIndexCmd(args, agentDir, session, stdout, stderr),
            "search" => ClauseSearchCmd(args, positional, agentDir, stdout, stderr),
            "show" => ClauseShow(args, positional, agentDir, stdout, stderr),
            "verify" => ClauseVerify(args, positional, agentDir, session, stdout, stderr),
            _ => UnknownClauseSubcommand(positional[1], stderr),
        };
    }

    private static int UnknownClauseSubcommand(string sub, TextWriter stderr)
    {
        stderr.WriteLine($"未知 clause 子命令: {sub}（可用: index|search|show|verify）");
        return 1;
    }

    private static int ClauseIndexCmd(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string? std = ResolveStandardsDir(args);
        if (std is null)
        {
            stderr.WriteLine("未找到 standards-src（可用 --standards <dir> 指定）");
            return 1;
        }
        ClauseIndex index;
        try { index = ClauseIndexBuilder.Build(std, ProjectClausesDir(agentDir)); }
        catch (Exception ex) { stderr.WriteLine($"索引构建失败: {ex.Message}"); return 1; }

        string path = ClauseIndexStore.PathFor(agentDir);
        try { ClauseIndexStore.Save(path, index); }                     // 先落盘后审计
        catch (Exception ex) { stderr.WriteLine($"索引落盘失败: {ex.Message}"); return 1; }

        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
            "clause", "clause-index-built", path,
            JsonSerializer.Serialize(new { entries = index.Entries.Count, skipped = index.Skipped.Count, sources = index.SourceHashes.Count }),
            "", "", "", ""));
        stdout.WriteLine(JsonSerializer.Serialize(new
        {
            entries = index.Entries.Count,
            verified = index.Entries.Count(e => e.Layer == ClauseLayer.Verified),
            raw = index.Entries.Count(e => e.Layer == ClauseLayer.Raw),
            skipped = index.Skipped.Count,
            sources = index.SourceHashes.Count,
        }, SemanticJsonOpts));
        foreach (var s in index.Skipped) stdout.WriteLine($"skip\t{s}");
        return 0;
    }

    private static ClauseIndexLoad LoadClauseIndex(string[] args, string agentDir, TextWriter stderr)
    {
        string? std = ResolveStandardsDir(args);
        if (std is null)
        {
            stderr.WriteLine("未找到 standards-src（可用 --standards <dir> 指定）");
            return new ClauseIndexLoad(null, "未找到 standards-src");
        }
        return ClauseIndexStore.Current(agentDir, std, ProjectClausesDir(agentDir));
    }

    private static int ClauseSearchCmd(string[] args, string[] positional, string agentDir,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3) { stderr.WriteLine("用法: clause search <query> [--standard <key>] [--layer verified|raw|all] [--limit N] [--json]"); return 1; }
        var load = LoadClauseIndex(args, agentDir, stderr);
        if (load.Index is null) { stderr.WriteLine(load.Error!); return 1; }

        string layerOpt = GetOption(args, "--layer") ?? "all";
        ClauseLayer? layer = layerOpt switch
        {
            "verified" => ClauseLayer.Verified,
            "raw" => ClauseLayer.Raw,
            "all" => null,
            _ => null,
        };
        if (layerOpt is not ("verified" or "raw" or "all"))
        { stderr.WriteLine($"--layer 取值非法: {layerOpt}（verified|raw|all）"); return 1; }
        int limit = 20;
        if (GetOption(args, "--limit") is { Length: > 0 } lim && !int.TryParse(lim, out limit))
        { stderr.WriteLine($"--limit 不是整数: {lim}"); return 1; }

        var hits = ClauseSearch.Search(load.Index, positional[2], GetOption(args, "--standard"), layer, limit);
        if (hits.Count == 0) { stdout.WriteLine("无命中"); return 2; }

        if (args.Contains("--json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                hits = hits.Select(h => new
                {
                    id = h.Clause.Id, standardKey = h.Clause.StandardKey, standard = h.Clause.Standard,
                    standardVerification = h.Clause.StandardVerification, clause = h.Clause.Clause,
                    title = h.Clause.Title, text = h.Clause.Text, interpretation = h.Clause.Interpretation,
                    modal = h.Clause.Modal, layer = h.Clause.Layer.ToString(),
                    verification = h.Clause.Verification, pageJson = h.Clause.PageJson, pageText = h.Clause.PageText,
                    sourceFile = h.Clause.SourceFile, flags = h.Clause.Flags.ToString(), score = h.Score,
                }),
            }, SemanticJsonOpts));
            return 0;
        }
        foreach (var h in hits)
        {
            string text = h.Clause.Text.Replace("\n", " ");
            if (text.Length > 120) text = text[..120] + "…(截断显示，用 --json 取全文)";
            stdout.WriteLine($"{h.Clause.Id}\t{h.Clause.Layer}\t{h.Clause.Verification}\t{text}");
        }
        return 0;
    }

    private static int ClauseShow(string[] args, string[] positional, string agentDir,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3) { stderr.WriteLine("用法: clause show <clauseId>"); return 1; }
        var load = LoadClauseIndex(args, agentDir, stderr);
        if (load.Index is null) { stderr.WriteLine(load.Error!); return 1; }
        var matches = load.Index.Entries
            .Where(e => string.Equals(e.Id, positional[2], StringComparison.Ordinal)).ToList();
        if (matches.Count == 0) { stderr.WriteLine($"条款不存在: {positional[2]}"); return 1; }
        if (matches.Count > 1 || matches.Any(e => e.Flags.HasFlag(ClauseFlags.Duplicate)))
            stdout.WriteLine($"⚠ 该 Id 存在多条（歧义），引用将被拒载：{positional[2]}");
        foreach (var e in matches)
        {
            stdout.WriteLine($"Id: {e.Id}");
            stdout.WriteLine($"Standard: {e.Standard ?? "(源内无标准号)"} [{e.StandardVerification}]");
            stdout.WriteLine($"Clause: {e.Clause}\tTitle: {e.Title ?? ""}");
            stdout.WriteLine($"Layer: {e.Layer}\tVerification: {e.Verification}\tFlags: {e.Flags}");
            stdout.WriteLine($"Page(JSON/正文): {e.PageJson?.ToString() ?? "-"} / {e.PageText?.ToString() ?? "-"}");
            stdout.WriteLine($"SourceFile: {e.SourceFile}");
            stdout.WriteLine($"Text: {e.Text}");
            stdout.WriteLine($"Interpretation(解读，非引用): {e.Interpretation ?? ""}");
        }
        return 0;
    }

    private static int ClauseVerify(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3) { stderr.WriteLine("用法: clause verify <clauseId>"); return 1; }
        string? std = ResolveStandardsDir(args);
        if (std is null) { stderr.WriteLine("未找到 standards-src（可用 --standards <dir> 指定）"); return 1; }
        var load = ClauseIndexStore.Current(agentDir, std, ProjectClausesDir(agentDir));
        if (load.Index is null) { stderr.WriteLine(load.Error!); return 1; }
        var matches = load.Index.Entries
            .Where(e => string.Equals(e.Id, positional[2], StringComparison.Ordinal)).ToList();
        if (matches.Count == 0) { stderr.WriteLine($"条款不存在: {positional[2]}"); return 1; }

        var failures = new List<string>();
        foreach (var e in matches)
        {
            if (!string.Equals(e.Id, $"{e.StandardKey}#{e.Clause}", StringComparison.Ordinal))
                failures.Add($"{e.Id}: Id 与 StandardKey#Clause 不自洽");
            if (e.Text.Length == 0) failures.Add($"{e.Id}: Text 为空");
            if (e.Layer == ClauseLayer.Verified)
            {
                string file = e.SourceFile.StartsWith("clauses-src/", StringComparison.Ordinal)
                    ? Path.Combine(ProjectClausesDir(agentDir), Path.GetFileName(e.SourceFile))
                    : Path.Combine(std, Path.GetFileName(e.SourceFile));
                if (!File.Exists(file)) failures.Add($"{e.Id}: 源文件缺失 {e.SourceFile}");
                else if (!File.ReadAllText(file).Contains(e.Text, StringComparison.Ordinal))
                    failures.Add($"{e.Id}: Text 未在源文件逐字出现");
            }
            else stdout.WriteLine($"原始层不做逐字回指（块拼接）：{e.Id}");
        }

        bool pass = failures.Count == 0;
        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
            "clause", "clause-verified", positional[2],
            JsonSerializer.Serialize(new { pass, failures }), "", "", "", ""));
        if (pass) { stdout.WriteLine($"核验通过: {positional[2]}"); return 0; }
        foreach (var f in failures) stderr.WriteLine(f);
        return 1;
    }
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --nologo -v q`
Expected: PASS（11 新例全绿）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Cli/CommandRouter.Clauses.cs src/CadAgent.Cli/CommandRouter.cs tests/CadAgent.Cli.Tests/ClauseCliTests.cs
git commit -m "feat(cli): clause index/search/show/verify"
```

### Task 8: 规则消费入口绑定（LoadRuleSet 扩展 + 放行审计）

**Files:**
- Modify: `src/CadAgent.Cli/CommandRouter.Skills.cs`（`LoadRuleSet` 签名与绑定逻辑）
- Modify: `src/CadAgent.Cli/CommandRouter.cs`（RunPlan :227、Check :1429 两处调用点）
- Modify: `src/CadAgent.Cli/CommandRouter.Report.cs`（:57 调用点）
- Modify: `src/CadAgent.Cli/CommandRouter.Clauses.cs`（`AppendAllowanceAudits` + `clause verify --rule`）
- Test: `tests/CadAgent.Cli.Tests/ClauseBindingTests.cs`

**Interfaces:**
- Consumes: Task 4 `ClauseIndexStore.Current`；Task 6 `ClauseResolver`；Task 1 `ClauseAllowance`；既有 `SkillSet.Compose`/`SkillPackage`（sealed class，重建非 `with`）/`BuiltinRules.Load()`/`OpenAudit`/`Identity`/`AuditEntry`。
- Produces:
  - `private static SkillSet LoadRuleSet(string[] args, TextWriter? stderr = null, string? agentDir = null, List<ClauseAllowance>? allowances = null)`
  - `internal static void AppendAllowanceAudits(SqliteAuditStore audit, OperatorIdentity op, string session, IEnumerable<ClauseAllowance> allowances)`（kind `clause-unverified-allowed`，source `"clause"`，target=RuleId，payload `{clauseId, sourceFile}`）
  - `clause verify --rule <ruleId>`（规则形态：经绑定后报告 `Source` 实际值；legacy 无 ClauseRef 规则改为核对其 `Source.Excerpt` 是否在任一已核验条目 `Text` 中逐字出现）
  - 语义：**无任何规则含 ClauseRef → 直接 Compose（legacy 零成本）**；含 ClauseRef → `ClauseIndexStore.Current`（Error→`InvalidOperationException`，由 `Run` 兜底 stderr+exit 1，不记账）；逐规则 `ClauseResolver.Resolve`（Error→抛，消息含规则 Id）；`--allow-unverified` 决定放行；放行项收集进 `allowances` 由调用方记账；重建 `SkillPackage` 后 `Compose`。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Cli.Tests/ClauseBindingTests.cs`：

```csharp
using CadAgent.Cli;
using CadAgent.Core.Audit;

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

    private void WriteRule(string id, string? clauseRef)
    {
        string refLine = clauseRef is null ? "" : $"clauseRef: {clauseRef}\n";
        File.WriteAllText(Path.Combine(_pkg, "rules", id + ".yaml"), $@"
id: {id}
source:
  standard: GB/T 50786-2012
  clause: {(clauseRef is null ? "1.0.1" : clauseRef.Split('#')[1])}
  excerpt: {(clauseRef is null ? "图线宽度应根据图纸类型选用" : "")}
  verification: pending-original
force: recommended
severity: low
check:
  type: text-values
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
}
```

（若 `check` 在最小 DXF 夹具上因闸口/规则类型不兼容而无法稳定断言 exit 0，**不得弱化断言**——先核对 `text-values` 检查器在空图上的行为；若确属夹具不兼容，改用 `rule list`/`report` 等同样经过 `LoadRuleSet` 的消费命令做调用点冒烟，并在报告注明所选命令与理由。）

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --nologo -v q`
Expected: FAIL（`--rule` 未实现 / 绑定未接线）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Cli/CommandRouter.Skills.cs`：加 `using CadAgent.Data.Clauses;` 与 `using CadAgent.Core;`（若缺），把 `LoadRuleSet` 改为：

```csharp
    private static SkillSet LoadRuleSet(string[] args, TextWriter? stderr = null,
        string? agentDir = null, List<ClauseAllowance>? allowances = null)
    {
        var packages = GetOptionValues(args, "--skill", stderr).Select(SkillLoader.LoadDirectory).ToList();
        var builtin = BuiltinRules.Load();

        bool anyRef = builtin.Any(r => r.ClauseRef is not null) ||
                      packages.Any(p => p.Rules.Any(r => r.ClauseRef is not null));
        if (!anyRef) return SkillSet.Compose(builtin, packages);          // legacy 零成本

        if (agentDir is null)
            throw new InvalidOperationException("含 clauseRef 的规则需要 --project（agentDir）以加载条款索引");
        string? std = ResolveStandardsDir(args);
        if (std is null)
            throw new InvalidOperationException("含 clauseRef 的规则需要 standards-src（可用 --standards 指定）");
        var load = ClauseIndexStore.Current(agentDir, std, Path.Combine(agentDir, "clauses-src"));
        if (load.Index is null) throw new InvalidOperationException(load.Error!);

        bool allowUnverified = args.Contains("--allow-unverified");
        Rule Bind(Rule r)
        {
            var res = ClauseResolver.Resolve(r, load.Index, allowUnverified);
            if (res.Error is not null)
                throw new InvalidOperationException($"规则 {r.Id} 条款绑定失败: {res.Error}");
            if (res.Allowance is not null) allowances?.Add(res.Allowance);
            return res.Resolved;
        }

        var boundBuiltin = builtin.Select(Bind).ToList();
        var boundPackages = packages.Select(p => new SkillPackage
        {
            Manifest = p.Manifest,
            Rules = p.Rules.Select(Bind).ToList(),
            Aliases = p.Aliases,
            Steps = p.Steps,
            Symbols = p.Symbols,
            RoomNames = p.RoomNames,
            SourceDir = p.SourceDir,
        }).ToList();
        return SkillSet.Compose(boundBuiltin, boundPackages);
    }
```

三处调用点（RunPlan :227 / Check :1429 / Report :57）改为：

```csharp
        var allowances = new List<ClauseAllowance>();
        var ruleSet = LoadRuleSet(args, stderr, agentDir, allowances);
```

并在各自 `using var audit = OpenAudit(agentDir); var op = Identity(agentDir).Current;` 之后加：

```csharp
        AppendAllowanceAudits(audit, op, session, allowances);
```

（Report 路径若无 audit：加 `using var audit = OpenAudit(agentDir); var op = Identity(agentDir).Current;` 仅用于放行记账。）

`src/CadAgent.Cli/CommandRouter.Clauses.cs` 追加：

```csharp
    internal static void AppendAllowanceAudits(SqliteAuditStore audit, OperatorIdentity op,
        string session, IEnumerable<ClauseAllowance> allowances)
    {
        foreach (var a in allowances)
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "clause", "clause-unverified-allowed", a.RuleId,
                JsonSerializer.Serialize(new { clauseId = a.ClauseId, sourceFile = a.SourceFile }),
                "", "", "", ""));
    }
```

并在 `ClauseVerify` 开头加规则形态分支（`--rule <ruleId>`）：

```csharp
        if (args.Contains("--rule"))
        {
            string? ruleId = GetOption(args, "--rule");
            if (ruleId is null) { stderr.WriteLine("用法: clause verify --rule <ruleId> [--skill <dir>]"); return 1; }
            var allowances = new List<ClauseAllowance>();
            SkillSet set;
            try { set = LoadRuleSet(args, stderr, agentDir, allowances); }
            catch (InvalidOperationException ex) { stderr.WriteLine(ex.Message); return 1; }
            var rule = set.AllRules.FirstOrDefault(r => string.Equals(r.Id, ruleId, StringComparison.Ordinal));
            if (rule is null) { stderr.WriteLine($"规则不存在: {ruleId}"); return 1; }

            var failures = new List<string>();
            if (rule.ClauseRef is null)
            {
                stdout.WriteLine($"legacy 规则（无 clauseRef，手写摘录路径）: {rule.Id}");
                // legacy 零成本：索引未建/不可用时只披露，不失败（不要求为 legacy 规则先建索引）
                string? stdForLegacy = ResolveStandardsDir(args);
                var idxLoad = stdForLegacy is null
                    ? new ClauseIndexLoad(null, "未找到 standards-src")
                    : ClauseIndexStore.Current(agentDir, stdForLegacy, Path.Combine(agentDir, "clauses-src"));
                if (idxLoad.Index is null)
                    stdout.WriteLine($"（无索引可用，跳过逐字回指：{idxLoad.Error}）");
                else if (rule.Source.Excerpt.Length > 0 &&
                    !idxLoad.Index.Entries.Any(e => e.Layer == ClauseLayer.Verified &&
                        e.Text.Contains(rule.Source.Excerpt, StringComparison.Ordinal)))
                    failures.Add($"{rule.Id}: 手写摘录未在任何已核验条款 Text 中逐字出现");
            }
            else
            {
                stdout.WriteLine($"clauseRef: {rule.ClauseRef}");
                stdout.WriteLine($"Standard: {rule.Source.Standard}\tClause: {rule.Source.Clause}");
                stdout.WriteLine($"Verification: {rule.Source.Verification}");
                stdout.WriteLine($"Excerpt: {rule.Source.Excerpt}");
                if (rule.Source.Excerpt.Length == 0) failures.Add($"{rule.Id}: 绑定后 Excerpt 为空");
            }
            using var ruleAudit = OpenAudit(agentDir);
            var ruleOp = Identity(agentDir).Current;
            AppendAllowanceAudits(ruleAudit, ruleOp, session, allowances);
            ruleAudit.Append(new AuditEntry(DateTimeOffset.UtcNow, ruleOp.Account, ruleOp.Role.ToString(), session,
                "clause", "clause-verified", ruleId,
                JsonSerializer.Serialize(new { pass = failures.Count == 0, failures, clauseRef = rule.ClauseRef }),
                "", "", "", ""));
            if (failures.Count == 0) { stdout.WriteLine($"核验通过: {ruleId}"); return 0; }
            foreach (var f in failures) stderr.WriteLine(f);
            return 1;
        }
```

（该分支放在 `ClauseVerify` 的用法检查之后、**standards-dir/索引解析之前**——legacy 规则不得因索引未建而失败；`clauseId` 分支保持原样。规则 YAML 的 `check.type` 必须用仓库**已存在**的检查器 kind（实现者先读 `src/CadAgent.Data/Checks/` 确认实际名称，测试夹具里的 `text-values` 若不存在则换成真实 kind；`clause verify --rule` 路径不执行检查器故不受影响）。）

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --nologo -v q`
Expected: PASS（8 新例全绿；既有 Cli 用例 0 失败——legacy 路径零影响验证）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Cli/CommandRouter.Skills.cs src/CadAgent.Cli/CommandRouter.cs src/CadAgent.Cli/CommandRouter.Report.cs src/CadAgent.Cli/CommandRouter.Clauses.cs tests/CadAgent.Cli.Tests/ClauseBindingTests.cs
git commit -m "feat(cli): 规则消费入口条款绑定与未核验放行审计"
```

### Task 9: 真语料协议 + 全量门禁 + 变异自查 + spec 回填

**Files:**
- Create: `docs/verification/clause-protocol.md`
- Modify: `docs/superpowers/specs/2026-12-13-clause-knowledge-surface-design.md`（末尾追加「## 10. 实施回填」）
- Test: 无新增测试（本任务跑门禁与变异自查）

**Interfaces:**
- Consumes: Task 1-8 全部交付；既有 `standards-src/` 真语料（`extraction-electrical.md`、`extraction-model.md`、MinerU JSON）。
- Produces: 协议文档 + spec 回填段（数字与提交链**必须来自本任务实跑/实取**，不得复制其他切片）。

- [ ] **Step 1: 写协议文档**

`docs/verification/clause-protocol.md`，逐节写实（命令与旗标须与实际 CLI 一致；路径一律占位符，**不含绝对路径/机名/用户名**）：

```markdown
# 条款知识面真语料验收协议（切片 #7）

本协议用仓库现有 `standards-src/` 真语料复核条款索引与规则绑定的正确性；合成夹具是 CI 主闸口。

## 0. 前置
- 仓库根存在 `standards-src/`（`extraction-*.md` 已核验层 + `MinerU_*.json` 原始层）；说明书源（可选）放 `<project>/.cadagent/clauses-src/*.md`（人工锚点：`## <章节号> <标题>` + 正文开始前的 `<!-- page: N -->`）。
- 规则侧消费入口为 `check` / `run --skill` / `report`（共用 `LoadRuleSet`）；含 `clauseRef` 的规则须先建索引。

## 1. 命令清单
1. `cadagent clause index --project <project> [--standards <dir>]` —— 建索引（落 `<project>/.cadagent/clause-index.json`，先落盘后审计 `clause-index-built`；stdout 披露 entries/verified/raw/skipped/sources 与 `skip` 行）。
2. `cadagent clause search <query> --project <project> [--standard <key>] [--layer verified|raw|all] [--limit N] [--json]` —— 纯检索（无命中 exit 2；索引未建/损坏/过期 exit 1 并提示重建）。
3. `cadagent clause show <clauseId> --project <project>` —— 单条详情（Text/Interpretation/Flags/页码/来源/核验态；歧义 Id 显式标注）。
4. `cadagent clause verify <clauseId> --project <project>` —— 机器核验（Id 自洽、Text 非空、已核验层 Text 须在源文件逐字出现）记 `clause-verified`。
5. `cadagent clause verify --rule <ruleId> --project <project> [--skill <dir>] [--allow-unverified]` —— 规则形态核验（绑定后 Source 实际值；legacy 规则核对手写摘录是否在已核验条款中逐字出现）。
6. 消费入口冒烟：`cadagent check --drawing <dwg> --project <project> --skill <pkg>`（含 clauseRef 的规则绑定成功即正常执行；仅原始层条款默认 exit 1 并指路 `--allow-unverified`）。

## 2. 真语料核对项（逐项记录）
| 项 | 期望 | 实测 |
|---|---|---|
| 已核验层条目数 | == extraction §3 规则条文清单表格行数（去重前） |  |
| 原始层条款数 | == MinerU JSON 中带条款号的 title 块数 |  |
| 抽查 5 条已核验 Text | 与 extraction 源文件逐字一致（`clause verify` 通过） |  |
| 标准身份 | 转换件无标准号时 `StandardVerification=external-corroborated/pending-original` 且 `IdentityPending` |  |
| 说明书样例 | 1 份人工锚点 md 可索引，页码正确 |  |
| 检索抽样 | 3 个查询的命中与排序（同分按 Id） |  |

## 3. 诚实边界（验收逐条核对）
- 原始层（Raw）**不可进引用链**；仅 `--allow-unverified` 放行时标 `pending-original` 并记 `clause-unverified-allowed`。
- `Interpretation`（机器可检解释）是解读，永不进 `Text`/`Excerpt`。
- 截断（…）标 `Truncated`、⚠ 标 `OcrSuspect`、表格/视觉依赖标 `TablePresent`（不可作几何依据）、同 Id 多条标 `Duplicate` 且引用拒载。
- 标准号身份阻塞：待原件确认的标准号不得当已核验。
- 已核验层覆盖窄（仅检查相关摘录）；说明书锚点依赖人工标注；BM25 对同义表述召回有限（嵌入留后续）。
- 无 ClauseRef 的 legacy 规则零成本：不需要索引，行为不变。

## 4. 留证
`clause index` stdout、`clause search --json` 原始输出、`clause verify` 报告、审计 `clause-*` 序列；报告不含绝对路径/机名/用户名。
```

- [ ] **Step 2: 全量门禁第一轮**

```bash
dotnet build CadAgent.sln -v q --nologo
dotnet test CadAgent.sln --no-build --nologo -v q --filter "FullyQualifiedName!~Zwcad"
```
Expected: build 0 err；非 Zwcad 项目 0 失败。**分项目数字记录进报告**（Core/Data/Cli 必看；Zwcad live 环境性按 #6 §14.2 口径记录，不计回归）。

- [ ] **Step 3: 全量门禁第二轮（确定性复核）**

同 Step 2 再跑一遍；两轮数字逐项目对比（差异如实记录；Adapters.Acad 并行抖动属已知）。

- [ ] **Step 4: 变异心算自查（spec §7 六条，逐条改坏→跑对应用例→确认必红→`git checkout` 还原）**

| 变异 | 预期必红用例 |
|---|---|
| `ExtractionMdSegmenter` 把解释列拼进 `Text` | `Segment_TextIsVerbatimQuoteAndNeverContainsInterpretation` |
| `ClauseResolver` 把原始层当已核验填充（去掉 Raw 分支判断） | `Resolve_RawOnly_DefaultRejects` / `Resolve_RawOnly_AllowUnverified_…` |
| `ClauseSearch` 去掉 `ThenBy(Id)` 次级键 | `Search_TieScore_OrdersByIdOrdinal` |
| `ClauseIndexStore.Current` 去掉 stale 哈希比对 | `Current_SourceChanged_ReturnsStaleError`（及 CLI `Search_StaleIndex_…`） |
| `ClauseResolver` 去掉 Duplicate/多条拒载 | `Resolve_Duplicate_Rejects` / `Resolve_DuplicateFlagOnSingleEntry_Rejects` |
| `ClauseResolver` 在未放行路径填充 `pending-original` | `Resolve_RawOnly_DefaultRejects` |

任一变异仍绿＝该测试假绿，须在本任务内补强断言（不得留到终审）；还原后 `git status` 必须干净。

- [ ] **Step 5: spec §10 回填**

在 spec 末尾追加（数字与哈希**来自本任务实跑/实取**）：

```markdown
## 10. 实施回填（YYYY-MM-DD 实测）

- 提交链：T1…T8 各提交哈希 + 本回填提交（`git log --oneline` 实取）。
- 门禁：两轮全量数字（分项目通过/失败/跳过；Zwcad live 环境性口径）。
- 变异自查：六条逐条结果（红/绿）。
- 实现现状（与本 spec 的偏差，如有）：逐条如实（如无偏差写「无」）。
- 残余边界（与 §9 合并核对）：标准号身份阻塞、已核验层覆盖窄、说明书人工锚点、BM25 同义召回、Duplicate 需人工补 extraction。
- 未执行项：真语料协议未在本切片执行（§2 核对表为空属诚实状态）。
```

- [ ] **Step 6: 提交**

```bash
git add docs/verification/clause-protocol.md docs/superpowers/specs/2026-12-13-clause-knowledge-surface-design.md
git commit -m "docs: 条款知识面真语料协议与 spec 实施回填"
```
（Step 4 若补强了断言，先单独提交 `test: 变异自查补强`。）
