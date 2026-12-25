# TCH 剩余类解码与点亮补齐（Batch 1：TCH_TEXT + 闸口细化）Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 为 `TCH_TEXT` 落地结构化解码（5 标本 882/882）→ overlay/侧车 → Text 渲染图元 → 矩阵点亮，并把闸口细化为「几何未解析阻断修改、纯标注未解析仅警示（Advisory）」。

**状态：全部任务完成（2026-12-26）；ISTQB 审查发现已补强，门禁 4399 通过 / 0 失败 / 47 跳过。**

**Architecture:** Core 新增纯函数 `TchTextDecoder`（三载荷容器：V5/V6 内联、V6 文本流、V8/V10 加密路）与 `TchClassNature` 标注类清单；Data 扩展 `TchOverlay.Texts`/`TchOverlayStore`/`TchOverlayDecoder`/`TchSessionSupportMatrix`/`TchSupportMatrix` 与 `GateDetector` 的 `Advisory` 级别；View 扩展 `TchRenderItems` Text 图元与 `SupportMatrixNotes` 拆分文案；CLI/View 消费方按 `GateDetector.BlocksEdits` 适配。

**Tech Stack:** .NET 8 / xUnit (Fact/SkippableFact) / C# 12 / Avalonia headless tests。

**Spec:** `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`

## Global Constraints

- 中文回复；提交仅用 env 身份（`GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com`），不改 git config。
- 不回改 golden 数字；标本不入 git；outputs/ 忽略；不新增敏感文件。
- 解码失败一律返回 null（fail-closed），不吞坏数据伪造几何；空文本保留记录但渲染跳过。
- 既有 Yellow/Red/Green 判据与文案（除标注类拆行与 Advisory 新文案）保持逐字不变。
- 标本测试用 `SkippableFact` + `TarchSpecimens`，夹具缺失跳过；在场必绿。
- 所有新测试先用 `TchTestBitWriter` 合成负载钉结构，真实样本地断言表见 spec §2.1。

---

### Task 1: Core `TchTextDecoder` + 单测

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchTextDecoder.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchTextDecoderTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record TchTextGeom(string Text, double X, double Y, double Height, double RotationRad);`
  - `public sealed record TchTextRecord(string Handle, string DxfClass, string? Layer, string? Space, string Text, double X, double Y, double Height, double RotationRad);`
  - `public static TchTextGeom? TchTextDecoder.Decode(byte[]? main, byte[]? textStream);`
- Consumes: `TchBitReader`, `TchTextCodec.DecodeByteString`, `TchEncDim2Decoder.Keys/Dec`（internal 同程序集）。

**Steps:**
- [x] Step 1: 写失败测试（V5 内联、V6 内联空 XDataMap、V6 文本流容器、V8 加密路含 `(Y,Z,X)`、截断/未知 XDataMap 类型返回 null、空文本返回 `Text=""`）。
- [x] Step 2: 实现 `TchTextDecoder`（按 spec §2.1/§3.1；`ver<7` 旧路 + `ver>=9` 新路，`ver 7..8` 返回 null）。
- [x] Step 3: `dotnet test tests/CadAgent.Core.Tests --filter TchTextDecoderTests` 绿。
- [x] Step 4: 提交 `feat(tarch): TCH_TEXT 三容器结构化解码器`。

### Task 2: Overlay / 侧车 / 矩阵 / 会话重建

**Files:**
- Modify: `src/CadAgent.Data/Tarch/TchOverlay.cs`, `TchOverlayDecoder.cs`, `TchOverlayStore.cs`, `TchSessionSupportMatrix.cs`, `src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`, `src/CadAgent.Data/DrawingSession.cs`
- Test: `tests/CadAgent.Data.Tests/Tarch/TchOverlayDecoderTests.cs`, `TchOverlayStoreTests.cs`, `TchSessionSupportMatrixTests.cs`, `tests/CadAgent.Core.Tests/Tarch/TchSupportMatrixTests.cs`, `TchOverlaySourceRebuildTests.cs`, 新增 `TchTextSpecimenTests.cs`

**Interfaces:**
- Consumes: Task 1 `TchTextDecoder.Decode`, `TchTextRecord`。
- Produces: `TchOverlay.Texts`（init，default 空）；`TchOverlay.IsEmpty` 含 Texts；sidecar `texts`；`TchSupportMatrix` 含 `TCH_TEXT`；会话矩阵含 Texts。

**Steps:**
- [x] Step 1: 补/写测试：解码 TCH_TEXT → Texts；侧车往返与坏元素 fail-closed、旧 sidecar（缺 texts）兼容；会话矩阵点亮 TCH_TEXT（overlay 空不点亮）；静态矩阵含 TCH_TEXT；working 旧侧车无 texts 且 census 含 TCH_TEXT → 源重建；5 标本解出计数与 §2.1 样本表（SkippableFact）。
- [x] Step 2: 实现上述修改。
- [x] Step 3: 相关测试绿。
- [x] Step 4: 提交 `feat(tarch): TCH_TEXT 入 overlay/侧车/支持矩阵`。

### Task 3: 渲染图元（View）

**Files:**
- Modify: `src/CadAgent.View/Rendering/TchRenderItems.cs`
- Test: `tests/CadAgent.View.Tests/TchRenderItemsTests.cs`, `tests/CadAgent.View.Tests/TchSupportMatrixLightUpTests.cs`

**Interfaces:**
- Consumes: `TchOverlay.Texts`。
- Produces: `RenderKind.Text` 图元 `tch:{handle}:t`，Locked=true，TextHeight/ RotationDeg/层色按 spec §3.3。

**Steps:**
- [x] Step 1: 写测试：文本图元生成（位置/文本/字高/旋转度/层色/Locked）；空文本与 `Space != null` 跳过；`EditRouting.Route` 对 `tch:` 文本句柄返回 Locked；elec-01 e2e 文本图元数 = 47（非空）+ 240 行 arch-s1 可抽样断言。
- [x] Step 2: 实现 `TchRenderItems` 文本分支。
- [x] Step 3: View 相关测试绿。
- [x] Step 4: 提交 `feat(view): TCH_TEXT 文本图元渲染（只读）`。

### Task 4: 闸口细化（Advisory + 标注类清单 + 文案）

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchClassNature.cs`
- Modify: `src/CadAgent.Data/GateDetector.cs`, `src/CadAgent.Cli/CommandRouter.cs`（`GateRefusesRun`、`Intake` exit）、`src/CadAgent.View/ViewModels/EditViewModel.cs`, `src/CadAgent.View/ViewModels/SupportMatrixNotes.cs`, `src/CadAgent.View/VisionScanMode.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchClassNatureTests.cs`（新）、`tests/CadAgent.Data.Tests/GateDetectorTests.cs`、`tests/CadAgent.Cli.Tests/GatePolicyTests.cs` + `UnparsedGateCliTests.cs`（Advisory）、`tests/CadAgent.View.Tests/SupportMatrixNotesTests.cs`、`EditViewModelTests.cs`、`VisionScanModeTests.cs`、`UnparsedStateNoteHeadlessTests.cs`、`TchSupportMatrixLightUpTests.cs`（文案/拆分同步）

**Interfaces:**
- Produces: `TchClassNature.IsAnnotationOnly(string?)`；`GateLevel.Advisory`；`GateDetector.AdvisoryGuidance`；`GateDetector.BlocksEdits(GateReport)`；`SupportMatrixNotes.Build` 三行拆分。

**Steps:**
- [x] Step 1: 写测试（决策表：Green/Advisory/Yellow/Red 四态、混合标注+几何→Yellow、纯标注无原生实体→Red、Advisory 放行编辑且 Warning 含警示、CLI intake exit 0、SupportMatrixNotes 新文案、标注清单默认阻断未知类）。
- [x] Step 2: 实现并同步既有断言（原「未解析天正对象」文案在测试中的期望更新为新两行口径）。
- [x] Step 3: Data/Cli/View 相关测试绿。
- [x] Step 4: 提交 `feat(gate): 闸口细化——纯标注未解析仅警示（Advisory），几何未解析仍阻断`。

### Task 5: 全量门禁 + 文档收口

**Files:**
- Modify: `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`（回填 closure 实测）
- Modify: `docs/superpowers/plans/2026-12-26-tch-remaining-classes.md`（勾选）

**Steps:**
- [x] Step 1: 删除临时探针测试（`TmpTextProbeTests.cs`/`TmpTextProtoTests.cs`），确认工作区无遗留临时文件。
- [x] Step 2: 跑 solution 全量测试（与 PR #67 同门禁口径），记录通过/失败/跳过数。
- [x] Step 3: 回填 spec closure + 提交 `docs(tarch): TCH 剩余类 Batch 1 收口实测`。
- [x] Step 4: 推送分支、创建 PR（独立新 PR，不堆叠）。
