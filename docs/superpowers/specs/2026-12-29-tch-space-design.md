# TCH 剩余类解码与点亮补齐 · Batch 17：TCH_SPACE 设计 spec

**日期**：2026-12-29　**状态**：已实现（closure 见 §6）　**前置**：Batch 16（TCH_CURTAIN_WALL，提交 `906ab1f`；父 spec `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`）

## 0. 目标与范围

**目标**：完成几何类 `TCH_SPACE`（`TDbSpace`）的「RE 规格 → 解码器 → 房间边界几何 → overlay/矩阵点亮 → 渲染折线 → 单测 + 5 标本来样断言」闭环；沿用 `TCH_OPENING`/`TCH_COLUMN`/`TCH_CURTAIN_WALL` 的 overlay/侧车/渲染/矩阵接线模式。

**范围内**：`TDbSpace` 两容器结构化解码（legacy V5/V6 内联、V8/V10 加密文本流）；type/Location/字符串/10+3+5 doubles/AreaType/displayFlags/AreaRatio 等字段解析校验；`GetPathPoly` 主边界（`TGGePoly2D` +0x1d0）与 `GetHoleNum` 孔列表（+0x260）`ReadPoly2D` 读取、flags 闭合语义与 bulge 弧 16 段细分；入 `TchOverlay.Spaces`；静态/会话支持矩阵点亮；矩阵 19→20；View 模型空间边界闭合折线渲染；5 标本全量断言与样本表。

**范围外**：
- 房间文本标注渲染（Str170/Str178/Str360/Str410/Str420、TextHeight 等已解码校验保留在 `TchSpaceGeom`，不渲染未钉住的对齐/字高语义）；
- 房间填充/图案（hatch）绘制与面积文字重算；
- 孔布尔扣除（`GetSubtractPolyByHoles`）：孔以独立闭合折线保留/渲染，不做布尔差集；
- 幕墙/墙边界联动、3D 房间体（Has3D）、引出线/关联实体指针（硬/软指针走句柄流忽略）；
- legacy own 1..3（旧版无文本字段分支，标本未出现，fail-closed；own≥8 属加密流路径）；legacy 容器 own 8/9 与 stream 容器 own<8 fail-closed；
- 剩余几何类（`TCH_EQUIPMENT`/`TCH_RUPTURE`/`TCH_SLAB` 等）留后续批次。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_SPACE 实例 | 解出 | 边界入 overlay | 空间/备注 |
|---|---|---|---|---|---|
| arch-s1 | AC1027 V10 加密流（ver=10/ver18=0x11，own=8/own18=0x11） | 10 | 10 | 10 | 全模型空间；外边界顶点数 4×3 / 6×3 / 7×1 / 8×1 / 15×1 / 47×1；2 条含 bulge 弧；无孔 |
| arch-s2 | — | 0 | — | 0 | |
| arch-s3 | AC1018 V5 legacy（ver=5，own=5） | 128 | 128 | 128 | mode=2 114 条 + mode=0 14 条（block: 类空间，不渲染）；外边界顶点数 3×3 / 4×96 / 5×1 / 6×22 / 7×1 / 8×3 / 12×1 / 16×1；9 条含 bulge 弧；无孔 |
| elec-tdbe-01 | — | 0 | — | 0 | |
| elec-tdbe-02 | — | 0 | — | 0 | |
| 合计 | — | **138** | **138（100%）** | **138** | 模型空间 124 + 块 14 |

全部标本外边界 `flags=1`（闭合）、无孔（holes=0）；`Str360="SOLID"`、`Str410="ROOM"`、`Str420=""`、`AreaType=0`、`u368=256`、`TextHeight` 流式 5.0 / legacy 3.5、`AreaRatio` 无 0x40 位时为 1.0（arch-s3 4B70 `displayFlags=0x10` → 1.0）。legacy own 6/7 的孔块、own 7 末尾 double、stream own 9 额外字段、arc bulge 共 11 条真实弧、`displayFlags&0x40→0.5`、字段/XData/异常输入由合成单测覆盖。

## 2. RE 规格

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10，SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0。
`TDbSpace::dwgInFields`（`0x1c31fe90`）；`GetPathPoly`（`0x1c31cfc0`，副本 `this+0x1d0`）；`GetHoleNum`（`0x1c080490`，`this+0x260` 列表）；`GetSubtractPolyByHoles`（`0x1c31d150`）；`GetText`（`0x1c31d250`）；`GetType`（`0x1c082260`，+0x35c AreaType）；`GetSndName`（`0x1c081990`，+0x410）；`GetTrdName`（`0x1c082200`，+0x420）；`GetAreaRatio`（`0x1c07edd0`，+0x428）；`IsBalcony`（`0x1c0838f0`，+0x2a8 bit4）；`FUN_1c00cdc0` 即 `filer+0xc0` 读字符串。

### 2.1 继承与容器

`classBytes` 起于 `TEntityBase`（同 Batch 14/15/16）：

- **legacy 容器**（TEntityBase ver 1..6；AC1018；标本 ver=5）：ver u8 → ver>1 d8 BitDouble → ver>2 d10 BitDouble → ver>3 tbf u8（&1/&2 各跟 1 字节计数，须为 0）→ ver>4 fieldCnt + `TEntityFields`（内联串）→ ver>5 `TDBXDATAMAP_BLOCK_BEGIN_`…（内联串）。
- **V8/V10 加密流**（TEntityBase ver=10/11；AC1027；标本 ver=10）：ver u8 + ver18 u8（0x11=V8 / 0x12=V10）；文本流 GUID1 明文 `{...}`，layout=guid[4]*100+guid[16]*10+guid[30]；`d8/d10/tbf` 加密标量（tbf 0..3，&1/&2 各再消费 1 标量）；fieldCnt/BitShort 类型（101→文本流明文串、200→主流 BitDouble）；XDataMap；GUID2 明文 + layout2 加密标量（须有限 0..255）。

### 2.2 legacy own 4..7（标本 own=5；own<4 或 >7 fail-closed）

```
own 闸 u8（4..7）
type（+0x150）BitShort
location（+0x158）Point3d 3×BitDouble（标准 X,Y,Z）
str170 / str178：2×内联串（ReadInlineAnsi）
+0x180..+0x1c8：10×BitDouble
outer（+0x1d0）：ReadPoly2D（flags u8；count BitShort 3..1024；每顶点 raw x,y + BitDouble bulge）
displayFlags（+0x2a8）u8
（own>=4 恒走 own>=3 样式块）硬指针忽略；+0x2b8/+0x2c0/+0x2c8 3×BitDouble；nSoft u8 计数（软指针忽略）
5×BitDouble（+0x320..+0x340）
str348 / str350：2×内联串
f358（+0x358）BitLong（须 0..int.Max）
areaType（+0x35c）char u8（按有符号字节存）
str360：内联串
u368（+0x368）BitShort（须 0..0xFFFF）
+0x378/+0x380：2×BitDouble
f408（+0x408）u8
str410：内联串
n1 / n2：2×BitLong 计数（软指针忽略；须 0..int.Max）
if own>5：孔数 BitShort（0..1024）；循环 ReadPoly2D 主流；+0x2a0 BitDouble
if own==7：硬指针忽略；+0x2d8 BitDouble
AreaRatio（+0x428）= (displayFlags&0x40)!=0 ? 0.5 : 1.0
```

### 2.3 V8/V10 加密流 own 8..9（标本 own=8 own18=0x11；own<8 或 >=10 fail-closed）

```
own 闸 u8（8..9）；own18 u8 须 0x11/0x12；Keys(own18, layout)
type / displayFlags / f358 / areaType / u368 / f408 / n1 / n2 / nSoft / 各类 doubles：文本流加密标量
location（+0x158）：主流 3×BitDouble 流序 (a,b,c)→世界 (X=c, Y=a, Z=b)
str170 / str178 / str348 / str350 / str360 / str410：文本流明文 UTF-16 串
outer（+0x1d0）：主流 ReadPoly2D
（displayFlags 后）硬指针忽略；+0x2b8/+0x2c0/+0x2c8 3 标量；nSoft 标量（软指针忽略）
5×标量（+0x320..+0x340）
f358 标量；areaType 标量（-128..127）；str360 明文串；u368 标量（0..65535）
硬指针忽略；+0x378/+0x380 2 标量；f408 标量；str410 明文串
n1 / n2 标量计数（软指针忽略）
孔数标量（0..1024）；循环 ReadPoly2D 主流；+0x2a0 标量；+0x2d8 标量（+0x2d0 硬指针忽略）
if own>8：f419 标量（0..255）；str420 明文串；AreaRatio 标量
else：AreaRatio = (displayFlags&0x40)!=0 ? 0.5 : 1.0
```

### 2.4 几何、渲染与 fail-closed

- **几何**：`ReadPoly2D` 即 `TGGePoly2D`；`flags bit0=1` 为闭合；顶点保留 `TchSpaceVertex(X,Y,Bulge)`；轮廓由 `TchPointScan.TessellateOutline(outline, 16)` 细分；要求顶点数 3..1024、坐标/bulge 有限、open 时末点 bulge=0、轮廓 ≥3 点且全有限。
- **overlay**：成功解码 → `TchGeomRecord(Handle=十六进制, DxfClass="TCH_SPACE", Layer, Space, [主边界折线, 孔折线...])` 入 `TchOverlay.Spaces`；不混入 Walls/Openings/Columns/CurtainWalls。
- **渲染**：View 经 `TchRenderItems.AddGeometry` 渲染模型空间（`Space==null`）闭合折线（`Closed=flags bit0`、`Locked=true`、句柄 `tch:{handle}:{i}`、层色沿用 `LayerColor`）；块内/纸面跳过；<2 点跳过。
- **fail-closed**：容器版本/own 闸/加密头 guid/layout2/字段类型/cOwn 范围/字符串缺失/坐标与数值非有限/标量越界（type 0..FFFF、displayFlags 0..255、nSoft 0..255、f358 0..int.Max、areaType -128..127、u368 0..FFFF、f408 0..255、n1/n2 0..int.Max、孔数 0..1024、own9 areaRatio 有限）/Poly2D 顶点数 3..1024 与 open 末 bulge/截断 → 返回 null（不猜不抛）。
- **矩阵**：`TchSupportMatrix` 新增 `TCH_SPACE` 登记（19→20）；`TchSessionSupportMatrix.For` 额外要求 `TchOverlay.Spaces` 有产物；旧侧车缺 `spaces` 由 working 分支泛化 missingSupported 源重建补齐。

### 2.5 样本表

| 标本 | handle | type | location (X,Y,Z) | 文本（Str170/Str178/Str410） | displayFlags/AreaRatio/TextHeight | 边界 |
|---|---|---|---|---|---|---|
| arch-s1 | 51B | 164 | 106425.133, 170848.177, 0（流式 (c,a,b) 映射） | 1044 / 面积 / ROOM | 21 / 1.0 / 5.0 | 6 顶点闭合，首点 (107073.86, 171507.94)，0 孔 |
| arch-s1 | 2F29 | 43247 | 106095.28, 176486.86, 0 | 1001 / 面积 / ROOM | 21 / 1.0 / 5.0 | 47 顶点闭合 |
| arch-s3 | 17C0 | 32882 | 12603.301, -290773.825, 0（legacy 直读） | 1019 / 房间 / ROOM | 0 / 1.0 / 3.5 | 6 顶点闭合，首点 (17599.69, -284700.31)，0 孔 |
| arch-s3 | 4AAF | 22655 | 82759.50, 104641.91, 0 | 1026 / 房间 / ROOM | 0 / 1.0 / 3.5 | 6 顶点闭合，1 个非 0 bulge → 轮廓 >6 点 |
| arch-s3 | 4B70 | 20172 | 80209.29, 708178.88, 0 | 1070 / 面积 / ROOM | 0x10 / 1.0 / 3.5 | 6 顶点闭合，1 个非 0 bulge |

**异常/边界披露**：
- arch-s3 共 14 条 `EntityMode=0` 记录（如 1070 等）无模型空间归属，`TchSpaceOwnership` 标注为 `block:...` → 保留在 overlay 供矩阵点亮但不渲染。
- 全部标本 `Holes=0`；`ReadPoly2D` 孔分支（legacy own>5 / stream 孔数标量）与主边界同布局，合成单测验证（own6 两孔、own7 孔+末尾 double、stream 孔）。
- arch-s1/s3 含 bulge 弧的边界分别为 2/9 条（共 11 条），经 16 段 tessellation 输出轮廓点数大于顶点数；其余为纯折线。
- 流式 `TextHeight=5.0`、legacy `TextHeight=3.5` 为源图存储字段差异；位置/对齐语义未用于渲染。

## 3. 实现设计

- **Core**：新增 `src/CadAgent.Core/Cad/Tarch/TchSpaceDecoder.cs`（纯函数、零 I/O）：`TchSpaceVertex`/`TchSpacePoly`/`TchSpaceGeom` record；`Decode(main, textStream) → TchSpaceGeom?`；legacy V1..6 own4..7 + V8/V10 加密流 own8..9；`ReadPoly2D` + TessellateOutline(16)；fail-closed。
- **Core 支持矩阵**：`TchSupportMatrix` 增 `TCH_SPACE` 条目（Decoder=`TchSpaceDecoder`，Evidence=2 有样标本 138/138），19→20 条。
- **Data**：`TchOverlay` 增 `Spaces`（init 默认空，`IsEmpty` 含 `Spaces.Count==0`）；`TchOverlayDecoder` 增 `TCH_SPACE` 分支（主边界+孔折线入 `Spaces`）；`TchOverlayStore` 侧车加性字段 `spaces`（复用 `WallDto`；缺省/null 兼容为空；坏元素 fail-closed Empty）；`TchSessionSupportMatrix.For` 计入 `Spaces`。
- **View**：`TchRenderItems.Build` 依次注入 `Walls`、`Openings`、`Columns`、`CurtainWalls`、`Spaces`。
- **侧车重建**：`DrawingSession` working 分支 missingSupported 泛化覆盖（旧侧车缺 `spaces` 自动源重建）。

## 4. 验收与测试

- **Core** `TchSpaceDecoderTests`（22 例）：legacy V5 own5 全字段/闭合边界、displayFlags 0x40→0.5、bulge 弧细分、open 末 bulge 拒绝、own6 两孔、own7 孔+末尾 double、own4 无孔块、V6 fields+XData、版本/own/未知字段拒绝、非有限/坏 poly/孔数越界/截断；stream V10 own8 全字段与世界映射、0x40→0.5、V8 keys、own9 额外字段与显式 AreaRatio、own18 混用、孔、bulge 弧、fields 101/200+XData、容器/own/guid/layout2/未知字段/XData/标量越界/非有限/坏 poly/截断拒绝。
- **Core 矩阵** `TchSupportMatrixTests`：`TCH_SPACE` 大小写/空白 → true；20 条登记含 `TchSpaceDecoder`/`138/138`。
- **Data** `TchSpaceSpecimenTests`：arch-s1 10/10（全模型、顶点数分布、bulge 2、51B 样本）、arch-s3 128/128（114 模型+14 块、顶点数分布、bulge 9、17C0/1038/1070 样本）、arch-s2/elec-01/elec-02 零分母；`TchSyntheticPayloads.SpaceV5` + `TchOverlayDecoderTests` 3 例（入 Spaces 不混其余几何、块/纸空间、坏几何跳过保留邻）；`TchOverlayStoreTests`（spaces 往返、旧侧车缺字段、显式 null、坏元素 5 种 fail-closed）；`TchSessionSupportMatrixTests`（Space 独占点亮、墙/幕墙 overlay 不放行）；`TchOverlaySourceRebuildTests`（arch-s1 缺 spaces 源重建 10 条）。
- **View**：`TchRenderItemsTests` 新增 space 边界渲染（闭合/只读/层/块内/纸面/单点折线跳过）；`TchSupportMatrixLightUpTests` elec-01 无 TCH_SPACE 实例，计数与 notes 不变且全套通过。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchSpaceDecoder` | 新增 Core 解码器（legacy V1..6 own4..7 + V8/V10 加密流 own8..9；主边界+孔 ReadPoly2D；16 段 bulge 细分） |
| `TchOverlay` | 新增 `Spaces`（init 默认空；`IsEmpty` 覆盖） |
| `TchOverlayDecoder` | `TCH_SPACE` 进 `Spaces`（不进 Walls/Openings/Columns/CurtainWalls/Texts） |
| `TchOverlayStore` | `tch-overlay.json` 加性字段 `spaces`；旧侧车缺省/null 为空；坏元素 fail-closed |
| `TchSupportMatrix` | 新增 `TCH_SPACE` 登记项（静态矩阵 19→20 条） |
| `TchSessionSupportMatrix` | `Spaces` 计入产物 |
| `TchRenderItems` | 模型空间 space 边界渲染为只读闭合折线 `tch:{handle}:0`（孔依次 `:1`..）；块内/纸面不渲染 |
| 侧车旧数据 | 缺 spaces 自动源重建（泛化 missingSupported） |

## 6. Closure（2026-12-29 实测）

- **Batch 17 交付**：`TchSpaceDecoder`（TDbSpace legacy own4..7 + V8/V10 own8..9；主边界+孔 ReadPoly2D + 16 段 bulge 细分；fail-closed）；边界入 `TchOverlay.Spaces`；`TchOverlayStore` 加性 `spaces`；静态矩阵 19→20 与会话矩阵计入；View 模型空间闭合折线渲染；旧侧车缺 spaces 源重建。
- **标本实测**：2 有样标本 **138/138** 解出（arch-s1 10、arch-s3 128；arch-s2/elec-tdbe-01/elec-tdbe-02 0）；arch-s3 114 模型 + 14 块（mode=0）不渲染；arch-s1 全 10 模型渲染。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5138 通过 / 0 失败 / 47 跳过**（11 项目全绿：Core 1119、Data 1816、View 921、Cli 615、Acad 209、Zwcad 16、Acceptance 194、PerfBaseline 98、TArchBridge 76、Llm 43、Report 31）；临时探针已删。
- **审查**：合并前按流程派 ISTQB 审查本分支全量 diff（push/合并逐次授权，本提交仅本地）。
- **未决/后续**：房间文本渲染、孔布尔差集、填充图案/面积重算、3D、legacy own1..3、其余几何类（TCH_EQUIPMENT/TCH_RUPTURE/TCH_SLAB 等）。
