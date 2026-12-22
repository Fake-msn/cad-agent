# CHM 条款切分截断与重复 Id 修复实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.
> **本仓库执行约束（用户既定纪律，优先于上行推荐）：禁派子代理，一律 superpowers:executing-plans 内联逐任务执行；测试必须前台同步跑完拿到输出才算完成。**

**Goal:** 修复条款切分的三缺陷（列举项误当章边界截断正文、带空格条款号不成锚点、原文/条文说明同 Id 撞车），重入库+重嵌入后复测问答，使引用条款原文足以支撑答案。

**Architecture:** 三处改动全部收在 `ChmHtmlSegmenter`（切分语义：章标题判据、锚点正则+余项分流、条文说明源 Id 后缀），索引/检索/问答其余管线不动。重入库用既有 `clause chm-ingest` 全量重建，重嵌入用 `clause embed`，复测沿用协议 §4 的 10 问。

**Tech Stack:** .NET 8 / C#、xUnit、既有 CadAgent.Cli 命令面（clause chm-ingest / embed / search / ask）。

**Spec:** `docs/superpowers/specs/2026-12-22-clause-segment-truncation-design.md`（证据与口径；问答核定见 `outputs/spec-rag-qa-check/review-sheet.md`、`docs/verification/spec-rag-protocol.md` §4/§7）。

## Global Constraints

- 逐字保真不变量：`Text` 去空白后必须是源 HTML 剥标签纯文本去空白后的子串（对拍口径=协议 §2 脚本）；任何切分改动不得改写条文用字。
- 既有行为保持：章标题「5  特殊波形」型仍收口上一条（`Segment_FamilyB_…_ChapterBoundary` 测试必须不改断言通过）；条文说明**目录**整体跳过；`MinCharsForText=50` 闸；`TablePresent` 文件级旗标；`ClauseDuplicateMarker` 排序口径。
- 测试命令在仓库根执行；全量门禁 `dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad"` **0 失败、通过数 ≥ 3674**（2026-12-19 基线 3674/0/36）。
- 提交不改 git config，逐次环境变量身份（用户已知悉署名借用）：
  ```bash
  GIT_AUTHOR_NAME="Fake-msn" GIT_AUTHOR_EMAIL="Fake-msn@users.noreply.github.com" \
  GIT_COMMITTER_NAME="Fake-msn" GIT_COMMITTER_EMAIL="Fake-msn@users.noreply.github.com" \
  git commit -m "..."
  ```
- **不 push、不建 PR、不合并**——实现完成后等用户逐次指令（push/PR/合并分别授权）。
- 重嵌入会产生费用（≈1.40 元上界估算，790 批口径），用户 2026-12-22 已同意；嵌入/聊天密钥只经环境变量注入（`CADAGENT_LLM_API_KEY="$DASHSCOPE_API_KEY"`），不落盘、不进提交。
- Windows GBK 控制台不直接 print 中文（脚本输出落 UTF-8 文件再 Read）；Python 写回保留 newline 防 LF→CRLF 假 diff。
- 归档证据不覆盖：`outputs/spec-rag-acceptance-spec-rag/` 与 `outputs/spec-rag-qa-check/` 只读；新证据落 `outputs/spec-rag-reingest-20261222/`。
- 已知披露（不修，写入复核表）：≤20 字且无句末标点的短列举项（如「2 保护接地导体」）仍会被当章标题收口——残余风险如实披露。

---

### Task 1: 章边界判据——列举项不再截断正文（缺陷①）

**Files:**
- Modify: `src/CadAgent.Data/Clauses/ChmHtmlSegmenter.cs`（`SegmentText` B 分支 135 行附近 + 新增判据辅助）
- Test: `tests/CadAgent.Data.Tests/Clauses/ChmHtmlSegmenterTests.cs`

**Interfaces:**
- Consumes: 既有 `ChmHtmlSegmenter.SegmentHtml(html, standardKey, standard, sourceFile)`。
- Produces: 新增 `internal static bool IsChapterHeading(string line)`（本 Task 内自用；Task 2 复用 `LooksLikeHeading`）。

- [x] **Step 1: 写失败测试**（追加到 `ChmHtmlSegmenterTests`）

```csharp
[Fact]
public void Segment_FamilyB_ListItemWithTerminalPunct_NotChapterBoundary()
{
    string html = "<p>7．3  等电位联结</p><p>建筑物内的接地导体应实施保护等电位联结：<br>1 进出建筑物外墙处的金属管线；<br>2 钢筋混凝土结构中的钢筋。</p>";
    var r = ChmHtmlSegmenter.SegmentHtml(html, "s1", null, "dir/a.htm");
    var c = Assert.Single(r.Entries);
    Assert.Equal("7.3", c.Clause);
    Assert.Contains("1 进出建筑物外墙处的金属管线；", c.Text);
    Assert.Contains("2 钢筋混凝土结构中的钢筋。", c.Text);
}

[Fact]
public void Segment_FamilyB_ChapterHeadingStillFlushes_LongListItemStays()
{
    string html = "<p>9．2．1  概述</p><p>脉冲效应正文。</p><p>5  特殊波形</p><p>章外文本不进上一条。</p>" +
                  "<p>6．1  小节标题</p><p>1 我国各工厂对采用树干式配电已有相当长时间，绝大部分车间的运行电工没有对此配电方式提出否定的意见</p><p>列举后文。</p>";
    var r = ChmHtmlSegmenter.SegmentHtml(html, "s2", null, "dir/b.htm");
    Assert.Equal(2, r.Entries.Count);
    Assert.DoesNotContain("章外文本", r.Entries[0].Text);   // 章标题「5  特殊波形」照旧收口
    Assert.Contains("1 我国各工厂", r.Entries[1].Text);      // >20 字列举项（无句末标点）不再收口
    Assert.Contains("列举后文。", r.Entries[1].Text);
}
```

- [x] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~Segment_FamilyB_ListItem|FullyQualifiedName~Segment_FamilyB_ChapterHeading" > outputs/spec-rag-reingest-20261222/task1-red.log 2>&1; echo RC=$?`
Expected: FAIL（`ListItemWithTerminalPunct` 断言 Contains 列举项失败——现 `BChapterRx` 在「1 进出…」处收口）。

- [x] **Step 3: 最小实现**（`ChmHtmlSegmenter.cs`）

在静态字段区（`BChapterRx` 之后）加：

```csharp
private static readonly char[] SentenceEndChars =
    { '。', '；', '：', '，', '、', '？', '！', '…', '）', ')', '』', '」', '》', '〉' };

/// <summary>标题/章标题形态：短（≤20 字）且不以句末标点结尾。
/// 修复①：列举项（「1 进出建筑物外墙处的金属管线；」）几乎都带句末标点或超长，不再被当章边界截断。</summary>
internal static bool LooksLikeHeading(string s) =>
    s.Length <= 20 && Array.IndexOf(SentenceEndChars, s[^1]) < 0;

internal static bool IsChapterHeading(string line) =>
    LooksLikeHeading(line) && BChapterRx.IsMatch(line);
```

`SegmentText` B 分支把 `if (clause is not null && BChapterRx.IsMatch(line)) { Flush(); continue; }` 改为：

```csharp
if (clause is not null && IsChapterHeading(line)) { Flush(); continue; }
```

- [x] **Step 4: 跑测试确认通过**

Run: 同 Step 2 命令，Expected: PASS（含既有 `Segment_FamilyB_…_ChapterBoundary` 等全部 ChmHtmlSegmenter 用例）。

- [x] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Clauses/ChmHtmlSegmenter.cs tests/CadAgent.Data.Tests/Clauses/ChmHtmlSegmenterTests.cs
# 同 Global Constraints 的 env 身份
git commit -m "fix(clause): B族章边界不再误切列举项——短标题+无句末标点才收口（截断①）"
```

---

### Task 2: 带空格条款号成锚点 + 锚点余项按形态分流（缺陷②）

**Files:**
- Modify: `src/CadAgent.Data/Clauses/ChmHtmlSegmenter.cs`（`BAnchorRx`、`SegmentText` B 分支锚点处理）
- Test: `tests/CadAgent.Data.Tests/Clauses/ChmHtmlSegmenterTests.cs`

**Interfaces:**
- Consumes: Task 1 的 `LooksLikeHeading`。
- Produces: `BAnchorRx` 具名组 `no`（条款号，允许数字段内空格）与 `rest`（同行余项）；条款号归一去空白（`"7. 3. 1"`→`"7.3.1"`）。Task 3 依赖 `SegmentText` 的 `Flush()` 内 Id 拼接点。

- [x] **Step 1: 写失败测试**

```csharp
[Fact]
public void Segment_FamilyB_SpacedClauseNumber_Anchor_RestSentenceGoesToBody()
{
    string html = "<p>7．3  等电位联结</p><p>7. 3. 1  建筑物内的接地导体、总接地端子和下列可导电部分应实施保护等电位联结：<br>1 进出建筑物外墙处的金属管线；<br>2 钢筋。</p><p>7. 3. 2  保护联结导体的截面面积应符合表7.3.2的规定。</p>";
    var r = ChmHtmlSegmenter.SegmentHtml(html, "s1", null, "dir/a.htm");
    Assert.Equal(2, r.Entries.Count);                    // 章锚点 7.3 无正文跳过；7.3.1/7.3.2 各一条
    Assert.Equal("7.3.1", r.Entries[0].Clause);
    Assert.Null(r.Entries[0].Title);                     // 余项是整句条文→落 Text 不落 Title
    Assert.StartsWith("建筑物内的接地导体、总接地端子和下列可导电部分应实施保护等电位联结：", r.Entries[0].Text);
    Assert.Contains("2 钢筋。", r.Entries[0].Text);       // 列举项随 Task 1 保留
    Assert.Equal("7.3.2", r.Entries[1].Clause);
    Assert.Equal("保护联结导体的截面面积应符合表7.3.2的规定。", r.Entries[1].Text);
}

[Fact]
public void Segment_FamilyB_ShortTitleLikeRest_StaysTitle()
{
    string html = "<p>9．2．1  概述</p><p>脉冲效应正文。</p><p>2.0.10  TN系统 TN system</p><p>定义正文。</p>";
    var r = ChmHtmlSegmenter.SegmentHtml(html, "s2", null, "dir/b.htm");
    Assert.Equal(2, r.Entries.Count);
    Assert.Equal("概述", r.Entries[0].Title);
    Assert.Equal("TN系统 TN system", r.Entries[1].Title); // ≤20 字无句末标点→仍作 Title
    Assert.Equal("定义正文。", r.Entries[1].Text);
}
```

- [x] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~SpacedClauseNumber|FullyQualifiedName~ShortTitleLikeRest" > outputs/spec-rag-reingest-20261222/task2-red.log 2>&1; echo RC=$?`
Expected: FAIL（现 `BAnchorRx` 不认「7. 3. 1」，7.3.1/7.3.2 不成条目）。

- [x] **Step 3: 最小实现**

`BAnchorRx` 换为（DetectFamily 的 `IsMatch` 语义不变）：

```csharp
private static readonly Regex BAnchorRx = new(
    @"^(?<no>\d+(?:[ 　]*[．.][ 　]*\d+){1,3})[ \t\u3000]+(?<rest>\S.*)$", RegexOptions.Compiled);
```

`SegmentText` B 分支锚点块整体替换为：

```csharp
var m = BAnchorRx.Match(line);
if (m.Success)
{
    Flush();
    clause = NormalizeClauseNo(m.Groups["no"].Value)
        .Replace(" ", "").Replace("\t", "").Replace("\u3000", "");
    string rest = m.Groups["rest"].Value.Trim();
    if (rest.Length > 0 && LooksLikeHeading(rest)) title = rest;
    else if (rest.Length > 0) buffer.Add(rest);   // 整句条文落正文，绝不丢
    continue;
}
if (clause is not null && IsChapterHeading(line)) { Flush(); continue; }
if (clause is not null && line.Length > 0) buffer.Add(line);
```

（删除原 `int sp = line.IndexOfAny(...)` 拆分——空格在条款号内部，按首个空白切会切错。）

- [x] **Step 4: 跑测试确认通过**（全量 ChmHtmlSegmenter 用例 + Step 2 过滤器）

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~ChmHtmlSegmenter" > outputs/spec-rag-reingest-20261222/task2-green.log 2>&1; echo RC=$?`
Expected: PASS。若既有用例固定了旧行为（Title 语义），按 Spec §2 口径更新断言并在提交信息注明。

- [x] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Clauses/ChmHtmlSegmenter.cs tests/CadAgent.Data.Tests/Clauses/ChmHtmlSegmenterTests.cs
git commit -m "fix(clause): B族带空格条款号成锚点+余项整句归正文（截断②，Title/正文按≤20字无句末标点分流）"
```

---

### Task 3: 原文/条文说明 Id 分离（缺陷③）

**Files:**
- Modify: `src/CadAgent.Data/Clauses/ChmHtmlSegmenter.cs`（新增 `IsCommentarySource`，`Flush()` 内 Id 拼接）
- Test: `tests/CadAgent.Data.Tests/Clauses/ChmHtmlSegmenterTests.cs`、`tests/CadAgent.Data.Tests/ClauseIndexStoreTests.cs`

**Interfaces:**
- Consumes: Task 2 后的 `SegmentText`/`Flush`。
- Produces: 条文说明源条目 `Id = $"{standardKey}#{clause}-说明"`；`internal static bool IsCommentarySource(string sourceFile)`（文件名 `^t\d+\.`（不分大小写）或含「条文说明」；`条文说明/` 目录整体跳过的行为不变）。真拆块（原文,原文）仍由 `ClauseDuplicateMarker` 打 Duplicate。

- [x] **Step 1: 写失败测试**

`ChmHtmlSegmenterTests.cs` 追加：

```csharp
[Fact]
public void SegmentHtml_CommentaryFileName_GetsSuffixId()
{
    string html = "<p>7. 3. 1  应实施保护等电位联结：<br>1 金属管线；</p>";
    var com = ChmHtmlSegmenter.SegmentHtml(html, "GB55024-2022", null, "规范33/GB55024-2022/t073.htm");
    Assert.Equal("GB55024-2022#7.3.1-说明", com.Entries[0].Id);
    var com2 = ChmHtmlSegmenter.SegmentHtml(html, "GB50052-2009", null, "规范/GB50052-2009/条文说明7.htm");
    Assert.Equal("GB50052-2009#7.3.1-说明", com2.Entries[0].Id);
}

[Fact]
public void SegmentHtml_OriginalAndCommentary_SameClause_DistinctIds()
{
    string html = "<p>7. 3. 1  应实施保护等电位联结：<br>1 金属管线；</p>";
    var raw = ChmHtmlSegmenter.SegmentHtml(html, "GB55024-2022", null, "规范33/GB55024-2022/073.htm");
    var com = ChmHtmlSegmenter.SegmentHtml(html, "GB55024-2022", null, "规范33/GB55024-2022/t073.htm");
    Assert.Equal("GB55024-2022#7.3.1", raw.Entries[0].Id);
    Assert.Equal("GB55024-2022#7.3.1-说明", com.Entries[0].Id);
}
```

`ClauseIndexStoreTests.cs` 追加（构造 CHM 解包树走 `ClauseIndexBuilder.Build(repo, proj, new ChmIngestInput(unpackRoot, chmPath))`，模式照 `Build_CrossFileDuplicateId_MarksDuplicate` 的临时目录风格）：

```csharp
[Fact]
public void Build_CommentaryAndOriginal_SameClause_NotMarkedDuplicate()
{
    string unpack = Path.Combine(_root, "unp");
    string std = Path.Combine(unpack, "规范33", "GB55024-2022");
    Directory.CreateDirectory(std);
    var gb = System.Text.Encoding.GetEncoding("gb18030");
    File.WriteAllText(Path.Combine(std, "073.htm"),
        "<p>7．3  等电位联结</p><p>7. 3. 1  应实施保护等电位联结：<br>1 金属管线；</p>", gb);
    File.WriteAllText(Path.Combine(std, "t073.htm"),
        "<p>7．3  等电位联结</p><p>7. 3. 1  本条说明了等电位联结的范围。<br>1 金属管线的解释。</p>", gb);
    string chm = Path.Combine(_root, "x.chm"); File.WriteAllBytes(chm, new byte[] { 1, 2, 3 });
    var idx = ClauseIndexBuilder.Build(_repo, _proj, new ChmIngestInput(unpack, chm));
    var pair = idx.Entries.Where(e => e.Clause == "7.3.1").ToList();
    Assert.Equal(2, pair.Count);
    Assert.Contains(pair, e => e.Id == "GB55024-2022#7.3.1");
    Assert.Contains(pair, e => e.Id == "GB55024-2022#7.3.1-说明");
    Assert.All(pair, e => Assert.False(e.Flags.HasFlag(ClauseFlags.Duplicate)));
}
```

- [x] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~CommentaryFileName|FullyQualifiedName~OriginalAndCommentary|FullyQualifiedName~NotMarkedDuplicate" > outputs/spec-rag-reingest-20261222/task3-red.log 2>&1; echo RC=$?`
Expected: FAIL（现两源同 Id、被打 Duplicate）。

- [x] **Step 3: 最小实现**

`ChmHtmlSegmenter.cs` 新增：

```csharp
private static readonly Regex CommentaryNameRx = new(@"^t\d+\.", RegexOptions.Compiled | RegexOptions.IgnoreCase);

/// <summary>条文说明源（t073.htm / T31.htm / 条文说明7.htm）：Id 加 -说明 后缀与原文消歧（内容保留）。</summary>
internal static bool IsCommentarySource(string sourceFile)
{
    string name = Path.GetFileName(sourceFile);
    return name.Contains("条文说明") || CommentaryNameRx.IsMatch(name);
}
```

`SegmentText` 开头（`var flags = ...` 附近）加 `bool commentary = IsCommentarySource(sourceFile);`；`Flush()` 内条目构造改 Id 拼接：

```csharp
string id = $"{standardKey}#{clause}" + (commentary ? "-说明" : "");
entries.Add(new ClauseRecord(
    id, standardKey, standard, "pending-original",
    clause, title, body, null, null,
    ClauseLayer.Verified, "source-text", null, null, sourceFile, flags));
```

- [x] **Step 4: 跑测试确认通过**（Step 2 过滤器 + 全量 `FullyQualifiedName~Clause`）

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~Clause" > outputs/spec-rag-reingest-20261222/task3-green.log 2>&1; echo RC=$?`
Expected: PASS（`ClauseResolver` 的歧义拒载行为不动——真拆块仍拒载；若有测试把「原文+说明=Duplicate」当预期，按 Spec §2 更新为 DistinctIds 断言并在提交信息注明）。

- [x] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Clauses/ChmHtmlSegmenter.cs tests/CadAgent.Data.Tests/Clauses/ChmHtmlSegmenterTests.cs tests/CadAgent.Data.Tests/ClauseIndexStoreTests.cs
git commit -m "fix(clause): 条文说明源Id加-说明后缀与原文消歧（缺陷③，内容不删不失）"
```

---

### Task 4: 重入库 + 统计对拍

**Files:**
- 无源码改动；产物目录 `outputs/spec-rag-reingest-20261222/`（gitignored）；报告 `outputs/spec-rag-reingest-20261222/reingest-stats.md`。

**Interfaces:**
- Consumes: Task 1-3 的切分器；`clause chm-ingest`（`<chm> [--unpack-dir <ascii>] [--keep-unpack]` + `--standards`）。
- Produces: 新项目 `outputs/spec-rag-reingest-20261222/proj/.cadagent/clause-index.json`（Task 5 的 embed/ask 输入）；统计对照表。

- [x] **Step 1: 确认源与目录**（执行前提）

```bash
ls -la "C:/Users/aaa12/AppData/Local/Temp/src-chm-test.chm"   # 期望 587207905 字节（ASCII 副本，协议 §1 口径）
ls "C:/Temp/cadagent-chm-unpack-2" 2>&1                      # 期望不存在（hh 解包目录必须空/新，防混库）
```
若 ASCII 副本缺失：把院 CHM 原件复制到纯 ASCII 路径（如 `C:/Temp/src-chm-20261222.chm`），**原件只读不动**；hh.exe 对非 ASCII 源静默失败（协议 §7）。

- [x] **Step 2: 重建 Release 并重入库**

```bash
cd "E:/随机任务 ·Qoder·"
dotnet build src/CadAgent.Cli/CadAgent.Cli.csproj -c Release --nologo -v q
./src/CadAgent.Cli/bin/Release/net8.0/CadAgent.Cli.exe --project outputs/spec-rag-reingest-20261222/proj \
  clause chm-ingest "C:/Users/aaa12/AppData/Local/Temp/src-chm-test.chm" \
  --unpack-dir C:/Temp/cadagent-chm-unpack-2 --keep-unpack --standards standards-src \
  > outputs/spec-rag-reingest-20261222/ingest.stdout.txt 2>&1; echo RC=$?
```
Expected: RC=0；stdout 首行 JSON 含 entries/skipped 计数。

- [x] **Step 3: 统计对拍**（脚本落 `outputs/spec-rag-reingest-20261222/audit-stats.py`，对照旧值）

对新 `clause-index.json` 统计并写 `reingest-stats.md`，逐项对照：

| 指标 | 旧值（2026-12-19 库） | 预期 |
|---|---|---|
| 条目总数 | 14,939 | ≥14,939（细锚点应更多，如实报） |
| `-说明` 后缀条目 | 0（混同 Id） | ≈6,863 量级（同源文件口径） |
| 重复 Id 数 | 1,522（覆盖 3,134 条） | 显著下降（残余=真拆块+说明拆块，如实报数） |
| Text 以「：/:」结尾 | 644 | 显著下降（如实报数） |
| 逐字对拍 | 20/20（协议 §2） | 对 `GB55024-2022#7.3.1`、`GB50052-2009#2.0.10`、`GB50052-2009#7.0.1-说明` 用协议 §2 脚本逐字 OK |

统计脚本口径（对照 `outputs/spec-rag-qa-check` 的既有审计思路）：

```python
import json, sys, os, re, collections
sys.stdout.reconfigure(encoding='utf-8')
es = json.load(open(sys.argv[1], encoding='utf-8'))['Entries']
colon = [e for e in es if (e.get('Text') or '').rstrip().endswith(('：', ':'))]
ids = collections.Counter(e['Id'] for e in es)
dups = {k: v for k, v in ids.items() if v > 1}
print('entries', len(es))
print('shuoming', sum(1 for e in es if e['Id'].endswith('-说明')))
print('dup_ids', len(dups), 'dup_entries', sum(dups.values()))
print('colon_end', len(colon))
```

- [x] **Step 4: 抽样逐字对拍**（协议 §2 脚本口径）

对 3 个目标 Id：`clause show <id>` 取 Text 落文件 → 在 `C:/Temp/cadagent-chm-unpack-2` 找 SourceFile → GB18030 解码剥标签去空白 → 检查 Text 去空白后是子串。Expected: 3/3 OK（含 `-说明` 条目与其 t 源文件对拍）。

- [x] **Step 5: 提交统计报告**

```bash
git add docs/superpowers/specs/2026-12-22-clause-segment-truncation-design.md docs/superpowers/plans/2026-12-22-clause-segment-truncation.md docs/verification/spec-rag-protocol.md
git commit -m "docs(clause): 切分修复spec+计划+协议§4用户核定回填（重入库统计在outputs归档）"
```
（spec/plan/协议 §4 是本轮已写文档，一并入库；`outputs/` 证据不入 git。）

---

### Task 5: 重嵌入 + 10 问复测 + 文档回填

**Files:**
- 无源码改动；证据 `outputs/spec-rag-reingest-20261222/ask-*.txt`、`q1-recall.txt`、`embed.stdout.txt`。
- Modify: `docs/verification/spec-rag-protocol.md`（§4 机器列刷新 + §7 新增修复披露）、`outputs/spec-rag-qa-check/review-sheet.md`（复测对照）。

**Interfaces:**
- Consumes: Task 4 的 `clause-index.json`；`clause embed`/`clause search`/`clause ask`。
- Produces: 复测结论（Q1 引用是否命中完整条文）；协议数字刷新。

- [x] **Step 1: 重嵌入**（费用 ≈1.40 元上界估算，用户 2026-12-22 已同意）

```bash
CADAGENT_LLM_API_KEY="$DASHSCOPE_API_KEY" ./src/CadAgent.Cli/bin/Release/net8.0/CadAgent.Cli.exe \
  --project outputs/spec-rag-reingest-20261222/proj clause embed \
  > outputs/spec-rag-reingest-20261222/embed.stdout.txt 2>&1; echo RC=$?
```
Expected: RC=0，0 失败批；向量数随条目数变化（如实报）。若报配额/积分不足：先查余额再提示充值（不代充）。

- [x] **Step 2: Q1 召回核对**

```bash
CADAGENT_LLM_API_KEY="$DASHSCOPE_API_KEY" ./src/CadAgent.Cli/bin/Release/net8.0/CadAgent.Cli.exe \
  --project outputs/spec-rag-reingest-20261222/proj \
  clause search "低压配电系统的接地形式有哪些？" --limit 8 --mode hybrid \
  > outputs/spec-rag-reingest-20261222/q1-recall.txt 2>&1; echo RC=$?
```
Expected: top-8 含内容完整的 `GB50052-2009#2.0.10`（TN 三型枚举）或 `GB55024-2022#7.2`/`GB50052-2009#2.0.11/12`；如实报（召回确定性，若仍未命中列为遗留项）。

- [x] **Step 3: 10 问复测**（问题集与命令口径=协议 §4；复用 `outputs/spec-rag-qa-check/run-ask.sh` 改 PROJ/OUT 为 reingest 目录）

Run: `bash outputs/spec-rag-reingest-20261222/run-ask.sh`
Expected: 每问 exit 0/3 如实落 `ask-1.txt`…`ask-10.txt`；带引答案引用的原文须含实质内容（不再是「冒号截断只定位」）；拒答口径不变（集外引 fail-closed）。

- [x] **Step 4: 文档回填**

- `docs/verification/spec-rag-protocol.md`：§4 表「是否带引/备注」列按复测刷新（两列人工核定留新一轮待用户复核，注明旧核定日期）；§7 增补修复披露（三缺陷修复行为、残余：≤20 字无标点短列举项仍可能收口、真拆块 Duplicate 仍在、GB14050-2008 未收录）。
- `outputs/spec-rag-qa-check/review-sheet.md` 追加「复测对照（2026-12-22 修复后）」小节。

- [x] **Step 5: 全量门禁**

```bash
dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad" > outputs/spec-rag-reingest-20261222/gate.log 2>&1; echo DOTNET-TEST-RC=$?
```
Expected: RC=0、0 失败、通过数 ≥3674。

- [x] **Step 6: 提交 + 收口汇报**

```bash
git add docs/verification/spec-rag-protocol.md
git commit -m "docs(clause): 修复后重入库/重嵌入/10问复测数字回填协议（§4/§7）"
```
汇报：修复前后统计对照、Q1 召回与 10 问结果、门禁数字、残余披露；**不 push**，等用户指令。

---

## Self-review 记录（计划作者自查）

- Spec 覆盖：缺陷①→Task 1、②→Task 2、③→Task 3、验收（统计/逐字/复测/门禁）→Task 4-5 ✓；不变量在 Global Constraints ✓。
- 占位符扫描：所有代码/命令为实内容 ✓；Task 4/5 为跑批步骤，Expected 均给出判据 ✓。
- 类型一致性：`IsChapterHeading`/`LooksLikeHeading`/`IsCommentarySource`/`ChmIngestInput(UnpackDir, ChmPath)`（ChmSource.cs:6 实签名）前后一致；Id 拼接 `$"{standardKey}#{clause}"` 与 ClauseModel `ClauseDuplicateMarker`（按 Id 分组）联动无冲突 ✓。
- 已知取舍（披露）：`LooksLikeHeading` 的 ≤20 字+无句末标点判据对「短且无标点的列举项」仍会误收口——残余风险写入 Task 1 Global Constraints 与协议 §7。
