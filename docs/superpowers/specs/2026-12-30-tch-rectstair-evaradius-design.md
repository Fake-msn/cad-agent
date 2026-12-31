# TCH_RECTSTAIR evaRadius 补齐 · Batch 29 设计 spec

**日期**：2026-12-30　**状态**：已实现（closure 见 §4）　**前置**：Batch 28（`ecaeedc`）

## 0. 范围

**目标**：补齐 evaRadius 辅助标注（单 = flags bit16、双 = flags bit22，两者可同时）：`TDbRectStair::GetEvaRadius @0x1c41aa00` 输出两条 90° 弧折线 + 一条连接线，全部进入 `TchOverlay.RectStairs`。

- 取代 Batch 28 的「单 evaRadius(bit16)、双 evaRadius(bit22) 仍 fail-closed」披露。
- outRail(bit13)、侧梁(bit20/21) 仍 fail-closed。

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0 只读。

## 1. RE 事实（本次新增）

| 符号 | 地址 | 事实 |
| --- | --- | --- |
| `TDbRectStair::IsSingleEvaRadius` | `0x1c41d460` | `*(ushort*)(+0x1c6) & 1` = **flags bit16** |
| `TDbRectStair::IsDoubleEvaRadius` | `0x1c41d400` | `flags >> 22 & 1` = **flags bit22** |
| `TDbRectStair::GetEvaRadius` | `0x1c41aa00` | 两折线（首节点 bulge=`tan(π/8)≈0.41421356`，即 90° 弧）+ 一连接线 |
| `TDbScissorsStair::GetMidLeft2d` | `0x1c3bb840` | 返回 `+0x178/+0x180` = 楼梯原点（z=0） |
| `TDbRectStair::GetUpRight2d` | `0x1c41c3a0` | `acutPolar(GetMidLeft2d, rotation, totalWidth(+0x1a0))` |
| `TDbRectStair::GetSlabSize1` | `0x1c41b950` | 与既有 `size1` 同式（alignment 3→`+0x248`；0→mWidth） |
| `TDbRectStair::GetSlabSize2` | `0x1c41ba60` | 与既有 `size2` 同式（alignment 3→`+0x240`） |
| `TDbRectStair::GetStairWidth2` | `0x1c41bbb0` | `+0x168` 被 XData `T20V7d2` 覆盖（既有） |

## 2. 实现

### 2.1 公式（`GetEvaRadius` 逐句转录）

记 `origin=(ox,oy)`、`rot=rotation`、`w1=stairWidth1(d168 原值)`、`w2=GetStairWidth2`：

```
midLeft  = polar(origin,  rot,  w1)
upRight  = polar(polar(origin, rot, totalWidth), rot, -w2)

run = single ? max(size1 + (steps1-1)*treadWidth, size2 + (steps2-1)*treadWidth)
             : mStairWidth
midLeft  = polar(midLeft,  rot - π/2, run)
upRight  = polar(upRight,  rot - π/2, run)

bulge = tan(π/8)
p140 = polar(midLeft,  rot, -w1)
p170 = polar(midLeft,  single ? rot - π/2 : rot + π/2, w1)
p158 = polar(upRight,  rot,  w1)
p188 = polar(upRight,  single ? rot - π/2 : rot + π/2, w1)

poly1 = [(p140, bulge), (p170, 0)]      // 细分为开放折线
poly2 = [(p158, bulge), (p188, 0)]
line  = [p170, p188]
```

### 2.2 接线

- `TchRectStairDecoder.Build`：`allowedFlags` 0x6060F → **0x47060F**（增 bit16/bit22）；按 bit16 / bit22 分别调用 `BuildEvaRadius`，两者都置位时两组都输出。
- 新增 record 字段 `EvaRadiusPolylines`（细分后的两条弧折线，开放）与 `EvaRadiusSegments`（连接线，2 点）。
- `TchOverlayDecoder` 在箭头之后、平台闭合轮廓之前追加 evaRadius 折线/线段（开放）；侧车、session matrix、View 沿用既有折线通道。

### 2.3 披露（不重建部分）

- 线型 `DASH`、图层 `LAY_STAIR`、颜色 `GetEvaRadiusColor` 不进入折线几何（overlay 折线不带线型/颜色语义）。
- outRail(bit13)、侧梁(bit20/21) 仍 fail-closed。

## 3. 验收

- Core 新增 `Decode_EvaRadius_SingleAndDouble_EmitsTwoArcsAndLine`：单/双各 2 折线 + 1 线段、弧折线点数 > 2、单与双起点不同（run 语义差异）、两者同时置位 4 折线 + 2 线段、未置位为空。
- 原 `Decode_InvalidOrUnsupported_FailClosed` 改用侧梁 bit21(0x200000) 与 outRail bit13(0x2000) 作 fail-closed 代表。
- 全量门禁见 §4。

## 4. Closure（2026-12-30 实测）

- 交付：evaRadius 折线/线段（`TchRectStairDecoder.BuildEvaRadius` + overlay 接线 + Core 测试）。
- Core `TchRectStairDecoderTests` 9 例全过；Data `TchRectStairSpecimenTests` 3 例全过（17/17 标本 flags 0x60605 不含 bit16/22，无回归）。
- 全量门禁：`dotnet test CadAgent.sln -v minimal` **5275 通过 / 0 失败 / 47 跳过**（11 项目全绿；较 Batch 28 的 5274 新增 Core 1 例）。
