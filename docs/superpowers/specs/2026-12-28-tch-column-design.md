# TCH 剩余类解码与点亮补齐 · Batch 15：TCH_COLUMN 设计 spec

**日期**：2026-12-28　**状态**：已实现（closure 见 §6）　**前置**：Batch 14（TCH_OPENING，提交 `5aef96c`，基于 main `7d98967`；父 spec `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`）

## 0. 目标与范围

**目标**：完成几何类 `TCH_COLUMN`（TDbColumn / TColumnData）的「RE 规格 → 解码器 → 截面轮廓几何 → overlay/矩阵点亮 → 渲染折线 → 单测 + 5 标本来样断言」闭环；沿用 `TCH_OPENING` 的 overlay/侧车/渲染/矩阵接线模式。

**范围内**：`TDbColumn` 两容器结构化解码（legacy V5/V6 内联、V8/V10 加密文本流）；insert/elevation/shape/material/flag/list 计数/insulateThick/thickness/str330/str338/d3c8 解析；`TchExport2::ReadPoly2D` 截面轮廓（`TGGePoly2D` this+0x200）读取与闭合 flag、bulge 弧细分；轮廓入 `TchOverlay.Columns`（与 Walls/Openings 分离）；静态/会话支持矩阵点亮；支持矩阵 17→18 条；View 渲染模型空间闭合折线；5 标本全量断言与样本表。

**范围外**：
- 柱标签文本（flag bit3 的 label/labelPos/textHeight）本批只解码保留在模型中，不渲染（字号/对齐语义未被 RE 完全钉住，避免伪造）；
- 柱与关联墙的布尔合并外轮廓（`GetColSurFacePoly2D` 的 insulate/布尔分支）、insulateThick 偏移语义；
- 块内柱渲染（arch-s3 205 条 OwnerBlockHandle 块内列保留在 overlay 供矩阵点亮，不渲染）；
- 3D 柱体、截面 shape 语义展开（仅解码保留 shape 枚举 0..8，渲染按轮廓折线）；
- legacy own<4（旧 flag 来自 XData `_GetColumnFlag`，ClassBytes 无此信息，fail-closed 拒绝）；own>6 的 legacy 变体 fail-closed；
- 剩余几何类（`TCH_CURTAIN_WALL`/`TCH_SLAB` 等）留后续批次。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_COLUMN 实例 | 解出 | 轮廓入 overlay | 空间/备注 |
|---|---|---|---|---|---|
| arch-s1 | AC1027 V10 加密流（ver=10/ver18=0x11，own=8/own18=0x11） | 46 | 46 | 46 | 46 模型空间；shape 全 1（矩形）；poly 全 4 点闭合 |
| arch-s2 | — | 0 | — | 0 | |
| arch-s3 | AC1018 V5 legacy（ver=5/own=6） | 214 | 214 | 214 | 9 模型空间 + 205 块内；shape 全 0；poly 全 4 点闭合 |
| elec-tdbe-01 | AC1018 V6 legacy（ver=6/own=6） | 18 | 18 | 18 | 18 模型空间；shape 全 0；poly 点数 10×3 / 6×9 / 8×6 |
| elec-tdbe-02 | — | 0 | — | 0 | |
| 合计 | — | **278** | **278（100%）** | **278** | 模型空间 73 + 块内 205 |

全量标本中 `flag` 恒 0（label 分支未出现）、`bulge` 恒 0、`shape` 仅 0/1、`outlineFlags` 恒 1（闭合）。label/open 折线/bulge 弧/shape 8/own 7·9 仅在合成单测覆盖。

## 2. RE 规格

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10，SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0。
`TDbColumn::dwgInFields`（V10 `0x1c0f4710`）；`TchExport2::ReadPoly2D`（`0x1c4d76b0`）；`TColumnData` 基址 full+0x1d8：`GetLocation` +0（full+0x1d8）、`GetElevation` +0x10（full+0x1f0）、shape +0x20（+0x1f8）、material +0x24（+0x1fc）、`GetOutlinePoly` +0x28（+0x200，`GetColSurFacePoly2D` 默认直接复制该多边形）、关联墙列表 +0xd0（+0x290）、insulateThick +0x2d0、insulateLayer +0x2d8、label +0x2f0、labelPos +0x2f8、textStyle +0x310、layerText +0x318、textHeight +0x320、thickness +0x328、str330 +0x330、str338 +0x338、d3c8 +0x3c8、flag +0x2e0。

### 2.1 继承与容器

`classBytes` 起于 `TEntityBase`（继承 `TDbCurveEntity`），先读 `TEntityBase` 公共层（同 Batch 14 `TCH_OPENING`）：

- **legacy 容器**（TEntityBase ver<7；AC1018）：ver u8 → ver>1 d8 BitDouble → ver>2 d10 BitDouble → ver>3 tbf u8（&1/&2 各跟 1 字节计数，须为 0）→ ver>4 fieldCnt BitLong + `TEntityFields`（内联串）→ ver>5 `TDBXDATAMAP_BLOCK_BEGIN_`…（内联串）。
- **V8/V10 加密流**（TEntityBase ver≥9；AC1027；标本 ver=10）：ver u8 + ver18 u8（0x11=V8 / 0x12=V10）；文本流 GUID1 明文 `{...}`，layout=guid[4]*100+guid[16]*10+guid[30]；`d8/d10/tbf` 为加密标量（tbf 须 0..3，&1/&2 各再消费 1 个标量计数；标本 tbf=3）；fieldCnt/BitShort 类型（101→文本流明文串、200→主流 BitDouble）；XDataMap；GUID2 明文 + layout2 加密标量（须 0..255 的整数）。
- **own 版本闸**：legacy 分支读 own u8 须 4..6；stream 分支读 own u8 须 7..9，随后读自己的 own ver18 u8 须 0x11/0x12（own 后续标量使用 own18 的密钥与 GUID1 的 layout；标本 legacy own=6 / stream own=8+own18=0x11）。

### 2.2 own 层字段序

**legacy own（u8 4..6；own<4 fail-closed，own>6 fail-closed）**：

```
insert 3×BitDouble（标准 X,Y,Z）
ReadPoly2D：flags u8；count BitShort（须 2..64）
            每顶点 raw Point2d(x,y) + BitDouble bulge
elevation BitDouble
shape u8（须 0..8：0异形/1矩形/2圆形/3正八/4正六/5正三/6正五/7正十二/8工字）
list1 计数 u8（关联墙/岛壁软指针句柄流忽略，不占主流位）
material u8
flag BitShort（须 0..0xFFFF）；硬指针 this+0x2e8 走句柄流忽略
if (flag>>3)&1（IsLabelEnabled）：
    label 串（有文本流时文本流 UTF-16，否则内联 ANSI）
    labelPos raw Point2d(x,y)（直接写 +0x2f8/+0x300，不交换）
    两个硬指针 +0x310/+0x318 走句柄流忽略
    textHeight BitDouble（+0x320）
if own>4：list2 计数 u8（软指针句柄流忽略）
if own>5：insulateThick BitDouble（+0x2d0）；硬指针 +0x2d8 走句柄流忽略
```

own=4 时 list2/insulate 默认 0；own=5 时 insulate 默认 0；legacy 新路 thickness/str330/str338/d3c8 默认 0/""/""/0。

**V8/V10 加密路 own（u8 7..9；own18 u8 0x11/0x12）**：

```
insert 3×BitDouble 主流流序 (a,b,c) → 世界 (X=c, Y=a, Z=b)
ReadPoly2D 主流（flags u8；count BitShort 2..64；raw x,y + BitDouble bulge）
elevation / shape / list1 / material / flag：文本流加密标量（shape 0..8、list1 0..255、material 0..255、flag 0..0xFFFF）
硬/软指针走独立句柄流（不占主流位）
if (flag>>3)&1：
    label：文本流明文 UTF-16 串
    labelPos：主流 raw Point2d，TDReadItem(Point2d) 新路交换 → 世界 (X=rawY, Y=rawX)
    两个硬指针走句柄流忽略
    textHeight：文本流加密标量
list2 计数：文本流加密标量（0..255）
insulateThick：文本流加密标量
if own>7：
    thickness：文本流加密标量（+0x328）
    str330 / str338：文本流明文 UTF-16 串（+0x330/+0x338）
if own>8：
    d3c8：文本流加密标量（+0x3c8）
```

### 2.3 轮廓与闭合语义

- `ReadPoly2D` 即 `TGGePoly2D`（this+0x200）；`flags` 存 `TGGePoly2D+0x48`，`IsClosed = flags & 1`；
- 顶点列表保留原始 `TchColumnVertex(X, Y, Bulge)`；轮廓折线由 `TchPointScan.TessellateOutline(outline, 16)` 按 bulge 弧细分生成（标本 bulge 恒 0，故点数=顶点数）；
- fail-closed：count<2 或 >64、非有限坐标/bulge、open（flags bit0=0）且末点 bulge≠0、2 点且两 bulge 均 0（退化直线）→ `null`；Tessellate 结果 <2 点或非有限 → `null`。

### 2.4 渲染语义与样本表

- **渲染产物**：每个成功解码的 column 产 1 条 `TchGeomRecord(Handle=十六进制, DxfClass="TCH_COLUMN", Layer, Space, [截面轮廓折线])` 入 `TchOverlay.Columns`；View 经 `TchRenderItems.AddGeometry` 渲染为 `RenderKind.Polyline`（`Closed=true`、`Locked=true`、句柄 `tch:{handle}:0`、层色沿用 `TchRenderItems.LayerColor`）；仅模型空间（`Space==null`）渲染，块内（arch-s3 205 条）与纸面跳过（保留在 overlay 供矩阵点亮）；小于 2 点折线跳过。
- **不渲染**：柱标签文本（label/labelPos/textHeight 保留在 `TchColumnGeom` 模型）；关联墙外轮廓布尔合并/insulate 偏移不做。
- **矩阵**：`TchSupportMatrix` 新增 `TCH_COLUMN` 登记（17→18 条）；`TchSessionSupportMatrix` 额外要求 `TchOverlay.Columns` 中有产物；旧侧车缺 `columns` 由 working 分支泛化 missingSupported 源重建补齐。
- **样本表**：

| 标本 | handle | insert (X,Y,Z) | elevation | shape/material | 轮廓顶点 | 空间/备注 |
|---|---|---|---|---|---|---|
| arch-s1 | 1169 | -42781.688, 71657.940, 0 | 3000 | 1 / 60 | (-43131.688,71307.940) → (-42431.688,71307.940) → (-42431.688,72007.940) → (-43131.688,72007.940) | model；thickness=84.91597036752302 |
| arch-s3 | 160D | 40550.032, 349199.683, 0 | 3000 | 0 / 60 | (40799.919,349049.683) → (40799.919,349349.683) → (40300.145,349349.683) → (40300.145,349049.683) | model |
| elec-01 | 101B9F2 | -107148.761, 232120.652, 0 | 3000 | 0 / 60 | 8 点 L 形：(-107248.761,231795.652) → (-107348.761,231795.652) → (-107348.761,231395.652) → (-106948.761,231395.652) → (-106948.761,231795.652) → (-107048.761,231795.652) → (-107048.761,233495.652) → (-107248.761,233495.652) | model；insulate=80.08 |

**异常值披露**：arch-s1 stream 46 条中 8 条 `thickness`（+0x328）非 0，分别为 `84.91597036752302`、`7.0729E-12`、`59140.75015013179`、`73190.31580972954`、`-9.780994117855625E+91`、`-8.971623130267014E+197`、`-1.8040685468689605E+111`、`-1.2559136718106486E+299`。核对证据：① `TDbColumn::dwgInFields`（0x1c0f4710）stream 支路 own>7 明确为 `TDReadItem(this+0x328)` 后跟两条明文串 +0x330/+0x338，`SetThickness` 写 +0x328；② 原始文本流 token 解密后直接得到上述十进制数（非解析错位产物），8 条与其余 38 条读完后文本流剩余位均为 24 bits、str330/str338 均为空；③ 判定为源图中真实存储的异常字段值。处理：只校验 `double.IsFinite`（非有限拒绝），原值保留在 `TchColumnGeom.Thickness` 供核查，不用于轮廓/渲染（若连带拒绝会丢失 8 条有效截面轮廓）。

## 3. 实现设计

- **Core**：新增 `src/CadAgent.Core/Cad/Tarch/TchColumnDecoder.cs`（纯函数、零 I/O）：`TchColumnVertex`、`TchColumnGeom` record；`Decode(main, textStream) → TchColumnGeom?`；legacy V5/V6 + V8/V10 加密流；非有限/非法范围/未知字段类型/截断/own 越界/退化轮廓一律 null（fail-closed）。
- **Core 支持矩阵**：`TchSupportMatrix` 增 `TCH_COLUMN` 条目（Decoder=`TchColumnDecoder`，Evidence=3 有样标本 278/278），17→18 条。
- **Data**：`TchOverlay` 增 `Columns`（init 默认空，`IsEmpty` 含 `Columns.Count==0`）；`TchOverlayDecoder` 增 `TCH_COLUMN` 分支（`TchColumnDecoder.Decode` 非 null → 闭合折线 `TchGeomRecord` 入 `Columns`）；`TchOverlayStore` 侧车加性字段 `columns`（复用 `WallDto`；缺省/null 兼容为空；坏元素 fail-closed Empty）；`TchSessionSupportMatrix.For` 计入 `Columns`。
- **View**：`TchRenderItems.Build` 依次注入 `Walls`、`Openings`、`Columns`（同句柄/闭合/只读/层色/空间语义）。
- **侧车重建**：`DrawingSession` working 分支 missingSupported 泛化已覆盖（旧侧车缺 `columns` 自动源重建）。

## 4. 验收与测试

- **Core** `TchColumnDecoderTests`（28 例）：legacy V5 own6 全字段与矩形轮廓、V6 内联字段+XData+tbf=3、own4/own5 默认值、label 分支内联与文本流串、开放折线、2 点 bulge 弧细分、2 点无 bulge/open 末点 bulge 拒绝、own 3/7/8 拒绝、shape 0/8/9 边界、flag 0x8000 边界、count 1/65 边界、非有限/截断/未知字段类型拒绝；stream V10/V8 own8、own7 默认、own9 d3c8、label 分支 labelPos 轴交换、bulge/open 折线、容器/own/tbf/guid/layout2 拒绝、未知字段与范围拒绝、字段 101/200+XData 对齐、流尾截断拒绝。
- **Core 矩阵** `TchSupportMatrixTests`：`TCH_COLUMN` 大小写/空白 → true；18 条登记含 `TchColumnDecoder`/`278/278`。
- **Data** `TchColumnSpecimenTests`：arch-s1 46/46（全模型、shape 1、4 点闭合、thickness 非 0=8 且全有限）、arch-s3 214/214（9 模型 + 205 块内、shape 0）、elec-01 18/18（全模型，10/6/8 点分布）、arch-s2/elec-02 零分母；3 标本样例行与轮廓断言。`TchSyntheticPayloads.ColumnV5` + `TchOverlayDecoderTests` 3 例（入 Columns 不混 Walls/Openings、块/纸空间、坏 shape/退化几何跳过保留邻）。`TchOverlayStoreTests`（columns 往返、旧侧车缺 columns、显式 null、坏元素 5 种 fail-closed）。`TchSessionSupportMatrixTests`（`For_ColumnOverlay_LightsOnlyColumn`、空/墙/门窗 overlay 不放行 TCH_COLUMN）。`TchOverlaySourceRebuildTests`（缺 columns 源重建 18 条）。
- **View**：`TchRenderItemsTests` 新增 column 渲染（闭合/只读/层/块内/纸面/单点折线跳过）；`TchSupportMatrixLightUpTests` elec-01 更新为 194 已支持 / 11 未解析、折线图元 60→78（含 `tch:101B9F2:0` 闭合 8 点）、notes 含 `TCH_COLUMN 18`、二次打开经侧车同 78。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchColumnDecoder` | 新增 Core 解码器（legacy V5/V6 + V8/V10 加密流；ReadPoly2D 截面轮廓+bulge 细分） |
| `TchOverlay` | 新增 `Columns`（init 默认空；`IsEmpty` 覆盖） |
| `TchOverlayDecoder` | `TCH_COLUMN` 进 `Columns`（不进 `Walls`/`Openings`/`Texts`） |
| `TchOverlayStore` | `tch-overlay.json` 加性字段 `columns`；旧侧车缺省/null 为空；坏元素 fail-closed |
| `TchSupportMatrix` | 新增 `TCH_COLUMN` 登记项（静态矩阵 17→18 条） |
| `TchSessionSupportMatrix` | `Columns` 计入产物 |
| `TchRenderItems` | 模型空间 column 截面轮廓渲染为只读闭合折线 `tch:{handle}:0`；标签文本/块内/纸面不渲染 |
| 侧车旧数据 | 缺 columns 自动源重建（泛化 missingSupported） |

## 6. Closure（2026-12-28 实测）

- **Batch 15 交付**：`TchColumnDecoder`（legacy V5/V6 + V8/V10 加密流，own 7..9、ReadPoly2D、bulge 细分、fail-closed）；轮廓入 `TchOverlay.Columns`；`TchOverlayStore` 加性 `columns`；静态矩阵 17→18 与会话矩阵计入；View 闭合折线渲染；旧侧车缺 columns 源重建。
- **标本实测**：3 有样标本 **278/278** 解出（arch-s1 46、arch-s3 214、elec-tdbe-01 18；arch-s2/elec-tdbe-02 0）；arch-s3 205 条块内不渲染、其余 73 条模型空间入渲染（elec-01 渲染折线 40 墙 + 20 门窗 + 18 柱 = 78）。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5054 通过 / 0 失败 / 47 跳过**（11 项目全绿：Core 1064、Data 1789、View 919、Cli 615、Acad 209、Zwcad 16、Acceptance 194、PerfBaseline 98、TArchBridge 76、Llm 43、Report 31）；临时探针已删。
- **审查**：合并前按流程派 ISTQB 审查本分支全量 diff（push/合并逐次授权，本提交仅本地）。
- **未决/后续**：柱标签文本渲染、关联墙外轮廓布尔合并/insulate 偏移、块内柱渲染、3D 柱体、shape 语义展开、legacy own<4、其余几何类（TCH_CURTAIN_WALL/TCH_SLAB 等）。
