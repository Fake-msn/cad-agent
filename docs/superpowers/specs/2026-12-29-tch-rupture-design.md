# TCH 剩余类解码与点亮补齐 · Batch 20：TCH_RUPTURE 设计 spec

**日期**：2026-12-29　**状态**：已实现（closure 见 §7）　**前置**：Batch 19（TCH_SPACE 配置/句柄/孔守卫，提交 `60668340`；父 spec `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`）

## 0. 目标与范围

**目标**：完成几何类 `TCH_RUPTURE`（`TDbSymbRupture` 折断符号）的「RE 规格 → 解码器 → 原生折断几何重建 → overlay/矩阵点亮 → 渲染折线 → 单测 + 5 标本来样断言」闭环；沿用 `TCH_OPENING`/`TCH_COLUMN`/`TCH_CURTAIN_WALL`/`TCH_SPACE` 的 overlay/侧车/渲染/矩阵接线模式。

**范围内**：`TDbSymbRupture` legacy V5/V6（own<2 直读）与 V8/V10 加密流（ver=10/11，own<2 或 own=2 + TDReadItem）结构化解码；`TDbSymbRupture::ExplodeOrDraw2d` + `FUN_1c35aa00` 原生几何重建（按 `RuptureNum` 等分，每段 6 点折断齿折线或短段直线）；入 `TchOverlay.Ruptures`；静态/会话支持矩阵点亮（20→21）；View 模型空间开放折线渲染；5 标本全量断言与样本表。

**范围外 / 残余**：
- legacy 容器（TEntityBase ver<7）下 `own==2` 的 TGDataEncrypt 路径无标本，fail-closed 返回 null（已披露；arch-s3 标本为 legacy own=1）。
- `own<2` 的 legacy/stream 直读分支已实现但 5 标本无样本，由合成单测覆盖。
- 3D/材质/连接指针（`tbf` 指针、句柄流）不解析；`tbf` 计数按原生存 offset（bit1 n+5 / bit2 n+3）校验后忽略指针字节。
- `IsValid` 的阈值常量 `TchGeLib::Tasd1hshd1dhsj123` 不硬编码；解码仅拒绝非有限坐标、零长度、零段数与非法范围。
- 其余几何类（`TCH_EQUIPMENT`/`TCH_RECTSTAIR`/`TCH_LINESTAIR`/`TCH_HANDRAIL`/`TCH_SLAB`/`TCH_CABLETRY`/`TCH_EFITTING`/`TCH_PIPE` 系列/`TCH_WATERTANK`/`TCH_BLOCK_INSERT`/`TCH_PATH_ARRAY`/`TCH_RECT`）留后续批次。

## 1. 分母（5 标本实测）

| 标本 | 容器 / 版本 | TCH_RUPTURE 实例 | 解出 | overlay.Ruptures | 空间/备注 |
|---|---|---|---|---|---|
| arch-s1 | AC1027 V8 加密流（TEntityBase ver=10、ver18=0x11、layout=0；own=2、own18=0x11） | 62 | 62 | 62 | 全模型空间（EntityMode=2）；RuptureNum=1、Scale=50；全部 6 点锯齿段；Layer=0xDEC |
| arch-s2 | — | 0 | — | 0 | |
| arch-s3 | AC1018 V5 legacy（ver=5、own=1） | 12 | 12 | 12 | 10 条模型空间 + 2 条块内（`148C`/`1494`，EntityMode=0/owner=0x147C）；RuptureNum=1；Scale 100/150/200 不等；全部 6 点锯齿段；Layer=0x2F9 |
| elec-tdbe-01 | — | 0 | — | 0 | |
| elec-tdbe-02 | — | 0 | — | 0 | |
| 合计 | — | **74** | **74（100%）** | **74** | 模型空间 72 + 块内 2 |

**样本表**：

| 标本 | handle | Start (X,Y) | End (X,Y) | Scale | Count | 几何 |
|---|---|---|---|---|---|---|
| arch-s1 | 1106 | (131323.16975539946, 19988.66774559277) | (144584.8098735494, 19988.667745592786) | 50 | 1 | 水平 6 点锯齿；e8=(137897.73981447442, 19988.66774559278)、d0=(137935.95668907237, 20093.66774559278)、a0=(137972.98535502114, 19883.66774559278)、b8=(138010.23981447442, 19988.66774559278) |
| arch-s1 | 110A | (130253.16975539943, 24892.66774559277) | (144584.8098735494, 24892.667745592786) | 50 | 1 | 水平 6 点锯齿 |
| arch-s3 | 1876 | (399.69267447182324, 356799.6865133373) | (7599.692674471834, 357599.6865133373) | 150 | 1 | 斜向 6 点锯齿 |
| arch-s3 | 148C | 块内（owner=0x147C） | — | — | 1 | 6 点锯齿；overlay 保留但 View 跳过渲染 |

## 2. RE 规格

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10，SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0。

### 2.1 解析（`TDbSymbRupture::dwgInFields` @0x1c379fd0）

`TDbCurveEntity::dwgInFields` @0x1c4a2f40 = `AcDbEntity::dwgInFields` + `TEntityBase::DwgInFields`（@0x1c49bf40，公共层同前批：legacy ver 2..6；stream ver 10/11 + ver18 0x11/0x12 + GUID1/layout + 加密 d8/d10/tbf + 指针计数 + TEntityFields(main) + XDataMap(main) + GUID2 + TEntityBase+0x120 加密字节（现有解码器称 layout2，校验 0..255））。

之后 own 层：

```
own = readUChar; if (own > 2) error 0x12d
if (own < 2):
    readPoint2d(object+0x150)   // 2 × raw double (x,y) from main
    readPoint2d(object+0x168)   // 2 × raw double (x,y) from main
    readUChar(object+0x180)     // ruptureNum from main (direct filer)
else: // own == 2
    own18 = readUChar           // main
    TDReadItem(own18, layout, filer, Point2d +0x150)
    TDReadItem(own18, layout, filer, Point2d +0x168)
    TDReadItem(own18, layout, filer, uchar +0x180)
```

- `layout` 来自 TEntityBase+0x108（由 GUID1 经 `Layout2Wcs` 得到；`TDbSymbRupture` 对象 `this` 为对象基址，`this+0x120` 即 TEntityBase+0x108）。
- `TgDataEncrypt::TDReadItem` 对 Point2d（@0x1c4ad9b0）：`mode>=0x11` 时调用 filer `vfunc 0x198` 读 **2 个 raw double**（主流；实测坐标值合理）；对 uchar（@0x1c4ad1d0）：`mode>=0x10` 时从 **文本流** 读加密字符串并经 `FUN_1c4ae310` 解密为整数（与 `TchSymbWithTextCodec.DecNext` 同口径）。
- 钥匙：`TchEncDim2Decoder.Keys(own18, layout)` → `(X,Y)`、`xor=X>>8&0xff`、`v10 = own18==0x12`；加密串为 `TchPayloadCodec.ReadUtf16String(tr)` 后 `TchEncDim2Decoder.Dec(s, Y, xor, v10)`。
- TEntityBase 的 `this+0x120` 加密 uchar 由 `Layer2Wcs` 后的文本流末尾值给出，与 `GUID2` 相邻；`own==2` 的坐标读取**不**使用该字节作为密钥（密钥用 own18+layout）。

### 2.2 几何（`TDbSymbRupture::ExplodeOrDraw2d` @0x1c34df90 + `FUN_1c35aa00`）

- Explode 内 `this` 为 TEntityBase 子对象指针（`this-0x18` 为对象基址）：起点 = object+0x150（2D x,y，z 未序列化按 0）；终点 = object+0x168；分段数 = byte object+0x180；`GetEndAngle((TGGeSector*)this)` 实际返回 TEntityBase+8 = **PScale（d8）**。
- `angle = atan2(endY-startY, endX-startX)`；`dist = hypot(endX-startX, endY-startY)`；`step = dist / count`。
- 循环 `count` 次：`next = polar(current, angle, step)`；用 `FUN_1c35aa00(current, next, scale)` 生成该段：
  - `block = scale × 0.3 × 7.5 = 2.25×scale`；`half = (len - block) / 2`；
  - 若 `half >= 0`（`len >= 2.25×scale`）：`amp = scale × 0.3 × 7.0 = 2.1×scale`；`leg1 = amp / cos(0.3490658503988659=20°)`；`leg2 = amp / cos(0.17453292519943295=10°)`；`segAngle = acutAngle(current,next)`；
    - `e8 = polar(current, segAngle, half)`；
    - `d0 = polar(e8, segAngle + 1.2217304763960306 (+70°), leg1)`；
    - `a0 = polar(d0, segAngle - 1.3962634015954636 (-80°), 2×leg2)`；
    - `b8 = polar(e8, segAngle, block)`；
    - 6 点折线 `[current, e8, d0, a0, b8, next]`（开放）。
  - 否则（短段）：输出 2 点直线 `[current, next]`。
  - `current = next`。
- 每段独立输出为一条开放折线（Segment）；起终点与分段数均有限；`RuptureNum==0` 时原生不绘制，按 IsValid（count != 0）fail-closed。

### 2.3 fail-closed 校验

版本/own 闸（ver<2、ver 7..9 或 >=12、own>2、legacy own==2、stream own18 非 0x11/0x12）、GUID1/GUID2/layout 非法、加密值非有限或 d8<=0、`this+0x120` 不在 0..255、TEntityFields/XDataMap 结构非法、`tbf` 计数非法、坐标非有限、`count` 不在 1..255（或解密值非整数）、scale 非有限/<=0、起终点重合（dist=0）、几何点非有限、截断输入均返回 null；不猜不抛。

## 3. 实现设计

- **Core**：新增 `src/CadAgent.Core/Cad/Tarch/TchRuptureDecoder.cs`（纯函数、零 I/O）：`TchRuptureGeom(Version, OwnVersion, StartX, StartY, EndX, EndY, Scale, RuptureNum, Segments)`；`Decode(main, textStream) → TchRuptureGeom?`；legacy V2..6 own<2 + stream V10/V11 own<2/own==2；`BuildSegment` 按 §2.2 原生常量生成 6 点锯齿或 2 点直线。
- **Core 支持矩阵**：`TchSupportMatrix` 增 `TCH_RUPTURE` 条目（Decoder=`TchRuptureDecoder`，Evidence=2 有样标本 74/74），20→21 条。
- **Data**：`TchOverlay` 增 `Ruptures`（init 默认空；`IsEmpty` 含 `Ruptures.Count==0`）；`TchOverlayDecoder` 增 `TCH_RUPTURE` 分支（每段转 `TchGeomPolyline(seg, false)` 入 `Ruptures`）；`TchOverlayStore` 侧车加性字段 `ruptures`（复用 `WallDto`；缺省/null 兼容为空；坏元素 fail-closed Empty）；`TchSessionSupportMatrix.For` 计入 `Ruptures`。
- **View**：`TchRenderItems.Build` 追加注入 `overlay.Ruptures`（模型空间开放折线；块内/纸面跳过；<2 点跳过；句柄 `tch:{handle}:{segIndex}`）。
- **侧车重建**：`DrawingSession` working 分支 missingSupported 泛化覆盖（旧侧车缺 `ruptures` 自动源重建）。

## 4. 验收与测试

- **Core** `TchRuptureDecoderTests`（9 例）：legacy V5 own1 真实 1106 坐标 6 点锯齿断言；legacy V6 own0 + XData 通过；stream V10 own2 真实 1106 坐标断言；stream V10 own18=0x12 钥匙；stream own1 直读分支；stream tbf=1/3 指针计数通过；多段 count=3 等分 3 段；短段落 2 点直线；非法输入 fail-closed（null/空/ver1/own3/legacy own2/count0/scale0/负 scale/重合/NaN/legacy tbf 非零/截断/ver12/own3/count0/b120=300/解密 count 非整数）。
- **Core 矩阵** `TchSupportMatrixTests`：`TCH_RUPTURE` 大小写/空白 → true；21 条登记含 `TchRuptureDecoder`/`74/74`。
- **Data** `TchRuptureSpecimenTests`（3 例）：arch-s1 62/62（全模型、scale50、单段 6 点、1106 样本与 overlay 记录）；arch-s3 12/12（10 模型+2 块、scale 100/150/200、1876 样本、148C 块内）；arch-s2/elec-01/elec-02 零分母。`TchSyntheticPayloads.RuptureV5` + `TchOverlayDecoderTests.Decode_RuptureV5_ReturnsSegmentsInRupturesOnly`（模型/块内/坏载荷跳过、段点/短段直线）；`TchOverlayStoreTests`（ruptures 往返、旧侧车缺 ruptures 空）；`TchSessionSupportMatrixTests.For_RuptureOverlay_LightsOnlyRupture`；`TchOverlaySourceRebuildTests.WorkingBranch_PreviousSidecarWithoutRuptures_RebuildsOverlayFromSource`（62 条）。
- **View**：`TchRenderItemsTests.Build_RuptureInjectedAsLockedOpenPolylines_BlockScopedAndShortSkipped`（多段句柄索引、开放/只读/层名、块内/短点跳过）。
- 全量门禁见 §7 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchRuptureDecoder` / `TchRuptureGeom` | 新增 Core 解码器与模型（legacy V2..6 own<2；stream V10/11 own<2/own=2；原生 6 点锯齿/短段直线分段几何） |
| `TchOverlay` | 新增 `Ruptures`（init 默认空；`IsEmpty` 覆盖） |
| `TchOverlayDecoder` | `TCH_RUPTURE` 进 `Ruptures`（不进 Walls/Openings/Columns/CurtainWalls/Spaces/Texts） |
| `TchOverlayStore` | `tch-overlay.json` 加性字段 `ruptures`；旧侧车缺省/null 为空；坏元素 fail-closed |
| `TchSupportMatrix` | 新增 `TCH_RUPTURE` 登记项（静态矩阵 20→21 条） |
| `TchSessionSupportMatrix` | `Ruptures` 计入产物 |
| `TchRenderItems` | 模型空间 rupture 各段渲染为只读开放折线 `tch:{handle}:{segIndex}`；块内/纸面不渲染 |
| 侧车旧数据 | 缺 ruptures 自动源重建（泛化 missingSupported） |

## 6. 残余与披露

- legacy own==2：无标本，TGDataEncrypt 路径未实现，fail-closed（已由单测覆盖拒绝）。
- `tbf` 指针/句柄流不解析（仅在确认计数格式后忽略）；`own<2` 直读分支无真实标本、合成测试覆盖。
- IsValid 阈值常量未硬编码；零长度/零段数由解码器 fail-closed。
- 后续几何类继续按批次推进（`TCH_EQUIPMENT` 等）。

## 7. Closure（2026-12-29 实测）

- **Batch 20 交付**：`TchRuptureDecoder` 解析 legacy/stream + 原生几何重建；`TchOverlay.Ruptures`、`TchOverlayStore` 加性 ruptures、`TchSessionSupportMatrix`/`TchSupportMatrix` 点亮、`TchRenderItems` 渲染；同时修复 Batch 19 `TchSpaceDecoder.Build` 的可空返回标注（CS8603）。
- **标本实测**：arch-s1 62/62、arch-s3 12/12（含 2 条块内），共 74/74；样本 1106/1876 坐标与 6 点锯齿数值核对通过。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5192 通过 / 0 失败 / 47 跳过**（11 项目全绿：Core 1158、Data 1828、View 924、Cli 615、Acad 209、Zwcad 16、Acceptance 194、PerfBaseline 98、TArchBridge 76、Llm 43、Report 31；相比 Batch 19 的 5172 新增 20 例：Core 解码 9 + 矩阵 Theory 行 2、Data 标本 3 + overlay 1 + store 2 + session 1 + source rebuild 1、View 1；临时探针已删）。
- **残余**：同 §6。
