# TCH_HANDRAIL（TDbHandRail）解码与点亮 · Task 1 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 从真实标本解出独立栏杆 `TCH_HANDRAIL`（arch-s1 4 + arch-s3 26 = 30），接入 overlay/侧车/会话矩阵/View 与静态支持矩阵（24 → 25），fail-closed 分支配负向用例。

**Architecture:** Core 新增 `TchHandRailDecoder`（legacy ver5/6 own2 直读 + stream ver10/11 own3 文本流加密标量）→ `TchOverlay.Handrails` / `TchOverlayDecoder` 分支 / 侧车加性 `handrails` → `TchSessionSupportMatrix` + `TchRenderItems` → `TchSupportMatrix` 点亮 + 标本/合成测试。

**Tech Stack:** .NET 8 / C#、xUnit、ACadSharp、Ghidra 12.1.4 + REA 6.7.0（只读逆向）。

**Spec:** `docs/superpowers/specs/2026-12-31-tch-handrail-design.md`

## Global Constraints

- 只读逆向：目标 `C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（SHA `0983e339…`），不改 REA 脚本/JDK/jadx/rea.mjs，不 `rea mcp add`。
- 不伪造几何/文本：3D、运行期关联楼梯裁剪、闭合栏杆、`+0x208`/`+0x1f8` 语义继续披露或 fail-closed。
- fail-closed：未知 ver/polyOwn/own/own18/style/polyFlag/alignment/flags/width/顶点数/截断均返回 null，且每分支有负向用例。
- 标本与 `outputs/` 不入库；变更 `.cs/.md` 统一 LF；`git diff --check` 通过。
- 提交身份用环境变量 Fake-msn，不改 git config；push/PR/合并需用户逐次授权。
- 每次任务收尾：`dotnet test CadAgent.sln -v minimal` 全绿并把数字写进 spec §8 closure。

---

### Task 1: `TCH_HANDRAIL` 解码与点亮

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchHandRailDecoder.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`（24 → 25）
- Modify: `src/CadAgent.Data/Tarch/TchOverlay.cs` / `TchOverlayDecoder.cs` / `TchOverlayStore.cs` / `TchSessionSupportMatrix.cs`
- Modify: `src/CadAgent.View/Rendering/TchRenderItems.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchHandRailDecoderTests.cs`、`tests/CadAgent.Core.Tests/Tarch/TchSupportMatrixTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchHandRailSpecimenTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchOverlayStoreTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchSessionSupportMatrixTests.cs`、`tests/CadAgent.View.Tests/TchRenderItemsTests.cs`

**Interfaces:**
- Consumes: `TchPayloadCodec`（entity fields / 字符串 / Point3d）、`TchEncDim2Decoder.Keys/Dec`、`TchSymbWithTextCodec.DecNext`、`TchPointScan.TessellateOutline`、`TchOverlayDecoder` 既有 `isXxx` 分支模板、`TchGeomRecord`/`TchGeomPolyline`。
- Produces: `TchHandRailGeom`（`PathPolylines`/`SidePolylines`/`SideSegments`）、`TchOverlay.Handrails`。

- [x] **Step 1**: 写合成测试（先红）：最小/截断/非法载荷 → 解码 null；legacy/stream 正向几何。
- [x] **Step 2**: REA 只读解 `TDbHandRail::dwgInFields @0x1c3e4e30`、ctor `@0x1c3e0760`、`TDbPolyPathEnt::dwgInFields @0x1c300840`、`GetBaseline2d @0x1c3e28b0`（阈值 `0x1ca9cad0`=0.001）、`GetSidePoly2d @0x1c3e40e0`、`TGGeDirectionCurve::Offset @0x1c48cdc0`、`ExplodeOrDraw2d @0x1c3e1f40`，写入 spec §2。
- [x] **Step 3**: 实现解码 + overlay/侧车/矩阵/渲染接线；fail-closed（未知 ver/polyOwn/own/own18/style/polyFlag/alignment/flags/width/顶点数/非有限/闭合/末 bulge）返回 null 并配负向用例。
- [x] **Step 4**: 标本测试：s1 4/4、s3 26/26 解出；支持矩阵 24→25 与计数测试同步；零分母标本无产物。
- [x] **Step 5**: 全量门禁 + `git diff --check` + 提交；派独立审查（fail-closed 核对）。
