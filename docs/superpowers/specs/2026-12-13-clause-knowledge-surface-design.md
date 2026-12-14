# 规范条文文本知识面（切片 #7）设计

状态：已确认（§1 架构 / §2 组件与错误处理 / §3 测试与验收，2026-12-13 用户逐节拍板）。
范围：条款级索引 + 纯检索（无 LLM、零模型配置、零出境）+ 接入既有 `Rule.Source` 与审图报告引用链。
上游：#2（深读）、#6（楼层描述）、#1（布灯净距）已合并 main（5cb0ab8）。本切片不动三者冻结契约。

## 0. 背景与目标

规范条文目前散落在 `standards-src/`：MinerU 原始 JSON（含 OCR 噪声、转换件内无标准号）与人工核验的 `extraction-*.md`（逐字摘录+页码锚点+⚠ 标记）；规则包（`examples/skills/electrical|model`）的 excerpt 由 `RulePackageDataTests` 做数据↔源双向逐字守卫。缺口是**可检索性与引用一致性**：找条款靠人翻文件，规则与报告的引用靠手写 excerpt。#7 目标：条款级可检索、引用单一真相、检索层零模型配置。

原 SAG 方案（本地知识库）经评估降为**可选后端候选**：其检索路径依赖决策模型，会叠加一套 LLM 端点/密钥/出境配置，与既有 `CadAgent.Llm` profile+出境闸重复且使检索从确定性变为模型依赖。

## 1. 已锁定决策

| 编号 | 决策 | 来源 |
|---|---|---|
| D7-1 | 索引源＝**双层**：已核验层（`extraction-*.md`）可引用、标 `source-text`；原始层（MinerU JSON）全量可检索、标 `pending-original`、**不可进引用链**；标准身份外部核对→`external-corroborated` | 用户拍板 |
| D7-2 | 检索契约＝**库 API + CLI**（`clause index/search/show/verify`），不对外暴露服务（与「接口是出站的、CLI 是用户与脚本入口」总纲一致） | 用户拍板 |
| D7-3 | 规则侧＝**引用条款 ID**：`Rule` 加可选尾参 `ClauseRef`，`Excerpt` 由索引运行时填充（单一真相）；legacy 手写 Excerpt 路径逐字保留 | 用户拍板 |
| D7-4 | 文本范围＝规范条文 + **人工整理的纯文本/Markdown 说明书**（不解析 PDF/DOCX；锚点人工标注） | 用户拍板 |
| D7-5 | 未核验处置＝**默认拒载 + 显式放行**：仅原始层命中时默认拒载，`--allow-unverified` 才降级填原文+`pending-original`+记审计（旗标暂定挂在规则消费命令 check/skill run 上） | 用户拍板 |
| D7-6 | 索引存储＝**派生 JSON + 源哈希守卫**（`clause index` 重建；源变→索引 stale 拒用），与既有原子写 JSON 模式一致 | 用户拍板 |

## 2. 不变量

1. **确定性**：同输入同输出；索引内容不含时间戳；检索排序带 Id 次级键；无 LLM、无网络、无嵌入。
2. **引用链只用已核验层**：原始层文本永不进 `Excerpt`，除非显式放行且标 `pending-original` + 记审计。
3. **解读与原文分离**：「机器可检解释」列进 `Interpretation`，**绝不进 `Text`/`Excerpt`**。
4. **逐字保真**：`Text` 与源逐字一致（仅剥外层引号；截断 `…`、⚠ 记为 Flags，不改写不补全）。
5. **歧义/缺失 fail-closed**：Duplicate、未命中、索引 stale、YAML 与索引不一致一律拒载。
6. **加性契约**：`Rule`/`RuleLoader` 只加可选 `ClauseRef`；legacy 规则零影响；#2/#6/#1 冻结面不动。
7. **诚实标注**：`Verification` 三态与 Flags 必须随引用进报告；待确认标准号不得当已核验。
8. **先落盘后审计**；零出境、零模型配置。

## 3. 数据模型

```csharp
// src/CadAgent.Core/Clauses/ClauseModel.cs
namespace CadAgent.Core;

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

public sealed record ClauseRecord(
    string Id,                    // "{StandardKey}#{Clause}"
    string StandardKey,           // 源文件 stem（稳定键，不依赖待确认标准号）
    string? Standard,             // 标准号（如 GB/T 50786-2012；转换件内无则 null）
    string StandardVerification,  // source-text / external-corroborated / pending-original
    string Clause,                // 条款号（款归一：3.4.1 款1 → 3.4.1-1）
    string? Title,
    string Text,                  // 逐字原文（唯一可进 Excerpt 的字段）
    string? Interpretation,       // 解读（绝不进 Excerpt）
    string? Modal,                // 情态词（必须/应/宜/可）
    ClauseLayer Layer,
    string Verification,
    int? PageJson, int? PageText,
    string SourceFile,
    ClauseFlags Flags);

public sealed record ClauseIndex(
    IReadOnlyList<ClauseRecord> Entries,
    IReadOnlyDictionary<string, string> SourceHashes,
    IReadOnlyList<string> Skipped);   // 解析失败行/无锚点说明书（披露，不静默丢）
```

`Rule` 加尾参（既有 8 参构造逐字兼容）：`string? ClauseRef = null`；`RuleLoader` DTO 加 `clauseRef` 解析。

**条款 ID 归一**：条文列「3.4.1 款1（JSON页10）」→ `Clause="3.4.1-1"`、页码锚点单列；`StandardKey` 用源文件 stem（如 `MinerU_建筑电气制图标准`）——因已核验层明示「转换件内无标准号 ⚠」，标准号另存外部核对值与其核验态。

## 4. 组件与切分契约

| 组件 | 文件 | 职责 |
|---|---|---|
| ClauseModel | `src/CadAgent.Core/Clauses/ClauseModel.cs` | 纯记录，无 IO |
| ExtractionMdSegmenter | `src/CadAgent.Data/Clauses/` | `extraction-*.md` §3「规则条文清单」表格行 → `ClauseRecord(Verified)`；摘录列→`Text`（剥外层引号）；解释列→`Interpretation`；情态列→`Modal`；⚠/节选/拆块→Flags |
| MinerUJsonSegmenter | 同上 | 带条款号 title 块切分，其后 text 块归入至下一条款号 title；非条款 title（前言/目次/Contents）跳过；表格块→`TablePresent`；`Layer=Raw`+`pending-original`；页码 `page_idx+1` |
| ManualDocSegmenter | 同上 | `agentDir/clauses-src/*.md`：`## <章节号> <标题>` + 可选 `<!-- page: N -->` + 正文 → `ClauseRecord(Verified, 说明书)`；无锚点→Skipped |
| ClauseIndexBuilder | 同上 | 汇总+源哈希+原子 JSON（tmp+GUID+Move）；**索引文件落 `agentDir/clause-index.json`**（单文件，含仓库级 `standards-src` 与项目级 `clauses-src` 两类源）；条目按 `(StandardKey, Clause, Layer, SourceFile)` Ordinal 排序；无时间戳 |
| ClauseSearch | 同上 | BM25 倒排 over `Clause+Title+Text`；确定性排序（分数降序→Id Ordinal）；standard/layer 过滤；返回逐字 Text+元数据+Flags |
| ClauseResolver | 同上 | `Rule.ClauseRef` → 填充/拒载/放行；返回绑定结果供消费命令记账。**绑定点＝规则消费入口（check / skill run）加载规则后的一次绑定**——builtin/skill 规则加载器本身不改（不碰冻结面）；无 ClauseRef 的 legacy 规则直接透传 |
| CommandRouter.Clauses | `src/CadAgent.Cli/` | `clause index/search/show/verify` |
| RuleModel/RuleLoader | 既有 | `ClauseRef` 可选尾参 + DTO 解析（加性） |

## 5. CLI 语义与退出码

- `clause index [--project]`：重建索引（仓库级 `standards-src` + 项目级 `agentDir/clauses-src`）；源缺失→exit 1（不建空索引）；先落盘后审计 `clause-index-built`；stdout 披露条目数/跳过数。
- `clause search <query> [--standard <key>] [--layer verified|raw|all] [--limit N] [--json]`：只读；无命中 exit 2；stale→拒用 exit 1。
- `clause show <clauseId>`：单条详情（Text/Interpretation/Flags/页码/来源文件/Verification）。
- `clause verify <clauseId|ruleId>`：机器核验（逐字命中+条款号匹配）输出报告，记 `clause-verified`。
- 规则消费命令（check/skill run）加可选 `--allow-unverified`（D7-5）；放行记 `clause-unverified-allowed`（ruleId+clauseId+来源文件）。
- 退出码 0/1/2（2=无命中）。

## 6. 错误处理与降级

| 情形 | 行为 |
|---|---|
| 源缺失 | `clause index` 报错 exit 1，不建空索引冒充 |
| extraction 表格行解析失败（列数不符/无条款号） | 入 `Skipped` 并披露原因，不静默丢；索引照建 |
| 同 Id 多条（拆块） | 都收录并打 `Duplicate`；`ClauseRef` 解析遇多条→拒载（歧义不猜） |
| 索引 stale（源哈希不符） | search/show/verify 与规则绑定全部拒用 + 提示重建 |
| 索引文件损坏 | 视为未建 + 明确报错，不静默当空 |
| ClauseRef 仅原始层命中 | 默认拒载（报错含 `clause search` 指路）；`--allow-unverified`→填原文+`pending-original`+审计 |
| ClauseRef 完全未命中 | 始终拒载（放行也不填） |
| YAML `Source.Standard/Clause` 与索引不一致 | 拒载（索引为准） |
| 说明书锚点缺失 | 跳过 + 披露 |
| 检索无命中 | exit 2 + 空结果 |
| 审计 | 先落盘后记账；构建失败不记成功账 |
| 零出境 | 索引与检索纯本地：无网络、无 LLM、无嵌入；报告引用带 Verification 与 Flags，`pending-original` 显式标「原始未核验」 |

## 7. 测试与验收

单元测试（TDD）：
- ExtractionMdSegmenter：条款号+款归一、页码锚点、剥引号、⚠/节选→Flags、情态；**Text 与摘录列逐字相等且不含 Interpretation**；列数不符→Skipped；拆块→Duplicate；`## 3` 之外章节不误收。
- MinerUJsonSegmenter：切分与归属、非条款 title 跳过、表格→TablePresent、页码、全 Raw+pending-original。
- ManualDocSegmenter：锚点解析、无锚点→Skipped。
- ClauseIndexBuilder：源哈希、排序确定性、原子写无残留、**无时间戳**、损坏→视为未建、源缺失→报错不产空索引。
- ClauseSearch：条款号/关键词命中、**同分按 Id**、layer/standard 过滤、无命中空、Text 逐字一致。
- ClauseResolver：已核验填充+source-text；仅原始→拒载/放行降级；未命中→始终拒载；Duplicate→拒载；YAML 不一致→拒载；**legacy 无 ClauseRef 零影响**（既有规则包全绿）；stale→拒载。
- RuleLoader 加性：`clauseRef` 解析 + 旧 YAML 逐字兼容。
- ClauseCli：四子命令、exit 0/1/2、stale 拒用、审计 kind、非法源、`--allow-unverified` 记账。

验收：
- 门禁全量两轮（Zwcad live 环境性按既有口径）。
- 真语料协议 `docs/verification/clause-protocol.md`：①已核验层条目数 == extraction §3 表格行数（去重前）；②抽查 5 条 `Text` 与 extraction 逐字一致（沿用数据↔源双向守卫思路）；③原始层条款数 == JSON 条款号 title 数；④说明书样例 1 份；⑤`clause search` 抽样查询命中与排序记录；⑥报告不含绝对路径/机名。
- 变异心算自查：Interpretation 混进 Text→红；原始层当已核验填充→红；去掉排序 Id 次级键→红；去掉 stale 检查→红；去掉 Duplicate 拒载→红；pending-original 无放行路径填充→红。

## 8. 非目标（留后续）

- PDF/DOCX 自动解析、嵌入向量/语义检索、LLM 问答、对外 HTTP/MCP 服务。
- SAG 集成（降为可选后端候选，非本切片）。
- 规则自动生成、条款跨标准冲突推理、图形/图例几何（#2/#1 域）。

## 9. 初始残余边界（实施后如实回填）

- 标准身份阻塞：转换件内无标准号 → `StandardVerification` 为 `pending-original`/`external-corroborated`，不得当已核验。
- 已核验层覆盖窄（仅检查相关摘录），未摘录条款只能命中原始层（不可引用）。
- 说明书锚点依赖人工标注；BM25 对同义表述召回有限（嵌入留后续）。
- Duplicate 需人工补 extraction 或指定序号。

## 10. 实施回填（2026-12-14 实测）

- 提交链（`git log --oneline ab7420b..HEAD` 实取）：
  - T1 `447c99b` feat(core): 条款记录模型与 Rule.ClauseRef 加性尾参 + `d7fef13` fix(core): ClauseRef 空摘录防 NRE 与两例补测
  - T2 `541aa11` feat(clauses): 已核验层切分（extraction 表格→条款记录） + `01b9c00` fix(clauses): 源文件 bullet 形态 StandardKey 兜底（真实语料 3/4 覆盖）
  - T3 `0852ce0` feat(clauses): 原始层与说明书层切分 + `163df94` fix(clauses): 切分器防御门控（非字符串类型/溢出）与页码门控补测
  - T4 `98dd311` feat(clauses): 索引构建与存取（源哈希 stale/原子写/确定性排序） + `38b2f3c` fix(clauses): 索引存取防御守卫与源缺失/增删补测
  - T5 `abc5cfb` feat(clauses): BM25 纯检索（确定性排序/逐字透传） + `0545f83` fix(clauses): 检索索引数组化（完全相同记录不抛）与回归锁
  - T6 `5b03988` feat(clauses): 规则条款绑定（填充/拒载/放行/歧义与不一致 fail-closed） + `77096c7` fix(clauses): 绑定歧义措辞与 Standard 回退补测
  - T7 `91f7453` feat(cli): clause index/search/show/verify + `fa7b047` fix(cli): clause 源缺失报错去双写与 layer 映射死支路清理
  - T8 `092ed69` feat(cli): 规则消费入口条款绑定与未核验放行审计 + `17fe8bd` fix(cli): 绑定入口文案与放行守卫、规则查找防英文序列异常
  - 本回填提交：`docs: 条款知识面真语料协议与 spec 实施回填`（自指哈希不入自身文本，落库后见 `git log -1`）

- 门禁（两轮全量实跑：`dotnet build CadAgent.sln -v q --nologo` 两轮 0 错误；`dotnet test CadAgent.sln --no-build --nologo -v q --filter "FullyQualifiedName!~Zwcad"`，分项目 通过/失败/跳过）：

  | 项目 | 第一轮 | 第二轮 |
  |---|---|---|
  | Core | 351/0/0 | 351/0/0 |
  | Data | 1101/0/6 | 1101/0/6 |
  | Cli | 471/0/14 | 471/0/14 |
  | View | 728/0/3 | 728/0/3 |
  | Adapters.Acad | 167/0/16 | 167/0/16 |
  | Acceptance | 194/0/0 | 194/0/0 |
  | PerfBaseline | 90/0/0 | 90/0/0 |
  | TArchBridge | 76/0/0 | 76/0/0 |
  | Llm | 33/0/0 | 33/0/0 |
  | Report | 31/0/0 | 31/0/0 |

  合计 3242 通过 / 0 失败 / 39 跳过 / 3681 总计；两轮逐项目数字一致（仅时长差异）。Adapters.Zwcad（live）被 `!~Zwcad` 滤除，环境性按 #6 §14.2 口径记录，不计回归。

- 变异自查（六条逐条：临时改坏→对应用例必红→`git checkout` 还原；还原后 `git status` 干净，无假绿、无补强提交）：
  1. ExtractionMdSegmenter 解释列拼进 Text → `Segment_TextIsVerbatimQuoteAndNeverContainsInterpretation` 红。
  2. ClauseResolver 去掉 Raw 分支判断（原始层当已核验填充） → `Resolve_RawOnly_DefaultRejects` 与 `Resolve_RawOnly_AllowUnverified_FillsPendingOriginalWithAllowance` 双红。
  3. ClauseSearch 去掉 `ThenBy(Id)` 次级键 → `Search_TieScore_OrdersByIdOrdinal` 红。
  4. ClauseIndexStore.Current 去掉 stale 哈希比对 → `Current_SourceChanged_ReturnsStaleError` 与 CLI `Search_StaleIndex_ExitsOneWithRebuildHint` 双红。
  5. ClauseResolver 去掉 Duplicate/多条拒载 → `Resolve_Duplicate_Rejects` 与 `Resolve_DuplicateFlagOnSingleEntry_Rejects` 双红。
  6. ClauseResolver 在未放行路径填充 `pending-original` → `Resolve_RawOnly_DefaultRejects` 红（放行路径用例不受此变异影响保持绿，两用例数学互斥符合预期）。

- 实现现状（与本 spec 的偏差，逐条如实）：
  1. RuleLoader：ClauseRef 非空豁免 excerpt 必填（D7-3 必要适配，legacy 逐字不变）；ClauseRef 空摘录防 NRE（`?? ""`）。
  2. ExtractionMdSegmenter：StandardKey 取「源文件」表格行优先、全文首个 `MinerU_*.json` 兜底（真实语料 3/4 源文件在前言 bullet）；`款1–5` 折叠 `-1` 丢区间（brief 正则逐字）；摘录 `[^"]*` 遇内层半角引号截断。
  3. MinerUJsonSegmenter：table 块无 lines 键容错（真实 72 个）；非字符串 type/content 门控。
  4. ClauseSearch：分词 CJK 二元组 IsCjk 先判（brief 旧序致中文零 token 的真 bug 已修）；`Match.End()`→`Index+Length`；索引数组化（完全相同记录不抛）；avgDl 防御三元不可达、Match 前向扫描最坏 O(n²)（条款级文本可接受）。
  5. ClauseResolver：Standard-null 守卫＝放行路径必要条件（YAML 自述值保留、`pending-original` 诚实标注）；歧义措辞「多条同 Id 或 Duplicate 标志」。
  6. CLI：JSON 默认 `\uXXXX` 转义（逐字回指不受影响）；`clause verify --rule` 用「目标规则判定先行」（brief 代码与测试 4 数学互斥）；夹具 check.type=`lineweight-group`（brief 的 text-values 不存在）。
  7. 未接线调用点披露：view 校验 / semantic scan / rule adjudicate 未接入 agentDir 绑定——含 ClauseRef 的规则在这些命令上硬拒（拒绝放行，fail-closed 安全）；`--allow-unverified` 仅 check / run / report / `clause verify --rule` 可用且必记 `clause-unverified-allowed`。后续接线留后续。
  8. 终审修复波 R4（已实现）：审图报告 `RuleVerifications`（核对方式列）对含 ClauseRef 的规则追加索引身份态+Flags 注解（`source-text｜身份: external-corroborated｜[Truncated][IdentityPending]` 形态，`ClauseVerificationAnnotation.BuildVerificationAnnotation`，`src/CadAgent.Data/Clauses/`；填表于 `CommandRouter.Report.BuildRuleVerifications`）；索引不可用/条目缺失如实标注「标志未核」；Raw 条目基准恒 `pending-original`；legacy 规则文本逐字不变。View 侧填表未接线（见上条 7），不随本波变更。

- 残余边界（与 §9 合并核对）：标准号身份阻塞（转换件无标准号，`external-corroborated`/`pending-original` 不得当已核验）；已核验层覆盖窄（仅检查相关摘录）；说明书人工锚点；BM25 同义召回有限（嵌入留后续）；Duplicate 需人工补 extraction 或指定序号。
- 未执行项：真语料协议未在本切片执行（`docs/verification/clause-protocol.md` §2 核对表为空属诚实状态）。
