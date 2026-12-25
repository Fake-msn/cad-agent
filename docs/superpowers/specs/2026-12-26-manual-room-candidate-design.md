# 设计：画封闭图形设为房间（manual room candidate）

日期：2026-12-26
状态：brainstorming 定稿（三问裁定 A/A/A），待用户审阅
上位文档：`docs/superpowers/specs/2026-12-24-chat-dialog-design.md`（对话入口与闸口体系）

## 0. 背景与目标

标本墙不闭合 → 扫描房间候选恒 0（②切片已披露）；布灯语义闸要 Room 标注。既有
"标房"路只有 `semantic map --layer`（整层映射，粒度粗）。本切片补**人工几何来源**：
用户画一个封闭 2D 图形 → 一键**设为房间** → 进候选面（待确认）→ 既有确认链 →
Room 标注 → 布灯过闸。正向链在真图（16#1116_t3）上全通。

## 1. 已定分叉（brainstorming 三问）

| # | 分叉 | 裁定 |
|---|---|---|
| Q1 | 入口面 | **A. CLI + GUI 双入口**（`semantic make-room` + 房间候选 Tab「从选中图形设为房间」；对话不加命令，`/rooms` 自动可见） |
| Q2 | 封闭图形口径 | **A. 闭合 LWPOLYLINE / CIRCLE / 4 线矩形（四边形）**；零面积/自交/不闭合/顶点不足均拒收+明文原因 |
| Q3 | 建出状态 | **A. 进候选面=待确认**（Confirmed=false）；既有「确认/驳回」复核后升 Room 标注 |

## 2. 入口

### 2.1 CLI

```
semantic make-room --drawing <路径> --handles <h1[,h2,…]> [--name <名>] [--tolerance <容差>]
```

- `--handles`：1 个（闭合 LWPOLYLINE / CIRCLE）或 4 个（四条 LINE 成闭合四边形）；
  句柄按既有 R11 口径归一（剥 0x*/十进制→hex 双探）。
- `--name` 可省 → 候选名 `(未命名)`（显示层既有行为）。
- `--tolerance`：角点相接容差（图形单位），默认 **10**；CLI 与 GUI 同口径。
- 成功 stdout 收据 JSON（Id/Name/AreaM2/PolygonHash），exit 0；拒收 stderr 明文 +
  exit 1；审计 `semantic`/`manual-room-created` 或 `manual-room-rejected`。

### 2.2 GUI（房间候选 Tab）

- 新按钮「从选中图形设为房间」+ 名字输入框（可留空）：
  - 画布单选（`CanvasViewModel.SelectedHandle`）选中**闭合 LWPOLYLINE / CIRCLE** → 直接取形。
  - 选中**四边形的一条边** → 从该边做端点链闭环（容差内找续接边），唯一成环
    （回到起点、4 边）→ 取四边形；链分歧（某角点 >1 条续接边）或不成环 → 明文拒收。
  - 成功后刷新候选列表（候选 Tab 既有渲染 + 确认/驳回按钮即用）。
- 按钮走与 CLI 同一服务（`ManualRoomService`，无第二套逻辑）。

### 2.3 GUI 绘图工具（矩形 / 封闭多段线，新）

画布工具条新增两个工具（与既有 Line/Text 同一条链：`EditTool` 枚举 → `OnCanvasToolClick`
→ `EditViewModel.ApplyAsync` → step kind → tx + 审计；**受既有 Yellow 只读审查闸**）：

- **「矩形」**：点两下（两个对角点）→ 生成闭合 4 点多段线（零宽/零高拒收+提示）。
- **「多段线」**：逐点点击（≥3 点）→ **点回首点（拾取容差内）成环收尾，自动闭合**；
  <3 点无收尾动作，切工具/换幅面时清缓冲丢弃（不写图不落审计；已由 EditToolPolylineTests 钉）。
- 新 step kind **`add-polyline`**（Data 处理器 `AddPolylineHandler`，注册进 HandlerRegistry）：
  params `{points:[x1,y1,x2,y2,…], closed:true, layer?, space?, layout?}`（layer/space/layout
  口径同 `add-line`：`HandlerHelpers.ResolveLayer` 等）；建 `LwPolyline`（IsClosed=closed）。
- 画出的封闭多段线即 §2.2 设为房间的直接输入（一键闭环：画→选→设为房间）。

## 3. 几何判定（Core 纯函数，夹具可测）

输入：文档实体集 + 句柄集 + 容差。规则按序：

1. **闭合 LWPOLYLINE**：`IsClosed` 且顶点 ≥3 → 顶点序列成面；否则拒收（`未闭合`/`顶点不足`）。
2. **CIRCLE**：圆 → 内接方形近似（圆心±r/√2 边长的轴对齐方形；规避开方精度争议取
   该方形作为 polygon）。半径 ≤0 拒收。
3. **四边形（4×LINE）**：4 条线端点两两相接（端点距离 ≤ 容差）成闭环 → 按环序
   出 4 顶点 polygon；缺接/多接/不成闭环 → 拒收（`不成闭环`/`端点分歧`）；链闭环
   **必须恰为 4 条边**（GUI 从单边 seed-walk 走到 ≥5 边或因起始点中途再遇不成环）→
   拒收（`非四边形`）。
4. **零面积 / 自交**：|shoelace| ≤ 0 → 拒收（`零面积`）；非相邻边相交 → 拒收（`自交`）。
5. **有界性**：只支持模型空间；句柄不存在/类型非上述三类 → 拒收（`不支持的图元类型`）。

## 4. 候选构造与去重（Data 层）

复用扫描侧同一套算法与单位口径（**不另写**）：

| 字段 | 口径 |
|---|---|
| `Polygon` | `PolygonNormalizer.Normalize(poly)` 归一面（flat double 序列） |
| `PolygonHash` | `PolygonNormalizer.Hash(normalized)`（与扫描侧同算法） |
| `AreaM2` | \|shoelace\| / 1e6（mm→m²，同 `RoomReconstructor` 线 306） |
| `InscribeRect` | `RoomReconstructor.LargestInscribedRect(poly)`（内部转公开）；非轴对齐 → null |
| `Flags` | 轴对齐正常= `None`；非轴对齐= `Rotated`（同上：InscribeRect 必 null） |
| `Id` | `"room-manual-" + PolygonHash[..8]`（确定性；同几何重设=幂等更新） |
| `Name` | 输入名；空 → **null**（显示层既有 `(未命名)` 回退） |
| `SheetId` | 当前幅面（会话摘要幅面；无则 null） |
| `Provenance` | `HumanConfirmed`（Core 既有枚举，人工 authored） |
| `Confidence` | **1.0**（人工几何，非推断；显示用） |
| `Confirmed` / `ConfirmedBy` / `ConfirmedTs` | `false` / null / null（待确认，走既有复核） |
| `EvidenceHandles` | 选中的句柄集 |
| `Rejected` | false |

**去重**：覆盖层里已有同 `PolygonHash` 的候选（扫描或人工）→ 原地更新（Name/Provenance/
EvidenceHandles，强制 Reset 为待确认）→ 不出现同几何双胞胎；否则 `Upsert` 新候选。

## 5. 落盘与审计

- `ManualRoomService`（Data/Semantic）：构候选→去重→`overlay.Save` **落盘先于审计**
  （镜像 `RoomConfirmationService` 纪律：落盘失败不得留声称成功的审计行）。
- 审计：`source="semantic"`、`kind="manual-room-created"`（params: id/name/polygonHash/
  handles/areaM2）或 `manual-room-rejected`（reason）。
- **只改覆盖层不动图纸** → Yellow/Red 图也允许（同 `semantic map` 口径；写图闸照旧拦）。

## 6. 与既有链路的关系（零改动即通）

- 候选面：`semantic rooms` / 对话 `/rooms` / GUI 房间候选 Tab 全部读 `overlay.RoomCandidates`
  → 自动可见（`/rooms <词>` 按名筛）。
- 确认：`RoomConfirmationService.Confirm`（CLI `confirm-room` / Tab 按钮）→ Room 标注
  → `SemanticGate` 过 → `layout-lighting` 放行。
- 驳回：既有 Reject 链；拒绝后同几何再「设为房间」→ 去重更新 Reset 回待确认（可纠错）。
- 重扫继承：`ApplyRoomArtifacts` 按 R27 口径对**既有确认**做「同 Id+同 PolygonHash 继承」。
  人工候选不是扫描产物（Id 前缀 `room-manual-`），重扫后是否存活**实现时须核对现状并钉测**：
  现状会丢 → 按 R27 同口径补保活（未被扫到的既有候选不抹除），不默默丢用户人工数据；
  同几何扫描候选与人工候选共存时由 §4 去重口径收敛为一条（更新不改人工资格）。

## 7. 错误口径表

| 情形 | 文案关键词 | 通道 |
|---|---|---|
| 未闭合多段线 | 未闭合 | stderr / GUI 错误行 + 审计 |
| 顶点不足（<3） | 顶点不足 | 同上 |
| 半径 ≤0 圆 | 半径非法 | 同上 |
| 4 线缺接/不成环 | 不成闭环 | 同上 |
| 角点续接分歧 | 端点分歧 | 同上 |
| 零面积 | 零面积 | 同上 |
| 自交 | 自交 | 同上 |
| 句柄不存在/不支持类型 | 不支持的图元类型 | 同上 |

## 8. 测试（TDD 清单）

- **Core 几何**（新 `ManualRoomGeometry` 纯函数）：闭合多段线/圆→方形/4 线矩形/容差边界
  （容差内接上、容差外拒收）/自交拒收/零面积拒收/顶点不足/链分歧拒收。
- **服务**（`ManualRoomService`）：建候选全字段断言；幂等重设（同哈希=同 Id 更新）；
  同哈希扫描候选去重；名字空→(未命名)；落盘失败不写审计；审计行参数形状。
- **CLI**：make-room 成功收据+exit 0；各拒收 exit 1+明文（子集覆盖）；R11 句柄双探。
- **绘图工具**（§2.3）：`add-polyline` 处理器——闭合/开放、layer/space 口径、点序列往返；
  headless：矩形两击落图（4 点闭合）、多段线 ≥3 点点回首点收尾闭合、<3 点切工具清缓冲丢弃、零尺寸拒收；
  Yellow 图工具被 EditViewModel 准入闸拦（既有闸钉测）。
- **View**（headless）：设为房间按钮→候选 Tab 出行（含名/面积/待确认）→确认→`/rooms`
  可见+布灯预览过闸；链分歧提示。
- **真机复验**：16#1116_t3 上 GUI 画 4 线矩形→点选一边→设为房间→确认→布灯真写
  （替换此前手搓 CLI 链；证据归档 live-20261225/）。

## 9. 非目标

- 语义回写图纸本体（房间/标注写进 DWG 文件——语义只进覆盖层，交付走导出通道）
- 任意 N 线容差闭环图搜索、框选多选、对话 /make-room 命令、旋转矩形自动校正、
  跨幅面房间
- （已收入范围：GUI 矩形/封闭多段线绘图工具 §2.3——经同一写图闸落工作副本）
