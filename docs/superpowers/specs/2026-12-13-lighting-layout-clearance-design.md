# 半自动布灯+净距（切片 #1）设计

状态：已确认（§1 架构 / §2 组件与错误处理 / §3 测试与验收，2026-12-13 用户逐节拍板）。
范围：CAD 施工图智能体终端——规则驱动的房间布灯提案、净距校核、确定性微调、人工确认后写图。
上游依赖：#2（墙几何/障碍物 ObstacleItem、RoomReconstructor、审计纪律）已合并 main ea0ce42；#6（楼层归属+房间清单 RoomCandidate/StoreyRecord）已合并 c7f1d2b。本切片不动二者冻结契约。

## 0. 背景与目标

2026-12-10 布灯演示暴露缺口：`layout-lighting` 只是参数化网格，房间矩形/间距/灯具块全靠人手填，对障碍物与净距无意识。#1 的目标：以已确认房间（#6 RoomCandidate）+ 障碍物（#2 ObstacleCollector）为输入，规则驱动生成布灯提案，净距校核+确定性微调，人工确认后写图。总纲不变：过程可审计、确定性引擎执行、人工确认关键节点。

## 1. 已锁定决策

| 编号 | 决策 | 来源 |
|---|---|---|
| D1-1 | 自动化边界＝规则驱动+写图前人工确认：引擎自动选排布规则→算点位→净距校核→确定性微调；每房间出提案（点位集+规则引用+微调审计）；人工闸口在「方案确认后才写图」 | 用户 2026-12-13 拍板 |
| D1-2 | 排布算法＝网格+自动行列：规则给间距/覆盖约束，引擎自动求行×列，在内接矩形（InscribeRect）上网格化；非矩形房间用内接矩形保守区域+障碍物净距；L 形分区等异形排布留后续 | 用户拍板 |
| D1-3 | 净距规则库＝ClearanceRuleLoader + 诚实标注种子规则：加载器对齐既有 Rule schema（Source/Force/Scope/Verification 全保留）；内置少量几何净距种子规则，如实标 source=project-local（切片#1 默认值，非规范条文）、Verification=pending-original；真实条文由用户后续 YAML 补入 | 用户拍板 |
| D1-4 | 确认粒度=房间级（复用 confirm-room 的确认/驳回/幂等模式），支持 --room 批量；写图=复用现有 Insert(block)（块须已存在，缺块如实报错不造块） | 用户拍板 |
| D1-5 | 净距冲突处置＝自动微调点位，且必须确定性：步长 100mm、方向序 +X→−X→+Y→−Y、半径上限 spacing/2、取首个合规解、逐点入审计 | 用户早前拍板（2026-12-12 前后），本切片沿用 |
| D1-6 | 规则效力分级对齐 Rule.Force 三分：Mandatory→拦截（不可确认带 Mandatory 冲突的提案）、Recommended→建议不自动执行、Informational→仅展示；每条规则必带 Source 引用，解读与原文分离 | 用户硬要求（2026-11-20），本切片沿用 |

## 2. 不变量

1. **确定性**：同输入同输出；流水线无 LLM、无时钟、无随机（临时文件名 GUID 除外）。
2. **不猜**：缺排布规则、缺几何、缺块定义、解析不出→不提案或不写+如实披露原因，不造参数、不默认放行。
3. **微调算法不可漂移**：方向序、步长、半径上限、首个合规解四要素由测试钉死；穷尽无解→保留原位+Violation 如实标记，不得扩大半径、不得静默挪出规则。
4. **写图前人工确认是唯一写入口**：未确认/已驳回/Stale 提案不写图；write 只消费 Confirmed 提案。
5. **先落盘后审计**（#2 纪律）：proposal/写图产物落盘成功后才记审计；失败不记成功账。
6. **规则诚实性**：种子规则不得冒充规范条文；source/Verification 如实标注；用户 YAML 条文原样保留 Standard/Clause/Excerpt。
7. **加性契约**：不改 RoomCandidate/ObstacleItem/Rule/RuleLoader 既有语义；新类型独立成文件。
8. **冲突不掩盖**：微调后仍冲突的点保留在提案中带 Violation，由人裁定；不硬塞、不删除。

## 3. 数据模型

```csharp
// src/CadAgent.Core/Rules/ClearanceRule.cs（包在既有 Rule 外的校验视图）
public sealed record ClearanceRule(Rule Base, double MinMm, IReadOnlySet<SemanticClass> Targets);

// src/CadAgent.Core/Lighting/LightingModel.cs
public sealed record GridSpec(int Rows, int Cols, double Spacing, double StartX, double StartY);
public sealed record LuminairePoint(double X, double Y, string Block, string Layer,
    bool Nudged, bool SizeKnown);
public sealed record NudgeAudit(double FromX, double FromY, double ToX, double ToY,
    int StepIndex, string Direction, string Reason);
public sealed record ClearanceViolation(string RuleId, double X1, double Y1, double X2, double Y2,
    double Actual, double Required, SemanticClass TargetKind);
public enum ProposalStatus { Proposed, Confirmed, Rejected, Stale, Written }
public sealed record LightingProposal(string RoomId, string SheetId, GridSpec Grid,
    IReadOnlyList<LuminairePoint> Points, string RuleRef,
    IReadOnlyList<ClearanceViolation> Violations, IReadOnlyList<NudgeAudit> Nudges,
    ProposalStatus Status, string SourceHash);
```

排布规则 YAML（`rules/lighting-grid.yaml`，走既有 RuleLoader 口径）：`Check.Type=="lighting-grid"`，Params：`spacingMm`（必填>0）、`block`（必填，灯具块名）、`layer`（可选，默认 0）、`edgeOffsetMm`（可选，默认 spacing/2）、`maxSpacingMm`（可选上限：实际间距超限仅披露、不改点位）、`scopeRooms`（可选房间名列表，缺省=全部房间）。scope 匹配口径固定为：#1 仅 `Params.scopeRooms` 参与房间匹配（不做其他猜测式匹配）；RuleScope 的 Discipline/DrawingType 字段预留未启用（需绑定幅面时再启用）。

净距种子规则（`rules/clearance-seed.yaml`）：`Check.Type=="clearance"`，Params：`minMm`（必填>0）、`targets`（SemanticClass 列表，必填非空）。每条 source.Standard 固定写 `project-local`、Clause 写 `slice-1-default`、Excerpt 写明「切片#1 默认几何净距，非规范条文」、Verification=`pending-original`。种子内容三条定稿（均为 100mm 整数倍便于微调网格对齐，**待用户/院标确认后替换**）：灯具↔障碍物 minMm=300、灯具↔墙（Wall）minMm=300、灯具↔邻灯 minMm=600。

## 4. 组件与接口

| 组件 | 文件 | 职责/接口 |
|---|---|---|
| ClearanceRuleLoader | src/CadAgent.Core/Rules/ClearanceRuleLoader.cs | `Load(path) → IReadOnlyList<ClearanceRule>`；复用 RuleLoader 的 YAML/InvalidRuleException 口径，只额外校验 Check.Type=="clearance" 参数（MinMm>0、Targets 非空⊆SemanticClass） |
| LightingPlanner | src/CadAgent.Data/Semantic/LightingPlanner.cs | `Plan(RoomCandidate, IReadOnlyList<ObstacleItem>, GridRule, IReadOnlyList<ClearanceRule>) → LightingProposal`；行列公式与现 layout-lighting 逐字一致：px 从 (rectX+edgeOffsetMm) 起步、步长 spacing、不越界计 cols，py 同理计 rows（edgeOffsetMm 缺省=spacing/2）；maxSpacingMm 仅作校核（实际间距超限→披露，不改点位） |
| ClearanceChecker | src/CadAgent.Data/Semantic/ClearanceChecker.cs | 点↔障碍/墙/邻灯距离（ObstacleItem.Bbox/Outline 如实取，几何不可用→该对跳过并披露）；同点多规则命中取最严（Required 最大；Mandatory 冲突使提案不可确认） |
| NudgeSolver | src/CadAgent.Data/Semantic/NudgeSolver.cs | D1-5 确定性算法逐点解算 →（微调后点, NudgeAudit?）；候选枚举序固定为**步长主序、方向次序**：(100mm,+X)→(100,−X)→(100,+Y)→(100,−Y)→(200,+X)→…→(radiusCap,+Y)→(radiusCap,−Y)，radiusCap=spacing/2（向下取 100mm 整数倍），取首个全体合规解；穷尽→原位+未解标记 |
| 提案存储 | src/CadAgent.Core/Lighting/LightingProposalStore.cs | proposal.json 原子写（tmp+Move，GUID 后缀防并发互踩）；损坏→视为未录入；SourceHash（房间+障碍源）变化→Stale |
| CLI | src/CadAgent.Cli/CommandRouter.Lighting.cs | propose/proposals/confirm/write；save-before-audit；审计 kind：lighting-proposed/lighting-confirmed/lighting-rejected/lighting-stale/lighting-written |
| 规则文件 | rules/lighting-grid.yaml、rules/clearance-seed.yaml | 随仓库；注释注明默认值非规范条文 |

**流水线**（全确定性）：输入（已确认 RoomCandidate+幅面 ObstacleItem 集+GridRule+ClearanceRule 集）→ Planner 求行×列并网格布点 → Checker 逐点校核 → NudgeSolver 对冲突点微调并复检 → Proposal 落盘+审计 → 人工 confirm/reject → write 仅对 Confirmed 执行 Insert(block)。

**灯具占位口径**：优先取块定义 bbox（块存在时）；块不存在→GridRule 参数 fallback；两路取不到→LuminairePoint.SizeKnown=false，净距校核对灯具自身尺寸相关规则跳过并逐点披露。

## 5. CLI 语义与退出码

- `lighting propose --project <dir> [--rules <dir>] [--room <id>] [--half-size <mm>]`：实现口径**无 `--drawing`**——读 overlay（`semantic.json`）对**整项目**全部候选房间出提案（不做 Confirmed/Rejected 预过滤，缺输入由 LightingPlanner 逐房披露 `skip\t<id>\t<reason>`，未确认/已驳回/Assumed/旋转无内接矩形/无匹配或并列排布规则）；`--room <id>` 为**合并语义**——仅该房间出新提案，与既有 `lighting-proposals.json` 合并（同 RoomId 覆盖、其余保留；既有文件损坏按未录入合并并记 `intake-rejected`+stderr 披露）；退出码 0（有新提案）/2（无任何新提案，**不落盘不清空既有**，stdout 披露「无新提案，保留既有提案文件」）/1（失败：房间 Id 不存在、规则非法、落盘失败）；先落盘后审计（`lighting-proposed`，失败不记账）。
- `lighting proposals [--json]`：列出提案（状态/点数/微调数/未解冲突数）。
- `lighting confirm --room <id> [--reject] [--project]`：房间级确认/驳回，幂等（重复同结果不重复记账）；带 Mandatory 未解冲突→拒绝确认（exit 1+说明，D1-6）；已驳回提案不可复活（非 `--reject` 的 confirm→exit 1，须重新 propose；对齐 #2 confirm-room 第二闸先例）。
- `lighting write --drawing <abs> --project`：仅写 Confirmed 提案；缺块→exit 1 如实报错不造块；写图产物落盘后记 lighting-written。
- Stale：房间/障碍源哈希与提案 SourceHash 不符→提案标 Stale+记 lighting-stale，须重新 propose；write 拒绝 Stale。
- 退出码沿用 0/1/2（2=无提案/无已确认提案）。

## 6. 错误处理与降级

| 情形 | 行为 |
|---|---|
| 房间未确认/已驳回/内接矩形退化 | 跳过该房间+披露原因，不硬造 |
| 排布规则无匹配 | 不提案（缺规则是缺输入）；披露缺哪类 scope |
| 多条规则匹配并列 | 取 scope 最窄；仍并列→不提案+披露 |
| 灯具块不存在 | propose 照常（点位不依赖块）；write exit 1 |
| 几何不可用（SizeKnown=false） | 该校核对跳过+逐点披露 |
| 微调穷尽无解 | 原位+Violation 保留，不扩大半径 |
| proposal.json 损坏 | 视为未录入+审计披露，不崩不猜 |
| 审计 | 先落盘后记账；失败不记成功账 |

## 7. 测试与验收

单元测试（TDD 先红后绿）：
- ClearanceRuleLoaderTests：合法往返（Source/Force/Scope/Verification 保留）、非法参数拒绝（MinMm≤0、未知 targets、Type 不符）、种子 YAML 可加载。
- LightingPlannerTests：行×列边界（整除/余数缩进/单点/spacing>房间）、起点步长与 layout-lighting 一致、无匹配不提案、并列 scope 不提案。
- ClearanceCheckerTests：距离真值、几何不可用跳过+披露、多规则取最严、Mandatory 冲突标记不可确认。
- NudgeSolverTests（判别力重点）：方向序、100mm 整数倍步长、半径上限 spacing/2、首个合规解、穷尽原位+Violation、同输入两次逐字节同输出。
- LightingProposalStoreTests：原子写、损坏视为未录入、SourceHash Stale 判定。
- LightingCliTests：propose→proposals→confirm（含驳回/幂等/Mandatory 拒确认/Stale）→write 全链路；缺块 write exit 1；save-before-audit 次序判别。

验收：
- 全量门禁两轮（10+ 项目 0 失败）。
- 真机协议 `docs/verification/lighting-protocol.md`：真实语料已确认房间跑 propose→confirm→write，逐图记录提案点数/微调数/未解冲突数、审计链、未提案房间清单；报告不含绝对路径/机名/用户名。
- 变异心算自查：打乱方向序/改 200mm 步长/放宽半径上限→对应测试必红。

## 8. 非目标（留后续切片）

- L 形/异形房间自动分区排布（依赖 #6 多边形质量，置信上限 0.75）。
- 灯具自动选型（房间类型→灯具库）。
- View 交互式布灯（点选/拖拽）。
- 照度/功率密度计算（需光源参数库，不在本切片）。
- 真实国标净距条文录入（由用户/院标 YAML 补入，本切片只交加载器与诚实种子）。

## 9. 初始残余边界（实施后如实回填验证结果）

- InscribeRect 保守区域对 L 形房间覆盖率低：提案点数偏少属诚实行为，不假装覆盖全房间。
- 灯具占位 bbox 依赖块定义质量；SizeKnown=false 时净距校核有盲区（已披露）。
- 种子规则数值为工程默认值，非规范条文，须经用户/院标确认后替换。

## 10. 实施回填（2026-12-13 实测）

**提交链**（feat/lighting-clearance，base 803703b）：T1 `07339b7`；T2 `078f9db`+`d2efc3a`；T3 `a23b8ee`；T4 `f552d9b`；T5 `e24e2f4`+`a51097f`；T6 `9f02fc0`；T7 `03b5a45`+`a87175a`；T8 `25e2148`+`0d9f362`；T9 `f8089fa`+`929d381`+`75aa991`；T10 协议 `f1399ca` + 本回填提交。

**门禁（两轮，2026-12-13 实跑）**：
- 第一轮（全量含 Zwcad）：10 个测试项目 3157 通过 / 0 失败 / 39 跳过——Llm 33、TArchBridge 76、Report 31、PerfBaseline 90、Core 345、Acceptance 194、Data 1041(跳 6)、Adapters.Acad 167(跳 16)、View 728(跳 3)、Cli 452(跳 14)；Adapters.Zwcad 9 例（2 通过 / 7 失败）为**环境性**（live 真机会话，本机无 ZWCAD 交互会话），按 #6 §14.2 口径不计回归。
- 第二轮（确定性复核，排除 Zwcad live 套件）：3148 / 0 失败 / 39 跳过；过滤器连带排除 Core 1 例 + Cli 8 例名字含 Zwcad 的非 live 单测，已用无过滤单跑补齐（Core 345/0/0、Cli 452/0/14）→ 两轮非环境项目逐项一致。
- 变异自查 6/6 必红：方向序打乱(2 例)、步长 200(4 例)、半径上限放宽(1 例)、删 Mandatory 拦截(1 例)、并列取第一条(2 例)、审计先于落盘(1 例)；全部已还原、工作树净。

**实现现状（相对本 spec 的偏差，均已裁定）**：
1. `ClearanceRule`＝既有 record（RoomModel.cs，#2 预留）加性尾参 Id/Excerpt/Verification/Severity/Scope，未新建 §3 的 Rule 包装类型；语义由 Class/Kind/MinDistanceMm/Standard/Clause/Force+尾参承接。
2. 种子规则拆 `rules/clearance/` 三文件（RuleLoader 单文档约束）并以 EmbeddedResource 内置（`LoadBuiltin()`）；obstacle 种子 suggestion 已改中性措辞。
3. 灯具占位＝显式 `--half-size <mm>`（缺省 0 → 全点 SizeKnown=false、RuleRef 披露「净距按灯具中心计算」）；块定义 bbox 自动提取**未实现**（§4 该条降级为显式输入口径）。
4. 写图复用既有 `run` 引擎（RunPlan：闸口/快照/审计/回滚全链路），`insert-block` 加可选 `layer` 参数（缺省行为不变）。
5. 仓库级 `rules/lighting-grid.yaml` **未建**——排布规则为项目级输入（`agentDir/rules`，block 名项目特定），缺规则=缺输入不提案；§3 该文件条目属偏差。
6. propose 未传 `--room` 时未确认/已驳回房间由 LightingPlanner 逐房披露跳过原因（brief 预过滤与其自身测试矛盾，已裁）。
7. `lighting propose` **无 `--drawing`**，读 overlay 对整项目出提案（非按幅面裁剪）；RuleScope 的 Discipline/DrawingType 两字段 **#1 不参与房间匹配**——仅 `params.scopeRooms` 参与（Ruling R24）。理由：房间/障碍皆 overlay 常驻（不随幅面裁剪）、多幅面=同一 DWG layout（无按幅面分规则的真实需求）、YAGNI 不加无用旗标；待需要绑定幅面时再启用 RuleScope 两字段。

**残余边界（§9 之外新增）**：
- 双 `SqliteAuditStore` 实例同写 audit.db（LightingWrite 与 RunPlan 各自 open）：WAL 下实测绿，低危；后续改为传实例复用。
- `confirm` 对规则目录损坏 YAML 走顶层兜底 exit 1（配置错误不留审计，与既有惯例一致）。
- 计划文件写入未局部 catch（顶层兜底，状态安全）。
- 真机协议未执行（`docs/verification/lighting-protocol.md` §2 逐图记录表为空属诚实状态）；种子数值 300/300/600mm 仍为工程默认值待院标确认。

**未执行项**：L 形/异形分区排布、灯具自动选型、照度计算、View 交互布灯（§8 非目标，维持留后续）。
