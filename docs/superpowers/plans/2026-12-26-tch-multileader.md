# TCH 剩余类 Batch 2：TCH_MULTILEADER 实施计划

> **For agentic workers:** 逐任务 TDD 执行；每步可在 worktree `feat/tch-multileader` 独立验证。

**Goal:** 完成 `TCH_MULTILEADER` 三容器结构化解码（741/741）→ overlay/侧车 → 只读文本图元（两行 `\n`）→ 矩阵点亮，并泛化 working 旧侧车重建。

**Architecture:** Core 抽取 `TchPayloadCodec` 公共位读原语 + 新增 `TchMultiLeaderDecoder`；Data `TchOverlayDecoder`/`TchSupportMatrix`/`DrawingSession` 接线；View 复用现有 `TchOverlay.Texts` 文本渲染通道。

**Spec:** `docs/superpowers/specs/2026-12-26-tch-multileader-design.md`

**状态：全部任务完成（2026-12-26，含旋转/多行修正波 + ISTQB PR#69 补强），全量门禁 4612 通过 / 0 失败 / 47 跳过。**

## Global Constraints

- 中文；提交用 env 身份，不改 git config；标本不入 git；fail-closed 返回 null 不伪造几何。
- 标签/坐标/字高/两行文本按 spec §2.3 样本表断言；不改 golden；旧侧车兼容。
- 既有 TCH_TEXT 行为与测试不得回退。

### Task 1: Core 公共原语 + `TchMultiLeaderDecoder`

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchPayloadCodec.cs`, `TchMultiLeaderDecoder.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchTextDecoder.cs`（改用 codec）
- Test: `tests/CadAgent.Core.Tests/Tarch/TchMultiLeaderDecoderTests.cs`

**Steps:**
- [x] 抽取 `TchPayloadCodec`，`TchTextDecoder` 38 测全绿。
- [x] 实现 TDbSymbWithText/MultiLeader legacy+stream 新路（V5/V6 内联、V6 文本流、V8 ver_w=4/ver2=7 加密路）与 TEntityFields/XDataMap 解析。
- [x] 合成单测 10 例（两行/空行/v2=5/文本流/V8/未知字段类型/截断/非有限/版本越界）。
- [x] 提交 `feat(tarch): TchMultiLeaderDecoder 三容器结构化解码（TCH_MULTILEADER）`。

### Task 2: overlay / 侧车 / 矩阵 / working 重建泛化

**Files:**
- Modify: `src/CadAgent.Data/Tarch/TchOverlayDecoder.cs`、`TchOverlay.cs`、`TchSessionSupportMatrix.cs`、`src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`、`src/CadAgent.Data/DrawingSession.cs`
- Test: `tests/CadAgent.Data.Tests/Tarch/TchSyntheticPayloads.cs`（ML helper）、`TchOverlayDecoderTests.cs`、`TchOverlayStoreTests.cs`、`TchSessionSupportMatrixTests.cs`、`TchOverlaySourceRebuildTests.cs`、`TchMultiLeaderSpecimenTests.cs`、`TchTextSpecimenTests.cs`（过滤 DxfClass）

**Steps:**
- [x] ML 入 `TchOverlay.Texts`（DxfClass=`TCH_MULTILEADER`），静态矩阵增登记项，会话矩阵自动覆盖。
- [x] working 重建条件泛化为「静态已点亮类在 persisted overlay 缺失」；补 PR#68 旧侧车重建测试。
- [x] 侧车往返含多行文本；会话矩阵点亮/未点亮单测。
- [x] 5 标本 741/741 断言 + 样本表 + 模型空间非空/块内分布。
- [x] 提交 `feat(tarch): TCH_MULTILEADER 入 overlay/侧车/支持矩阵`。

### Task 3: View 渲染断言 + e2e 更新

**Files:**
- Test: `tests/CadAgent.View.Tests/TchRenderItemsTests.cs`、`TchSupportMatrixLightUpTests.cs`

**Steps:**
- [x] 渲染 ML 多行文本图元测试（`tch:11931:t`、Locked、层、字高）。
- [x] elec-01 e2e：census 205 = 122 已支持 + 83 未解析（几何 49 + 标注 34）；文本图元 47（TCH_TEXT 19 + ML 28）+ 25 尺寸线；二次打开一致。
- [x] 提交 `test(view): TCH_MULTILEADER 渲染与 elec-01 点亮口径断言`。

### Task 4: 全量门禁 + 文档收口

**Steps:**
- [x] 删临时探针测试，工作区无遗留。
- [x] `dotnet test CadAgent.sln` 全绿，回填 spec §6 门禁数字与 plan 状态。
- [x] 审查修正波：布局旋转 +0x10 与文本旋转 +0x160 解码并测试（arch-s2 17 条 330.4°、arch-s3 3 条 270°）；多行字盒度量 `RenderTextMetrics` 统一修复 Drawer/Index/Canvas 并测试。
- [x] 重跑全量门禁并回填 spec §6 门禁数字与 plan 状态。
- [x] 提交 `docs(tarch): TCH_MULTILEADER Batch 2 收口实测`。
