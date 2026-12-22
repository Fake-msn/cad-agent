# 构件关系面（图形语义补盲 + 系统/空间关系知识）设计

> 日期：2026-12-23。状态：分节设计已逐节确认（§1-§5），本文为落盘 spec，待用户审阅。
> 上游：③规范入 RAG（PR#57）收口后的剩余两缺口——(b) 图形语义识别、(c) 构件→系统→空间关系知识；挂接键由 ②（ArchFacts，Handle/SheetId）与 #6（StoreyModel，FloorFact/SheetFact/RoomFact.CandidateId）已交付。

## 0. 背景与目标

电气专业"按系统/按房间出清册"需要知道**每个构件属于哪个系统、在哪个房间/楼层**。现状：语义扫描产出实体级标注（`SemanticAnnotation`：类/句柄/来源/置信），② 交付了房间/围护/轴网/图例事实（带 `Handle`+`SheetId`），#6 交付了楼层归属与房间候选（`RoomCandidate`：`Id`+`Polygon`+`Confirmed`）；但全仓**没有系统/空间关系模型**，也**没有把视觉 claims 扩到图形语义**（`VisionReader` 只认文字/符号名）。

目标：新增**独立、加性**的「关系面」模块——`cadagent relate` 命令族——把电气平面图上的构件挂到 系统 / 房间 / 楼层 三类边上，产出可回指的关系事实（`relations.json` + 清册报告），并提供确定性清册查询与带引 LLM 问答。视觉层扩到「符号类别 + 标注归属」为看不到类别的符号补盲（过信才用）。

### 0.1 已锁定决策（用户逐项拍板，2026-12-23）

| # | 决策 | 内容 |
|---|---|---|
| R-1 | 范围 | (b) 图形语义识别 + (c) 构件→系统→空间关系知识，**合并一份 spec** |
| R-2 | 目标产出 | **面向下游消费**（关系是中间态，产物给下游用） |
| R-3 | 首个下游场景 | **按系统/房间的清册问答** |
| R-4 | 关系证据来源 | **文字/符号规则优先**（确定性、可单测） |
| R-5 | (b) 的角色 | **为 (c) 补盲**：只认「符号类别 + 标注归属」，交叉校验过信才用，不过信进歧义清单 |
| R-6 | 系统分类词表 | **可配置 YAML 词表**（内置电气常见系统默认，项目可覆写） |
| R-7 | 关系边 | 构件→系统 / 构件→房间 / 构件→楼层 **三类边** + 反向清册汇总 |
| R-8 | 房间几何源 | **#6 `RoomCandidate` 为主**（#2 `ArchFacts.RoomDetailFact` 对账） |
| R-9 | 查询形态 | **确定性 CLI 查询 + 叠 LLM 带引问答**（两者都要） |
| R-10 | 验收样本 | 现有三张电气平面图（低碳中心 / 公交停车楼 / 电气总平面） |
| R-11 | 架构方案 | **方案 1：独立「关系面」并行模块**（加性，不碰 #2/#6/#7 既有冻结契约） |

## 1. 范围

**做**：`ComponentFact` 构件识别（语义标注三类 + 邻近文字标注）、系统归属（YAML 词表）、房间归属（点在 `RoomCandidate.Polygon` 内）、楼层归属（#6 `StoreyRecord`）、视觉补盲（`--vision`：符号类别 + 标注归属 claims）、`relations.json` + 清册报告、确定性 CLI 查询（`relate list/room/system/show`）、`relate ask` 带引问答、审计、验收协议。

**不做**：系统图/回路拓扑读图（R-4 文字/符号规则优先）；配电系统图解析；服务范围拓扑推断（配电箱沿导线"服务哪些房间"）；图例/符号库扩充（属 (a) 缺口）；下游消费动作本身（布灯/负荷/算量）；对图纸的任何写操作（纯读）；跨 DWG 聚合（单 DWG 一个 `relations.json`）。

## 2. 不变量

1. **默认路径确定性**：无 `--vision` 时零 LLM、零网络；同输入同输出（JSON 无时间戳）。
2. **事实可回指**：每条构件/边带稳定 `FactId` + 挂接键（`Handle`/`SheetId`/`RoomCandidate.Id`/`FloorFactId`）+ `Provenance` + `Confidence` + `Evidence`。
3. **不猜不吞**：多系统并列/房间重叠/视觉不过信 → `RelationAmbiguity`；无归属 → `Residuals`（NoSystem/NoRoom/NoFloor）；不静默丢弃、不硬塞。
4. **视觉补盲只过信才入边**；`--vision` 走 `EgressPolicy` 出境闸（`BlockedLocalOnly` 拒；首次须 `--confirm-egress`）。
5. **词表诚实**：默认系统词表是 project-local 种子（非规范条文），YAML 可覆写。
6. **加性不改冻结契约**：不修改 #2（`ArchFacts`）、#6（`StoreyModel`/`RoomCandidate`）、#7（`ClauseRecord`）、#1（`LightingProposal`）既有记录与语义；既有 `VisionReader` claims（文字/符号名）与 vision-scan 行为亦逐字不变。
7. **派生层不写回**：`relate ask` 答案只进 stdout + 审计，不回写 `relations.json`。
8. **脱敏**：JSON/报告无绝对路径、无机名/用户名；密钥仅 env/DPAPI，不落盘。
9. **原件只读**：`relate extract` 纯读，SHA 前后核对，变异即中止。

## 3. 架构与数据流

在既有管线产出之上加一层独立、加性的离线「关系面」：

```
电气平面图 DWG（工作副本）
 ├─ semantic scan（既有，含 --skill 符号库/块指纹/属性种子）→ semantic.json: annotations
 ├─ semantic rooms（既有 #2）→ semantic.json: roomCandidates（Id+Polygon+AreaM2+Confirmed）
 ├─ semantic storeys（既有 #6）→ semantic.json: storeys（幅面→楼层归属）
 ├─ archinfo extract（既有 #2）→ arch-info.json: RoomDetailFact（对账用）
 │
 └─[新增] relate extract <dwg> [--rules <yaml>] [--vision --confirm-egress] [--vision-max-blocks N]
        ├─ 构件识别  ：annotations（Class∈{Lighting,Equipment,Device}）+ 邻近文字标注 → ComponentFact
        ├─ 系统归属  ：rules/relations-default.yaml 词表（codePrefix/nameKeywords/classes）→ SystemEdge
        ├─ 房间归属  ：锚点落 RoomCandidate.Polygon → RoomEdge；ArchFacts.RoomDetailFact 对账（差异→Warnings）
        ├─ 楼层归属  ：SheetId → StoreyRecord/Floors → FloorEdge
        ├─ 视觉补盲  ：认不出的块 → VisionReader 扩 claims（symbol-class/label-attach）→ 交叉校验过信才用
        └─ 产出：<project>/.cadagent/relations/relations.json + relations-report.md + 审计 relate-extract
                 （stale 守卫：SourceHashes 记 semantic.json / arch-info.json / 规则 YAML 的 sha256）

查询（读 relations.json，确定性，先过 stale 守卫）
  cadagent relate list [--system <S>] [--room <roomId>] [--floor <n>] [--class <c>] [--json]
  cadagent relate room <roomId> | relate system <S> | relate show <factId>
  cadagent relate ask "<问题>" [--top-k 16] [--profile <name>] [--confirm-egress]   # LLM 带引问答
```

**CLI 契约**（加性新命令族 `relate`，与既有 `clause`/`archinfo`/`building` 并列）：
- `relate extract <图纸路径> [--project <dir>] [--rules <yaml>] [--vision] [--confirm-egress] [--vision-max-blocks <N>]`
- `relate list [--system <S>] [--room <roomId>] [--floor <n>] [--class <c>] [--json]`
- `relate room <roomId>` / `relate system <S>` / `relate show <factId>`
- `relate ask <问题> [--top-k 16] [--profile <name>] [--confirm-egress]`

## 4. 数据模型与存储

**Core 新契约** `src/CadAgent.Core/Relations/RelationModel.cs`（加性新文件，不改 #2/#6 记录）：

```csharp
// 构件事实：电气平面图上一个可挂接构件（来源=既有 annotations 的类种子 + 文字标注）
public sealed record ComponentFact(
    string FactId,        // comp:<sheetId ?? "-">:<handle>
    string Handle,        // HandlePath（与 SemanticAnnotation.TargetHandle 同口径）
    string? SheetId, SemanticClass Class,
    string? Name, string? Code,          // 显示名 / 编号（如 AL1、PF-1）
    double X, double Y,                  // 锚点世界坐标（Insert/Text 插入点）
    Provenance Provenance, double Confidence, string Evidence);

public sealed record SystemEdge(         // 构件→系统（同构件至多一条）
    string FactId,                       // rel-sys:<sheetId ?? "-">:<handle>
    string ComponentId, string System, string RuleId,
    Provenance Provenance, double Confidence, string Evidence);

public sealed record RoomEdge(           // 构件→房间（点落 RoomCandidate.Polygon）
    string FactId,                       // rel-room:<sheetId ?? "-">:<handle>
    string ComponentId, string RoomId, string? RoomName, bool RoomConfirmed,
    double Confidence, string Evidence);

public sealed record FloorEdge(          // 构件→楼层（by SheetId 的 #6 StoreyRecord）
    string FactId,                       // rel-floor:<sheetId ?? "-">:<handle>（共享多楼层追加 :<floorNumber> 消歧）
    string ComponentId, string SheetId, string? FloorFactId,
    int? FloorNumber, FloorKind? Kind, double Confidence, string Evidence);

public sealed record RelationAmbiguity(  // 歧义/不猜的（视觉不过信、标注挂不上、多系统并列…）
    string Kind, string? Handle, string? SheetId, string Reason, string Evidence);

public sealed record RelationResiduals(  // 不吞：没归属的逐条列出
    IReadOnlyList<string> NoSystem, IReadOnlyList<string> NoRoom, IReadOnlyList<string> NoFloor);

public sealed record RelationFacts(
    int Version,                          // =1
    string DrawingName,                   // 只写文件名（脱敏）
    IReadOnlyDictionary<string,string> SourceHashes,   // semantic / archinfo(或 <absent>) / rules 的 sha256
    IReadOnlyList<ComponentFact> Components,
    IReadOnlyList<SystemEdge> SystemEdges,
    IReadOnlyList<RoomEdge> RoomEdges,
    IReadOnlyList<FloorEdge> FloorEdges,
    IReadOnlyList<RelationAmbiguity> Ambiguities,
    RelationResiduals Residuals,
    IReadOnlyList<string> Warnings);
```

**存储**（沿 arch-info 落点惯例）：`<project>/.cadagent/relations/relations.json`（camelCase + 枚举字符串 + WhenWritingNull，无时间戳，确定性）+ `relations-report.md`（按系统/房间/楼层清册表 + 残差/歧义 + 哈希；脱敏无路径）。"清册汇总"不另落盘——由边查询时聚合（`relate list` 输出）。

**stale 守卫**：`SourceHashes` 记 `semantic.json`、`arch-info.json`（无则 `<absent>`）、生效规则 YAML 的 sha256；`relate` 查询读 relations.json 后若与当前文件不符 → exit 1「关系事实已过期，请重新 relate extract」。

**系统词表** `rules/relations-default.yaml`（可配置，沿 `arch-default.yaml` 风格；内置默认标 project-local 种子非规范条文）：

```yaml
version: 1
componentClasses: [Lighting, Equipment, Device]   # 构件种子类（默认三类，可覆写）
systems:
  - { code: lighting, label: 照明, classes: [Lighting], nameKeywords: [照明, 灯具], codePrefix: ["AL", "ZM"] }
  - { code: power,    label: 动力, nameKeywords: [动力, 风机, 水泵], codePrefix: ["AP", "DL"] }
  - { code: fire,     label: 消防, nameKeywords: [消防, 应急, 火灾], codePrefix: ["XF", "ALE"] }
  - { code: weak,     label: 弱电, nameKeywords: [弱电, 通信, 网络, 监控], codePrefix: ["RD"] }
```

**匹配口径**：`codePrefix` 前缀 / `nameKeywords` 包含 / `classes` 符号类，三选一命中；**多条不同系统同时命中 → 不猜，进 `RelationAmbiguity(kind=system-ambiguous)` 不建边**；同一系统多条取首条 `RuleId`。

## 5. 组件与提取规则

### 5.1 构件种子（`ComponentFact`）

- 读 `<agentDir>/semantic.json` 的 `Annotations`：`Class ∈ {Lighting, Equipment, Device}`（默认三类，YAML `componentClasses` 可配）逐条建 `ComponentFact`；`Handle`/`SheetId`/`Class`/`Provenance`/`Confidence`/`Evidence` 透传，`FactId=comp:<sheetId ?? "-">:<handle>`。
- 锚点坐标 `X,Y`：只读 `DrawingSession` + `BlockWalker` 按 handle 查 `WorldX/WorldY`（Insert/Text 插入点）；缺坐标不算丢——入 `NoRoom` 残差 + warning。
- `Name`/`Code`：从同幅面邻近文字标注取（`Code` 按 `^[A-Z]{1,4}[-]?[0-9]+[A-Za-z]?$` 类编号形态识别，`Name` 取最近标注）；取不到 → null，不猜。
- 未被标成三类的（未知块、块指纹未匹配/歧义块）不进 `Components`，作歧义/视觉补盲候选。

### 5.2 系统归属（`SystemEdge`）

- 匹配优先级：① `Code` 前缀 match `codePrefix` → ② `Name`/块名/符号名 含 `nameKeywords` → ③ `Class` ∈ `classes`。
- 唯一系统命中 → 建边（`RuleId` 记词表规则；置信按口径分档：codePrefix 0.95 / nameKeywords 0.85 / classes 0.70，YAML 可覆写）。
- 多个**不同**系统并列命中 → 不猜：`RelationAmbiguity(kind=system-ambiguous)`，不建边，入 `NoSystem`。无命中 → `NoSystem`。

### 5.3 房间归属（`RoomEdge`）

- 用 `semantic.json` 的 `RoomCandidates`（#6）多边形做点在多边形内判定（含边界）；唯一候选 → 建边（`RoomId`/`RoomName`/`RoomConfirmed` 来自候选，置信 1.0 几何确定，Evidence 记「point-in-polygon（confirmed=…）」）。
- 命中多个候选（重叠房间）→ `RelationAmbiguity(kind=room-overlap)` 不建边；无命中 → `NoRoom`。
- 对账：若 `<agentDir>/archinfo/arch-info.json` 存在，与 `RoomDetailFact`（名称/面积）比对，不一致写 `Warnings` 不调和；不存在则跳过并 warning 披露。

### 5.4 楼层归属（`FloorEdge`）

- `SheetId` → `overlay.Storeys` 的 `StoreyRecord`：单一楼层 → 一条边（`FloorNumber`、`Kind`、`FloorFactId=floor:<n>`、置信沿 StoreyRecord.Confidence/Confirmed）；共享图纸（多楼层）→ 每层各一条边（FactId 追加 `:<floorNumber>` 消歧）。
- 无 StoreyRecord/`Floors` 空 → `NoFloor` + warning（指引先 `semantic storeys`）。

### 5.5 视觉补盲（(b)，仅 `--vision`）

- 触发对象：`semantic scan` 的认不出清单（`BlockMatchResult.Ambiguous`/`Suggestions` 的块名 + SampleHandles，按块名去重，每块取 1 代表实例；默认上限 `--vision-max-blocks 20`）。
- **加性扩展 VisionReader**：既有 `VisionReader.Prompt`/`VisionClaim(Text,Region,Confidence)`/vision-scan 行为逐字不变；新增并行的图形读图入口与 prompt（如 `GraphicPrompt` + `VisionGraphicClaim(Kind,Text,Region,Confidence)`），claim schema：`{claims:[{kind:"symbol-class"|"label-attach", text, region, confidence}]}`（改 prompt+示例+禁止编造）。
- **过信才用**：`symbol-class` 的 text 须∈合法 `SemanticClass` 受控词且 confidence≥0.8 且与几何佐证吻合（实例数/位置对得上）→ 建 `ComponentFact`（Provenance=`LlmInference`，置信 0.9）并照常走 5.2–5.4；`label-attach` 须在板上文字实体 GT 中归一命中 → 才挂 Name/Code。不过信 → `RelationAmbiguity(kind=vision-rejected)`。
- 出境闸：`--vision` 才触网（`EgressPolicy` + `--confirm-egress`，沿 `vision-scan`/`clause ask` 先例）；默认路径零 LLM/零网络。

### 5.6 缺失数据指引

缺 `semantic.json` → exit 1 指引先 `semantic scan [--skill]`；无 `RoomCandidates` → exit 1 指引 `semantic rooms`；无 `Storeys` → exit 1 指引 `semantic storeys`；`arch-info.json` 缺 → 对账跳过 + warning。`relate extract` 纯读：原件 SHA 前后核对，不写图纸。

## 6. 查询与带引问答

### 6.1 确定性查询（零 LLM）

- `relate list [--system <S>] [--room <roomId>] [--floor <n>] [--class <c>] [--json]`：从三类边聚合清册行（构件 FactId/Handle/Class/Name/Code/System/RoomId/RoomName/FloorNumber/Kind）；`--json` 输出结构化（camelCase）；文本模式每行一条。
- `relate room <roomId>` / `relate system <S>`：单维清册（行 + 计数）；`relate show <factId>`：单条构件 + 其三类边 + 证据/置信。
- 无命中 → exit 2（沿 `clause search` 先例）；stale/损坏 → exit 1。
- 查询输出确定性（排序：system→room→handle Ordinal）。

### 6.2 `relate ask <问题>`（LLM 带引问答，沿 `clause ask` 先例）

- **召回**：对 `relations.json` 的关系记录（构件/边的文本：名称、编号、系统、房间名、楼层）做确定性打分取 top-K（默认 16，`--top-k`）：沿用 `ClauseSearch` 同款确定性 BM25 口径（分词＝字母数字词+CJK 二元组），文档＝每个事实的拼接文本；召回 FactId 集 = 允许引用集。召回为空 → exit 1 拒。
- **生成**：编号事实表 prompt → 既有聊天 `OpenAiClient`（`llm-profiles.json` 活动/`--profile` + `EgressPolicy` + `--confirm-egress`；`--vision` 同类闸）。
- **引用校验 fail-closed**：答案须含 ≥1 个 `[fact:FactId]` 且全部 ∈ 召回集；LLM 失败有界重试 2 次后拒答；零引用/集外引用 → exit 3 拒答。
- **派生层**：答案只进 stdout（标「派生回答，不作原始事实」）+ 审计 `relate-ask`（questionHash/召回 FactId 集/引用 FactId 集/model/refused/reason）；**不回写 `relations.json`**；exit 1=配置/召回/LLM 失败，3=引用链拒答。

## 7. 错误处理与降级

| 情形 | 行为 |
|---|---|
| 缺 `semantic.json` | exit 1，指引先 `semantic scan [--skill <包>]` |
| 无 `RoomCandidates` / 无 `Storeys` | exit 1 响亮拒绝 + 指引（`semantic rooms` / `semantic storeys`）——避免「全图无房间/无楼层」假空 |
| `arch-info.json` 缺 | 不拦：跳过对账，写 `Warnings` 披露 |
| `relations.json` 损坏 / 源哈希不符（stale） | exit 1 干净文案（「关系事实已过期，请重新 relate extract」），不裸栈 |
| `--vision` 出境闸：`BlockedLocalOnly` / 未给 `--confirm-egress` | exit 1 拒（一个请求不发）；默认无 `--vision` 零网络 |
| `--vision` 单块读图失败/JSON 解析失败 | 该块记 `RelationAmbiguity(kind=vision-rejected, reason=…)` + warning，不中断整批、不编造 |
| 视觉 claim 不过信（类别非法/置信低/无 GT 佐证） | 同上进 Ambiguity，不建边 |
| 多系统并列命中 / 房间重叠 | `RelationAmbiguity`，不建边，入残差 |
| 未归属（NoSystem/NoRoom/NoFloor） | 不拦：逐条进 `Residuals` 披露；warning 指引 |
| 原件被改（SHA 前后不符） | 中止 exit 1（沿 #2 不变量 1） |
| `relate list/room/system/show` 无命中 | exit 2（沿 `clause search` 先例）；stale/损坏 exit 1 |
| `relate ask` 失败路径 | 无聊天 profile/key、召回为空、出境未确认 → exit 1；LLM 失败有界重试（2 次）→ 拒；零引用/集外引用 → fail-closed 拒答 exit 3（沿 `clause ask`）；答案只进 stdout + 审计，不回写 `relations.json` |

**审计**：`relate-extract`（计数：components/三类边/ambiguities/residuals/sourceHashes 摘要）、`relate-ask`（questionHash/召回 FactId 集/引用 FactId 集/model/refused）；先落盘后审计。**脱敏**：JSON/报告无绝对路径、无机名/用户名；key 仅 env/DPAPI。

## 8. 测试与验收

### 8.1 合成夹具单测（必绿、零网络、零 LLM）

- `RelationExtractor`：构件种子（三类过滤、缺坐标→NoRoom+warning）；系统归属优先级（codePrefix > nameKeywords > classes）、**多系统并列→Ambiguity 不建边**、同系统多规则取首条 `RuleId`、无命中→NoSystem；房间归属（点在多边形内/边界、重叠→Ambiguity、无命中→NoRoom）；楼层归属（单层一条边、共享图纸每层一条边+FactId 消歧、无 StoreyRecord→NoFloor）；`arch-info` 对账差异→Warnings 不拦；残差三清单齐全。
- 规则加载：默认词表 + 项目覆写 + 非法 YAML 拒绝（沿既有规则加载异常口径）。
- 视觉补盲（fake `ILlmClient`）：新 claims schema 解析（`symbol-class`/`label-attach`）；过信（合法类+置信≥0.8+几何佐证）→ 建 `ComponentFact`（LlmInference 0.9）并走归属；不过信/解析失败→`vision-rejected`；`label-attach` 须 GT 文本归一命中才挂 Name/Code。
- stale 守卫：源哈希变化 → exit 1 提示重新 extract；`relations.json` 损坏 → exit 1 干净文案。
- CLI：`relate extract` 落盘后审计（`relate-extract`）；`relate list/room/system/show`（无命中 exit 2）；`relate ask`（fake LLM：带引过 / 零引拒 / 集外拒 / 不回写 `relations.json`，沿 `clause ask` 测试矩阵）。
- 报告渲染快照（按系统/房间/楼层清册表 + 残差/歧义 + 哈希；脱敏无路径）。

### 8.2 真数据验收（协议 `docs/verification/relations-protocol.md`）

- 三张电气平面图样本（低碳中心 / 公交停车楼 / 电气总平面）跑：前置 `semantic scan --skill examples/skills/electrical` + `semantic rooms` + `semantic storeys` + `archinfo extract`（对账用）→ `relate extract`。
- 如实入表：三样本 `components` / `systemEdges` / `roomEdges` / `floorEdges` / `ambiguities`（分类计数）/ `residuals`（三类计数）+ 系统词表命中分布（哪些系统有命中、哪些空）；**差异如实不调和**。
- 人工抽样核对：每样本抽 N 条边（构件→系统/房间/楼层）对照图面人工核定；结果入协议表（待用户填列）。
- `relate ask` 抽检 5~10 问（如「照明系统有哪些设备」「配电箱在哪些房间」「本层光系统有哪些构件」等清册问题）——记带引率与拒答数，两列人工核定。
- (b) 视觉补盲真机（可选，需用户给 `--confirm-egress`）：记瓦片数/过信数/歧义数/成本；不可用则如实写「未执行：原因」。
- 成本/耗时实测回填；门禁 `dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad"` 不劣化（真网络不进 CI：单测 mock + 本地验收跑批）。

### 8.3 门禁

`dotnet test !~Zwcad` 不劣化；改动文件零 warning；真实网络调用不进 CI。
