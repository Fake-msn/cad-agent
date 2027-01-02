# TCH 读写缺口闭环 · Task 5：TCH_EQUIPMENT（TDbEquipment）设计 spec

**日期**：2026-12-31　**状态**：已实现（closure 见 §8）　**前置**：Task 4b（静态矩阵 32）；父 spec `docs/superpowers/specs/2026-12-31-tch-reverse-gap-inventory-design.md` §1.1（`TCH_EQUIPMENT` 202 实例）

## 0. 目标与范围

**目标**：完成 `TCH_EQUIPMENT`（`TDbEquipment`，census：arch-s1 15 + arch-s3 121 + elec-tdbe-02 66 = **202**）的「RE 规格 → 解码器 → overlay/侧车/支持矩阵/View 点亮 → 合成 + 标本来样断言」闭环（静态矩阵 32 → 33）。

**范围内**：
- `TDbEquipment::dwgInFields @0x1c0493c0`（`tch_pipewire.arx` SHA `9c76830b…`）+ `dwgOutFields @0x1c049820` 字段序：`TDbPipeNode::dwgInFields @0x1c178740`（TEntityBase 公共头 + nodeVer/flag/接口数 + nodeLabel）→ byte `eqVer` → legacy/加密字段。
- 三种真实容器（均在标本观测）：
  - **ver=5**（AC1018，arch-s3 121）：`TEntityBase::DwgInFields @0x1c49bf40` 旧路（内联 ANSI 串）+ eqVer=3 legacy 支路。
  - **ver=6**（AC1027，elec-tdbe-02 66）：旧路文本流（UTF-16 串）+ 空 XDataMap + eqVer=3。
  - **ver=10**（AC1027 V8，arch-s1 15）：`TEntityBase` ver>=9 加密新路（byte key=0x11 + 布局 GUID + `TgDataEncrypt` 加密数字串）+ eqVer=4 加密支路。
- 2D 输出：`ExplodeOrDraw2d @0x1c0428f0` / `_ExplodeOrDraw2d @0x1c048aa0` 为**块引用**（block2d 句柄 + 插入点 `+0x1e8` + 方向 `+0x1b8` + `GetInsertScale` 缩放/镜像）→ 仅重建插入定位点（1 点折线，与 valve/flange 同口径）；块定义内容不在实体载荷内 → 不重建（披露）。
- 进入 `TchOverlay.Equipments` / 侧车 `equipments`、`TchSupportMatrix`（静态 33 条）、`TchSessionSupportMatrix`、`TchRenderItems`（1 点按 `<2` 点跳过）。

**范围外 / 残余**：
- 块引用几何（`$TwtSys$…` 等块记录实体的插入变换后图形）：不解析块表/块内实体 → 未重建（披露）。
- `GetInsertScale @0x1c043740` 当 `+0x248`（自动缩放）!=0 时依赖运行期 `PScale`/`CustomPScaleFactor`（不在载荷内）：不计算最终缩放（仅解码 `ScaleX/Field218/Field230/Field238/Field240` 原值与 autoScale 位；披露）。
- `TDbPipeNode` 接口表（`TPipeInterface`）：202 例接口数恒 0；非 0 接口未观测 → fail-closed 拒绝。
- legacy eqVer 0/1/2（含 XData YScale/ZScale 查找）、eqVer>=5、ver 除 5/6/10 外、未观测的 `ver × eqVer` 交叉组合（ver10+eqVer3、ver5/6+eqVer4）、ver=6/10 非空 XDataMap、TEntityFields 非空、`+0x150 != 1`、镜像位 `>3`、加密 key != 0x11、布局 GUID 非法、base 末尾字节非 0：全部 fail-closed 返回 null。
- 文本/标注/块内渲染、3D、`ExplodeOrDraw3d @0x1c042a00`/`ExplodeOrDrawPipe3d @0x1c042d90`：未重建（披露）。
- 类字节/文本流尾部残余位（数据段后 handle 流/填充；ver6/ver10 文本流尾部 24 bit 填充）不消费。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_EQUIPMENT | 解出 | overlay.Equipments | 关键分布 |
|---|---|---|---|---|---|
| arch-s1 | ver=10 V8 加密文本流 | 15 | 15 | 15 | eqVer=4、key=0x11、布局 GUID `{B57091A6-…}`、d8 50×13/100×2、标签 79×12/80×2/空×1 |
| arch-s2 | — | 0 | — | 0 | 零分母 |
| arch-s3 | ver=5 AC1018 内联串 | 121 | 121 | 121 | eqVer=3、d8 150×72/100×3/200×46、标签 79×75/80×31/空×15、d208 1.0×90/0.75×31、d218 1.0×106/0.5×15 |
| elec-tdbe-01 | — | 0 | — | 0 | 零分母 |
| elec-tdbe-02 | ver=6 AC1027 文本流 | 66 | 66 | 66 | eqVer=3、d8=100、标签 `TWTSYS(00000386)`、block2d 0x29CC、block3d 0x29D6、d208=650、d210=250、d218=0.5、d230=200、autoScale=0、镜像位含 0/1/2 |
| 合计 | — | **202** | **202（100%）** | **202** | — |

**样本表**（`TchEquipmentSpecimenTests` 逐项断言）：

| 标本 | handle | 容器 | 关键值 |
|---|---|---|---|
| arch-s1 | 2C | ver=10 eqVer=4 | block2d 0x31；label `TwtSys(00000079)`；加密点流内序 (Y,Z,X) 重排 → insert (106252.19370259097, 69157.9402377213, 0)；dir (1,0,0)；d8=50；ScaleX=1；autoScale=1 |
| arch-s3 | 5C61 | ver=5 eqVer=3 | block2d 0x5C64；label `TwtSys(00000079)`；loc/insert (649.6926754495653, 99799.68651235956, 0)；d8=150；d208=1；d218=1；d228=1.186087516e-07（文件中未初始化残留）；d240=0.33；autoScale=1 |
| arch-s3 | 5C74 | ver=5 eqVer=3 | loc/insert y=399799.68651235953 |
| elec-tdbe-02 | 42950 | ver=6 eqVer=3 | block2d 0x29CC / block3d 0x29D6；label `TWTSYS(00000386)`；loc/insert (834.2599397159647, 73149.99959025605, 0)；d8=100；d208=650；d210=250；d218=0.5；d230=200；d228=1.7539240873521531e+186、d240=-1.0044616980510016e+61（未初始化残留）；autoScale=0 |
| elec-tdbe-02 | 42951 | ver=6 eqVer=3 | loc/insert (12723.6834245481, 80249.99978063493, 0) |

**点/向量流序**：legacy（ver5/6）与加密路 ver10 均以 3×BitDouble 读入；加密路经 `TgDataEncrypt::TDReadItem @0x1c4ada30/0x1c4ae280` 后重排为 (Y,Z,X)→(X,Y,Z)（实测 arch-s1 原始 (69157.94, 0, 106252.19) → insert (106252.19, 69157.94, 0)；vec 原始 (0,0,1) → (1,0,0)，与 arch-s3 的 (1,0,0) 一致；与 `TchTextDecoder` 同源）。

## 2. RE 事实（REA/Ghidra 只读）

**模块归属**：`TCH_EQUIPMENT` 类实现 `TDbEquipment` / `TDbPipeNode` 位于 `C:\Tangent\TArchT20V10\sys22x64\tch_pipewire.arx`（SHA256 `9c76830bf8389ffc5e2048ffd0949d8efcf0294adcc10aba53aff4d62a93a90d`）；基类 `TEntityBase::DwgInFields @0x1c49bf40`、`TgDataEncrypt::*`、`TADSGePoint3d::AsAcGePoint3d @0x1c0076a0` 位于 `tch_kernal.arx`（SHA256 `0983e339999b4639266ab56071be05840e1c201e9a254098c6f0a41cc2f41c85`）。

| 符号 | 地址 | 事实 |
| --- | --- | --- |
| `TDbEquipment::dwgInFields` | `0x1c0493c0` | `TDbPipeNode::dwgInFields` → byte `eqVer`（>=5 → 0x12d）；eqVer<4 legacy：硬指针 +0x1a0/+0x1a8（句柄流）→ `FUN_1c026e70` 串 +0x200 → Point3d +0x1d0 → Point3d +0x1e8 → Vector3d +0x1b8 → double +0x208 → bool +0x220 → byte +0x1b0 → double +0x210 → double +0x218；eqVer 2/3 追加 4×double(+0x228/+0x230/+0x238/+0x240)，eqVer>2 追加 bool +0x248；eqVer==4 加密支路：byte eqKey → 2×硬指针（句柄流）→ string +0x200 → Point3d/Vector3d（主流）→ 10 个 `TgDataEncrypt` 字段（double/bool/byte/double×2/double×4/bool） |
| `TDbEquipment::dwgOutFields` | `0x1c049820` | 镜像读；saveVer 6→1、7→2、<16→3、>=16→4；<16 legacy 路，>=16 加密路（字段顺序与读一致） |
| `TDbEquipment::TDbEquipment` | `0x1c041f90` | 默认 +0x150=1、+0x1b8=(1,0,0)、+0x1d0/+0x1e8=(0,0,0)、+0x208=1.0、+0x210=0、+0x218=0.5、+0x220=1、+0x248=1；+0x228/+0x240 未初始化（实物文件残留值） |
| `TDbEquipment::ExplodeOrDraw2d` | `0x1c0428f0` | 图层 off → AddNoDrawingObjectRecord；否则 `_ExplodeOrDraw2d(this, draw, 1)` |
| `TDbEquipment::_ExplodeOrDraw2d` | `0x1c048aa0` | `+0x1a0` objectId 有效且（`|+0x1b8|` 或 `|+0x1c0|` >= 1e-6）→ 打开块记录 `FUN_1c049250` → 以 +0x1e8 插入点（param_2!=0 时 z=0）、`acutAngle((0,0),+0x1b8)` 旋转、`GetInsertScale` 缩放画块引用；无其它几何 |
| `TDbEquipment::GetInsertScale` | `0x1c043740` | `+0x248==0`：scale=(+0x208, +0x230, +0x238)，|y|<0.001→x、|z|<0.001→x 且 z 取绝对值；`+0x248!=0`：`((PScale×X)/100)×CustomPScaleFactor` ×3（运行期配置）；`+0x1b0` bit1 翻转 X、bit0 翻转 Y |
| `TDbEquipment::GetLocation` / `GetInsert` | `0x1c00b450` / `0x1c015700` | +0x1d0 / +0x1e8 |
| `TDbEquipment::GetBlock2d` / `IsAutoScale` | `0x1c015620` / `0x1c015a50` | +0x1a0 / +0x248 |
| `TDbPipeNode::dwgInFields` | `0x1c178740` | `TDbEntity::dwgInFields` → byte nodeVer（<2 legacy；>=2 → 0x12d）→ byte +0x150 → byte 接口数 → 循环 `TPipeInterface::DwgInFields` → string +0x198（nodeLabel） |
| `TEntityBase::DwgInFields` | `0x1c49bf40` | ver<9：byte ver → (>1) double d8 → (>2) double d10 → (>3) byte tbf（bit0/1 软指针列表）→ (>4) `TEntityFields::DwgIn` → (>5) XDataMap → (>7) string +0x118；ver>=9：byte ver → byte key → (ver>=10) 布局 GUID 串（`Layout2Wcs`）→ `TgDataEncrypt` d8/d10 → flags → TEntityFields → XDataMap → (>7) GUID2 串 → (ver>=10) `TgDataEncrypt` byte |
| `TEntityFields::DwgIn` | `0x1c491460` | 读 BitLong count（vtable 0x108）+ count×`TEntityField::DwgIn`；标本恒 0 |
| `TgDataEncrypt::TDReadDouble` / `TDReadUInt8` / `TDReadBoolean` / `TDReadHardPointerId` | `0x1c4acaa0` / `0x1c4ae150` / `0x1c4ac880` / `0x1c4acbd0` | keyVer<0x10 直读；>=0x10 读文本串 → `FUN_1c4ae310` → `FUN_1c531c30`（keyVer/layout → X/Y：keyVer!=0x12 时 layout<100 → X=layout+0x9d2,Y=0xdf，否则 X=0x9d2,Y=0xc6）/`FUN_1c531d60`（每两字符 `(c0-Y)*26+(c1-Y)`，XOR `(X>>8)&0xff`，去掉前两字符再删下标 1）→ `_wtof`/`_wtoi`；HardPointerId 直读句柄流（vtable 0x88） |
| `TgDataEncrypt::TDReadItem`（Point3d / Vector3d） | `0x1c4ada30` / `0x1c4ae280` | keyVer<0x11 走 vtable 0x1a8/0x1c8；>=0x11 主流 3×double 读入 m0,m1,m2 后构造 `(m2,m0,m1)`（即流内序 Y,Z,X） |
| `TadsGePoint3d::AsAcGePoint3d` | `0x1c0076a0`（kernal） | 内存 (+0,+8,+16) → AcGePoint3d (x,y,z)；确认 legacy 流序即 (X,Y,Z) |

**数据流（实测 202）**：202 例 nodeVer=1、nodeFlag(+0x150)=1、接口数=0、entityFields=0、nodeLabel 空。arch-s3（ver5）：d8/d10/tbf=0 → eqVer=3 → 句柄流 [block2d, block3d=0] → label → 点/向量 → d208/flag220/mirror/d210/d218/d228..240/autoScale。elec-tdbe-02（ver6）：同上但串走文本流且多空 XDataMap。arch-s1（ver10）：key=0x11 → 布局 GUID → 加密 d8=50/d10=0/flags=0 → 空 XDataMap → GUID2 → base byte=0 → node → eqVer=4 → eqKey=0x11 → 句柄流 [block2d, block3d=0] → label → 主流点/向量 → 10 个加密标量。

## 3. 实现设计

- **Core**：`src/CadAgent.Core/Cad/Tarch/TchEquipmentDecoder.cs`（`TchEquipmentGeom` + `Decode(main, textStream, handleStream)`）：三容器（ver5/6/10）分支；复用 `TchPayloadCodec`（bitdouble/串/entity count）与 `TchEncDim2Decoder.Keys`（TgDataEncrypt 参数）；本地 `DecString` 镜像 `FUN_1c531d60` 字符级变换并解析浮点/整数（区分 bool/byte 整数域）；`InsertMarker=[(InsertX,InsertY)]` 1 点。
- **Data**：`TchOverlay.Equipments`（init 默认空；`IsEmpty` 覆盖）；`TchOverlayDecoder` 增 `TCH_EQUIPMENT` 分支（1 点开放折线）；`TchOverlayStore` 侧车加性 `equipments`（`WallDto`；旧侧车缺省/null 为空，坏元素 fail-closed）；`TchSessionSupportMatrix.For` 计入 `Equipments`。
- **View**：`TchRenderItems.Build` 追加 `AddGeometry(overlay.Equipments)`（模型空间 open 折线，块内/纸面跳过，`<2` 点跳过——1 点定位标记不产出渲染图元；只读）。
- **Core 支持矩阵**：`TchSupportMatrix` 增 `TCH_EQUIPMENT`（`TchEquipmentDecoder`；Evidence=`3 有样标本 202/202（arch-s1 15、arch-s3 121、elec-tdbe-02 66；其余 2 标本 0；插入定位点 1 点折线；块引用未重建）`），32 → 33 条。

## 4. 验收与测试

- **Core** `TchEquipmentDecoderTests`（32 方法 / 54 执行例）：ver5 内联正向（全字段+marker）、ver6 文本流正向、ver10 加密正向（点序重排/布局 GUID/双 GUID/标量）、ver10 布局 100（Y=0xc6 分支）+ nodeVer=0 + mirror=3 正向、ver5 mirror=3 正向；负向：null/空/缺句柄流（含 ver6/10 缺文本流）、版本（0/4/7/9/11/12/255）、tbf 非零（1/2/3）、非有限 d8/d10、ver10 flags 非 0、entityFields 非 0（ver5/ver10）、非空 XDataMap（ver6/ver10）、加密 key 非法（0/0x10/0x12）、布局/基础 GUID 非法、base 字节非 0、加密串损坏（非数字/奇数长/1e400/base 字节 1e400）、nodeVer（2/3/255）、nodeFlag（0/2/255）、接口数（1/255）、eqVer（0/1/2/5/255）、ver×eqVer 交叉组合（ver10+eqVer3、ver5+eqVer4、ver6+eqVer4）、eqKey（0x10/0x12）、句柄流缺/截断/非法 form、legacy 点/方向非有限、ver10 点/方向非有限、legacy 7 标量非有限、ver10 7 标量非有限（NaN/±Inf 明文 + 加密 `1e400` 溢出 +Inf 命中标量 `Finite` 守卫）、legacy mirror（4/5/255）、ver10 加密 bool/mirror 越界、严格选择子 3、截断（ver10/ver5）。
- **Core** `TchSupportMatrixTests`：+2 Theory 行（大小写/空白），计数 32→33，重命名 `...WithThirtyThreeLitEntriesAndEvidence`，Evidence 断言 202/202、arch-s1 15、arch-s3 121、elec-tdbe-02 66、块引用未重建。
- **Data** `TchEquipmentSpecimenTests`（4 例）：arch-s1 15/15（ver10 加密、点序重排、标签/句柄分布、overlay 1 点）、arch-s3 121/121（ver5 内联、d8/d208/d218/标签分布、样本 5C61/5C74、未初始化残留披露）、elec-tdbe-02 66/66（ver6 文本流、双句柄、字段常量、镜像位 0/1/2、残留值披露）、零分母 arch-s2/elec-tdbe-01 无载荷无记录。
- **Data** `TchOverlayStoreTests`：`SaveThenLoad_RoundTripsEquipments`、`Load_OldSidecarWithoutEquipments_LoadsEmpty`、`Load_SidecarWithBadEquipmentElement_FailClosed`（空 dxfClass 与 null polylines 两形态）。
- **Data** `TchSessionSupportMatrixTests`：计数 32→33，空 overlay 显式 `TCH_EQUIPMENT` false，`For_EquipmentOverlay_LightsOnlyEquipment`；未点亮类样本改用仍未点亮的 `TCH_PATH_ARRAY`。
- **View** `TchRenderItemsTests.Build_EquipmentInsertPoints_RenderAnchorCrossMarkers_BlockScopedSkipped`。
- 计数依赖测试同步：`GateDetectorTests` / `UnparsedCensusTests` / `SupportMatrixNotesTests` 原用 `TCH_EQUIPMENT` 充当「未点亮类」，改用仍未点亮的 `TCH_PATH_ARRAY`（否则静态矩阵点亮后断言失真）。
- 全量门禁见 §8 closure。

## 5. fail-closed 允许位 / 子集与拒绝分支

| 字段 | 允许子集 | 拒绝分支（任一即返回 null）及负向用例 |
| --- | --- | --- |
| 容器 ver | 5 / 6 / 10 | 0/4/7/9/11/12/255（`Decode_UnsupportedVersion_FailClosed`） |
| 句柄流 | 非空且 2 个合法句柄 | null/空/缺 block3d/截断/非法 form（`Decode_NullEmptyOrMissingHandleStream_FailClosed`、`Decode_MissingOrMalformedHandles_FailClosed`） |
| ver6/ver10 文本流 | 非空 | null/空（`Decode_NullEmptyOrMissingHandleStream_FailClosed`） |
| d8/d10 | 有限 | legacy NaN/±Inf（`Decode_NonFiniteHeaderDoublesAndTbf_FailClosed`）；ver10 加密串非数字/奇数长/1e400（`Decode_V10CorruptEncryptedString_FailClosed`） |
| tbf / flags | ==0 | legacy 1/2/3（`Decode_LegacyTbfFlagsNonZero_FailClosed`）；ver10 flags=1（`Decode_NonFiniteHeaderDoublesAndTbf_FailClosed`） |
| TEntityFields count | ==0 | ver5/ver10 count=1（`Decode_EntityFieldsNonZero_FailClosed`） |
| XDataMap | 空（BEGIN→END） | 非空条目 ver6/ver10（`Decode_NonEmptyXDataMap_FailClosed`） |
| ver10 key | ==0x11 | 0/0x10/0x12（`Decode_V10EncryptionKeyUnsupported_FailClosed`） |
| ver10 布局 GUID | 以 `{` 开头且 `LayoutOf>=0` | 非数字位/无 `{`（`Decode_V10InvalidLayoutOrBaseGuid_FailClosed`） |
| ver10 基础 GUID2 | 以 `{` 开头 | `not-a-guid`（`Decode_V10InvalidLayoutOrBaseGuid_FailClosed`） |
| ver10 base 末尾字节 | ==0 | 1 / 1e400（`Decode_V10BaseByteNonZero_FailClosed`、`Decode_V10CorruptEncryptedString_FailClosed`） |
| nodeVer | 0/1 | 2/3/255（`Decode_NodeVersionUnsupported_FailClosed`） |
| nodeFlag +0x150 | ==1（观测子集） | 0/2/255（`Decode_NodeFlag150Unobserved_FailClosed`） |
| 接口数 | ==0 | 1/255（`Decode_InterfaceCountNonZero_FailClosed`） |
| eqVer | 3 / 4（与 ver 的组合见下一行） | 0/1/2/5/255（`Decode_EquipmentVersionUnsupported_FailClosed`） |
| ver × eqVer 组合 | 仅 `(ver5, eqVer3)`、`(ver6, eqVer3)`、`(ver10, eqVer4)`（三者均在标本观测） | `(ver10, eqVer3)`、`(ver5, eqVer4)`（`Decode_UnobservedVerEqVerCombos_FailClosed`）；`(ver6, eqVer4)`（`Decode_EqVer4WithNonV10_FailClosed`） |
| eqKey | ==0x11 | 0x10/0x12（`Decode_V10EqKeyUnsupported_FailClosed`） |
| legacy 点/方向 | 有限（严格 BitDouble 选择子） | NaN/±Inf（`Decode_LegacyNonFinitePointOrDirection_FailClosed`）；选择子 3（`Decode_StrictBitDoubleSelector3_FailClosed`） |
| ver10 点/方向 | 有限（严格 BitDouble 选择子） | NaN/±Inf（`Decode_V10NonFinitePointOrDirection_FailClosed`） |
| legacy 标量 d208/d210/d218/d228/d230/d238/d240 | 有限 | NaN/±Inf（`Decode_LegacyNonFiniteScalars_FailClosed`） |
| ver10 标量（同上 7 项） | 有限 | NaN/±Inf 明文（`Decode_V10NonFiniteScalars_FailClosed`）；加密明文 `1e400` 溢出 +Inf，经 `DecString` 白名单后由标量 `Finite` 守卫拒绝（`Decode_V10EncryptedScalarOverflow_FailClosed`） |
| mirror 位 | 0..3（仅 bit0/bit1 被消费） | legacy 4/5/255（`Decode_LegacyMirrorFlagsUnobserved_FailClosed`）；ver10 4/-1（`Decode_V10InvalidEncryptedBoolOrMirror_FailClosed`） |
| ver10 bool 220 / autoScale | 0/1 | 2 / -1（`Decode_V10InvalidEncryptedBoolOrMirror_FailClosed`） |
| 截断 | — | ver10 多处长度 / ver5 多处长度（`Decode_TruncatedMain_FailClosed`） |

## 6. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchEquipmentDecoder` / `TchEquipmentGeom` | 新增 Core 解码器与模型（ver5/6/10；插入定位点 1 点折线；块引用未重建） |
| `TchOverlay` | 新增 `Equipments`（init 默认空；`IsEmpty` 覆盖） |
| `TchOverlayDecoder` | `TCH_EQUIPMENT` 进 `Equipments`（不进 Walls/Texts 等） |
| `TchOverlayStore` | `tch-overlay.json` 加性字段 `equipments`；旧侧车缺省/null 为空；坏元素 fail-closed |
| `TchSupportMatrix` | 新增 `TCH_EQUIPMENT` 登记项（静态矩阵 32 → 33 条） |
| `TchSessionSupportMatrix` | `Equipments` 计入产物 |
| `TchRenderItems` | 模型空间设备插入定位点渲染为只读开放折线 `tch:{handle}:{i}`；1 点标记按 `<2` 点规则跳过；块内/纸面不渲染 |

## 7. 披露（未重建）

- 块引用几何：`_ExplodeOrDraw2d` 以 `+0x1a0` 块记录（标本为 `$TwtSys$…` 匿名块）+ `+0x1e8` 插入点 + 方向角 + `GetInsertScale` 画块引用；块定义/块内实体不在 `TCH_EQUIPMENT` 载荷内 → 仅输出插入定位点 1 点折线，块内容不重建。
- 自动缩放缩放因子：`+0x248`（autoScale）=1 时 `GetInsertScale` 依赖运行期 `PScale`/`CustomPScaleFactor`（不在载荷内）→ 不计算最终缩放；仅解码 `ScaleX(+0x208)`、`Field210(+0x210)`、`Field218(+0x218)`、`Field230(+0x230)`、`Field238(+0x238)`、`Field240(+0x240)`、`Flag220`、`MirrorFlags(+0x1b0)` 原值。
- 文件中 `+0x228`/`+0x240` 在多数标本为未初始化残留值（arch-s3 含 1.186e-07/3117.55/8e27 等，elec-tdbe-02 含 1.75e186/-1e61；arch-s1 为 0）：按原 double 解码并披露，不归零/不裁剪（仅要求有限）。
- 接口表（`TPipeInterface`）、`TEntityFields` 条目、XDataMap 条目语义：标本均为空，未消费；非空 fail-closed。
- 未观测的 `ver × eqVer` 交叉组合（ver10+eqVer3、ver5/6+eqVer4）：标本中不存在（202 例仅 ver5/6+eqVer3、ver10+eqVer4），RE 未见容器版本与 eqVer 的合法性约束，故不猜测其语义，一律显式 fail-closed 拒绝（不尝试 legacy/加密支路交叉解析）；若将来标本出现此类组合再按 RE 事实放开。
- 加密标量 `TgDataEncrypt` 串解码仅做语法解析，有限性由各使用点的 `Finite` 守卫判定（ver10 d8/d10 头部守卫、eqVer4 7 标量守卫）：明文 `1e400` 通过 `DecString` 白名单并溢出为 ±Inf 即被守卫拒绝（NaN/±Infinity 明文先被 `DecString` 白名单拒绝）。
- 句柄目标不解析：block2d 指向的块记录内容、block3d 未解析；接口/其它句柄不暴露。
- `TDbEquipment` 的 `GetXml @0x1c0450d0`、3D 管道/块（`ExplodeOrDraw3d`/`ExplodeOrDrawPipe3d`）、文本标注、块内/纸面渲染：未重建。
- 类字节/文本流尾部残余位不消费（ver5 数据后 handle 流/填充；ver6/ver10 文本流尾部 24 bit 填充）。

## 8. Closure（2026-12-31 实测）

- **交付**：`TchEquipmentDecoder`（ver5/6/10 三容器 + TgDataEncrypt 加密数字串 + 点序重排 + 全字段校验 + 插入定位点 1 点）；`TchOverlay.Equipments`、侧车 `equipments`、静态/会话矩阵点亮（32→33）、View 设备定位点跳过；负向用例覆盖全部 fail-closed 分支。
- **标本实测**：arch-s1 15/15、arch-s3 121/121、elec-tdbe-02 66/66（合计 202/202）；arch-s2、elec-tdbe-01 零分母。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5755 通过 / 0 失败 / 47 跳过**（11 项目全绿：Core 1631、Data 1908/6 skip、View 934/3 skip、Cli 615/14 skip、Adapters.Acad 209/24 skip、Adapters.Zwcad 16、Acceptance 194、Llm 43、TArchBridge 76、Report 31、PerfBaseline 98；基线 47 跳过不变；较 Task 4b 的 5691 新增 64 例）。
- **残余**：同 §7。
