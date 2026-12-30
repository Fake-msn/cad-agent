# TCH_RECTSTAIR outRail(bit13) 补齐 · Batch 31 设计 spec

**日期**：2026-12-31　**状态**：已实现（closure 见 §4）　**前置**：Batch 30（`a7784e1`）

## 0. 范围

**目标**：flags bit13（`TDbRectStair::IsOutRail`）时重建 `ExplodeTo @0x1c416d30` 线 725–891 构造的两条外栏杆（首跑/次跑各一条 temp rail），并走既有 `EmitRail` 绘制管线。

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0 只读。

## 1. RE 事实（本次新增）

| 符号 | 地址 | 事实 |
| --- | --- | --- |
| `TDbHandRail::SetStyle` | `0x1c3e4c60` | 只写 `+0x158` 样式与 `+0x160` 样式句柄，**不改宽度/几何** |
| `TDbHandRail::ExplodeOrDraw2d` | `0x1c3e1f40` | 不看 style：`GetSidePoly2d`（侧别 `+0x15c`：1/2/其它 → 单线或 ±w/2 双线；宽度 `+0x200` 默认 60）+ temp stair 的 `2DFlag` 2/4 裁剪 |
| `TGGeDirectionCurve::Offset` | `0x1c48cdc0` | 直线段：两端点沿 `angle(p1→p2) − π/2` 平移 `dist` |
| `TDbLineStair::GetSideCurve2d` | `0x1c43a7d0` | `side=0` → `Origin → Origin+perp·len`；`side≠0` → `Origin+rot·w → 同起点+perp·len`（`perp = rot+π/2`，`len=GetStairLength`） |
| `ExplodeOrDraw2d` 的 `this[0x1a8]` | — | 该函数 `this = 基址+0x18`，故 `this[0x1a8]` = 基址 `+0x1c0` = **Kind**（`this[0x1a9]` = `startSide`） |
| `TDbStair::GetStairHeight` | `0x1c43a9f0` | `stepHeight × stepNum` |
| `TDbRectStair::GetStepNum2` / `GetSectType` | `0x1c41bc30` / `0x1c449680` | `steps2` / `steps1` |
| `TDbNetshelf::GetRadiusSphere` | `0x1c41bc10` | `stepHeight`（`+0x158`） |
| `TDbAutoStair::GetElevation` | `0x1c429b90` | `+0x188`（即 `oz`） |

## 2. 实现

### 2.1 路径公式（`ExplodeTo` 725–891 行）

记 `halfBeam = d1b0/2`、`offset = startSide==0 ? halfBeam : -halfBeam`、
`d22a = d220 - (bit17 ? halfBeam : 0)`（下称 `dVar13`）、`d14 = d218 - (bit17 ? halfBeam : 0)`（`dVar14`）、
`dVar2 = isAscent ? 0 : treadWidth/2`。

首跑（`param_8`）：`v22 = d22a`，`kind==2 && −d1b0 ≤ d1b8` 时按 `run1=size1+len1`、`run2=size2+len2` 修正（四分支，逐句转录）；侧曲线起点 `s = (startSide==0 ? o1 : o1+rot·width1)` 沿 `rot` 偏移 `offset` 得 `S1`，终点 `E1 = S1 + (rot+π/2)·len1`：

```
A1 = polar(S1, rot − π/2, v22)；若 v22 > dVar2+eps 追加 A2 = polar(A1, rot + π/2, v22 − dVar2)
若 d14 > dVar2+eps：B1 = polar(E1, rot + π/2, dVar2)，B2 = polar(B1, rot + π/2, d14 − dVar2)
否则：B1 = polar(E1, rot + π/2, d14)
```

次跑（`param_9`，`rot2 = rot+π`，`v22b = d22a` 无 kind2 修正）：

```
C1 = polar(S2, rot2 − π/2, d14)；若 d14 > dVar2+eps 追加 C2 = polar(C1, rot2 + π/2, d14 − dVar2)
若 v22b > dVar2+eps：D1 = polar(E2, rot2 + π/2, dVar2)，D2 = polar(D1, rot2 + π/2, v22b − dVar2)
否则：D1 = polar(E2, rot2 + π/2, v22b)
```

### 2.2 绘制与接线

- `EmitRail(path1, clip: kind==0 && sectPos==0, o1, rotation, width1, len1, c1Start, c1End, 30)`；
  `kind != 0 || sectPos > 0` 时 `EmitRail(path2, clip: kind==0 && sectPos==1, o2, rotation+π, width2, len2, c2Start, c2End, 30)`（对应 `ExplodeOrDraw2d` 365 行门控 `Kind != 0 || sectPos > 0`）。
- `TchRectStairGeom` 增 `OutRailPolylines` / `OutRailSegments`；`TchOverlayDecoder` 在 evaRadius 之后追加（开放折线）。
- `allowedFlags` 0x47060F → **0x47260F**（增 bit13）；`d1b8` 现在传入 `Build`（仅参与 kind2 分支门控）。

### 2.3 披露

- `dVar19` 的 `d1b8` 项（`ExplodeTo` 216–231 行 `dVar19 = d1b0/2 + (d1b8≥0 ? d1b8 : 0)`）未建模，沿用内栏杆现有 `d1b0/2` 口径（标本 d1b8=0）。
- 侧梁(bit20/21) 仍 fail-closed；外栏杆 3D 表示不重建。

## 3. 验收

- Core 新增 `Decode_OutRailFlag_EmitsOutRails`：bit13 置位 kind0 → 2 条开放折线（≥2 点）+ ≥1 条连接线；未置位为空；kind2 → 4 条折线 + 4 条连线。
- 原 `Decode_InvalidOrUnsupported_FailClosed` 保留侧梁 bit21(0x200000)，删去 outRail bit13 断言。
- 标本 flags `0x60605` 不含 bit13，17/17 无回归。

## 4. Closure（2026-12-31 实测）

- 交付：`TchRectStairDecoder.BuildOutRail`（路径 + EmitRail 绘制）+ overlay 接线 + Core 测试 1 例。
- Core `TchRectStairDecoderTests` 11 例全过；Data `TchRectStairSpecimenTests` 3 例全过。
- 全量门禁：`dotnet test CadAgent.sln -v minimal` **5277 通过 / 0 失败 / 47 跳过**（11 项目全绿；较 Batch 30 的 5276 新增 Core 1 例）。
