# ③规范入 RAG（CHM 规范大全 → 条款面 + 向量混合检索 + 带引问答）设计

> 日期：2026-12-19。状态：分节设计已逐节确认（§1-§6，含§5 诊断日志增补），本文为落盘 spec，待用户审阅。
> 上游：底图化项目三块能力之三（①②已合并收口）；复用 #7 条款知识面（`docs/superpowers/specs/2026-12-13-clause-knowledge-surface-design.md`）。

## 0. 背景与目标

院里电气专业有一本《2024版电气专业标准规范大全(9月4日更新).chm》（561MB 标称/实测 587,207,905 字节）。
目标：解包入库为可检索可引用的条款知识面（#7），并新增**嵌入向量混合检索**与**LLM 带引问答**。

### 0.1 已锁定决策（用户逐项拍板）

| # | 决策 | 内容 |
|---|---|---|
| D-1 | 目标产出 | 方案 1：并入 #7 条款面（CHM→条款→既有 clause 索引）+ **嵌入向量混合检索（BM25+向量）+ LLM 生成答案** |
| D-2 | 入库范围 | **全量文本 221 本**（A 族 80 + B 族 141）；纯图 27 本与低文本 8 本 `Skipped` 披露（不做 OCR，另案） |
| D-3 | embedding | DashScope `tongyi-embedding-vision-plus-2026-03-06`，默认维度 **1024**；**可配置切换**（profile 中改 model/dimension/endpoint） |
| D-4 | 路线 | 先侦察再定（已完成，见 §0.2）→ 嵌入向量混合检索 + 带引回指问答（fail-closed） |

### 0.2 侦察硬事实（设计依据，2026-12-19 实测；throwaway 报告 `outputs/recon-spec-rag/recon-report.md`）

1. **解包**：`hh.exe -decompile <dir> <chm>` 仅**纯 ASCII 路径**成功（20,502 文件/710MB）；**非 ASCII 路径（中文+`·`）静默失败返回 0 零产物**——必须用 ASCII 工作目录。
2. **语料**：256 本标准目录（规范 86/规范22 95/规范33 65/规范44 3/sandyka 7）；11,718 htm + 111 html；中文字符约 820 万；`条文说明/` 子目录仅 5/256；GB2312/GB18030 编码。
3. **HTML 三族**：
   - **A 族 80 本**：独立成行条款号（`^\d+(\.\d+){1,3}$`，6510 条锚点），后接正文段（FrontPage 风）；
   - **B 族 141 本**：CSS 新式，**全角句点**条款号同行带标题（`9．2．1  概述`）；公式/表格为碎块文本；部分正文成图；
   - **C 族 27 本**：纯图（文字<50 字，需 OCR/视觉，无文本可切）。
4. **嵌入实测（HTTP 200）**：端点 `POST https://dashscope.aliyuncs.com/api/v1/services/embeddings/multimodal-embedding/multimodal-embedding`；请求 `{"model":"tongyi-embedding-vision-plus-2026-03-06","input":{"contents":[{"text":"…"}]},"parameters":{"dimension":1024}}`；响应 `output.embeddings[].embedding`（float[]）+ `usage`。**单条 text 上限 1,024 token**；单请求 ≤20 contents；可用维度 64/128/256/512/1024/1152（默认 1152）；价格 0.0005 元/千 token；RPM 1200/TPM 9.6M。
5. **UTF-8 body 坑**：Git Bash 把中文写在 `-d` 参数里会按 GBK 编码 → HTTP 400（"Required body invalid"）；经 UTF-8 文件/流发送正常（C# HttpClient 天然 UTF-8，无碍）。
6. 仓库有 `CadAgent.Llm.OpenAiClient`（聊天，DashScope 兼容端点）与 `DpapiKeyProtector`（DPAPI 密钥保护）；**无任何嵌入/向量设施**。
7. 用户提供 DashScope workspace key 已在原生端点实测可用（仅运行时环境变量使用，绝不落盘明文/入库）。

## 1. 范围

**做**：CHM 解包编排、A/B 两族 HTML 切分（→ `ClauseRecord`）、`clause embed`（派生向量）、`clause search --mode`、`clause ask`（带引回指）、诊断日志（§5 增补）。
**不做**：27 本纯图 OCR/视觉（Skipped 披露）；条文说明入条文索引（仅披露）；PDF/DOCX 其他源；对外 HTTP/MCP 服务；图形/几何。

## 2. 不变量

1. **逐字保真**：`Text` 与 CHM HTML 源码逐字可对查（仅剥标签/解实体/结构空白归一；不改写不补全）；碎片表格公式原文保留。
2. **派生层不污染原文**：问答答案与向量都是派生层——`Text`/`Interpretation` 永不被改写；答案标「派生回答，非原文」。
3. **引用链 fail-closed**：`ask` 答案必须含 ≥1 个 `[clause:ID]` 且 ID∈召回集合；零引用/集外引用/LLM 失败→拒答 exit 非 0。
4. **有界诚实**：无锚点/纯图/条文说明一律 `Skipped` 计数+原因披露，不静默丢。
5. **哈希守卫**：`clause-vectors.json` 的 IndexHash 与 `clause-index.json` 不符 → stale 拒用；Model/Dimension 不符 → 拒用。
6. **纯层不变**：无网络、无 LLM 的 `clause index/search(bm25)/show/verify` 确定性与全部 #7 不变量保持；缺省 `--mode bm25` 旧行为逐字不变。
7. **脱敏**：日志/输出/JSON 无绝对路径、无机名；API key 仅 DPAPI 存储、日志脱敏闸打码（`sk-***`）。
8. **失败有据**：每条失败必写一条诊断日志（§5），含 stage/HTTP 状态/request_id/重试次数；可离线排查。

## 3. 架构与数据流（§1 确认稿）

```
CHM ──[unpack·离线]──> HTML 树 ──[ChmHtmlSegmenter]──> ClauseRecord ──> clause-index.json（既有·加一路源）
                                                                          │
                                              [clause embed·离线]────────┤ 批量/重试/续跑
                                                                          ▼
                                                                   clause-vectors.json（派生·哈希守卫）
                                                                          │
   [clause search: bm25|semantic|hybrid] ◄── 索引+向量 ───────────────────┤ 在线
   [clause ask <问题>: 混合召回 top-K → LLM 带引作答] ◄───────────────────┘
   诊断日志：<agentDir>/logs/clause.log（JSONL，全命令失败/成功摘要）
```

## 4. 数据模型与存储（§2 确认稿）

**复用 `ClauseRecord`（不新增字段）——CHM 源映射**：

| 字段 | CHM 取值 |
|---|---|
| StandardKey | 标准目录名（如 `42 GBT13870.2-2016`） |
| Standard | 内封页文本抽规范号全角归一（`GB/T 13870.2-2016`）；抽不到 null |
| StandardVerification | `pending-original` |
| Clause | 归一化条款号（全角 `．`→`.`；款归一沿用 #7） |
| Title | B 族同行标题（如「概述」）；A 族通常 null |
| Text | 条文逐字（剥标签后正文） |
| Layer / Verification | `Verified` / `source-text` |
| Flags | `TablePresent`（含 table/img）、`Duplicate`（同 Id 多条）等 |
| SourceFile | 解包树内相对路径（脱敏无绝对路径）；PageJson/PageText=null |

**新派生文件** `clause-vectors.json`（`<agentDir>/clause-vectors.json`）：
`{ Version, Model, Dimension, ChunkChars, IndexHash, Vectors: [{ClauseId, ChunkIndex, TextHash, Vector}] }`——无时间戳；`IndexHash` 与 `clause-index.json` 不符拒用。
**配置** `llm-profiles.json` 加性节 `embedding`：`{ name, url, model="tongyi-embedding-vision-plus-2026-03-06", dimension=1024, apiKey(DPAPI), batchSize≤20, timeoutSeconds }`。
**CLI 加性**：`clause chm-ingest <chm> [--unpack-dir <ascii>] [--keep-unpack]`；`clause embed [--profile] [--resume]`；`clause search … [--mode bm25|semantic|hybrid]`；`clause ask <问题> [--top-k 8] [--profile]`；`clause logs [--tail N] [--level error]`。

## 5. CHM 解包与切分规则（§3 确认稿）

1. **解包**：验 `ITSF` 魔数；`hh.exe -decompile` 到**纯 ASCII 工作目录**（`%TEMP%` 非 ASCII 时落 `C:\ProgramData\CadAgent\chm-unpack`；中文路径拒绝并给指引）；等进程退出+文件数稳定；`--keep-unpack` 可留存，默认临时。
2. **两族锚点**（GB18030 解码）：
   - **A 族**：行全匹配 `^\d+(\.\d+){1,3}$` → 后续正文段到下一锚点/节标题/文件尾 → `Text`；
   - **B 族**：行首 `^\d+(．\d+){1,3}\s+\S`（全角点归一入 `Clause`）→ 行余为 `Title`，后续段为 `Text` 到下一锚点/章标题（单级数字行）。
3. **保真与旗标**：剥标签解实体（`&nbsp;`→空格/数字实体），仅结构空白归一；块内 `<table>`/`<img>`→`TablePresent`；同 `Clause` 多条→`Duplicate`；标准号归一；非条文（前言/目次/封面/`条文说明/` 子目录）不入条文索引→`Skipped` 计数披露；纯图 27 本与无锚点文件→`Skipped` 逐条原因；`StandardKey` 用目录名避撞键。

## 6. 嵌入、混合检索与问答（§4 确认稿）

1. **`clause embed`**：从 `clause-index.json` 按块切（单块 ≤800 字符保守压 1024-token 上限，超长条款多块 `ChunkIndex`）；每请求 ≤20 contents 批量；429/5xx 指数退避 ≤3 次；部分失败→已得向量落盘+缺失清单 exit 非 0，`--resume` 按 `{ClauseId,ChunkIndex,TextHash}` 续跑。
2. **`clause search --mode`**：`bm25` 旧行为不变（缺省）；`semantic` 查询 embed→余弦取条款最高块分；`hybrid` 两路排名 **RRF(k=60) 融合**→分数降序→Id Ordinal 次级键（浮点比较固定精度截断防平台差异）；semantic/hybrid 无 vectors 或 stale/不符→拒用提示。
3. **`clause ask`**：混合召回 top-K **原文** → 编号条款表 prompt → 现有聊天 `OpenAiClient` 生成 → 强制 `[clause:ID]` 引用校验（≥1 且 ∈ 召回集），否则 fail-closed 拒答 exit 非 0；输出标「派生回答，非原文」；只进 stdout + 审计 `clause-ask`（问题哈希/召回 ID 集/引用 ID 集/模型），不写回 index/Text；缺 profile→指引 exit 1。

## 7. 错误处理与降级（§5 确认稿，含诊断日志增补）

| 情形 | 行为 |
|---|---|
| hh 失败 / 非 ASCII 目标 | 响亮拒绝 + 指引；不留半成品 |
| 非 ITSF | exit 1 |
| 无锚点/纯图/条文说明 | `Skipped` 披露，索引照建 |
| embedding 缺 profile/key 无效/网络失败 | exit 1+指引；已得向量保留可 `--resume`；429/5xx 有界重试 |
| vectors stale / 缺失 / model·dim 不符 | semantic/hybrid/ask 拒用 exit 1（提示 `clause embed`） |
| LLM 超时/错误 | `ask` 有界重试后 fail-closed |
| 零引用 / 引用不在召回集 | fail-closed 拒答 exit 非 0 |
| `--mode bm25` | 完全离线不变 |

**诊断日志（持久化）**：
- 落点 `<agentDir>/logs/clause.log`（gitignored、append-only、UTF-8 JSONL）；超 **5MB 轮转**（`.1/.2`，留 3 个）。
- 行格式 `{ts, level(Info|Warn|Error), cmd, stage, code, msg, data}`；每条失败必一条 Error/Warn，成功写一行摘要（条目数/跳过数/耗时）。
- `stage`：`unpack/segment/embed-batch/embed/search/ask/llm-call`；网络类带 **HTTP 状态 + DashScope `request_id` + 重试次数**；`data` 带条款 Id/块号/批号、hh 退出码与解包文件数轮询值、哈希前缀；异常类型+消息截断 500 字。
- **脱敏硬闸**：写前过滤 `Authorization`/`apiKey`/`sk-` token→`sk-***`；绝不落 Key 明文。
- 查看入口：`clause logs [--tail N] [--level error]`；`--resume` 失败清单与日志批号对齐。
- 与审计分工：`audit.db` 只记动作摘要（`clause-chm-ingest`/`clause-embed`/`clause-ask`），`clause.log` 记诊断细节（堆栈/重试/request_id），排障以日志为主。

## 8. 测试与验收（§6 确认稿）

1. **合成夹具单测（必绿、零网络）**：ChmHtmlSegmenter（A/B 锚点/章界/TablePresent/全角归一/无锚点→Skipped/条文说明不入条文，变异自证）；ClauseVectorStore（stale/维度模型不符拒用、RRF 确定性排序）；嵌入客户端（mock HttpMessageHandler：批量≤20、分块、429 重试、部分失败+续跑）；问答（假 LLM：有引用过/零引用拒/集外拒/不回写）；日志（失败必写/脱敏闸/轮转）。
2. **真数据验收（`docs/verification/spec-rag-protocol.md`）**：全量 `chm-ingest` 跑批（256 本→入库条款数/A/B 族计数/Skipped 清单如实入表）；**逐字抽样对拍** 20 条 vs HTML 源码；**检索评测集** 15~20 条院电气常见问题报 bm25/semantic/hybrid 命中率对比（差异如实不设硬门禁）；**问答抽检** 10 问人工核定引用对题+支撑；嵌入成本实测回填。
3. **门禁**：`dotnet test !~Zwcad` 不劣化；真实网络调用不进 CI（mock 层单测+本地验收跑批）。
