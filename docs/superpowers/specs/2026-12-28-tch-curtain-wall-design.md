# TCH 剩余类解码与点亮补齐 · Batch 16：TCH_CURTAIN_WALL 设计 spec

**日期**：2026-12-28　**状态**：已实现（closure 见 §6）　**前置**：Batch 15（TCH_COLUMN，提交 `d8b549b`；父 spec `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`）

## 0. 目标与范围

**目标**：完成几何类 `TCH_CURTAIN_WALL`（`TDbCurtainWall` 继承 `TDbWall`）的「RE 规格 → 解码器 → 墙基类中心线几何 → overlay/矩阵点亮 → 渲染折线 → 单测 + 5 标本来样断言」闭环；沿用 `TCH_OPENING`/`TCH_COLUMN` 的 overlay/侧车/渲染/矩阵接线模式。

**范围内**：`TDbCurtainWall` 两容器结构化解码（legacy V5/V6 内联、V8/V10 加密文本流）；`TDbWall` own 7..11 字节混淆 blob / own12 加密基类字段；`TDbCurtainWall` own 0..3（own1 flag bit7 修正；own<3 主流直读；own3 文本流加密标量）；colAlign/colU/colV/rowU/rowV/glazeDist/rowDist/rowNum/colNum 与条件行列数组解析校验；墙基类中心线 p1→p2 + bulge 弧 8 段采样；入 `TchOverlay.CurtainWalls`；静态/会话支持矩阵点亮；矩阵 18→19；View 模型空间开口折线渲染；5 标本全量断言与样本表。

**范围外**：
- 幕墙分格栅格/竖梃/横框几何渲染（row/col 列表与尺寸字段已解码校验保留在 `TchCurtainWallGeom`，不渲染未钉住的网格）；
- 墙基类 `flag&0x10` 的 extra Poly2D 几何保留（本批只消费/校验并跳过，非标本路径）；
- 幕墙 3D/材质/连接关系指针（硬/软指针走句柄流忽略）；
- legacy 容器 `cOwn>=3`（文本流路径仅见于加密流容器，legacy 容器 fail-closed；标本恒 cOwn=2）；
- 剩余几何类（`TCH_SLAB`/`TCH_RUPTURE`/`TCH_EQUIPMENT` 等）留后续批次。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_CURTAIN_WALL 实例 | 解出 | 中心线入 overlay | 空间/备注 |
|---|---|---|---|---|---|
| arch-s1 | AC1027 V10 加密流（ver=10/ver18=0x11，壁 own=12/own18=0x11，幕墙 cOwn=3/cOwn18=0x11） | 57 | 57 | 57 | 全模型空间；bulge 非 0 14 条（中心线 9 点）；flags 0x1810F 22 / 0x810F 27 / 0x850D 8 |
| arch-s2 | — | 0 | — | 0 | |
| arch-s3 | AC1018 V5 legacy（ver=5，壁 own=7，幕墙 cOwn=2） | 143 | 143 | 143 | mode=2 141 条 + mode=0 2 条（`block:?` 类块内记录，不渲染）；bulge 非 0 13 条；flags 0x18101 18 / 0x1810F 33 / 0x18501 59 / 0x18503 33 |
| elec-tdbe-01 | — | 0 | — | 0 | |
| elec-tdbe-02 | — | 0 | — | 0 | |
| 合计 | — | **200** | **200（100%）** | **200** | 模型空间 198 + 块 2 |

标本中 `rowNum` 恒 1、全部 `flag&0x100`（RowAverage）置位；arch-s1 `flag&0x10000`（ColAverage）由 flags 决定：0x1810F 22 条置位不读 col 数组，0x810F 27 + 0x850D 8 共 35 条未置位读 col 数组；arch-s3 全部 flag 含 0x10000 不读 col 数组。legacy own 8..11、壁 extra poly、`cOwn<3` 直读（legacy 已覆盖 cOwn=2）与流式 `cOwn<3`、`cOwn=1` flag 修正、`row/col` 分别条件、tbf/field/XData 分支由合成单测覆盖。

## 2. RE 规格

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10，SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0。
`TDbCurtainWall::dwgInFields`（V10 `0x1c25ef30`）；`TDbWall::dwgInFields`（V10 `0x1c1d6ce0`）；字段偏移：`TDbWall`: +0x158 startPoint / +0x170 endPoint / +0x1a0 flag / +0x1b0、+0x1b8、+0x1c0 / +0x19c / +0x198 / +0x1a8 / +0x1c8、+0x1d0、+0x1d8、+0x1e0 / +0x2f0 bool / +0x2f8 string / +0x300 / +0x308、+0x348、+0x240、+0x3c0 列表；`TDbCurtainWall`: +0x480 colAlign / +0x488 colU / +0x490 colV / +0x498 rowU / +0x4a0 rowV / +0x4a8 glazeDist / +0x4b0 rowDist / +0x4b8 rowNum / +0x4b9 colNum / +0x400 row values / +0x440 col values。

### 2.1 继承与容器

`classBytes` 起于 `TEntityBase`（同 Batch 14/15）：

- **legacy 容器**（TEntityBase ver 1..6；AC1018；标本 ver=5）：ver u8 → ver>1 d8 BitDouble → ver>2 d10 BitDouble → ver>3 tbf u8（&1/&2 各跟 1 字节计数，须为 0）→ ver>4 fieldCnt + `TEntityFields`（内联串）→ ver>5 `TDBXDATAMAP_BLOCK_BEGIN_`…（内联串）。
- **V8/V10 加密流**（TEntityBase ver=10/11；AC1027；标本 ver=10）：ver u8 + ver18 u8（0x11=V8 / 0x12=V10）；文本流 GUID1 明文 `{...}`，layout=guid[4]*100+guid[16]*10+guid[30]；`d8/d10/tbf` 加密标量（tbf 0..3，&1/&2 各再消费 1 标量）；fieldCnt/BitShort 类型（101→文本流明文串、200→主流 BitDouble）；XDataMap；GUID2 明文 + layout2 加密标量（须有限 0..255）。

### 2.2 TDbWall 基类 own 层

**legacy own（u8 7..11；标本 own=7；own<7 或 own=12 在本路径 fail-closed）**：

| own | blob 长度 | 头低 nibble | 变换 | 点映射（Start/End 来源） | 额外校验 |
|---|---|---|---|---|---|
| 7 | 0x55 | 0xA | swap nibbles + XOR key(blob[0]) | Start=+0x01, End=+0x19 | — |
| 8/9 | 0x55 | 0xB | 仅 XOR key | Start=+0x19, End=+0x01 | — |
| 10 | 0x55 | 0xA | swap + XOR | Start=+0x19, End=+0x01 | — |
| 11 | 0x59 | 0xD | swap + XOR | Start=+0x19, End=+0x01 | blob+0x55 int == flag+0xF |

每个点 3 个 double（X,Y,Z，小端）；bulge 在 blob+0x31；flag 在 blob+0x39（u32）。blob 后主流尾：

```
u8 +0x19c
if flag&0x10：TchExport2::ReadPoly2D 主流（flags u8 + count BitShort + 每顶点 raw x,y + BitDouble bulge；本批消费校验后跳过）
c308 计数 BitShort（软指针句柄流忽略）
style198 u8（own!=1）
c348 计数 u8（软指针句柄流忽略）
d1a8 / d1c8 / d1d0 / d1d8 / d1e0：5×BitDouble
c240 计数 u8（软指针句柄流忽略）
bool2f0：1 bit
s2f8：内联串（ReadInlineAnsi）
d300：BitDouble
if own>8：c3c0 计数 u8（软指针句柄流忽略）
6 软指针（blob 后）+ 4 硬指针 + 2 软指针 + 2 软指针走句柄流忽略
```

**V8/V10 加密流 own（标本 own=12+own18=0x11）**：

```
own 闸 u8 须 12
own18 u8 须 0x11/0x12；后续标量使用 Keys(own18, layout)
p1 3×BitDouble 主流流序 (a,b,c) → 世界 (X=c, Y=a, Z=b)
p2 3×BitDouble 同映射
bulge / flag / d1b0 / d1b8 / d1c0：文本流加密标量
style19c：文本流加密标量
if flag&0x10：ReadPoly2D 主流（跳过）
c308 / style198 / c348 / d1a8 / d1c8 / d1d0 / d1d8 / d1e0 / c240 / bool2f0：文本流加密标量
s2f8：文本流明文 UTF-16 串
d300 / c3c0：文本流加密标量
硬/软指针走句柄流忽略
```

### 2.3 TDbCurtainWall own 层

`TDbCurtainWall::dwgInFields` 先调用 `TDbWall::dwgInFields`，随后读 own 闸 u8（须 ≤3）：

- 若 own==1 且 `(flag & 0x80) != 0`：`flag = (flag & ~0x80) | 0x10000`；
- **own<3（legacy 标本 cOwn=2）主流直读**：
  ```
  colAlign u8
  colU / colV / rowU / rowV / glazeDist / rowDist：6×BitDouble
  rowNum u8；colNum u8
  if (flag & 0x100)==0 && rowNum!=0：rowNum×BitDouble（+0x400）
  if (flag & 0x10000)==0 && colNum!=0：colNum×BitDouble（+0x440）
  3 硬指针（句柄流忽略）
  ```
- **own==3（stream 标本 cOwn=3）文本流加密标量**：
  ```
  own18 u8 须 0x11/0x12；Keys(own18, layout)
  colAlign / colU / colV / rowU / rowV / glazeDist / rowDist / rowNum / colNum：加密标量
  条件行列数组同上，读加密标量
  3 硬指针忽略
  ```
- legacy 容器 cOwn>=3 fail-closed（文本流路径仅见加密流容器）；stream 容器 cOwn<3 走同一主流直读分支（合成单测覆盖）。

### 2.4 几何、渲染与 fail-closed

- **几何**：复用 `TchWallGeomDecoder.BuildCenterline(x1,y1,x2,y2,bulge)`（与 TCH_WALL 同公式：|bulge|>1e-12 且弦长>0 时 8 段圆弧采样 → 9 点，否则 2 点直线）；p1=中心线起点、p2=终点；SWAP 轴映射 `(a,b,c)→(X=c,Y=a,Z=b)`。
- **overlay**：成功解码 → `TchGeomRecord(Handle=十六进制, DxfClass="TCH_CURTAIN_WALL", Layer, Space, [TchGeomPolyline(Centerline, false)])` 入 `TchOverlay.CurtainWalls`；不混入 Walls/Openings/Columns。
- **渲染**：View 经 `TchRenderItems.AddGeometry` 渲染模型空间（`Space==null`）开口折线 `RenderKind.Polyline`、`Closed=false`、`Locked=true`、句柄 `tch:{handle}:0`、层色沿用 `LayerColor`；块内/纸面跳过；<2 点跳过。
- **fail-closed**：容器版本/own 闸/nibble/own11 tag/cOwn 越界/加密头 guid/layout2/字段类型/cOwn 条件不满足/坐标或尺寸非有限/标量越界（flag>int.Max、style198 0..255、c308 0..FFFF、bool 0..1、colAlign/rowNum/colNum/c3c0 0..255）/Poly2D count>1024 或非有限/截断 → 返回 null（不猜不抛）；`TchCurtainWallGeom` 保留中心线与全部幕墙字段供核查。
- **矩阵**：`TchSupportMatrix` 新增 `TCH_CURTAIN_WALL` 登记（18→19）；`TchSessionSupportMatrix.For` 额外要求 `TchOverlay.CurtainWalls` 有产物；旧侧车缺 `curtainWalls` 由 working 分支泛化 missingSupported 源重建补齐。

### 2.5 样本表

| 标本 | handle | Start (X,Y,Z) | End (X,Y,Z) | bulge | flag | 幕墙字段/备注 |
|---|---|---|---|---|---|---|
| arch-s1 | 1299 | -49431.6882416545, 62314.845009423836, 0 | -49231.68824165383, 62307.940237721676, 0 | 0.0690203040382151 | 0x1810F | 中心线 9 点；colU=100,colV=300,rowU=100,rowV=100,rowNum=1,colNum=1,row/col 组均空（平均位） |
| arch-s1 | 1E39 | 207242.23281732044, -136682.61193646863, 0 | 207242.23281732044, -142082.61193647, 0 | 0 | 0x850D | colV=200；colNum=11；col 数组 11 项（10×500+400）；rowNum=1 |
| arch-s3 | 23B | 84499.69267447176, 102599.6865133373, 0 | 84499.69267447176, 99199.6865133373, 0 | 0 | 0x1810F | 中心线 2 点；colU=colV=rowU=rowV=100；rowNum=1,colNum=1 |
| arch-s3 | 284 | 81049.69267447236, 39199.68651333702, 0 | 81049.69267447176, 43199.68651333702, 0 | 0 | 0x18503 | colNum=2 但 col average 置位 → col 数组空 |

**异常/边界披露**：
- arch-s3 有 2 条（handle `4965`、`4A33`）`EntityMode=0` 且无 OwnerBlockHandle，`TchSpaceOwnership` 标注为 `block:?` 类非模型空间 → 保留在 overlay 供矩阵点亮但不渲染（与既有 block/paper 语义一致）。
- arch-s1 57 条文本流/主流尾部均有未用尾位（remTr 18..24 bits、remMain 剩余位为字节填充/句柄流载体），与已解析字段无关；解析字段全量一致。
- arch-s1 flags 中 `0x810F`/`0x850D` 不含 ColAverage(0x10000)，读出 col 数组长度均等于 `colNum`（如 1E39 11 项、12A1 13 项）；`0x1810F` 含 ColAverage，数组为空，二者行为均与 RE 条件一致。
- legacy own 8..11 blob（反映射/nibble 变换/own11 tag 校验）、壁 `flag&0x10` Poly2D 跳过、`row/col` 两条件分离、`cOwn=1` flag 修正、tbf=3 / field 101/200 / XData 在真实标本中未出现，均由 `TchCurtainWallDecoderTests` 合成编码覆盖。

## 3. 实现设计

- **Core**：新增 `src/CadAgent.Core/Cad/Tarch/TchCurtainWallDecoder.cs`（纯函数、零 I/O）：`TchCurtainWallGeom` record；`Decode(main, textStream) → TchCurtainWallGeom?`；legacy V1..6 + V8/V10 加密流；复用 `TchWallGeomDecoder.BuildCenterline`（原墙几何行为不变）；fail-closed。
- **Core 支持矩阵**：`TchSupportMatrix` 增 `TCH_CURTAIN_WALL` 条目（Decoder=`TchCurtainWallDecoder`，Evidence=2 有样标本 200/200），18→19 条。
- **Data**：`TchOverlay` 增 `CurtainWalls`（init 默认空，`IsEmpty` 含 `CurtainWalls.Count==0`）；`TchOverlayDecoder` 增 `TCH_CURTAIN_WALL` 分支（非 null → 开口折线入 `CurtainWalls`）；`TchOverlayStore` 侧车加性字段 `curtainWalls`（复用 `WallDto`；缺省/null 兼容为空；坏元素 fail-closed Empty）；`TchSessionSupportMatrix.For` 计入 `CurtainWalls`。
- **View**：`TchRenderItems.Build` 依次注入 `Walls`、`Openings`、`Columns`、`CurtainWalls`（同句柄/开口/只读/层色/空间语义）。
- **侧车重建**：`DrawingSession` working 分支 missingSupported 泛化覆盖（旧侧车缺 `curtainWalls` 自动源重建）。

## 4. 验收与测试

- **Core** `TchCurtainWallDecoderTests`（29 例）：legacy V5 own7 全字段/直线、行列数组按 average 位条件读取（两个 bit 分别）、bulge 弧 9 点、V6 tbf=3+fields+XData、V4 无 fieldCnt、壁 flag&0x10 poly 跳过与 count>1024 拒绝、own 8/9/10 反映射+nibble 变换、own11 blob 0x59+tag 校验+c3c0、cOwn1 flag bit7 修正、bool 1 bit+非空内联串对齐、无效版本/own/nibble/cOwn/未知字段/非有限/截断拒绝；stream V10 全字段与世界映射、V8 keys 行列数组、own18 混用、average 位分别条件、poly 跳过、field 101/200+XData、cOwn2 直读、cOwn1 修正、bulge 弧、容器/own/guid/layout2/未知字段/XData/标量越界/非有限/截断拒绝。
- **Core 矩阵** `TchSupportMatrixTests`：`TCH_CURTAIN_WALL` 大小写/空白 → true；19 条登记含 `TchCurtainWallDecoder`/`200/200`。
- **Data** `TchCurtainWallSpecimenTests`：arch-s1 57/57（全模型、flags/colV/bulge 分布、col 数组按 average 位、1299 弧 9 点与 1E39 11 项列宽）、arch-s3 143/143（141 模型 + 2 块、flags/colNum 分布、23B/284 样本）、arch-s2/elec-01/elec-02 零分母；`TchSyntheticPayloads.CurtainWallV5` + `TchOverlayDecoderTests` 4 例（入 CurtainWalls 不混其余几何、bulge 弧、块/纸空间、坏载荷跳过保留邻）；`TchOverlayStoreTests`（curtainWalls 往返、旧侧车缺字段、显式 null、坏元素 5 种 fail-closed）；`TchSessionSupportMatrixTests`（`For_CurtainWallOverlay_LightsOnlyCurtainWall`、墙/柱 overlay 不放行）；`TchOverlaySourceRebuildTests`（arch-s1 缺 curtainWalls 源重建 57 条）。
- **View**：`TchRenderItemsTests` 新增 curtain wall 渲染（开口/只读/层/块内/纸面/单点折线跳过）；`TchSupportMatrixLightUpTests` elec-01 无幕墙实例，计数与 notes 不变（仍 194/11、78 折线）且全套通过。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchCurtainWallDecoder` | 新增 Core 解码器（legacy V1..6 + V8/V10 加密流；TDbWall 基类 + TDbCurtainWall 字段；中心线复用墙 bulge 采样） |
| `TchOverlay` | 新增 `CurtainWalls`（init 默认空；`IsEmpty` 覆盖） |
| `TchOverlayDecoder` | `TCH_CURTAIN_WALL` 进 `CurtainWalls`（不进 Walls/Openings/Columns/Texts） |
| `TchOverlayStore` | `tch-overlay.json` 加性字段 `curtainWalls`；旧侧车缺省/null 为空；坏元素 fail-closed |
| `TchSupportMatrix` | 新增 `TCH_CURTAIN_WALL` 登记项（静态矩阵 18→19 条） |
| `TchSessionSupportMatrix` | `CurtainWalls` 计入产物 |
| `TchRenderItems` | 模型空间 curtain wall 中心线渲染为只读开口折线 `tch:{handle}:0`；块内/纸面不渲染 |
| 侧车旧数据 | 缺 curtainWalls 自动源重建（泛化 missingSupported） |

## 6. Closure（2026-12-28 实测）

- **Batch 16 交付**：`TchCurtainWallDecoder`（TDbWall legacy own7..11 blob + V8/V10 own12 流式基类 + TDbCurtainWall own0..3；条件行列数组；中心线复用 `TchWallGeomDecoder.BuildCenterline`；fail-closed）；中心线入 `TchOverlay.CurtainWalls`；`TchOverlayStore` 加性 `curtainWalls`；静态矩阵 18→19 与会话矩阵计入；View 模型空间开口折线渲染；旧侧车缺 curtainWalls 源重建。
- **标本实测**：2 有样标本 **200/200** 解出（arch-s1 57、arch-s3 143；arch-s2/elec-tdbe-01/elec-tdbe-02 0）；arch-s3 141 模型 + 2 块（mode=0）不渲染；arch-s1 全 57 模型渲染。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5100 通过 / 0 失败 / 47 跳过**（11 项目全绿：Core 1095、Data 1803、View 920、Cli 615、Acad 209、Zwcad 16、Acceptance 194、PerfBaseline 98、TArchBridge 76、Llm 43、Report 31）；临时探针已删。
- **审查**：合并前按流程派 ISTQB 审查本分支全量 diff（push/合并逐次授权，本提交仅本地）。
- **未决/后续**：幕墙分格栅格/竖梃横框渲染、壁 extra Poly2D 保留、3D/材质/连接指针、legacy 容器 cOwn>=3、其余几何类（TCH_SLAB/TCH_RUPTURE/TCH_EQUIPMENT 等）。
