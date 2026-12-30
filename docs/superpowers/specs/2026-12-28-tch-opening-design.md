# TCH 剩余类解码与点亮补齐 · Batch 14：TCH_OPENING 设计 spec

**日期**：2026-12-28　**状态**：已实现（closure 见 §6）　**前置**：Batch 1–13（Batch 13 提交 `3cb49da`，分支 `feat/tch-opening` 基于 main `7d98967`）

## 0. 目标与范围

**目标**：完成首个几何类 `TCH_OPENING`（TDbOpening / TOpeningData）的「RE 规格 → 解码器 → 平面轮廓几何 → overlay/矩阵点亮 → 渲染折线 → 单测 + 5 标本来样断言」闭环。

**范围内**：`TDbOpening` 两容器结构化解码（legacy V5/V6 内联、V8/V10 加密文本流）；insert/width/thickness/height/rotation/quadrant/kind/d198/label/labelPos/flag1d8/4 双值/段计数/尾段/d210 解析；`TOpeningData::GetOutlinePoly` 线性支路 4 点闭合矩形轮廓重建；轮廓入 `TchOverlay.Openings`（与墙几何分离）；静态/会话支持矩阵点亮；支持矩阵 16→17 条；View 渲染模型空间闭合折线；5 标本全量断言与样本表。

**范围外**：
- 门窗编号文本（label/labelPos/d258）本批只解码保留在模型中，不渲染（字号/旋转/对齐语义未被 RE 完全钉住，避免伪造）；
- 链接墙厚度分支（`flag1d8` 低字节 bit1/链接墙路径：5 标本恒 0，且不解析墙链接对象）；
- 弧墙投影轮廓、3D 洞口几何（insert Z 已解码保留）；
- `kind==4`（XBayWindow 子对象结构无标本）与 `segCount!=0`（跨墙曲线段列表）fail-closed；
- 剩余几何类（`TCH_COLUMN`/`TCH_CURTAIN_WALL`/`TCH_SLAB` 等）留后续批次。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_OPENING 实例 | 解出 | 轮廓入 overlay | 空间/备注 |
|---|---|---|---|---|---|
| arch-s1 | AC1027 V8 加密流（ver=10/ver18=0x11） | 63 | 63 | 63 | 63 模型空间；kind 0:41 / 1:14 / 2:8 |
| arch-s2 | — | 0 | — | 0 | |
| arch-s3 | AC1018 V5 legacy（ver=5/own=4） | 265 | 265 | 265 | 261 模型空间 + 4 块内；kind 0:221 / 1:38 / 2:6 |
| elec-tdbe-01 | AC1018 V6 legacy 内联 XDataMap（ver=6/own=5） | 20 | 20 | 20 | 20 模型空间；kind 0:11 / 1:9 |
| elec-tdbe-02 | — | 0 | — | 0 | |
| 合计 | — | **348** | **348（100%）** | **348** | 模型空间 344 + 块内 4 |

全量标本中 `flag1d8` 低字节 bit1 恒 0、`segCount` 恒 0、`kind` 仅 0/1/2；`kind==4` 与 `segCount!=0` 仅在合成单测覆盖 fail-closed。

## 2. RE 规格

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10，SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0。
`TDbOpening::dwgInFields`（V10 `0x1c2d94e0`）；`TOpeningData` 起始 full+0x150，insert Point3d=+0x158/+0x160/+0x168，width +0x170、thickness +0x178、height +0x180、rotation +0x188、quadrant u8 +0x190、kind int(u8) +0x194、d198 +0x198、labelPos p1a0 +0x1a0、label +0x1b8、hardPtr +0x1c0/+0x1c8、softPtr +0x1d0、flag ushort +0x1d8、i208 +0x208、d258 +0x258、d2e0 +0x2e0、d300 +0x300、d308 +0x308、s350 +0x350、b352 +0x352、str358 +0x358、d360..d378 +0x360..+0x378、d210 +0x210。

### 2.1 继承与容器

`classBytes` 起于 `TEntityBase`（继承 `TDbCurveEntity`），先读 `TEntityBase` 公共层（同 Batch 1）：

- **legacy 容器**（TEntityBase ver<7；AC1018）：ver u8 → ver>1 d8 BitDouble → ver>2 d10 BitDouble → ver>3 tbf u8（&1/&2 各跟 1 字节计数，须为 0）→ ver>4 fieldCnt BitLong + `TEntityFields`（内联串）→ ver>5 `TDBXDATAMAP_BLOCK_BEGIN_`…（内联串，elec-01 内联 XDataMap）。
- **V8/V10 加密流**（TEntityBase ver≥9；AC1027）：ver u8 + ver18 u8（0x11=V8 / 0x12=V10）；文本流 GUID1 明文 `{...}`，layout=guid[4]*100+guid[16]*10+guid[30]（标本 GUID1 `{B57091A6-F071-40A1-90B5-CF05B09C431A}` → layout 0）；`d8/d10/tbf` 为加密标量（tbf&1/&2 各再消费 1 个标量计数）；fieldCnt/BitShort 类型（101→文本流明文串、200→主流 BitDouble）；XDataMap（BEGIN/END/key 明文，类型 3/5/8/0x4005..8/0x4009）；GUID2 明文 + layout2 加密标量（`{2143F26C-50DE-40D1-8DC1-33A8F24F5E74}`，标本 0）。

### 2.2 own 层字段序

**legacy own（u8，须 1..5；own=6 为加密路，legacy 容器无文本流 fail-closed）**：

```
insert 3×BitDouble（标准 X,Y,Z）
width / thickness / height / rotation：各 BitDouble
quadrant u8；kind u8；d198 BitDouble
label：内联串（去尾 NUL）
labelPos 3×BitDouble（X,Y,Z）
硬指针 +0x1c0/+0x1c8 与软指针 +0x1d0 走句柄流，不占主流位
flag1d8：own<2 → u8（位 0 置位则补 0x101）；own≥2 → BitShort
if (flag1d8&1)||kind==10：2×BitDouble（+0x1e0/+0x1e8）
kind==4 → fail-closed（XBayWindow 子对象无标本）
if kind∈{6,7,10}：1×BitDouble（+0x1f8）；if kind∈{6,10}：再 1×（+0x200）
if own≥2：
    4×BitDouble（d258/+0x258、d2e0/+0x2e0、d300/+0x300、d308/+0x308）
    segCount BitShort（须 0，非 0 fail-closed）
    if own>2：
        i208 BitLong；s350 BitShort；b352 1 bit；str358 内联串
        4×BitDouble（d360/+0x360、d368、d370、d378）
    if own>3：d210 BitDouble
own=1 时 d258/d2e0/d300/d308/i208/s350/b352/str358/d360..d378/d210 默认 0/false/""。
```

**V8/V10 加密路 own（主流 own 闸 u8 须 6；own ver18 u8 须 0x11/0x12，own 密钥用 GUID1 的 layout）**：

```
insert 3×BitDouble 主流流序 (a,b,c) → 世界 (X=c, Y=a, Z=b)
width / thickness / height / rotation / quadrant / kind / d198：文本流加密标量（时间序）
label：文本流明文 UTF-16 串
labelPos 3×BitDouble 主流流序 (a,b,c) → 世界 (X=c, Y=a, Z=b)
flag1d8：文本流加密标量（0..0xFFFF）
if (flag&&1)||kind==10：2 个文本流标量
kind==4 → fail-closed
if kind∈{6,7,10}：1 个文本流标量；if kind∈{6,10}：再 1 个
d258/d2e0/d300/d308：4 个文本流标量；segCount 标量（须 0）
i208/s350/b352：3 个文本流标量（i208 允许 32 位整数，b352 ∈ {0,1}）
str358：文本流明文串
d360/d368/d370/d378/d210：5 个文本流标量
```

### 2.3 轮廓公式（`TOpeningData::GetOutlinePoly` 线性支路）

`GetSection` 以 `param_3=0` 调用 → 半厚取存储厚度一半：

```
P = (insert.X, insert.Y)
A = polar(P, rotation, width/2)；B = polar(P, rotation+π, width/2)
h = thickness * 0.5
c1 = polar(A, rotation-π/2, h)；c2 = polar(A, rotation+π/2, h)
c3 = polar(B, rotation+π/2, h)；c4 = polar(B, rotation-π/2, h)
闭合 4 点折线 [c1, c2, c3, c4]（法向 nr = (sin rot, -cos rot)）
```

链接墙厚度分支（`GetWallThickness` 经墙链接）不实现；标本 `flag1d8` 低字节 bit1 恒 0。

### 2.4 渲染语义与样本表

- **渲染产物**：每个成功解码的 opening 产 1 条 `TchGeomRecord(Handle=十六进制, DxfClass="TCH_OPENING", Layer, Space, [闭合 4 点折线])` 入 `TchOverlay.Openings`；View 经 `TchRenderItems.AddGeometry` 渲染为 `RenderKind.Polyline`（`Closed=true`、`Locked=true`、句柄 `tch:{handle}:0`、层色沿用 `TchRenderItems.LayerColor`）；仅模型空间（`Space==null`）渲染，块内/纸面跳过（保留在 overlay 供矩阵点亮）；小于 2 点折线跳过。
- **不渲染**：门窗编号文本（label/labelPos/d258 保留在 `TchOpeningGeom` 模型，不伪造字号/旋转）。
- **矩阵**：`TchSupportMatrix` 新增 `TCH_OPENING` 登记（16→17 条）；`TchSessionSupportMatrix` 额外要求 `TchOverlay.Openings` 中有产物；旧侧车缺 `openings` 由 working 分支泛化 missingSupported 源重建补齐。
- **样本表**：

| 标本 | handle | 标签 | insert (X,Y,Z) | 宽/厚/高 | 旋转/quad/kind | 轮廓 4 点 (c1..c4) | 空间 |
|---|---|---|---|---|---|---|---|
| arch-s1 | 286 | C2705 | 100973.857, 290057.940, 900 | 2700/100/1500 | 0 / 3 / 1 | (102323.857,290007.940) → (102323.857,290107.940) → (99623.857,290107.940) → (99623.857,290007.940) | model |
| arch-s3 | 285 | FM甲1523 | 79299.693, 38249.687, 0 | 1500/100/2300 | 4.712389 / 0 / 0 | (79249.693,37499.687) → (79349.693,37499.687) → (79349.693,38999.687) → (79249.693,38999.687) | model |
| elec-01 | 101B6BF | "" | -145370.128, 252968.546, 0 | 1200/100/2100 | 4.712389 / 3 / 0 | (-145420.128,252368.546) → (-145320.128,252368.546) → (-145320.128,253568.546) → (-145420.128,253568.546) | model |

## 3. 实现设计

- **Core**：新增 `src/CadAgent.Core/Cad/Tarch/TchOpeningDecoder.cs`（纯函数、零 I/O）：`TchOpeningGeom` record（insert X/Y/Z、width/thickness/height/rotation、quadrant/kind/d198、label/labelPos、flag1d8、d258/d2e0/d300/d308、i208/s350/b352/str358、d360/d368/d370/d378/d210、Outline）；`Decode(main, textStream) → TchOpeningGeom?`；非有限/宽厚高≤0/非法取值/未知容器与字段类型/截断/own 越界/kind==4/segCount!=0 一律 null（fail-closed）。
- **Core 支持矩阵**：`TchSupportMatrix` 增 `TCH_OPENING` 条目（Decoder=`TchOpeningDecoder`，Evidence=3 有样标本 348/348），16→17 条。
- **Data**：`TchOverlay` 增 `Openings`（init 默认空，`IsEmpty` 含 `Openings.Count==0`）；`TchOverlayDecoder` 增 `TCH_OPENING` 分支（`TchOpeningDecoder.Decode` 非 null → 闭合折线 `TchGeomRecord` 入 `Openings`）；`TchOverlayStore` 侧车加性字段 `openings`（复用 `WallDto`；缺省/null 兼容为空；坏元素 fail-closed Empty；Handle/DxfClass 校验收紧为 `IsNullOrWhiteSpace`）；`TchSessionSupportMatrix.For` 计入 `Openings`。
- **View**：`TchRenderItems` 将墙渲染循环抽为 `AddGeometry`，`Build` 依次注入 `Walls` 与 `Openings`（同句柄/闭合/只读/层色/空间语义）。
- **侧车重建**：`DrawingSession` working 分支 missingSupported 泛化（静态已点亮但 persisted 会话矩阵未产出 → 源重建），旧侧车缺 `openings` 自动补齐。

## 4. 验收与测试

- **Core** `TchOpeningDecoderTests`（29 例）：legacy V5 own4 字段 101 + 轮廓、V6 own5 内联 XData/字段 200、全部已知字段类型（bool/char/uchar/short/int/嵌套 100/208/101/200）、own1 默认值与 flag bit0 提升 0x101、flag bit0 双值对齐、kind 6/7/10 条件值对齐、kind4 null、segCount=1 null、ver 0/7/8 null、own6 无流 null、未知字段类型 null、宽厚高/非有限 null、截断/null/空 null；V8 流 insert/labelPos 流序与轮廓、field200+XDataMap+tbf 计数+尾段对齐、V10 流、流 kind4/segCount/ver18 非法/缺文本流/ownGate/ownVer18/GUID/未知字段/截断 null。
- **Core 矩阵** `TchSupportMatrixTests`：`TCH_OPENING` 大小写/空白 → true；17 条登记含 `TchOpeningDecoder`/`348/348`。
- **Data** `TchOpeningSpecimenTests`：arch-s1 63/63（41/14/8）、arch-s3 265/265（261 模型 + 4 块内，221/38/6）、elec-01 20/20（全模型空间，11/9）、arch-s2/elec-02 零分母（payload 0 且 overlay.Openings 0）；3 标本样例行与轮廓断言。`TchSyntheticPayloads.OpeningV5` + `TchOverlayDecoderTests`（轮廓/块纸空间/坏几何跳过/条件值对齐 4 例）。`TchOverlayStoreTests`（openings 往返、旧侧车缺 openings/显式 null 兼容、坏元素 5 种 fail-closed）。`TchSessionSupportMatrixTests`（`For_OpeningOverlay_LightsOnlyOpening`、未点亮夹具改用 `TCH_SLAB`）。`TchOverlaySourceRebuildTests`（缺 openings 源重建 20 条）。夹具迁移：`GateDetectorTests`/`UnparsedCensusTests` 未解析几何类夹具改用 `TCH_SLAB`。
- **View**：`TchRenderItemsTests` 新增 opening 渲染（闭合/只读/层/块内跳过/单点折线跳过）；`TchSupportMatrixLightUpTests` elec-01 更新为 176 已支持 / 29 未解析、折线图元 40→60（含 `tch:101B6BF:0` 闭合）、notes 含 `TCH_OPENING 20`、二次打开经侧车同 60；`SupportMatrixNotesTests` 混合夹具改用 `TCH_SLAB`。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchOpeningDecoder` | 新增 Core 解码器（legacy V5/V6 + V8/V10 加密流；轮廓线性支路） |
| `TchOverlay` | 新增 `Openings`（init 默认空；`IsEmpty` 覆盖） |
| `TchOverlayDecoder` | `TCH_OPENING` 进 `Openings`（不进 `Walls`/`Texts`） |
| `TchOverlayStore` | `tch-overlay.json` 加性字段 `openings`；旧侧车缺省/null 为空；坏元素 fail-closed |
| `TchSupportMatrix` | 新增 `TCH_OPENING` 登记项（静态矩阵 16→17 条） |
| `TchSessionSupportMatrix` | `Openings` 计入产物 |
| `TchRenderItems` | 模型空间 opening 轮廓渲染为只读闭合折线 `tch:{handle}:0`；标签文本/块内/纸面不渲染 |
| 侧车旧数据 | 缺 openings 自动源重建（泛化 missingSupported） |

## 6. Closure（2026-12-28 实测）

- **Batch 14 交付**：`TchOpeningDecoder`（legacy V5/V6 + V8/V10 加密流，kind4/segCount!=0/未知字段/截断 fail-closed）；轮廓入 `TchOverlay.Openings`；`TchOverlayStore` 加性 `openings`；静态矩阵 16→17 与会话矩阵计入；View 闭合折线渲染；旧侧车缺 openings 源重建。
- **标本实测**：3 有样标本 **348/348** 解出（arch-s1 63、arch-s3 265、elec-tdbe-01 20；arch-s2/elec-tdbe-02 0）；arch-s3 4 条块内不渲染、其余 344 条模型空间入渲染（elec-01 渲染折线 40 墙 + 20 门窗 = 60）。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5011 通过 / 0 失败 / 47 跳过**（11 项目全绿：Core 1035、Data 1776、View 918、Cli 615、Acad 209、Zwcad 16、Acceptance 194、PerfBaseline 98、TArchBridge 76、Llm 43、Report 31）；临时探针已删。
- **审查**：合并前按流程派 ISTQB 审查本分支全量 diff（push/合并逐次授权，本提交仅本地）。
- **未决/后续**：门窗编号文本渲染（label/labelPos/d258）、链接墙厚度分支、弧墙投影轮廓、3D 洞口、kind4/XBayWindow 与跨墙段列表、其余几何类。
