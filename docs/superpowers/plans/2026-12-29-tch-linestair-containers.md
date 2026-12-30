# TCH_LINESTAIR 容器与剖切分支补齐 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 用新标本补齐 TCH_LINESTAIR 的 legacy ver8 扩展容器、ver9 mode0x10 文本流容器、legacy tbf 非零指针计数与 2DFlag=2/4 分支，保持原有 fail-closed 边界。

**Architecture:** 全部改动集中在 Core `TchLineStairDecoder`（容器分派/解析 + BuildSection/ClipClassify 输出 2/4 裁剪段与 5 条剖切线）；Data/View/侧车与矩阵不受影响。

**Tech Stack:** C# .NET 8, xUnit, ACadSharp fork, TchBitReader/TchPayloadCodec, REA/Ghidra 只读。

**Spec:** `docs/superpowers/specs/2026-12-29-tch-linestair-containers-design.md`

## Global Constraints

- 所有工作仅在 worktree `E:\随机任务 ·Qoder·\.superpowers\worktrees\feat-tch-opening`（分支 `feat/tch-opening`）。
- 标本与 `outputs/` 不入库；不改既有 golden 数字；不伪造几何；无法确定时 fail-closed。
- 提交仅本地，不 push/PR/合并；提交使用 Fake-msn 环境变量身份。
- 临时探针提交前删除；变更 `.cs/.md` 统一 LF，`git diff --check` 通过。
- 所有用户可见回复用中文，给可执行动作与实测证据。

---

### Task 1: 新标本侦察与 RE 核对

**Files:**
- Read: `outputs/specimens/tch-extra/*.dwg`（不入库）
- Read: `outputs/tdbstair_explode.c` / `outputs/tdbstair_sectionpoly.c`（REA/Ghidra 只读产物）

- [x] **Step 1:** 扫描 `tch-extra` 6 文件：ver8/ver9 容器字段、legacy tbf 非零计数、2DFlag=2/4 真实样本、`elec-notext` 8 条 noText 分母。
- [x] **Step 2:** 核对 `GetSectionPoly` `param_3` 6 点与 ExplodeOrDraw2d branch2/4 多边形顶点/输出顺序/5 条线；核对 ver9 mode0x10 无修剪解密与 Origin 直序。

### Task 2: Core 解码与几何补齐

**Files:**
- Modify: `src/CadAgent.Core/Cad/Tarch/TchLineStairDecoder.cs`
- Modify: `tests/CadAgent.Core.Tests/Tarch/TchLineStairDecoderTests.cs`

- [x] **Step 1:** `Decode` 分派 ver<=8 / 9 / 10·11；legacy 放行 tbf 非零计数、ver>7 读内联 GUID。
- [x] **Step 2:** 实现 `DecodeVer9`（mode0x10、DecMode10、9+4 标量、Origin 直序）与有限性/整数校验。
- [x] **Step 3:** `BuildSection` 增 P3/Polygon2/Polygon4；`Build` 支持 2DFlag 2/4（ClipClassify inside+boundary + Param3Lines 5 线）；2DFlag 4 真实样本确认原生 branch4 反向多边形。
- [x] **Step 4:** 新增 5 例 Core 测试（legacy tbf 非零、ver8、ver9、2DFlag2、2DFlag4）并更新 fail-closed 用例；10/10 通过。

### Task 3: 真实标本实跑、文档与本地提交

**Files:**
- Create: `docs/superpowers/specs/2026-12-29-tch-linestair-containers-design.md`
- Create: `docs/superpowers/plans/2026-12-29-tch-linestair-containers.md`
- Modify: `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`

- [x] **Step 1:** 临时探针扫描 `tch-extra` 6 文件并写 `outputs/batch23-extra-stair-evidence.txt`；确认 65/65 可读解出、段有限、overlay 一致；临时探针删除。
- [x] **Step 2:** 编写 Batch 23 spec/plan，父 spec 增 Batch 23 行并披露残余（elec-notext noText、own/subOwn 未观测分支等）。
- [x] **Step 3:** 全量门禁 5228 通过 / 0 失败 / 47 跳过；回填 closure；核对 `git status`/`git diff --check` 后使用 Fake-msn 环境变量身份本地提交。
