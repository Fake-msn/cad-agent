# TCH_RECTSTAIR 缺口补齐 · Batch 25 设计 spec

**日期**：2026-12-30　**状态**：已实现（closure 见 §6）　**前置**：Batch 24（TCH_RECTSTAIR，提交 `43744de`）

## 0. 目标与范围

**目标**：补齐 Batch 24 对 `TCH_RECTSTAIR` 披露的主几何缺口：内部栏杆绑定路径与偏移/裁剪、ascent 非零、alignment 0..3、slab1!=slab2 平台节点、section 落第二跑分支，并放宽 flags 允许位；保留无标本复杂分支 fail-closed 并明确披露。

**范围内**：
- **内部栏杆**（connectRail=1，flags bit17）：按 `ExplodeTo` 的 local_418 路径构造（kind 0/1/2、slab 差异分支、ascent 高度/偏移分支）→ `TDbHandRail::GetSidePoly2d`（默认 width=60 → ±30 双偏移折线，Miter 交点与 `TGGePoly2D::Offset` 直线特化等价）→ `ExplodeOrDraw2d` 端部连线；kind=0 且 sectPos 0/1 时按 `TDbStair::ClipPolyPath` 用剖切线 A-B 分段保留首段并输出单条连接线。
- **ascent**（flags bit1）：长度 `n=ascent?steps:steps-1`、两跑原点/旋转、子跑 flags190 bit1、`GetSectStairPos`/`GetSectStepNum`/`CalSectPos` 的 ascent 分支。
- **alignment**：不再限定 2；按 `GetSlabSize1/2` 公式（alignment 0/1/2/3 + factor 0.5/1.0）计算平台尺寸。
- **slab1!=slab2**：平台轮廓增加 2 个节点（`ExplodeTo` lines 907-944 分支：startSide/大小关系决定 MidShift 沿 rot 偏移 width1 或 totalWidth-width2，再沿 ±90° 偏移 |slab1-slab2|）。
- **section 落第二跑（sectPos=1）**：`GetSectStairPos` 返回 1 时对 child2 设置 2DFlag=2/3 与 breakStart/End；`CalSectPos` 第二跑分支用 child2 长度/elevation 并先减去 child1 长度。
- **flags 放宽**：允许 bit0/1/2/9/10/17/18（bit17 connectRail 必需）；仍拒绝 bit3 arcPlatform、bit13 outRail、bit20/21 sideBeam、bit22 doubleEvaRadius 与未知位。

**范围外 / 残余（fail-closed 或披露）**：
- 箭头符号（`GetDefaultArrow`/`TDbSymbArrow::ExplodeOrDraw2d`，flags bit10）：未重建（arrow polyline/三角实心箭头/“上/下”文本）；flags 校验仍只接受 bit10 在允许位内但不输出箭头几何。
- arcPlatform（bit3）、outRail（bit13）、侧梁（bit20/21）、双 evaRadius（bit22）、connectRail=0 分体栏杆、legacy ver≠5/rectOwn≠4/polyOwn≠2、stream rectOwn≠7/polyOwn>3：fail-closed。
- 栏杆偏移按直线段 Miter 实现（绑定路径无圆弧）；非 mm 单位、3D 未重建。

## 1. 实现设计

- `src/CadAgent.Core/Cad/Tarch/TchRectStairDecoder.cs`
  - `TchRectStairGeom` 增 `MStairWidth`、`HandrailPolylines`、`HandrailSegments`。
  - Build：通用 `n1/n2`、slabSize 公式、两跑 origin/rotation、GetSectStairPos→CalSectPos（0/1 分支）、child 2DFlag/break、slab 轮廓 4/6 点、`BuildHandrail`。
  - `BuildHandrail`：local_418 路径分支（kind0/1/2、slab 差异）、`OffsetPolyline`（miter）、`ClipPolylineAtLine`（剖切线段 A-B）。
  - `TchOverlayDecoder` RectStairs record 追加栏杆折线与连线（开放折线）。
- 无 Data/View 契约新增字段（`RectStairs` 内 polylines 数量增加）。

## 2. 验收与测试

- **Core** `TchRectStairDecoderTests` 新增 `Decode_Ascent_Alignment_UnequalSlab_AndHandrailGaps`：ascent flags、alignment=1/0、mWidth=1200、steps 10/8 → slabSize1=1200/slabSize2=1460/slab 6 节点、栏杆 2 折线；既有 legacy/stream/kind1/kind2/fail-closed 全过；fail-closed 改用 arcPlatform bit3 与 connectRail=0。
- **Data** `TchRectStairSpecimenTests`：s1 9/9、s3 8/8 全量断言新增 `HandrailPolylines.Count==2`、point 有限、`HandrailSegments.Count>=1`。
- **门禁**：见 §6 closure。

## 3. Closure（2026-12-30 实测）

- 标本：s1 9/9 + s3 8/8 = 17/17 解出并带内部栏杆几何（kind0 剖切后 2 点/段、kind1/2 4~5 点/段，全部坐标有限）；无回归。
- 门禁：`dotnet test CadAgent.sln -v minimal` **5241 通过 / 0 失败 / 47 跳过**（11 项目全绿；较 Batch 24 新增 Core 1 例）。
