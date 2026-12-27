# TCH 剩余类 Batch 7：TCH_SYMB_SECTION 实施计划

> **For agentic workers:** 沿用 Batch 1–6 流程：TDD、标本断言、全量门禁、提交用 env 身份。

**Goal:** 完成 `TCH_SYMB_SECTION` 解码（4/4 实例）→ 双端文本记录入 overlay/矩阵 → 只读文本图元。

**Architecture:** Core `TchSectionDecoder`（复用 `TchPayloadCodec`/`TchSymbWithTextCodec`/`TchEncDim2Decoder`）；Data `TchOverlayDecoder`/`TchSupportMatrix` 接线（每条 2 记录：#1/#2）；View 复用 `TchRenderItems` 文本通道。

**Spec:** `docs/superpowers/specs/2026-12-26-tch-section-design.md`

**状态：全部任务完成（2026-12-27），全量门禁 4733 通过 / 0 失败 / 47 跳过。**

## Global Constraints

- 中文；提交用 env 身份不改 git config；标本不入 git；fail-closed 不伪造几何；不改 golden。
- 点位：legacy 用存储 +0x220/+0x238；V8 用默认点位公式（端点+极距；极距=字高+6×比例）+ 存储局部偏移；字高=paperHeight×d8。

### Task 1: 反编译 + 探针

- [x] 反编译 `TDbSymbSection::dwgInFields`（0x1c37a0e0）、`ExplodeOrDraw2d`、`GetTextLocation`、`GetIndexLocation`、`GetDefaultTextLocation`、`GetEcsOriginPt`、`GetWcsTextPt`。
- [x] 探针实测 4/4 结构可解：arch-s1 3 条 V8 own=3；arch-s3 1 条 legacy own=1；text1 为 "1"/"2"；text2 均空；双端定位。

### Task 2: Core 解码器 + 单测

**Files:** 新建 `src/CadAgent.Core/Cad/Tarch/TchSectionDecoder.cs`、`tests/CadAgent.Core.Tests/Tarch/TchSectionDecoderTests.cs`
- [x] legacy own 1/2 与 V8/V10 own=3；V8 存储偏移+默认点位；fail-closed。
- [x] 10 例单测全绿。

### Task 3: overlay / 矩阵 / 侧车 / 重建 + 标本断言

**Files:** 改 `TchOverlayDecoder.cs`、`TchSupportMatrix.cs` 与注释；测试 `TchSyntheticPayloads.cs`（SectionV5）、`TchOverlayDecoderTests.cs`、`TchOverlayStoreTests.cs`、`TchSessionSupportMatrixTests.cs`、`TchOverlaySourceRebuildTests.cs`、`TchSupportMatrixTests.cs`、新建 `TchSectionSpecimenTests.cs`
- [x] Section 入 overlay Texts（每条 2 记录，第二 `#2`）；静态矩阵 9 条。
- [x] 侧车 Section 往返；arch-s3 旧侧车缺 Section 源重建。
- [x] 2 有样标本 4/4 + 样本表断言。

### Task 4: View 渲染断言 + 文档收口

**Files:** 测试 `TchRenderItemsTests.cs`；新建本 spec/plan；更新父 spec §2.2
- [x] Section 双端文本图元（`tch:2085:t` / `tch:2085#2:t`、Locked、层、文本）。
- [x] 删临时探针；全量 `dotnet test CadAgent.sln` 全绿；回填 spec §6 门禁数字；提交。
