# TCH 读写缺口闭环 · Task 2：TCH_CABLETRY（TDbECabletry）设计 spec

**日期**：2026-12-31　**状态**：已实现（closure 见 §8）　**前置**：Task 1（`TCH_HANDRAIL`，静态矩阵 25）；父 spec `docs/superpowers/specs/2026-12-31-tch-reverse-gap-inventory-design.md` §1.1（`TCH_CABLETRY` 30 实例）

## 0. 目标与范围

**目标**：完成电气桥架 `TCH_CABLETRY`（`TDbECabletry`）的「RE 规格 → 解码器 → overlay/侧车/支持矩阵/View 点亮 → 合成 + 标本来样断言」闭环（静态矩阵 25 → 26）。

**范围内**：`TDbECabletry::dwgInFields @0x18002ee90`（`tch_pipebase.arx`）容器结构化解码：legacy ver=6（AC1018 内联 ANSI 串 / AC1027 文本流 UTF-16 串）的 `TEntityBase::DwgInFields` 公共头 + `TDbInterfacesObj@0x18006cee0`（ifVer=1）+ `TDbPipeBase@0x1800736b0`（pipeVer=2，边/软指针计数 0）+ `TDbECabletry`（ownVer∈{0,1}），以及 TDbXDataMap 全量解析。2D 几何重建按 `TEImpCabletry::MakeCurves @0x1800fa630` / `MakePolyCurve @0x1800fafc0`（经 `TDbPipeBase::ExplodeOrDraw2d @0x180071600` 调用）：以 XDataMap `Start/End/B/H/Normal$vector3d` 生成矩形轮廓 4 条边（角点 `End+off、End−off、Start−off、Start+off`，`off = unit(rotateBy(End−Start, π/2, Normal))·(B/2)`）；进入 `TchOverlay.CableTrays`、侧车 `cableTrays`、`TchSupportMatrix`（静态 26 条）、`TchSessionSupportMatrix`、`TchRenderItems`。

**范围外 / 残余**：
- 非 XY 平面法向（Normal 非平行 +Z）：`MakeCurves` 另一分支（3 边 + Cover 依赖）无标本，fail-closed。
- 弧形桥架 `TCable==2`（XDataMap `TCable` 分支，`FUN_1800f96a0`/`Mid` 圆弧）：无标本，键出现即 fail-closed。
- 中心线分支：`HasCenLine != 0`（`GetCurvesInSide` 追加 Start→End 中心线）、`ShowCntLine == 0`（`MakeCurves` 调用 vtbl+0x2d0）：标本均为 0/1 非触发态，不重建，fail-closed。
- 隔板/盖板分支：`HaveClapboard && ShowClapboard == 1` + `ClapboardData`/`ClapboardMainBr`：标本均 0/空，fail-closed。
- 分段标记 `SegShow != 0`（`FUN_1800fbbf0` 按 `SegLen` 打断）：标本 SegShow=0，fail-closed。
- 3D 面（`TEImpCabletry` slot +0x2b0 → `0x1800fb8c0`，AcDbFace 4 顶点）：不重建（2D 切片）。
- `TDbPipeBase` 边表 `TDbExtentsEdge`（边数/软指针数非 0）与 ifVer≥2 / pipeVer≥3 流加密分支：无标本，fail-closed。
- 线色/线宽/图层（`LineColor`/`EdageWidth`/`EdageWeight`/`CenWeight`/`Cabletray_Layer`/`Type`/`DClnFlag` 等）解码为披露字段，不改渲染图层/颜色（overlay 取实体图层、View 取该层色）。
- `ClapboardMainBr$vector3d` 语义未完全定（仅隔板分支消费），解码不消费（披露）。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_CABLETRY 实例 | 解出 | overlay.CableTrays | 备注 |
|---|---|---|---|---|---|
| arch-s1 | — | 0 | — | 0 | |
| arch-s2 | — | 0 | — | 0 | |
| arch-s3 | — | 0 | — | 0 | |
| elec-tdbe-01 | AC1018 legacy ver=6（内联串） | 7 | 7 | 7 | B 400×4 / 200×2 / 300×1；H 100×6 / 150×1；Type 3 种 |
| elec-tdbe-02 | AC1027 legacy ver=6（文本流 UTF-16） | 23 | 23 | 23 | B 300×22 / 600×1；H 100×23；Normal 原始含超大缩放 466668006.25（归一为 +Z） |
| 合计 | — | **30** | **30（100%）** | **30** | |

**样本表**（`TchCableTraySpecimenTests` 逐项断言）：

| 标本 | handle | Start → End | B | 角点（End+off、End−off、Start−off、Start+off） |
|---|---|---|---|---|
| elec-tdbe-01 | 101B804 | (-142550.90291255192, 246768.54642858965) → (-142550.90291255192, 253368.5464204432) | 400 | (-142750.90291255192, 253368.5464204432)、( -142350.90291255192, 253368.5464204432)、(-142350.90291255192, 246768.54642858965)、(-142750.90291255192, 246768.54642858965) |
| elec-tdbe-02 | 59C2F | (1554370.499999708, 1255500.1203100302) → (1554370.499999708, 1249425) | 300 | (1554520.499999708, 1249425)、(1554220.499999708, 1249425)、(1554220.499999708, 1255500.1203100302)、(1554520.499999708, 1255500.1203100302) |

## 2. RE 事实（REA/Ghidra 只读）

**模块归属修正**：`TCH_CABLETRY` 的类实现 `TDbECabletry` / `TDbPipeBase` / `TDbInterfacesObj` / `TEImpCabletry` 位于 `C:\Tangent\TArchT20V10\sys22x64\tch_pipebase.arx`（SHA `6be394e35d360069d8d10c564004dfc4171883e32d02207b65758b6d62d88614`），不在 `tch_kernal.arx`（`TEntityBase::DwgInFields` / `TDbXDataMap::dwgInFields` 基类辅助仍在 `tch_kernal.arx` SHA `0983e339…`）。

| 符号 | 地址 | 事实 |
| --- | --- | --- |
| `TDbECabletry::TDbECabletry` | `0x18002dc30` | 父 ctor `TDbPipeBase`；设 XDataMap `DXF`=`TCH_CABLETRY`；分配 0x78 字节 `TEImpCabletry` 服务对象（`FUN_1800f0830`，vftable `0x180343e90`）存 `+0x1a8` |
| `TDbECabletry::dwgInFields` | `0x18002ee90` | `TDbPipeBase::dwgInFields` → 读 ushort ownVer（filer vtbl+0x148，>1 → 0x12d）→ filer 状态收尾 |
| `TDbECabletry::dwgOutFields` | `0x18002ef00` | 写 `TDbPipeBase` 后写 ushort `1` |
| `TDbPipeBase::dwgInFields` | `0x1800736b0` | `TDbInterfacesObj::dwgInFields` → ushort pipeVer（≥5 → 0x12d）；<3 legacy：<2 另读 XDataMap；随后 int 边数（filer+0x108）+ 边表 `TDbExtentsEdge` + int 软指针数（句柄）；≥3 走 `TgDataEncrypt` 流标量 |
| `TDbPipeBase::dwgOutFields` | `0x180073b10` | 写 pipeVer（2/3/4 随 `g_nSaveTArchVer`）与边数/软指针数 |
| `TDbInterfacesObj::dwgInFields` | `0x18006cee0` | `TDbCurveEntity::dwgInFields` 后读 ushort ifVer（>3 → 0x12d）；<2 legacy（==1 读 2 个硬指针，句柄流）；≥2 流加密 |
| `TDbCurveEntity::dwgInFields` | `0x1c4a2f40`（kernal） | `AcDbEntity::dwgInFields` + `TEntityBase::DwgInFields @0x1c49bf40` |
| `TEntityBase::DwgInFields` | `0x1c49bf40`（kernal） | ver u8（<12）；>1 d8、>2 d10、>3 tbf（bit0/bit1 读计数+软指针）、>4 `TEntityFields`、>5 `TDbXDataMap::dwgInFields`（`+0xd0`） |
| `TDbXDataMap::dwgInFields` | `0x1c499140`（kernal） | `TDBXDATAMAP_BLOCK_BEGIN_`/`END_` 字符串键；类型：3=int32、5=double、8/0x4009=string、0x13=软指针、0x15=硬指针、0x4005/0x4006=Point3d、0x4007/0x4008=Vector3d（每 3×BitDouble）；`$vector3d` 后缀读入时替换为空格并 TrimRight |
| `TDbPipeBase::ExplodeOrDraw2d` | `0x180071600` | 调虚函数 `+0x720`=`TDbPipeBase::MakeCurves @0x180072d90`、`+0x728`=`TDbPipeBase::GetCurvesInSide @0x1800723b0`；分别绘制 TComplexCurve 元素 |
| `TDbPipeBase::MakeCurves` | `0x180072d90` | 委托 `TEImpCabletry` slot +0x298 → `0x1800fa630` |
| `TDbPipeBase::GetCurvesInSide` | `0x1800723b0` | 委托 `TEImpCabletry` slot +0x2a0 → `0x1800f56f0` |
| `TEImpCabletry::MakeCurves` | `0x1800fa630` | 读 `TCable`（==2 走弧分支）；否则读 `B/H/Normal/Start/End/Cover`；`V=End−Start`、`P=unit(rotateBy(V,π/2,Normal))`、`off=P·(B/2)`；Normal 平行 Z 分支 append 4 条边（`End+off→End−off→Start−off→Start+off→End+off`）；读 `ShowCntLine`（==0 调 vtbl+0x2d0）、`EdageWidth`、`LineColor`、`SegLen`/`SegShow` 标记 |
| `TEImpCabletry::MakePolyCurve` | `0x1800fafc0` | 同一 4 角点构造闭合 4 顶点 `AcDbPolyline`（`0.5` 常量 `0x18032aff8`、`π/2` `0x18032b018`） |
| `TEImpCabletry::GetCurvesInSide` | `0x1800f56f0` | 读 `Start/End/B/H/Normal`；`HasCenLine!=0` 追加中心线 Start→End（`CenLineWidth`）；`HaveClapboard==1 && ShowClapboard==1` 用 `ClapboardMainBr`/`ClapboardData` 追加隔板线；`|Start.z−End.z|≥0.001` 调 `FUN_1800f0960`（未观测） |
| `FUN_1800fbbf0` | `0x1800fbbf0` | `SegShow!=0 && SegLen≥0.001` 时每 `SegLen` 追加分段标记；标本 `SegShow=0` |
| `TEImpCabletry` 3D 面 | `0x1800fb8c0`（slot +0x2b0） | 4 角点 `AcDbFace`（3D，不重建） |

**数据流（实测 30/30）**：ClassBytes 起点 `ver=6` → `d8`（elec-01=100 / elec-02=150）→ `d10=0` → `tbf=0` → `TEntityFields count=0` → 内联串（AC1018）或文本流（AC1027）`TDBXDATAMAP_BLOCK_BEGIN_`/`END_` → `BitShort` ifVer=1（2 个硬指针在句柄流）→ `BitShort` pipeVer=2 → `BitLong` 边数=0 → `BitLong` 软指针数=0 → `BitShort` ownVer=1；其后为句柄流/尾部字节（不消费）。

**XDataMap 实测键集（30 实例）**：`Start`(0x4005)、`End`(0x4005)、`Normal$vector3d`(0x4007，归一 +Z；1 例原始 Z=466668006.25)、`B`(5：200/300/400/600)、`H`(5：100/150)、`Cover`(3：0)、`Style`(3：0)、`ShowCntLine`(3：1)、`HasCenLine`(3：0)、`HaveClapboard`(3：0)、`ShowClapboard`(3：0)、`ClapboardData`(8：空)、`ClapboardMainBr$vector3d`(0x4007)、`SegShow`(3：0，部分实例缺省)、`SegLen`(5：0，部分实例缺省)、`LineColor`(3：256)、`EdageWidth`(5：0)、`CenLineWidth`(5：0)、`Type`(8：`C-01-10-2/3/4`、`C-01-15-3`)、`Cabletray_Layer`(8：`CABLETRAY`/`CABLETRAY_WEAK`/`CABLETRAY_RADIO`)、`DXF`=`TCH_CABLETRY`、`FitSrv`=`CabFit`、`EAppType`/`Runtime`/`EdageWeight`/`DClnFlag`/`BigSpan`/`CenWeight`/`Corner`/`El`/`No`、`IdCNT1/IdCNT2/Thisid`(0x13/0x15 句柄指针)。

## 3. 实现设计

- **Core**：新增 `src/CadAgent.Core/Cad/Tarch/TchCableTrayDecoder.cs`：
  - `TchCableTrayGeom(Version, InterfacesVersion, PipeVersion, OwnVersion, StartX/Y/Z, EndX/Y/Z, Width, Height, NormalX/Y/Z, Cover, Style, ShowCntLine, HasCenLine, HaveClapboard, ShowClapboard, SegShow, SegLen, LineColor, Type, CabletrayLayer, Corners, Edges)`；
  - `Decode(main, textStream)`：ver=6 legacy（有文本流时 XDataMap 串走 `ReadUtf16String`，否则走内联 ANSI）；专用 `ParseXDataMap` 支持类型 3/5/8/0x13/0x15/0x4005..0x4009；之后按 RE 顺序校验 ifVer=1、pipeVer=2、边数=0、软指针数=0、ownVer∈{0,1}；
  - `Build`：校验并提取 `Start/End/B/H/Normal$vector3d`；要求 Normal 归一后平行 +Z（含超大缩放），`Start≠End`，`B>0`，`H≥0`；Rodrigues `rotateBy(dir, π/2, Normal)` 求 `off`，生成 4 角点/4 条边。
- **Core 支持矩阵**：`TchSupportMatrix` 增 `TCH_CABLETRY`（`TchCableTrayDecoder`；Evidence=`2 有样标本 30/30（elec-tdbe-01 7、elec-tdbe-02 23；其余 0；矩形轮廓 4 条开放边折线）`），25 → 26 条。
- **Data**：`TchOverlay.CableTrays`（init 默认空；`IsEmpty` 覆盖）；`TchOverlayDecoder` 增 `TCH_CABLETRY` 分支（4 条开放 `TchGeomPolyline`）；`TchOverlayStore` 侧车加性 `cableTrays`（复用 `WallDto`；旧侧车缺省/null 为空，坏元素 fail-closed）；`TchSessionSupportMatrix.For` 计入 `CableTrays`。
- **View**：`TchRenderItems.Build` 追加 `AddGeometry(overlay.CableTrays)`（模型空间开放折线，块内/纸面跳过，`<2` 点跳过，句柄 `tch:{handle}:{i}`，只读）。
- **侧车重建**：`DrawingSession` working 分支 `missingSupported` 泛化判定自动覆盖缺 `cableTrays` 旧侧车。

## 4. 验收与测试

- **Core** `TchCableTrayDecoderTests`（56 例）：legacy 内联 + 文本流正向；竖跑/横跑矩形角点顺序与符号；指针类型键 0x13/0x15 忽略；缺省可选元数据默认（Cover=1/SegLen=2000/LineColor=-1）；0x4006/0x4008 备选类型；非零 entity field 跳过；超大 Normal 缩放归一；负向：null/空/截断、缺文本流/文本流截断、未知 ver（0/4/5/7/10/11/255）、tbf 1/2/3、非有限 d8/d10、非法 entity field 类型、坏 map 前缀、未知 map 类型 1/99、缺 Start/End/B/Normal、B 0/负/NaN/Inf/类型 3、H 负/NaN/Inf、Start==End、坐标 NaN/Inf、Normal 零/-Z/非 Z/NaN、TCable 键出现、HasCenLine=1、ShowCntLine 0/2、HaveClapboard/ShowClapboard=1、ClapboardData 非空、SegShow=1、SegLen 负、Cover -1/2/256、Style=1、DXF 名不匹配、int 键类型错、ifVer 0/2/3、pipeVer 0/1/3/4/5、边数/软指针数非 0、ownVer 2/3/255、ownVer=0 正向。
- **Data** `TchCableTraySpecimenTests`（3 例）：elec-tdbe-01 7/7（内联串、B/H/Type 分布、样本角点坐标）；elec-tdbe-02 23/23（文本流、B 分布、样本角点坐标）；零分母 arch-s1/s2/s3 无载荷无 overlay 记录。
- **Data** `TchOverlayStoreTests`：`SaveThenLoad_RoundTripsCableTrays`、`Load_OldSidecarWithoutCableTrays_LoadsEmptyCableTrays`；`TchSessionSupportMatrixTests.For_CableTrayOverlay_LightsOnlyCableTray` + 计数 26 + 空 overlay 显式 `TCH_CABLETRY` false。
- **Core** `TchSupportMatrixTests`：`TCH_CABLETRY` / ` tch_cabletry ` 大小写/空白 true，计数 26，Evidence 含 30/30。
- **View** `TchRenderItemsTests.Build_CableTrayInjectedAsLockedOpenPolylines_BlockScopedAndShortSkipped`。
- 全量门禁见 §8 closure。

## 5. fail-closed 允许位 / 子集与拒绝分支

| 字段 | 允许子集 | 拒绝分支（任一即返回 null）及负向用例 |
| --- | --- | --- |
| 容器 ver | ==6 legacy（内联/文本流） | 其它（`Decode_UnsupportedVersion_FailClosed` 7 行） |
| tbf | ==0 | 1/2/3（`Decode_TbfPointerFlags_FailClosed`） |
| d8/d10 | 有限 | NaN/Inf（`Decode_NonFiniteHeaderDoubles_FailClosed`） |
| EntityFields | 合法类型表 | 未知类型（`Decode_InvalidEntityFieldType_FailClosed`） |
| XDataMap | 类型 3/5/8/0x13/0x15/0x4005..0x4009；有限值 | 未知类型（`Decode_UnknownMapType_FailClosed`）、坏前缀（`Decode_MapBeginWrong_FailClosed`） |
| Start/End | 0x4005/0x4006 有限且不重合 | 缺键（`Decode_MissingRequiredKeys_FailClosed`）、重合（`Decode_StartEqualsEnd_FailClosed`）、非有限（`Decode_NonFiniteCoordinates_FailClosed`） |
| B | 类型 5 且 0<B<∞ | 0/负/NaN/Inf（`Decode_WidthBad_FailClosed`）、类型 3（`Decode_WidthWrongType_FailClosed`） |
| H | 类型 5 且 ≥0 有限 | 负/NaN/Inf（`Decode_HeightBad_FailClosed`） |
| Normal | 类型 0x4007/0x4008；归一后 ≈(0,0,1) | 零/-Z/非 Z/NaN（`Decode_NormalNotParallelZOrInvalid_FailClosed`） |
| TCable | 必须缺省 | 出现即拒绝（`Decode_TCableKeyPresent_FailClosed`） |
| ShowCntLine | ==1（缺省 -1 拒绝） | 0/2（`Decode_CenterLineBranches_FailClosed`） |
| HasCenLine | ==0 | 1（同上） |
| HaveClapboard/ShowClapboard | ==0（缺省 -1 拒绝） | 1（`Decode_ClapboardBranches_FailClosed`） |
| ClapboardData | 空串/缺省 | 非空（`Decode_ClapboardBranches_FailClosed`） |
| SegShow / SegLen | SegShow==0；SegLen 有限 ≥0 | SegShow=1、SegLen<0（`Decode_SegmentBreak_FailClosed`） |
| Cover | 0/1（缺省 1） | -1/2/256（`Decode_CoverAndStyleBad_FailClosed`） |
| Style | ==0 | 1（同上） |
| DXF | 缺省或 `TCH_CABLETRY` | 其它（`Decode_DxfNameMismatch_FailClosed`） |
| Int 键类型 | 必须 type 3 | type 5（`Decode_IntKeyWrongType_FailClosed`） |
| ifVer | ==1 | 0/2/3（`Decode_InterfacesVersionUnsupported_FailClosed`） |
| pipeVer | ==2 | 0/1/3/4/5（`Decode_PipeVersionUnsupported_FailClosed`） |
| 边数 / 软指针数 | ==0 | 1（`Decode_EdgesOrPointersNonZero_FailClosed`） |
| ownVer | 0/1 | 2/3/255（`Decode_OwnVersionUnsupported_FailClosed`）；0 正向（`Decode_OwnVersionZero_Accepted`） |

## 6. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchCableTrayDecoder` / `TchCableTrayGeom` | 新增 Core 解码器与模型（legacy ver6；矩形轮廓 4 边） |
| `TchOverlay` | 新增 `CableTrays`（init 默认空；`IsEmpty` 覆盖） |
| `TchOverlayDecoder` | `TCH_CABLETRY` 进 `CableTrays`（不进 Walls/Texts 等） |
| `TchOverlayStore` | `tch-overlay.json` 加性字段 `cableTrays`；旧侧车缺省/null 为空；坏元素 fail-closed |
| `TchSupportMatrix` | 新增 `TCH_CABLETRY` 登记项（静态矩阵 25 → 26 条） |
| `TchSessionSupportMatrix` | `CableTrays` 计入产物 |
| `TchRenderItems` | 模型空间桥架 4 边渲染为只读开放折线 `tch:{handle}:{i}`；块内/纸面不渲染 |
| 侧车旧数据 | 缺 `cableTrays` 自动源重建（泛化 missingSupported） |

## 7. 披露（未重建）

- 非 XY 平面法向桥架：`MakeCurves` 非 Z 法向分支（3 边 + Cover 条件）未重建（fail-closed）。
- 弧形桥架 `TCable==2`（`FUN_1800f96a0`/`Mid`）：fail-closed。
- 中心线（`HasCenLine`/`ShowCntLine==0`）、隔板（`HaveClapboard`/`ShowClapboard`/`ClapboardData`）、分段标记（`SegShow`/`SegLen`）：fail-closed。
- 3D 面（`0x1800fb8c0` AcDbFace）：不重建。
- `LineColor`/`EdageWidth`/`EdageWeight`/`CenLineWidth`/`CenWeight`/`DClnFlag`/`Type`/`Cabletray_Layer`/`ClapboardMainBr$vector3d` 解码披露，不改渲染样式。
- `TDbPipeBase` 边表 / 软指针 / `ifVer≥2` / `pipeVer≥3` 流加密分支：无标本，fail-closed。

## 8. Closure（2026-12-31 实测）

- **交付**：`TchCableTrayDecoder`（legacy ver6 内联/文本流双串路 + XDataMap 全量解析 + `MakeCurves/MakePolyCurve` 矩形轮廓 4 边重建）；`TchOverlay.CableTrays`、侧车 `cableTrays`、静态/会话矩阵点亮（25→26）、View 开放折线渲染；负向用例 40+ 条覆盖全部 fail-closed 分支。
- **标本实测**：elec-tdbe-01 7/7、elec-tdbe-02 23/23（合计 30/30）；arch-s1/s2/s3 零分母。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5393 通过 / 0 失败 / 47 跳过**（11 项目全绿；较 Task 1 的 5328 新增 65 例：Core 解码 56 + Core 矩阵 Theory 行 2、Data 标本 3 + 侧车 2 + 会话矩阵 1、View 渲染 1；基线 47 跳过不变）。
- **残余**：同 §7。
