# TCH_EFITTING（TDbEFitting）解码与点亮 · Task 3 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 从真实标本解出电气附件 `TCH_EFITTING`（elec-tdbe-01 3 + elec-tdbe-02 16 = 19），接入 overlay/侧车/会话矩阵/View 与静态支持矩阵（26 → 27），fail-closed 分支配负向用例。

**Architecture:** Core 新增 `TchEFittingDecoder`（legacy ver6 公共头 + TDbInterfacesObj/TDbFittingBase/TDbEFitting 版本字段 + XDataMap → 按 FitSrv=CabFit/Runtime 2/5 重建弯头 7 段 / 三通 10 段轮廓）→ `TchOverlay.EFittings` / `TchOverlayDecoder` 分支 / 侧车加性 `eFittings` → `TchSessionSupportMatrix` + `TchRenderItems` → `TchSupportMatrix` 点亮 + 标本/合成测试。

**Tech Stack:** .NET 8 / C#、xUnit、ACadSharp、Ghidra 12.1.4 + REA（只读逆向）。

**Spec:** `docs/superpowers/specs/2026-12-31-tch-efitting-design.md`

## Global Constraints

- 只读逆向：`C:\Tangent\TArchT20V10\sys22x64\tch_pipebase.arx`（SHA `6be394e3…`，`TDbEFitting` 类实现）+ `sys22x64\tch_kernal.arx`（SHA `0983e339…`，`TEntityBase`/`TDbXDataMap`）；不改 REA 脚本/JDK/jadx/rea.mjs，不 `rea mcp add`。
- 不伪造几何/文本：非 XY 法向、其它 Elbow/Tee/Corner、中心线/隔板、3D、bTransFit 非 v1 继续披露或 fail-closed。
- fail-closed：未知 ver/tbf/ifVer/fittingVer/边数/软指针数/ownVer/非法 map 类型/坏字段/截断均返回 null，且每分支有负向用例。
- 标本与 `outputs/` 不入库；变更 `.cs/.md` 统一 LF；`git diff --check` 通过。
- 提交身份用环境变量 Fake-msn，不改 git config；push/PR/合并需用户逐次授权。
- 每次任务收尾：`dotnet test CadAgent.sln -v minimal` 全绿并把数字写进 spec §8 closure。

---

### Task 3: `TCH_EFITTING` 解码与点亮

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchEFittingDecoder.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`（26 → 27）
- Modify: `src/CadAgent.Data/Tarch/TchOverlay.cs` / `TchOverlayDecoder.cs` / `TchOverlayStore.cs` / `TchSessionSupportMatrix.cs`
- Modify: `src/CadAgent.View/Rendering/TchRenderItems.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchEFittingDecoderTests.cs`、`tests/CadAgent.Core.Tests/Tarch/TchSupportMatrixTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchEFittingSpecimenTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchOverlayStoreTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchSessionSupportMatrixTests.cs`、`tests/CadAgent.View.Tests/TchRenderItemsTests.cs`、`tests/CadAgent.View.Tests/TchSupportMatrixLightUpTests.cs`

**Interfaces:**
- Consumes: `TchPayloadCodec`（BitDouble/EntityFields/字符串）、`TchBitReader`、`TchOverlayDecoder` 既有 `isXxx` 分支模板、`TchGeomRecord`/`TchGeomPolyline`。
- Produces: `TchEFittingGeom`（`Edges` 7/10 段）、`TchOverlay.EFittings`。

- [x] **Step 1**: 写合成测试（先红）：最小/截断/非法载荷 → 解码 null；内联串/文本流正向几何与基线坐标。
- [x] **Step 2**: REA 只读解 `TDbEFitting::dwgInFields @0x1800303e0`、`TDbFittingBase @0x18003d0d0`、`TDbInterfacesObj @0x18006cee0`、`TDbEImpFittingCreatorService @0x180030900/0x180030a30`、`FUN_1800dc500`/`FUN_1800dc990`/`FUN_1800ddd30`（弯头）、`FUN_1801613a0`/`FUN_18012ec30`/`FUN_18012edb0`（三通），写入 spec §2。
- [x] **Step 3**: 实现解码 + overlay/侧车/矩阵/渲染接线；fail-closed 分支返回 null 并配负向用例。
- [x] **Step 4**: 标本测试：elec-tdbe-01 3/3、elec-tdbe-02 16/16 解出；支持矩阵 26→27 与计数测试同步；零分母标本无产物。
- [x] **Step 5**: 全量门禁 + `git diff --check` + 提交；派独立审查（fail-closed 核对）。
