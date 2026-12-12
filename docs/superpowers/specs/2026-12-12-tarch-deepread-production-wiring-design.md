# 天正深读生产接线（切片 #2）设计

日期：2026-12-12
状态：已与用户逐节确认（§1 架构、§2 组件与数据流、§3 错误处理与降级、§4 测试与验收）
路线图位置：**#2（本 spec）→ #6 楼层归属与逐层文字描述 → #1 半自动布灯与净距 → #3 验收/CI → #4 性能保真残余 → #5 工程清理**

## 1. 背景与动机

切片 A/B 已交付天正深读的**能力**：`semantic scan --native`（COM 读 TDb 参数）、`--explode`（.NET 桥递归炸开、中心线、XData、块定义段）、`NativeGateRefinement`（逐实体松绑）、`--native-live`（原图零写入编辑）、View 深读证据面板。

缺的是**可消费的产物**：深读拿到的 `TDbWall` 参数与炸开中心线目前只作为证据展示，没有变成墙体几何、房间候选与障碍集，因此：

- `RoomDetector` 仍只有 13 个硬编码房名（客厅/卧室/厨房…），真实图纸里的“商铺/楼梯/变配电站/电井”一个都不命中；区域是“房名锚点 10 m 内墙线 bbox”，不是真实房间边界。
- `layout-lighting` 只能接受人工给定的轴对齐矩形，无法从图纸得到房间。
- 布灯没有净距校验，点位可能压在墙、柱、家具、设备上。

2026-12-10 的布灯演示暴露了这三点：演示用的房间矩形是人工从墙线推断的，且第一版把灯布在了与房间无关的图元上。本切片把“深读 → 墙体几何 → 房间候选 → 障碍集”接通，并把深读从显式旗标变成扫描流程的默认步骤（带人工授权门禁）。

## 2. 已锁定决策

| # | 决策 | 取值 |
|---|---|---|
| D1 | #1 布灯自主度 | 半自动 + 净距校验（自动出候选，人工逐间确认，不自动选灯、不算照度） |
| D2 | 房间边界来源 | 依赖天正深读的真实墙体（TDbWall 参数 + 炸开中心线），不用图层约定 bbox 冒充 |
| D3 | 实施顺序 | 先 #2 后 #1（#1 的房间来源绑在 #2 上） |
| D4 | #2 交付层次 | 墙参数 → 房间候选 **+** 扫描流程默认自动化（最大档） |
| D5 | 自动化授权 | 自动尝试 + 人工授权门禁：看门狗 ≥3600 s、一次性指引、误拒明文排障；不假装无人值守 |
| D6 | 房间确认通道 | 双通道：CLI `semantic rooms` / `confirm-room` + View 面板勾选确认 |
| D7 | 障碍集归属 | 由 #2 一并产出（墙、柱、门窗洞口、家具/设备块），#1 只做净距判定与策略 |
| D8 | 净距冲突处置 | 自动微调点位（用户裁定），但微调必须确定性、可复现、逐点入审计 |
| D9 | 微调算法 | 确定性最小位移：步长 100 mm，方向序 `+X → −X → +Y → −Y`，半径上限 `spacing/2`，取首个合规解；无解→跳过并报告 |
| D10 | 准入等级 | 深读**不改变**准入等级，census 仍按原生天正类判 Yellow，只逐实体松绑 |
| D11 | View 范围 | 全量叠加：房间多边形 + 内接矩形、障碍分类着色、勾选确认与驳回；均只读，不在 View 内触发 COM。净距冲突高亮属 #1（本切片只留扩展点） |
| D12 | 验收证据 | 真机（AutoCAD 2014 + T20 电气 V5.0）+ 真实标本双证据，逐图记录，不外推 |
| D13 | 架构方案 | 方案一「分层加性」：Core 加记录与两张 overlay 表，Data 加纯函数模块，不新建项目 |

## 3. 范围

**做**
1. 墙体几何统一收敛：`WallGeometryBuilder`（三源优先级 + 冲突披露）。
2. 房间候选重建：`RoomReconstructor`（中心线 noding → 闭合环 → 房名归属 → 多边形 + 最大内接轴对齐矩形）。
3. 障碍集采集：`ObstacleCollector`（类别 + 轮廓/bbox + 来源 + 幅面）。
4. 房名词表 skill 化（院标可扩，内置默认词表保留兼容）。
5. 深读默认自动化：`DeepReadPolicy`（纯函数判定）+ CLI 编排 + 人工授权门禁 + 降级审计。
6. 房间候选确认闭环：`semantic rooms` / `semantic confirm-room`，View 列表与画布叠加，确认/驳回/stale 失效。
7. 环境前置检查（绝对路径、缺失 SHX、外来实例、桥信任、退出残留对话框）。

**不做（本切片明确出界）**
- 楼层归属、跨图对账、逐层文字描述 → #6。
- 布灯、净距校验、`preview-lighting`、`layout-lighting` 参数扩展 → #1（本切片只冻结其消费的契约）。
- 照度计算、灯具选型、多房间批量、自动避让重排。
- 准入等级升级、自动裁定进生产、LLM 补全缺失楼层/房间。
- `ACAD_TABLE` 解析（未支持，不假装能读）。
- 房间多边形内的非轴对齐布点（`layout-lighting` 仍只接受轴对齐矩形）。

## 4. 不变量（后续计划必须承接，违反即缺陷）

1. 深读不改变准入等级；只允许对“读参完整且重读一致”的实体松绑。
2. 房间候选置信度**上限 0.75**，低于闸口 0.8 → 必须人工确认才能布灯。“必须人工确认”是结构性保证，不靠文档约定。
3. 自动裁定只允许发生在隔离验收副本；生产的人工确认、责任绑定、权限模型不变。
4. 不传新参数/不深读时，旧键/既有审计 kind/退出码逐字不变；加性键恒在（同切片B blockDefTdb 先例）。
5. 房间候选与障碍集是 **overlay-only**：不写图纸、不进 `DrawingHash`；确认动作写审计并递增 overlay 版本。
6. 只支持轴对齐房间；旋转或无闭合墙线 → 显式标注并拒绝自动布灯，不近似、不猜。
7. 真实图纸、标本、overlay、`audit.db`、报告不入 git、不上传。
8. 失败闭锁：任何降级都要有审计条目 + stderr 明文原因 + 结构化计数；skip 不得计作 pass。
9. 空读 ≠ 不存在：COM 空读不得据此判定“无墙/无房间”。
10. 单点同源：同一事实只允许一个生产入口（沿用项3 教训——三处同构抄本只会互相印证）。

## 5. 架构与项目边界

| 层 | 位置 | 内容 |
|---|---|---|
| 契约 | `src/CadAgent.Core` | `WallSegment` / `RoomCandidate` / `InscribeRect` / `ObstacleItem` / `ClearanceRule` 记录；`SemanticOverlay` 新增 `RoomCandidates`、`Obstacles` 两张并列表 |
| 纯函数 | `src/CadAgent.Data/Semantic` | `WallGeometryBuilder`、`RoomReconstructor`、`ObstacleCollector`、`DeepReadPolicy` |
| 编排 | `src/CadAgent.Cli` | `CommandRouter.DeepRead.cs`（自动化编排、授权门禁、审计、stdout 加性键）、`CommandRouter.Rooms.cs`（`rooms` / `confirm-room`） |
| 视图 | `src/CadAgent.View` | `RoomCandidateViewModel`；`CanvasViewModel` 两组只读叠加（房间、障碍）+ 冲突叠加分组扩展点；`DrawingCanvas` 绘制；`MainWindow` 候选列表与确认 |
| 技能 | `examples/skills/*` | 房名词表、障碍类别别名、净距规则（`ClearanceRule` 由 #1 消费，本切片只定义 schema 与加载） |

不新建项目（避免过早抽象）；`Data/Placement` 文件夹与 `ClearanceChecker` 属 #1。

## 6. 数据模型

```csharp
public enum WallSource { ExplodeCenterline, NativeParams, LayerConvention }

public sealed record WallSegment(
    string Handle, double X1, double Y1, double X2, double Y2,
    double TotalWidth, double? Height, bool IsArc,
    WallSource Source, string? SheetId, bool SourceConflict);

public sealed record InscribeRect(double X, double Y, double Width, double Depth);

[Flags]
public enum RoomCandidateFlags
{
    None = 0,
    Assumed = 1,          // 有房名但无可用几何（无闭合墙环，或闭合环内接矩形退化/超限）：禁止自动布灯
    Rotated = 2,          // 非轴对齐：InscribeRect = null
    Unassigned = 4,       // 房名落点不在任何环内：只列证据不归属
    SourceConflict = 8,   // 墙几何三源冲突，已按优先级取一并披露
    AreaMismatch = 16     // 与图面标注面积偏差超阈值（只披露，不修正几何）
}

public sealed record RoomCandidate(
    string Id, string? Name, string? SheetId,
    IReadOnlyList<double> Polygon,        // x1,y1,x2,y2,…，闭合环，首尾不重复
    InscribeRect? InscribeRect,
    double AreaM2, double Confidence, Provenance Provenance,
    IReadOnlyList<string> EvidenceHandles, RoomCandidateFlags Flags,
    string PolygonHash,
    bool Confirmed, string? ConfirmedBy, DateTimeOffset? ConfirmedTs);

public enum ObstacleSource { Native, Explode, LayerConvention, BlockFingerprint }

public sealed record ObstacleItem(
    string Handle, SemanticClass Class, string Kind,
    double[]? Bbox, IReadOnlyList<double>? Outline,
    ObstacleSource Source, string? SheetId, bool GeometryAvailable);

// 由院标 skill 提供，不进代码常量；无配置 → 内置默认并在报告与审计标 rule-source=builtin-default
public sealed record ClearanceRule(
    SemanticClass Class, string Kind, double MinDistanceMm,
    string Standard, string Clause, RuleForce Force);
```

约束：
- **不扩 `SemanticClass` 枚举**（JSON 字符串枚举兼容风险）；家具走 `Equipment`/`Device` + skill 别名。
- `Polygon` 为世界坐标，闭合环，顶点序确定性（起点取字典序最小顶点（X 再 Y）+ 顺时针归一，句柄无关），保证 `PolygonHash` 可复现。
- `ObstacleItem.GeometryAvailable=false` 表示“存在但不可测”，#1 必须按障碍处理，不得当作空。
- overlay 两张表 JSON 加性：旧文件加载为空列表；`Provenance` 只在枚举尾部追加（本切片复用既有 `NativeParameter`/`NativeExplode`/`GeometryInference`/`HumanConfirmed`，不新增成员）。

## 7. 组件职责

**`DeepReadPolicy`（纯函数）**
输入：census 结果、`CADAGENT_RUNTIME`、桥预检结果、字体预检结果、外来实例检测结果。
输出：`DeepReadDecision{ RunNative, RunExplode, SkipReason, Guidance }`。
判定：census 有 TCH 类 且 runtime=acad → 深读；否则跳过并给具体原因（`runtime-not-acad` / `census-zero` / `bridge-unavailable` / `font-missing` / `foreign-instance`）。不做 IO，不调 COM。

**`WallGeometryBuilder`（纯函数）**
输入：`NativeEntities`、`ExplodeEvidence`（含 `CenterlineJson`）、walked 实体与 `WallPairDetector` 结果。
输出：`IReadOnlyList<WallSegment>`。
优先级：`ExplodeCenterline > NativeParams > LayerConvention`；多源同时存在且不一致 → 取高优先级值并置 `SourceConflict=true`，冲突详情写入证据。

**`RoomReconstructor`（纯函数）**
输入：`WallSegments`、房名锚点（房名词表来自 skill，内置默认词表兼容）、幅面登记。
步骤：中心线 noding → 闭合环提取 → 房名锚点归属（点在环内）→ 多边形面积 → 最大内接轴对齐矩形 → 轴对齐判定。
输出：`IReadOnlyList<RoomCandidate>`。
置信度：闭合环 + 房名 + 墙参数三证齐全 = 0.75；缺墙参数 = 0.6；只有房名无闭合环 = `Assumed` 0.4（禁止自动布灯）；轴对齐闭合环内接矩形退化/超限（内核返回 null）→ 追加 `Assumed` 披露「不可自动放置」（置信度仍按环证据取值，R23）。**任何情况都 < 0.8**。

确定性口径（全部可配，默认值写死在 spec 以便复现）：
- noding 容差默认 **50 mm**（与墙厚无关，只用于端点吸附）。
- 轴对齐判定：环内所有墙段方向与 X/Y 轴夹角 ≤ **1°** 才算轴对齐，否则置 `Rotated` 且 `InscribeRect=null`。
- 最大内接轴对齐矩形：按 **100 mm** 网格离散化搜索，取面积最大者；面积并列时取 `X` 最小、再取 `Y` 最小 → 唯一解。
- 房名锚点落在多个嵌套环内 → 取**面积最小**的环（最内层房间）。
- `AreaMismatch` 触发阈值：与图面标注面积偏差 > **20%**（无标注面积则不触发）。纯函数已实现并有测试；但图面标注面积提取（→ `RoomLabelArea`）属 #6/图签表格提取范围，本切片不接线——生产路径暂不会触发该 flag（R26）。
- `PolygonHash` = 顶点按 1e-6 量化后归一（起点取字典序最小顶点（X 再 Y）、方向统一顺时针）再 SHA-256；同图同参数必得同值。

**`ObstacleCollector`（纯函数）**
输入：overlay 分类标注、深读参数、炸开证据、图层约定、块指纹类别。
输出：`IReadOnlyList<ObstacleItem>`，含 `GeometryAvailable` 与来源标注。
注（R25）：`ObstacleSource.BlockFingerprint` 来源**暂缓接线**——本切片无生产者；指纹分类事实经 overlay 标注进入障碍集（`Source=LayerConvention`）。如 #1 需要指纹 provenance 再接线。

**确认闭环**
`semantic confirm-room --id` 写 `Confirmed=true` + `ConfirmedBy` + `ConfirmedTs`，并追加审计 `room-confirmed`（含 `PolygonHash`、`InscribeRect`、`SheetId`）；`--reject` 写 `room-rejected`，被拒候选不得被后续自动流程复活。重扫/重深读后若 `PolygonHash` 或所属图纸哈希变化 → 该确认失效为 stale，`layout-lighting`（#1）拒绝执行并提示重新确认。
（R29 口径收正：重扫确认保留的唯一判据是 **Id + PolygonHash**；图纸哈希 staleness 走独立机制 `RoomSourceHash`/`RoomConfirmationService.IsStale`——拦确认闸与列表徽标，不在重扫时清除确认行。详见 §13。）

## 8. 数据流

**深读（默认自动化）**
```
intake → census（TCH 类计数）
  → semantic scan（既有信号：块属性/块指纹/图层推断/墙对/轴网/门弧/房名）
  → DeepReadPolicy 判定
  → 前置检查（绝对路径 / 缺失 SHX / 外来实例 / 桥信任）
  → COM 读参（忙窗重试；UNKNOWNNAME 不重试；空读单独重试）
  → 桥 NETLOAD（人工授权门禁：看门狗 ≥3600 s + 一次性指引 + 误拒排障）
  → WallGeometryBuilder → RoomReconstructor → ObstacleCollector
  → overlay 落盘（RoomCandidates / Obstacles）→ 审计 → stdout 加性键
```

**确认**
```
semantic rooms（或 View 候选列表）→ 人工逐间核对（多边形/内接矩形/房名/面积/证据）
  → semantic confirm-room --id（或 View 勾选确认）
  → HumanConfirmed 1.0 + 审计 → #1 布灯闸口放行
```

## 9. CLI 契约

| 命令 | 说明 |
|---|---|
| `semantic scan [--auto-deep \| --no-deep]` | 默认 `--auto-deep`；`--no-deep` 完全跳过深读（旧行为） |
| `semantic rooms [--sheet <id>] [--json]` | 列候选：Id/Name/SheetId/面积/置信度/Flags/内接矩形/证据句柄/确认状态 |
| `semantic confirm-room --id <id> [--reject] [--note <text>]` | 确认或驳回；幂等；写审计；**必填 `--drawing`**（stale 判定与审计 target 都取当前图纸哈希） |

stdout 加性键（无深读时恒 0/空，旧键逐字不变）：
`roomCandidates`、`obstacles`、`deepRead{ native, explode, degraded, reason, guidance, arcWallsExcluded }`
（合并前修复波：arcWallsExcluded 加性恒在，自动路径未跑=0；>0 时 guidance 追加弧墙提示并 stderr 一行，R14）。

退出码：理解侧降级 = 0（照常出扫描结果）；确认/写入失败 = 1；未执行 = 2；非法输入 = 3
（注：非法输入实际走 house 既有用法错误口径 **exit 1**，本仓库未用 3——本行 3 不落地）。

新增审计 kind（全部加性）：`deep-read-attempted`、`deep-read-degraded`、`room-candidates`、`room-confirmed`、`room-rejected`、`room-stale`、`obstacles-collected`。

## 10. View 契约

- `CanvasViewModel` 新增两组只读叠加：`RoomOverlays`（多边形 + 内接矩形）、`ObstacleOverlays`（按类别着色）。沿用 `Centerlines` 模式：`Show*` 开关**默认关**，不参与命中测试、选择与包围盒计算。
- 净距冲突叠加（`ClearanceConflicts`）本切片**只预留分组扩展点，不实现渲染与数据**；其内容与高亮由 #1 填充（D11 的“冲突高亮”在 #1 落地）。
- `RoomCandidateViewModel`：候选列表（Ordinal 序）、点击定位、勾选确认、驳回、stale 徽章与原因。
- 不在 View 内触发 COM 深读或桥；overlay 缺深读数据时提示“需 CLI `semantic scan --auto-deep` 重扫”，不做面板内后台重扫。
- overlay 损坏 → 显示错误行，不崩、不静默清空。

## 11. 错误处理与降级

**总原则**：失败闭锁不静默；理解侧降级不阻断、写入侧失败必阻断；不猜测；深读成功不升准入。

**深读层**

| 失败 | 处置 |
|---|---|
| runtime ≠ acad | 跳过，`degraded=runtime-not-acad`，exit 0 |
| COM 忙窗 0x80010001/0x8001010A | `RetryBusy`；相位预算 105 s + 回退 15 s 共享时钟；超时 `degraded=com-busy-timeout` |
| `DISP_E_UNKNOWNNAME` | 不重试；`ReadOk=false`，该实体不进松绑 |
| 空读 | 逐读重试至非空；仍空 `degraded=empty-read`，不得判定“无墙” |
| 桥不可用 / TRUSTEDPATHS 未信任 | 预检先于 COM 激活；`degraded=bridge-unavailable` + 一次性指引（含 `CADAGENT_BRIDGE_DLL`）；不自动改注册表 |
| NETLOAD 弹窗 / 许可 HASP | 看门狗 ≥3600 s 等人工；超时 `degraded=netload-timeout`；误拒给明文排障（未信任路径、当前 `SECURELOAD` 值） |
| 外来 CAD 实例 | `VendorGuard` 拒绝启动并提示；**不得 kill 他人会话** |
| CUIX 竞态 | 深读与真机测试期间禁止并行 CAD 自动化会话（串行化约束） |

**环境前置检查（2026-12-10 实测踩过的三个陷阱，必须有守卫而非靠人记）**
1. COM `SaveAs` 相对路径 → `E_FAIL`：所有 live/深读输出路径强制绝对化并前置校验。
2. “缺少 SHX 文件”模态框阻塞自动化：深读/live 前做字体预检，缺字体→一次性指引，由人决定忽略或指定替换，不代点。
   人工设 `CADAGENT_SKIP_FONT_PREFLIGHT=1` = 记录在案的「忽略」决定，缺失清单仍入证据。
3. 退出残留“保存修改到 Drawing1.dwg”对话框：严格 `Close(false)` → `Quit` 顺序，收尾检测残留并如实报告，不静默 kill。

**房间重建层**

| 情况 | 处置 |
|---|---|
| 无闭合墙环 | 不出候选；有房名 → `Assumed`，禁止自动布灯，只能人工给矩形 |
| 房间旋转 | 出多边形，`InscribeRect=null` + `Rotated`，拒绝自动布灯并说明原因 |
| 房名重复 | 按句柄序生成独立 `Id`，`Name` 允许重复，不合并 |
| 房名跨环/在环外 | `Unassigned`，只列证据不归属 |
| 墙参数三源冲突 | 按优先级取一 + `SourceConflict` 披露，不静默择一 |
| 面积与图面标注偏差大 | `AreaMismatch` 只披露，不修正几何 |

**确认与陈旧化**：重扫后 `PolygonHash` 或图纸哈希变化 → `room-stale`，布灯闸口拒绝；确认跨幅面无效（`SheetId` 必须匹配，沿用既有幅面作用域闸口）。

**明确不做的兜底**：不按图层名猜房间、不自动缩小间距、不因部分深读成功升 Green、不让 LLM 补全缺失楼层或房间。

## 12. 测试与验收

**分层归属**

| 层 | 项目 | 内容 | 门禁 |
|---|---|---|---|
| 纯函数 | `Data.Tests` | `WallGeometryBuilder` / `RoomReconstructor` / `ObstacleCollector` / `DeepReadPolicy` | 是 |
| 记录与持久化 | `Core.Tests` | JSON 加性、旧 overlay 加载为空、确认幂等、stale 失效、`PolygonHash` 可复现 | 是 |
| CLI E2E | `Cli.Tests` | `rooms` / `confirm-room` / `--auto-deep` / `--no-deep`、退出码、stdout 加性键、审计 kind 逐字 | 是 |
| View | `View.Tests` headless + 真机 UIA | 叠加默认关、不参与命中/包围盒、确认/驳回/定位、stale 提示、损坏 overlay 不崩 | headless 是；UIA 手动留证 |
| 真机 CAD | `Adapters.Acad.Tests` / `Adapters.Zwcad.Tests` / `TArchBridge.Tests` | COM 读参、桥 NETLOAD、live 重放、SaveAs 绝对路径 | `Category=RequiresAutoCAD` + `SkippableFact`，跳过显式带原因 |
| 验收 profile | `Acceptance.Tests` + `CadAgent.Acceptance` | smoke / corpus / green | 是 |

**必须钉住的行为（含对抗用例）**
- 三源冲突取高优先级且冲突被记录。
- 无闭合环 → 零候选；有房名无墙 → `Assumed` 且布灯被拒（#1 侧断言）。
- 旋转房间 → `InscribeRect=null` + `Rotated`。
- 同名多房间 → 独立 `Id` 不合并。
- 障碍 `GeometryAvailable=false` → 按障碍处理，**不得当作无障碍**（反假绿关键用例）。
- 降级矩阵逐条用例：`runtime-not-acad` / `com-busy-timeout` / `empty-read` / `bridge-unavailable` / `netload-timeout` / `font-missing` / `foreign-instance`，断言 exit 0 + `degraded` 原因 + 审计条目。
- 旧行为回归：`--no-deep` 与不带新参数时，stdout/审计/退出码逐字不变。
- 房名词表 skill 化后，内置默认词表仍命中原有用例（兼容回归）。

**真机与真实标本矩阵**
- 环境：AutoCAD 2014 + T20 电气 V5.0（`TElec20V5` profile + `acad.rx`）、中望 CAD 2025；深读/live 期间禁止并行 CAD 自动化会话。
- 标本：原生天正 Yellow 件（`outputs/specimens/elec-tdbe/01、02` 等）验深读与墙参数；`16#1116_t3_export.dwg` 作 T3 对照（census 0，不应触发深读）；8 份 2D 电气正例走 green profile。
- 逐图记录：候选数、确认数、障碍数、按类别分布、降级原因。**结论只对该图成立，不外推为通用识别能力。**

**门禁口径**
- 全 sln 连续两轮 0 失败（同机全 sln 超时 ≥30 min，避免后台杀进程留残留 CAD 实例）。
- 跳过必须显式且有原因；skip 不计作 pass。
- 合并前走 `csharp-unit-testing` ISTQB 双透镜审查，先修后合；push / 更新 PR / 合并分别等显式授权。

**证据落盘**：`outputs/<切片名>/` 存标本 SHA、manifest、逐图结果、真机日志、截图、`report.json`；报告不含绝对路径/机名/用户名。

**测不了 / 不测**：天正许可与 HASP 需用户本人在场，不自动化；桥 net45 内部校验面仓内不可单测（只真机正向）；`ACAD_TABLE` 未解析。

## 13. 与后续切片的接口冻结

- **#6（楼层归属 + 房间清单 + 逐层文字描述）** 消费：`RoomCandidate`（含 `SheetId`、`Name`、`AreaM2`、`Flags`）+ `SheetRecord`（`Name`/`Number`/`TitleAttributes`）。新增 `Storey` 归属与跨图对账；确定性层只出结构化事实，自然语言描述由 LLM 逐条挂事实来源生成。
- **#1（半自动布灯 + 净距）** 消费：已确认 `RoomCandidate.InscribeRect` + `Obstacles` + skill 的 `ClearanceRule`。新增 `ClearanceChecker`（确定性最小位移）、`preview-lighting`（只读）、`layout-lighting` 可选 `roomId`/`clearance`。**preview 与 run 必须共用同一 `ClearanceChecker` 与同一参数序列化**，不一致即 `preview-run-divergence` 并 fail-closed。
  - **暂缓接线（R28）**：`ClearanceRule` 本切片只交付 schema（`RoomModel.cs` 记录定义），**加载器未交付**——本切片无任何 skill 提供/解析净距规则；#1 必须先交付 `ClearanceRule` 加载器（院标 skill → 规则集），方可消费。
- **确认保留口径（R29）**：§7「确认闭环」的重扫失效措辞按实现口径收正——**确认跨重扫保留的唯一判据是 Id + PolygonHash**（几何没变即继承，见 `ApplyRoomArtifacts`）；**图纸哈希 staleness 是独立机制**（`RoomSourceHash` + `RoomConfirmationService.IsStale`：只拦确认闸①/列表徽标，不在重扫时清除确认行）。两判据不混用。
- 契约记录字段冻结后，任一侧需要改字段必须回到本 spec 修订并重跑两侧回归，不得单方改。

## 14. 风险与对策

| 风险 | 对策 |
|---|---|
| 真实图纸墙线不闭合（门窗洞口断线） | noding 容差可配 + 不闭合即不出候选（诚实），不用 buffer 强行闭合成假房间 |
| 房名词表覆盖不足 | 词表 skill 化 + 内置默认；未命中只影响候选数量，不影响已确认房间 |
| 深读授权门禁卡住无人值守流程 | 看门狗 ≥3600 s + 一次性指引 + 超时降级为只读 Yellow，不假装成功 |
| 房间多边形顶点序不稳定导致 `PolygonHash` 抖动 | 顶点序归一（字典序起点（X 再 Y）+ 顺时针，句柄无关）+ 哈希可复现单测钉住 |
| 内接矩形算法在非凸房间给出反直觉结果 | 只用于布灯参考，`AreaMismatch`/`Flags` 披露；人工确认是最终关口 |
| 障碍集过大导致全部点位被跳过 | 逐点报告 kept/nudged/skipped 与原因，不自动放宽阈值 |

## 15. 执行记录

**实施**：分支 `feat/cad-agent-tarch-deepread-production`（worktree `.worktrees/feat-tarch-deepread`，基点 `e6f0110` = spec+plan 提交），提交 `46b664d..82e9486` 共 27 个，SDD 子代理逐任务执行+逐任务双审查（spec+质量）+5 轮内修复波。任务拆分记录：Task 4→4a/4b1/4b2（R13/R13b），Task 7→7a/7b1/7b2（R13d）。

**交付面**：Core 契约（`RoomModel`/`PolygonNormalizer`）+ overlay `RoomCandidates`/`Obstacles`/`RoomSourceHash` 三张加性表；`rooms.yaml` skill 词表 + `RoomNameLexicon`（RoomDetector 硬编码词表清除）；`WallGeometryBuilder` 三源收敛（6 分量 bbox 口径 R11、explode 按 TDbWall/墙层过滤 R12、0.5 mm 冲突阈）；`RoomReconstructor`（50 mm 焊接 noding、面遍历、嵌套取最小环、内接矩形 O(nx·ny) 直方图、弧墙剔除计数 R5/R14）；`ObstacleCollector`（墙厚实体化 R16、圆/弧 bbox、非几何实体剔除）；`DeepReadPolicy` 纯函数判定（R21 顺序绑死）；CLI 默认自动深读（`--no-deep`/`--auto-deep` 别名、前置检查含 AutoCAD 安装字体目录、census-failed 失败闭锁 R17、arcWallsExcluded 披露 R14/R19/R20）；`semantic rooms`/`confirm-room`（确认/驳回/stale 单一入口 `RoomConfirmationService.IsStale`、save-before-audit、驳回幂等）；View 房间候选面板+只读叠加（默认关、不参与命中/包围盒、损坏 overlay 不崩、拒绝即时反映到画布）。

**门禁**：全 sln 两轮 `dotnet test CadAgent.sln` 均 **2985 通过 / 0 失败 / 35 跳过（3020）**，EXIT=0（日志 `outputs/gate/sln-gate1.log`、`sln-gate2.log`，相对路径）；合并前 ISTQB 双透镜审查修复波（`7e8aca2`）后复跑两轮均 **2992 通过 / 0 失败 / 35 跳过（3027）**（`sln-gate3.log`、`sln-gate4.log`）。裁定 R30：census-failed 失败闭锁分支只发 `deep-read-degraded`、不发 `deep-read-attempted`（采集失败=无判定事实，attempts 只在判定成立时记录）。跳过项：Acad 真机 12+RequiresAutoCAD 守卫、视觉 corpus 门控 3、View corpus 3、Cli 14 等环境守卫——skip≠pass，均有明文原因。

**真机验收（2026-12-12 已执行，2/2 Pass）**：按 `docs/verification/tarch-deepread-protocol.md` 完成，证据 `outputs/deepread-acceptance/`（live-run2.log、specimen-elec-tdbe-01.txt、live-run-notes.txt，gitignored）。①标本 elec-tdbe-01（原生天正）：`deepReason=ok`、native=177、explode=177、rooms=1（消防控制室，`Unassigned` conf 0.4——该标本为桥架/配件大样图无闭合墙环，不造假环的预期诚实输出）、obstacles=1812（unavailable=115 按障碍处理）；②16#1116_t3_export（T3 对照）：`census-zero`、roomCandidates=0、不拉深读。字体链修复波（提交 `7342cb3`）：无扩展名 SHX 探测 + `INSTALLDIR\Fonts`（注册表 `ACAD-D001\Install`）→ 缺失 22→12（TArch `sys` 目录不是代码来源，是人工经 `CADAGENT_FONT_PATHS` 指定进入搜索链——合并前收正）；剩余 12 个工程字体（SIMPLEX/zwgj_enc/hztxt1/hzasc/JZFZ_ENA/KaiTi_GB2312.ttf/romans-sx/t.shx/ltypeshp/aecom-*）原设计环境专属、真实缺失 → 人工忽略决定 `CADAGENT_SKIP_FONT_PREFLIGHT=1`（协议 §1「忽略」的显式机制，缺失清单仍入证据）。运行中实测陷阱 3（Drawing1 保存框）按 `Close(false)→Quit` + 残留框代点【否】处置，无 NETLOAD/许可弹窗（受信桥）。View 真机截图未产出，以逐图记录+审计为证。

**裁定**（详见台账 `.superpowers/sdd/2026-12-12-tarch-deepread-production-wiring/progress.md`）：R1–R22，关键项：R11 bbox 六分量、R12 消费侧过滤、R14/R19/R20 通道复用与披露、R15 障碍 bbox 四分量、R16 墙体实体化、R17 census-failed、R21 判定顺序绑死、R22 CLI 审计口径。

**Deferred minors**（终审 triage，共 40+ 条，台账逐条）：无阻塞性；含协议文档 §4 reason 枚举与实际口径不一致（phantom reasons）、stdout 计数在 artifact 失败时可能与磁盘分歧、`Confirmed` 事件无生产订阅者等。

**终审收口（docs-only，R23–R26）**：R23 `Assumed` 语义修正——有房名但无可用几何（无闭合墙环，**或**闭合环内接矩形退化/超限），两者均禁止自动布灯；本节 §6/§7 为契约口径，`RoomModel.cs` 行内注释不动（行内漂移以 spec 为准）。R24 多边形起点改「字典序最小顶点（X 再 Y）」（句柄无关，实现既定口径；§6 约束、§7 确定性口径、§14 风险表同步）。R25 `ObstacleSource.BlockFingerprint` 暂缓接线——指纹分类事实经 overlay 标注（`Source=LayerConvention`）进入障碍集（§7 ObstacleCollector 注）。R26 `AreaMismatch` 纯函数已实现并有测试，labelAreas 提取属 #6/图签表格提取范围，本切片不接线，生产路径暂不触发该 flag。协议文档 §4 `degraded=` 枚举同步为实际 `deepRead.reason` 集（ok / opted-out / census-zero / runtime-not-acad / foreign-instance / font-missing / bridge-unavailable / census-failed / explicit-flag；通道级时延/空读/网载超时留在 §2/§11 各自章节）。

**测试增量**：Core 292→309、Data 870→949、Cli 379→395（含 14 环境跳过）、View 723→728、Acad 171/12skip、Acceptance 194、PerfBaseline 90——总计 3027，修复波后两轮一致。

**合并前修复波（PR#44 门禁双 ISTQB 轴后，R27–R29）**：F1 深读披露面覆盖（census-failed fail-closed、runtime-not-acad 披露、产物块真跑 + `room-candidates`/`obstacles-collected` 审计，fake seams 零 COM）；F2/R14 stdout `deepRead.arcWallsExcluded` 加性披露（>0 时 guidance 追加 + stderr 一行，§9 已同步）；F5/R23 内接矩形内核网格上限 → `Assumed` 组装级测试；F6/R27 孤儿 `MarkStaleRooms` 删除（失效唯一机制 = `RoomConfirmationService.IsStale`，§7/§13 措辞收正）；F7/R28 `ClearanceRule` 加载器暂缓披露（schema-only）、R29 确认保留判据 = Id+PolygonHash（图纸哈希 staleness 独立）；F3/F4 注释与临时文件清理。裁定全文见台账。
