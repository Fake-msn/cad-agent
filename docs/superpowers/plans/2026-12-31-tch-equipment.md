# Task 5 实施计划：`TCH_EQUIPMENT`（202 实例）解码与点亮

**Goal:** 完成 `TCH_EQUIPMENT`（`TDbEquipment`，arch-s1 15 + arch-s3 121 + elec-tdbe-02 66 = 202）的 RE → 解码 → overlay/侧车/矩阵/View 点亮 → 合成/标本测试，静态矩阵 32 → 33。

**Architecture:** 沿用既有天正解码管线：`TchEquipmentDecoder`（Core）→ `TchOverlay.Equipments`/`TchOverlayDecoder`/`TchOverlayStore`（Data）→ `TchRenderItems`（View）→ `TchSupportMatrix` 点亮 + 标本/合成测试。

**Tech Stack:** .NET 8 / C#、xUnit、ACadSharp、Ghidra 12.1.4 / REA 只读。

**Spec:** `docs/superpowers/specs/2026-12-31-tch-equipment-design.md`

**RE 依据（只读）:** `C:\Tangent\TArchT20V10\sys22x64\tch_pipewire.arx`（SHA256 `9c76830b…`）`TDbEquipment::dwgInFields @0x1c0493c0`；`tch_kernal.arx`（SHA256 `0983e339…`）`TEntityBase::DwgInFields @0x1c49bf40`、`TgDataEncrypt::*`、`TAdsGePoint3d::AsAcGePoint3d @0x1c0076a0`。

## Global Constraints

- 只读逆向：不改 REA 脚本/JDK/jadx/rea.mjs，不 `rea mcp add`。
- 不伪造几何/文本：块引用内容、运行期 `PScale` 缩放、3D 不重建，仅插入定位点 + 披露。
- fail-closed：未观测 ver/eqVer/eqKey/标志/接口/空表之外的 XDataMap/非有限值/坏加密串 → null，每个拒绝分支 ≥1 负向用例。
- 全量门禁 `dotnet test CadAgent.sln -v minimal` 全绿，数字写入 spec §8 closure；标本/`outputs/` 不入库；`.cs/.md` LF；`git diff --check` 通过。

## Steps

- [x] **Step 1** 写合成测试（先红）：`TchEquipmentDecoderTests`（三容器 + 负向）。
- [x] **Step 2** REA 只读解 `TDbEquipment::dwgInFields`/`dwgOutFields`/构造器/`ExplodeOrDraw2d`/`_ExplodeOrDraw2d`/`GetInsertScale`、`TEntityBase::DwgInFields` 新路、`TgDataEncrypt::*`、`TdPipeNode::dwgInFields`；记录 spec §2。
- [x] **Step 3** 实现 `TchEquipmentDecoder` + overlay/侧车/会话矩阵/View 接线；fail-closed 分支覆盖。
- [x] **Step 4** 标本测试：arch-s1 15/15、arch-s3 121/121、elec-tdbe-02 66/66；零分母 arch-s2/elec-tdbe-01；支持矩阵 32→33 与计数测试同步（含 `GateDetectorTests`/`UnparsedCensusTests`/`SupportMatrixNotesTests` 未点亮类样本改用 `TCH_PATH_ARRAY`）。
- [x] **Step 5** 全量门禁 + `git diff --check` + 本地提交（不 push/PR/merge）。

## Files

- Create: `src/CadAgent.Core/Cad/Tarch/TchEquipmentDecoder.cs`
- Create: `tests/CadAgent.Core.Tests/Tarch/TchEquipmentDecoderTests.cs`
- Create: `tests/CadAgent.Data.Tests/Tarch/TchEquipmentSpecimenTests.cs`
- Create: `docs/superpowers/specs/2026-12-31-tch-equipment-design.md`
- Create: `docs/superpowers/plans/2026-12-31-tch-equipment.md`
- Modify: `src/CadAgent.Data/Tarch/TchOverlay.cs` / `TchOverlayDecoder.cs` / `TchOverlayStore.cs` / `TchSessionSupportMatrix.cs`
- Modify: `src/CadAgent.View/Rendering/TchRenderItems.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`
- Modify: `tests/CadAgent.Core.Tests/Tarch/TchSupportMatrixTests.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchOverlayStoreTests.cs` / `TchSessionSupportMatrixTests.cs`
- Modify: `tests/CadAgent.View.Tests/TchRenderItemsTests.cs` / `SupportMatrixNotesTests.cs`
- Modify: `tests/CadAgent.Data.Tests/GateDetectorTests.cs` / `UnparsedCensusTests.cs`
- Modify: `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`
