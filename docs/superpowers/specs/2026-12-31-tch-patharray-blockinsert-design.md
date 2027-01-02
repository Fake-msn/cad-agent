# TCH 读写缺口闭环 · Task 6：TCH_PATH_ARRAY（TDbPolyPathArray）+ TCH_BLOCK_INSERT（TDbBlockInsert）设计 spec

**日期**：2026-12-31　**状态**：已实现（closure 见 §8）　**前置**：Task 5（静态矩阵 33）；父 spec `docs/superpowers/specs/2026-12-31-tch-reverse-gap-inventory-design.md` §1.1（`TCH_PATH_ARRAY` 12 + `TCH_BLOCK_INSERT` 8）

## 0. 目标与范围

**目标**：完成 `TCH_PATH_ARRAY`（`TDbPolyPathArray`，census：arch-s1 3 + arch-s2 9 = **12**）与 `TCH_BLOCK_INSERT`（`TDbBlockInsert`，census：arch-s1 **8**）的「RE 规格 → 解码器 → overlay/侧车/支持矩阵/View 点亮 → 合成 + 标本来样断言」闭环（静态矩阵 33 → 35）。

**范围内**：
- `TCH_PATH_ARRAY`：`TDbPolyPathArray::dwgInFields @0x1c2fdd60` + `TDbPolyCurveEnt::dwgInFields @0x1c514260` + `TDbCurveEntity::dwgInFields @0x1c4a2f40` + `TEntityBase::DwgInFields @0x1c49bf40` 字段序；两种真实容器（均在标本观测）：
  - **ver=5 legacy**（AC1018，arch-s2 9）：`TEntityBase` 旧路（d8/d10/tbf=1/计数 0 + 空引用表）+ `TDbPolyCurveEnt own=0`（软指针 + TGGePoly2D 顶点含 bulge + bool flag + 法向）+ `TDbPolyPathArray own=2`（硬指针块 id + `+0x208` double + `+0x218` flags + `+0x210` double）。
  - **ver=10 stream**（AC1027 V8，arch-s1 3）：`TEntityBase` ver>=9 新路（key=0x11 + 布局 GUID + `TgDataEncrypt` 文本流串 + 空 XDataMap + GUID2 + 末尾字节）+ `TDbPolyCurveEnt own=1/own18=0x11`（软指针 + 文本流计数/顶点 bulge/flag + 主流点/向量流内序 `(Y,Z,X)` 重排）+ `TDbPolyPathArray own=3/own18=0x11`（硬指针块 id + 3 个加密标量）。
- 2D 输出：`ExplodeOrDraw2d @0x1c2fc290` 沿路径布置**块引用阵列**（`GetUnitWidth @0x1c2fd310` = `GetScaleY @0x1c2fcfa0` × 块包围盒宽；`IsEqualScale/IsAutoExpand/IsReversed/GetBaseType` 读 `+0x218`）；块定义（`+0x200` 句柄）与包围盒不在 TCH 载荷内 → 块引用阵列**不重建**（披露）；overlay 仅输出载荷自带的 `TGGePoly2D` 路径折线（顶点 + bulge 细分，开放折线）→ 进入 `TchOverlay.PathArrays` / 侧车 `pathArrays` / `TchSupportMatrix`（静态 35 条）/ `TchSessionSupportMatrix` / `TchRenderItems`（模型空间开放折线，`≥2` 点）。
- `TCH_BLOCK_INSERT`：`TDbBlockInsert::dwgInFields @0x1c4e8100` + `TEntityBase::DwgInFields @0x1c49bf40`；标本（arch-s1 AC1027 8 实例）类数据布局 = **AcDbBlockReference 标准字段块**（插入点 3BD、dataFlags 2bit + 缩放、旋转 BD、挤出 3BD、hasAtts 1bit；解析边界与后续字段 8/8 精确对齐）+ `TDbBlockInsert own`（byte ver=4、byte mask=0、硬指针 `+0x158`）+ `TEntityBase` ver>=9 新路（ver=10、key=0x11、d8=50、d10=0、tbf=1、计数字段 5（ver>6 存 n+5 → 0 指针）、空 XDataMap、GUID2、末尾字节）。
- `TCH_BLOCK_INSERT` 2D 输出：`subWorldDraw @0x1c4e9d60` 为块引用绘制（块表记录句柄 `+0x1176`）；块定义内容不在 TCH 载荷内 → 仅输出插入点 1 点定位标记（与 TCH_EQUIPMENT/阀门/法兰同口径，View 按 `<2` 点跳过）→ 进入 `TchOverlay.BlockInserts` / 侧车 `blockInserts` / `TchSupportMatrix` / `TchSessionSupportMatrix` / `TchRenderItems`。

**范围外 / 残余**：
- `TCH_PATH_ARRAY` 块引用阵列重建（`ExplodeOrDraw2d` 的 `TAcDbBlockRefData` 多实例排列、`GetBlockExtents`、`GetScaleY` 缺省/回退公式、`TchGeLib::Tasdhsh2dd3hsj123`/`g_bMakeBlock`/`Tas8dhs8hddhsj123` 全局开关、`TchExport::GetBlockExtents` 查询）依赖块定义，不在载荷内 → 不重建（披露）。
- `TCH_PATH_ARRAY` 闭合路径（`TGGePoly2D` flag=1）未观测 → fail-closed。
- `TCH_BLOCK_INSERT` 块内几何/属性（`hasAtts`、owned objects）、`ver=1` 的 `_Get2DBlockId` → `GetBlock2dFromBlock3d` 派生路径、`IsMultiView`（mask bit2）与 ver==2 读期 `mask |= 8` 路径、`ver 1/2/3`、`mask != 0`、TEntityBase ver 9/11 与 key != 0x11、dataFlags 1/3、非 `(0,0,1)` 挤出：未观测或依赖运行期/块表 → fail-closed。
- 3D、线型/图层/颜色（`GetDefaultLayer @0x1c2fcec0` 等）、`XDataMap` 非空条目、`TEntityFields` 非空、句柄流残余字节：不消费/fail-closed。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_PATH_ARRAY | 解出 | overlay.PathArrays | 关键分布 |
|---|---|---|---|---|---|
| arch-s1 | AC1027 stream ver=10 / ver18=0x11 | 3 | 3 | 3 | polyOwn=1/own18=0x11；arrOwn=3/own18=0x11；d8=50；d10=0；tbf=1（计数 5→0 指针）；空 XDataMap；2 顶点；flag=0；向量 (0,0,1)；d208=120；flags218=0；d210=1；块句柄 0x26BA |
| arch-s2 | AC1018 legacy ver=5 | 9 | 9 | 9 | polyOwn=0；arrOwn=2；d8=500×8 + 1×1（块内 1B47）；d10=0；tbf=1（计数 0）；顶点 2×6/3×1/4×1/6×1；flag=0；d208=0.3×4 + 0.5×5；flags218=8×8 + 4×1；d210=1；块句柄 0x0A4A×4 + 0x0D16×5 |
| arch-s3 | — | 0 | — | 0 | 零分母 |
| elec-tdbe-01 | — | 0 | — | 0 | 零分母 |
| elec-tdbe-02 | — | 0 | — | 0 | 零分母 |
| 合计 | — | **12** | **12（100%）** | **12** | — |

| 标本 | 容器 | TCH_BLOCK_INSERT | 解出 | overlay.BlockInserts | 关键分布 |
|---|---|---|---|---|---|
| arch-s1 | AC1027（AcDbBlockReference 字段块 + own ver=4 + TEntityBase ver=10 文本流） | 8 | 8 | 8 | dataFlags 0×6 / 2×2；XScale 1+ulp；Y=-1-ulp×6 / 1+ulp×2（与 X 同值）；旋转 π/2×4 / 3π/2×4；挤出 (0,0,1)；hasAtts=0；own ver=4；mask=0；块表句柄 0x1176；own 块 id=0；TEntityBase ver=10/key=0x11/d8=50/d10=0/tbf=1/计数 5 |
| arch-s2 / arch-s3 / elec-tdbe-01 / elec-tdbe-02 | — | 0 | — | 0 | 零分母（其余 4 标本） |
| 合计 | — | **8** | **8（100%）** | **8** | — |

**样本表**（`TchPathArraySpecimenTests` / `TchBlockInsertSpecimenTests` 逐项断言）：

| 标本 | handle | 类 | 关键值 |
|---|---|---|---|
| arch-s1 | 3507 | TCH_PATH_ARRAY | 世界顶点 (405526.1474907928, 41827.707772545284, 0, bulge 0) → (409926.1474907928, 41827.707772545284)；block2d 0x26BA；d208=120；flags218=0 |
| arch-s1 | 3508 / 3509 | TCH_PATH_ARRAY | 3508 v0.x=412626.1474907781 / v1.x=414641.7202188333；3509 v0.x=401690.2625492511 / v1.x=404126.1474907928 |
| arch-s2 | A49 | TCH_PATH_ARRAY | 世界顶点 (17009186.01285471, 30179603.118775792) → (17022876.84042319, 30203711.97327969)；block2d 0x0A4A；d208=0.3；flags218=8 |
| arch-s2 | 1B47 | TCH_PATH_ARRAY | 块内（EntityMode=0、owner=6952 → Space `block:…`）；d8=1；block2d 0x0D16；flags218=4；d208=0.5；局部顶点 (3.0521322820859496, -0.24724818766844692) → (9.915272489022755, -4.144657296674268) |
| arch-s1 | 1173 | TCH_BLOCK_INSERT | 插入点 (-43036.55413867463, 68651.23185211263, 0)；dataFlags=0（X=1+ulp、Y=-1-ulp、Z=1+ulp）；旋转 π/2；块表 0x1176；own 块 id 0 |
| arch-s1 | 1183 | TCH_BLOCK_INSERT | 插入点 (-43056.54428113837, 69158.06250419558, 0)；dataFlags=2（单值 1+ulp×3）；旋转 3π/2 |
| arch-s1 | 12BB | TCH_BLOCK_INSERT | 插入点 (-60367.91435858025, 67163.21058775748, 0) |

## 2. RE 事实（REA/Ghidra 只读，`tch_kernal.arx` SHA256 `0983e339999b4639266ab56071be05840e1c201e9a254098c6f0a41cc2f41c85`）

| 符号 | 地址 | 事实 |
| --- | --- | --- |
| `TDbPolyPathArray::rxInit`/`desc` | `0x1c2fe0f0`/`0x1c2fe0c0` | 类 `TDbPolyPathArray`，DxfName `TCH_PATH_ARRAY`（`0x1c760270` 引用） |
| `TDbPolyPathArray::TDbPolyPathArray` | `0x1c2fb2e0` | 缺省：`+0x200`(块 id)=0、`+0x208`=1.0、`+0x210`=1.0、`+0x218`(flags)=0 |
| `TDbPolyPathArray::dwgInFields` | `0x1c2fdd60` | `TDbPolyCurveEnt::dwgInFields` → byte own（>3 → 0x12d）；<3 legacy：`filer+0x88` 硬指针 `+0x200` → `filer+0x188` double `+0x208` → byte `+0x218` → own>=2 `filer+0x188` double `+0x210`（own<2 缺省 1.0）；==3 stream：byte own18 + `TDReadHardPointerId` + `TDReadItem`(double/uchar/double) |
| `TDbPolyPathArray::dwgOutFields` | `0x1c2fdec0` | 写 own=2（`g_nSaveTArchVer<16`）或 3；legacy 顺序 硬指针 → 208 → 218 → 210；stream 写 own18 + `TDWriteItem`×4（字段顺序同读） |
| `TDbPolyPathArray::ExplodeOrDraw2d` | `0x1c2fc290` | 取 `+0x200` 块 id；`TGGePoly2D` 复制 path 并 `Compress(true)`；每段按 `GetUnitWidth` 均分、`GetScaleY`/`IsEqualScale`/`IsAutoExpand`/`IsReversed`/`GetBaseType` 计算 `TAcDbBlockRefData`（块引用/比例/旋转）经 `TGGiDrawStreamBase <<` 输出；`TchGeLib::Tasdhsh2dd3hsj123`/`g_bMakeBlock`/`Tas8dhs8hddhsj123` 为运行期全局开关 |
| `TDbPolyPathArray::GetUnitWidth` | `0x1c2fd310` | `GetScaleY × (GetBlockExtents(+0x200).maxX − minX)`（块包围盒） |
| `TDbPolyPathArray::GetScaleY` | `0x1c2fcfa0` | 缺省 1.0；`GetBlockExtents` 返回 0x13ec 时 `(+0x210 × +0x208) / (maxY − minY)` |
| `TDbPolyPathArray::IsEqualScale` / `IsAutoExpand` / `IsReversed` / `GetBaseType` | `0x1c2fd4f0` / `0x1c2fd4d0` / `0x1c2fd510` / `0x1c2fce80` | `flags&1` / `(flags>>1)&1` / `(flags>>4)&1` / `flags&4!=0 ? 1 : (flags>>2)&2` |
| `TDbPolyCurveEnt::dwgInFields` | `0x1c514260` | `TDbCurveEntity::dwgInFields` → byte own（>1 → 0x12d）；==0 legacy：`filer+0x98` 软指针 `+0x150` → `TGGePoly2D` ushort 计数 + 计数×(Point3d 3×BitDouble + bulge BitDouble) → bool flag（`filer+0x178`，1 bit）→ `filer+0x1c8` Vector3d 3×BitDouble；==1 stream：byte own18 + `TDReadItem`(软指针) → `TDReadItem` ushort 计数（文本串）→ 计数×(Point3d 主流 + bulge 文本串) → bool 文本串 → Vector3d 主流 |
| `TDbPolyCurveEnt::dwgOutFields` | `0x1c514570` | 镜像读：写 own（0/1）、软指针、count ushort、count×(point+bulge)、bool flag、vector |
| `TDbCurveEntity::dwgInFields` | `0x1c4a2f40` | `AcDbEntity::dwgInFields` + `TEntityBase::DwgInFields(this+0x18)` |
| `TEntityBase::DwgInFields` | `0x1c49bf40` | ver<9：d8(ver>1)/d10(>2)/tbf(>3，bit0/bit1 列表计数（ver>6 存 n+5/n+3）× `filer+0x98` 软指针)/TEntityFields(>4)/XDataMap(>5)/string(>7)；ver>=9：byte key(ver18) → (ver>=10) 布局 GUID 串（`Layout2Wcs`）→ `TgDataEncrypt` d8/d10/tbf → tbf 列表（ver>6 存 n+5/n+3）→ TEntityFields → XDataMap → GUID2 → (ver>=10) 末尾 uchar；尾调 `filer+0x38`（无载荷消费） |
| `TgDataEncrypt::TDReadItem`（double / uchar / bool / Point3d / Vector3d / 软指针） | `0x1c4ad7c0` / `0x1c4ad1d0` / `0x1c4adb40` / `0x1c4ada30` / `0x1c4ae280` / `0x1c4add10` | keyVer<0x10 直读 filer 对应槽；>=0x10 读文本串 → `FUN_1c4ae310`/`FUN_1c531d60` 解密 → `_wtof`/`_wtoi`（bool `!=0`）；Point3d/Vector3d key>=0x11：主流 3×BitDouble 读入 (m0,m1,m2) 后构造 `(m2,m0,m1)`（流内序 Y,Z,X）；软指针恒 `filer+0x98` |
| `TDbBlockInsert::rxInit` | `0x1c4e8440` / `0x1c4e84e0` | `newAcRxClass("TDbBlockInsert", "AcDbBlockReference", …, "TCH_BLOCK_INSERT", …)` |
| `TDbBlockInsert::TDbBlockInsert` | `0x1c4e6c60` | `AcDbBlockReference` + `TEntityBase(this+0x18)`；`+0x150`(mask)=0、`+0x158`(2D 块 id)=0 |
| `TDbBlockInsert::dwgInFields` | `0x1c4e8100` | `AcDbEntity::dwgInFields`（公共实体段）→ byte ver（>4 → 0x12d）→ byte mask（`+0x150`）→ ver==1 `_Get2DBlockId` 派生，否则 `filer+0x88` 硬指针 `+0x158`（句柄流）→ `IsMultiView && ver==2 && database==host` → `mask |= 8` → ver>3 `TEntityBase::DwgInFields(this+0x18)` → `filer+0x38` |
| `TDbBlockInsert::dwgOutFields` | `0x1c4e8210` | `AcDbEntity::dwgOutFields` → 写 ver（save==5 → 1；save>7 → 4；否则 3）、mask → save>4 写硬指针 `+0x158`（save==5 时 isValid 且 IsMultiView 先 `_Set2DBlockId` 且不写）→ save>7 `TEntityBase::DwgOutFields` → `filer+0x38` |
| `TDbBlockInsert::IsMultiView` / `GetMaskFlag` | `0x1c4e79d0` / `0x1c4e7630` | `(byte)mask >> 2 & 1` / 整个 byte |
| `TDbBlockInsert::_Get2DBlockId` / `Get2DBlockId` | `0x1c4e7d40` / `0x1c4e7440` | `AcDbBlockReference::blockTableRecord` → `GetBlock2dFromBlock3d` / 返回 `+0x158` |
| `TDbBlockInsert::subWorldDraw` / `subExplode` | `0x1c4e9d60` / `0x1c4e86f0` | 块引用绘制（打开 `Get2DBlockId`/基类块记录、`TchPrivate::BlockTransform`、`Tasdhsh2dd3hsj123 < 15.0001` 运行期开关）/ explode 产出 `NewBlockInsert` 数组 |

**标本实测类数据布局（`TCH_BLOCK_INSERT`，arch-s1 8/8）**：类数据起始为标准 **AcDbBlockReference** 字段块（插入点 3BD、dataFlags 2bit + 缩放 `ReadDouble`/`ReadBitDoubleWithDefault`、旋转 BD、挤出 3BD、hasAtts 1bit；`hasAtts=0` 无 owned count），随后为 `TDbBlockInsert own`（ver=4、mask=0、硬指针）与 `TEntityBase` 新路（ver=10/key=0x11）；该字段块按 ACadSharp `readInsertCommonData` 语义解析后边界与 own/TEntityBase 起点逐位对齐（341 bits ×6、273 bits ×2；dataFlags=2 少 68 bits）。**披露**：T20V10 ARX 的 `TDbBlockInsert::dwgInFields` 伪代码仅显式调用 `AcDbEntity::dwgInFields` + own + `TEntityBase`，未显式调用 `AcDbBlockReference::dwgInFields`；标本类数据却携带标准块引用字段块（块表句柄 0x1176 亦位于句柄流首位）。解码器仅支持该实测布局；其它布局（无块引用字段块等）按 fail-closed 返回 null（不猜测）。

**数据流（实测 12 + 8）**：
- arch-s1 PATH_ARRAY（3）：`ver=10` → `ver18=0x11` → 文本 GUID1 → d8=50、d10=0、tbf=1、计数=5（→0 指针）→ 主 entityFields=0 → 文本空 XDataMap → GUID2 → 末尾 0 → 主 `polyOwn=1`、`own18=0x11` → 句柄流软指针 0 → 文本计数 2 → 2×(主流点 (Y,Z,X) + 文本 bulge 0) → 文本 flag 0 → 主流向量 (Y,Z,X)→(0,0,1) → 主 `arrOwn=3`、`arrOwn18=0x11` → 句柄流硬指针 0x26BA → 文本 120 / 0 / 1。
- arch-s2 PATH_ARRAY（9）：`ver=5` → d8=500（1B47 为 1）、d10=0、tbf=1、计数 0 → entityFields=0 → `polyOwn=0` → 句柄流软指针 0 → 主 ushort 计数 2..6 → 顶点 3×BitDouble + bulge → bool flag 0 → 3×BitDouble 向量 → `arrOwn=2` → 句柄流硬指针 0x0A4A/0x0D16 → d208=0.3/0.5 → flags=8（1B47 为 4）→ d210=1。
- arch-s1 BLOCK_INSERT（8）：[块引用字段块] → `own ver=4`、`mask=0` → 句柄流 [0x1176, 0] → `TEntityBase ver=10`、`key=0x11` → 文本 GUID1 → d8=50、d10=0、tbf=1、计数 5（→0 指针）→ 主 entityFields=0 → 文本空 XDataMap → GUID2 → 末尾 0。

## 3. 实现设计

- **Core**
  - 新增 `src/CadAgent.Core/Cad/Tarch/TchPathArrayDecoder.cs`：`TchPathArrayGeom` + `Decode(main, textStream, handleStream)`；legacy ver=5（TEntityBase 旧路 + own=0/own=2 直读）与 stream ver=10（TEntityBase ver>=9 加密文本流 + own=1/own=3，点/向量流内 (Y,Z,X) 重排）；`TchPointScan.TessellateOutline(16)`（bulge 细分）→ `Compress`（1e-3 去重）→ `PathPolyline`；strict BitDouble 选择子 3 fail-closed；全部结构性校验（tbf/计数/own/flags/flag/向量/末顶点 bulge/有限性/整数域）。
  - 新增 `src/CadAgent.Core/Cad/Tarch/TchBlockInsertDecoder.cs`：`TchBlockInsertGeom` + `Decode(main, textStream, handleStream)`；解析标准块引用字段块（含 `ReadRawDouble` 与 `ReadBitDoubleWithDefault` 四选择子语义）+ own ver=4/mask=0/句柄流 2 引用 + TEntityBase ver=10/key=0x11 文本流；`InsertMarker=[(InsertX,InsertY)]` 1 点；严格限观测值。
  - **Core 支持矩阵**：`TchSupportMatrix` 增 `TCH_PATH_ARRAY`（`TchPathArrayDecoder`；Evidence=`2 有样标本 12/12（arch-s1 3、arch-s2 9；其余 3 标本 0；路径折线开放折线；块引用阵列未重建）`）与 `TCH_BLOCK_INSERT`（`TchBlockInsertDecoder`；Evidence=`1 有样标本 arch-s1 8/8（其余 4 标本 0；插入定位点 1 点折线；块引用未重建）`），33 → 35 条。
- **Data**：`TchOverlay.PathArrays`/`BlockInserts`（init 默认空；`IsEmpty` 覆盖）；`TchOverlayDecoder` 增 `TCH_PATH_ARRAY`（路径折线开放折线）与 `TCH_BLOCK_INSERT`（1 点折线）分支；`TchOverlayStore` 侧车加性 `pathArrays`/`blockInserts`（复用 `WallDto`；旧侧车缺省/null 为空，坏元素 fail-closed）；`TchSessionSupportMatrix.For` 计入两字段。
- **View**：`TchRenderItems.Build` 追加 `AddGeometry(overlay.PathArrays)`（模型空间开放折线 `tch:{handle}:{i}`，只读）与 `AddGeometry(overlay.BlockInserts)`（1 点按 `<2` 点规则跳过；块内/纸面跳过）。

## 4. 验收与测试

- **Core** `TchPathArrayDecoderTests`（92 执行例）：legacy ver5 直线正向（全字段 + PathPolyline）、bulge 半圆细分 + 重复点去重、flags=4/8 正向；stream ver10 layout 0/100 正向（点/向量流内序 (Y,Z,X) → 世界 (X,Y,Z) 重排）、flags=4/8 正向；负向：null/空/缺句柄流/ver10 缺文本流/缺句柄流、未知 ver（0/4/6/9/11/12/255）、截断、句柄流截断或非法 form、legacy tbf（0/2）与列表计数非 0、entityFields 非 0、legacy 头非有限（NaN/±Inf）、legacy polyOwn（1/2）、顶点数（0/1/1025）、顶点非有限（NaN/Inf）、strict 选择子 3、闭合 flag、向量非 (0,0,1)（含非有限）、arrOwn（0/1/3）、flags218 未观测（1/2/16/255）、d208/d210 非有限、开放末顶点 bulge 非 0；stream ver18（0x10/0x12）、布局 GUID 非法（3 形态）、基础 GUID 非法、tbf（0/2）、列表计数非 5（0/4/6）、entityFields 非 0、非空 XDataMap、末尾字节非 0/NaN/非数、头标量 NaN/1e400/非数、polyOwn（0/2）、own18（0x10/0x12）、点选择子 3、点非有限、计数/flag 越界（1/0/0.5/1025/NaN；flag 1/2/NaN）、bulge 非有限（NaN）、向量非 (0,0,1)（流序）、arrOwn（0/2）、arrOwn18（0x10/0x12）、flags218 未观测（1/2/16/255）、d208/d210 NaN/1e400/非数。
- **Core** `TchBlockInsertDecoderTests`（52 执行例）：观测布局正向（全字段 + marker）、dataFlags=2 正向、`ReadBitDoubleWithDefault` 4 字节/6 字节补丁正向（精确值）；负向：null/空/缺文本/缺句柄流、截断、插入点选择子 3、插入点非有限（NaN/Inf）、dataFlags（1/3）、缩放非有限（raw NaN/WithDefault NaN/Inf）、旋转非有限、挤出非 (0,0,1)（含 NaN）、hasAtts=true、own ver（1/2/3/5/255）、mask（1/4/8/255）、句柄流截断/非法 form、TEntityBase ver（5/9/11）、key（0x10/0x12）、布局 GUID 非法（3 形态）、基础 GUID 非法、d8/d10 非有限或非数（abc/NaN/1e400）、tbf（0/2）、列表计数（0/4/6/2.5）、entityFields 非 0、非空 XDataMap、末尾字节（1/NaN/abc）。
- **Core** `TchSupportMatrixTests`：+4 Theory 行（两新类大小写/空白），计数 33→35，重命名 `...WithThirtyFiveLitEntriesAndEvidence`，两新类 Evidence 断言。
- **Data** `TchPathArraySpecimenTests`（3 例）+ `TchBlockInsertSpecimenTests`（2 例）：arch-s1 3/3、arch-s2 9/9、arch-s1 BLOCK_INSERT 8/8 + 零分母（path：arch-s3/elec-tdbe-01/02；block insert：arch-s2/arch-s3/elec-tdbe-01/02）。
- **Data** `TchOverlayStoreTests`：`SaveThenLoad_RoundTripsPathArraysAndBlockInserts`、`Load_OldSidecarWithoutPathArraysOrBlockInserts_LoadsEmpty`、`Load_SidecarWithBadPathArrayOrBlockInsertElement_FailClosed`。
- **Data** `TchSessionSupportMatrixTests`：计数 33→35，空 overlay 显式 `TCH_PATH_ARRAY`/`TCH_BLOCK_INSERT` false，`For_PathArrayOverlay_LightsOnlyPathArray`、`For_BlockInsertOverlay_LightsOnlyBlockInsert`；未点亮类样本改用仍未点亮的 `TCH_WATERTANK`。
- **View** `TchRenderItemsTests.Build_PathArrayRenderedAsLockedOpenPolyline_BlockInsertRenderAnchorCrossMarkers_BlockScopedSkipped`。
- 计数依赖测试同步：`GateDetectorTests` / `UnparsedCensusTests` / `SupportMatrixNotesTests` 原用 `TCH_PATH_ARRAY` 充当「未点亮类」，改用仍未点亮的 `TCH_WATERTANK`（否则静态矩阵点亮后断言失真）。
- 全量门禁见 §8 closure。

## 5. fail-closed 允许位 / 子集与拒绝分支

| 字段 | 允许子集 | 拒绝分支（任一即返回 null）及负向用例 |
| --- | --- | --- |
| 容器 ver（path array） | 5（legacy） / 10（stream） | 0/4/6/9/11/12/255（`Decode_UnsupportedVersion_FailClosed`） |
| 句柄流（path array） | 非空且 2 个可读句柄（软指针 + 块硬指针） | null/空/缺第二句柄/非法 form（`Decode_NullEmptyOrMissingInputs_FailClosed`、`Decode_HandleStreamTruncatedOrBadForm_FailClosed`） |
| 文本流（path array stream） | 非空 | null/空（`Decode_NullEmptyOrMissingInputs_FailClosed`） |
| legacy TEntityBase tbf | ==1 且 bit0 计数 ==0 | tbf 0/2（`Decode_LegacyTbfUnobserved_FailClosed`）；计数 1（`Decode_LegacyTbfListNonZero_FailClosed`） |
| TEntityFields count | ==0 | legacy/stream 1（`Decode_LegacyEntityFieldsNonZero_FailClosed`、`Decode_StreamEntityFieldsNonZero_FailClosed`） |
| legacy d8/d10、顶点、d208/d210 | 有限（strict BitDouble） | NaN/±Inf（`Decode_LegacyNonFiniteHeaderDoubles_FailClosed`、`Decode_LegacyNonFiniteVertex_FailClosed`、`Decode_LegacyNonFiniteTailDoubles_FailClosed`）；选择子 3（`Decode_LegacyStrictBitDoubleSelector3_FailClosed`） |
| legacy polyOwn | ==0 | 1/2（`Decode_LegacyPolyOwnUnsupported_FailClosed`） |
| 顶点数 | 2..1024 | 0/1/1025（`Decode_LegacyVertexCountOutOfRange_FailClosed`） |
| TGGePoly2D flag | 0（开放） | 1（`Decode_LegacyClosedFlag_FailClosed`、`Decode_StreamClosedOrNonBoolFlag_FailClosed`） |
| 法向向量 | 恰为 (0,0,1) | 非 (0,0,1)/非有限（`Decode_LegacyVectorNotUnitZ_FailClosed`、`Decode_StreamVectorNotUnitZ_FailClosed`） |
| legacy arrOwn | ==2 | 0/1/3（`Decode_LegacyArrayOwnUnsupported_FailClosed`） |
| flags218 (`+0x218`) | 0/4/8（标本观测） | 1/2/16/255（`Decode_LegacyFlags218Unobserved_FailClosed`、`Decode_StreamFlags218Unobserved_FailClosed`） |
| 开放末顶点 bulge | 0 | 非 0（`Decode_OpenLastVertexBulgeNonZero_FailClosed`） |
| stream ver18 / own18 / arrOwn18 | 各 ==0x11（观测） | 0x10/0x12（`Decode_StreamVer18Unsupported_FailClosed`、`Decode_StreamOwn18Unsupported_FailClosed`、`Decode_StreamArrayOwn18Unsupported_FailClosed`） |
| stream 布局 GUID / 基础 GUID | 以 `{` 开头且 `LayoutOf>=0` / 以 `{` 开头 | 3 形态非法布局（`Decode_StreamInvalidLayoutGuid_FailClosed`）；非法基础（`Decode_StreamInvalidBaseGuid_FailClosed`） |
| stream tbf / 列表计数 | tbf==1；计数字段==5（n=0） | tbf 0/2（`Decode_StreamTbfUnobserved_FailClosed`）；计数 0/4/6（`Decode_StreamTbfListCountNotFive_FailClosed`） |
| XDataMap | 空（BEGIN→END） | 非空（`Decode_StreamNonEmptyXDataMap_FailClosed`） |
| stream 末尾字节 | 0 | 1/NaN/非数（`Decode_StreamTrailingByteNonZeroOrCorrupt_FailClosed`） |
| stream 头标量 d8/d10 | 有限整/浮（加密串） | NaN/1e400/非数（`Decode_StreamCorruptOrNonFiniteHeaderDouble_FailClosed`） |
| stream polyOwn | ==1 | 0/2（`Decode_StreamPolyOwnUnsupported_FailClosed`） |
| stream 点/向量选择子 | strict 0/1/2 | 选择子 3（`Decode_StreamPointSelector3_FailClosed`）；点非有限（`Decode_StreamNonFinitePoint_FailClosed`） |
| stream 计数 / flag | 计数 2..1024 整数；flag 0 | 计数 1/0/0.5/1025/NaN、flag 1/2/NaN（`Decode_StreamCountOrFlagOutOfRange_FailClosed`、`Decode_StreamClosedOrNonBoolFlag_FailClosed`） |
| stream bulge | 有限 | NaN（`Decode_StreamNonFiniteBulge_FailClosed`） |
| stream arrOwn | ==3 | 0/2（`Decode_StreamArrayOwnUnsupported_FailClosed`） |
| stream d208/d210 | 有限 | NaN/1e400/非数（`Decode_StreamNonFiniteField208Or210_FailClosed`） |
| block insert 输入 | main/文本/句柄流均非空 | null/空（`Decode_NullEmptyOrMissingInputs_FailClosed`）；截断（`Decode_TruncatedMain_FailClosed`） |
| 插入点 | 有限（strict 3BD） | 选择子 3（`Decode_InsertPointStrictSelector3_FailClosed`）；NaN/Inf（`Decode_NonFiniteInsertPoint_FailClosed`） |
| dataFlags | 0 / 2（标本观测） | 1/3（`Decode_ScaleFlagsUnobserved_FailClosed`） |
| 缩放 | 有限 | raw NaN / WithDefault NaN / Inf（`Decode_NonFiniteScales_FailClosed`） |
| 旋转 | 有限 | NaN/Inf（`Decode_NonFiniteRotation_FailClosed`） |
| 挤出法向 | 恰为 (0,0,1) | 非 (0,0,1)/非有限（`Decode_ExtrusionNotUnitZ_FailClosed`） |
| hasAtts | false（0） | true（`Decode_HasAttributes_FailClosed`） |
| own ver | ==4（观测） | 1/2/3/5/255（`Decode_OwnVersionUnsupported_FailClosed`） |
| mask (`+0x150`) | ==0（观测） | 1/4/8/255（`Decode_MaskFlagsUnobserved_FailClosed`） |
| 句柄流（block insert） | 非空且 2 个可读句柄（块表 + own 块 id） | 缺第二句柄/非法 form（`Decode_HandleStreamTruncatedOrBadForm_FailClosed`） |
| TEntityBase ver / key | ver==10、key==0x11（观测） | ver 5/9/11（`Decode_EntityBaseVersionUnsupported_FailClosed`）；key 0x10/0x12（`Decode_KeyVersionUnsupported_FailClosed`） |
| 布局/基础 GUID | 同 path array | `Decode_InvalidLayoutGuid_FailClosed`、`Decode_InvalidBaseGuid_FailClosed` |
| d8/d10 | 有限（加密串） | abc/NaN/1e400（`Decode_CorruptOrNonFiniteHeaderDoubles_FailClosed`） |
| tbf / 列表计数 | ==1；计数字段 ==5（n=0） | tbf 0/2（`Decode_TbfUnobserved_FailClosed`）；计数 0/4/6/2.5（`Decode_TbfListCountNotFive_FailClosed`） |
| TEntityFields / XDataMap / 末尾字节 | count==0；空 BEGIN/END；末尾 0 | 非 0（`Decode_EntityFieldsNonZero_FailClosed`）；非空（`Decode_NonEmptyXDataMap_FailClosed`）；1/NaN/abc（`Decode_TrailingByteNonZeroOrCorrupt_FailClosed`） |

## 6. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchPathArrayDecoder` / `TchPathArrayGeom` | 新增 Core 解码器与模型（legacy ver5 + stream ver10；路径折线；块引用阵列未重建） |
| `TchBlockInsertDecoder` / `TchBlockInsertGeom` | 新增 Core 解码器与模型（观测类数据布局；插入定位点 1 点；块引用未重建） |
| `TchOverlay` | 新增 `PathArrays` / `BlockInserts`（init 默认空；`IsEmpty` 覆盖） |
| `TchOverlayDecoder` | `TCH_PATH_ARRAY` 进 `PathArrays`、`TCH_BLOCK_INSERT` 进 `BlockInserts`（不进 Walls/Texts 等） |
| `TchOverlayStore` | `tch-overlay.json` 加性字段 `pathArrays` / `blockInserts`；旧侧车缺省/null 为空；坏元素 fail-closed |
| `TchSupportMatrix` | 新增 `TCH_PATH_ARRAY` / `TCH_BLOCK_INSERT` 登记项（静态矩阵 33 → 35 条） |
| `TchSessionSupportMatrix` | `PathArrays` / `BlockInserts` 计入产物 |
| `TchRenderItems` | 模型空间路径折线渲染为只读开放折线 `tch:{handle}:{i}`；块插入 1 点标记按 `<2` 点规则跳过；块内/纸面不渲染 |

## 7. 披露（未重建）

- `TCH_PATH_ARRAY` 块引用阵列：`ExplodeOrDraw2d @0x1c2fc290` 依 `GetBlockExtents @`（块定义）与 `GetUnitWidth/GetScaleY` 计算每段块引用数量/比例/角度并以 `TAcDbBlockRefData` 输出；块定义（`+0x200` 句柄）与包围盒、运行期全局开关（`Tasdhsh2dd3hsj123`/`g_bMakeBlock`/`Tas8dhs8hddhsj123`）不在载荷内 → 不重建（披露）。overlay 仅输出载荷 `TGGePoly2D` 路径顶点折线（bulge 细分 16 段 + 1e-3 去重），不把路径线声称为原生块阵列显示。
- `TCH_PATH_ARRAY` 字段语义：`+0x208`（120/0.3/0.5）、`+0x210`（1.0）、`+0x218` flags（IsEqualScale/AutoExpand/BaseType/Reversed）仅解码披露，不参与本切片几何；`BindSoftPointer`（`+0x150`）与 `Block2dHandle`（`+0x200`）句柄目标不解析。
- `TCH_BLOCK_INSERT` 块内容：块表记录句柄（`0x1176`）/own 2D 块 id（`+0x158`）指向的块定义实体与属性（`hasAtts`/owned objects）不在 TCH 载荷内 → 仅输出插入定位点（1 点折线），块内几何/属性/嵌套块不重建（披露）。
- `TCH_BLOCK_INSERT` 标本类数据在 own 字段之前携带 AcDbBlockReference 标准字段块（见 §2 说明）；T20V10 ARX `TDbBlockInsert::dwgInFields` 源码路径仅显式调用 `AcDbEntity::dwgInFields` + own + `TEntityBase`。解码器按标本实测布局解析（8/8 边界对齐），其它布局 fail-closed；`ver==1` 的 `_Get2DBlockId`/`GetBlock2dFromBlock3d`、`IsMultiView` 读期 `mask |= 8`、`dataFlags` 1/3 未观测不实现。
- 3D（`ExplodeOrDraw3d` 类路径）、线型/图层/颜色/布局、句柄流残余字节、类数据尾部填充、`TEntityFields`/`XDataMap` 条目语义：不消费或 fail-closed。

## 8. Closure（2026-12-31 实测）

- **交付**：`TchPathArrayDecoder`（legacy ver5 + stream ver10；路径折线；块引用阵列披露）、`TchBlockInsertDecoder`（观测块引用字段块 + own ver4 + TEntityBase ver10；插入定位点 1 点）；`TchOverlay.PathArrays`/`BlockInserts`、侧车、静态/会话矩阵点亮（33→35）、View 接线；负向用例覆盖全部 fail-closed 分支。
- **标本实测**：TCH_PATH_ARRAY arch-s1 3/3、arch-s2 9/9（合计 12/12）；TCH_BLOCK_INSERT arch-s1 8/8；零分母：path（arch-s3/elec-tdbe-01/02）、block insert（arch-s2/arch-s3/elec-tdbe-01/02）。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5916 通过 / 0 失败 / 47 跳过**（11 项目全绿：Core 1781、Data 1918/6 skip、View 935/3 skip、Cli 615/14 skip、Adapters.Acad 209/24 skip、Adapters.Zwcad 16、Acceptance 194、Llm 43、TArchBridge 76、Report 31、PerfBaseline 98；基线 47 跳过不变；较 Task 5 的 5755 新增 161 例）。
- **残余**：同 §7。
