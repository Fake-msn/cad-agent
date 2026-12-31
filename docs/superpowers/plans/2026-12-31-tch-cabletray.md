# TCH_CABLETRY（TDbECabletry）解码与点亮 · Task 2 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 从真实标本解出桥架 `TCH_CABLETRY`（elec-tdbe-01 7 + elec-tdbe-02 23 = 30），接入 overlay/侧车/会话矩阵/View 与静态支持矩阵（25 → 26），fail-closed 分支配负向用例。

**Architecture:** Core 新增 `TchCableTrayDecoder`（legacy ver6 公共头 + TDbInterfacesObj/TDbPipeBase/TDbECabletry 版本字段 + XDataMap → 矩形轮廓 4 边）→ `TchOverlay.CableTrays` / `TchOverlayDecoder` 分支 / 侧车加性 `cableTrays` → `TchSessionSupportMatrix` + `TchRenderItems` → `TchSupportMatrix` 点亮 + 标本/合成测试。

**Tech Stack:** .NET 8 / C#、xUnit、ACadSharp、Ghidra 12.1.4 + REA（只读逆向）。

**Spec:** `docs/superpowers/specs/2026-12-31-tch-cabletray-design.md`

## Global Constraints

- 只读逆向：`C:\Tangent\TArchT20V10\sys22x64\tch_pipebase.arx`（SHA `6be394e3…`，`TDbECabletry` 类实现）+ `sys22x64\tch_kernal.arx`（SHA `0983e339…`，`TEntityBase`/`TDbXDataMap`）；不改 REA 脚本/JDK/jadx/rea.mjs，不 `rea mcp add`。
- 不伪造几何/文本：非 XY 法向、弧形、中心线/隔板/分段标记、3D 面继续披露或 fail-closed。
- fail-closed：未知 ver/tbf/ifVer/pipeVer/边数/软指针数/ownVer/非法 map 类型/坏字段/截断均返回 null，且每分支有负向用例。
- 标本与 `outputs/` 不入库；变更 `.cs/.md` 统一 LF；`git diff --check` 通过。
- 提交身份用环境变量 Fake-msn，不改 git config；push/PR/合并需用户逐次授权。
- 每次任务收尾：`dotnet test CadAgent.sln -v minimal` 全绿并把数字写进 spec §8 closure。

---

### Task 2: `TCH_CABLETRY` 解码与点亮

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchCableTrayDecoder.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`（25 → 26）
- Modify: `src/CadAgent.Data/Tarch/TchOverlay.cs` / `TchOverlayDecoder.cs` / `TchOverlayStore.cs` / `TchSessionSupportMatrix.cs`
- Modify: `src/CadAgent.View/Rendering/TchRenderItems.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchCableTrayDecoderTests.cs`、`tests/CadAgent.Core.Tests/Tarch/TchSupportMatrixTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchCableTraySpecimenTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchOverlayStoreTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchSessionSupportMatrixTests.cs`、`tests/CadAgent.View.Tests/TchRenderItemsTests.cs`

**Interfaces:**
- Consumes: `TchPayloadCodec`（BitDouble/EntityFields/字符串）、`TchBitReader`、`TchOverlayDecoder` 既有 `isXxx` 分支模板、`TchGeomRecord`/`TchGeomPolyline`。
- Produces: `TchCableTrayGeom`（`Corners`/`Edges`）、`TchOverlay.CableTrays`。

- [x] **Step 1**: 写合成测试（先红）：最小/截断/非法载荷 → 解码 null；内联串/文本流正向几何与角点顺序。
- [x] **Step 2**: REA 只读解 `TDbECabletry::dwgInFields @0x18002ee90`、`TDbPipeBase @0x1800736b0`、`TDbInterfacesObj @0x18006cee0`、`TEntityBase::DwgInFields @0x1c49bf40`、`TDbXDataMap::dwgInFields @0x1c499140`、`TEImpCabletry::MakeCurves @0x1800fa630`/`MakePolyCurve @0x1800fafc0`/`GetCurvesInSide @0x1800f56f0`，写入 spec §2。
- [x] **Step 3**: 实现解码 + overlay/侧车/矩阵/渲染接线；fail-closed（未知 ver/tbf/ifVer/pipeVer/边数/ownVer/非法 map 类型/非法键值/非 Z 法向/未观测几何分支）返回 null 并配负向用例。
- [x] **Step 4**: 标本测试：elec-tdbe-01 7/7、elec-tdbe-02 23/23 解出；支持矩阵 25→26 与计数测试同步；零分母标本无产物。
- [x] **Step 5**: 全量门禁 + `git diff --check` + 提交；派独立审查（fail-closed 核对）。
