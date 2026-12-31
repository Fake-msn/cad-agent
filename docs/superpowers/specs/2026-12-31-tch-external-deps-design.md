# TCH 读写缺口闭环 · Task 10：文件外依赖披露收口设计 spec

**日期**：2026-12-31　**状态**：已收口（closure 见 §6）　**前置**：Task 8（`dedfbef` + fix `e36c669`，静态矩阵 37）；父 spec `docs/superpowers/specs/2026-12-31-tch-reverse-gap-inventory-design.md` §1.3

## 0. 目标与范围

**目标**：把「逆向也拿不到、不在 DWG/TCH 载荷内」的文件外依赖集中成一张可审查的披露表，写清每项的来源、影响的类、当前处置（披露 / fail-closed / 1 点锚点），并给出「若可配置化」的设计级选项（不写死任何数值、不实现代码；默认保持「不重建 = 披露」）。

**范围内**：仅文档——本 spec、对应 plan、父 spec 的闭环更新。**不改**生产代码/测试、不改支持矩阵（保持 37）、不新增配置字段或接口实现。

**范围外**：写侧缺口（Task 9，本 SDD 轮按控制器裁决 R3 排除，见父 spec §2/§4）；运行期与外部配置无关的载荷内残余（父 spec §1.2）。

## 1. 判定口径

一项依赖归为「文件外」当且仅当满足其一：
1. 值由 TArch/天正运行期（`LoadConfig`、全局开关、PS 配置、当前出图比例/视口、会话内存对象）写入，不随图纸/TCH 实体载荷序列化；
2. 值需要查询 TCH 实体载荷之外的另一个数据源（DWG 块表/块定义包围盒、邻接对象运行期关系）；
3. 值只在呈现期才存在（字体/字样解析、世界视口、布局旋转后的排版度量）。

处置措辞与父 spec 一致：
- **披露**：载荷内可解出的部分照常输出；缺失部分不伪造、不画出，在 spec/overlay/矩阵 Evidence 中明示；
- **fail-closed**：缺失外部依赖且无法安全降级的分支返回 null（拒绝解码该实体）；
- **1 点锚点**：几何依赖外部块定义/运行期变换的类，仅输出载荷自带的插入定位点（1 点折线，View 按 `<2` 点跳过，不声称块几何）。

## 2. 文件外依赖披露表

| # | 依赖 | 来源 / RE 依据 | 影响的类与产物 | 当前处置 |
| --- | --- | --- | --- | --- |
| E1 | `g_nArrowLen` / `g_nArrowWidth`（箭头头部长度/宽度全局） | `LoadConfig @0x1c0384e0` 运行期以出参写入（`LEA R8,[0x1ca88448]` → `g_nArrowLen` 位于 `0x1ca88448`；`g_nArrowWidth` 同源，具体全局地址未在既有 spec 记录）；不在 DWG/TCH 载荷内 | `TCH_RECTSTAIR` flags bit10 箭头符号：只重建 `GetDefaultArrow` 的 Poly2D 路径（「上」2 点 /「下」4 点 / 弧平台 bulge 细分），**头部渐宽段不画**；`TCH_ARROW` 仅点亮文本与方向，箭头折线不渲染；`TCH_LINESTAIR` ShowArrow（`flags190` bit10）无标本 → fail-closed | 披露（头部尺寸）；`TCH_LINESTAIR` ShowArrow fail-closed |
| E2 | 箭头头部比例乘子 `PScale`（`TEntityBase+8 = d8`）与 `base+0x230` 的乘积 | `TDbSymbArrow::ExplodeOrDraw2d` type 0 分支：长度 `PScale × (base+0x230)`、宽度 `PScale × g_nArrowWidth × (base+0x230) / g_nArrowLen`；`PScale` 可从载荷 `d8` 解出，但 `g_nArrowLen/g_nArrowWidth` 仍属 E1 | 同上（`TCH_RECTSTAIR` 箭头头部、`TCH_ARROW` 折线） | 披露（与 E1 合并：缺 E1 时即便 `PScale` 已知也无法成图） |
| E3 | 文字渲染依赖：字体/文字样式（`InitTextStyle(...,4)` 取得的天正文字样式）、世界视口、布局旋转（`LayoutRotation = TEntityBase+0x10`，载荷内可解）与排版度量 | `TDbText` / `TDbSymbWithText` 原生绘制链在呈现期解析样式与视口；overlay 只有文本记录（内容/插入点/字高/旋转），不含字形/字体 | 全部文本/标注类：`TCH_TEXT`、`TCH_MTEXT`、`TCH_MULTILEADER`、`TCH_DRAWINGNAME`、`TCH_ELEVATION`、`TCH_ARROW`、`TCH_SYMB_SECTION`、`TCH_RADIUSDIM`、`TCH_DRAWINGINDEX`、`TCH_INDEXPOINTER`、`TCH_AXIS_LABEL`、`TCH_COORD`、`TCH_ERRORMSG`、`TCH_NORTHTHUMB`；房间文本（`TCH_SPACE` 派生）；标签文本（`TCH_COLUMN`、`TCH_OPENING`）；楼梯「上/下」`TDbText`（`TCH_RECTSTAIR`/`TCH_LINESTAIR`）；管线/管件标签与流向箭头文本（`TCH_PIPE`/`TCH_PIPEFITTING`/`TCH_DOUBLELINEPIPE`） | 披露（仅文本记录：位置/字高/旋转按载荷与既有默认纸面口径简化；字体/字样/精确排版不重建） |
| E4 | `TchGlobalConfig` 未消费字段：`ConfigFlags`（`TDbConfig +0x4c`）除 bit5 之外的位；`RoomDisplayFlag`/`AreaPrecision` 已消费（`TchSpaceDecoder`） | `TchConfigDecoder` 解出 `Version / RoomDisplayFlag / AreaPrecision / ConfigFlags`；现有消费者仅 `SingleSectionControl = ConfigFlags bit5`（`TchLineStairDecoder` 2DFlag=3 + 置位 → fail-closed）与房间文本（`RoomDisplayFlag`/`AreaPrecision`）。其余位无逐位 RE 证据 | `TCH_LINESTAIR`/`TCH_RECTSTAIR`（`ConfigFlags` 未观测位行为未知）；`TCH_SPACE`（房间文本方式/精度之外的配置）；所有依赖全局配置的类（其它字段未建模） | 披露（未消费位不解释）；`TDbConfig` 缺失/解码失败 → `TchOverlay.ConfigMissing` 披露并按默认口径产出房间文本；行为未知的置位组合 fail-closed（如 2DFlag=3 + `SingleSectionControl`） |
| E5 | 运行期出图比例 `PScale` / `CustomPScaleFactor`（自动缩放回退） | `TDbEquipment::GetInsertScale @0x1c043740`：`+0x248 != 0` 时 `((PScale×X)/100)×CustomPScaleFactor`（x3）；`TDbPipeValve::GetInsertScale @0x1c0da580` 回退 `GetWidth` 与运行期 `GetPScale`；`TDbPipeFitting::ExplodeOrDraw2d @0x1c0cfbd0` 的 `+0x150==1` 分支按 `PScale·0.5` 画垂直短线 | `TCH_EQUIPMENT`（`autoScale=1` 最终缩放）；`TCH_PIPEVALVE`（块引用缩放/镜像、`HasFlange` 法兰线）；`TCH_PIPEFITTING`（`+0x150==1` 分支）；`TCH_FLANGE`（`DrawTerminal` 焊缝/法兰线） | 1 点锚点（`TCH_EQUIPMENT`/`TCH_PIPEVALVE`/`TCH_PIPEFITTING`/`TCH_FLANGE`：仅输出定位点；缩放原值解码披露）；`hasFlange!=0` 与 `+0x150==1` 分支 fail-closed |
| E6 | 运行期 PS 配置 `TDbPsConfig`（管线系统显示/线宽/断管/双线管 ShowDnType） | `TDbPipe::DrawHorPipe2d @0x1c0a8010`、`GetBreakWidth @0x1c0ac0c0`（`+0x20`/`+0x2f0` × `PScale`）、`TDbPipeFitting::ExplodeOrDraw2d` 的系统过滤、`TDbDoubleLinePipe` 的 `GetShowWidth`/断管缺口、`TCH_FLANGE` 的 `GetDoubleLinePipeShowDnType`、流向箭头（`DrawPipeFlow`） | `TCH_PIPE`（中心线几何重建；线宽/线型/断管/流向箭头不重建）；`TCH_DOUBLELINEPIPE`（按载荷宽度重建中心线+双线；ShowDnType 改宽口径不采用）；`TCH_PIPEFITTING`（系统过滤不重建，定位点按载荷分支输出）；`TCH_FLANGE`（terminal 线不重建） | 披露（中心线/定位点按载荷字段）；引用 PS 配置且无标本降级的分支 fail-closed |
| E7 | 运行期全局开关 `TchGeLib::Tasdhsh2dd3hsj123`、`g_bMakeBlock`、`Tas8dhs8hddhsj123` | 既有 spec 记录：`TDbPolyPathArray::ExplodeOrDraw2d @0x1c2fc290`、`TDbBlockInsert::subWorldDraw @0x1c4e9d60` 读取；不在载荷内 | `TCH_PATH_ARRAY`（块引用阵列）、`TCH_BLOCK_INSERT`（块引用绘制） | 披露（`TCH_PATH_ARRAY` 只输出载荷路径折线；`TCH_BLOCK_INSERT` 1 点锚点） |
| E8 | DWG 块表/块定义与包围盒查询（TCH 实体载荷之外） | `TDbPolyPathArray::GetUnitWidth @0x1c2fd310` / `GetScaleY @0x1c2fcfa0`（块包围盒）、`TDbEquipment::_ExplodeOrDraw2d @0x1c048aa0`（打开块记录）、`TDbPipeValve::ExplodeOrDraw2d @0x1c0d9d00`（block2d）、`TDbBlockInsert::Get2DBlockId @0x1c4e7440` / `subWorldDraw`；TCH 解码管线仅消费实体载荷，未接线块表 | 块引用几何：`TCH_EQUIPMENT`（202 例 block2d）、`TCH_PIPEVALVE`（4 例）、`TCH_BLOCK_INSERT`（8 例）、`TCH_PATH_ARRAY`（块阵列）、`TCH_COLUMN`（块内渲染）、`TCH_HANDRAIL`（style 块内绘制）；`TCH_BLOCK_INSERT` ver==1 的 `_Get2DBlockId` 派生路径 | 1 点锚点（`TCH_EQUIPMENT`/`TCH_PIPEVALVE`/`TCH_BLOCK_INSERT`/`TCH_PIPEFITTING`/`TCH_FLANGE` 仅定位点；`TCH_PATH_ARRAY` 仅路径折线；`TCH_COLUMN` 仅截面轮廓）；`TCH_BLOCK_INSERT` ver1/`IsMultiView` 读期派生分支 fail-closed；块内渲染披露 |
| E9 | 运行期对象关联（非载荷）：独立栏杆的楼梯 temp stair 关联与命中拾取；空间孔洞的关联句柄目标；邻接管线/管件运行期关系 | `TDbHandRail::ExplodeOrDraw2d @0x1c3e1f40` 的 `+0x218/+0x220/+0x228` temp stair 与 `GetHitObjects @0x1c3e3090`（`ClipPolyPath`）；`TDbDoubleLinePipe::GetBrokenCurves @0x1c01a8b0` 邻接件投影；`TDbFlangeFitting` 接口句柄目标 | `TCH_HANDRAIL`（关联楼梯裁剪不重建，按完整两侧边绘制）；`TCH_DOUBLELINEPIPE`（断管缺口不重建，按中心线+双线）；`TCH_PIPEVALVE`/`TCH_FLANGE`（接口/邻接件仅记录句柄不解析目标）；`TCH_SPACE`（孔洞句柄非载荷目标） | 披露（句柄原值保留、不解引用）；需要邻接件且无标本降级的分支 fail-closed |
| E10 | 线型/图层默认与颜色/线宽呈现（天正默认层名与 CAD 呈现表） | `GetDefaultLayer`（如 `LAY_HANDRAIL`）、overlay 取实体图层/View 取该层色；运行期线宽配置（E6） | 全部点亮类（图层名可解，呈现属性按 CAD 图层表简化） | 披露（图层/颜色/线型不重建；View 只读，不新增样式） |
| E11 | 3D 表示（`ExplodeOrDraw3d`/`Has3D` 等） | 各 `ExplodeOrDraw3d` 路径；2D 切片不含 3D | 全部几何类（`TCH_HANDRAIL`、`TCH_RECTSTAIR`、`TCH_LINESTAIR`、`TCH_SPACE`、`TCH_SLAB`、`TCH_COLUMN`、`TCH_CURTAIN_WALL`、`TCH_OPENING`、`TCH_EQUIPMENT`、管线族等） | 披露（仅 2D 重建；3D 不建模） |

> 说明：E1–E11 是「载荷外」的完整清单口径，逐项与父 spec §1.2/§1.3 及各类 spec §披露 对应；表内不含任何写死数值——凡需运行期数值的项目均以「不重建/披露」处理。

## 3. 可配置化设计选项（仅设计，不实现）

原则：
1. **默认必须保持「不重建 = 披露」**：任何可选外部配置缺省为 `null`/未提供，此时行为与当前 37 条矩阵完全一致（不画箭头头部、不解析块定义、按载荷字段出中心线/定位点）。
2. **不写死数值**：不提供内置默认标量；接口不暗含任何数值回退（缺省即不重建，而不是取某个近似值）。
3. **不伪造来源**：只有当调用方确实持有权威来源（运行中的 TArch/CAD 会话、已加载的 DWG 块表）时才允许提供；没有来源就不提供，保持披露。

### 3.1 选项 A（推荐，最小面）：调用方注入的可空上下文

在解码入口（`TchOverlayDecoder.Decode` / `TchRectStairDecoder.Decode` 等）增加一个**可空**的外部上下文参数（默认 `null`），形状概念上为：

```
TchExternalContext? external = null
  ArrowMetrics?        Arrow        // null = 不重建箭头头部（现状）
  PsConfiguration?     PsConfig     // null = 不采用运行期 PS 配置（按载荷字段，现状）
  Func<ulong, BlockExtents?>? BlockExtents   // null = 不做块包围盒/块定义查询（现状）
  TchTextStyleProvider? TextStyle    // null = 不做字体/样式解析（现状，仅文本记录）
```

- 所有成员可空、无语义默认值；每个解码器只在对应成员**非 null 且数值有限**时才走附加路径，否则走现有披露路径。
- 该选项不改 `TchSupportMatrix`（37 条不变）、不改侧车 schema（外部上下文不落盘，只影响本次几何产物）；渲染层继续只吃 overlay。
- **接口需要来源的诚实判定**：
  - `ArrowMetrics`：唯一权威来源是 TArch `LoadConfig` 的运行期全局（E1），不在图纸文件内；若要配置化，只能由宿主从运行中的 TArch/CAD 会话读取（或用户显式提供）。**本仓库当前没有该来源的读取通道，也不应编造一个**（取值无文件依据 = 伪造）。因此本轮保持披露；接口只作为「将来有权威来源时的插槽」，不实现、不填值。
  - `PsConfiguration`（E6）：`TDbPsConfig` 为运行期配置，非载荷；同上，仅留可空插槽，默认 null 走披露。
  - `BlockExtents`（E8）：来源存在（DWG 块表/包围盒，已由 ACadSharp `CadDocument` 持有），但 TCH 解码目前只吃实体载荷、未接线块表；若要配置化，需要宿主提供 `Func<ulong, BlockExtents?>` 适配器（按句柄查 `BlockRecord` 包围盒）。实现前默认 null，当前 1 点锚点/路径折线口径不变；该选项仅影响 `TCH_PATH_ARRAY` 块阵列/块引用几何，需另立任务并补 fail-closed 测试。
  - `TextStyle`（E3）：字体/视口是呈现期属性，且天正文字样式解析（`InitTextStyle`）依赖 TArch 运行期样式表而非 TCH 实体载荷；没有权威来源时不定义字体，保持文本记录披露。
- 该选项不进入本任务实现（本任务仅文档），也不要求在本轮落地任何生产代码。

### 3.2 选项 B（不推荐）：配置文件/构造参数强制指定

在 `Tch` 解码入口接受显式数值（例如箭头长度/宽度常量）——**否决**：数值无来源即伪造几何，且会把同一图纸的解读绑定到非图纸数据；与 Global Constraints「不伪造几何」冲突。故**不提供**该选项。

### 3.3 `TchGlobalConfig` 未消费字段（E4）的处理选项

- 不作为「外部配置」配置化：字段本身在文件内（`TDbConfig`），问题是无逐位证据，而非来源缺失。
- 处置：保持「未观测位不消费」；只有当某一位有 RE 证据（该位在原生绘制路径被读取且有标本/合成分支）时才新增消费，并同步 fail-closed 负向用例。当前 `ConfigFlags` 仅消费 bit5，其余位置位时的行为未知 → 由各 decoder 的允许子集/披露口径约束（不猜测）。
- `TDbConfig` 缺失时：已有 `TchOverlay.ConfigMissing` 披露标记，房间文本按默认口径产出；本轮不改。

## 4. 契约与兼容

| 面 | 变化 |
|---|---|
| 生产代码 / 测试 | **无变化**（本任务仅文档） |
| `TchSupportMatrix` | 保持 37 条，不加不减 |
| overlay / 侧车 / View | 无变化 |
| 文档 | 新增本 spec + plan；父 spec §1.1/§1.3/§4 标记与 §5 closure 更新 |

## 5. 披露检查表（审查用）

- [ ] 披露表逐项给出「来源 / 影响类 / 处置」，且处置只用「披露 / fail-closed / 1 点锚点」三种口径；
- [ ] 不把任何披露项写成「已支持/已重建」；
- [ ] 可配置化选项默认值 = 未提供 = 现状披露，且不含任何写死数值；
- [ ] 明确「无法拿到权威来源」的项目（箭头指标、PS 配置、天正文字样式）不伪造来源、不实现接口，保持披露；
- [ ] `TchGlobalConfig` 未消费字段明确为「不做外部配置化、无证据不消费」；
- [ ] 生产代码与测试零改动。

## 6. Closure（2026-12-31 实测）

- **交付**：本 spec + `docs/superpowers/plans/2026-12-31-tch-external-deps.md`；父 spec `2026-12-31-tch-reverse-gap-inventory-design.md` 更新（§1.1 13 类点亮映射、§1.3 指向本 spec、§4 任务 1–8 完成 / Task 9 按 R3 延后 / Task 10 完成、§5 closure）。
- **生产代码/测试改动**：无（仅 `.md` 文档）。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **6008 通过 / 0 失败 / 47 跳过**（11 项目全绿；基线 47 跳过不变；较 Task 8 的 6007 新增 1 例 = `e36c669` legacy `LineStair own<=2` 正对照）。
- **残余**：E1–E11 全部维持披露/fail-closed/1 点锚点；可配置化仅设计级选项（未实现）。

### 6.1 全量门禁实测（Task 8 修复后复跑）

- 命令：`dotnet test CadAgent.sln -v minimal`（退出码 0）
- 结果：**通过 6008 / 失败 0 / 跳过 47**（总计 6055）
- 分项目：Core 1862、Data 1928/6 skip、View 936/3 skip、Cli 615/14 skip、Adapters.Acad 209/24 skip、Adapters.Zwcad 16、Acceptance 194、Llm 43、TArchBridge 76、Report 31、PerfBaseline 98。
- 说明：该次复跑同时验证 Task 8 侧梁修复（`e36c669` 正对照）与全量 37 类矩阵无回归。
