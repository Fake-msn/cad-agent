# TCH 剩余类 Batch 3：TCH_DRAWINGNAME 实施计划

> **For agentic workers:** 沿用 Batch 1/2 流程：TDD、标本断言、全量门禁、提交用 env 身份。

**Goal:** 完成 `TCH_DRAWINGNAME` 三容器结构化解码（81/81）→ overlay/矩阵点亮 → 只读文本图元（中心点锚点/字高/旋转）。

**Architecture:** Core `TchDrawingNameDecoder`（复用 `TchPayloadCodec` 字段表/XDataMap 解析）；Data `TchOverlayDecoder`/`TchSupportMatrix` 接线；View 复用 `TchRenderItems` 文本通道。

**Spec:** `docs/superpowers/specs/2026-12-26-tch-drawingname-design.md`

**状态：全部任务完成（2026-12-26），全量门禁 4635 通过 / 0 失败 / 47 跳过。**

## Global Constraints

- 中文；提交用 env 身份不改 git config；标本不入 git；fail-closed 不伪造几何；不改 golden。
- 字高 = ds[1]×d8；锚点 = 中心点 +0x1c0（legacy XYZ / 新路 YZX）；旋转 = 归一化(d10 + ds[0])；文本 = s1。

### Task 1: Core 解码器 + 单测

**Files:** 新建 `src/CadAgent.Core/Cad/Tarch/TchDrawingNameDecoder.cs`、`tests/CadAgent.Core.Tests/Tarch/TchDrawingNameDecoderTests.cs`；改 `TchPayloadCodec.cs`（增 `ReadEntityFields`/`SkipXDataMap`/`TryNormalizeAngle`，ML 复用）
- [x] 抽取公共 helpers（ML 行为不变）。
- [x] 实现 legacy（version=3）/ stream 新路（version=4, own18, YZX 中心点、文本流加密数、1-bit bool 等）。
- [x] 13 例单测（legacy/V6 文本流/V8/V10/旋转/越界/截断/非有限/未知字段/不支持 ver）。
- [x] 提交 `feat(tarch): TchDrawingNameDecoder 三容器结构化解码`。

### Task 2: overlay / 矩阵 / 侧车 / 重建 + 标本断言

**Files:** 改 `TchOverlayDecoder.cs`、`TchSupportMatrix.cs`、`TchOverlay.cs`、`TchSessionSupportMatrix.cs`、`TchRenderItems.cs` 注释；测试 `TchSyntheticPayloads.cs`（DrawingNameV5 helper）、`TchOverlayDecoderTests.cs`、`TchOverlayStoreTests.cs`、`TchSessionSupportMatrixTests.cs`、`TchOverlaySourceRebuildTests.cs`、`TchSupportMatrixTests.cs`、新建 `TchDrawingNameSpecimenTests.cs`
- [x] DN 入 overlay Texts（DxfClass=`TCH_DRAWINGNAME`）；静态矩阵 5 条；会话矩阵自动覆盖。
- [x] 侧车样例含 DN 旋转往返；旧侧车缺 DN 源重建测试；DN 未点亮不误放行。
- [x] 5 标本 81/81 + 9 条样本表 + 空间分布断言。
- [x] 提交 `feat(tarch): TCH_DRAWINGNAME 入 overlay/侧车/支持矩阵`。

### Task 3: View 渲染断言 + e2e 更新

**Files:** 测试 `TchRenderItemsTests.cs`、`TchSupportMatrixLightUpTests.cs`
- [x] DN 文本图元（`tch:118F1:t`、Locked、层、字高）。
- [x] elec-01 e2e：census 205 = 155 已支持 + 50 未解析（几何 49 + 标注 1）；2 冒号文本图元 80（TEXT 19 + ML 28 + DN 33）；二次打开一致。
- [x] 提交 `test(view): TCH_DRAWINGNAME 渲染与 elec-01 点亮口径`。

### Task 4: 全量门禁 + 文档收口

- [x] 删临时探针，工作区无遗留。
- [x] 全量 `dotnet test CadAgent.sln` 全绿；回填 spec §6 门禁数字。
- [x] 提交 `docs(tarch): TCH_DRAWINGNAME Batch 3 收口实测`。
