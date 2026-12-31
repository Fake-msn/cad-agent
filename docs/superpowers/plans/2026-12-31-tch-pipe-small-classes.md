# TCH_PIPEVALVE / TCH_FLANGE / TCH_DOUBLELINEPIPE 解码与点亮 · Task 4b 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task.

**Goal:** 从真实标本解出管线族剩余三类 `TCH_PIPEVALVE`（arch-s3 4）、`TCH_FLANGE`（arch-s3 4）、`TCH_DOUBLELINEPIPE`（arch-s3 2），接入 overlay/侧车/会话矩阵/View 与静态支持矩阵（29 → 32），fail-closed 分支配负向用例。

**Architecture:** Core 新增三个 legacy ver5 解码器（`TchPipeValveDecoder` → 插入定位点；`TchFlangeDecoder` → terminal 定位点；`TchDoubleLinePipeDecoder` → 中心线 + ±Width/2 双线）→ `TchOverlay.PipeValves/Flanges/DoubleLinePipes` / `TchOverlayDecoder` 分支 / 侧车加性三字段 → `TchSessionSupportMatrix` + `TchRenderItems` → `TchSupportMatrix` 点亮 + 标本/合成测试。

**Tech Stack:** .NET 8 / C#、xUnit、ACadSharp、Ghidra 12.1.4 + REA（只读逆向）。

**Spec:** `docs/superpowers/specs/2026-12-31-tch-pipe-small-classes-design.md`

## Global Constraints

- 只读逆向：`C:\Tangent\TArchT20V10\sys22x64\tch_pipewire.arx`（SHA `9c76830b…`）+ `sys22x64\tch_kernal.arx`（SHA `0983e339…`，`TEntityBase::DwgInFields @0x1c49bf40` / `TGGeDirectionCurve::Offset @0x1c48cdc0`）；不改 REA 脚本/JDK/jadx/rea.mjs，不 `rea mcp add`。
- 不伪造几何/文本：阀门块引用、法兰 terminal 线、双线管断管缺口/竖直管/标签/3D、运行期 PS 配置宽度继续披露或 fail-closed。
- fail-closed：未知 ver/attachVer/valveVer/nodeVer/ifVer/ownVer/flangeVer/doubleVer/list/type/枚举/非有限/负值/竖直/零长/非零 bulge/裁剪分支/未知句柄 code 均返回 null，每分支有负向用例。
- 标本与 `outputs/` 不入库；变更 `.cs/.md` 统一 LF；`git diff --check` 通过。
- 提交身份用环境变量 Fake-msn，不改 git config；push/PR/合并需用户逐次授权。
- 每次任务收尾：`dotnet test CadAgent.sln -v minimal` 全绿并把数字写进 spec §8 closure。
- 本 dispatch（4b）只做 `TCH_PIPEVALVE` + `TCH_FLANGE` + `TCH_DOUBLELINEPIPE`；不改 `TCH_PIPE`/`TCH_PIPEFITTING` 解码器。

---

### Task 4b: `TCH_PIPEVALVE` + `TCH_FLANGE` + `TCH_DOUBLELINEPIPE` 解码与点亮

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchPipeValveDecoder.cs`、`TchFlangeDecoder.cs`、`TchDoubleLinePipeDecoder.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`（29 → 32）
- Modify: `src/CadAgent.Data/Tarch/TchOverlay.cs` / `TchOverlayDecoder.cs` / `TchOverlayStore.cs` / `TchSessionSupportMatrix.cs`
- Modify: `src/CadAgent.View/Rendering/TchRenderItems.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchPipeValveDecoderTests.cs`、`TchFlangeDecoderTests.cs`、`TchDoubleLinePipeDecoderTests.cs`、`TchSupportMatrixTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchPipeValveSpecimenTests.cs`、`TchFlangeSpecimenTests.cs`、`TchDoubleLinePipeSpecimenTests.cs`、`TchOverlayStoreTests.cs`、`TchSessionSupportMatrixTests.cs`、`tests/CadAgent.View.Tests/TchRenderItemsTests.cs`

**Interfaces:**
- Consumes: `TchPayloadCodec`、`TchBitReader`、`TchHandleReader`、`TchOverlayDecoder` 既有分支模板、`TchGeomRecord`/`TchGeomPolyline`。
- Produces: `TchPipeValveGeom.LocationMarker`、`TchFlangeGeom.LocationMarker`、`TchDoubleLinePipeGeom.Centerline/SideLineA/SideLineB`、`TchOverlay.PipeValves`/`Flanges`/`DoubleLinePipes`。

- [x] **Step 1**: 写合成测试（先红）：最小/截断/非法载荷 → 解码 null；正向字段/定位点/双线几何与负向全分支。
- [x] **Step 2**: REA 只读解 `TDbPipeValve::dwgInFields @0x1c0dcf20`、`TDbPipeAttachment::dwgInFields @0x1c009770`、`TDbFlangeFitting::dwgInFields @0x1c068410`、`TDbDoubleLinePipe::dwgInFields @0x1c01f130`、`TDbDoubleLinePipe::ExplodeOrDraw2d @0x1c0196b0`、`GetHideCurve/GetBrokenCurves/GetShowWidth`、`TDbFlangeFitting::DrawTerminal @0x1c062370`、`TDbPipeValve::ExplodeOrDraw2d @0x1c0d9d00` 及 `TGGeDirectionCurve::Offset @0x1c48cdc0`，写入 spec §2。
- [x] **Step 3**: 实现解码 + overlay/侧车/矩阵/渲染接线；fail-closed 分支返回 null 并配负向用例。
- [x] **Step 4**: 标本测试：arch-s3 4/4、4/4、2/2 解出；支持矩阵 29→32 与计数测试同步；零分母 4 标本无产物。
- [x] **Step 5**: 全量门禁 + `git diff --check` + 提交；派独立审查（fail-closed 核对）。
