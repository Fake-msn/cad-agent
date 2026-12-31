# TCH_PIPE（TDbPipe）与 TCH_PIPEFITTING（TDbPipeFitting）解码与点亮 · Task 4a 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 从真实标本解出给排水管线 `TCH_PIPE`（arch-s3 15）与 `TCH_PIPEFITTING`（arch-s3 35），接入 overlay/侧车/会话矩阵/View 与静态支持矩阵（27 → 29），fail-closed 分支配负向用例。

**Architecture:** Core 新增 `TchPipeDecoder`（legacy ver5 公共头 + `TDbPipePrototype`/`TDbPipe` 字段 → Start→End 水平直线中心线）与 `TchPipeFittingDecoder`（legacy ver5 公共头 + `TDbPipeNode`/`TPipeInterface`/`TDbPipeFitting` 字段 → 定位点标记）→ `TchOverlay.Pipes`/`PipeFittings` / `TchOverlayDecoder` 分支 / 侧车加性 `pipes`/`pipeFittings` → `TchSessionSupportMatrix` + `TchRenderItems` → `TchSupportMatrix` 点亮 + 标本/合成测试。

**Tech Stack:** .NET 8 / C#、xUnit、ACadSharp、Ghidra 12.1.4 + REA（只读逆向）。

**Spec:** `docs/superpowers/specs/2026-12-31-tch-pipe-pipefitting-design.md`

## Global Constraints

- 只读逆向：`C:\Tangent\TArchT20V10\sys22x64\tch_pipewire.arx`（SHA `9c76830b…`，`TDbPipe`/`TDbPipePrototype`/`TDbPipeNode`/`TDbPipeFitting`/`TPipeInterface`）+ `sys22x64\tch_kernal.arx`（SHA `0983e339…`，`TEntityBase::DwgInFields @0x1c49bf40`/`TDbCurveEntity @0x1c4a2f40`）；不改 REA 脚本/JDK/jadx/rea.mjs，不 `rea mcp add`。
- 不伪造几何/文本：弧管、竖直管、端点裁剪、spec-fitting 邻居、管件 `+0x150==1` 垂线、标签/流向箭头、3D、运行期线宽继续披露或 fail-closed。
- fail-closed：未知 ver/tbf/实体字段类型或计数/ownVer/pipeVer/nodeVer/ifVer/枚举/非有限/竖直/非零 bulge/非零裁剪/非零指针列表均返回 null，且每分支有负向用例。
- 标本与 `outputs/` 不入库；变更 `.cs/.md` 统一 LF；`git diff --check` 通过。
- 提交身份用环境变量 Fake-msn，不改 git config；push/PR/合并需用户逐次授权。
- 每次任务收尾：`dotnet test CadAgent.sln -v minimal` 全绿并把数字写进 spec §8 closure。
- 本 dispatch（4a）只做 `TCH_PIPE` + `TCH_PIPEFITTING`；`TCH_PIPEVALVE`/`TCH_FLANGE`/`TCH_DOUBLELINEPIPE` 留给 4b。

---

### Task 4a: `TCH_PIPE` + `TCH_PIPEFITTING` 解码与点亮

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchPipeDecoder.cs`、`src/CadAgent.Core/Cad/Tarch/TchPipeFittingDecoder.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`（27 → 29）
- Modify: `src/CadAgent.Data/Tarch/TchOverlay.cs` / `TchOverlayDecoder.cs` / `TchOverlayStore.cs` / `TchSessionSupportMatrix.cs`
- Modify: `src/CadAgent.View/Rendering/TchRenderItems.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchPipeDecoderTests.cs`、`tests/CadAgent.Core.Tests/Tarch/TchPipeFittingDecoderTests.cs`、`tests/CadAgent.Core.Tests/Tarch/TchSupportMatrixTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchPipeSpecimenTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchPipeFittingSpecimenTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchOverlayStoreTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchSessionSupportMatrixTests.cs`、`tests/CadAgent.View.Tests/TchRenderItemsTests.cs`

**Interfaces:**
- Consumes: `TchPayloadCodec`（ReadBitDouble/ReadEntityFields/ReadInlineAnsi/ReadUtf16String）、`TchBitReader`、`TchOverlayDecoder` 既有 `isXxx` 分支模板、`TchGeomRecord`/`TchGeomPolyline`。
- Produces: `TchPipeGeom.Centerline`（2 点）、`TchPipeFittingGeom.LocationMarker`（1 点）、`TchOverlay.Pipes`、`TchOverlay.PipeFittings`。

- [x] **Step 1**: 写合成测试（先红）：最小/截断/非法载荷 → 解码 null；正向字段、中心线/定位点与负向全分支。
- [x] **Step 2**: REA 只读解 `TDbPipe::dwgInFields @0x1c0ba580`/`TDbPipePrototype::dwgInFields @0x1c182350`/`TDbPipeNode::dwgInFields @0x1c178740`/`TPipeInterface::DwgInFields @0x1c177170`/`TDbPipeFitting::dwgInFields @0x1c0d2990` 及其 dwgOutFields 与 `GetHideCurve`/`DrawHorPipe2d`/`ExplodeOrDraw2d`，写入 spec §2。
- [x] **Step 3**: 实现解码 + overlay/侧车/矩阵/渲染接线；fail-closed 分支返回 null 并配负向用例。
- [x] **Step 4**: 标本测试：arch-s3 15/15、35/35 解出；支持矩阵 27→29 与计数测试同步；零分母 4 标本无产物。
- [x] **Step 5**: 全量门禁 + `git diff --check` + 提交；派独立审查（fail-closed 核对）。
