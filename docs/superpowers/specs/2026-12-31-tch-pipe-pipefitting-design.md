# TCH 读写缺口闭环 · Task 4a：TCH_PIPE（TDbPipe）与 TCH_PIPEFITTING（TDbPipeFitting）设计 spec

**日期**：2026-12-31　**状态**：已实现（closure 见 §8）　**前置**：Task 3（`TCH_EFITTING`，静态矩阵 27）；父 spec `docs/superpowers/specs/2026-12-31-tch-reverse-gap-inventory-design.md` §1.1（`TCH_PIPE` 15、`TCH_PIPEFITTING` 35 实例）

## 0. 目标与范围

**目标**：完成给排水管线族两个类 `TCH_PIPE`（`TDbPipe`，arch-s3 15）与 `TCH_PIPEFITTING`（`TDbPipeFitting`，arch-s3 35）的「RE 规格 → 解码器 → overlay/侧车/支持矩阵/View 点亮 → 合成 + 标本来样断言」闭环（静态矩阵 27 → 29）。本 dispatch（4a）只做这两类；`TCH_PIPEVALVE`/`TCH_FLANGE`/`TCH_DOUBLELINEPIPE` 留给后续 4b。

**范围内**：
- `TDbPipe::dwgInFields @0x1c0ba580`（`tch_pipewire.arx` SHA `9c76830b…`）legacy ver=5（AC1018 内联 ANSI 串）容器结构化解码：`TEntityBase::DwgInFields` 公共头 + `TDbPipePrototype::dwgInFields @0x1c182350`（ownVer∈{0,1} legacy）+ `TDbPipe` 自身 legacy `pipeVer==2` 字段；2D 中心线 = Start→End 直线开放折线（`GetHideCurve @0x1c0af920` / `DrawHorPipe2d @0x1c0a8010` 水平直线分支）。
- `TDbPipeFitting::dwgInFields @0x1c0d2990`：`TEntityBase` 公共头 + `TDbPipeNode::dwgInFields @0x1c178740`（nodeVer∈{0,1}、`+0x150`、接口列表 `TPipeInterface::DwgInFields @0x1c177170`）+ `TDbPipeFitting` 自身 ownVer∈{0,1} legacy 定位点；2D = 定位点标记（`ExplodeOrDraw2d @0x1c0cfbd0` 的 `+0x150==0` 分支 `AcDbPoint`）。
- 进入 `TchOverlay.Pipes` / `TchOverlay.PipeFittings`、侧车加性 `pipes` / `pipeFittings`、`TchSupportMatrix`（静态 29 条）、`TchSessionSupportMatrix`、`TchRenderItems`。

**范围外 / 残余**：
- 非零 bulge 弧管（`GetHideCurve` 弧支路）、竖直管（`IsVertical @0x1c008260 == 1` → `DrawVerPipe2d @0x1c0a9f10`）、`+0x338`/`+0x340` 非零端点裁剪、spec-fitting 邻居裁剪（`GetPipeHidedLen`，句柄流软指针）、3D 管道：fail-closed / 未重建。
- `TDbPipeFitting::ExplodeOrDraw2d` 的 `+0x150==1` 按接口方向绘制短垂线分支（依赖运行期 `PScale`）：无标本 → fail-closed。
- 实体字段驱动的 `SPEC_FITING` / `SHOW_SPEC_FITTING` / `DrawSpecFitting`、linked pipe canal：无标本 → fail-closed（非空 `TEntityFields` 一律拒绝）。
- 标签文本（`IsDrawLabel @0x1c007fc0` = `+0x270` bool；`DrawLabelText`）、流向箭头（`DrawPipeFlow`，依赖运行期 PS 配置 `ShowPipelineFlow`）、断裂/箭头/标注框/3D：披露或未重建。
- 线宽渲染：`DrawHorPipe2d` 按运行期 PS 配置（`TDbPsConfig` bit0 默认 `TDefaultCfg::GetDefaultValue(2,false)`）决定单线曲线或按 `PScale × +0x2f0` 设宽多段线；中心线几何一致，线宽/线型不重建（运行期配置不在载荷内）。
- 句柄流（`TextBytes`/`HandleBytes` 中 soft/hard pointer 引用）不消费：`PIPE_ARROW_LAYERID`、`+0x1b0/+0x1c0` 邻接管件指针、接口 softptr、`+0x258/+0x260` 硬指针等不解析；`GetHideCurve` 邻居 spec-fitting 裁剪因此不重建。
- 类字节末尾剩余位（pipe 141 bit、pipefitting 44–68 bit）不消费——与既有 legacy 类（EFitting 190 bit 尾）一致，属 `dwgInFields` 未读尾部。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_PIPE | 解出 | TCH_PIPEFITTING | 解出 | overlay.Pipes / PipeFittings |
|---|---|---|---|---|---|---|
| arch-s1 | — | 0 | — | 0 | — | 0 / 0 |
| arch-s2 | — | 0 | — | 0 | — | 0 / 0 |
| arch-s3 | AC1018 legacy ver=5（内联串） | 15 | 15 | 35 | 35 | 15 / 35 |
| elec-tdbe-01 | — | 0 | — | 0 | — | 0 / 0 |
| elec-tdbe-02 | — | 0 | — | 0 | — | 0 / 0 |
| 合计 | — | **15** | **15（100%）** | **35** | **35（100%）** | **15 / 35** |

**样本表**（`TchPipeSpecimenTests` / `TchPipeFittingSpecimenTests` 逐项断言）：

| 标本 | handle | 类 | 关键值 |
|---|---|---|---|
| arch-s3 | 1826 | TCH_PIPE | Start(-400.02404105496174, -499.98397854917266) → End(-270.0240429623192, -499.9891867843364)；标签点(-335.016027945326, -299.98658409727955)；d8=50；Radius 0.5 / Dn 25 / PipeWeight 0.6 |
| arch-s3 | 1723 | TCH_PIPE | Start(1200.0160303115845, -399.9519157409668) → End(1200.0108222961426, -269.95191764831543) |
| arch-s3 | 17D2 | TCH_PIPEFITTING | loc(0, 2^-33, 0)；1 接口 SysType=1；Dir(-1,0,0)；d8=100 |
| arch-s3 | 182F | TCH_PIPEFITTING | loc(-400.0480841985794, -1299.9839766417833, ≈-0)；1 接口 |
| arch-s3 | 1732 | TCH_PIPEFITTING | loc(1487.5098123550415, -200.19643211364746)；2 接口 SysType=9；Dir ≈(0,-1,0)/(1,0,0) |

**分布**：TCH_PIPE 15 例均 ver=5 / d8=50 / d10=0 / tbf=0 / 3 实体字段 / protoOwn=1 / SysType=1 / ModelType=0 / FlowDir=1 / Bulge=0 / b210=10 / d268=3.0 / DrawLabel=0 / pipeVer=2 / Radius 0.5 / Field2f8 0 / Dn 25 / Weight 0.6 / DnDimType 7 / DnLabel `dn` / Field338=Field340=0 / OldDimType=0 / DimText 空。TCH_PIPEFITTING 35 例均 ver=5 / d10=0 / tbf=0 / 0 实体字段 / nodeVer=1 / +0x150=0 / NodeLabel 空 / ownVer=1；d8 100×28、50×7；接口总数 36（34×1 + 1×2）；SysType 1×34、9×2；接口 (F18,F1C,F20) 恒 (1,0,0)。

## 2. RE 事实（REA/Ghidra 只读）

**模块归属**：`TCH_PIPE`/`TCH_PIPEFITTING` 类实现 `TDbPipe` / `TDbPipePrototype` / `TDbPipeNode` / `TDbPipeFitting` / `TPipeInterface` 位于 `C:\Tangent\TArchT20V10\sys22x64\tch_pipewire.arx`（SHA256 `9c76830bf8389ffc5e2048ffd0949d8efcf0294adcc10aba53aff4d62a93a90d`）；基类 `TEntityBase::DwgInFields @0x1c49bf40`、`TDbCurveEntity::dwgInFields @0x1c4a2f40`（`TDbEntity` 同名同体）仍在 `tch_kernal.arx`（SHA256 `0983e339…`）。

| 符号 | 地址 | 事实 |
| --- | --- | --- |
| `TDbPipe::dwgInFields` | `0x1c0ba580` | `TDbPipePrototype::dwgInFields` → byte pipeVer（<5 继续；≥5 → 0x12d）；<3 legacy：4×BitDouble + ushort(BitShort) + string + 2×BitDouble +（>1）BitDouble + string；后续 `PIPE_ARROW_LAYERID` 取实体字段；filer 状态 |
| `TDbPipe::dwgOutFields` | `0x1c0baa50` | 写版本：saveVer==6 → 1，<0x10 → 2（本解码器仅接受实测 2）；字段顺序同 read，`+0x2e0 * 100` 仅 saveVer==6 |
| `TDbPipePrototype::dwgInFields` | `0x1c182350` | `TDbCurveEntity::dwgInFields`（含 `TEntityBase` 头）→ byte ownVer（<2 legacy；>2 → 0x12d）；legacy：3×byte（+0x19c SysType / +0x198 ModelType / +0x1a0 FlowDir）→ 2×Point3d（Start/End）→ BitDouble bulge → string SysLabel → softptr(句柄流) → byte +0x1b8 → softptr(句柄流) → byte +0x1c8 → byte 列表计数(句柄流) → byte +0x210 → byte 列表计数(句柄流) → BitDouble +0x268 → Point3d +0x278 → 1-bit bool +0x270（IsDrawLabel）；非 0 缩放仅 `own==1` 时对 `+0x2e0/+0x2f8` 除以 100（仅旧 pipeVer，另一函数） |
| `TDbPipePrototype::dwgOutFields` | `0x1c182d60` | 写 ownVer（saveVer>0xf → 2，否则 1）；byte 经 `+0x160`；point 经 `+0x1b0`；double 经 `+400`；bool 经 `+0x170`；证实字段宽度顺序 |
| `TDbPipePrototype::GetFlowDir` / `SetFlowDir` | `0x1c083510` / `0x1c008590` | `+0x1a0`（FlowDirection） |
| `TDbPipePrototype::SetModelType` / `IsModel` | `0x1c0088d0` / `0x1c17e520` | `+0x198`（ModelType）；`IsModel = (+0x198 == 0)` |
| `TDbPipePrototype::SetSysType` | `0x1c008b20` | `+0x19c`（SysType） |
| `TDbPipePrototype::IsDrawLabel` | `0x1c007fc0` | `IsVertical==0 && +0x270 != 0` |
| `TDbPipePrototype::IsVertical` | `0x1c008260` | 曲线为直线且 `|Δx|<0.1 && |Δy|<0.1` → 1（竖直管，走 `DrawVerPipe2d`） |
| `TDbPipePrototype::IsHorizontal` | `0x1c008090` | `|Δz| < distSnap`（标本 Δz=0 → 水平） |
| `TDbPipe::GetRadius` / `GetDnDiameter` / `GetPipeWeight` | `0x1c011850` / `0x1c011530` / `0x1c011840` | `+0x2e0` / `+0x2e8` / `+0x2f0` |
| `TDbPipe::GetLabel` | `0x1c011580` | `+0x2d8`（DnLabel，标本 `dn`） |
| `TDbPipe::GetBreakWidth` | `0x1c0ac0c0` | 读 `TDbPsConfig +0x20`（默认 2.0）与 `+0x2f0`，乘 `PScale`（运行期配置） |
| `TDbPipe::GetHideCurve` | `0x1c0af920` | 克隆 `+0x150` TGGeLine，elevation 置 0；若 `\|+0x338\|>0.001 && \|+0x340\|>0.001` 走子段/弧裁剪；水平直线时按 `+0x1b0/+0x1c0` 邻接 `TDbPipeFitting`（`IsShowSpecFitting`、`GetPipeHidedLen > 0.001`）裁剪端点；标本 +0x338/+0x340=0 → 返回基础曲线 |
| `TDbPipe::ExplodeOrDraw2d` | `0x1c0aa740` | 长度 < 0.001 走零长度点/跳过；`IsVertical==0` → `DrawHorPipe2d`，否则 `DrawVerPipe2d`；`IsBoxVisible` 框；标签/流向箭头另行绘制 |
| `TDbPipe::DrawHorPipe2d` | `0x1c0a8010` | `GetHideCurve` 后按运行期 PS 配置（`pTVar11[0x29]`）决定保留单曲线或 `GetBrokenCurves`；`param_2`（PS 配置 bit0，缺省 `TDefaultCfg::GetDefaultValue(2,false)`）为 0 直接 `<<` 曲线，非 0 走 `FUN_1c0aa580`（曲线→Poly2D，`AcDbPolyline` 常量宽 = `PScale × +0x2f0`）；中心线一致，宽度/线型主**
| `TDbPipeFitting::dwgInFields` | `0x1c0d2990` | `TDbPipeNode::dwgInFields` → byte ownVer（>2 → 0x12d；<2 legacy 读 Point3d 到 +0x1a0；==2 走 TDReadItem 加密流）→ filer 状态 |
| `TDbPipeFitting::dwgOutFields` | `0x1c0d2a40` | 写 ownVer：saveVer>0xf → 2，否则 1；<0x10 写 Point3d(+0x1a0)（Point3d 经 `+0x1b0`） |
| `TDbPipeNode::dwgInFields` | `0x1c178740` | `TDbEntity::dwgInFields` → byte nodeVer（<2 legacy；≥2 → 0x12d）；legacy：byte +0x150 → 清接口表 → byte 接口数 → 循环 `TPipeInterface::DwgInFields`（虚调用）→ string +0x198 → filer 状态 |
| `TDbPipeNode::dwgOutFields` | `0x1c178980` | 写固定版本 1（`+0x160`）→ byte `this[0x150]` → byte 接口数 → 接口逐个写 → string `+0x198` |
| `TPipeInterface::DwgInFields` | `0x1c177170` | byte ifVer（<3 legacy；>4 → 0x12d）；legacy：4×byte（+8/+0x18/+0x1c/+0x20）→ string +0x28 → softptr +0x30（句柄流）→ Point3d +0x38 → Vector3d +0x50；若 `ifVer>1` 额外 string +0x10。观测 ifVer=1 |
| `TDbPipeFitting::ExplodeOrDraw2d` | `0x1c0cfbd0` | 实体字段 `SPEC_FITING` 非 0 → `DrawSpecFitting`；`IsLinkedPipeCanal` 分支；接口非空且 PS 配置过滤 `IsSystemShow(SysType)`；`*(int*)(+0x150)==1` 时按接口向量单位化 ×PScale 后画垂直于方向的短线段（`acutPolar(...,±π/2,PScale·0.5)`）；否则仅输出 `AcDbPoint(loc.x, loc.y, 0)`（颜色/图层同实体） |
| `TEntityBase::DwgInFields` | `0x1c49bf40`（kernal） | `ver=5`：byte ver → d8 → d10 → byte tbf（bit0/bit1 仅位标志，若置位读字节计数+句柄流软指针）→ TEntityFields；ver>5 才有 TDbXDataMap（ver=5 无 map） |

**数据流（实测 15+35）**：ClassBytes 起点 `ver=5` → `d8`（pipe 50 / fitting 100 或 50）→ `d10=0` → `tbf=0` → `TEntityFields`（pipe 3 项：`ARROW_COLOR`(ty5=256)、`PIPE_ARROW_LAYERID`(ty208 句柄流)、`TEXT_COLOR`(ty5=256)；fitting 0 项）。
- pipe 续：`protoOwn=1` → SysType=1 → ModelType=0 → FlowDir=1 → Start/End(3×BitDouble) → bulge=0 → string `""` → byte 0 → byte 0 → 计数 0 → byte 10 → 计数 0 → double 3.0 → labelPoint(3×BitDouble) → 1-bit 0 → `pipeVer=2` → 4×BitDouble(0.5, 0, 25, 0.6) → BitShort 7 → string `dn` → 2×BitDouble 0 → BitDouble 0 → string `""`；其后 141 bit 尾不消费。
- fitting 续：`nodeVer=1` → byte 0 → 接口数(1/2) → 每接口 ifVer=1 → 4×byte(1 或 9,1,0,0) → string `""` → softptr(句柄流) → Point3d → Vector3d → node string `""` → ownVer=1 → loc Point3d；其后 44–68 bit 尾不消费。

## 3. 实现设计

- **Core**：新增 `src/CadAgent.Core/Cad/Tarch/TchPipeDecoder.cs`（`TchPipeGeom` + `Decode`）：legacy ver=5，`ReadEntityFields` 公共头，`TDbPipePrototype` + `TDbPipe` legacy 字段逐位校验；2D `Centerline = [(StartX,StartY),(EndX,EndY)]` 开放 2 点折线；非零 bulge / 竖直 / `+0x338/+0x340` 非零 / 未观测版本与枚举 → null。
- **Core**：新增 `src/CadAgent.Core/Cad/Tarch/TchPipeFittingDecoder.cs`（`TchPipeFittingGeom` + `TchPipeFittingInterfaceGeom` + `Decode`）：legacy ver=5，`TEntityFields` 必须为 0；node/接口/ownVer legacy 字段逐位校验；`LocationMarker = [(LocX,LocY)]` 单点；`+0x150!=0` / 接口枚举越界 / 未知版本 → null。
- **Core 支持矩阵**：`TchSupportMatrix` 增 `TCH_PIPE`（`TchPipeDecoder`；Evidence=`1 有样标本 arch-s3 15/15（其余 4 标本 0；水平直线中心线开放折线）`）与 `TCH_PIPEFITTING`（`TchPipeFittingDecoder`；Evidence=`1 有样标本 arch-s3 35/35（其余 4 标本 0；定位点标记 1 点折线）`），27 → 29 条。
- **Data**：`TchOverlay.Pipes` / `TchOverlay.PipeFittings`（init 默认空；`IsEmpty` 覆盖）；`TchOverlayDecoder` 增 `TCH_PIPE` / `TCH_PIPEFITTING` 分支（pipe 1 条 2 点开放折线；fitting 1 条 1 点开放折线）；`TchOverlayStore` 侧车加性 `pipes` / `pipeFittings`（复用 `WallDto`；旧侧车缺省/null 为空，坏元素 fail-closed）；`TchSessionSupportMatrix.For` 计入 `Pipes` / `PipeFittings`。
- **View**：`TchRenderItems.Build` 追加 `AddGeometry(overlay.Pipes)` 与 `AddGeometry(overlay.PipeFittings)`（模型空间 open 折线，块内/纸面跳过，`<2` 点跳过——定位点标记 1 点不产出渲染图元，句柄 `tch:{handle}:{i}`，只读）。
- **侧车重建**：`DrawingSession` working 分支 `missingSupported` 泛化判定自动覆盖缺 `pipes`/`pipeFittings` 旧侧车。

## 4. 验收与测试

- **Core** `TchPipeDecoderTests`（18 方法 / 63 执行例）：内联串正向（字段/中心线/样本坐标）、文本流 + 非空串 + DrawLabel 正向、protoOwn=0 正向、非竖直边界（dx=0.2）正向；负向：null/空/截断（7 处）、ver（7 值）、tbf（1/2/3）、非有限 d8/d10（NaN/±Inf）、非法 entity field 类型 99、protoOwn 2/3/255、SysType 0/2/255、ModelType 1/2/255、FlowDir 0/2/255、Start/End 非有限（NaN/±Inf）、竖直/零长（4 组）、bulge 非零/NaN/±Inf、Flag1b8/1c8 非零、list1/list2 非零、Field210 0/9/11/255、Field268 0/负/NaN/Inf、label point 非有限、pipeVer 0/1/3/4/5/255、Radius/Field2f8/Dn/Weight 负/NaN/Inf、OldDimType 非有限、DnDimType 0/6/8/255、Field338/340 非零（±0.5）。
- **Core** `TchPipeFittingDecoderTests`（15 方法 / 43 执行例）：单接口内联正向（字段/定位点/接口）、2 接口 SysType=9 + ifVer=2 额外串 + 文本流 + ownVer=0/nodeVer=0 正向、0 接口正向；负向：null/空/截断（6 处）、ver（5 值）、tbf（1/2/3）、非有限 d8/d10、非零 entity fields、nodeVer 2/3/255、+0x150 非零、接口数 9/255、ifVer 3/4/5/255、F8 0/2/255、F18 0/2/255、F1C/F20 非零、接口点/方向非有限、ownVer 2/3/255、loc 非有限。
- **Core** `TchSupportMatrixTests`：+2 Theory 行（含大小写/空白），计数 27→29，重命名 `...WithTwentyNineLitEntriesAndEvidence`，Evidence 断言 15/15、35/35。
- **Data** `TchPipeSpecimenTests`（2 例）：arch-s3 15/15（内联串、字段常量、样本 1826/1723 坐标、overlay 15 条 2 点开放折线）；零分母 arch-s1/arch-s2/elec-tdbe-01/elec-tdbe-02 无载荷无 overlay 记录。
- **Data** `TchPipeFittingSpecimenTests`（2 例）：arch-s3 35/35（内联串、字段常量、d8 28/7 分布、接口 36 条、SysType 34/2、样本 17D2/182F/1732、overlay 35 条 1 点折线）；零分母 4 标本无载荷无记录。
- **Data** `TchOverlayStoreTests`：`SaveThenLoad_RoundTripsPipesAndPipeFittings`、`Load_OldSidecarWithoutPipesAndPipeFittings_LoadsEmpty`、`Load_SidecarWithBadPipeElement_FailClosed`（bad dxfClass 与 null points 两形态）。
- **Data** `TchSessionSupportMatrixTests`：计数 27→29，空 overlay 显式 `TCH_PIPE`/`TCH_PIPEFITTING` false，`For_PipeOverlay_LightsOnlyPipe`、`For_PipeFittingOverlay_LightsOnlyPipeFitting`。
- **View** `TchRenderItemsTests.Build_PipeInjectedAsLockedOpenPolyline_PipeFittingRenderAnchorCrossMarkers_BlockScopedSkipped`。
- 全量门禁见 §8 closure。

## 5. fail-closed 允许位 / 子集与拒绝分支

| 字段 | 允许子集 | 拒绝分支（任一即返回 null）及负向用例 |
| --- | --- | --- |
| pipe ver | ==5 | 0/4/6/9/10/11/255（`Decode_UnsupportedVersion_FailClosed`） |
| fitting ver | ==5 | 0/4/6/7/255（`Decode_UnsupportedVersion_FailClosed`） |
| tbf | ==0 | 1/2/3（`Decode_TbfFlags_FailClosed`） |
| d8/d10 | 有限 | NaN/±Inf（`Decode_NonFiniteHeaderDoubles_FailClosed`） |
| EntityFields（pipe） | 合法类型表（`ReadEntityFields`） | 未知类型 99（`Decode_InvalidEntityFieldType_FailClosed`） |
| EntityFields（fitting） | count==0 | 非零计数（`Decode_NonZeroEntityFields_FailClosed`） |
| protoOwn（pipe） | 0/1 | 2/3/255（`Decode_PrototypeVersionUnsupported_FailClosed`） |
| SysType / ModelType / FlowDir（pipe） | 1 / 0 / 1（观测子集） | 0 或 2 或 255 等（`Decode_SysTypeUnsupported_FailClosed` 等 3 个） |
| Start/End | 有限 | NaN/±Inf（`Decode_NonFinitePoints_FailClosed`） |
| 竖直/零长（pipe） | `\|Δx\|≥0.1 或 \|Δy\|≥0.1` | 4 组（`Decode_VerticalOrZeroLength_FailClosed`） |
| bulge（pipe） | `\|bulge\|≤1e-12` | 0.5/-1/NaN/Inf（`Decode_BulgeNonZeroOrNonFinite_FailClosed`） |
| Flag1b8 / Flag1c8（pipe） | ==0 | 1（`Decode_ConnectionFlagsNonZero_FailClosed`） |
| 软指针列表计数（pipe 两处） | ==0 | 1（`Decode_SoftPointerListsNonZero_FailClosed`） |
| Field210（pipe） | ==10（观测子集，语义未确认） | 0/9/11/255（`Decode_Field210Unobserved_FailClosed`） |
| Field268（pipe） | 有限且 >0 | 0/-1/NaN/Inf（`Decode_Field268Bad_FailClosed`） |
| label point（pipe） | 有限 | NaN/±Inf（`Decode_LabelPointNonFinite_FailClosed`） |
| pipeVer | ==2（仅观测 legacy） | 0/1/3/4/5/255（`Decode_PipeVersionUnsupported_FailClosed`） |
| Radius/Field2f8/Dn/PipeWeight | 有限且 ≥0 | 负/NaN/Inf（`Decode_DimensionsBad_FailClosed`） |
| DnDimType | ==7（观测子集） | 0/6/8/255（`Decode_DnDimTypeUnobserved_FailClosed`） |
| Field338/Field340 | `\|v\|≤1e-3`（0） | ±0.5（`Decode_TrimFieldsNonZero_FailClosed`） |
| OldDimType | 有限 | NaN/±Inf（`Decode_OldDimTypeNonFinite_FailClosed`） |
| nodeVer（fitting） | 0/1 | 2/3/255（`Decode_NodeVersionUnsupported_FailClosed`） |
| +0x150（fitting） | ==0 | 1（`Decode_NodeFlag150NonZero_FailClosed`） |
| 接口数 | 0..8 | 9/255（`Decode_InterfaceCountTooLarge_FailClosed`） |
| ifVer | 0/1/2（>1 额外串） | 3/4/5/255（`Decode_InterfaceVersionUnsupported_FailClosed`） |
| 接口 F8/F18/F1C/F20 | ∈{1,9} / 1 / 0 / 0（观测子集） | 其余（`Decode_InterfaceSysTypeUnobserved_FailClosed` 等 3 个） |
| 接口 Point/Dir | 有限 | NaN/±Inf（`Decode_InterfacePointOrDirNonFinite_FailClosed`） |
| ownVer（fitting） | 0/1（legacy） | 2（加密流）/3/255（`Decode_OwnVersionUnsupported_FailClosed`） |
| 定位点 loc | 有限 | NaN/±Inf（`Decode_LocationNonFinite_FailClosed`） |

## 6. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchPipeDecoder` / `TchPipeGeom` | 新增 Core 解码器与模型（legacy ver5；水平直线中心线 2 点开放折线） |
| `TchPipeFittingDecoder` / `TchPipeFittingGeom` / `TchPipeFittingInterfaceGeom` | 新增 Core 解码器与模型（legacy ver5；定位点标记 1 点折线） |
| `TchOverlay` | 新增 `Pipes`、`PipeFittings`（init 默认空；`IsEmpty` 覆盖） |
| `TchOverlayDecoder` | `TCH_PIPE` 进 `Pipes`；`TCH_PIPEFITTING` 进 `PipeFittings`（不进 Walls/Texts 等） |
| `TchOverlayStore` | `tch-overlay.json` 加性字段 `pipes`、`pipeFittings`；旧侧车缺省/null 为空；坏元素 fail-closed |
| `TchSupportMatrix` | 新增 `TCH_PIPE`、`TCH_PIPEFITTING` 登记项（静态矩阵 27 → 29 条） |
| `TchSessionSupportMatrix` | `Pipes`、`PipeFittings` 计入产物 |
| `TchRenderItems` | 模型空间管线中心线渲染为只读开放折线 `tch:{handle}:{i}`；管件 1 点定位标记按 `<2` 点规则跳过；块内/纸面不渲染 |
| 侧车旧数据 | 缺 `pipes`/`pipeFittings` 自动源重建（泛化 missingSupported） |

## 7. 披露（未重建）

- 非零 bulge 弧管、竖直管（`DrawVerPipe2d`）、`+0x338/+0x340` 端点裁剪、邻近 spec-fitting 裁剪（句柄流软指针）：fail-closed / 不重建。
- 管件 `+0x150==1` 接口方向垂直短线分支（依赖运行期 `PScale`）、`SPEC_FITING`/`SHOW_SPEC_FITTING`、linked pipe canal：fail-closed。
- 标签文本（`+0x270` 为 1 时 `DrawLabelText`）、流向箭头（`DrawPipeFlow`，运行期 PS 配置）、箭头/断裂/标注框符号、3D、run-time 线宽（`PScale × PipeWeight`）与线型：披露，不重建；标本 `+0x270=0`。
- 实体字段（pipe 的 3 字段值）只校验类型不消费；`PIPE_SYSTEM_NAME`/`PIPE_THICK`/`INSULATE_THICK` 等可选字段语义披露。
- SysType(1)/ModelType(0)/FlowDir(1)/Field210(10)/DnDimType(7)/接口字段组仅接受观测子集；`+0x1b8/+0x1c8` 语义未确认仅接受 0。
- 句柄流（`HandleBytes`）不解析；`PIPE_ARROW_LAYERID`、接口/原型/管件/管道的 soft/hard pointer 值不暴露。
- 类字节尾部残余位不消费（同既有 legacy 类）。
- 标本中管件与管道的 z 坐标固定为极小数（-2.021457112696408e-39 ≈ 0）或 0.0（`2^-33` 极小值见于部分管件定位点）；按原值解码并披露，不归一化。

## 8. Closure（2026-12-31 实测）

- **交付**：`TchPipeDecoder`、`TchPipeFittingDecoder`（legacy ver5 内联/文本流串路 + 全字段校验 + 中心线/定位点重建）；`TchOverlay.Pipes`/`PipeFittings`、侧车 `pipes`/`pipeFittings`、静态/会话矩阵点亮（27→29）、View 管线折线渲染；负向用例覆盖全部 fail-closed 分支。
- **标本实测**：arch-s3 TCH_PIPE 15/15、TCH_PIPEFITTING 35/35；arch-s1/s2、elec-tdbe-01/02 零分母。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5559 通过 / 0 失败 / 47 跳过**（11 项目全绿：Core 1457、Data 1888/6 skip、View 932/3 skip、Cli 615/14 skip、Adapters.Acad 209/24 skip、Adapters.Zwcad 16、Acceptance 194、Llm 43、TArchBridge 76、Report 31、PerfBaseline 98；基线 47 跳过不变；较 Task 3 的 5441 新增 118 例）。
- **残余**：同 §7。
