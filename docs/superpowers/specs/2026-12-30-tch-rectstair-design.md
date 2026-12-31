# TCH 剩余几何类补齐 · Batch 24：TCH_RECTSTAIR 设计 spec

**日期**：2026-12-30　**状态**：已实现（closure 见 §7）　**前置**：Batch 23（TCH_LINESTAIR 容器/分支，提交 `63ab1a6`）

## 0. 目标与范围

**目标**：完成几何类 `TCH_RECTSTAIR`（`TDbRectStair`，`TDbPolyPathEnt/TDbCurveEntity` 派生）的「RE 规格 → 两容器字段解码 → `TDbRectStair::ExplodeTo` + `ExplodeOrDraw2d` 两跑直线楼梯与休息平台几何重建 → overlay/侧车/矩阵/渲染点亮 → 单测 + 2 有样标本 17/17 断言」闭环。

**范围内**：
- 容器：legacy ver5 `TDbPolyPathEnt own=2` + `TDbRectStair own=4` 直读；V10 加密流 `ver=10/11 ver18=0x11/0x12`、`TEntityBase` 公共头、`TDbPolyPathEnt own=3/own2`、`TDbRectStair own=7/own18` + 31 个加密标量（Point3d 主流 `(a,b,c)→(c,a,b)`）；XDataMap 捕获 `T20V7d2` 第二跑宽度覆盖。
- 几何：`TDbRectStair::ExplodeTo` 构造两跑 `TDbLineStair`（第一跑 rotation=矩形旋转、长度=踏步宽×(steps1-1)、位置按 startSide/slabSize/总宽；第二跑 rotation+π、z=第一跑 z+steps1×stepHeight）并按 `TDbStair::ExplodeOrDraw2d` 复用 `TchLineStairDecoder.Build` 生成 2DFlag 1/2/3 几何；platform 轮廓矩形 `[UpShift, UpRight, Origin, MidShift]`（`ExplodeTo` slab size 公式，标本 `steps1==steps2` → slab1=slab2=+0x170；路径面积>0 时反转）；`ExplodeOrDraw2d` 的 `CalSectPos` 剖切位置（标本 ascent=false、cutElevation<steps1*stepHeight → 0.5/0.5）决定第一跑 2DFlag=2/3 的 `breakStart/breakEnd`。
- 输出入 `TchOverlay.RectStairs`（两跑分段开放折线 + 平台闭合折线）；侧车加性 `rectStairs`；静态矩阵 23→24；View 折线渲染；标本 s1 9/9 + s3 8/8 = 17/17。

**范围外 / 残余（fail-closed 或披露）**：
- 内部栏杆（`TDbHandRail::ExplodeOrDraw2d` + 绑定路径多边形 `local_418`）与箭头符号（`GetDefaultArrow`/`TDbSymbArrow`，标本 flags bit10=1）：本批未重建，仅输出两跑楼梯与平台主几何（在 §6 披露；flags 仍校验为标本值 `0x60605`）。
- 非标本标志位/组合 fail-closed：flags != `0x60605`（含 ascent bit1、arcPlatform bit3、outRail bit13、侧梁 bit20/21、双 evaRadius bit22 等）、alignment != 2、slab1 != slab2、`GetSectStairPos != 0`（kind 0/1 时）、非 ascent/非剖面放置异常、legacy ver != 5 / rectOwn != 4 / polyOwn != 2、stream rectOwn != 7 / PolyOwn > 3。
- 3D 几何、块内/纸面渲染跳过由渲染层既有规则处理；`T20V7d2` 以外的 XData 键按未知/跳过（只识别标本观测类型 3/5/8/0x4005..0x4009）。

## 1. 分母（2 有样标本实测）

| 标本 | 容器 | TCH_RECTSTAIR | 解出 | overlay.RectStairs | Kind / 字段 |
|---|---|---|---|---|---|
| arch-s1 | AC1027 V10 加密流（ver=10 ver18=0x11，polyOwn=3，rectOwn=7 own18=0x11） | 9 | 9 | 9 | kind 0×4、1×2、2×3；全模型空间；steps 9/10、steps1==steps2、treadWidth=260、stairWidth=1250/1275/1300、slab=1200..1870、rotation=π、z=0 |
| arch-s3 | AC1018 V5 legacy（ver=5，polyOwn=2，rectOwn=4） | 8 | 8 | 8 | kind 0×8；全模型空间；steps 9/10、treadWidth=260、stairWidth=1250/1275、slab=1350..1600、rotation=π/π/2/2π、startSide 0×3/1×5 |
| arch-s2 / elec-tdbe-01 / elec-tdbe-02 | — | 0 | — | 0 | |
| 合计 | — | **17** | **17（100%）** | **17** | flags 全为 0x60605、alignment=2 |

**样本表**：
- `arch-s1 5887`：origin=(102323.85743550037, 65807.9402377219, 0)、rotation=π、steps=10/10、treadWidth=260、stairWidth=1275、totalWidth=2650、slab=1610、cutElevation=675、breakAngle=30°、kind=0/startSide=0；两跑 25 段 + 平台 4 点（面积 2650×1610）。
- `arch-s3 66D5`：origin=(68199.9658402423, 93499.68651333742, 0)、rotation=π、steps=10/10、stairWidth=1275、totalWidth=2700、slab=1500、kind=0/startSide=1；25 段 + 平台 4 点（面积 2700×1500）。

## 2. RE 规格

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10，SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0 只读。

### 2.1 解析

- `TDbPolyPathEnt::dwgInFields` @0x1c300840：TDbCurveEntity base 后 own<=3；own<3 读软指针（句柄流）；own==3 读 own2 + TDReadItem 软指针（忽略）。
- `TDbRectStair::dwgInFields` @0x1c41e1f0：rectOwn<8；
  - own<7（legacy）：Point3d +0x178（filer 0x1a8）；double +0x190、+0x158、+0x160、+0x168、+0x170；u8 +0x198/+0x199；double +0x1a0/+0x1a8；u8 +0x1c0/+0x1c1/+0x1c2；double +0x1b0/+0x1b8；BitLong +0x1c4；double +0x1c8/+0x1d0/+0x1d8；own>=3: double +0x200/+0x208、u8 +0x210；own>=4: double +0x218/+0x220/+0x228/+0x230/+0x238/+0x248/+0x240/+0x250/+0x258、3 硬指针忽略；own<5 或 saveVer<0xb → +0x260=9。
  - own==7（加密流）：own18 u8 + `TDReadItem` 标量序列：Point3d（主流序 (a,b,c)→世界 (c,a,b)），随后 31 个文本加密标量：d190,d158,d160,d168,d170,b198,b199,d1a0,d1a8,b1c0,b1c1,b1c2,d1b0,d1b8,u1c4,d1c8,d1d0,d1d8,d200,d208,b210,d218,d220,d228,d230,d238,d248,d240,d250,d258,u260；4+3 硬指针忽略。
- 密钥：`TchEncDim2Decoder.Keys(ver18/own18, layout)`，`TchSymbWithTextCodec.DecNext`；XDataMap 捕获 type5 key `T20V7d2` → `GetStairWidth2` 覆盖值（标本 map 空，默认 +0x168）。
- 主字段语义：+0x190 Rotation、+0x158 StepHeight、+0x160 TreadWidth、+0x168 StairWidth1、+0x170 MStairWidth/Slab（标本 d248=d240=d170）、+0x198 Steps1、+0x199 Steps2、+0x1c0 Kind（0/1/2）、+0x1c1 StartSide、+0x1c2 Alignment、+0x1c4 Flags（`0x60605` = onGround|slant|manualSectPos|arrow|connectRail|showSlab）、+0x1d0/+0x1d8 梁高/厚、+0x1d8? 见 spec 表；+0x228 CutElevation、+0x230 BreakAngle、+0x1a0 TotalWidth。

### 2.2 几何（`TDbRectStair::ExplodeTo` @0x1c416d30 + `ExplodeOrDraw2d` @0x1c413aa0）

- `Up = Origin + polar(Rotation, TotalWidth)`；`MidShift = Origin + polar(Rotation-90°, slab1/2)`；`UpShift = Up + polar(Rotation-90°, slab2/1)`（startSide=0/1 对应 slab1/2）。
- 两跑（ascent=false）：`n1=steps1-1`、`n2=steps2-1`；`length1=n1×TreadWidth`；`elevation=OriginZ+steps1×StepHeight`；第一跑 `Rotation=normalize(Rotation)`、`Origin=MidShift+polar(Rotation-90°,length1)`（startSide=0）或 `UpShift+polar(Rotation-90°,length1)+polar(Rotation+180°,StairWidth1)`（startSide=1）、z=OriginZ、StepNum=steps1、StairWidth=StairWidth1、2DFlag=kind==0?2:kind==1?3:1；第二跑 `Rotation=normalize(Rotation+π)`、`Origin=UpShift`（startSide=0）或 `MidShift+polar(Rotation,StairWidth2)`（startSide=1）、z=elevation、StepNum=steps2、StairWidth=StairWidth2、2DFlag=1。
- `GetSectStairPos`：kind==2 → -1；否则 `0<CutElevation<steps1×StepHeight` → 0；`GetSectStepNum` + `CalSectPos`（tan(30°)×z×0.5，z=0）给第一跑 section 位置 `breakStart=breakEnd=0.5`（若设置值在 (0,1)）。
- 平台轮廓：`ExplodeTo` slab size 取 `GetSlabSize1/2`（alignment=2、steps 相等 → 均 d170）；本批 `slab1==slab2` 时节点 `[UpShift, Up, Origin, MidShift]`，`PathArea>0` 反转；`IsArcPlatform` 无标本 fail-closed。
- 子跑几何复用 `TchLineStairDecoder.Build`（2DFlag=1/2/3，breakStart/End、flags190=4 slant、3DFlag=kind!=2?1:0、侧梁位 0）。

## 3. 实现设计

- **Core**：新增 `src/CadAgent.Core/Cad/Tarch/TchRectStairDecoder.cs`：`TchRectStairGeom` 记录（Version/PolyOwn/RectOwn/Origin/Rotation/StepHeight/TreadWidth/StairWidth1/2/Steps1/2/Kind/StartSide/Alignment/Flags/CutElevation/BreakAngle/SlabSize1/2/TotalWidth/Segments/SlabOutline）+ `Decode`（legacy ver5 own4/stream ver10·11 own7）+ `Build`（两跑 `TchLineStairDecoder.Build` + 平台轮廓）；`TchLineStairDecoder.Build` 改 internal 复用。
- **Data**：`TchOverlay.RectStairs`（init 默认空；`IsEmpty` 覆盖）；`TchOverlayDecoder` 增 `TCH_RECTSTAIR` 分支（分段开放折线 + 平台闭合折线）；`TchOverlayStore` 加性 `rectStairs`（旧侧车缺字段=空）；`TchSessionSupportMatrix` 计入 `RectStairs`。
- **Core 支持矩阵**：`TchSupportMatrix` 增 `TCH_RECTSTAIR`（Decoder=`TchRectStairDecoder`，Evidence=`2 有样标本 17/17`），静态矩阵 23→24。
- **View**：`TchRenderItems.Build` 追加注入 `overlay.RectStairs`（模型空间开放/闭合折线，块内/纸面/<2 点跳过）。

## 4. 验收与测试

- **Core** `TchRectStairDecoderTests`（5 例）：legacy kind0 两跑+平台面积/角点断言；stream v10 与 legacy 逐段/平台一致；kind1 (2DFlag3) 34 段、kind2 24 段；非法/不支持 fail-closed（includes flags!=0x60605、alignment!=2、slab<=0、steps1=1、截断、无 text、断流）。
- **Core 矩阵** `TchSupportMatrixTests`：大小写/空白 → true；24 条登记含 `TchRectStairDecoder`/`17/17`。
- **Data** `TchRectStairSpecimenTests`（3 例）：arch-s1 9/9（kind 4/2/3、样本 5887 坐标/面积）；arch-s3 8/8（legacy、startSide 5/3、样本 66D5）；arch-s2/elec-01/02 零分母。`TchOverlayStoreTests.SaveThenLoad_RoundTripsRectStairs`；`TchSessionSupportMatrixTests.For_RectStairOverlay_LightsOnlyRectStair`。
- **View** `TchRenderItemsTests.Build_RectStairInjectedAsLockedOpenAndClosedPolylines_BlockScopedAndShortSkipped`。
- 全量门禁见 §7 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchRectStairDecoder` / `TchRectStairGeom` | 新增 Core 解码器与模型（两容器 + ExplodeTo 两跑/平台几何） |
| `TchLineStairDecoder.Build` | private→internal（供 RectStair 构造子跑几何） |
| `TchOverlay` | 新增 `RectStairs`（init 默认空；`IsEmpty` 覆盖） |
| `TchOverlayDecoder` | `TCH_RECTSTAIR` 进 `RectStairs`（子段开放折线 + 平台闭合折线） |
| `TchOverlayStore` | 侧车加性 `rectStairs`；旧侧车缺省/null 为空；坏元素 fail-closed |
| `TchSupportMatrix` | 新增 `TCH_RECTSTAIR` 登记项（静态矩阵 23→24 条） |
| `TchSessionSupportMatrix` | `RectStairs` 计入产物 |
| `TchRenderItems` | 模型空间矩形楼梯折线渲染（只读，句柄 `tch:{handle}:{i}`） |

## 6. 残余与披露

- 内部栏杆路径/箭头符号（`TDbHandRail::ExplodeOrDraw2d`、`GetDefaultArrow`/`TDbSymbArrow`）未重建；标本 flags 0x60605 含 arrow bit10 与 connectRail bit17，当前仅渲染两跑楼梯与平台轮廓。后续如需完整 CAD 图形可再按 `TDbHandRail` + `local_418` 路径多段线补齐。
- flags 非 `0x60605`（ascent、arcPlatform、outRail、侧梁、双 EvaRadius 等）整体 fail-closed；alignment!=2、slab1!=slab2、section 落第二跑/无效等无标本 fail-closed 并在此披露。
- 3D/块内渲染沿用既有规则；XData 仅捕获 `T20V7d2` 数值覆盖，其他键按类型跳过。

## 7. Closure（2026-12-30 实测）

- **交付**：`TchRectStairDecoder`（legacy ver5 own4 + V10 加密流 ver10 own7；两跑 `TchLineStairDecoder.Build` 2DFlag 1/2/3 + 平台矩形轮廓）；overlay/侧车/会话矩阵/静态矩阵 23→24/View 渲染接线；Core 5 例 + Data 标本 3 例 + store/session/view 各 1 例。
- **标本实测**：arch-s1 9/9（kind 0/1/2 = 4/2/3，样本 5887 origin=(102323.85743550037, 65807.9402377219, 0)、25 段+平台 4 点面积 2650×1610）；arch-s3 8/8（legacy，kind0×8、startSide 5/3，样本 66D5 origin=(68199.9658402423, 93499.68651333742, 0)、25 段+平台面积 2700×1500）；合计 17/17。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5240 通过 / 0 失败 / 47 跳过**（11 项目全绿；相比 Batch 23 的 5228 新增 12 例：Core 4 + 矩阵 Theory 2、Data 标本 3 + store 1 + session 1、View 1；临时探针已删）。
