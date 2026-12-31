# TCH 读写缺口闭环 · Task 7：TCH_WATERTANK（TDbWaterTank）+ TCH_RECT（TDbRect）设计 spec

**日期**：2026-12-31　**状态**：已实现（closure 见 §8）　**前置**：Task 6（静态矩阵 35）；父 spec `docs/superpowers/specs/2026-12-31-tch-reverse-gap-inventory-design.md` §1.1（`TCH_WATERTANK` 1 + `TCH_RECT` 1）

## 0. 目标与范围

**目标**：完成 `TCH_WATERTANK`（`TDbWaterTank`，census：arch-s3 **1**）与 `TCH_RECT`（`TDbRect`，census：elec-tdbe-01 **1**）的「RE 规格 → 解码器 → overlay/侧车/支持矩阵/View 点亮 → 合成 + 标本断言」闭环（静态矩阵 35 → 37；本 Task 收口后父 spec §1.1 的 13 个未点亮类全部点亮）。

**范围内**：

- `TCH_WATERTANK`：`TDbWaterTank::dwgInFields @0x1c159930`（`tch_pipewire.arx`），父链 `TDbEntity::dwgInFields`（导入 `TCH_KERNAL.ARX` 的 `@0x1c4a2f40`：`AcDbEntity::dwgInFields` + `TEntityBase::DwgInFields @0x1c49bf40`）+ `TEntityFields::DwgIn`；观测容器 **ver=5 legacy 内联**（AC1018，arch-s3 1）：
  - `TEntityBase` 旧路：d8=100、d10=0、tbf=0、`TEntityFields` **2 条**（`SLEEPER_LEN=2.1`、`TANK_ELEV=0.0`，type=200 double；无 XDataMap，ver≤5）；
  - `TDbWaterTank ownVer=2`（<3 legacy 且 ≥2）：7×Point3d(+0x150/+0x168/+0x180/+0x198/+0x1b0/+0x1c8/+0x1e0) → bool+0x1f8 → bool+0x1fc → 4×byte(+0x200..+0x203) → 12×double(+0x208..+0x260) → 2×硬指针(+0x268/+0x270，句柄流) → bool+0x278 → byte+0x27c → Point3d+0x280 → 字符串+0x298（`FUN_1c026e70` 读串）。
  - 2D 输出：`ExplodeOrDraw2d @0x1c157990` 按 Shape(+0x200)=1、ShowType(+0x201)=0 分派 `DrawPlan @0x1c155a60`；DrawPlan 主线重建**平面主矩形** `TDbRect`（中心 +0x150、旋转 +0x240、宽 +0x230×1000、高 +0x238×1000）与 NeedHole(+0x1f8) 且 !+0x278 时**孔矩形**（中心 +0x168、旋转 +0x240、宽=高 +0x218×1000）→ 闭合折线入 `TchOverlay.WaterTanks` / 侧车 `waterTanks` / `TchSupportMatrix`（静态 37 条）/ `TchSessionSupportMatrix` / `TchRenderItems`（模型空间闭合折线）。
- `TCH_RECT`：`TDbRect::dwgInFields @0x1c309680` + `TDbCurveEntity::dwgInFields @0x1c4a2f40` + `TEntityBase::DwgInFields @0x1c49bf40`（均在 `tch_kernal.arx`）；观测容器 **ver=6 legacy 内联**（AC1018，elec-tdbe-01 1）：
  - `TEntityBase` 旧路：d8=100、d10=0、tbf=1（bit0 软指针计数 0）、`TEntityFields=0`、XDataMap 空（内联 `TDBXDATAMAP_BLOCK_BEGIN_` / `..._END_` 串）；
  - `TDbRect ownVer=2`（<3 legacy 且 ≥2）：ushort RectFlag(+0x150，BitShort) → Point3d center(+0x158) → double rotation(+0x170) → double width(+0x178) → double height(+0x180) → double elevation(+0x188) → Vector3d normal(+0x190) → byte BasePosition(+0x1a8)。
  - 2D 输出：`GetLowLeft @0x1c3088a0` / `GetLowRight @0x1c3089c0` / `GetUpRight @0x1c309120` / `GetUpLeft @0x1c309000` 四角（`GetPolyline @0x1c308c20` 闭合顺序 LowLeft→LowRight→UpRight→UpLeft）→ 闭合轮廓折线；`ExplodeOrDraw2d @0x1c308230` 的 RectFlag 1/2/3 对角线（LowLeft–UpRight 与/或 UpLeft–LowRight）→ 开放折线；进 `TchOverlay.Rects` / 侧车 `rects` / 静态矩阵 / 会话矩阵 / `TchRenderItems`。

**范围外 / 残余**：

- `TCH_WATERTANK` DrawPlan 其余细节：入水口/出水口标记圆与折线（+0x1b0/+0x1c8/+0x1e0）、孔矩形引出线、水位线/套管（+0x1fc 块：+0x260、+0x268 句柄、+0x203 方向）、Sleeper（+0x208/+0x210/+0x220/+0x228/+0x248/+0x250/+0x258/+0x260）、文字与标高标注（EntityFields `SLEEPER_LEN`/`TANK_ELEV` 的覆写语义未消费）、`DrawMainSect`/`DrawLeftSect`/圆形 `Shape=0/2`/`ShowType=1/2` 支路、3D/块引用（+0x270 句柄）→ 不重建（披露）。
- `TCH_RECT` 其它平面/对象坐标（acedTrans 仅支持 normal=(0,0,1)）、`RectFlag > 3`、`BasePosition != 0`、`ownVer 0/1/3`（TgDataEncrypt stream）、文本流容器、非空 XDataMap、`TEntityFields` 非空 → fail-closed。
- 线型/图层/颜色/布局、类数据尾部 AC1018 捕获残留位（与 path array/rect 同源）：不消费（披露）。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_WATERTANK | 解出 | overlay.WaterTanks | 关键分布 |
|---|---|---|---|---|---|
| arch-s3 | AC1018 legacy ver=5 内联 | 1 | 1 | 1 | handle 5C43；entityFields 2（SLEEPER_LEN=2.1、TANK_ELEV=0.0）；ownVer=2；Shape=1/ShowType=0/202=9/203=1；bool 1/1；point 0=(66549.6927, 1294099.6865, 0)、point 1=(67299.6927, 1297849.6865, 0)、余 0；double[12]=1.8/0/0.5/0.5/2/8/2/4.71238898/0/0/0/0.2；句柄 0x5C46/0x5C47；+0x278=0；+0x27c=0xFF；+0x280=(0,0,0)；+0x298="" |
| arch-s1 / arch-s2 / elec-tdbe-01 / elec-tdbe-02 | — | 0 | — | 0 | 零分母（其余 4 标本） |
| 合计 | — | **1** | **1（100%）** | **1** | — |

| 标本 | 容器 | TCH_RECT | 解出 | overlay.Rects | 关键分布 |
|---|---|---|---|---|---|
| elec-tdbe-01 | AC1018 legacy ver=6 内联 | 1 | 1 | 1 | ver=6；d8=100；d10=0；tbf=1（计数 0）；entityFields=0；空 XDataMap；ownVer=2；RectFlag=0；center=(-167565.30168138383, 230685.79456238757, 0)；rotation=0；width=18995.134623829596；height=54700.94060577953；elevation=0；normal=(0,0,1)；BasePosition=0 |
| arch-s1 / arch-s2 / arch-s3 / elec-tdbe-02 | — | 0 | — | 0 | 零分母（其余 4 标本） |
| 合计 | — | **1** | **1（100%）** | **1** | — |

**样本表**（`TchWaterTankSpecimenTests` / `TchRectSpecimenTests` 逐项断言）：

| 标本 | handle | 类 | 关键值 |
|---|---|---|---|
| arch-s3 | 5C43 | TCH_WATERTANK | 主矩形四角 (65549.6927, 1298099.6865)→(65549.6927, 1290099.6865)→(67549.6927, 1290099.6865)→(67549.6927, 1298099.6865)（旋转 3π/2、8000×2000）；孔矩形四角 (67049.6927, 1298099.6865)→…→(67549.6927, 1298099.6865)（500×500，旋转 3π/2）；两折线闭合 |
| elec-tdbe-01 | 101C934 | TCH_RECT | 轮廓四角 (-177062.86899329865, 203335.3242594978)→(-158067.73436946905, 203335.3242594978)→(-158067.73436946905, 258036.26486527734)→(-177062.86899329862, 258036.26486527734)；闭合无对角线 |

## 2. RE 事实（REA/Ghidra 只读）

| 符号 | 地址 | 事实 |
| --- | --- | --- |
| `TDbRect::rxInit` | `0x1c30a9f0` / `0x1c30aa90`（`tch_kernal.arx` SHA256 `0983e339999b4639266ab56071be05840e1c201e9a254098c6f0a41cc2f41c85`） | 注册 DXF 名 `TCH_RECT`（串 `0x1c7636b0` 引用） |
| `TDbRect::dwgInFields` | `0x1c309680` | `TDbCurveEntity::dwgInFields` → byte ownVer（>3 → 0x12d）；<3 legacy：`+0x148`(BitShort) → +0x150 → `+0x1a8`(Point3d) → +0x158 → `+0x188` ×4 double（+0x170/+0x178/+0x180/+0x188）→ `+0x1c8`(Vector3d) → +0x190 → own>=2：`+0x158`(byte) → local；`*(uint*)(this+0x1a8)=local[0]`；==3 stream：byte key + TgDataEncrypt 同序（未观测） |
| `TDbRect::dwgOutFields` | `0x1c309890` | 镜像；写 ownVer=2（saveVer<16）/3（≥16）；字段顺序同上 |
| `TDbRect::TDbRect` | `0x1c307b90` | 缺省 +0x150=0、+0x158..+0x188=0、normal(+0x190..+0x1a0)=(0,0,1)、+0x1a8=0（4 字节） |
| `TDbRect::GetRectFlag` / `GetBaseFlag` | `0x1c0813e0` / `0x1c0b0dd0` | 分别返回 `*(ushort*)(+0x150)` / `*(BasePosition*)(+0x1a8)` |
| `TDbRect::GetLowLeft` | `0x1c3088a0` | a=atan(h/w)（w<eps 且 h<eps → 中心点；w<eps 且 h≥eps → π/2）；r=sqrt(w²+h²)/2；acutPolar(center, rot+π+a, r) |
| `TDbRect::GetLowRight` | `0x1c3089c0` | 同 a/r；acutPolar(center, rot-a, r) |
| `TDbRect::GetUpRight` | `0x1c309120` | 同 a/r；acutPolar(center, rot+a, r) |
| `TDbRect::GetUpLeft` | `0x1c309000` | 同 a/r；acutPolar(center, rot+π-a, r) |
| `TDbRect::GetPolyline` | `0x1c308c20` | 四角顺序 LowLeft→LowRight→UpRight→UpLeft，闭合，setElevation(+0x188)，setNormal(+0x190) |
| `TDbRect::ExplodeOrDraw2d` | `0x1c308230` | w/h < `TchGeLib::Tasd1hshd1dhsj123`（1e-3）→ 不绘制；四角经 `FUN_1c137b30`（`0x1c137b30` = `acedTrans(point, normal(0x10..), WCS, disp=0)`，OCS→WCS）后 AppendNode 为闭合 `TGGePoly2D`；`*(short*)(base+0x150)`（此处 this=base+0x18，故 +0x138=base+0x150=RectFlag）：1→LowLeft–UpRight、2→UpLeft–LowRight、3→两条 |
| `TDbCurveEntity::dwgInFields` | `0x1c4a2f40`（kernal） | `AcDbEntity::dwgInFields` + `TEntityBase::DwgInFields(this+0x18)` |
| `TEntityBase::DwgInFields` | `0x1c49bf40`（kernal） | ver<9：d8(>1)/d10(>2)/tbf(>3：bit0/bit1 列表计数（ver>6 存 n+5/n+3）× 软指针句柄流)/TEntityFields(>4)/XDataMap(>5，串)/string(>7)；ver>=9 加密路（未观测于本 Task） |
| `TDbWaterTank::dwgInFields` | `0x1c159930`（`tch_pipewire.arx` SHA256 `9c76830bf8389ffc5e2048ffd0949d8efcf0294adcc10aba53aff4d62a93a90d`） | `TDbEntity::dwgInFields`（导入 `TCH_KERNAL.ARX:TDbEntity::dwgInFields`，同 `0x1c4a2f40`）→ byte ownVer（>3 → 0x12d）；<3 legacy：7×Point3d(`+0x1a8`，RVA +0x150/+0x168/+0x180/+0x198/+0x1b0/+0x1c8/+0x1e0) → bool×2(`+0x168` 1 bit，+0x1f8/+0x1fc) → byte×4(`+0x158`，+0x200..+0x203) → double×12(`+0x188`，+0x208..+0x260) → 硬指针×2(`+0x88` 句柄流，+0x268/+0x270) → own>=2：bool +0x278 → byte +0x27c → Point3d +0x280 → `FUN_1c026e70` 读串 +0x298；==3 stream：byte key + TgDataEncrypt 同序（未观测） |
| `TDbWaterTank::dwgOutFields` | `0x1c159f90` | 镜像；saveVer<16 写 ownVer=2、saveVer==7 写 1、>15 写 3；`>7` 时写 +0x278/+0x27c/+0x280/+0x298（串写 `filer+0xd0`） |
| `TDbWaterTank::ExplodeOrDraw2d` | `0x1c157990` | `this`=base+0x18：`*(byte*)(this+0x1e8)`=base+0x200=Shape、`*(byte*)(this+0x1e9)`=base+0x201=ShowType；Shape=1/ShowType=0 → `DrawPlan @0x1c155a60`；Shape=1/1 → DrawMainSect；1/2 → DrawLeftSect；Shape=0/2 → 圆支路 |
| `TDbWaterTank::DrawPlan` | `0x1c155a60` | 主矩形：`local_280 = (*+0x230)*1000`（宽）、`local_278 = (*+0x238)*1000`（高）、center=`*+0x150`、rotation=`*+0x240` → `TDbRect::ExplodeOrDraw2d`；`*(int*)(+0x1f8)!=0`：`+0x278==0` 时孔矩形 center=`+0x168`、rotation=`+0x240`、宽=高=`(*+0x218)*1000`，否则圆半径=`(*+0x218)*0.5*1000`；`*(int*)(+0x1fc)!=0` 为水位线/其它细节块 |
| `FUN_1c026e70` | `0x1c026e70`（pipewire） | `(**(code**)(*filer+0xc0))(filer,&wstr)`（AcDbDwgFiler readString）→ 写入 +0x298 |
| 类名关联说明 | — | 标本 DWG 类表名 `TCH_WATERTANK`；`tch_pipewire.arx` 仅见符号 `TDbWaterTank`（`?dwgInFields@TDbWaterTank@@UEAA…` 等），ARX 串表未见字面 `TCH_WATERTANK`。类关联由标本类数据与 `TDbWaterTank::dwgInFields @0x1c159930` 逐字段/逐位对齐（TEntityFields 2 条 + 7 点/2 bool/4 byte/12 double/2 句柄/own>=2 四字段，结束位 1271，随后为 AC1018 捕获残留位）确认（披露） |

**标本实测数据流**：

- arch-s3（`TCH_WATERTANK`，handle 5C43）：`ver=5` → d8=100、d10=0 → `tbf=0` → `TEntityFields count=2`（`SLEEPER_LEN` type 200 = 2.1；`TANK_ELEV` type 200 = 0.0）→ `ownVer=2` → 7×Point3d（P0=(66549.69267447271, 1294099.6865133406, 0)、P1=(67299.69267447271, 1297849.6865133406, 0)、P2..P6=(0,0,0)）→ bool 1、1 → byte 1/0/9/1 → double 1.8/0/0.5/0.5/2/8/2/4.71238898038469/0/0/0/0.2 → 句柄流 `52 5C46 52 5C47`（0x5C46、0x5C47）→ bool 0 → byte 0xFF → Point3d (0,0,0) → 串 ""（BitShort selector 10）。
- elec-tdbe-01（`TCH_RECT`，handle 16894260=0x101C934）：`ver=6` → d8=100、d10=0 → `tbf=1`（bit0 计数 0）→ `TEntityFields=0` → XDataMap 空（内联 BEGIN/END）→ `ownVer=2` → RectFlag=0 → center=(-167565.30168138383, 230685.79456238757, 0) → rotation=0 → width=18995.134623829596 → height=54700.94060577953 → elevation=0 → normal=(0,0,1) → BasePosition=0（其后为 AC1018 捕获残留位）。

**披露（AC1018 尾部）**：`TchRawPayload.ClassBytes` 在 AC1018 捕获到对象数据末尾，TCH 字段结束位之后存在残留位/句柄区（path array 45 bit、rect 48 bit、water tank 89 bit，其中 water tank 尾部含句柄位模式）；既有解码器均不消费类数据尾部，本 Task 沿用同一约定，不解释尾部内容。

## 3. 实现设计

- **Core**
  - 新增 `src/CadAgent.Core/Cad/Tarch/TchWaterTankDecoder.cs`：`TchWaterTankGeom` + `Decode(main, textStream, handleStream)`；仅支持 ver=5 内联 + tbf=0 + ownVer=2 + Shape=1/ShowType=0；`TEntityFields` 仅 type=200 double（计数 0..1024，超限/其它类型/非有限 → null）；2 个硬指针读句柄流；几何=主矩形闭合折线 + （NeedHole 且 !+0x278）孔矩形闭合折线（宽=高 `+0x218×1000`，尺寸下限 `TchGeLib::Tasd1hshd1dhsj123=1e-3`，常量 1000 直接来自 DrawPlan）。
  - 新增 `src/CadAgent.Core/Cad/Tarch/TchRectDecoder.cs`：`TchRectGeom` + `Decode(main, textStream, handleStream)`；仅支持 ver=6 内联 + tbf=1（计数 0）+ entityFields=0 + 空 XDataMap + ownVer=2；RectFlag 0..3；normal 须 (0,0,1)（容差 1e-6，同 cabletray）；BasePosition 须 0；角点复用 `TchRectDecoder.Corners`（四角公式与 RE 逐式一致，water tank 复用）；RectFlag 1/2/3 生成对角线开放折线；width/height < 1e-3 → null。
  - **Core 支持矩阵**：`TchSupportMatrix` 增 `TCH_WATERTANK`（`TchWaterTankDecoder`；Evidence=`1 有样标本 arch-s3 1/1（其余 4 标本 0；平面主矩形+孔矩形闭合折线）`）与 `TCH_RECT`（`TchRectDecoder`；Evidence=`1 有样标本 elec-tdbe-01 1/1（其余 4 标本 0；矩形轮廓闭合折线）`），35 → 37 条。
- **Data**：`TchOverlay.WaterTanks`/`Rects`（init 默认空；`IsEmpty` 覆盖）；`TchOverlayDecoder` 增 `TCH_WATERTANK`（主矩形+孔矩形闭合折线）与 `TCH_RECT`（轮廓闭合折线 + 对角线开放折线）分支；`TchOverlayStore` 侧车加性 `waterTanks`/`rects`（复用 `WallDto`；旧侧车缺省/null 为空，坏元素 fail-closed）；`TchSessionSupportMatrix.For` 计入两字段。
- **View**：`TchRenderItems.Build` 追加 `AddGeometry(overlay.WaterTanks)` 与 `AddGeometry(overlay.Rects)`（模型空间闭合/开放折线 `tch:{handle}:{i}`，只读；块内/纸面跳过）。

## 4. 验收与测试

- **Core** `TchWaterTankDecoderTests`：正向（默认全字段 + 主矩形/孔矩形角点、旋转标本角点、NeedHole=false、entityFields 空、+0x298 串往返）；负向：null/空/缺句柄流/文本流非空、未知 ver（0/4/6/10/255）、截断（1..8 字节）、头部非有限/选择子 3、tbf（1/2/3）、entityFields 非观测类型（101/5）/非有限值/计数 -1/计数 1025（1025 条完整字段）、ownVer（0/1/3）、点位非有限（索引 0/1/6）与选择子 3、12 个 double 索引 0/2/5/6/7 的 NaN/Inf 与选择子 3、句柄流缺第二句柄/非法 form/截断、Flag278=true、Point280 非有限/选择子 3、Shape（0/2/255）、ShowType（1/2/255）、主矩形/孔尺寸退化、Store/Mismatch 等。
- **Core** `TchRectDecoderTests`：正向（ver6 flag0 全字段与四角、标本几何值、RectFlag 1/2/3 对角线）；负向：null/空/文本流非空、未知 ver（0/5/7/10/255）、截断、d8/d10 非有限、选择子 3（center/width/normal）、tbf（0/2/3）与计数非 0、entityFields 非 0、XDataMap begin/end 非法、ownVer（0/1/3）、RectFlag（4/5/256）、center/rotation/width/height/elevation 非有限、normal 非 (0,0,1)（含 NaN/Inf）、BasePosition（1/2/255）、宽/高退化。
- **Core** `TchSupportMatrixTests`：+4 Theory 行（两新类大小写/空白），计数 35→37，重命名 `...WithThirtySevenLitEntriesAndEvidence`，两新类 Evidence 断言。
- **Data** `TchWaterTankSpecimenTests`（2 例）+ `TchRectSpecimenTests`（2 例）：arch-s3 1/1、elec-tdbe-01 1/1 + 零分母其余 4 标本。
- **Data** `TchOverlayStoreTests`：`SaveThenLoad_RoundTripsWaterTanksAndRects`、`Load_OldSidecarWithoutWaterTanksOrRects_LoadsEmpty`、`Load_SidecarWithBadWaterTankOrRectElement_FailClosed`。
- **Data** `TchSessionSupportMatrixTests`：计数 35→37，空 overlay 显式 `TCH_WATERTANK`/`TCH_RECT` false，`For_WaterTankOverlay_LightsOnlyWaterTank`、`For_RectOverlay_LightsOnlyRect`；未支持样本改用占位类名 `TCH_RECTCORNERSTAIR`（仅测试夹具字符串，不主张语料/RE 存在；37 类已全部点亮）。
- **View** `TchRenderItemsTests.Build_WaterTankAndRect_RenderedAsLockedClosedPolylines_BlockScopedSkipped`。
- 计数/占位依赖测试同步：`GateDetectorTests` / `UnparsedCensusTests` / `SupportMatrixNotesTests` / `TchSessionSupportMatrixTests` 原用 `TCH_WATERTANK` 充当「未点亮类」，现全部点亮 → 改用未点亮的 `TCH_RECTCORNERSTAIR`；`TchSupportMatrixLightUpTests`（elec-tdbe-01 真实标本）更新为 205/205 全支持、无未解析提示、折线 127→128（+TCH_RECT 轮廓），并加 `tch:101C934:0` 闭合 4 点断言。
- 全量门禁见 §8 closure。

## 5. fail-closed 允许位 / 子集与拒绝分支

| 字段 | 允许子集 | 拒绝分支（任一即返回 null）及负向用例 |
| --- | --- | --- |
| water tank 输入 | main/句柄流非空；textStream 空 | null/空/文本流非空（`Decode_NullEmptyOrMissingInputs_FailClosed`） |
| water tank ver | ==5（观测） | 0/4/6/10/255（`Decode_UnsupportedVersion_FailClosed`） |
| water tank 截断 | 完整类数据 | 截 1..8 字节（`Decode_Truncated_FailClosed`） |
| water tank d8/d10 | 有限 strict | NaN/Inf/选择子 3（`Decode_NonFiniteOrSelector3Header_FailClosed`） |
| water tank tbf | ==0（观测） | 1/2/3（`Decode_TbfUnobserved_FailClosed`） |
| water tank TEntityFields | 计数 0..1024；type==200；值有限 | type 101/5、NaN/Inf、计数 -1/1025（`Decode_EntityFieldUnobservedTypeOrNonFinite_FailClosed`） |
| water tank ownVer | ==2（观测） | 0/1/3（`Decode_OwnVersionUnsupported_FailClosed`） |
| water tank 7×Point3d | 有限 strict | 索引 0/1/6 非有限（`Decode_NonFinitePoint_FailClosed`）；选择子 3（`Decode_PointStrictSelector3_FailClosed`） |
| water tank 12×double | 有限 strict | 索引 0/2/5/6/7 NaN/Inf/选择子 3（`Decode_NonFiniteOrSelector3Double_FailClosed`） |
| water tank 句柄流 | 2 个可读句柄 | 缺第二句柄/坏 form/截断（`Decode_HandleStreamMissingSecondOrBadForm_FailClosed`） |
| water tank +0x278 | ==false（观测） | true（`Decode_Flag278Unobserved_FailClosed`） |
| water tank +0x280 | 有限 strict | NaN/Inf/选择子 3（`Decode_NonFiniteOrSelector3Point280_FailClosed`） |
| water tank Shape | ==1（观测） | 0/2/255（`Decode_ShapeUnobserved_FailClosed`） |
| water tank ShowType | ==0（观测） | 1/2/255（`Decode_ShowTypeUnobserved_FailClosed`） |
| water tank 主/孔尺寸 | 宽高 ≥1e-3 | 宽/高/孔为 0 或 1e-7（`Decode_DegeneratePlanOrHole_FailClosed`） |
| rect 输入 | main 非空；textStream 空 | null/空/文本流非空（`Decode_NullEmptyOrTextStream_FailClosed`） |
| rect ver | ==6（观测） | 0/5/7/10/255（`Decode_UnsupportedVersion_FailClosed`） |
| rect 截断 | 完整类数据 | 截 1..8 字节（`Decode_Truncated_FailClosed`） |
| rect d8/d10 | 有限 strict | NaN/Inf（`Decode_NonFiniteHeaderDoubles_FailClosed`） |
| rect 点/标量/向量选择子 | strict 0/1/2 | 选择子 3（`Decode_StrictSelector3_FailClosed`） |
| rect tbf | ==1 且计数 0 | tbf 0/2/3（`Decode_TbfUnobserved_FailClosed`）；计数 1（`Decode_TbfListNonZero_FailClosed`） |
| rect TEntityFields | ==0 | 1（`Decode_EntityFieldsNonZero_FailClosed`） |
| rect XDataMap | 空（BEGIN→END） | begin/end 非法（`Decode_NonEmptyXDataMap_FailClosed`） |
| rect ownVer | ==2（观测） | 0/1/3（`Decode_OwnVersionUnsupported_FailClosed`） |
| rect RectFlag | 0..3 | 4/5/256（`Decode_RectFlagOutOfRange_FailClosed`） |
| rect center/rotation/width/height/elevation | 有限 | NaN/Inf（`Decode_NonFiniteGeometry_FailClosed`） |
| rect normal | 恰为 (0,0,1)（容差 1e-6） | 非 (0,0,1)/非有限（`Decode_NormalNotUnitZ_FailClosed`） |
| rect BasePosition | ==0（观测） | 1/2/255（`Decode_BasePositionUnobserved_FailClosed`） |
| rect width/height | ≥1e-3 | 0/1e-4（`Decode_DegenerateWidthOrHeight_FailClosed`） |

## 6. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchWaterTankDecoder` / `TchWaterTankGeom` | 新增 Core 解码器与模型（ver5 内联 legacy；主矩形+孔矩形闭合折线；DrawPlan 其余细节未重建） |
| `TchRectDecoder` / `TchRectGeom` | 新增 Core 解码器与模型（ver6 内联 legacy；闭合轮廓 + RectFlag 对角线） |
| `TchOverlay` | 新增 `WaterTanks` / `Rects`（init 默认空；`IsEmpty` 覆盖） |
| `TchOverlayDecoder` | `TCH_WATERTANK` 进 `WaterTanks`、`TCH_RECT` 进 `Rects`（不进 Walls/Texts 等） |
| `TchOverlayStore` | `tch-overlay.json` 加性字段 `waterTanks` / `rects`；旧侧车缺省/null 为空；坏元素 fail-closed |
| `TchSupportMatrix` | 新增 `TCH_WATERTANK` / `TCH_RECT` 登记项（静态矩阵 35 → 37 条） |
| `TchSessionSupportMatrix` | `WaterTanks` / `Rects` 计入产物 |
| `TchRenderItems` | 模型空间闭合/开放折线渲染为只读折线 `tch:{handle}:{i}`；块内/纸面不渲染 |

## 7. 披露（未重建 / 未支持）

- `TCH_WATERTANK` DrawPlan 其余几何：`DrawPlan @0x1c155a60` 的入水/出水口圆圈（定位点 +0x1b0/+0x1c8/+0x1e0，半径 50）、孔引出线、水位线/套管块（+0x1fc、+0x260、+0x268 句柄、+0x203 方向）、Sleeper 阵列（+0x208/+0x210/+0x220/+0x228/+0x248/+0x250/+0x258/+0x260）、文字/标高标注、`DrawMainSect`/`DrawLeftSect`/圆形 `Shape=0/2`、`ShowType=1/2`、3D 与块引用不重建；overlay 仅输出平面主矩形与孔矩形（载荷矩形参数直接来自 DrawPlan）。`TEntityFields` 的 `SLEEPER_LEN`/`TANK_ELEV` 覆写语义（GetSleeperLen/GetElev）未消费，仅解码披露；`TCH_WATERTANK` 与 `TDbWaterTank` 的类名关联为结构对齐推断（ARX 串表无 `TCH_WATERTANK` 字面量）。
- `TCH_RECT`：仅重建法向 (0,0,1) 的平面矩形（acedTrans OCS→WCS 退化为恒等）；其它法向/`RectFlag>3`/`BasePosition!=0`/`ownVer 0/1/3`/文本流容器/非空 XDataMap/`TEntityFields` 非空 fail-closed；`+0x188` elevation 仅保存于 `TchRectGeom`（overlay 2D 折线不带 z）。
- 3D（`ExplodeOrDraw3d`）、线型/图层/颜色/布局、类数据尾部 AC1018 捕获残留位：不消费或披露。

## 8. Closure（2026-12-31 实测）

- **交付**：`TchWaterTankDecoder`（ver5 legacy；主矩形+孔矩形闭合折线；DrawPlan 其余细节披露）、`TchRectDecoder`（ver6 legacy；闭合轮廓 + RectFlag 对角线）；`TchOverlay.WaterTanks`/`Rects`、侧车、静态/会话矩阵点亮（35→37）、View 接线；负向用例覆盖全部 fail-closed 分支。
- **标本实测**：TCH_WATERTANK arch-s3 1/1；TCH_RECT elec-tdbe-01 1/1；零分母：water tank（arch-s1/arch-s2/elec-tdbe-01/elec-tdbe-02）、rect（arch-s1/arch-s2/arch-s3/elec-tdbe-02）。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **6001 通过 / 0 失败 / 47 跳过**（11 项目全绿：Core 1856、Data 1927/6 skip、View 936/3 skip、Cli 615/14 skip、Adapters.Acad 209/24 skip、Adapters.Zwcad 16、Acceptance 194、Llm 43、TArchBridge 76、Report 31、PerfBaseline 98；基线 47 跳过不变；较 Task 6 的 5916 新增 85 例：Core +75、Data +9、View +1）。
- **残余**：同 §7。
