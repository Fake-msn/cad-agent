# TCH_RECTSTAIR 箭头符号路径补齐 · Batch 28 设计 spec

**日期**：2026-12-30　**状态**：已实现（closure 见 §4）　**前置**：Batch 27（`0f5fbb1`）

## 0. 范围

**目标**：补齐箭头符号（flags bit10 = `TDbRectStair::IsArrow`）的 **Poly2D 路径**；箭头头部与「上/下」文字**不重建并披露**（原因见 §2.3）。

逆向目标：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（SHA `0983e339…`），Ghidra 12.1.4 / REA 6.7.0 只读。

## 1. RE 事实（本次新增）

| 符号 | 地址 | 事实 |
| --- | --- | --- |
| `TDbRectStair::IsArrow` | `0x1c41d3c0` | `flags(+0x1c4) >> 10 & 1` |
| `TDbRectStair::IsOutRail` | `0x1c41d450` | `flags >> 13 & 1`（与既有 fail-closed 一致） |
| `TDbRectStair::IsArcPlatform` | `0x1c41d3b0` | `flags >> 3 & 1`（与既有实现一致） |
| `TDbRectStair::IsDoubleEvaRadius` | `0x1c41d400` | `flags >> 22 & 1`（与既有 fail-closed 一致） |
| `TDbRectStair::IsSingleEvaRadius` | `0x1c41d460` | `*(ushort*)(+0x1c6) & 1` = **flags bit16**（此前未识别，仍 fail-closed） |
| `TDbRectStair::GetDefaultArrow` | `0x1c419680` | 生成两个 `TDbSymbArrow`：kind=0 只出「上」、kind=2 只出「下」、kind=1 两者都出 |
| `TDbRectStair::GetStairWidth2` | `0x1c41bbb0` | `+0x168` 被 XData `T20V7d2` 覆盖（与既有实现一致） |
| `TDbRectCornerStair::GetElevation` | `0x1c179950` | 与 `TDbLineStair::GetStairWidth` **同址** = 子跑梯段宽（`+0x1c8`） |
| `TDbStruSymbInsitu::GetDistRate` | `0x1c40aad0` | 与 `TDbLineStair::GetRotation` **同址** = 子跑旋转角（`+0x1e8`） |
| `TDbLineStair::GetStairLength` | `0x1c43aa30` | `L2 × (steps，ascent 时不 −1)` |
| `TDbLineStair::GetLocation` | `0x1c439590` | `+0x1d0..0x1e0` 子跑原点 |
| `TDbSymbArrow::GetArrowType` | `0x1c07edf0` | `+0x238`；构造默认 0 |
| `TGGeSector::GetEndAngle` | `0x1c4beb30` | 与 `TEntityBase::GetPScale` **同址** = 出图比例（箭头尺寸乘子） |
| `g_nArrowLen` | `0x1ca88448` | 由 `LoadConfig @0x1c0384e0` 以出参写入（`LEA R8,[0x1ca88448]`）→ **运行期配置，不在 DWG/TCH 载荷内** |

## 2. 实现

### 2.1 节点公式（`GetDefaultArrow`，全部 `acutPolar(pt, angle, dist)`）

记 `rot1 = normalize(rotation)`、`rot2 = normalize(rotation + π)`（子跑旋转），
`mBase = (mWidth < 10 && !arc) ? 1200 : mWidth`，`d6 = arc ? mBase : mBase / 2`：

```
A = polar(polar(o1, rotation, width1/2), rot1 - π/2, treadWidth/2)
B = polar(polar(o2, rot2,     width2/2), rot2 + π/2, len2 + treadWidth/2)
C = polar(A, rotation + π/2, len1/2)
D = polar(C, rotation + π/2, treadWidth)

steps1 < steps2:
    n1128 = polar(B, rotation + π/2, len2 + treadWidth/2 + d6)
    n1110 = polar(n1128, startSide == 0 ? rotation + π : rotation, totalWidth - width2)
else:
    n1110 = polar(D, rotation + π/2, len1/2 - treadWidth/2 + d6)
    n1128 = polar(n1110, startSide != 0 ? rotation + π : rotation, totalWidth - width2)
```

- 「上」（kind ≠ 2）：`[A, C]`，2 点开放折线。
- 「下」（kind ≠ 0）：`[B, n1128, n1110, D]`；`n1128` 节点 bulge = `(arc && startSide ≠ 0) ? −π : 0`，非零时用 `TchPointScan.TessellateOutline(...,16)` 细分为开放折线。

### 2.2 接线

- `TchRectStairGeom` 增 `ArrowPolylines`（开放折线列表）。
- `TchOverlayDecoder` 的 `TCH_RECTSTAIR` 分支在栏杆之后、平台闭合轮廓之前追加箭头折线（开放）。
- 侧车 / session support matrix / View 渲染复用既有 `TchGeomRecord` 折线通道，无需新字段。

### 2.3 披露（不重建部分）

- **箭头头部**：`TDbSymbArrow::ExplodeOrDraw2d` 的 type 0 分支在路径末端追加一段渐宽线段，长度/宽度用 `PScale × (base+0x230)` 与 `PScale × g_nArrowWidth × (base+0x230) / g_nArrowLen`；`g_nArrowLen`/`g_nArrowWidth` 由 `LoadConfig` 运行期写入，**不在载荷内**，写死任何数值都是伪造，故不画。
- **「上/下」文字**：`TDbText`，依赖文字样式（`InitTextStyle(...,4)`）、世界视口与布局旋转；overlay 目前只有折线通道，故不画。
- outRail(bit13)、侧梁(bit20/21)、单 evaRadius(bit16)、双 evaRadius(bit22) 仍 fail-closed。

## 3. 验收

- Core 新增 `Decode_ArrowFlag_EmitsUpAndDownArrowPaths`：kind0 单条 2 点、kind1 两条（2 点 + 4 点）、kind2 单条 4 点、去 bit10 为空、arc+startSide=1 时「下」点数 > 4 且全部有限。
- Data 标本（s1 9 + s3 8 = 17，flags 均 `0x60605` 含 bit10）：按 kind 断言箭头条数与点数。
- 全量门禁见 §4。

## 4. Closure（2026-12-30 实测）

- 交付：箭头 Poly2D 路径（`TchRectStairDecoder.BuildArrows` + overlay 接线 + Core/Data 测试）。
- Core `TchRectStairDecoderTests` 8 例全过；Data `TchRectStairSpecimenTests` 3 例全过（17/17 标本箭头按 kind 全部命中）。
- 全量门禁：`dotnet test CadAgent.sln -v minimal` **5244 通过 / 0 失败 / 47 跳过**（11 项目全绿；较 Batch 27 的 5243 新增 Core 1 例）。
- 中间一次全量出现 2 例 ZWCAD live 用例失败（`FidelityE2ETests.LiveFidelity_Export_RoundTrip_AuditPackage_Anchor`、`ZwcadDrawingOpsTests.DrawingOps_LiveVendorSession_ReadBack`），该次其余 9 项目全绿；单独复跑该项目 16/16 通过，随后完整重跑全绿（`outputs/batch28-gate2.log`）。判定为真机 CAD 会话争用抖动，与本批解码改动无关。
- 变基到 `origin/main`（PR #73 squash `2be17d7`）后重跑：`feat/tch-rectstair` 分支全量 **5274 通过 / 0 失败 / 47 跳过**（11 项目全绿；含 main 补强波新增用例）。变基时 `TchSessionSupportMatrixTests.For_EmptyOverlay_SupportsNothing` 的已点亮计数由 23 更新为 24 并显式点名 `TCH_RECTSTAIR`（main 侧改成遍历静态矩阵计数形态，本批新增 1 个点亮类）。
