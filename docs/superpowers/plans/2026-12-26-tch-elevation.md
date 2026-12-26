# TCH 剩余类 Batch 4：TCH_ELEVATION 实施计划

> **For agentic workers:** 沿用 Batch 1/2/3 流程：TDD、标本断言、全量门禁、提交用 env 身份。

**Goal:** 完成 `TCH_ELEVATION` 三容器结构化解码（601/601）→ overlay/矩阵点亮 → 只读文本图元（锚点/文本/字高/旋转）。

**Architecture:** Core `TchElevationDecoder`（复用 `TchPayloadCodec` 字段表解析 + 新增公共 `TchSymbWithTextCodec`）；Data `TchOverlayDecoder`/`TchSupportMatrix` 接线；View 复用 `TchRenderItems` 文本通道。

**Spec:** `docs/superpowers/specs/2026-12-26-tch-elevation-design.md`

**状态：全部任务完成（2026-12-26），全量门禁 4669 通过 / 0 失败 / 47 跳过。**

## Global Constraints

- 中文；提交用 env 身份不改 git config；标本不入 git；fail-closed 不伪造几何；不改 golden。
- 锚点 = +0x180 raw 点对；文本 = text1；字高 = paperHeight(d158)×d8；旋转 = 归一化(d10 + d160)。

### Task 1: RE 规格定位 + 字段表补齐

- [x] 反编译 `TDbSymbElevation::dwgInFields`（V10 `0x1c378590`）、`TDbSymbWithText`、`TEntityField::DwgIn`（`0x1c4fd880`）、`TEntityFields::DwgIn`（`0x1c491460`）。
- [x] 样本位流追踪定位字段表实测类型：`type=0` 1 位 bool、`type=6` BitLong int；按反编译补齐 `ReadEntityFields` 全类型。
- [x] 抽取 `TchSymbWithTextCodec`（ML 复用，行为不变；ML 未知字段测试改用 201 真未知类型）。

### Task 2: Core 解码器 + 单测

**Files:** 新建 `src/CadAgent.Core/Cad/Tarch/TchElevationDecoder.cs`、`tests/CadAgent.Core.Tests/Tarch/TchElevationDecoderTests.cs`；改 `TchPayloadCodec.cs`、`TchMultiLeaderDecoder.cs`、`TchDrawingNameDecoderTests.cs`
- [x] 实现 legacy own 2..4 与 V8/V10 own=5 新路；`own<2`/非法版本 fail-closed。
- [x] 26 例单测（legacy/V6 文本流/V8/V10/字段类型/未知字段/截断/非有限/版本/旋转溢出）。
- [x] 样本探针实测 601/601（arch-s1 320、arch-s2 23、arch-s3 258），样本文本/坐标/字高/旋转核对。

### Task 3: overlay / 矩阵 / 侧车 / 重建 + 标本断言

**Files:** 改 `TchOverlayDecoder.cs`、`TchSupportMatrix.cs`、`TchOverlay.cs`、`TchSessionSupportMatrix.cs`、`TchRenderItems.cs` 注释；测试 `TchSyntheticPayloads.cs`（ElevationV5 helper）、`TchOverlayDecoderTests.cs`、`TchOverlayStoreTests.cs`、`TchSessionSupportMatrixTests.cs`、`TchOverlaySourceRebuildTests.cs`、`TchSupportMatrixTests.cs`、新建 `TchElevationSpecimenTests.cs`
- [x] Elevation 入 overlay Texts（DxfClass=`TCH_ELEVATION`）；静态矩阵 6 条；会话矩阵自动覆盖。
- [x] 侧车样例含 Elevation 往返；arch-s1 旧侧车缺 Elevation 源重建测试。
- [x] 3 有样标本 601/601 + 10 条样本表 + 空间/块内分布断言。

### Task 4: View 渲染断言 + 文档收口

**Files:** 测试 `TchRenderItemsTests.cs`；新建 `docs/superpowers/specs/2026-12-26-tch-elevation-design.md`、本计划；更新父 spec §2.2
- [x] Elevation 文本图元（`tch:C5C:t`、Locked、层、字高、旋转 330.4°）。
- [x] 删临时探针文件；全量 `dotnet test CadAgent.sln` 全绿；回填 spec §6 门禁数字。
- [x] 提交（env 身份）。
