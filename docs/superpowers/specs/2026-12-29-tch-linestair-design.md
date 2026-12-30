# TCH 剩余类解码与点亮补齐 · Batch 22：TCH_LINESTAIR（父类 TDbStair::ExplodeOrDraw2d）设计 spec

**日期**：2026-12-29　**状态**：已实现（closure 见 §7）　**前置**：Batch 21（TCH_SLAB，提交 `760a251`；父 spec `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`）

## 0. 目标与范围

**目标**：完成几何类 `TCH_LINESTAIR`（`TDbLineStair`，继承 `TDbStair`）的「RE 规格 → 两容器解码 → `TDbLineStair::GetSideCurve2d` + `TDbStair::ExplodeOrDraw2d` 2D 几何重建 → overlay/矩阵点亮 → 渲染折线 → 单测 + 5 标本来样断言」闭环；本批重点攻克其父类 `TDbStair::ExplodeOrDraw2d`。

**范围内**：
- `TDbStair::dwgInFields` legacy own<=3 直读 + 加密流 own=4；`TDbLineStair::dwgInFields` legacy subOwn<=2 直读 + 加密流 subOwn=3。
- 几何：`TDbLineStair::GetSideCurve2d` 双侧边；`TDbStair::ExplodeOrDraw2d` 2DFlag=1 直出（侧边+踏步线）；2DFlag=3 经 `GetSectionPoly` @0x1c4399a0 + `TchExport2::PolyClip` @0x1c4d6bc0 的折断符号（侧边/踏步裁剪为多边形外段 + 7 条折断线）重建；global `TDbConfig` +0x4c bit5（SingleSectionControl）随 `TchGlobalConfig` 透传。
- 入 `TchOverlay.LineStairs`；侧车加性 `lineStairs`；静态矩阵 22→23；View 开放折线渲染；5 标本 53/53 全量断言。

**范围外 / 残余（fail-closed 或披露）**：
- GetSideBeam（`b170` 高半字节 bit1/bit2）侧梁偏移分支无标本，非零 fail-closed。
- ShowArrow（`u190` bit10）箭头块无标本，置位 fail-closed；未知 `u190` 位 fail-closed。
- XData `T20d1` 折断偏移、关联 `TDbHandRail` 轨迹裁剪、3D/双侧/斜段变体无标本，未重建（标本 XData 为空、无关联裁剪样本）。
- 2DFlag=2/4 分支无标本 fail-closed；2DFlag=3 且 `SingleSectionControl=true` 分支（param_3 折线路径）无标本 fail-closed；legacy own==4 / legacy subOwn==3 / stream subOwn<3 无标本 fail-closed。
- 单位按标本图纸 mm（DocGetCurMeterUnitDraw=0 → unit=1.0）；米制图纸未观测。

## 1. 分母（5 标本实测）

| 标本 | 容器 | TCH_LINESTAIR | 解出 | overlay.LineStairs | 2DFlag / 字段 |
|---|---|---|---|---|---|
| arch-s1 | AC1027 V8 加密流（ver=10 v18=0x11，stairOwn=4 own18=0x11，subOwn=3 sub18=0x11） | 8 | 8 | 8 | 2DFlag=1×5、3×3；全模型空间；steps 9/10、b170 ∈ {1,17,19}、flags190=5、StepWidth=260、StairWidth 1250/1300/1400、stepHeight 150/166.67 |
| arch-s2 | — | 0 | — | 0 | |
| arch-s3 | AC1018 V5 legacy（ver=5，stairOwn=3，subOwn=2） | 45 | 45 | 45 | 2DFlag=1×31、3×14；全模型空间；steps 6..13、b170 ∈ {1,17,19}、flags190=5、StepWidth=260、StairWidth 1250..1675.94、stepHeight 118.42..236.84 |
| elec-tdbe-01 | — | 0 | — | 0 | |
| elec-tdbe-02 | — | 0 | — | 0 | |
| 合计 | — | **53** | **53（100%）** | **53** | 全部 IsAscent=false、HasSlant=true |

**样本表**：

| 标本 | handle | 容器 | 起点 (X,Y,Z)（流式 (c,a,b)） | Rotation | steps / 2D | 线段数 |
|---|---|---|---|---|---|---|
| arch-s1 | 2D08 | 流 own4/3 | (65974.2825051881, 168631.15673008517, 1500.03) | 0 | 9 / 1 | 11（2 侧边+9 踏步；L2*(9-1)=2080） |
| arch-s1 | 2D63 | 流 own4/3 | (59786.5014367519, 170711.15673008244, 0) | π | 9 / 3 | 23（裁剪外段+7 折断线） |
| arch-s3 | 5213 | legacy own3/2 | (18799.9658398959, 997339.6865133371, 0) | π | 10 / 1 | 12（侧边+10 踏步；L2*9=2340） |
| arch-s3 | 5222 | legacy own3/2 | (18799.965839895893, 397339.3730266752, 0) | π | 10 / 3 | 23；BreakStart=0.3427090612784673、BreakEnd=0.6572909387215327 |

## 2. RE 规格

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（V10，SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0。

### 2.1 解析

- `TDbCurveEntity::dwgInFields` @0x1c4a2f40 → `TEntityBase::DwgInFields` 公共层（legacy ver5：d8=50、d10=0、tbf=1 且计数 0、fields 0；stream ver10/ver18=0x11、tbf=1 计数原值 5 → 0 指针、fields 0、XData 空）。
- `TDbStair::dwgInFields` @0x1c43e260：own u8 <=4；own<4 主流直读：
  `steps`（+0x150 BitShort）、`stepHeight`（+0x158 BitDouble）、`flags170`（+0x170 u8）、own>1：`breakStart`/`breakEnd`（+0x160/+0x168 BitDouble）；own>2：`flags190`（+0x190 BitLong）、`d198`/`d1a0`/`d1a8`（+0x198/+0x1a0/+0x1a8 BitDouble）、2 硬指针（句柄流忽略）。
  own==4：own18 u8（0x11/0x12）+ `TDReadItem` 便携加密字符串依次读上述 9 标量（顺序 steps/stepHeight/flags170/breakStart/breakEnd/flags190/d198/d1a0/d1a8），2 硬指针忽略。
- `TDbLineStair::dwgInFields` @0x1c43e0e0：subOwn u8 <=3；
  subOwn<3：`StepWidth`（+0x1c0 BitDouble）、`StairWidth`（+0x1c8 BitDouble）、`Origin`（+0x1d0 Point3d 3×BitDouble）、`Rotation`（+0x1e8 BitDouble）；subOwn>1：`d1f0`（+0x1f0 BitDouble）。
  subOwn==3：sub18 u8（0x11/0x12）+ `TDReadItem` 加密串读 StepWidth/StairWidth；`Origin` 由 filer vfunc 0x1a8 读主流 3×BitDouble，流序 (a,b,c) → 世界 (X=c, Y=a, Z=b)（与 TCH_SPACE/TCH_CURTAIN_WALL 同）；Rotation、d1f0 加密串。
- 加密串钥匙：`TchEncDim2Decoder.Keys(ver18/own18/sub18, layout)`，`TchSymbWithTextCodec.DecNext` 解码。

### 2.2 几何（`TDbLineStair::GetSideCurve2d` @0x1c43a7d0 + `TDbStair::ExplodeOrDraw2d` @0x1c434e20）

- 侧边：`length = StepWidth × (IsAscent ? steps : steps-1)`（`GetStairLength` @0x1c43aa30 + `GetL2` @0x1c42a5d0 = +0x1c0）；`side0 = Origin → Origin + perp(Rotation+90°)×length`；`side1 = Origin + dir(Rotation)×StairWidth → +perp×length`。
- 2DFlag = `flags170 & 0xF`（1 直出 / 3 折断符号）；Get3DFlag = `flags170 >> 4`，GetSideBeam(i)=Get3DFlag & (i?4:2)（标本高半字节 0/1 均无侧梁）。
- `flags190`：bit1 `IsAscent`、bit2 `HasSlant`、bit10 `ShowArrow`（`ShowArrow` @0x1c08d8a0 `>>10&1`）、bit11/bit12 分别隐藏 side0/side1（`Explode` `this+0x178` 即 object+0x190 的 0x800/0x1000 位）。标本均为 5（非上升、有斜段、无箭头、双侧可见）。
- 踏步线：`uVar32 = IsAscent ? steps : steps-1`；每 k=0..uVar32，于侧边偏移 `k×StepWidth` 处连接 side0/side1（`TGGeDirectionCurve::Polar`）；非上升恒输出 `steps` 条；上升且 HasSlant=1 输出 `steps+1` 条（否则仅 k=0 与 k=steps）。
- 2DFlag=1：输出 [side0, side1] + 踏步线（全部开放 2 点折线）。
- 2DFlag=3：`GetSectionPoly` @0x1c4399a0（直边特化）：
  1. `A = side0 ⊕ length×breakStart`，`B = side1 ⊕ length×breakEnd`；`M = mid(A,B)`；`angleAB = atan2(B-A)`；
  2. `unit = 1.0`（mm 图纸；`DocGetCurMeterUnitDraw()==0`），`offsetDist = 50×unit`；
  3. 将 AB 平行线分别偏移 `±offsetDist`（法向 `angleAB-90°`；`TGGeLine::Offset` @0x1c4c29c0），与 side0/side1 求交得 `I1..I4`；
  4. `Pplus = M ⊕ polar(angleAB + 115° (2.007128639793479), 135×unit)`；`Pminus = M ⊕ polar(angleAB - 75° (1.3089969389957472), 135×unit)`；
  5. 过 Pplus/Pminus 作方向 `angleAB + 75°` 的两条平行线（长度截线），与 AB 两偏移线求交得 `I5..I8`；
  6. `param2 = [I1,I5,Pplus,I6,I2]`；`param1 = [I4,I8,Pminus,I7,I3]`；闭合裁剪多边形 = `reverse(param1) + reverse(param2)`（10 点）。
  7. `TchExport2::PolyClip` @0x1c4d6bc0：逐曲线按多边形边界切分，中点判 `FUN_1c095b80`（3=内 / 0=外 / 5=边界），仅输出**外部段**（param_4）；
  8. 再输出 7 条折断线：`param1[1]→param1[0]`、`param2[4]→param2[3]`、`param2[3]→param1[2]`、`param1[2]→param2[2]`、`param2[2]→param1[3]`、`param1[3]→param1[4]`、`param2[1]→param2[0]`。
  9. 全局 `TDbConfig` +0x4c bit5（`SingleSectionControl`）标本为 0；为 1 时走 param_3 折线分支，无标本 fail-closed。
- 箭头：`flags190 & 0x400`（ShowArrow）标本 0，未重建 fail-closed。

### 2.3 fail-closed 校验

版本/own/subOwn 非法、stairOwn==4 于 legacy 或 subOwn==3 于 legacy、stream subOwn!=3、字段缺失/非有限、steps 不在 2..65535、StepWidth/StairWidth <=0、flags170 的 2DFlag 非 1/3 或 GetSideBeam 位非零、flags190 未知位/箭头位、origin/rotation 非有限、2DFlag=3 且 `SingleSectionControl=true`、截断输入 → 返回 null。

## 3. 实现设计

- **Core**：新增 `src/CadAgent.Core/Cad/Tarch/TchLineStairDecoder.cs`：`TchLineStairGeom(Version, StairOwn, LineOwn, StepNum, StepHeight, Flags170, BreakStart, BreakEnd, Flags190, D198, D1A0, D1A8, StepWidth, StairWidth, OriginX/Y/Z, Rotation, D1F0, TwoDFlag, IsAscent, HasSlant, Segments)`；legacy + stream 解析；`Build` 按 §2.2 生成线段集合（全部 2 点开放折线）。
- **Core 配置**：`TchGlobalConfig` 增 `uint ConfigFlags = 0` 与 `SingleSectionControl`（+0x4c bit5）；`TchConfigDecoder` 捕获该 BitLong；`TchLineStairDecoder.Decode(main, text, config)`。
- **Core 支持矩阵**：`TchSupportMatrix` 增 `TCH_LINESTAIR`（Decoder=`TchLineStairDecoder`，Evidence=2 有样标本 53/53），22→23。
- **Data**：`TchOverlay.LineStairs`（init 默认空；`IsEmpty` 覆盖）；`TchOverlayDecoder` 增 `TCH_LINESTAIR` 分支（每段转 `TchGeomPolyline(seg, false)`）；`TchOverlayStore` 加性 `lineStairs`（复用 WallDto，旧侧车缺省/null 兼容，坏元素 fail-closed）；`TchSessionSupportMatrix.For` 计入 `LineStairs`。
- **View**：`TchRenderItems.Build` 追加注入 `overlay.LineStairs`（模型空间开放折线，块内/纸面跳过，<2 点跳过，句柄 `tch:{handle}:{i}`）。
- **侧车重建**：`DrawingSession` missingSupported 泛化覆盖缺 `lineStairs` 旧侧车。

## 4. 验收与测试

- **Core** `TchLineStairDecoderTests`（5 例）：legacy 2DFlag1 侧边/踏步坐标（12 段）；2DFlag3 折断裁剪+7 线；ascent 踏步区间数；stream own4/subOwn3 与 legacy 几何一致；非法/不支持 fail-closed（2DFlag2、侧梁、箭头、未知位、steps1、StepWidth0、NaN origin、legacy own4/subOwn3、截断、SingleSectionControl）。
- **Core 矩阵** `TchSupportMatrixTests`：`TCH_LINESTAIR` 大小写/空白 → true；23 条登记含 `TchLineStairDecoder`/`53/53`。
- **Data** `TchLineStairSpecimenTests`（3 例）：arch-s1 8/8（流式字段+2D 分布 5/3+样本 2D08/2D63）；arch-s3 45/45（legacy 31/14+样本 5213/5222）；arch-s2/elec-01/02 零分母。`TchSyntheticPayloads.LineStairV5` + `TchOverlayDecoderTests.Decode_LineStairV5_ReturnsSegmentsInLineStairsOnly`；`TchOverlayStoreTests`（lineStairs 往返、旧侧车缺字段）；`TchSessionSupportMatrixTests.For_LineStairOverlay_LightsOnlyLineStair`；`TchOverlaySourceRebuildTests.WorkingBranch_PreviousSidecarWithoutLineStairs_RebuildsOverlayFromSource`（arch-s1 8 条）。
- **View**：`TchRenderItemsTests.Build_LineStairInjectedAsLockedOpenPolylines_BlockScopedAndShortSkipped`。
- 全量门禁见 §7 closure。

## 5. 契约与兼容

| 面 | 变化 |
|---|---|
| `TchLineStairDecoder` / `TchLineStairGeom` | 新增 Core 解码器与模型（legacy/stream 字段 + GetSideCurve2d/ExplodeOrDraw2d 2DFlag 1/3 线段重建） |
| `TchGlobalConfig` / `TchConfigDecoder` | 新增 `ConfigFlags`（+0x4c，默认 0）与 `SingleSectionControl`；构造兼容 |
| `TchOverlay` | 新增 `LineStairs`（init 默认空；`IsEmpty` 覆盖） |
| `TchOverlayDecoder` | `TCH_LINESTAIR` 进 `LineStairs`（不进其他几何/文本列表） |
| `TchOverlayStore` | 侧车加性 `lineStairs`；旧侧车缺省/null 为空；坏元素 fail-closed |
| `TchSupportMatrix` | 新增 `TCH_LINESTAIR` 登记项（静态矩阵 22→23 条） |
| `TchSessionSupportMatrix` | `LineStairs` 计入产物 |
| `TchRenderItems` | 模型空间楼梯各段渲染为只读开放折线 `tch:{handle}:{i}`；块内/纸面不渲染 |

## 6. 残余与披露

- `GetSideBeam` 侧梁、`ShowArrow` 箭头、2DFlag 2/4、`SingleSectionControl=true` 分支、XData `T20d1` 折断偏移、关联 `TDbHandRail` 裁剪、单位非 mm 图纸均无标本/未重建，按 fail-closed 或披露处理。
- `TDbStair::ExplodeOrDraw2d` 中手rail 分支依赖 `GetRailsByCP` 数据库查询，本离线解码器未解析引用；标本按无关联裁剪处理。
- 后续几何类继续按批次推进（`TCH_RECTSTAIR`、`TCH_HANDRAIL`、`TCH_EQUIPMENT` 等）。

## 7. Closure（2026-12-29 实测）

- **Batch 22 交付**：`TchLineStairDecoder`（legacy/stream 解析 + 侧边/踏步/折断符号+PolyClip 裁剪重建）；`TchGlobalConfig.ConfigFlags`（TDbConfig +0x4c bit5）；`TchOverlay.LineStairs`/侧车/矩阵/View 接线；静态矩阵 23 条。
- **标本实测**：arch-s1 8/8（5×2DFlag1 + 3×2DFlag3）、arch-s3 45/45（31×2DFlag1 + 14×2DFlag3），共 53/53；样本 2D08/5213/5222 字段与坐标核对通过。
- **门禁**：`dotnet test CadAgent.sln -v minimal` **5223 通过 / 0 失败 / 47 跳过**（11 项目全绿；相比 Batch 21 的 5207 新增 16 例：Core 解码 5 + 矩阵 Theory 行 2、Data 标本 3 + overlay 1 + store 2 + session 1 + rebuild 1、View 1；临时探针已删）。
- **残余**：同 §6。
