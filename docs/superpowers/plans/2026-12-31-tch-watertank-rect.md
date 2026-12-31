# Task 7 实施计划：`TCH_WATERTANK`（1）+ `TCH_RECT`（1）解码与点亮

**Goal:** 完成 `TCH_WATERTANK`（`TDbWaterTank`，arch-s3 1）与 `TCH_RECT`（`TDbRect`，elec-tdbe-01 1）的 RE → 解码 → overlay/侧车/矩阵/View 点亮 → 合成/标本测试，静态矩阵 35 → 37。

**Architecture:** 沿用既有天正解码管线：`TchWaterTankDecoder` / `TchRectDecoder`（Core）→ `TchOverlay.WaterTanks`/`Rects` + `TchOverlayDecoder`/`TchOverlayStore`（Data）→ `TchRenderItems`（View）→ `TchSupportMatrix` 点亮 + 标本/合成测试。

**Tech Stack:** .NET 8 / C#、xUnit、ACadSharp、Ghidra 12.1.4 / REA 只读。

**Spec:** `docs/superpowers/specs/2026-12-31-tch-watertank-rect-design.md`

**RE 依据（只读）:** `C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（SHA256 `0983e339999b4639266ab56071be05840e1c201e9a254098c6f0a41cc2f41c85`）：`TDbRect::dwgInFields @0x1c309680` / `dwgOutFields @0x1c309890` / `ExplodeOrDraw2d @0x1c308230` / `GetLowLeft @0x1c3088a0` 等四角 / `GetPolyline @0x1c308c20` / `TEntityBase::DwgInFields @0x1c49bf40` / `TDbCurveEntity::dwgInFields @0x1c4a2f40`；`C:\Tangent\TArchT20V10\sys22x64\tch_pipewire.arx`（SHA256 `9c76830bf8389ffc5e2048ffd0949d8efcf0294adcc10aba53aff4d62a93a90d`）：`TDbWaterTank::dwgInFields @0x1c159930` / `dwgOutFields @0x1c159f90` / `ExplodeOrDraw2d @0x1c157990` / `DrawPlan @0x1c155a60` / `FUN_1c026e70`。

## Global Constraints

- 只读逆向：不改 REA 脚本/JDK/jadx/rea.mjs，不 `rea mcp add`。
- 不伪造几何/文本：water tank 仅重建 DrawPlan 观测主矩形 + 孔矩形（其余细节披露）；rect 仅重建四角与 RectFlag 对角线；不把披露项写成已支持。
- fail-closed：未观测 ver/own/Shape/ShowType/RectFlag/BasePosition/法向/非有限值/坏句柄流/非空 XDataMap/未观测 entityField 类型 → null，每个拒绝分支 ≥1 负向用例。
- 全量门禁 `dotnet test CadAgent.sln -v minimal` 全绿，数字写入 spec §8 closure；标本/`outputs/` 不入库；`.cs/.md` LF；`git diff --check` 通过。

## Steps

- [x] **Step 1** REA 只读解 `TDbRect` 与 `TDbWaterTank` 字段序、四角公式、DrawPlan 主/孔矩形；记录 spec §2。
- [x] **Step 2** 实现 `TchWaterTankDecoder` + `TchRectDecoder`（strict 校验）；合成测试覆盖正向与全部拒绝分支。
- [x] **Step 3** overlay/侧车/会话矩阵/View 接线；静态矩阵 35→37 与计数测试同步（未点亮占位类改 `TCH_RECTCORNERSTAIR`）。
- [x] **Step 4** 标本测试：arch-s3 WATERTANK 1/1、elec-tdbe-01 RECT 1/1；零分母其余标本；Store/SessionMatrix/View 用例。
- [x] **Step 5** 全量门禁 + `git diff --check` + 本地提交（不 push/PR/merge）。

## Files

- Create: `src/CadAgent.Core/Cad/Tarch/TchWaterTankDecoder.cs`
- Create: `src/CadAgent.Core/Cad/Tarch/TchRectDecoder.cs`
- Create: `tests/CadAgent.Core.Tests/Tarch/TchWaterTankDecoderTests.cs`
- Create: `tests/CadAgent.Core.Tests/Tarch/TchRectDecoderTests.cs`
- Create: `tests/CadAgent.Data.Tests/Tarch/TchWaterTankSpecimenTests.cs`
- Create: `tests/CadAgent.Data.Tests/Tarch/TchRectSpecimenTests.cs`
- Create: `docs/superpowers/specs/2026-12-31-tch-watertank-rect-design.md`
- Create: `docs/superpowers/plans/2026-12-31-tch-watertank-rect.md`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`
- Modify: `src/CadAgent.Data/Tarch/TchOverlay.cs` / `TchOverlayDecoder.cs` / `TchOverlayStore.cs` / `TchSessionSupportMatrix.cs`
- Modify: `src/CadAgent.View/Rendering/TchRenderItems.cs`
- Modify: `tests/CadAgent.Core.Tests/Tarch/TchSupportMatrixTests.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchOverlayStoreTests.cs` / `TchSessionSupportMatrixTests.cs`
- Modify: `tests/CadAgent.Data.Tests/GateDetectorTests.cs` / `UnparsedCensusTests.cs`
- Modify: `tests/CadAgent.View.Tests/TchRenderItemsTests.cs` / `SupportMatrixNotesTests.cs`
- Modify: `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`（+2 行）
