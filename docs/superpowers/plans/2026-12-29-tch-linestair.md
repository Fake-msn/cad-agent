# TCH_LINESTAIR 解码与几何点亮 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 完成 TCH_LINESTAIR（TDbLineStair / 父类 TDbStair::ExplodeOrDraw2d）两容器字段解码、侧边/踏步/折断符号几何重建、overlay/矩阵/侧车/渲染接线与 53/53 标本断言。

**Architecture:** Core 新增 `TchLineStairDecoder`；`TchGlobalConfig` 增 TDbConfig +0x4c flags；Data 接入 `TchOverlay.LineStairs`；View 渲染开放折线；静态矩阵 22→23。

**Tech Stack:** C# .NET 8, xUnit, ACadSharp fork, TchBitReader/TchPayloadCodec/TchEncDim2Decoder, Avalonia View。

**Spec:** `docs/superpowers/specs/2026-12-29-tch-linestair-design.md`

## Global Constraints

- 所有工作仅在 worktree `E:\随机任务 ·Qoder·\.superpowers\worktrees\feat-tch-opening`（分支 `feat/tch-opening`）。
- 标本与 `outputs/` 不入库；不改既有 golden 数字；不伪造几何；无法确定时 fail-closed。
- 提交仅本地，不 push/PR/合并（需用户逐次授权）；提交使用 Fake-msn 环境变量身份。
- 临时探针测试提交前删除；变更的 `.cs/.md` 统一 LF，`git diff --check` 通过。
- 所有用户可见回复用中文，给可执行动作与实测证据。

---

### Task 1: RE 核对（TDbStair / TDbLineStair / ExplodeOrDraw2d / GetSectionPoly / PolyClip）

**Files:**
- Read: `C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（REA/Ghidra 只读）
- Temp probe: `tests/CadAgent.Core.Tests/Tarch/TmpLineStairProbeTests.cs`（提交前删）

- [x] **Step 1:** 核对 `TDbLineStair::dwgInFields` @0x1c43e0e0 / `TDbStair::dwgInFields` @0x1c43e260 字段顺序与两容器分支。
- [x] **Step 2:** 核对 `GetSideCurve2d` @0x1c43a7d0、`GetStairLength` @0x1c43aa30、`GetL2` @0x1c42a5d0、`IsAscent`/`HasSlant`/`ShowArrow`/`GetSideBeam`。
- [x] **Step 3:** 拉取并分析 `TDbStair::ExplodeOrDraw2d` @0x1c434e20（8787B/369 blocks）、`GetSectionPoly` @0x1c4399a0（含汇编与常量 50/270/115°/-75°）、`TchExport2::PolyClip` @0x1c4d6bc0 与 `FUN_1c095b80` 点分类；实探 53 条标本（s1 8 stream / s3 45 legacy）字段与 2DFlag 分布。

### Task 2: Core 解码与几何

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchLineStairDecoder.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchConfigDecoder.cs`（ConfigFlags +0x4c / SingleSectionControl）
- Create: `tests/CadAgent.Core.Tests/Tarch/TchLineStairDecoderTests.cs`

- [x] **Step 1:** 实现 legacy own3/subOwn2 与 stream own4/subOwn3 字段解码（含加密串钥匙、主流 Point3d (a,b,c)→(c,a,b)、(Y,Z,X) 映射）。
- [x] **Step 2:** 实现 `Build`：GetSideCurve2d 双侧边 + 踏步线（2DFlag1）；2DFlag3 的 GetSectionPoly 参数列表 + 10 点多边形 + 直线段裁剪外部段 + 7 条折断线。
- [x] **Step 3:** `TchGlobalConfig.ConfigFlags` 解析与 `SingleSectionControl` 属性；新增 5 例测试（2DFlag1、2DFlag3、ascent、stream/legacy 一致、fail-closed）全过；标本实跑 53/53 解码。

### Task 3: Data/View 接线与矩阵点亮

**Files:**
- Modify: `src/CadAgent.Data/Tarch/TchOverlay.cs`
- Modify: `src/CadAgent.Data/Tarch/TchOverlayDecoder.cs`
- Modify: `src/CadAgent.Data/Tarch/TchOverlayStore.cs`
- Modify: `src/CadAgent.Data/Tarch/TchSessionSupportMatrix.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`
- Modify: `src/CadAgent.View/Rendering/TchRenderItems.cs`
- Modify: `tests/CadAgent.Core.Tests/Tarch/TchSupportMatrixTests.cs`
- Create: `tests/CadAgent.Data.Tests/Tarch/TchLineStairSpecimenTests.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchSyntheticPayloads.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchOverlayDecoderTests.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchOverlayStoreTests.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchSessionSupportMatrixTests.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchOverlaySourceRebuildTests.cs`
- Modify: `tests/CadAgent.View.Tests/TchRenderItemsTests.cs`

- [x] **Step 1:** `TchOverlay.LineStairs` + 解码分支（config 透传）+ 侧车 `lineStairs` + 会话矩阵 + 静态矩阵 22→23。
- [x] **Step 2:** View 注入 LineStairs；新增渲染测试。
- [x] **Step 3:** 新增标本 3 例、合成 overlay 1 例、store 2 例、session 1 例、rebuild 1 例；相关测试全过。

### Task 4: 文档、全量门禁与本地提交

**Files:**
- Create: `docs/superpowers/specs/2026-12-29-tch-linestair-design.md`
- Create: `docs/superpowers/plans/2026-12-29-tch-linestair.md`
- Modify: `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`

- [x] **Step 1:** 编写 Batch 22 spec/plan，父 spec 增 Batch 22 行，披露残余（侧梁/箭头/手孔/XData/2DFlag 2·4/SingleSection 分支）。
- [x] **Step 2:** 删除临时探针测试；规范 LF；运行全量门禁并记录结果。
- [x] **Step 3:** 核对 `git status`/`git diff --check` 后使用 Fake-msn 环境变量身份本地提交。
