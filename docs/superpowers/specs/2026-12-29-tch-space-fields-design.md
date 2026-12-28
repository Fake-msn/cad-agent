# TCH_SPACE 房间文本 / 孔布尔 / 填充与面积解码 · Batch 18 spec

**日期**：2026-12-29　**状态**：已实现（closure 见 §6）　**前置**：Batch 17（TCH_SPACE 基础边界，提交 `e0b3fec`）

## 0. 目标与范围

**目标**：解决 Batch 17 遗留的三项「未做」背后的逆向核对与解码缺口，避免后续再回头补：
1. **房间文本**：完整解码房间显示控制/方式字段、PScale/LayoutRotation、文本高/旋转/地板厚、名称/编号/别名串，按 `DrawTextInExplode`/`GetNameDistRatio*`/`GetCodeDistRatio`/`GetAreaDistRatio`/`GetAreaByPrecision` 公式生成房间文本项（名称/编号/别名/面积），并入 overlay Texts 渲染。
2. **孔布尔**：核对 `GetSubtractPolyByHoles` → `IsInBoundaryRange` → `TchSubExport::Subtract` → `TGRegion2D::SubtractBy`/`AcDbRegion` 调用链与触发条件；解码保留主边界+孔原始拓扑，渲染填充以 EvenOdd 跨路径挖岛等效实现孔扣除（外环+孔环即差集区域边界；不重写私有 TGRegion2D 布尔库）。
3. **填充与面积**：完整解码 `HasHatch`、HatchStyle/Color/Scale/Angle/TrueColor、StuccoThickness；面积按 RE 核对的原生公式 `（GrossArea - DeductArea）× AreaRatio + 5e-9`、默认 2 位小数 + IsDimUnit 时 `m²` 重算文本；HasHatch 时在 View 生成 `RenderKind.Hatch`（SOLID 实填，非 SOLID 边界轮廓；图案线渲染沿用 RenderItemDrawer 的既有 defer 约定）。

**范围外**：
- 全局 `TDbConfig` 对象（GCONFIG 精度/房间显示方式）不在 TCH 图元载流内，解码器按 RE 无全局对象分支取默认（显示方式=1、面积精度 2 位）并记录；图纸若有自定义全局配置需上层另行注入。
- `TGRegion2D::SubtractBy` 私有布尔库不重实现；仅当孔与主边界相交/互相相交的极端拓扑不保证与商业库逐点一致（标本孔恒 0）。
- 全面图案填充（ANSI31 等图案线生成）不在本批：RenderKind.Hatch 已按既有约定对非 SOLID 只描边界。
- 硬指针句柄流（文本样式/填充图层/面积图层）未映射：句柄流原始字节保留在 `TchRawPayload.HandleBytes`，本批解码不消费。
- 剖面/3D/布尔面（Has3D 等）与 AC1027 `TDbConfig`。

> **Batch 19 修订（2026-12-29）**：本 spec 的无全局配置回退（显示方式 1 / 精度 2）已被真实 `TCH_DBCONFIG` 解码取代（arch-s1 v11、arch-s3 v8 显示方式均为 19、精度 2）。真实配置下每房间只生成 1 条纯面积文本（`5.75m²`/`143.68m²`），文本数 276 → 138，纯面积分支偏移符号与 stream `tbf` 计数亦已修正；详见 `docs/superpowers/specs/2026-12-29-tch-space-config-handles-holes-design.md`。以下 §0 范围外的全局配置/句柄流/孔守卫条目与 §1 文本数按 Batch 19 覆盖。

## 1. 分母（5 标本实测）

| 标本 | TCH_SPACE | 边界/文本解出 | 文本项 | 字段实测 |
|---|---|---|---|---|
| arch-s1 | 10 | 10/10 | 20（每房间 Name+Area） | Scale=50、GrossArea 5.75 等、AreaText 如 5.75；HasHatch=false；TrueColor=0xC0000000；DisplayMode=1/DisplayFlag=1 |
| arch-s2 | 0 | — | 0 | |
| arch-s3 | 128 | 128/128 | 256（每房间 Name+Area） | Scale 100/500 不等；GrossArea 如 143.677；AreaText 143.68；AreaTextHeight=0.7×TextHeight；HasHatch=false |
| elec-tdbe-01 | 0 | — | 0 | |
| elec-tdbe-02 | 0 | — | 0 | |
| 合计 | **138** | **138/138** | **276** | 14 条 mode=0 块内（Space=block:...，不渲染）；其余 124 模型空间 |

所有标本：`DisplayMode=1`（无「房间显示控制」字段）、`DisplayFlag=1`（IsDimName+IsDimArea，不显示编号/单位）、`Name2Visible=false`、`Name3Visible=false`、`Field358=0`、`HatchColorIndex=256`、`HatchStyle="SOLID"`、`HatchScale=100`、`HatchAngle=0`、`HasHatch=false`、`FloorThickness=120`、`ClearHeight=3000`、`StuccoThickness=0`。`RoomName2="ROOM"` 存在于串段但不可见；`RoomName3=""`。

## 2. RE 规格

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10，SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0。

### 2.1 TEntityBase 公共层（`TEntityBase::DwgInFields` @0x1c49bf40）

- legacy ver>1：`d8` 写入 TEntityBase+8 = **PScale**（绘图比例，标本 100/500）；ver>2：`d10` 写入 +0x10 = **LayoutRotation**（标本 0/极小浮点）。
- stream：同样在文本流前置 `d8/d10` 加密标量；`TDReadItem` 存同两字段。
- `TEntityFields` 动态字段表（key 串 + BitShort 类型 + 值）：本批捕获为 key→value 映射（支持 0 bool、1/2/3 u8、4/5 short、6/7 int、100 嵌套、101 串、200 double、208 硬指针句柄流占位）。
- `TEntityBase::Fields` 房间相关字段名（与 RE 对照）：
  - `房间显示控制`（byte，默认 1）
  - `房间显示方式`（byte，仅控制==0 时由 `GetSpaceDispFlag` 读取）
  - `填充真彩颜色`（int，覆盖 +0x368 作为 HatchTrueColor；标本 = -1073741824 → 0xC0000000）
  - `粉刷层厚度`（double，默认 0）
  - `房间面积图层`（硬指针 208，句柄流）

### 2.2 关键字段与 getter 对照（TDbSpace this 偏移）

| 偏移 | 含义（RE/getter） | 标本 |
|---|---|---|
| +0x150 | type（BitShort） | 164/2816/32882 等 |
| +0x158 | LabelPosition AcGePoint3d | 房间标签锚点 |
| +0x170 | Room_Number（GetXml Room_Number） | 1044/1019 等 |
| +0x178 | Room_Name1（GetXml Room_Name1；默认文本） | 面积/房间/建筑面积 |
| +0x180 | GrossArea（GetAreaByPrecision 首项） | 5.75 / 143.677 |
| +0x188..+0x1c8 | 面积/体积相关 double（GetTips；+0x1b8=ClearHeight） | ClearHeight=3000 |
| +0x1d0 | 主边界 TGGePoly2D（GetPathPoly / GetXml Baseline） | 同 Batch 17 |
| +0x260 | 孔列表（GetHoleNum） | specimens 0 |
| +0x2a0 | DeductArea（GetAreaByPrecision 扣减项） | 0 |
| +0x2a8 | PropertyFlags：bit0 IsMask、bit4 IsBalcony、bit6 HalfArea、bit7 HasHatch | 0x15 / 0 |
| +0x2b0 | TextStyleId（硬指针） | 句柄流 |
| +0x2b8 | TextHeight（GetTextHeight 基数） | 3.5 / 5.0 |
| +0x2c0 | Rotation（GetRotation；DrawTextInExplode 未使用） | 0 |
| +0x2c8 | FloorThickness（GetFloorThick / GetXml Area_thick） | 120 |
| +0x2d0 | AreaTextStyleId（硬指针） | 句柄流（own<7 复制 TextStyleId） |
| +0x2d8 | AreaTextHeight（GetTextHeightArea 基数） | own<7: 0.7×2b8=2.45；stream=3.5 |
| +0x2e0 | 关联实体软指针列表（计数，句柄流） | nSoft |
| +0x320..+0x340 | 5 doubles（面积/体积附属） | 26.0 等 |
| +0x348/+0x350 | 2 串（标本空） | "" |
| +0x358 | uint（标本 0） | 0 |
| +0x35c | AreaType（GetType：0 使用/1 套内/2 建筑/3 洞口/4 公摊/5 阳台/-1 其他） | 0 |
| +0x360 | HatchStyle 串（GetHatchStyle） | "SOLID" |
| +0x368 | HatchColorIndex ushort（GetHatchColor） | 256 |
| +0x370 | HatchLayer 硬指针（GetHatchLayer） | 句柄流 |
| +0x378 | HatchScale（GetHatchScale） | 100 |
| +0x380 | HatchAngle（GetHatchAngle） | 0 |
| +0x408 | Name2Visible（GetText 守卫） | false |
| +0x410 | Room_Name2（GetSndName / GetXml Room_Name2） | "ROOM" |
| +0x419 | Name3Visible（stream own9 才读；GetText 守卫） | false |
| +0x420 | Room_Name3（GetTrdName / GetXml Room_Name3） | "" |
| +0x428 | AreaRatio（GetAreaRatio；由 +0x2a8 bit6 默认 0.5/1.0；own9 显式） | 1.0 |

### 2.3 房间文本定位/显示公式（`DrawTextInExplode` @0x1c3194a0 等）

- `IsDimArea = flag&1`；`IsDimUnit = (flag>>1)&1`；`IsDimCode = (flag&8)||(flag&4)`；`IsDimName = (flag&8)||((flag&0x14)==0)`；flag 来自 `GetSpaceDispFlag`：`房间显示控制==0` 时取 `房间显示方式` 字段，否则取全局 TDbConfig（无全局对象默认 1；本解码默认 1）。
- 文本高：`TextHeight × PScale`（名称/编号），`AreaTextHeight × PScale`（面积文本）。
- 文本偏移：`dy = ratio × 文本高因子`；`x = lx - sin(LayoutRotation)×dy`，`y = ly + cos(LayoutRotation)×dy`，`z = lz`（`TADSGePoint3d::GetRotationMatrix` 围绕标签锚点旋转；文本实体 RotationRad=0，DrawTextInExplode 不调用 SetRotation）。
- 比例函数（完全按 decompile）：
  - `NameDistRatio(which)`：`!(Name&&Code)` 时 `Name&&Name2Visible → which!=0?1.4:0.25` 否则 `0.7`；`Name&&Code` 时 `Name2Visible==false → AreaType==2?0.7:1.6`；`Name2Visible → which==0?1.1:2.25`（AreaType!=2）否则 `which!=0?1.4:0.25`。
  - `NameDistRatioPlus = Name&&Code&&AreaType!=2 ? -0.05 : -0.95`。
  - `CodeDistRatio`：`!(Name&&Code)→0.7`；`!Name2Visible→0.25`；`Name3Visible→-1.4` 否则 `-0.25`。
  - `AreaDistRatio`：`!(Name&&Code)`：`Name&&Name2Visible → Name3Visible?-2.1:-0.95` 否则 `-0.5`；`Name&&Code`：`Name2Visible==false → AreaType==2?-0.5:-1.1`；`Name2Visible → d=(AreaType==2?-0.95:-1.6)，Name3Visible?d-1.15:d`。
- 文本选择与顺序（`DrawTextInExplode`）：
  - Name&&Code：Name1 (`+0x178`，ratio NameDistRatio(1)) → Name2（`+0x410`，可见才画，ratio(0)）→ Name3（`+0x420`，可见才画，ratioPlus）→ Code（`+0x170`，AreaType!=2 才画，CodeDistRatio）→ Area。
  - 其它且 Name||Code：主文本 = Code?`+0x170`:`+0x178`（ratio NameDistRatio(1)）→ 若 Name 且 Name2 可见 → Name2（ratio(0)）→ 若 Name 且 Name3 可见 → Name3（ratioPlus）→ Area。
  - Area（`IsDimArea`）：文本来自 `GetAreaByPrecision`；非纯面积分支时 Y 偏移使用名称文本高因子，纯面积分支使用面积文本高因子；比例 `AreaDistRatio`；纯面积分支文本高 `AreaTextHeight×PScale`，其余文本高名称为 `TextHeight×PScale`、面积为 `AreaTextHeight×PScale`。
- 面积文本：`(GrossArea - DeductArea) × AreaRatio + 5e-9` 以全局配置小数位格式化（无全局配置默认 `F2`，如 `143.68`、`5.75`）；`IsDimUnit` 时追加 `m²`；**原生绘制不按多边形坐标重算面积，直接用存储字段**。
- 字段值示例（同一房间）：51B stream `TextHeight=5, Scale=50` → Name y = 170848.177 + 0.7×250 = 171023.177（h=250）；Area y = 170848.177 - 0.5×250 = 170723.177（h=3.5×50=175），文本 `5.75`。17C0 legacy `TextHeight=3.5, Scale=100` → Name y = -290773.825 + 245 = -290528.825（h=350）；Area y = -290773.825 - 175 = -290948.825（h=245），文本 `143.68`。

### 2.4 填充（Hatch）与面积/孔

- `HasHatch = (+0x2a8 & 0x80) != 0`；标本全 false，但字段已解码：HatchStyle `+0x360`、ColorIndex `+0x368`、HatchScale `+0x378`、HatchAngle `+0x380`、TrueColor 来自字段 `填充真彩颜色`（缺省为 ColorIndex 值）。
- `GetAreaByPrecision` 公式与小数位：`TDbConfig[0x1f8]` 决定 0..8 位，缺省 2 位；`GetAreaDistRatio` 仅用于面积文本 Y 偏移。
- 孔布尔链（RE 核对）：`GetSubtractPolyByHoles` 要求主边界顶点≥3；逐孔调用 `IsInBoundaryRange(hole, main)`（内部 `TGGePoly2D::AsRegion` 建 `AcDbRegion`，用面积差 `<1.0` 判定）通过后 `TchSubExport::Subtract(main, hole, result)`（内部 `TGRegion2D::SubtractBy`/`AcDbRegion` 布尔差），结果仅 1 块时替换主边界；否则放弃返回 false。解码保留 `Outer` 与全部 `Holes` 原始拓扑（bulge 16 段细分前的顶点也保留）；填充渲染用 `RenderKind.Hatch` 的 EvenOdd 跨路径挖岛（外环+孔环路径以 NaN 分隔）等效实现孔扣除，边界显示保留闭环折线。

## 3. 实现设计

- **Core `TchSpaceGeom` 扩展**：新增 Scale/LayoutRotation/GrossArea/DeductArea/EffectiveArea/ClearHeight/Rotation/FloorThickness/AreaTextHeight/DisplayMode/DisplayFlag/Name2Visible/Name3Visible/Str348/Str350/Field358/HatchColorIndex/HatchScale/HatchAngle/HatchTrueColor/StuccoThickness/AreaText/Texts（TchSpaceText）；`HasHatch/IsMask/IsBalcony/HalfArea` 派生；保留原有 Kind/Str170/Str178/PropertyFlags(DisplayFlags)/AreaRatio/TextHeight/AreaType/Str360/Str410/Str420/Outer/Holes 属性兼容。
- **TEntityFields 捕获**：`TchSpaceDecoder.ReadEntityFieldsMap` 读取 key→value（含嵌套、bool/u8/short/int/double/string/208 占位），用于显示控制/方式、粉刷厚度、真彩颜色。
- **文本生成**：`BuildTexts` 按 §2.3 生成 `TchSpaceText(Kind, Text, X, Y, Z, Height, RotationRad)`；`FormatArea` 按默认 2 位 + `m²`。
- **Data/View**：`TchOverlayDecoder` 将 `TchSpaceText` 转为 `TchTextRecord`（Handle=`{spaceHandle}#T{i}`、DxfClass=`TCH_SPACE_TEXT`（派生文本独立类名，避免污染支持矩阵/缺产物判定）、Space 沿用）入 `TchOverlay.Texts`；`TchGeomRecord` 增可选 init 属性 `Hatch/HatchFill/HatchScale/HatchAngleRad/HatchTrueColor`；`TchOverlayStore` 的 `WallDto` 增可选 hatch 字段加性持久化（缺省/旧侧车默认 false/0，非有限 hatch scale/angle fail-closed）；`TchRenderItems.AddGeometry` 对 `Hatch` 记录生成 `RenderKind.Hatch`（外环+孔环以 NaN 分隔，Fill=$HatchFill，handle `tch:{handle}:0`），否则仍输出 `Polyline`。
- **兼容**：无 hatch 的标本输出与 Batch 17 一致；TchSpace 边界/track 不变；静态支持矩阵仍 20 条（类未新增）。

## 4. 验收与测试

- **Core `TchSpaceDecoderTests`（33 例）**：保留原 22 例，新增 11 例覆盖默认 Name+Area 文本与高度/偏移、LayoutRotation 旋转偏移、显示控制/方式字段与单位 m²/粉刷层/真彩覆盖、显示方式非 0 忽略字段、Name2 比例、Hatch 元数据与派生位、stream 默认文本与 AreaRatio=0.5、own9 Name3 与 AreaTextHeight、Area 扣减公式与字段覆盖、Name+Code 双显示比例、stream Hatch 字段。
- **Data `TchSpaceSpecimenTests`（3 例）**：arch-s1 10/10（Room 文本 20 条、51B 文本/面积/字段断言）、arch-s3 128/128（Room 文本 256 条、17C0 文本/面积/Scale=100 样本、Scale 非常量、块 14、零分母 3 标本）。
- **Data 合成**：`TchSyntheticPayloads.SpaceV5` 增 hatch 参数；`TchOverlayDecoderTests` 增 `Decode_SpaceV5_ReturnsRoomTextsAndHatchMetadata`（4 文本、hatch 字段、文本 Y）；`TchOverlayStoreTests` 增 `SaveThenLoad_RoundTripsSpaceHatchMetadata`。
- **View**：`TchRenderItemsTests` 增 `Build_SpaceHatchInjectedAsHatchItem_WithHoleSeparatorAndBlockSkipped`（Fill true/false、NaN 分隔、短路径/块跳过）。
- 全量门禁见 §6 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchSpaceGeom` | 加 20+ 解码字段与 `Texts`/`AreaText`；旧属性保留 |
| `TchSpaceDecoder` | 捕获 TEntityFields；生成房间文本/面积文本；解码 hatch/stucco/truecolor/scale/layoutRotation |
| `TchGeomRecord` | 新增可选 Hatch/HatchFill/HatchScale/HatchAngleRad/HatchTrueColor（默认 false/0，位置构造兼容） |
| `TchOverlayDecoder` | `TCH_SPACE` 访问同时产出 `Spaces` 记录与 `Texts` 的 `{handle}#T{i}`（DxfClass=`TCH_SPACE_TEXT`）文本记录 |
| `TchOverlayStore` | `WallDto` 加性可选 hatch 字段；旧侧车缺省兼容；非有限 hatch 数值 fail-closed |
| `TchRenderItems` | 对 `Hatch=true` 的空间输出 `RenderKind.Hatch`（SOLID 实填 / 非 SOLID 边界轮廓）；房间文本沿用 Texts 文本渲染 |
| 全局配置 | TDbConfig 不在图元流内：显示方式默认 1、面积精度默认 2 位（文档披露；后续可注入配置） |

## 6. Closure（2026-12-29 实测）

- **Batch 18 交付**：`TchSpaceDecoder` 完整解码 TEntityBase PScale/LayoutRotation、TEntityFields（显示控制/方式、粉刷层、真彩颜色）、房间文本/面积/填充字段，生成 Name/Name2/Name3/Code/Area 文本项；`TchOverlayDecoder` 输出 `TCH_SPACE_TEXT` 房间文本与 hatch 元数据；`TchGeomRecord`/`TchOverlayStore` 加性 hatch 字段；`TchRenderItems` 支持 `RenderKind.Hatch`（EvenOdd 挖岛，SOLID 实填，非 SOLID 边界）。
- **标本实测**：138/138 边界 + 276 条房间文本（arch-s1 20、arch-s3 256）；51B/17C0 文本坐标与面积文本 `5.75`/`143.68` 已核对；arch-s3 Scale 100/500 均正确按 scale 计算文本高度与偏移；14 条块内不渲染。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5153 通过 / 0 失败 / 47 跳过**（11 项目全绿：Core 1130、Data 1818、View 923、Cli 615、Acad 209、Zwcad 16、Acceptance 194、PerfBaseline 98、TArchBridge 76、Llm 43、Report 31）；临时探针已删。
- **审查**：合并前按流程派 ISTQB 审查本分支全量 diff（push/合并逐次授权，本提交仅本地）。
- **残余**：全局 TDbConfig 对象（自定义显示方式/面积精度）不在此图元载流（默认 1 / F2）；TGRegion2D 私有布尔库未重写（EvenOdd 挖岛兼顾边界/填充）；非 SOLID 图案线沿用既有 defer；硬指针句柄流未映射。
