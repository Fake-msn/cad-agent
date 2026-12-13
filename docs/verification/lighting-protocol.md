# 布灯提案真机验收协议（切片 #1）

本协议供持有真实图纸标本的验证者按步复核切片#1（规则驱动房间布灯提案、净距校核、
确定性微调、人工确认后写图，`lighting propose|proposals|confirm|write` 全链路）。
合成夹具为 CI 主闸口（仓库不携带用户图纸）；本协议是真机留证步骤。
**当前状态：本切片尚未执行真机协议——§2 逐图记录表为空属诚实状态，不假装已验收。**

命令示例中的路径一律用占位符：`<dwg>`=图纸绝对路径、`<project>`=独立验收目录
（`.cadagent/` 落其下）、`<room-id>`=房间候选 Id、`<dir>`=规则目录。请勿把本机绝对路径/
机名/用户名写回本文件或验收报告。

## 0. 前置

- 已完成 `semantic scan`（含深读，产出 RoomCandidates/Obstacles）且目标房间已
  `semantic confirm-room --id <room-id>`（`confirmed=true`；未确认/已驳回房间不提案，
  见 §4）。
- 项目目录 `<project>/.cadagent/rules/` 至少一份 `lighting-grid` 规则（示例见下）。
  **排布（grid）规则是项目级输入**：仓库不携带 `rules/lighting-grid.yaml`（block 名项目
  特定），缺规则=缺输入，引擎不猜间距。净距规则用内置种子（`rules/clearance/` 三文件
  wall/obstacle/luminaire，以 EmbeddedResource 内置，`standard: project-local`、
  `verification: pending-original`）或同目录额外 clearance 规则（`--rules <dir>` 可覆盖
  规则目录，propose/confirm 同口径）。
- 规则文件为**单文件单规则**（RuleLoader 单文档约束）；非法规则 → `规则加载失败: …`
  exit 1，不带病继续。
- 图纸为 `.dxf`（写图经 DxfWriter 原子落盘）；灯具块已在图中定义（块名与规则
  `params.block` 一致）——块不存在时 propose 照常（点位不依赖块），write 拒绝不造块。
- 写图前确认 `run` 闸口可通过（非 Red/Yellow）：`lighting write` 复用 run 引擎
  （闸口/快照/审计/回滚全链路），Red/Yellow 一律 `run-rejected` 拒执行；也可先用
  `cadagent run <plan.json> --drawing <dwg> --project <project>` 对同一引擎验闸口。
- `--drawing` 一律绝对路径；`--project` 指向独立验收目录，避免污染既有 `.cadagent/`
  （审计库、`semantic.json`、`lighting-proposals.json` 全在其下）。
- `.NET 8 SDK`（构建/CLI）；本链路零 COM（写图走 DxfWriter，不经 AutoCAD）。

### 规则文件示例（`<project>/.cadagent/rules/grid.yaml`）

```yaml
id: grid-default
source:
  standard: project-local
  clause: slice-1-default
  excerpt: 项目默认网格，非规范条文
  verification: pending-original
force: recommended
severity: low
check:
  type: lighting-grid
  params: { spacingMm: 3000, block: LAMP, layer: LIGHT }
```

要点：`check.type` 必须是 `lighting-grid`；`spacingMm`>0、`block` 必填、`layer` 缺省 `0`、
`edgeOffsetMm` 缺省 spacing/2、`maxSpacingMm` 可选（仅校核披露，不改点位）、
`scopeRooms` 可选（房间名列表，缺省=全部房间）。scope 匹配固定口径：#1 仅
`params.scopeRooms` 参与房间匹配，不做其他猜测式匹配；RuleScope 的 Discipline/
DrawingType 字段预留未启用（需绑定幅面时再启用）；
多条匹配并列（同窄度）→ 不提案+披露。

## 1. 命令清单（全链路，按序执行）

1. `cadagent semantic scan --drawing <dwg> --project <project>`
   —— 扫描落 overlay（含深读产出 RoomCandidates/Obstacles）。
2. `cadagent semantic rooms --drawing <dwg> --project <project> --json`
   —— 只读列表；核对目标房间 `confirmed=true`（`--drawing` 可选，给了顺带披露 stale）。
   未确认则补：`cadagent semantic confirm-room --drawing <dwg> --id <room-id>
   --project <project>`（驳回：`--reject --note "..."`）。
3. `cadagent lighting propose --project <project> [--room <room-id>] [--half-size <mm>]
   [--rules <dir>]`
   —— 无 `--drawing`（读 overlay）。未传 `--room` 时对全部候选逐房间处理，不提案的
   房间逐行披露 `skip\t<id>\t<reason>`（未确认/已驳回/Assumed/旋转无内接矩形/无匹配或
   并列排布规则）。stdout JSON `{proposed, skipped, rooms[]}`。退出码：0 有提案 / 2 无
   任何提案 / 1 失败（规则非法、房间 Id 不存在、落盘失败）。先落盘后审计
   （`lighting-proposed`，失败不记账）。
4. `cadagent lighting proposals --project <project> --json`
   —— 只读列表：`status/points/nudges/violations/ruleRef/sourceHash/confirmedBy/
   unmeasurableObstacles`。提案文件损坏 → `intake-rejected` + exit 1（视为未录入）。
5. `cadagent lighting confirm --project <project> --room <room-id>`
   —— 驳回：`--reject --reason "..."`。幂等（同结果重复执行 exit 0 不重复记账）。
   提案已 Rejected 时非 `--reject` 的 confirm → exit 1（否决不可复活，须重新
   `lighting propose`，状态不变不记账）。源哈希变化 → 标 Stale + `lighting-stale` + exit 1，
   须重新 propose；overlay 房间已非
   Confirmed/已 Rejected → 拒绝（exit 1，状态不变）；带 **force=mandatory** 规则的未解
   冲突 → 拒确认（stderr 列规则 Id+实际/要求，exit 1）。成功路径先落盘后审计
   （`lighting-confirmed` / `lighting-rejected`）。无任何提案 → exit 2。
6. `cadagent lighting write --drawing <dwg> --project <project>`
   —— 仅消费 Confirmed 提案（无 Confirmed → exit 2）；Stale → 标 Stale+审计+exit 1
   不写图；块预检：块不存在 → stderr 含块名 + exit 1（不造块、提案保持 Confirmed、
   不记账）。通过后生成计划（每点一条 `insert-block`）→ 复用 run 引擎
   （闸口/快照/审计/回滚）→ 返回 0 才转 `Written` + `lighting-written`；引擎非 0 原样
   返回、状态不变、不记成功账（写图失败提案状态不变）。
7. 读回：`cadagent semantic scan --drawing <dwg> --project <project>` 后核对灯具块
   实例增量与 `lighting-written` 审计的 `points` 数一致（或 `view` 打开图目视核对）；
   `lighting proposals --json` 中对应房间 `status` 应为 `Written`。

**退出码**：0 成功 / 1 失败与用法错误 / 2 无提案（或无已确认提案）。
**审计 kind（加性）**：`lighting-proposed`、`lighting-confirmed`、`lighting-rejected`、
`lighting-stale`、`lighting-written`（+ 复用 `intake-rejected`、`run-rejected`、
`room-confirmed`）。`audit verify` 链须绿。

## 2. 逐图记录模板（每张图一行，验收时逐图填写）

| 图纸 | 房间Id | 幅面 | 网格(rows×cols) | 点数 | 微调数 | 未解冲突数 | 不可测障碍数 | Mandatory 冲突 | 写图结果 |
|---|---|---|---|---|---|---|---|---|---|
|  |  |  |  |  |  |  |  |  |  |

（写图结果填 `Written`/`拒确认(规则Id)`/`块缺失拒写`/`闸口拒绝`/`Stale` 等实际结局；
未提案房间另附 `skip\t<id>\t<reason>` 清单，不得省略。）

## 3. 跨机比较字段

commit、图纸 SHA-256、提案 `sourceHash`、规则文件内容哈希、`--half-size` 取值、
点位数、微调数、未解冲突数、`lighting-*` 审计 kind 序列。

比对前提：同 commit、同图纸字节、同规则内容；人工确认与确认记录在本机 overlay，
换机后需重新 `confirm-room`/`lighting confirm`，属预期而非回归。

## 4. 诚实边界（验收必须逐条核对）

- 未确认/已驳回/Assumed/旋转房间**不提案**，只披露跳过原因。
- 无匹配或并列排布规则→不提案（缺规则是缺输入，不猜间距）。
- `--half-size` 缺省 0 → 全部点 `SizeKnown=false`、净距按灯具中心计算并在 `RuleRef`
  披露；块几何自动提取**未实现**（显式 `--half-size <mm>` 是唯一占位输入）。
- `GeometryAvailable=false` 的障碍不参与测量，但记入 `UnmeasurableObstacles` 披露
  （不得当无障碍）。
- 微调穷尽（半径上限 spacing/2）→原位保留+未解冲突，不扩大半径、不静默挪出规则。
- Mandatory 未解冲突→拒绝确认（拦截仅对规则集中 `force=mandatory` 的规则生效）；
  种子规则为 recommended，数值待院标确认后替换。
- 块不存在→write 拒绝，不造块；写图失败提案状态不变、不记成功账。
- 写图复用既有 run 引擎（RunPlan）：闸口/快照/审计/回滚全链路与既有 `run` 命令同源，
  不另起炉灶。
- 双 `SqliteAuditStore` 实例同写 `audit.db`（propose/confirm/write 各自 open）：WAL 下
  实测绿，低危；后续改为传实例复用（已知残余，不修于本切片）。
- 种子净距数值为工程默认值（300/300/600mm），非规范条文，须经用户/院标确认后替换。
- 已驳回提案不可复活：须重新 `lighting propose`；Rejected 提案不再参与 Stale 判定（终态优先）。
- `maxSpacingMm` 为校核上限：实际间距超限仅在 `RuleRef` 追加披露，不改点位、不跳过。

## 5. 真机留证

- `lighting proposals --json` 原始输出、审计 `lighting-*` 序列、写入前后图纸哈希对比
  （写入前后 `drawing.ComputeHash()` 应不同；工作副本 `.working.dxf` 不算源）。
- 报告不含绝对路径/机名/用户名。
