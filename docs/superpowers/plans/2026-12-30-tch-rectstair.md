# TCH_RECTSTAIR 解码与几何点亮 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 完成 TCH_RECTSTAIR（TDbRectStair / TDbPolyPathEnt 派生）两容器字段解码、ExplodeTo 两跑直线楼梯与平台轮廓几何重建、overlay/侧车/矩阵/渲染接线与 17/17 标准标本断言。

**Architecture:** Core 新增 `TchRectStairDecoder`，复用 `TchLineStairDecoder.Build` 生成子跑 2DFlag 1/2/3 几何；Data 增 `TchOverlay.RectStairs` 与侧车字段；View 注入折线；静态矩阵 23→24。

**Tech Stack:** C# .NET 8, xUnit, ACadSharp fork, TchBitReader/TchPayloadCodec/TchEncDim2Decoder, REA/Ghidra 只读。

**Spec:** `docs/superpowers/specs/2026-12-30-tch-rectstair-design.md`

## Global Constraints

- 所有工作仅在 worktree `E:\随机任务 ·Qoder·\.superpowers\worktrees\feat-tch-opening`（分支 `feat/tch-opening`）。
- 标本与 `outputs/` 不入库；不改既有 golden 数字；不伪造几何；无法确定时 fail-closed；残余须披露。
- 提交仅本地，不 push/PR/合并（需用户逐次授权）；提交使用 Fake-msn 环境变量身份。
- 临时探针提交前删除；变更 `.cs/.md` 统一 LF，`git diff --check` 通过。
- 所有用户可见回复用中文，给可执行动作与实测证据。

---

### Task 1: RE 核对与新标本字段侦察

**Files:**
- Read: `C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（REA/Ghidra 只读）
- Read: `outputs/rect-all-fields.txt` / `outputs/rect_explode_to.c` / `outputs/rect_explode.c`（不入库）

- [x] **Step 1:** 核对 `TDbPolyPathEnt::dwgInFields`、`TDbRectStair::dwgInFields` 两容器字段序与 own 闸。
- [x] **Step 2:** 核对 `ExplodeTo` 两跑 `TDbLineStair` 字段/原点/旋转/2DFlag、平台矩形、`GetSlabSize1/2`、`GetSectStairPos`/`CalSectPos`、`GetStairWidth2` XData 覆盖。
- [x] **Step 3:** 等距扫描 s1 9 + s3 8 标本（fields/own/kind/startSide/alignment/flags 分布：17/17、flags 0x60605、alignment 2、kind 0×12/1×2/2×3）。

### Task 2: Core 解码与几何

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchRectStairDecoder.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchLineStairDecoder.cs`（Build internal）
- Create: `tests/CadAgent.Core.Tests/Tarch/TchRectStairDecoderTests.cs`

- [x] **Step 1:** 实现 legacy ver5（polyOwn2/rectOwn4）与 V10 流（polyOwn3/rectOwn7）字段解码，含 XData `T20V7d2` 捕获、flags/alignment/own fail-closed。
- [x] **Step 2:** 实现 `Build`：两跑 `TchLineStairDecoder.Build`（2DFlag 1/2/3、breakStart/End、kind/startSide 原点） + 平台矩形轮廓（面积>0 反转）。
- [x] **Step 3:** 新增 5 例 Core 测试（legacy、stream 对照、kind1/2 段数、非法 fail-closed），全部通过。

### Task 3: Data/View 接线与矩阵点亮

**Files:**
- Modify: `src/CadAgent.Data/Tarch/TchOverlay.cs`、`TchOverlayDecoder.cs`、`TchOverlayStore.cs`、`TchSessionSupportMatrix.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`、`tests/CadAgent.Core.Tests/Tarch/TchSupportMatrixTests.cs`
- Modify: `src/CadAgent.View/Rendering/TchRenderItems.cs`
- Create: `tests/CadAgent.Data.Tests/Tarch/TchRectStairSpecimenTests.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchOverlayStoreTests.cs`、`TchSessionSupportMatrixTests.cs`、`tests/CadAgent.View.Tests/TchRenderItemsTests.cs`

- [x] **Step 1:** Overlay/Decoder/Store/SessionMatrix/Render 接线 `RectStairs`；静态矩阵 23→24。
- [x] **Step 2:** 新增 Data 标本 3 例（s1 9/9、s3 8/8、零分母）、store/session/view 各 1 例。
- [x] **Step 3:** 相关测试全过（Core 42、Data 5 目标、View 1 目标）。

### Task 4: 文档、全量门禁与本地提交

**Files:**
- Create: `docs/superpowers/specs/2026-12-30-tch-rectstair-design.md`
- Create: `docs/superpowers/plans/2026-12-30-tch-rectstair.md`
- Modify: `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`

- [x] **Step 1:** 编写 Batch 24 spec/plan，父 spec 增 Batch 24 行并披露残余（内部栏杆/箭头符号未重建、非 0x60605/ascent/arc/outRail/侧梁/双 eva 等 fail-closed）。
- [x] **Step 2:** 全量门禁 5240 通过 / 0 失败 / 47 跳过；回填 closure 数字；删除临时探针；规范 LF。
- [x] **Step 3:** 核对 `git status`/`git diff --check` 后使用 Fake-msn 环境变量身份本地提交。
