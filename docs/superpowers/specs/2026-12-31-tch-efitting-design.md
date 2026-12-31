# TCH 读写缺口闭环 · Task 3：TCH_EFITTING（TDbEFitting）设计 spec

**日期**：2026-12-31　**状态**：已实现（closure 见 §8）　**前置**：Task 2（`TCH_CABLETRY`，静态矩阵 26）；父 spec `docs/superpowers/specs/2026-12-31-tch-reverse-gap-inventory-design.md` §1.1（`TCH_EFITTING` 19 实例）

## 0. 目标与范围

**目标**：完成电气附件 `TCH_EFITTING`（`TDbEFitting`）的「RE 规格 → 解码器 → overlay/侧车/支持矩阵/View 点亮 → 合成 + 标本来样断言」闭环（静态矩阵 26 → 27）。

**范围内**：`TDbEFitting::dwgInFields @0x1800303e0`（`tch_pipebase.arx` SHA `6be394e3…`）容器结构化解码：legacy ver=6（AC1018 内联 ANSI 串 / AC1027 文本流 UTF-16 串）的 `TEntityBase::DwgInFields` 公共头 + `TDbInterfacesObj@0x18006cee0`（ifVer=1）+ `TDbFittingBase@0x18003d0d0`（fittingVer=2，边/软指针计数 0）+ `TDbEFitting`（ownVer∈{0,1}），以及 TDbXDataMap 全量解析。2D 轮廓重建按 `FitSrv=CabFit` 造型：
- **弯头**（Runtime=2，`Elbow=1`，Type `C-02A`）：`TDbImpFitting` shape @`0x1800a2920` → `MakeCurves @0x1800dc500` → `Elbow=1` → `FUN_1800dc990` → XY 平面 `FUN_1800ddd30`，`Corner=0` 默认 7 段闭合轮廓折线；
- **三通**（Runtime=5，`Tee=1`，Type `C-03A`）：`TDbImpFitting` shape @`0x180126cc0` → `MakeCurves @0x1801613a0` → `Tee=1` → `FUN_18012ec30` → XY 平面 `FUN_18012edb0`，`Corner=0` 默认 10 段闭合轮廓折线。

进入 `TchOverlay.EFittings`、侧车 `eFittings`、`TchSupportMatrix`（静态 27 条）、`TchSessionSupportMatrix`、`TchRenderItems`。

**范围外 / 残余**：
- 非 XY 平面（法向非 ±Z）的弯头/三通：`FUN_1800dc990` / `FUN_18012ec30` 的 YZ/ZX 分支无标本，fail-closed。
- 弯头其它 `Elbow` 值（2..10、15）：无标本，fail-closed；`bTransFit!=0`、`Tee` 键出现、`EAppType==3`（slot 0x250 追加）、`ShowCntLine!=1`、`Corner!=0` 均 fail-closed。
- 三通其它 `Tee` 值（2..5、7..9）、`InclineFit!=0`：无标本，fail-closed；`bTransFit=1` 仅实现 `EFittingVer==1` 路径（1 例，elec-02 59C3B），其余版本 fail-closed。
- `fittingVer` 0/1（<2 会写 `Thisid`）、`ifVer≥2`、边表/软指针非 0、流加密（fittingVer≥3）：无标本，fail-closed。
- 中心线（`ShowCntLine==0` 追加）、隔板（`HaveClapboard`/`ShowClapboard`/`ClapboardData*`）与 3D（高度 `H`）不重建：fail-closed / 披露。
- `Cover`/`Style`/`DClnFlag`/`LineColor`/`EdageWidth`/`EdageWeight`/`CenWeight`/`CenLineWidth`/`Type`/`Cabletray_Layer`/`MajNor$vector3d`/`MinNor$vector3d`/`Normal$vector3d`/`ClapboardMainBr`/`ClapboardSubBr`/`IdCNT*`/`Thisid` 等解码披露，不改渲染图层/颜色（overlay 取实体图层、View 取该层色）。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_EFITTING 实例 | 解出 | overlay.EFittings | 备注 |
|---|---|---|---|---|---|
| arch-s1 | — | 0 | — | 0 | |
| arch-s2 | — | 0 | — | 0 | |
| arch-s3 | — | 0 | — | 0 | |
| elec-tdbe-01 | AC1018 legacy ver=6（内联串） | 3 | 3 | 3 | 全为弯头（L 700×2 / 500×1；B 400×2 / 200×1；layer WEAK×2 / RADIO×1） |
| elec-tdbe-02 | AC1027 legacy ver=6（文本流 UTF-16） | 16 | 16 | 16 | 弯头 12 + 三通 4（三通含 1 例 bTransFit=1、H=150）；B 全 300 |
| 合计 | — | **19** | **19（100%）** | **19** | |

**样本表**（`TchEFittingSpecimenTests` 逐项断言）：

| 标本 | handle | 类型 | Mid | 首边（P0→P1） |
|---|---|---|---|---|
| elec-tdbe-01 | 101BBA2 | 弯头 L=700 B=400 | (-119523.76193256852, 253766.91259106295) | (-120023.76193256852, 253966.91259106295) → (-119323.76193256852, 253966.91259106295) |
| elec-tdbe-02 | 59C31 | 弯头 L=600 B=300 | (1554370.499999708, 1248975) | (1554820.499999708, 1248825) → (1554220.499999708, 1248825) |
| elec-tdbe-02 | 59C3F | 三通 L1=900 L2=600 B=300 | (1607925, 1220438.5) | (1608375, 1220588.5) → (1607475, 1220588.5) |

## 2. RE 事实（REA/Ghidra 只读）

**模块归属**：`TCH_EFITTING` 类实现 `TDbEFitting` / `TDbFittingBase` / `TDbImpFitting` / `TDbEImpFittingCreatorService` 位于 `C:\Tangent\TArchT20V10\sys22x64\tch_pipebase.arx`（SHA256 `6be394e35d360069d8d10c564004dfc4171883e32d02207b65758b6d62d88614`）；基类 `TEntityBase::DwgInFields` / `TDbXDataMap::dwgInFields` 仍在 `tch_kernal.arx`（SHA256 `0983e339…`）。

| 符号 | 地址 | 事实 |
| --- | --- | --- |
| `TDbEFitting::TDbEFitting` | `0x18002f930` | 父 ctor `TDbFittingBase`；vftable AcDbCurve/TEntityBase |
| `TDbEFitting::dwgInFields` | `0x1800303e0` | `TDbFittingBase::dwgInFields` → ushort ownVer（>1 → 0x12d）→ filer 状态 |
| `TDbEFitting::dwgOutFields` | `0x180030450` | 写 `TDbFittingBase` 后写 ushort `1` |
| `TDbFittingBase::dwgInFields` | `0x18003d0d0` | `TDbInterfacesObj::dwgInFields` → ushort fittingVer（>3 → 0x12d）；<3 legacy：硬指针（filer+0x98）→ `FUN_18005e000`（存 fittingVer）→ impl vtable+400（`0x18005e130`）；<2 写 Thisid |
| `TDbFittingBase::TDbFittingBase` | `0x18003c300` | 分配 0x68 字节 `TDbImpFitting`（`FUN_18005cb80`，vftable `0x18033a1d0`）存 `+0x168` |
| `TDbImpFitting::dwgInFields` | `0x18005e130`（vtable+0x190） | legacy：int 边数 + `TDbExtentsEdge[]` + int 软指针数（句柄流）；再 `FUN_18005de90` 按 XDataMap `FitSrv` 建造型 |
| `TDbImpFitting::MakeCurves` | `0x18005ddd0` | 委托 `impl+0x58` 造型对象的 slot +0x248 |
| `TDbImpFitting::GetCurvesInSide` | `0x18005d740` | 委托 `impl+0x58` 造型对象的 slot +0x258 |
| `FUN_18005de90` | `0x18005de90` | 取 `ServiceDictionary["FitSrv"]` → `create(xdataMap, +0x50)` 保存到 `impl+0x58` |
| `FUN_18000e5c0` | `0x18000e5c0` | 注册 `TDbEImpFittingCreatorService`（`FUN_180030900`，vftable `0x180330fa0`）为 `CabFit` 服务 |
| `TDbEImpFittingCreatorService::create` | `0x180030a30`（vtable+0x38） | 按 XDataMap `Runtime`：2 → `FUN_1800a2920`（vftable `0x180342de8`）；5 → `FUN_180126cc0`（vftable `0x180346de0`）；4/7/10/0x1e 另有造型未观测 → fail-closed |
| Runtime=2 shape `MakeCurves` | `0x1800dc500`（vtable+0x248） | 取 `Elbow`：1 → `FUN_1800dc990`；`EAppType==3` 调 slot +0x250；`ShowCntLine==0` 追加中心线 |
| `FUN_1800dc990`（Elbow=1） | `0x1800dc990` | 取 MajBr/MinBr 平面：∥ZX→`FUN_1800dd780`、∥YZ→`FUN_1800dd1e0`、∥XY→`FUN_1800ddd30`（标本均 XY） |
| `FUN_1800ddd30`（弯头 XY） | `0x1800ddd30` | 读 MajBr/MinBr/Cover/Mid/L/B/H/L1；归一化 MajBr/MinBr；`n = MajBr×MinBr`（旋转轴要求单位向量，即 MajBr⊥MinBr）；`dirA = rot(MajBr,-π/2,n)`、`dirB = rot(MinBr,-π/2,n)`；`conn1 = Mid − MajBr·(L−B/2)`、`conn2 = Mid + MinBr·(L−B/2)`；`P0 = conn1 + dirA·B/2`、`P6 = P0 − dirA·B`、`P2 = conn2 + dirB·B/2`、`P3 = conn2 − dirB·B/2`、`P1 = line(P0,MajBr)∩line(P2,MinBr)`、`P4 = P3 − MinBr·(L−B)/2`、`P5 = P6 + MajBr·(L−B)/2`；Corner=0 追加 7 段 `P0→P1→…→P6→P0`（常量 `0.5` @`0x18032aff8`）。**修正策略（fix round 1）**：本解码器对 `\|u×v\|≠1`（非正交）**fail-closed 拒绝**（ε=1e-6），不隐式归一化——非正交情形无标本，原生 `RotateBy` 在非单位轴下的行为未验证，拒绝避免按 sinθ 缩放产生错误轮廓 |
| Runtime=5 shape `MakeCurves` | `0x1801613a0`（vtable+0x248） | 取 `Tee`：1 → `FUN_18012ec30`；`ShowCntLine==0` 追加中心线 |
| `FUN_18012ec30`（Tee=1） | `0x18012ec30` | 取 MajBr/MinBr 归一化并 `crossProduct(MajBr,MinBr)`：法向⊥XY→`FUN_18012edb0`（标本均 XY） |
| `FUN_18012edb0`（三通 XY） | `0x18012edb0` | 读 Mid/MajBr/MinBr/L1/L2/B/bTransFit/db3/MajBrB/MinBrB；`conn1 = Mid − MajBr·(L1/2)`、`conn3 = Mid + MinBr·(L2−B/2)`；`cutUnit = (L1−B)·0.25`（常量 `0.25` @`0x18032afe8`）；`P0=P10 = conn1 − MinBr·(B/2)`、`P9 = conn1 + MinBr·(B/2)`、`P1 = P0 + MajBr·L1`、`P2 = P1 + MinBr·B`；`db3` 非 0 且 ≠B 时 P0/P9/P10 改用 `db3/2`；`P3 = P2 + MajBr·cutUnit`、`P8 = P9 + MajBr·cutUnit`、`P6 = conn3 − MajBr·(B/2)`、`P5 = P6 + MajBr·B`；bTransFit=0：`P7 = P6 + MinBr·(L2−B−cutUnit)`、`P4 = P5 + MinBr·(L2−B−cutUnit)`；bTransFit=1（EFittingVer==1）：`P6 = conn3 − MajBr·(MinBrB/2)`、`P5 = P6 + MajBr·MinBrB`、`cutUnit = (L1 − max(MajBrB,MinBrB,((db3+MajBrB)·0.25)))·0.25`、`P7 = P6 + MinBr·(L2−(db3+MajBrB)/2−cutUnit)`、`P4 = P5 + 同向量`；Corner=0 追加 10 段 `P0→P1→…→P9→P10(=P0)`。**修正策略（fix round 1）**：bTransFit=1 时 `db3`/`MajBrB`/`MinBrB` 三键**全部必需**且严格 `>0`（缺失/≤0 → fail-closed，避免零宽退化轮廓）；无 `db3≈0→MajBrB` 替身逻辑（该启发式无 RE 地址依据，已删除） |
| `FUN_18012d100`/`FUN_18012d5d0` | — | 三通 YZ/ZX 分支，无标本 → fail-closed |
| `TDbEFitting::GetClapboardColor` | `0x18002fc50` | 读 `EFittingClpColor` 缺省 3（颜色披露，不消费） |
| `TDbEFitting::DownGradeSave` | `0x18002fbc0` | 降级时删 `CableTrayClassification`/`CableTraySysInstruction`（写侧披露） |

**数据流（实测 19/19）**：ClassBytes 起点 `ver=6` → `d8`（elec-01=100 / elec-02=150）→ `d10=0` → `tbf=0` → `TEntityFields count=0` → 内联串（AC1018）或文本流（AC1027）`TDBXDATAMAP_BLOCK_BEGIN_`/`END_` → `BitShort` ifVer=1 → `BitShort` fittingVer=2 → `BitLong` 边数=0 → `BitLong` 软指针数=0 → `BitShort` ownVer=1；其后为句柄流/尾部字节（不消费）。

**XDataMap 实测键集（19 实例）**：
- 共用：`Runtime`(3：2=弯头 15、5=三通 4)、`Mid`(0x4005)、`MajBr$vector3d`/`MinBr$vector3d`/`MajNor$vector3d`/`MinNor$vector3d`(0x4007，XY 平面)、`B`(5：200/300/400)、`H`(5：100/150)、`Cover`(3：0)、`Style`(3：0)、`ShowCntLine`(3：1)、`Corner`(3：0)、`HasCenLine`(3：0)、`DClnFlag`(3：0/1)、`EdageWidth`(5：0)、`EdageWeight`/`CenWeight`/`CenLineWidth`、`FitSrv`=`CabFit`、`Type`(8：`C-02A`/`C-03A`)、`Cabletray_Layer`(8：`CABLETRAY`/`CABLETRAY_WEAK`/`CABLETRAY_RADIO`)、`IdCNT1`/`IdCNT2`/`Thisid`(0x13/0x15 句柄指针)、`connectPoint1`/`connectPoint2`(0x4005，由造型写入)。
- 弯头（15）：`Elbow`(3：1)、`L`(5：500/600/700)、`HaveClapboard`/`ShowClapboard`(3：0)、`ClapboardData`/`ClapboardData2`(8：空)、`ClapboardMainBr$vector3d`/`ClapboardSubBr$vector3d`(0x4007)。
- 三通（4）：`Tee`(3：1)、`L1`(5：900/1000)、`L2`(5：600/700)、`bTransFit`(3：0/1)、`InclineFit`(3：0)、`Normal$vector3d`(0x4007)、`connectPoint3`(0x4005)、`IdCNT3`(0x13)、`EFittingVer`(3：1)、`El`/`db3`/`MajBrB`/`MinBrB`(5，仅 bTransFit=1 例齐全)。

## 3. 实现设计

- **Core**：新增 `src/CadAgent.Core/Cad/Tarch/TchEFittingDecoder.cs`：
  - `TchEFittingGeom(...)` 含容器版本、`Kind`(1=弯头/2=三通)、`Mid`/`MajBr`/`MinBr`/法向、`L/L1/L2/B/H`、`Cover/Style/ShowCntLine/Corner/Elbow/Tee/BTransFit/Db3/MajBrB/MinBrB/LineColor/Type/CabletrayLayer`、`Edges`；
  - `Decode(main, textStream)`：legacy ver=6（有文本流走 `ReadUtf16String`，否则内联 ANSI）；`ParseXDataMap` 支持 3/5/8/0x13/0x15/0x4005..0x4009；容器顺序 ifVer=1、fittingVer=2、边数=0、软指针数=0、ownVer∈{0,1}；
  - `Build`：按 `Runtime` 分派弯头/三通；校验 FitSrv=`CabFit`、Corner=0、ShowCntLine=1、HasCenLine=0、无隔板、EAppType≠3、Cover∈{0,1}、Style=0、B>0、H≥0、L/L1/L2>0、MajBr/MinBr 非零且正交（`||u×v|−1|≤1e-6`，否则 fail-closed）、法向 ±Z（仅 XY 平面）；三通 bTransFit=1 要求 `EFittingVer==1` 且 `db3`/`MajBrB`/`MinBrB` 三键必需、有限、严格 `>0`；按 §2 公式生成 7/10 段开放边折线。
- **Core 支持矩阵**：`TchSupportMatrix` 增 `TCH_EFITTING`（`TchEFittingDecoder`；Evidence=`2 有样标本 19/19（elec-tdbe-01 3、elec-tdbe-02 16；其余 0；弯头 7 段/三通 10 段轮廓开放边折线）`），26 → 27 条。
- **Data**：`TchOverlay.EFittings`（init 默认空；`IsEmpty` 覆盖）；`TchOverlayDecoder` 增 `TCH_EFITTING` 分支；`TchOverlayStore` 侧车加性 `eFittings`（复用 `WallDto`；旧侧车缺省/null 为空，坏元素 fail-closed）；`TchSessionSupportMatrix.For` 计入 `EFittings`。
- **View**：`TchRenderItems.Build` 追加 `AddGeometry(overlay.EFittings)`（模型空间开放折线，块内/纸面跳过，`<2` 点跳过，句柄 `tch:{handle}:{i}`，只读）。
- **侧车重建**：`DrawingSession` working 分支 `missingSupported` 泛化判定自动覆盖缺 `eFittings` 旧侧车。

## 4. 验收与测试

- **Core** `TchEFittingDecoderTests`（30 方法 / 45 执行例）：弯头内联/文本流正向（7 段与坐标）、三通文本流正向（10 段与坐标）、bTransFit=1 三通正向、ownVer=0 正向、指针类型键与缺省可选字段默认；负向：null/空/截断、未知 ver（7 值）、tbf 1/2/3、非有限 d8/d10、非法 entity field 类型、坏 map 前缀、未知 map 类型、缺 Mid/MajBr/MinBr/B/L、Runtime 0/1/3/7/30、FitSrv 错/缺、Corner 1..4、ShowCntLine 0/缺、HasCenLine=1、隔板三字段触发、EAppType=3、Cover -1/2、Style=1、B 0/负/NaN/Inf/类型 3、H 负/NaN/Inf、L 0/NaN、方向零/平行/非正交（弯头+三通，`Decode_NonOrthogonalAxes_FailClosed`）/非 XY/类型错、Elbow 缺/2/bTransFit=1/Tee 键、Tee 缺/2/InclineFit=1/bTransFit=2/L1 0/L2 负/Elbow 键/bTransFit=1 缺 EFittingVer/MajNor 类型错/非 XY、bTransFit=1 缺 db3/MajBrB/MinBrB（`Decode_TeeBTransFit1_MissingWidthKey_FailClosed`）与 ≤0/NaN/Inf（`Decode_TeeBTransFit1_NonPositiveWidth_FailClosed`）、ifVer 0/2、fittingVer 0/1/3、边数/软指针数=1、ownVer 2/3/255、Runtime/Mid/Type/FitSrv 类型错。
- **Data** `TchEFittingSpecimenTests`（3 例）：elec-tdbe-01 3/3（内联串、L/B/layer 分布、样本坐标）；elec-tdbe-02 16/16（文本流、弯头 12/三通 4、H 分布、bTransFit=1 1 例、样本坐标）；零分母 arch-s1/s2/s3 无载荷无 overlay 记录。
- **Data** `TchOverlayStoreTests`：`SaveThenLoad_RoundTripsEFittings`、`Load_OldSidecarWithoutEFittings_LoadsEmptyEFittings`、`Load_SidecarWithBadEFittingElement_FailClosed`；`TchSessionSupportMatrixTests.For_EFittingOverlay_LightsOnlyEFitting` + 计数 27 + 空 overlay 显式 `TCH_EFITTING` false。
- **Core** `TchSupportMatrixTests`：`TCH_EFITTING` / ` tch_efitting ` 大小写/空白 true，计数 27，Evidence 含 19/19。
- **View** `TchRenderItemsTests.Build_EFittingInjectedAsLockedOpenPolylines_BlockScopedAndShortSkipped`；`TchSupportMatrixLightUpTests`（elec-01 支持数 201→204、未解析 4→1、折线 106→127、样本 `tch:101BBA2:0`）。
- 全量门禁见 §8 closure。

## 5. fail-closed 允许位 / 子集与拒绝分支

| 字段 | 允许子集 | 拒绝分支（任一即返回 null）及负向用例 |
| --- | --- | --- |
| 容器 ver | ==6 legacy（内联/文本流） | 其它（`Decode_UnsupportedVersion_FailClosed`） |
| tbf | ==0 | 1/2/3（`Decode_TbfPointerFlags_FailClosed`） |
| d8/d10 | 有限 | NaN/Inf（`Decode_NonFiniteHeaderDoubles_FailClosed`） |
| EntityFields | 合法类型表 | 未知类型 99（`Decode_InvalidEntityFieldType_FailClosed`） |
| XDataMap | 类型 3/5/8/0x13/0x15/0x4005..0x4009；有限值 | 未知类型 77（`Decode_UnknownMapType_FailClosed`）、坏前缀（`Decode_MapBeginWrong_FailClosed`） |
| Mid/MajBr/MinBr/B/L | 存在且类型正确、有限 | 缺键（`Decode_MissingRequiredKey_FailClosed`）、类型错（`Decode_WrongTypeMaps_FailClosed`）、B/L 越界（`Decode_DimensionsBad_FailClosed`） |
| Runtime | 2 或 5 | 0/1/3/7/30（`Decode_RuntimeUnsupported_FailClosed`） |
| FitSrv | ==`CabFit` | 其它/缺失（`Decode_FitSrvMismatch_FailClosed`） |
| Corner | ==0 | 1/2/3/4（`Decode_CornerUnsupported_FailClosed`） |
| ShowCntLine | ==1 | 0/缺失（`Decode_CenterLineAndClapboardBranches_FailClosed`） |
| HasCenLine | ==0 | 1（同上） |
| HaveClapboard/ShowClapboard/ClapboardData/2 | 0/空 | 触发即拒绝（同上） |
| EAppType | 缺失或 !=3 | 3（`Decode_EAppType3_FailClosed`） |
| Cover / Style | 0/1；Style==0 | Cover -1/2、Style=1（`Decode_CoverAndStyleBad_FailClosed`） |
| B / H / L | B>0；H≥0；L>0；有限 | （`Decode_DimensionsBad_FailClosed`） |
| MajBr/MinBr 方向 | 类型 0x4007/0x4008，非零，正交（`\|u×v\|=1±1e-6`），法向 ±Z | 零/平行/非正交/非 XY/类型错（`Decode_BadDirections_FailClosed`、`Decode_NonOrthogonalAxes_FailClosed`） |
| MajNor/MinNor/Normal | 出现则有限向量 | 类型错（`Decode_TeeUnsupported_FailClosed`） |
| 弯头 Elbow / bTransFit / Tee 键 | Elbow==1；bTransFit==0；无 Tee 键 | 缺/非 1/bTransFit=1/Tee 键（`Decode_ElbowUnsupported_FailClosed`） |
| 三通 Tee / InclineFit / bTransFit / Elbow 键 | Tee==1；InclineFit==0；bTransFit∈{0,1}；无 Elbow 键 | 缺/非 1/InclineFit=1/bTransFit=2/L1 0/L2 负/Elbow 键（`Decode_TeeUnsupported_FailClosed`） |
| bTransFit=1 版本 | `EFittingVer==1` | 缺失或非 1（同上） |
| bTransFit=1 宽度键 | `db3`/`MajBrB`/`MinBrB` 三键必需、有限、严格 `>0` | 缺键、0、负、NaN/Inf（`Decode_TeeBTransFit1_MissingWidthKey_FailClosed`、`Decode_TeeBTransFit1_NonPositiveWidth_FailClosed`） |
| ifVer / fittingVer | ==1；==2 | 0/2；0/1/3（`Decode_ContainerVersionsAndCounts_FailClosed`） |
| 边数 / 软指针数 | ==0 | 1（同上） |
| ownVer | 0/1 | 2/3/255（同上）；0 正向（`Decode_OwnVersionZero_Accepted`） |

## 6. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchEFittingDecoder` / `TchEFittingGeom` | 新增 Core 解码器与模型（legacy ver6；弯头 7 段 / 三通 10 段轮廓） |
| `TchOverlay` | 新增 `EFittings`（init 默认空；`IsEmpty` 覆盖） |
| `TchOverlayDecoder` | `TCH_EFITTING` 进 `EFittings`（不进 Walls/Texts 等） |
| `TchOverlayStore` | `tch-overlay.json` 加性字段 `eFittings`；旧侧车缺省/null 为空；坏元素 fail-closed |
| `TchSupportMatrix` | 新增 `TCH_EFITTING` 登记项（静态矩阵 26 → 27 条） |
| `TchSessionSupportMatrix` | `EFittings` 计入产物 |
| `TchRenderItems` | 模型空间电气附件轮廓段渲染为只读开放折线 `tch:{handle}:{i}`；块内/纸面不渲染 |
| 侧车旧数据 | 缺 `eFittings` 自动源重建（泛化 missingSupported） |

## 7. 披露（未重建）

- 非 XY 平面（YZ/ZX）弯头与三通分支：fail-closed。
- MajBr/MinBr 非正交（`|u×v|≠1`）：无标本，旋转轴非单位时原生行为未验证 → fail-closed（不隐式归一化）。
- 三通 bTransFit=1 的 `db3`/`MajBrB`/`MinBrB` 缺失或 ≤0：fail-closed（避免零宽退化轮廓）；无 `db3≈0→MajBrB` 替身逻辑。
- 弯头其它 `Elbow`（2..10、15）、三通其它 `Tee`（2..5、7..9）、`InclineFit!=0`、弯头 `EAppType==3`、`Corner!=0` 圆角/倒角分支：fail-closed。
- 中心线（`ShowCntLine==0`）、隔板（`HaveClapboard`/`ShowClapboard`/`ClapboardData*`）、3D（`H` 高度面）：fail-closed / 不重建。
- `Cover`/`Style`/`DClnFlag`/`LineColor`/`EdageWidth`/`EdageWeight`/`CenWeight`/`CenLineWidth`/`Type`/`Cabletray_Layer`/`MajNor`/`MinNor`/`Normal`/`ClapboardMainBr`/`ClapboardSubBr` 解码披露，不改渲染样式。
- `fittingVer<2`（Thisid 写入）、`ifVer≥2`、`fittingVer≥3` 流加密、边表/软指针非 0：无标本，fail-closed。
- `TDbEFitting::DownGradeSave` 删除的 `CableTrayClassification`/`CableTraySysInstruction` 仅写侧披露。

## 8. Closure（2026-12-31 实测）

- **交付**：`TchEFittingDecoder`（legacy ver6 内联/文本流双串路 + XDataMap 全量解析 + 弯头/三通 XY 轮廓 7/10 段重建）；`TchOverlay.EFittings`、侧车 `eFittings`、静态/会话矩阵点亮（26→27）、View 开放折线渲染；负向用例覆盖全部 fail-closed 分支。
- **标本实测**：elec-tdbe-01 3/3、elec-tdbe-02 16/16（合计 19/19）；arch-s1/s2/s3 零分母。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5441 通过 / 0 失败 / 47 跳过**（11 项目全绿；较 Task 2 的 5393 新增 48 例：Core 解码 38 + Core 矩阵 Theory 行 2、Data 标本 3 + 侧车 3 + 会话矩阵 1、View 渲染 1；基线 47 跳过不变）。
- **残余**：同 §7。
