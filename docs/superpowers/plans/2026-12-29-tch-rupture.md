# TCH_RUPTURE 解码与点亮 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 完成 TCH_RUPTURE（TDbSymbRupture 折断符号）的 legacy/stream 解码、原生 6 点锯齿/短段直线几何重建、overlay/矩阵/侧车/渲染接线与 5 标本 74/74 断言。

**Architecture:** Core 新增 `TchRuptureDecoder`（纯函数）；Data 接入 `TchOverlay.Ruptures` 与侧车/会话矩阵；View 渲染开放折线；Core 支持矩阵点亮 20→21。

**Tech Stack:** C# .NET 8, xUnit, ACadSharp fork, TchBitReader/TchPayloadCodec/TchEncDim2Decoder, Avalonia View。

**Spec:** `docs/superpowers/specs/2026-12-29-tch-rupture-design.md`

## Global Constraints

- 所有工作仅在 worktree `E:\随机任务 ·Qoder·\.superpowers\worktrees\feat-tch-opening`（分支 `feat/tch-opening`）。
- 标本与 `outputs/` 不入库；不改既有 golden 数字；不伪造几何；无法确定时 fail-closed。
- 提交仅本地，不 push/PR/合并（需用户逐次授权）；提交使用 Fake-msn 环境变量身份。
- 临时探针测试提交前删除；变更的 `.cs/.md` 统一 LF，`git diff --check` 通过。
- 所有用户可见回复用中文，给可执行动作与实测证据。

---

### Task 1: RE 核对与标本分母探查

**Files:**
- Read: `C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（REA/Ghidra 只读）
- Temp probe: `tests/CadAgent.Core.Tests/Tarch/TmpRuptureProbeTests.cs`（提交前删）

- [x] **Step 1:** 定位 `TDbSymbRupture::dwgInFields` @0x1c379fd0、`TDbCurveEntity::dwgInFields` @0x1c4a2f40、`ExplodeOrDraw2d` @0x1c34df90、`FUN_1c35aa00`、Point2d/uchar `TDReadItem`，确认字段与几何公式。
- [x] **Step 2:** 探查 5 标本 TCH_RUPTURE 载荷：arch-s1 62 条（ver10/v18=0x11/layout0/own2/own18=0x11/scale50/count1）、arch-s3 12 条（ver5/own1/scale 100/150/200/count1，2 条块内），其余 0。
- [x] **Step 3:** 确认真实坐标 raw double 读取与文本流加密 count 解析 74/74 成功。

### Task 2: Core 解码器与几何重建

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchRuptureDecoder.cs`
- Create: `tests/CadAgent.Core.Tests/Tarch/TchRuptureDecoderTests.cs`

**Interfaces:**
- Produces: `TchRuptureGeom(Version, OwnVersion, StartX, StartY, EndX, EndY, Scale, RuptureNum, Segments)`；`TchRuptureDecoder.Decode(byte[]? main, byte[]? textStream) : TchRuptureGeom?`。

- [x] **Step 1:** 实现 legacy ver2..6 own<2 与 stream ver10/11 own<2/own=2 解析（TEntityBase 头/tbf偏移/fields/XData/GUID/layout、TEntityBase+0x120 校验、raw 4 doubles、count 加密串）。
- [x] **Step 2:** 实现 `BuildSegment`：2.25×scale 块长、2.1×scale 齿高、20°/10°/70°/80° 常量、6 点折线或短段 2 点直线；多段等分循环。
- [x] **Step 3:** 新增 9 例测试（真实样本数值、多段、短段、双钥匙、指向计数、fail-closed）并运行全过。

### Task 3: Data/View 接线与矩阵点亮

**Files:**
- Modify: `src/CadAgent.Data/Tarch/TchOverlay.cs`
- Modify: `src/CadAgent.Data/Tarch/TchOverlayDecoder.cs`
- Modify: `src/CadAgent.Data/Tarch/TchOverlayStore.cs`
- Modify: `src/CadAgent.Data/Tarch/TchSessionSupportMatrix.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`
- Modify: `src/CadAgent.View/Rendering/TchRenderItems.cs`
- Modify: `tests/CadAgent.Core.Tests/Tarch/TchSupportMatrixTests.cs`
- Create: `tests/CadAgent.Data.Tests/Tarch/TchRuptureSpecimenTests.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchSyntheticPayloads.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchOverlayDecoderTests.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchOverlayStoreTests.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchSessionSupportMatrixTests.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchOverlaySourceRebuildTests.cs`
- Modify: `tests/CadAgent.View.Tests/TchRenderItemsTests.cs`

- [x] **Step 1:** `TchOverlay.Ruptures` + 解码分支（每段开放折线）+ 侧车加性 `ruptures` + 会话矩阵产物 + 静态矩阵 20→21。
- [x] **Step 2:** `TchRenderItems` 注入 Ruptures；新增 View 渲染测试（多段索引/跳过块内与短点）。
- [x] **Step 3:** 新增标本 3 例、合成 overlay 1 例、store 2 例、session 1 例、source rebuild 1 例；相关 Data/View/Core 测试全过。

### Task 4: 文档、全量门禁与本地提交

**Files:**
- Create: `docs/superpowers/specs/2026-12-29-tch-rupture-design.md`
- Create: `docs/superpowers/plans/2026-12-29-tch-rupture.md`
- Modify: `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchSpaceDecoder.cs`（CS8603 可空标注修复）

- [x] **Step 1:** 编写 Batch 20 spec/plan，父 spec 增 Batch 20 行；修复 Batch 19 `TchSpaceDecoder.Build` 返回类型可空标注。
- [x] **Step 2:** 删除两个临时探针测试；规范 LF；运行全量门禁并记录结果。
- [x] **Step 3:** 核对 `git status`/`git diff --check` 后使用 Fake-msn 环境变量身份本地提交。
