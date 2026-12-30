# TCH 剩余类解码与点亮补齐 · Batch 21：TCH_SLAB 设计 spec

**日期**：2026-12-29　**状态**：已实现（closure 见 §7）　**前置**：Batch 20（TCH_RUPTURE，提交 `4b89424`；父 spec `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`）

## 0. 目标与范围

**目标**：完成几何类 `TCH_SLAB`（`TDbSlab` 平板）的「RE 规格 → 解码器 → overlay/矩阵点亮 → 渲染折线 → 单测 + 5 标本来样断言」闭环。

**选类说明**：原计划下一批 `TCH_LINESTAIR` 的父类 `TDbStair::ExplodeOrDraw2d` @0x1c434e20 有 369 基本块 / 8787 字节，涉及楼梯段/踏步/箭头/栏杆等多子对象绘制，单独一批风险过高，留专门批次；本批改做同为模型空间的较小类 `TCH_SLAB`（`TDbSlab` 接口与几何清晰）。

**范围内**：`TDbSlab::dwgInFields` legacy 容器（TEntityBase ver1..6、own<3 直读分支）结构化解码：板厚、可见性位图、标高、`ReadPoly2D` 主边界与孔列表（bulge 16 段细分）、法向；`TchOverlay.Slabs` + 侧车 + 静态/会话支持矩阵（21→22）+ View 闭合折线渲染；5 标本全量断言与样本表。

**范围外 / 残余**：
- stream 容器（TEntityBase ver 10/11）与 own==3 的 TDReadItem 加密分支：5 标本未观测（TCH_SLAB 仅出现于 arch-s3 legacy AC1018），fail-closed 返回 null。
- 非 (0,0,1) 法向（原生走 `ExplodeOrDraw3d` 3D 路径）：无标本，fail-closed。
- 非零可见性位图（`GetVisibilityAt` 逐段隐藏）：无标本，fail-closed（标本 mask 全为 0）。
- XData 命中 `T20b24` 时生成的 ANSI31 图案填充：标本为 legacy ver5 无 XData，非 SOLID 图案线沿用既有 defer；主边界/孔折线正常解码渲染。
- 3D、布尔差集/面积等属性、其余几何类（`TCH_LINESTAIR`/`TCH_RECTSTAIR`/`TCH_HANDRAIL`/`TCH_EQUIPMENT`/`TCH_CABLETRY`/`TCH_EFITTING`/管道族/`TCH_WATERTANK`/`TCH_BLOCK_INSERT`/`TCH_PATH_ARRAY`/`TCH_RECT`）留后续。

## 1. 分母（5 标本实测）

| 标本 | 容器 / 版本 | TCH_SLAB 实例 | 解出 | overlay.Slabs | 空间/备注 |
|---|---|---|---|---|---|
| arch-s1 | — | 0 | — | 0 | |
| arch-s2 | — | 0 | — | 0 | |
| arch-s3 | AC1018 V5 legacy（ver=5、own=2；tbf=1 计数 0；fields=0） | 5 | 5 | 5 | 全模型空间（EntityMode=2）；Layer=0xF6B；板厚 -120；visibilityMask=0；法向 (0,0,1)；主边界 4 顶点闭合矩形、无 bulge、无孔；标高 1578.9×3、1500×2 |
| elec-tdbe-01 | — | 0 | — | 0 | |
| elec-tdbe-02 | — | 0 | — | 0 | |
| 合计 | — | **5** | **5（100%）** | **5** | 模型空间 5 |

**样本表**：

| 标本 | handle | 标高 | 主边界首点 (X,Y) | 顶点数 | 板厚/可见性/法向 |
|---|---|---|---|---|---|
| arch-s3 | 52BA | 1578.9 | (17405.419509376283, 602899.9999998363) | 4 闭合 | -120 / 0 / (0,0,1) |
| arch-s3 | 52D0 | 1578.9 | (17405.419509376283, 302899.9999998363) | 4 闭合 | 同上 |
| arch-s3 | 52E3 | 1578.9 | (17405.69267447223, 2899.9999999998904) | 4 闭合 | 同上 |
| arch-s3 | 539B | 1500 | (83799.96583996172?, 697499.6865133368) | 4 闭合 | 同上 |
| arch-s3 | 53B7 | 1500 | (83799.96583996172?, 397499.68651333684) | 4 闭合 | 同上 |

（完整坐标见 `TchSlabSpecimenTests` 断言：52BA 四顶点 (17405.4195,602900)→(15905.4195,602900)→(15905.4195,600000)→(17405.4195,600000)。）

## 2. RE 规格

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10，SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0。

### 2.1 解析（`TDbSlab::dwgInFields` @0x1c311020）

- 先 `TDbCurveEntity::dwgInFields`（AcDbEntity + TEntityBase 公共层：legacy ver1..6；本标本 ver=5、d8=50、d10=0、tbf=1 且位0计数字节=0、TEntityFields 0；stream 未观测）。
- own 闸 `u8`（<4 继续；≥4 返回错误 0x12d）：
  - **own<3（直读分支）**：
    1. `double` 板厚（object+0x220；标本 -120；GetXml `Flr_thick` 板厚）
    2. `uint` 可见性位图（object+0x228，ReadBitLong；`GetVisibilityAt` @0x1c30f180：`((mask >> (i & 0x1f)) & 1) == 0` 即 bit=1 隐藏；标本 0）
    3. `double` 标高（标本 1578.9/1500；存入主边界 TGGePoly2D elevation）
    4. `ReadPoly2D` 主边界（object+0x150：flags u8 bit0 闭合；count BitShort；每顶点 raw double x,y + BitDouble bulge）
    5. `BitShort` 孔数（0..1024），循环 `ReadPoly2D` 孔（object+0x1e0 列表）
    6. `own>=2`：`3×BitDouble` 法向 vector3d（object+0x248；标本 (0,0,1)）；`own<2` 用默认 `(0,0,1)`
  - **own==3**：读 own18 u8 后经 `TgDataEncrypt::TDReadItem` 读上述字段（双精度/uint/双精度/孔数 ushort/vector3d）；无标本，fail-closed。

### 2.2 几何（`TDbSlab::ExplodeOrDraw2d` @0x1c30d660）

- 法向 ≠ (0,0,1) 时转 `ExplodeOrDraw3d`（virtual +8）；法向 = (0,0,1) 时：
  - 模型空间非块内/非纸面视图：遍历主边界各段，`GetVisibilityAt(i)` 为真则输出段；孔列表每个 TGGePoly2D 输出；本实现合计为主边界 + 孔闭合折线（bulge 16 段细分，与 TCH_SPACE 同口径）。
  - XDataMap（object+0xd0）含 `T20b24` >0 时额外构造 ANSI31 `AcDbHatch`（主流标本 ver5 无 XData，不触发）。
  - 块内（ownerId != 0）或空间视图分支只输出主边界段；overlay 仍记录并按块内标注由 View 跳过（与 Opening/Column/Space 同规则）。

### 2.3 fail-closed 校验

ver 不在 1..6、d8/d10/板厚/标高/法向/坐标/bulge 非有限、own>2（含 own==3）、tbf 非零计数、TEntityFields/XDataMap 非法、主边界/孔顶点数不在 3..1024、open 末点 bulge 非 0、轮廓点数 <3、孔数 >1024、法向非 (0,0,1)、可见性位图非 0、截断输入 → 返回 null。

## 3. 实现设计

- **Core**：新增 `src/CadAgent.Core/Cad/Tarch/TchSlabDecoder.cs`：`TchSlabPoly(Flags, Closed, Vertices, Outline)`、`TchSlabGeom(Version, OwnVersion, Thickness, VisibilityMask, Elevation, NormalX/Y/Z, Outer, Holes)`；legacy ver1..6 own<3 解析 + `TchPointScan.TessellateOutline(16)`。
- **Core 支持矩阵**：`TchSupportMatrix` 增 `TCH_SLAB` 条目（Decoder=`TchSlabDecoder`，Evidence=1 有样标本 arch-s3 5/5），21→22 条。
- **Data**：`TchOverlay` 增 `Slabs`（init 默认空；`IsEmpty` 覆盖）；`TchOverlayDecoder` 增 `TCH_SLAB` 分支（主边界+孔 `TchGeomPolyline` 入 `Slabs`）；`TchOverlayStore` 侧车加性 `slabs`（复用 `WallDto`，旧侧车缺省/null 为空，坏元素 fail-closed）；`TchSessionSupportMatrix.For` 计入 `Slabs`。
- **View**：`TchRenderItems.Build` 追加注入 `overlay.Slabs`（模型空间闭合折线，块内/纸面跳过，`<2` 点跳过，句柄 `tch:{handle}:{i}`）。
- **侧车重建**：`DrawingSession` working 分支 missingSupported 自动源重建覆盖缺 `slabs` 旧侧车。

## 4. 验收与测试

- **Core** `TchSlabDecoderTests`（5 例）：legacy V5 own2 真实字段/闭合边界与坐标；own1 默认法向且不读 normal 位；孔+bulge 细分；V6 XData 通过；非法输入 fail-closed（null/空/ver0/ver10/own3/own4/visibilityMask≠0/法向非 (0,0,1)/NaN d8/孔数越界/坏多边形/open 末 bulge≠0/截断）。
- **Core 矩阵** `TchSupportMatrixTests`：`TCH_SLAB` 大小写/空白 → true；22 条登记含 `TchSlabDecoder`/`5/5`。
- **Data** `TchSlabSpecimenTests`（2 例）：arch-s3 5/5（全模型、板厚 -120、mask0、法向 (0,0,1)、标高分布 3×1578.9+2×1500、主边界 4 顶点闭合、52BA 坐标与 overlay 记录）；arch-s1/s2/elec-01/02 零分母。`TchSyntheticPayloads.SlabV5` + `TchOverlayDecoderTests.Decode_SlabV5_ReturnsBoundaryInSlabsOnly`（模型/块内/坏载荷）；`TchOverlayStoreTests`（slabs 往返、旧侧车缺 slabs 为空）；`TchSessionSupportMatrixTests.For_SlabOverlay_LightsOnlySlab`（并把未点亮类示例由 TCH_SLAB 换成 TCH_EQUIPMENT）；`UnparsedCensusTests`/`GateDetectorTests`/`SupportMatrixNotesTests` 中作为未点亮示例的 TCH_SLAB 同步改为 TCH_EQUIPMENT；`TchOverlaySourceRebuildTests.WorkingBranch_PreviousSidecarWithoutSlabs_RebuildsOverlayFromSource`（arch-s3 5 条）。
- **View**：`TchRenderItemsTests.Build_SlabInjectedAsLockedClosedPolylines_BlockScopedAndShortSkipped`（主边界+孔两折线、句柄索引、闭合/只读/层名、块内/短点跳过）。
- 全量门禁见 §7 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchSlabDecoder` / `TchSlabGeom` / `TchSlabPoly` | 新增 Core 解码器与模型（legacy ver1..6 own<3；主边界+孔 ReadPoly2D；16 段 bulge 细分；法向 (0,0,1) 校验） |
| `TchOverlay` | 新增 `Slabs`（init 默认空；`IsEmpty` 覆盖） |
| `TchOverlayDecoder` | `TCH_SLAB` 进 `Slabs`（不进 Walls/Openings/Columns/CurtainWalls/Spaces/Ruptures/Texts） |
| `TchOverlayStore` | `tch-overlay.json` 加性字段 `slabs`；旧侧车缺省/null 为空；坏元素 fail-closed |
| `TchSupportMatrix` | 新增 `TCH_SLAB` 登记项（静态矩阵 21→22 条） |
| `TchSessionSupportMatrix` | `Slabs` 计入产物 |
| `TchRenderItems` | 模型空间 slab 主边界/孔渲染为只读闭合折线 `tch:{handle}:{i}`；块内/纸面不渲染 |
| 侧车旧数据 | 缺 slabs 自动源重建（泛化 missingSupported） |

## 6. 残余与披露

- TCH_LINESTAIR 因父类 TDbStair::ExplodeOrDraw2d 复杂度（369 块/8.7KB）单独留批；本批不碰。
- stream 容器/own==3 TDReadItem、非 (0,0,1) 法向（3D 路径）、非零可见性位图、hatch 图案线均无标本，fail-closed 或 defer 并披露。

## 7. Closure（2026-12-29 实测）

- **Batch 21 交付**：`TchSlabDecoder`（legacy own<3 解析 + 主边界/孔 + bulge 细分 + 法向/可见性校验）；`TchOverlay.Slabs`、侧车 `slabs`、静态/会话矩阵点亮、View 闭合折线渲染；未点亮类测试示例替换为 TCH_EQUIPMENT。
- **标本实测**：arch-s3 5/5（52BA 真实坐标与标高 1578.9）；其余 4 标本 0。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5207 通过 / 0 失败 / 47 跳过**（11 项目全绿；相比 Batch 20 的 5192 新增 15 例：Core 解码 5 + 矩阵 Theory 行 2、Data 标本 2 + overlay 1 + store 2 + session 1 + source rebuild 1、View 1；临时探针已删）。
- **残余**：同 §6。
