# 第三方组件声明（THIRD-PARTY NOTICES）

本产品包含以下第三方开源组件的代码。依其许可条款，现保留版权声明与许可全文如下。

---

## maiyulao-cad（卖鱼佬看图王）v11.7.0

- 来源：https://github.com/daugf2527/maiyulao-cad
- 取码基线：tag `v11.7.0`（commit `e0c34b0`），MIT 许可
- 引入文件（移植至 C#）：
  - `rust/crates/cad-kernel/src/scale_context.rs` → `src/CadAgent.Core/Cad/ScaleContext.cs`
  - `rust/cadpeek_rs/src/domains/tarch_binary.rs` → `src/CadAgent.Core/Cad/Tarch/TchBitReader.cs`
  - `rust/cadpeek_rs/src/domains/tarch_binary.rs` → `src/CadAgent.Core/Cad/Tarch/TchStringStream.cs`
  - `rust/cadpeek_rs/src/domains/tarch_binary.rs` → `src/CadAgent.Core/Cad/Tarch/TchTextCodec.cs`
  - `rust/cadpeek_rs/src/domains/tarch_binary.rs` → `src/CadAgent.Core/Cad/Tarch/TchInlineScan.cs`
  - `rust/cadpeek_rs/src/domains/tarch_binary.rs` → `src/CadAgent.Core/Cad/Tarch/TchPointScan.cs`（含 `rust/crates/cad-kernel/src/curves/bulge.rs`、`curves/policy.rs`、`curves/shallow.rs` 的弧细分助手移植，同基线）
  - `rust/cadpeek_rs/src/domains/tarch_binary.rs` → `src/CadAgent.Core/Cad/Tarch/TchDimension2.cs`
  - `rust/cadpeek_rs/src/domains/tarch_binary.rs` → `src/CadAgent.Core/Cad/Tarch/TchBinaryDecoder.cs`
  - `rust/cadpeek_rs/src/domains/tarch.rs` → `src/CadAgent.Core/Cad/Tarch/TarchAssembler.cs`（含 `rust/crates/cad-enablers/src/enablers_impl.rs` ≈26-33 `is_tarch_class_name` 判别口径移植，同基线）
  - `rust/cadpeek_rs/src/domains/tarch_binary.rs` → `tests/CadAgent.Core.Tests/Tarch/TchTestBitWriter.cs`（测试助手 `tests::BitWriter` 移植，同基线）
- 引入文件（dim_audit 尺寸审计切片，移植至 C#，同基线 v11.7.0 @ `e0c34b0`）：
  - `rust/cadpeek_rs/src/dim_audit.rs` → `src/CadAgent.Core/Cad/DimAudit/DimAudit.cs`、`src/CadAgent.Core/Cad/DimAudit/DimAuditModels.cs`、`src/CadAgent.Core/Cad/Scene/Vec2.cs`（判据/结构体/常量逐函数移植；`Vec2` 为 `[f64; 2]` 语义）
  - `rust/cadpeek_rs/src/scene_ir/types.rs`（SceneEntity/NormalizedScene 子集）→ `src/CadAgent.Core/Cad/Scene/SceneEntity.cs`、`src/CadAgent.Core/Cad/Scene/NormalizedScene.cs`
  - `rust/cadpeek_rs/src/scene_ir/mat2d.rs`（PolyCurveSeg 枚举 + bulge 段构建公式）→ `src/CadAgent.Core/Cad/Scene/PolyCurveSeg.cs`、`src/CadAgent.Data/DimAudit/SceneBuilder.cs`（`BulgeSegments`/`BulgeArc`/`UseChord`）
  - `rust/crates/cad-kernel/src/transform.rs`（`ProjectedArc`）→ `src/CadAgent.Core/Cad/Scene/ProjectedArc.cs`
  - `rust/crates/cad-kernel/src/entity_geom/dimension.rs`（尺寸几何提取口径参考）→ `src/CadAgent.Data/DimAudit/DimGeomAdapter.cs`
  - `rust/cadpeek_rs/src/geometry_core.rs`（`nearest_segment_point`/`dist_pt_seg`/`MATCH_MIN_LEN_SQ`）→ `src/CadAgent.Core/Cad/Scene/GeometryCore.cs`
  - `rust/cadpeek_rs/src/cad_protocol.rs`（`parse_dim_physical_value` 闭包）→ `src/CadAgent.Core/Cad/DimAudit/DimTextParse.cs`
  - `rust/cadpeek_rs/src/topology.rs`（`parse_first_number`/`is_standard_dim_annotation`/`is_descriptive_or_range_dim`；`topology.rs:655-700` 尺寸提取口径）→ `src/CadAgent.Core/Cad/DimAudit/DimTextParse.cs`、`src/CadAgent.Data/DimAudit/DimGeomAdapter.cs`
  - `rust/crates/cad-kernel/src/format_units.rs`（`is_standard_dim_annotation_token` 词表）→ `src/CadAgent.Core/Cad/DimAudit/DimTextParse.cs`
  - `rust/cadpeek_rs/src/dimensions_scale.rs`（`format_dimension_number`/覆盖文本 `<>` 替换）→ `src/CadAgent.Core/Cad/DimAudit/DimTextParse.cs`
  - `rust/crates/cad-kernel/src/curves/bulge.rs`、`curves/shallow.rs`（`bulge_arc`/`use_chord`）→ `src/CadAgent.Data/DimAudit/SceneBuilder.cs`
  - `rust/crates/cad-plugin-api/src/rule_pack.rs`（`insertion_unit` INSUNITS→mm 表）→ `src/CadAgent.Data/DimAudit/ScaleContextBuilder.cs`
  - `rust/cadpeek_rs/src/text_decode.rs`（`DrawingScaleContext` 口径参考）→ `src/CadAgent.Data/DimAudit/ScaleContextBuilder.cs`
- 引入文件（G6-2 图签结构化字段提取器，**仅借标签词典与排除口径、未整移植**，同基线 v11.7.0 @ `e0c34b0`）：
  - `rust/cadpeek_rs/src/domains/titleblock.rs` L8-14（`LABEL_ZH`）→ `src/CadAgent.Data/ArchInfo/TitleBlockExtractor.cs` 的 `LabelTokens`（值排除集）
  - `rust/cadpeek_rs/src/domains/titleblock.rs` L16-24（`LABEL_EN`）→ 同上 `LabelTokens`
  - `rust/cadpeek_rs/src/domains/titleblock.rs` L41-68（`PLACEHOLDER_EXACT_EN`，整格精确）→ 同上 `PlaceholderTokens`
  - `rust/cadpeek_rs/src/domains/titleblock.rs` L104-109（`compact_zh` 压缩口径）→ 同上 `Compact`（扩到中英混排）
  - `rust/cadpeek_rs/src/domains/titleblock.rs` L916-947（`lookup_canonical_tb_field` 槽位键表，含 Author 键序）→ 同上 `FieldLabels`
  - `rust/cadpeek_rs/src/domains/titleblock.rs` L1020-1080（`extract_frame_tb_csv_roles` 的 `get_field_exact` 列表）→ 同上 `FieldLabels`（`图纸名称/图纸编号/出图日期/制图日期`）
  - **未取**：该文件的定位/打分/表格结构算法（区域启发式、邻接判据、歧义处置均为本仓自研）
- 后续（如按取码清单继续引入 tarch_binary / dim_audit / shx_font 等，须在本文件追加对应条目）

```
MIT License

Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

---

## ACadSharp 3.8.35

- 来源：https://github.com/DomCR/ACadSharp
- 取码基线：tag `v3.8.35`（commit `90c6f87`），MIT 许可（含子模块 CSUtilities @ `a6505ab`）
- 引入文件（vendor 源码）：
  - `src/ACadSharp/` → `src/third-party/ACadSharp/ACadSharp/`
  - `src/CSUtilities/` → `src/third-party/ACadSharp/CSUtilities/`
  - `src/ACadSharp.snk` → `src/third-party/ACadSharp/ACadSharp.snk`
  - `LICENSE` → `src/third-party/ACadSharp/LICENSE`
- 注：版权年以 vendored 上游 `LICENSE` 原文为准（2021）；子模块 CSUtilities `LICENSE` 原文为 2020。上游 `ACadSharp.csproj` 的 `<Copyright>` 标 2026，与 LICENSE 原文年份不一致（上游不一致，如实记录，不改 LICENSE 原文）。

```
MIT License

Copyright (c) 2021 Albert Domenech

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```
