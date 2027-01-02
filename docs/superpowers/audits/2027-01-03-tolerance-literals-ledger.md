# 容差字面量逐条台账（1e-*，2026–2027 只读审计）

> 配套 spec：`docs/superpowers/specs/2027-01-03-tolerance-literal-audit.md`（判定口径 / 结论 / 级联地图 / 安全改动协议）。
> 基线与范围：main 代码树（审计时 `9f71a8e`）；扫描模式 `1e-\d+`；覆盖 **64 个文件、263 行（代码 211 + 纯注释 52）、315 处 `1e-*` 字面量**。
> 判定码含义见 spec §2；每行一个判定码（同文件多值合并展示）。

## 统计（按代码行 211 计；纯注释 52 行另行计数）

| 判定码 | 代码行数 |
|---|---|
| GUARD | 95 |
| OTHER | 42 |
| INT | 20 |
| REV | 15 |
| NEED-COMMENT | 8 |
| DOC | 6 |
| KEEP-AUDITED | 4 |
| UNIT | 3 |
| MEAS | 2 |
| GUARD-VERIFIED | 2 |
| W1 | 3 |
| W1-AUDITED | 2 |
| W2 | 3 |
| W3 | 1 |
| W4 | 3 |
| W5 | 2 |
| **合计** | **211** |

> 备注：侧边会话摘要曾写 OTHER 50（其分项合计 219≠211）；本台账用判定脚本对 `ledger2` 重算得 OTHER 42（合计 211），以本表为准。

## `src/CadAgent.Cli/CommandRouter.NativeLive.cs`（2 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 113 | KEEP-AUDITED | 1e-6 | 代码 | `private const double BboxTolerance = 1e-6;` |
| 791 | OTHER | 1e-6 | 注释 | `/// (Dx,Dy)（容差 1e-6）；after bbox 不可得且参数面 before 记录存在→params 不变退化，` |

## `src/CadAgent.Core/Cad/Affine.cs`（2 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 28 | OTHER | 1e-12 | 注释 | `/// 调用方必须检查返回值再用 <paramref name="inverse"/>。阈值 1e-12 为<b>绝对值</b>：常规块缩放比范围内足够，` |
| 34 | KEEP-AUDITED | 1e-12 | 代码 | `if (Math.Abs(det) < 1e-12) { inverse = default; return false; }` |

## `src/CadAgent.Core/Cad/DimAudit/DimAudit.cs`（19 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 148 | GUARD | 1e-9 | 代码 | `return dt <= span + 1e-9 \|\| (Tau - dt) <= 1e-9;` |
| 176 | GUARD | 1e-12 | 代码 | `if (!double.IsFinite(span) \|\| span <= 1e-12) return null;` |
| 219 | GUARD | 1e-12 | 代码 | `if (!double.IsFinite(grad) \|\| !double.IsFinite(hess) \|\| hess <= scaleSq * 1e-12) break;` |
| 221 | GUARD | 1e-12 | 代码 | `if (Math.Abs(step) <= 1e-12) break;` |
| 435 | OTHER | 1e-12 | 代码 | `\|\| d < prev.EuclidDist - 1e-12` |
| 436 | GUARD | 1e-12 | 代码 | `\|\| (Math.Abs(d - prev.EuclidDist) <= 1e-12 && entIdx < prev.EntIdx);` |
| 589 | OTHER | 1e-9 | 代码 | `better = absDu < prev.AbsDu - 1e-9` |
| 590 | GUARD | 1e-9 | 代码 | `\|\| (Math.Abs(absDu - prev.AbsDu) <= 1e-9` |
| 591 | OTHER | 1e-9 | 代码 | `&& (Math.Abs(tn) < Math.Abs(prev.ExtOffset) - 1e-9` |
| 592 | GUARD | 1e-9 | 代码 | `\|\| (Math.Abs(Math.Abs(tn) - Math.Abs(prev.ExtOffset)) <= 1e-9` |
| 823 | OTHER | 1e-9 | 代码 | `double geomEps = Math.Max(scaleCtx.GeomEps(), 1e-9);` |
| 877 | GUARD | 1e-9 | 代码 | `if (!double.IsFinite(uLen) \|\| uLen <= 1e-9)` |
| 1148 | W4 | 1e-6 | 代码 | `if (vals.All(v => Math.Abs(v / 10.0 - GeometryCore.RoundHalfAway(v / 10.0)) < 1e-6))` |
| 1152 | W4 | 1e-6 | 代码 | `if (vals.All(v => Math.Abs(v / 5.0 - GeometryCore.RoundHalfAway(v / 5.0)) < 1e-6))` |
| 1156 | W4 | 1e-6 | 代码 | `if (vals.All(v => Math.Abs(v - GeometryCore.RoundHalfAway(v)) < 1e-6))` |
| 1176 | OTHER | 1e-9 | 代码 | `double geomEps = Math.Max(scaleCtx.GeomEps(), 1e-9);` |
| 1190 | NEED-COMMENT | 1e-3 | 代码 | `scaleCtx.MmOrRelDiag(new PhysicalMm(15.0), 1e-3).Value,` |
| 1197 | GUARD | 1e-9 | 代码 | `if (!double.IsFinite(len) \|\| len <= 1e-9 \|\| !double.IsFinite(rec.MeasuredCad))` |
| 1203 | GUARD | 1e-6 | 代码 | `if (ux < -1e-6 \|\| (Math.Abs(ux) <= 1e-6 && uy < 0.0))` |

## `src/CadAgent.Core/Cad/DimAudit/DimTextParse.cs`（4 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 32 | GUARD | 1e-12 | 代码 | `r = Math.Abs(r) < 1e-12 ? 0.0 : r;` |
| 33 | INT | 1e-9 | 代码 | `if (Math.Abs(r - GeometryCore.RoundHalfAway(r)) < 1e-9 && Math.Abs(r) < 1e15)` |
| 179 | NEED-COMMENT | 1e-6 | 代码 | `if (total > 0.0 && Math.Abs(expected - total) <= total * 0.02 + 1e-6)` |
| 327 | GUARD | 1e-12 | 代码 | `if (double.IsFinite(num) && double.IsFinite(den) && num >= 0.0 && den > 1e-12)` |

## `src/CadAgent.Core/Cad/ScaleContext.cs`（33 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 5 | REV | 1e-6, 1e-9 | 注释 | `// 移植目的：替换 CollectGeometry 等处写死的 1e-6/1e-9 绝对容差（零长段 1e-9 < 量化噪声的` |
| 7 | REV | 1e-4 | 注释 | `// 微米图到 GIS 坐标（1e-4..1e8）线性同变。` |
| 69 | OTHER | 1e-3 | 代码 | `medianTextH = insunitsToMm is { } s && s != 0 ? 3.5 / s : 1e-3;` |
| 85 | OTHER | 1e-3 | 注释 | `/// <summary>正齐次特征尺度（max(中位文字高, 图幅对角线×1e-3, 单位当量×1e-3)）。</summary>` |
| 89 | OTHER | 1e-3 | 代码 | `return Math.Max(Math.Max(Math.Max(MedianTextH, SheetDiag * 1e-3), byUnit * 1e-3), Floor);` |
| 94 | OTHER | 1e-6, 1e-8 | 代码 | `=> Math.Max(Math.Max(Math.Max(MedianTextH * 1e-6, SheetDiag * 1e-8),` |
| 99 | OTHER | 1e-4, 1e-7 | 代码 | `=> Math.Max(Math.Max(MedianTextH * 1e-4, SheetDiag * 1e-7), GeomEps());` |
| 103 | GUARD | 1e-3, 1e-6 | 代码 | `=> Math.Max(Math.Max(MedianTextH * 1e-3, SheetDiag * 1e-6), CoincidentTol());` |
| 115 | GUARD | 1e-12 | 代码 | `=> InsunitsToMm is { } f && double.IsFinite(f) && f > 1e-12 ? new CadUnits(mm.Value / f) : null;` |
| 119 | GUARD | 1e-12 | 代码 | `=> InsunitsToMm is { } f && double.IsFinite(f) && f > 1e-12 ? new PhysicalMm(cad.Value * f) : null;` |
| 123 | OTHER | 1e-12 | 代码 | `=> MmToCad(mm) ?? new CadUnits(Math.Max(SheetDiag * diagFrac, 1e-12));` |
| 139 | OTHER | 1e-12, 1e-6 | 代码 | `=> new(Math.Max(Math.Max(SheetDiag * 1e-6, unchangedTol * 0.25), 1e-12));` |
| 143 | OTHER | 1e-12 | 代码 | `=> new(Math.Max(MedianTextH * 0.25, 1e-12));` |
| 147 | OTHER | 1e-12 | 代码 | `=> new(Math.Max(MedianTextH * 0.6, 1e-12));` |
| 151 | GUARD | 1e-12 | 代码 | `=> new(Math.Max(Math.Max(cellMinDim * 0.04, MedianTextH * 0.1), 1e-12));` |
| 155 | OTHER | 1e-12, 1e-5 | 代码 | `=> new(Math.Max(Math.Max(MedianTextH * 0.05, SheetDiag * 1e-5), 1e-12));` |
| 159 | OTHER | 1e-12 | 代码 | `=> new(Math.Max(Math.Max(SheetDiag * 0.08, MedianTextH * 10.0), 1e-12));` |
| 162 | OTHER | 1e-9 | 代码 | `=> Math.Max(Math.Max(MedianTextH * 8.0, SheetDiag * 0.03), 1e-9);` |
| 165 | OTHER | 1e-9 | 代码 | `=> Math.Max(Math.Max(MedianTextH * 25.0, SheetDiag * 0.08), 1e-9);` |
| 168 | OTHER | 1e-9 | 代码 | `=> Math.Max(Math.Max(SheetDiag * 0.002, MedianTextH * 0.5), 1e-9);` |
| 172 | OTHER | 1e-9 | 代码 | `double hi = Math.Max(MedianTextH * 0.25, 1e-9);` |
| 173 | OTHER | 1e-9 | 代码 | `return Math.Clamp(SheetDiag * 2e-4, 1e-9, hi);` |
| 177 | OTHER | 1e-16, 1e-4 | 代码 | `=> Math.Max(Math.Pow(SheetDiag * 1e-4, 2), 1e-16);` |
| 180 | OTHER | 1e-9 | 代码 | `=> Math.Max(Math.Max(MedianTextH * 20.0, SheetDiag * 0.06), 1e-9);` |
| 207 | GUARD | 1e-5, 1e-6 | 注释 | `/// point_in_polygon 的尺度相对边界容差：span × 1e-5 且封顶 1e-6` |
| 212 | W5 | 1e-6 | 代码 | `const double displayBoundaryCap = 1e-6;` |
| 215 | W5 | 1e-5 | 代码 | `return Math.Max(Math.Min(s * 1e-5, displayBoundaryCap), MinPositiveNormal);` |
| 218 | GUARD | 1e-9 | 注释 | `/// <summary>环闭合/重复闭合顶点容差（span × 1e-9）。</summary>` |
| 220 | OTHER | 1e-9 | 代码 | `=> RelativeSpanEps(PointsSpan(pts), 1e-9);` |
| 222 | OTHER | 1e-9 | 注释 | `/// <summary>坐标相等容差（max(\|a\|,\|b\|) × 1e-9）。</summary>` |
| 227 | OTHER | 1e-9 | 代码 | `return Math.Max(mag * 1e-9, mag * double.Epsilon * 16.0);` |
| 247 | OTHER | 1e-12 | 代码 | `? Math.Max(boxArea * 1e-12, MinPositiveNormal)` |
| 257 | OTHER | 1e-12 | 代码 | `? Math.Max(mag * 1e-12, MinPositiveNormal)` |

## `src/CadAgent.Core/Cad/Scene/GeometryCore.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 7 | REV | 1e-18 | 代码 | `public const double MatchMinLenSq = 1e-18;` |

## `src/CadAgent.Core/Cad/Tarch/TarchAssembler.cs`（15 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 653 | GUARD | 1e-6 | 代码 | `if (uniq.Any(q => Math.Abs(q.X - p.X) < 1e-6 && Math.Abs(q.Y - p.Y) < 1e-6))` |
| 669 | GUARD | 1e-9 | 代码 | `if (extent > 1e-9)` |
| 677 | GUARD | 1e-12 | 代码 | `if (len2 < 1e-12)` |
| 711 | GUARD | 1e-6 | 代码 | `&& (Math.Abs(verts[i].X - o.v.X) < 1e-6 \|\| Math.Abs(verts[i].Y - o.v.Y) < 1e-6));` |
| 729 | GUARD | 1e-6 | 代码 | `bool axis = Math.Abs(verts[0].X - verts[1].X) < 1e-6` |
| 730 | GUARD | 1e-6 | 代码 | `\|\| Math.Abs(verts[0].Y - verts[1].Y) < 1e-6;` |
| 756 | GUARD | 1e-3 | 代码 | `bool IsBoilerplate(double v) => boilerplate.Any(c => Math.Abs(Math.Abs(v) - c) < 1e-3);` |
| 766 | GUARD | 1e-6 | 代码 | `if (span > 1e-6 && MultileaderLeaderIsAnchored(verts, first, height))` |
| 891 | GUARD | 1e-9 | 代码 | `if (Math.Abs(v - s) < 1e-9)` |
| 997 | GUARD | 1e-9 | 代码 | `&& outer >= 20.0 && outer <= 2000.0 && Math.Abs(outer - 100.0) > 1e-9)` |
| 1002 | GUARD | 1e-6 | 代码 | `Math.Abs(c.Outer - outer) < 1e-6 && Math.Abs(c.Thick - thick) < 1e-6))` |
| 1028 | GUARD | 1e-9 | 代码 | `found = Math.Abs(outer % 1.0) > 1e-9 \|\| outer > 300.0 ? (outer, thick) : null;` |
| 1042 | REV | 1e-6 | 注释 | `/// <summary>连续重复点剔除（对应 Rust Vec::dedup_by 1e-6，保首份）。</summary>` |
| 1047 | REV | 1e-6 | 代码 | `if (Math.Abs(verts[i].X - verts[i - 1].X) < 1e-6` |
| 1048 | REV | 1e-6 | 代码 | `&& Math.Abs(verts[i].Y - verts[i - 1].Y) < 1e-6)` |

## `src/CadAgent.Core/Cad/Tarch/TchArrowDecoder.cs`（6 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 114 | INT | 1e-6 | 代码 | `if (at is not double atv \|\| !double.IsFinite(atv) \|\| atv < 0 \|\| atv > 255 \|\| Math.Abs(atv - Math.Round(atv)) > 1e-6)` |
| 126 | INT | 1e-6 | 代码 | `\|\| Math.Abs(b238.Value - Math.Round(b238.Value)) > 1e-6) return null;` |
| 201 | GUARD | 1e-9 | 代码 | `if (Math.Abs(x) > 1e-9 \|\| Math.Abs(y) > 1e-9) return (x, y);` |
| 207 | GUARD | 1e-12 | 代码 | `if (len <= 1e-12) return (mx, my);` |
| 236 | GUARD | 1e-18 | 代码 | `if (len2 <= 1e-18) return Normalize(segAng);` |
| 261 | GUARD | 1e-12 | 代码 | `if (r < 1e-12 \|\| twoPi - r < 1e-12) return 0.0;` |

## `src/CadAgent.Core/Cad/Tarch/TchAxisLabelDecoder.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 237 | INT | 1e-6 | 代码 | `if (Math.Abs(v - r) > 1e-6) return false;` |

## `src/CadAgent.Core/Cad/Tarch/TchBlockInsertDecoder.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 224 | INT | 1e-6 | 代码 | `if (Math.Abs(v - rounded) > 1e-6) return false;` |

## `src/CadAgent.Core/Cad/Tarch/TchCableTrayDecoder.cs`（3 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 119 | GUARD | 1e-12 | 代码 | `if (!(nLen > 1e-12)) return null;` |
| 122 | GUARD | 1e-6 | 代码 | `if (Math.Abs(nx) > 1e-6 \|\| Math.Abs(ny) > 1e-6 \|\| nz < 0) return null;` |
| 126 | GUARD | 1e-9 | 代码 | `if (!(len > 1e-9)) return null;` |

## `src/CadAgent.Core/Cad/Tarch/TchColumnDecoder.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 44 | INT | 1e-6 | 代码 | `private const double IntTolerance = 1e-6;` |

## `src/CadAgent.Core/Cad/Tarch/TchCurtainWallDecoder.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 48 | INT | 1e-6 | 代码 | `private const double IntTolerance = 1e-6;` |

## `src/CadAgent.Core/Cad/Tarch/TchDimension2.cs`（4 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 75 | REV | 1e-6 | 代码 | `public const double RawMinAbs = 1e-6;` |
| 243 | REV | 1e-6 | 注释 | `/// <summary>段门（对应 Rust dimension2_stream_segment）：正 raw 长在 (1e-6, 2e8) 或压缩 1.0；压缩零不是量测。</summary>` |
| 257 | REV | 1e-6 | 注释 | `/// <summary>方向门（对应 Rust dimension2_stream_direction）：压缩 0/1，或 raw 有限且 1e-6 ≤ \|d\| ≤ 8π。</summary>` |
| 377 | GUARD | 1e-9 | 代码 | `if (raw is double v && double.IsFinite(v) && StandardScales.Any(s => Math.Abs(v - s) < 1e-9))` |

## `src/CadAgent.Core/Cad/Tarch/TchDoubleLinePipeDecoder.cs`（5 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 72 | REV | 1e-3 | 代码 | `private const double TrimTol = 1e-3;` |
| 73 | REV | 1e-3 | 注释 | `/// <summary>ExplodeOrDraw2d @0x1c0196b0 零长/竖直判定常量（Tasd1hshd1dhsj123=1e-3、0.01）。</summary>` |
| 74 | REV | 1e-3 | 代码 | `private const double ZeroLenTol = 1e-3;` |
| 112 | GUARD | 1e-3 | 注释 | `// 零长 < 1e-3 → 原生点分支；\|Δx\|<0.01 且 \|Δy\|<0.01 → DrawVerPipe2d（无标本）→ fail-closed。` |
| 117 | GUARD | 1e-12 | 代码 | `if (bulge is null \|\| !double.IsFinite(bulge.Value) \|\| Math.Abs(bulge.Value) > 1e-12) return null;` |

## `src/CadAgent.Core/Cad/Tarch/TchDrawingIndexDecoder.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 187 | INT | 1e-6 | 代码 | `if (Math.Abs(v - r) > 1e-6) return false;` |

## `src/CadAgent.Core/Cad/Tarch/TchEFittingDecoder.cs`（5 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 151 | GUARD | 1e-12 | 代码 | `if (!(majLen > 1e-12) \|\| !(minLen > 1e-12)) return null;` |
| 156 | GUARD | 1e-9 | 代码 | `if (!(nLen > 1e-9)) return null; // 平行（退化）不构成 T 形/弯头平面` |
| 159 | GUARD | 1e-6 | 代码 | `if (Math.Abs(nLen - 1.0) > 1e-6) return null;` |
| 160 | GUARD | 1e-6 | 代码 | `if (Math.Abs(n.X / nLen) > 1e-6 \|\| Math.Abs(n.Y / nLen) > 1e-6) return null; // 仅 XY 平面分支重建` |
| 333 | GUARD | 1e-12 | 代码 | `if (Math.Abs(nz) < 1e-12) return null;` |

## `src/CadAgent.Core/Cad/Tarch/TchElevationDecoder.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 111 | INT | 1e-6 | 代码 | `if (Math.Abs(fd - flagsRounded) > 1e-6) return null;` |

## `src/CadAgent.Core/Cad/Tarch/TchHandRailDecoder.cs`（6 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 41 | REV | 1e-3 | 注释 | `/// <summary>TchGeLib::Tasd1hshd1dhsj123 @0x1ca9cad0 = 1e-3（首尾/重复点/偏移量判等阈值）。</summary>` |
| 42 | REV | 1e-3 | 代码 | `private const double Tol = 1e-3;` |
| 202 | GUARD | 1e-12 | 代码 | `if (Math.Abs(verts[^1].Bulge) > 1e-12) return null;` |
| 262 | GUARD | 1e-12 | 代码 | `if (!(len > 1e-12)) return null;` |
| 286 | GUARD | 1e-15 | 代码 | `if (Math.Abs(den) < 1e-15)` |
| 334 | INT | 1e-6 | 代码 | `if (Math.Abs(v - rounded) > 1e-6) return false;` |

## `src/CadAgent.Core/Cad/Tarch/TchIndexPointerDecoder.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 232 | INT | 1e-6 | 代码 | `if (Math.Abs(v - r) > 1e-6) return false;` |

## `src/CadAgent.Core/Cad/Tarch/TchLineStairDecoder.cs`（9 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 50 | INT | 1e-6 | 代码 | `private const double IntTolerance = 1e-6;` |
| 557 | GUARD | 1e-12 | 代码 | `if (t > 1e-12 && t < 1 - 1e-12) ts.Add(t);` |
| 564 | GUARD | 1e-12 | 代码 | `if (tb - ta < 1e-12) continue;` |
| 607 | GUARD | 1e-12 | 代码 | `if (t > 1e-12 && t < 1 - 1e-12) ts.Add(t);` |
| 614 | GUARD | 1e-12 | 代码 | `if (tb - ta < 1e-12) continue;` |
| 652 | NEED-COMMENT | 1e-7 | 代码 | `const double eps = 1e-7;` |
| 663 | GUARD | 1e-15 | 代码 | `if (Math.Abs(den) < 1e-15) return false;` |
| 668 | OTHER | 1e-12 | 代码 | `return t >= -1e-12 && t <= 1 + 1e-12 && u >= -1e-12 && u <= 1 + 1e-12;` |
| 677 | GUARD | 1e-15 | 代码 | `if (Math.Abs(den) < 1e-15) return null;` |

## `src/CadAgent.Core/Cad/Tarch/TchMultiLeaderDecoder.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 169 | INT | 1e-6 | 代码 | `if (Math.Abs(d - r) > 1e-6) return null;` |

## `src/CadAgent.Core/Cad/Tarch/TchNorthThumbDecoder.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 146 | INT | 1e-6 | 代码 | `if (Math.Abs(v - r) > 1e-6) return false;` |

## `src/CadAgent.Core/Cad/Tarch/TchOpeningDecoder.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 49 | INT | 1e-6 | 代码 | `private const double IntTolerance = 1e-6;` |

## `src/CadAgent.Core/Cad/Tarch/TchPathArrayDecoder.cs`（4 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 48 | REV | 1e-3 | 注释 | `/// <summary>TchGeLib::Tasd1hshd1dhsj123 @0x1ca9cad0 = 1e-3（与 handrail 同源的重复点判等阈值）。</summary>` |
| 49 | REV | 1e-3 | 代码 | `private const double Tol = 1e-3;` |
| 211 | GUARD | 1e-12 | 代码 | `if (Math.Abs(verts[^1].Bulge) > 1e-12) return null;` |
| 301 | INT | 1e-6 | 代码 | `if (Math.Abs(v - rounded) > 1e-6) return false;` |

## `src/CadAgent.Core/Cad/Tarch/TchPipeDecoder.cs`（3 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 60 | REV | 1e-3 | 注释 | `/// <summary>Tasd1hshd1dhsj123 @0x1ca9cad0 = 1e-3（判等阈值）。</summary>` |
| 61 | REV | 1e-3 | 代码 | `private const double Tol = 1e-3;` |
| 101 | GUARD | 1e-12 | 代码 | `if (Math.Abs(bulge.Value) > 1e-12) return null;` |

## `src/CadAgent.Core/Cad/Tarch/TchPointScan.cs`（19 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 211 | W2 | 1e-7 | 代码 | `if (outList.Any(p => Math.Abs(p.X - x) <= 1e-7 && Math.Abs(p.Y - y) <= 1e-7))` |
| 302 | W2 | 1e-7 | 代码 | `Math.Abs(p.X - x) <= 1e-7 && Math.Abs(p.Y - y) <= 1e-7 && Math.Abs(p.Z - z) <= 1e-7);` |
| 326 | GUARD | 1e-6 | 代码 | `=> Math.Abs(p.X - q.X) < 1e-6 && Math.Abs(p.Y - q.Y) < 1e-6;` |
| 331 | GUARD | 1e-9 | 代码 | `.Where(t => double.IsFinite(t.Z) && Math.Abs(t.Z) > 1e-9)` |
| 340 | GUARD | 1e-9 | 代码 | `while (zj < zs.Count && Math.Abs(zs[zj] - zs[zi]) < 1e-9)` |
| 344 | GUARD | 1e-9 | 代码 | `if (zj - zi >= 2 && !repeatedZ.Any(v => Math.Abs(v - zs[zi]) < 1e-9))` |
| 432 | REV | 1e-9 | 注释 | `// 上游 keep 谓词 \|Δz\| < 1e-9 的正向形（tarch_binary.rs:1306 'zs.windows(2)` |
| 433 | REV | 1e-9 | 注释 | `// .all(\|w\| (w[0]-w[1]).abs() < 1e-9)'，R14 裁定）：NaN 差值比较恒假 → 视为` |
| 434 | REV | 1e-9 | 注释 | `// 不一致弃链，NaN/∞ 扫描噪声安静拒绝；否定形 >= 1e-9 会把 NaN 链误判一致。` |
| 435 | REV | 1e-9 | 代码 | `if (!(Math.Abs(chainZs[k] - chainZs[k + 1]) < 1e-9))` |
| 446 | GUARD | 1e-6 | 代码 | `if (Math.Abs(verts[k].X - verts[k + 1].X) >= 1e-6 && Math.Abs(verts[k].Y - verts[k + 1].Y) >= 1e-6)` |
| 453 | GUARD | 1e-6 | 代码 | `repeatedZ.Any(z => Math.Abs(v.X - z) < 1e-6 \|\| Math.Abs(v.Y - z) < 1e-6));` |
| 476 | GUARD | 1e-9 | 代码 | `if (j != i && SameXy(seq[i].Xy, seq[j].Xy) && Math.Abs(seq[i].Z - seq[j].Z) > 1e-9)` |
| 495 | GUARD | 1e-6 | 代码 | `&& (Math.Abs(t.Xy.X - sx) < 1e-6 \|\| Math.Abs(t.Xy.Y - sy) < 1e-6))` |
| 501 | GUARD | 1e-6 | 代码 | `=> repeatedZ.Any(z => Math.Abs(xy.X - z) < 1e-6 \|\| Math.Abs(xy.Y - z) < 1e-6);` |
| 625 | GUARD | 1e-12 | 代码 | `if (Math.Abs(v.Bulge) < 1e-12)` |
| 631 | W2 | 1e-12 | 代码 | `if (Math.Sqrt(((p1.X - p0.X) * (p1.X - p0.X)) + ((p1.Y - p0.Y) * (p1.Y - p0.Y))) < 1e-12)` |
| 726 | REV | 1e-3 | 注释 | `/// <summary>浅扫阈值（对应 cad-kernel shallow::use_chord）：\|sweep\| < 1e-3。</summary>` |
| 729 | REV | 1e-3 | 代码 | `return sweep != 0.0 && Math.Abs(sweep) < 1e-3;` |

## `src/CadAgent.Core/Cad/Tarch/TchRectDecoder.cs`（4 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 15 | REV | 1e-3 | 注释 | `// - ExplodeOrDraw2d @0x1c308230：width/height < TchGeLib::Tasd1hshd1dhsj123（1e-3）→ 不绘制；` |
| 49 | REV | 1e-3 | 注释 | `/// <summary>TchGeLib::Tasd1hshd1dhsj123 @0x1ca9cad0 = 1e-3（与 handrail/path array 同源阈值）。</summary>` |
| 50 | REV | 1e-3 | 代码 | `private const double Tol = 1e-3;` |
| 51 | REV | 1e-6 | 代码 | `private const double NormalTol = 1e-6;` |

## `src/CadAgent.Core/Cad/Tarch/TchRectStairDecoder.cs`（10 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 53 | INT | 1e-6 | 代码 | `private const double IntTolerance = 1e-6;` |
| 55 | OTHER | 1e-9 | 代码 | `private const double Eps = 1e-9;` |
| 706 | GUARD | 1e-9 | 代码 | `if (Math.Abs(cos) <= 1e-9) return false;` |
| 1020 | GUARD | 1e-18 | 代码 | `if (res.Count > 0 && Dist2(res[^1], p) <= 1e-18) continue;` |
| 1023 | GUARD | 1e-18 | 代码 | `if (res.Count > 1 && Dist2(res[0], res[^1]) <= 1e-18) res.RemoveAt(res.Count - 1);` |
| 1043 | GUARD | 1e-12 | 代码 | `if (!(len > 1e-12)) { normals[i] = new Pt(0, 0); continue; }` |
| 1067 | GUARD | 1e-18 | 代码 | `if (res.Count == 0 \|\| Dist2(res[^1], p) > 1e-18) res.Add(p);` |
| 1075 | GUARD | 1e-15 | 代码 | `if (Math.Abs(den) < 1e-15) return null;` |
| 1102 | GUARD | 1e-15 | 代码 | `if (Math.Abs(den) < 1e-15) return false;` |
| 1105 | OTHER | 1e-9 | 代码 | `if (t < -1e-9 \|\| t > 1 + 1e-9 \|\| u < -1e-9 \|\| u > 1 + 1e-9) return false;` |

## `src/CadAgent.Core/Cad/Tarch/TchRuptureDecoder.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 28 | INT | 1e-6 | 代码 | `private const double IntTolerance = 1e-6;` |

## `src/CadAgent.Core/Cad/Tarch/TchSectionDecoder.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 106 | INT | 1e-6 | 代码 | `return Math.Abs(d - rq) > 1e-6 ? null : (int)rq;` |

## `src/CadAgent.Core/Cad/Tarch/TchSlabDecoder.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 35 | NEED-COMMENT | 1e-9 | 代码 | `private const double NormalTolerance = 1e-9;` |

## `src/CadAgent.Core/Cad/Tarch/TchSpaceDecoder.cs`（2 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 96 | INT | 1e-6 | 代码 | `private const double IntTolerance = 1e-6;` |
| 751 | OTHER | 1e-9 | 代码 | `double eps = 1e-9 * maxAbs;` |

## `src/CadAgent.Core/Cad/Tarch/TchWallGeomDecoder.cs`（2 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 23 | NEED-COMMENT | 1e-12 | 代码 | `private const double BulgeEpsilon = 1e-12;` |
| 415 | GUARD | 1e-12 | 注释 | `/// bulge 非有限按 0；\|bulge\|&gt;1e-12 且弦长&gt;0 时圆弧采样 8 段，否则两点直线。` |

## `src/CadAgent.Core/Cad/Tarch/TchWaterTankDecoder.cs`（2 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 67 | REV | 1e-3 | 注释 | `/// <summary>TchGeLib::Tasd1hshd1dhsj123 @0x1ca9cad0 = 1e-3（与 handrail/path array/rect 同源阈值）。</summary>` |
| 68 | REV | 1e-3 | 代码 | `private const double Tol = 1e-3;` |

## `src/CadAgent.Core/ManualRoomGeometry.cs`（2 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 25 | W1-AUDITED | 1e-6 | 代码 | `private const double Eps = 1e-6;` |
| 72 | W1-AUDITED | 1e-6 | 代码 | `public static bool IsAxisAligned(IReadOnlyList<double> poly, double eps = 1e-6)` |

## `src/CadAgent.Core/PolygonNormalizer.cs`（7 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 8 | DOC | 1e-6 | 注释 | `/// 房间多边形归一与哈希（切片#2 spec §7）：量化（步长 ScaleContext 派生，毫米域恒 1e-6）→` |
| 15 | MEAS | 1e-6, 1e-9 | 注释 | `/// <summary>量化步长地板：DXF 写回量化噪声下限（2026-12-04 零长段事故实测 1e-9 不够、1e-6 可用）。</summary>` |
| 16 | MEAS | 1e-6 | 代码 | `public const double QuantumFloor = 1e-6;` |
| 19 | MEAS | 1e-12 | 注释 | `/// 量化步长（ScaleContext 派生）：max(噪声地板, 坐标量级×1e-12) 后向下吸附十进制档位。` |
| 20 | MEAS | 1e-6 | 注释 | `/// 量级 ≤1e6（毫米图纸全部常用坐标域）恒为 1e-6——既有 PolygonHash 零迁移；` |
| 29 | OTHER | 1e-12 | 代码 | `double scaled = Math.Max(QuantumFloor, mag * 1e-12);` |
| 30 | OTHER | 1e-9 | 代码 | `double decade = Math.Pow(10, Math.Floor(Math.Log10(scaled) + 1e-9));` |

## `src/CadAgent.Core/SheetModel.cs`（4 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 51 | OTHER | 1e-12 | 注释 | `/// <summary>视高退化阈值；装配层复用之，勿再硬编码 1e-12。</summary>` |
| 52 | KEEP-AUDITED | 1e-12 | 代码 | `public const double MinViewHeight = 1e-12;` |
| 62 | OTHER | 1e-9 | 注释 | `/// 模型映射可用：非退化且视图扭转为零（\|Twist\| &lt;= 1e-9，边界含）。` |
| 65 | KEEP-AUDITED | 1e-9 | 代码 | `public bool CanMapModel => !IsDegenerate && Math.Abs(TwistRadians) <= 1e-9;` |

## `src/CadAgent.Data/Checks/CheckParams.cs`（3 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 8 | DOC | 1e-9 | 注释 | `/// 系列归属容差 0.01mm（字高/线宽共用），比较含 1e-9 epsilon 吸收浮点边界（T4 硬化）；` |
| 11 | DOC | 1e-9 | 注释 | `/// 1e-9 epsilon（最小字高类阈值语义，非系列 0.01mm 容差）。` |
| 16 | OTHER | 1e-9 | 代码 | `private const double Epsilon = 1e-9;` |

## `src/CadAgent.Data/Checks/TextHeightMinChecker.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 11 | OTHER | 1e-9 | 注释 | `/// 最小值比较仅用 1e-9 epsilon（CheckParams.AtLeast），非系列 0.01mm 容差。` |

## `src/CadAgent.Data/DimAudit/ScaleContextBuilder.cs`（5 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 14 | OTHER | 1e-6 | 注释 | `/// textHeights 取模型空间 TextEntity/MText 的字高（有限且 \|h\|&gt;1e-6，最多 2048 个）；` |
| 21 | REV | 1e-6 | 代码 | `private const double MinTextHeightAbs = 1e-6;` |
| 84 | UNIT | 1e-7 | 代码 | `11 => 1e-7,` |
| 85 | UNIT | 1e-6 | 代码 | `12 => 1e-6,` |
| 86 | UNIT | 1e-3 | 代码 | `13 => 1e-3,` |

## `src/CadAgent.Data/DimAudit/SceneBuilder.cs`（2 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 33 | NEED-COMMENT | 1e-18 | 代码 | `private const double BulgeMinDeltaSq = 1e-18;` |
| 34 | NEED-COMMENT | 1e-3 | 代码 | `private const double ShallowChordSweepAbs = 1e-3;` |

## `src/CadAgent.Data/DrawingSession.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 371 | DOC | 1e-12 | 注释 | `/// 绝对 1e-12 量子**（不是 12 位有效数字）。稳定口径：**会话内**（修订号不变/未换 Doc）哈希严格稳定，` |

## `src/CadAgent.Data/Handlers/EditHandlers.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 194 | GUARD | 1e-12 | 代码 | `return len < 1e-12 ? new XYZ(0, 0, 1) : new XYZ(v.X / len, v.Y / len, v.Z / len);` |

## `src/CadAgent.Data/Relations/RelationExtractor.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 212 | NEED-COMMENT | 1e-9 | 代码 | `const double eps = 1e-9;` |

## `src/CadAgent.Data/Semantic/BlockFingerprint.cs`（14 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 17 | OTHER | 1e-12, 1e-6 | 注释 | `/// <summary>无白名单几何，或几何退化（bbox 最长边 &lt; max(1e-6, 量级×1e-12)）。</summary>` |
| 32 | DOC | 1e-3 | 注释 | `/// → 量化 1e-3 → 规范排序 SHA256。TEXT 不入哈希（注记随实例变化）。` |
| 46 | MEAS | 1e-9 | 注释 | `/// <summary>退化/零长段判定的噪声地板（DXF 写回量化噪声下限，2026-12-04 实测 1e-9 不够）。` |
| 47 | MEAS | 1e-6 | 注释 | `/// 实际阈值 = max(地板, ScaleContext.SegmentZeroEps(端点))——毫米域恒 1e-6 零迁移，` |
| 49 | MEAS | 1e-6 | 代码 | `public const double DegenerateFloor = 1e-6;` |
| 105 | DOC | 1e-12, 1e-6 | 注释 | `/// 无几何或最长边 &lt; max(1e-6, 量级×1e-12)（退化）→ null。旧签名逐字保持（委托失败原因重载）。` |
| 166 | OTHER | 1e-12, 1e-6 | 注释 | `// 退化判定阈值 ScaleContext 派生：max(1e-6 写回噪声地板, 坐标量级×1e-12)。` |
| 167 | OTHER | 1e-6 | 注释 | `// 毫米域（量级 ≤1e6）恒 1e-6 不变；GIS/微米极端量级下随坐标圆整噪声放大。` |
| 262 | OTHER | 1e-6 | 注释 | `// 相对容差 1e-6（尺度归一后比较点积），远小于任何真实不相似变换的 \|cos\|。` |
| 264 | GUARD | 1e-12, 1e-6 | 代码 | `double tol = 1e-6 * Math.Max(1e-12, sx * sy);` |
| 265 | GUARD | 1e-12 | 代码 | `double lenTol = 1e-12 * Math.Max(1, Math.Max(sx, sy));` |
| 706 | GUARD | 1e-12 | 代码 | `if (chord < 1e-12) return;` |
| 730 | GUARD-VERIFIED | 1e-12 | 代码 | `while (s <= 1e-12) s += 2 * Math.PI;` |
| 734 | GUARD-VERIFIED | 1e-12 | 代码 | `while (s >= -1e-12) s -= 2 * Math.PI;` |

## `src/CadAgent.Data/Semantic/InvariantSymbolFingerprint.cs`（3 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 27 | OTHER | 1e-3 | 注释 | `/// 升序多重集（排布签名）；Hash＝二者量化 1e-3 后的 SHA256（与 <see cref="BlockFingerprint"/>` |
| 102 | DOC | 1e-12, 1e-6 | 注释 | `// 退化判定沿用 BlockFingerprint 口径：max(1e-6 地板, 坐标量级×1e-12)。` |
| 233 | DOC | 1e-3 | 注释 | `// 量化口径与 BlockFingerprint 一致（1e-3），便于对照。` |

## `src/CadAgent.Data/Semantic/NativeGateRefinement.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 24 | DOC | 1e-3 | 代码 | `private const double ExplodeBboxTol = 1e-3;` |

## `src/CadAgent.Data/Semantic/NudgeSolver.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 32 | OTHER | 1e-9 | 代码 | `for (double offset = StepMm; offset <= cap + 1e-9; offset += StepMm)` |

## `src/CadAgent.Data/Semantic/ObstacleCollector.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 53 | W1 | 1e-6 | 代码 | `private const double Degenerate = 1e-6;` |

## `src/CadAgent.Data/Semantic/RoomReconstructor.cs`（7 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 52 | OTHER | 1e-9 | 代码 | `private const double BoundaryTolerance = 1e-9;` |
| 55 | OTHER | 1e-6 | 代码 | `private const double DegenerateArea = 1e-6;` |
| 58 | OTHER | 1e-6 | 代码 | `private const double AreaTieTolerance = 1e-6;` |
| 173 | OTHER | 1e-6 | 注释 | `/// 否则新建簇（代表点 = 簇内字典序最前点，量化 1e-6）。聚合判定按 3×3 邻域桶索引，与朴素全表扫描等价，` |
| 476 | OTHER | 1e-6 | 注释 | `/// 返回节点坐标（代表点，量化 1e-6）与每个端点所属簇（-1 = 非有限坐标，后续丢弃）。` |
| 527 | W3 | 1e-6 | 代码 | `nodes.Add((Math.Round(x, 6), Math.Round(y, 6))); // 代表点量化 1e-6` |
| 550 | OTHER | 1e-9 | 代码 | `return t >= -1e-9 && t <= 1 + 1e-9;` |

## `src/CadAgent.Data/Semantic/TarchDerive.cs`（4 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 40 | DOC | 1e-3 | 代码 | `private const double ParallelTol = 1e-3; // \|cross(dir, dirK)\| 平行判据` |
| 42 | DOC | 1e-3 | 代码 | `private const double BboxTol = 1e-3; // 种子的原生/炸开 bbox 逐分量容差` |
| 43 | DOC | 1e-9 | 代码 | `private const double LengthEps = 1e-9; // XY 长度下限（退化线剔除）` |
| 44 | W1 | 1e-6 | 代码 | `private const double ZeroWidthEps = 1e-6; // 推导宽度下限（重合线无墙厚，不给中心线）` |

## `src/CadAgent.Data/Semantic/WallGeometryBuilder.cs`（3 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 26 | REV | 1e-6 | 注释 | `/// （推导间距 vs TotalWidth 闸口）同口径。1e-6 的量级对工程数据是浮点噪声判据，` |
| 32 | W1 | 1e-6 | 代码 | `private const double DegenerateTolerance = 1e-6;` |
| 56 | GUARD | 1e-6 | 代码 | `if (Math.Abs(p1.X - p0.X) < 1e-6 && Math.Abs(p1.Y - p0.Y) < 1e-6) continue; // 零长段` |

## `src/CadAgent.Data/Semantic/WallPairDetector.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 52 | GUARD | 1e-9 | 代码 | `if (len < 1e-9) continue;` |

## `src/CadAgent.Data/Sheets/SheetRegistryBuilder.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 164 | GUARD | 1e-12 | 代码 | `if (vp.RepresentsPaper \|\| vp.ViewHeight <= 1e-12 \|\| vp.Width <= 1e-12 \|\| vp.Height <= 1e-12) continue;` |

## `src/CadAgent.Data/Vision/SheetTiler.cs`（4 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 47 | GUARD | 1e-9 | 代码 | `if (frameW <= 1e-9 \|\| frameH <= 1e-9 \|\| targetTextPx <= 0 \|\| viewportW <= 0 \|\| viewportH <= 0)` |
| 62 | GUARD | 1e-9 | 代码 | `if (h > 1e-9 && double.IsFinite(h)) heights.Add(h);` |
| 70 | DOC | 1e-9 | 代码 | `if (regionW <= 1e-9 \|\| regionH <= 1e-9) return new TilingResult(result, 0, 0, 0, "none");` |
| 118 | GUARD | 1e-9 | 代码 | `if (titleRect is { } tr && tr.MaxX - tr.MinX > 1e-9 && tr.MaxY - tr.MinY > 1e-9 && tr != frame && seen.Add(tr))` |

## `src/CadAgent.TArchBridge/ExplodeReplaceCommand.cs`（3 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 44 | GUARD | 1e-3 | 注释 | `/// 叶集 bbox 并集 ⊆ 原 extents 外扩 1e-3（仅 X/Y）→ 事务内删原实体+递归 append 叶产物→` |
| 50 | OTHER | 1e-3 | 代码 | `private const double BboxTolerance = 1e-3;` |
| 170 | GUARD | 1e-3 | 注释 | `// 「叶集并集 ⊆ 原 extents 外扩 1e-3」而非相等（相等判据对该类必败）。` |

## `src/CadAgent.View/Controls/DrawingCanvas.cs`（5 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 552 | GUARD | 1e-12 | 代码 | `bool scaleSame = Math.Abs(projection.Scale - _cacheScale) <= 1e-12;` |
| 560 | OTHER | 1e-6 | 代码 | `&& Math.Abs(dx) <= _options.Cache.MarginPx + 1e-6 && Math.Abs(dy) <= _options.Cache.MarginPx + 1e-6)` |
| 582 | GUARD | 1e-9 | 代码 | `&& Math.Abs(_cacheDpi - CurrentRenderScaling) <= 1e-9` |
| 732 | GUARD | 1e-12 | 代码 | `&& Math.Abs(_cacheScale - projection.Scale) <= 1e-12` |
| 822 | GUARD | 1e-12 | 代码 | `if (maxX - minX <= 1e-12 && maxY - minY <= 1e-12) return; // 退化点无删除线` |

## `src/CadAgent.View/MainWindow.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 4364 | OTHER | 1e-9 | 代码 | `double closeTol = Canvas.Options.Interaction.PickTolerancePx / Math.Max(Canvas.Scale, 1e-9);` |

## `src/CadAgent.View/Rendering/CanvasProjection.cs`（2 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 47 | GUARD | 1e-12 | 代码 | `double sx = width > 1e-12 ? viewportW / width : double.PositiveInfinity;` |
| 48 | GUARD | 1e-12 | 代码 | `double sy = height > 1e-12 ? viewportH / height : double.PositiveInfinity;` |

## `src/CadAgent.View/Rendering/RenderItemDrawer.cs`（1 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 723 | GUARD | 1e-9 | 代码 | `if (span < 1e-9)` |

## `src/CadAgent.View/Rendering/RenderItemIndex.cs`（4 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 115 | GUARD | 1e-12 | 代码 | `double cell = extent > 1e-12 ? extent / desired : 1.0;` |
| 267 | GUARD | 1e-9 | 代码 | `if (span < 1e-9) return true; // start==end 视作整圆（与画布渲染一致）` |
| 270 | GUARD | 1e-12 | 代码 | `double slackDeg = r > 1e-12 ? tol / r * 180.0 / Math.PI : 360;` |
| 388 | GUARD | 1e-24 | 代码 | `double t = len2 <= 1e-24 ? 0 : ((x - a.X) * abx + (y - a.Y) * aby) / len2;` |

## `src/CadAgent.View/Rendering/RenderModel.cs`（3 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 144 | GUARD | 1e-12 | 代码 | `double s = viewHeight > 1e-12 ? paperHeight / viewHeight : 1;` |
| 145 | DOC | 1e-12 | 代码 | `double aspect = paperHeight > 1e-12 ? vp.Width / paperHeight : 1;` |
| 676 | GUARD | 1e-12 | 代码 | `return len < 1e-12 ? new XYZ(0, 0, 1) : new XYZ(v.X / len, v.Y / len, v.Z / len);` |

## `src/CadAgent.View/ViewModels/CanvasViewModel.cs`（4 行）

| 行 | 判定码 | 值 | 类型 | 摘录 |
|---|---|---|---|---|
| 83 | OTHER | 1e-6 | 代码 | `private const double MinZoom = 1e-6, MaxZoom = 1e6;` |
| 326 | GUARD | 1e-12 | 代码 | `double sx = width > 1e-12 ? viewportW / width : double.PositiveInfinity;` |
| 327 | GUARD | 1e-12 | 代码 | `double sy = height > 1e-12 ? viewportH / height : double.PositiveInfinity;` |
| 341 | OTHER | 1e-6 | 注释 | `/// factor 非正/非有限忽略；Zoom 夹在 [1e-6, 1e6]，按实际生效倍率调整 Pan。` |

