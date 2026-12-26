# TCH 剩余类 Batch 8：TCH_RADIUSDIM 实施计划

> **For agentic workers:** 沿用 Batch 1–7 流程：TDD、标本断言、全量门禁、提交用 env 身份。

**Goal:** 完成 `TCH_RADIUSDIM` legacy 解码（85/85）与默认半径文本/点位/字高/旋转重建 → overlay/矩阵点亮 → 只读文本图元。

**Architecture:** Core `TchRadiusDimDecoder`（复用 `TchPayloadCodec`）；Data `TchOverlayDecoder`/`TchSupportMatrix` 接线；View 复用 `TchRenderItems` 文本通道。

**Spec:** `docs/superpowers/specs/2026-12-26-tch-radiusdim-design.md`

**状态：全部任务完成（2026-12-27），全量门禁 4750 通过 / 0 失败 / 47 跳过。**

## Global Constraints

- 中文；提交用 env 身份不改 git config；标本不入 git；fail-closed 不伪造几何；不改 golden。
- 文本：flags&4 自定义串，否则 `R<radius>` / `%%c<2radius>`（精度 0）；字高 3.0×d8；旋转 = 归一化(angle(start→p170) − d10)。

### Task 1: 反编译 + 样本探针

- [x] 反编译 `TDbRadiusDim::dwgInFields`（0x1c288910）、`GetDefaultText`、`GetDefaultTextPos`、`GetDimText`、`GetDimStartPoint/EndPoint`、`GetRadius`、`IsDiameter`。
- [x] 扫描 85 标本：全 legacy own=1、flags=0、无自定义文本；半径文本分布 R9000/R10200/R13000/R16500。

### Task 2: Core 解码器 + 单测

**Files:** 新建 `src/CadAgent.Core/Cad/Tarch/TchRadiusDimDecoder.cs`、`tests/CadAgent.Core.Tests/Tarch/TchRadiusDimDecoderTests.cs`
- [x] legacy own=1 + flags&4/&2；默认文本/点位/字高/旋转；fail-closed。
- [x] 12 例单测全绿。

### Task 3: overlay / 矩阵 / 侧车 / 重建 + 标本断言

**Files:** 改 `TchOverlayDecoder.cs`、`TchSupportMatrix.cs` 与注释；测试 `TchSyntheticPayloads.cs`（RadiusDimV5）、`TchOverlayDecoderTests.cs`、`TchOverlayStoreTests.cs`、`TchSessionSupportMatrixTests.cs`、`TchOverlaySourceRebuildTests.cs`、`TchSupportMatrixTests.cs`、新建 `TchRadiusDimSpecimenTests.cs`
- [x] RadiusDim 入 overlay Texts；静态矩阵 10 条。
- [x] 侧车往返；arch-s3 旧侧车缺 Section+RadiusDim 源重建。
- [x] arch-s3 85/85 + 文本分布 + 样本表断言。

### Task 4: View 渲染断言 + 文档收口

**Files:** 测试 `TchRenderItemsTests.cs`；新建本 spec/plan；更新父 spec §2.2
- [x] RadiusDim 文本图元（`tch:1651:t`、Locked、层、字高）。
- [x] 删临时探针；全量 `dotnet test CadAgent.sln` 全绿；回填 spec §6 门禁数字；提交。
