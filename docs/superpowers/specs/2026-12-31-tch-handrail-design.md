# TCH 读写缺口闭环 · Task 1：TCH_HANDRAIL（TDbHandRail）设计 spec

**日期**：2026-12-31　**状态**：已实现（closure 见 §8）　**前置**：Batch 31（`93c8d43`）；父 spec `docs/superpowers/specs/2026-12-31-tch-reverse-gap-inventory-design.md` §1.1（`TCH_HANDRAIL` 30 实例）

## 0. 目标与范围

**目标**：完成独立栏杆对象 `TCH_HANDRAIL`（`TDbHandRail`）的「RE 规格 → 解码器 → overlay/侧车/支持矩阵/View 点亮 → 合成 + 标本来样断言」闭环（静态矩阵 24 → 25）。

**范围内**：`TDbHandRail::dwgInFields @0x1c3e4e30` 两容器结构化解码：legacy ver5/6 + own==2 直读；stream ver10/11 + own==3 文本流加密标量（点走主流 BitDouble）。2D 几何重建按 `GetBaseline2d @0x1c3e28b0` + `GetSidePoly2d @0x1c3e40e0` + `ExplodeOrDraw2d @0x1c3e1f40`：两侧边折线（alignment 0 居中 ±w/2、1/2 单侧与基线组合）+ 开放时首-首/尾-尾两条连线；进入 `TchOverlay.Handrails`、侧车 `handrails`、`TchSupportMatrix`（静态 25 条）、`TchSessionSupportMatrix`、`TchRenderItems`。

**范围外 / 残余**：
- 闭合栏杆（polyFlag=1 或首尾 3D 点差 < 0.001 时 `GetBaseline2d` 置闭合并删尾点）：无标本，fail-closed。
- 3D 表示（`ExplodeOrDraw3d @0x1c3e24e0` / `Has3D` 位）：不重建（`flags` bit1 允许但仅披露）。
- 运行期关联楼梯裁剪：`ExplodeOrDraw2d` 中 `this[0x200..0x214]`（基址 `+0x218` 单楼梯 / `+0x220` 数组 / `+0x228/+0x22c` 计数）为运行期 temp stair，`GetHitObjects @0x1c3e3090` 为运行期命中拾取；均不写入 dwgInFields，不在载荷内，不重建（披露）。
- 自定义样式 `style==100`（读硬指针句柄流 `+0x160`，`GetCustStyle @0x1c3e2c20`）与 `style∉0..3`：fail-closed。
- 字段 `+0x208`（标本 120）与 `+0x1f8`（标本 900）语义未定（不参与 `ExplodeOrDraw2d`），解码为 `Field208`/`Field1f8` 披露，不声称语义。
- 线型/图层（`GetDefaultLayer @0x1c3e2c50` 返回 `LAY_HANDRAIL`）/颜色/`TDbCurveMesh 3D` 不重建。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_HANDRAIL 实例 | 解出 | overlay.Handrails | 备注 |
|---|---|---|---|---|---|
| arch-s1 | AC1027 stream ver=10 / ver18=0x11 / own=3 | 4 | 4 | 4 | 全模型空间；polyOwn=3；style=2；alignment=0；w=60；flags 1×1 + 3×3；顶点 5 |
| arch-s2 | — | 0 | — | 0 | |
| arch-s3 | AC1018 legacy ver=5 / own=2 | 26 | 26 | 26 | 全模型空间；polyOwn=2；style=2；alignment=0；w=50；d8=50×22 + 100×4；顶点 5×24 + 6×2；flags 1×8 + 3×18；bulge 全 0 |
| elec-tdbe-01 | — | 0 | — | 0 | |
| elec-tdbe-02 | — | 0 | — | 0 | |
| 合计 | — | **30** | **30（100%）** | **30** | 模型空间 30 |

**样本表**（`TchHandRailSpecimenTests` 逐项断言）：

| 标本 | handle | 顶点（X,Y,Z） | 侧边折线（alignment 0、w） |
|---|---|---|---|
| arch-s1 | 2D07 | v0 (67504.282505, 170711.156730, 64.103846)、v4 (68724.282505, 170741.156730, 2935.956154) | w=60：path0 v0=(67534.282505, 170711.156730)、v4=(68724.282505, 170771.156730)；path1 v0=(67474.282505, 170711.156730)、v4=(68724.282505, 170711.156730) |
| arch-s3 | 5215 | v0 (17549.965840, 997339.686513, 60.576923)、v4 (18799.965840, 997784.686513, 2939.423077) | w=50：path0 = (17574.965840, 997339.686513)→(17574.965840, 994849.686513)→(17324.965840, 994849.686513)→(17324.965840, 997809.686513)→(18799.965840, 997809.686513)；path1 首点 (17524.965840, 997339.686513)、末点 (18799.965840, 997759.686513) |

（全量坐标断言见 `tests/CadAgent.Data.Tests/Tarch/TchHandRailSpecimenTests.cs`。）

## 2. RE 事实（REA/Ghidra 只读，tch_kernal.arx SHA `0983e339…`）

| 符号 | 地址 | 事实 |
| --- | --- | --- |
| `TDbHandRail::dwgInFields` | `0x1c3e4e30` | 先 `TDbPolyPathEnt::dwgInFields`；own u8：≥4 → 0x12d；own<3 legacy 直读；own==3 读 own18 u8（`TDReadItem` 版本号）后走 `TgDataEncrypt::TDReadItem` 文本流；末尾五字段序：`+0x200`、(`own>1` 时 `+0x208`)、`+0x1f8`、u8 `+0x15c`、u8 `+0x210` |
| `TDbHandRail::dwgOutFields` | `0x1c3e5250` | 写 own=2（`g_nSaveTArchVer<16`）或 3；legacy 顺序：style u8 →（style==100 写样式句柄）→ polyFlag u8 → count ushort → count×(Point3d + bulge double) → 3×double(+0x200/+0x208/+0x1f8) → u8(`+0x15c`) → u8(`+0x210`)；stream 先写 own18 u8 再把每字段经 `TDWriteItem` |
| `TDbHandRail::TDbHandRail` | `0x1c3e0760` | 缺省：`+0x158`(style)=2、`+0x15c`(alignment)=0、`+0x210`(flags)=3、`+0x200`=60×unit、`+0x208`=120×unit、`+0x1f8`=900×unit（unit 取 `DocGetCurMeterUnitDraw`：1.0 / 0.001）；`+0x218`,`+0x220`,`+0x228` 为运行期 temp stair 关联（0） |
| `TDbPolyPathEnt::dwgInFields` | `0x1c300840` | `TDbCurveEntity::dwgInFields` 后读 polyOwn u8（>3 → 0x12d）；<3 读软指针 id（句柄流，不占主流位）；==3 读 own18 u8 + `TDReadItem` 软指针 |
| `TDbHandRail::GetBaseline2d` | `0x1c3e28b0` | 复制 `+0x168` 折线、标高置 0；首尾 3D 点三分量差均 `< TchGeLib::Tasd1hshd1dhsj123` 时置闭合标记并删尾点及其 bulge |
| `TchGeLib::Tasd1hshd1dhsj123` | `0x1ca9cad0` | 常量 double = `0.001`（`fca9f1d24d62503f`） |
| `TDbHandRail::GetSidePoly2d` | `0x1c3e40e0` | `GetBaseline2d` → `TGGePoly2D::Compress(true)`；alignment(`+0x15c`)==1 → (out1=基线, out2=基线 Offset(+w))；==2 → (out1=基线 Offset(-w), out2=基线)；其它 → (out1=基线 Offset(-w/2), out2=基线 Offset(+w/2))；w=`+0x200` |
| `TGGeDirectionCurve::Offset` | `0x1c48cdc0` | 直线支路：两端点沿 `angle(p1→p2) − π/2` 平移 dist（正=行进方向右侧法向 `(dy,−dx)/len`） |
| `TGGePoly2D::Offset` | `0x1c4c78c0` | 折线偏移：每段偏移后拐点取相邻偏移段交点；重复/退化返回错误码 -0x1389（本解码 fail-closed） |
| `TGGePoly2D::Compress` | `0x1c4c4d40` | 相邻重复点（3D 分量差 < 0.001）去重 + 直段合并 |
| `TDbHandRail::ExplodeOrDraw2d` | `0x1c3e1f40` | `Has2D` 为 0 直接返回；输出 out1/out2 两条折线；二者非闭且非空时追加 Tail-Tail 与 Head-Head 两条 `TGGeLine`；不看 style；`this[0x200]`（基址 `+0x218`）=temp stair、`this[0x208..0x214]`（基址 `+0x220..0x22c`）为运行期楼梯数组/计数，否则 `GetHitObjects` 拾取，一条命中楼梯且 `Get2DFlag` ∈{2,4} 时 `ClipPolyPath` 裁剪 |
| `TDbHandRail::Has2D` | `0x1c3e4530` | `(byte)this[0x210] & 1` |
| `TDbHandRail::GetAlignment` | `0x1c3e2890` | 返回 `(uchar)this[0x15c]` |
| `TDbHandRail::GetStyle` / `SetStyle` | `0x1c3e41e0` / `0x1c3e4c60` | `+0x158` 枚举 `TRailStyle` + `+0x160` 样式句柄；`ExplodeOrDraw2d` 不使用 |
| `TDbHandRail::GetCustStyle` / `GetDefaultLayer` | `0x1c3e2c20` / `0x1c3e2c50` | `+0x160`；默认图层 `LAY_HANDRAIL` |
| `TDbHandRail::ExplodeOrDraw3d` | `0x1c3e24e0` | 3D 曲线网格（`TDbCurveMesh` + `+0x1e0/+0x1e8/+0x1f0` 字段），不属 2D 切片 |

**点序**：legacy 点按 `3×BitDouble` 直读为 `(X,Y,Z)`；stream 主流 `BitDouble` 序 `(a,b,c)` → 世界 `(X=c, Y=a, Z=b)`（与 `TCH_RECTSTAIR`/`TCH_SPACE` 流容器一致，由 arch-s1 四实例结构对称性验证）。

**stream 文本流布局（arch-s1 实测）**：`{GUID1}` → `d8=50`、`d10≈0`、`tbf=1`、`count=5`（bit0 指针计数，存 n+5）→ `TDBXDATAMAP_BLOCK_BEGIN_`/`END_` → `{GUID2}` → layout2=0 → style=2 → polyFlag=0 → count=5 → 5×bulge=0 → width=60 → `+0x208`=120 → `+0x1f8`=900 → alignment=0 → flags=1|3；layout 取 `LayoutOf(GUID1)` = 0，主/次两级密钥分别按 `ver18`/`own18`=0x11 计算（`X=0x9d2,Y=0xdf,xor=0x09,v10=false`）。

## 3. 实现设计

- **Core**：新增 `src/CadAgent.Core/Cad/Tarch/TchHandRailDecoder.cs`：
  - `TchHandRailGeom(Version, PolyOwn, HandRailOwn, Style, PolyFlags, Alignment, Flags, Width, Field208, Field1f8, Vertices, PathPolylines, SidePolylines, SideSegments)`；
  - `Decode(main, textStream)`：ver5/6 legacy + ver10/11 stream；legacy 字段直读，stream 复用 `TchEncDim2Decoder.Keys/Dec` 与 `TchSymbWithTextCodec.DecNext`、`TchPayloadCodec.ReadEntityFields/SkipXDataMap/ReadBitDoublePoint3d`；
  - `Build`：`TchPointScan.TessellateOutline(16)`（bulge 弧采样）→ 重复点压缩 → `OffsetPolyline`（右侧法向 + miter 交点）→ 两侧边 + 首尾连线；
  - `PathPolylines` = 基线折线；`SidePolylines` = 两条侧边；`SideSegments` = 两条首尾连线。
- **Core 支持矩阵**：`TchSupportMatrix` 增 `TCH_HANDRAIL`（`TchHandRailDecoder`；Evidence=`2 有样标本 30/30（arch-s1 4、arch-s3 26；其余 0；两侧边折线+首尾连线）`），24 → 25 条。
- **Data**：`TchOverlay.Handrails`（init 默认空；`IsEmpty` 覆盖）；`TchOverlayDecoder` 增 `TCH_HANDRAIL` 分支（2 侧边 + 2 连线 = 4 条开放 `TchGeomPolyline`）；`TchOverlayStore` 侧车加性 `handrails`（复用 `WallDto`；旧侧车缺省/null 为空，坏元素 fail-closed）；`TchSessionSupportMatrix.For` 计入 `Handrails`。
- **View**：`TchRenderItems.Build` 追加 `AddGeometry(overlay.Handrails)`（模型空间开放折线，块内/纸面跳过，`<2` 点跳过，句柄 `tch:{handle}:{i}`，只读）。
- **侧车重建**：`DrawingSession` working 分支 `missingSupported` 泛化判定自动覆盖缺 `handrails` 旧侧车。

## 4. 验收与测试

- **Core** `TchHandRailDecoderTests`（42 例）：legacy ver5 alignment0 直线两侧边 ±w/2 + 首尾连线精确点；90° 拐点 miter 精确点；alignment 1/2 单侧偏移；bulge 弧 16 段细分；stream ver10/11 × ver18 0x11/0x12 点序 `(Y,Z,X)` → 世界 `(X,Y,Z)` 与几何；stream alignment 1/2；负向：null/空/截断、未知 ver(0/4/7/9/12/255)、legacy own 0/1/3/4、legacy polyOwn 3/4、style 4/100/255、polyFlag 1/2、alignment 3/4/255、flags 0/2/4/255、width 0/负/NaN/Inf、field208/field1f8/坐标非有限、顶点数 0/1/1025、首尾重合闭合、open 末 bulge≠0、stream 缺文本流/own≠3/own18=0x13/ver18=0x13。
- **Data** `TchHandRailSpecimenTests`（3 例）：arch-s1 4/4（stream、own3、w=60、flags 1×1+3×3、样本点/侧边坐标）；arch-s3 26/26（legacy、own2、w=50、顶点 5×24+6×2、flags 1×8+3×18、样本 miter 侧边坐标）；零分母 arch-s2/elec-01/02 无载荷无 overlay 记录。
- **Data** `TchOverlayStoreTests`：`SaveThenLoad_RoundTripsHandrails`、`Load_OldSidecarWithoutHandrails_LoadsEmptyHandrails`；`TchSessionSupportMatrixTests.For_HandRailOverlay_LightsOnlyHandRail` + 计数 25 + 空 overlay 显式 `TCH_HANDRAIL` false。
- **Core** `TchSupportMatrixTests`：`TCH_HANDRAIL` / ` tch_handrail ` 大小写/空白 true，计数 25，Evidence 含 30/30。
- **View** `TchRenderItemsTests.Build_HandRailInjectedAsLockedOpenPolylines_BlockScopedAndShortSkipped`。
- 全量门禁见 §8 closure。

## 5. fail-closed 允许位 / 子集与拒绝分支

| 字段 | 允许子集 | 拒绝分支（任一即返回 null）及负向用例 |
| --- | --- | --- |
| 容器 ver | legacy 5..6；stream 10..11 | 其它（`Decode_UnknownVersion_FailClosed` 6 行） |
| polyOwn | legacy 0..2；stream ==3 | legacy 3/4（`Decode_LegacyPolyOwnStreamOrInvalid_FailClosed`）；stream ≠3（`Decode_StreamContainerFailClosedCases`） |
| own (HandRail) | legacy ==2；stream ==3 | legacy 0/1/3/4（`Decode_LegacyOwnUnsupported_FailClosed`）；stream 2（`Decode_StreamContainerFailClosedCases`） |
| own18 / ver18 | 0x11 / 0x12 | 0x13（`Decode_StreamContainerFailClosedCases`） |
| style (`+0x158`) | 0..3（标本 2） | 4/100/255（`Decode_StyleOutOfEnum_FailClosed`）；100=自定义样式句柄流未建模 |
| polyFlag (`+0x168` GetFlag) | ==0（开放） | 1/2（`Decode_ClosedPolyFlag_FailClosed`）及首尾重合（`Decode_ClosedRingHeadEqualsTail_FailClosed`） |
| alignment (`+0x15c`) | 0/1/2 | 3/4/255（`Decode_AlignmentInvalid_FailClosed`） |
| flags (`+0x210`) | bit0 必须置位，仅 bit0/bit1 有效（1/3） | 0/2/4/255（`Decode_FlagsWithout2DOrUnknownBits_FailClosed`） |
| width (`+0x200`) | 有限且 >0 | 0/负/NaN/Inf（`Decode_WidthBad_FailClosed`） |
| `+0x208`/`+0x1f8`/坐标/bulge | 有限 | NaN/Inf（`Decode_NonFiniteFields_FailClosed`） |
| 顶点数 | 2..1024 | 0/1/1025（`Decode_VertexCountOutOfRange_FailClosed`） |
| 末顶点 bulge（open） | 0 | 非零（`Decode_OpenLastBulgeNonZero_FailClosed`） |
| 流文本 | 必填且 GUID 前缀 `{`、layout 合法、tbf 指针计数满足 n+5/n+3 | 缺文本流/截断/坏 GUID（`Decode_MinimalOrEmptyPayload_FailClosed`、`Decode_StreamContainerFailClosedCases`） |

## 6. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchHandRailDecoder` / `TchHandRailGeom` | 新增 Core 解码器与模型（legacy ver5/6 own2；stream ver10/11 own3；两侧边折线 + 首尾连线） |
| `TchOverlay` | 新增 `Handrails`（init 默认空；`IsEmpty` 覆盖） |
| `TchOverlayDecoder` | `TCH_HANDRAIL` 进 `Handrails`（不进 Walls/Texts 等） |
| `TchOverlayStore` | `tch-overlay.json` 加性字段 `handrails`；旧侧车缺省/null 为空；坏元素 fail-closed |
| `TchSupportMatrix` | 新增 `TCH_HANDRAIL` 登记项（静态矩阵 24 → 25 条） |
| `TchSessionSupportMatrix` | `Handrails` 计入产物 |
| `TchRenderItems` | 模型空间 handrail 侧边/连线渲染为只读开放折线 `tch:{handle}:{i}`；块内/纸面不渲染 |
| 侧车旧数据 | 缺 `handrails` 自动源重建（泛化 missingSupported） |

## 7. 披露（未重建）

- 关联楼梯（temp stair `+0x218/+0x220/+0x228` 与 `GetHitObjects`）按 `Get2DFlag` 2/4 的 `ClipPolyPath` 裁剪：运行期关联，不在载荷内，不重建（独立对象按完整两侧边绘制）。
- 3D 绘制（`ExplodeOrDraw3d`，`flags & 2`）：不重建。
- 闭合栏杆：fail-closed。
- `+0x208`/`+0x1f8` 语义未定；style 枚举仅观测 2；图层/颜色/线型不重建（overlay 取实体图层、View 取该层色）。
- 文本/图元标注（若 style 对应块内绘制）不重建。

## 8. Closure（2026-12-31 实测）

- **交付**：`TchHandRailDecoder`（legacy + stream 双容器，`GetBaseline2d`/`GetSidePoly2d`/`ExplodeOrDraw2d` 2D 重建）；`TchOverlay.Handrails`、侧车 `handrails`、静态/会话矩阵点亮（24→25）、View 开放折线渲染；负向用例 20+ 条覆盖全部 fail-closed 分支。
- **标本实测**：arch-s1 4/4、arch-s3 26/26（合计 30/30）；arch-s2/elec-tdbe-01/02 零分母。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5328 通过 / 0 失败 / 47 跳过**（11 项目全绿；较 Batch 31 的 5277 新增 51 例：Core 解码 42 + Core 矩阵 Theory 行 2、Data 标本 3 + 侧车 2 + 会话矩阵 1、View 1；基线 47 跳过不变）。
- **残余**：同 §7。
