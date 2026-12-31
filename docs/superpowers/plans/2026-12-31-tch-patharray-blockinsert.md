# Task 6 实施计划：`TCH_PATH_ARRAY`（12）+ `TCH_BLOCK_INSERT`（8）解码与点亮

**Goal:** 完成 `TCH_PATH_ARRAY`（`TDbPolyPathArray`，arch-s1 3 + arch-s2 9 = 12）与 `TCH_BLOCK_INSERT`（`TDbBlockInsert`，arch-s1 8）的 RE → 解码 → overlay/侧车/矩阵/View 点亮 → 合成/标本测试，静态矩阵 33 → 35。

**Architecture:** 沿用既有天正解码管线：`TchPathArrayDecoder` / `TchBlockInsertDecoder`（Core）→ `TchOverlay.PathArrays`/`BlockInserts` + `TchOverlayDecoder`/`TchOverlayStore`（Data）→ `TchRenderItems`（View）→ `TchSupportMatrix` 点亮 + 标本/合成测试。

**Tech Stack:** .NET 8 / C#、xUnit、ACadSharp、Ghidra 12.1.4 / REA 只读。

**Spec:** `docs/superpowers/specs/2026-12-31-tch-patharray-blockinsert-design.md`

**RE 依据（只读）:** `C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（SHA256 `0983e339999b4639266ab56071be05840e1c201e9a254098c6f0a41cc2f41c85`）：`TDbPolyPathArray::dwgInFields @0x1c2fdd60`/`ExplodeOrDraw2d @0x1c2fc290`、`TDbPolyCurveEnt::dwgInFields @0x1c514260`、`TDbCurveEntity::dwgInFields @0x1c4a2f40`、`TEntityBase::DwgInFields @0x1c49bf40`、`TgDataEncrypt::TDReadItem*`、`TDbBlockInsert::dwgInFields @0x1c4e8100`/`rxInit @0x1c4e8440`。

## Global Constraints

- 只读逆向：不改 REA 脚本/JDK/jadx/rea.mjs，不 `rea mcp add`。
- 不伪造几何/文本：块定义/块引用阵列内容、运行期全局开关不重建；path array 仅输出载荷路径折线，block insert 仅插入定位点 1 点 + 披露。
- fail-closed：未观测 ver/own/own18/flags/flag/向量/挤出/hasAtts/mask/dataFlags/非有限值/坏加密串 → null，每个拒绝分支 ≥1 负向用例。
- 全量门禁 `dotnet test CadAgent.sln -v minimal` 全绿，数字写入 spec §8 closure；标本/`outputs/` 不入库；`.cs/.md` LF；`git diff --check` 通过。

## Steps

- [x] **Step 1** REA 只读解 `TDbPolyPathArray`/`TDbPolyCurveEnt`/`TDbBlockInsert` 字段序与 ExplodeOrDraw2d；记录 spec §2。
- [x] **Step 2** 实现 `TchPathArrayDecoder` + `TchBlockInsertDecoder`（双容器 + 观测块引用字段块 + strict 校验）；合成测试 92 + 52 执行例覆盖正向与全部拒绝分支。
- [x] **Step 3** overlay/侧车/会话矩阵/View 接线；静态矩阵 33→35 与计数测试同步（含 `GateDetectorTests`/`UnparsedCensusTests`/`SupportMatrixNotesTests` 未点亮类样本改用 `TCH_WATERTANK`）。
- [x] **Step 4** 标本测试：arch-s1 PATH_ARRAY 3/3、arch-s2 9/9、arch-s1 BLOCK_INSERT 8/8；零分母其余标本；Store/SessionMatrix/View 用例。
- [x] **Step 5** 全量门禁 + `git diff --check` + 本地提交（不 push/PR/merge）。

## Files

- Create: `src/CadAgent.Core/Cad/Tarch/TchPathArrayDecoder.cs`
- Create: `src/CadAgent.Core/Cad/Tarch/TchBlockInsertDecoder.cs`
- Create: `tests/CadAgent.Core.Tests/Tarch/TchPathArrayDecoderTests.cs`
- Create: `tests/CadAgent.Core.Tests/Tarch/TchBlockInsertDecoderTests.cs`
- Create: `tests/CadAgent.Data.Tests/Tarch/TchPathArraySpecimenTests.cs`
- Create: `tests/CadAgent.Data.Tests/Tarch/TchBlockInsertSpecimenTests.cs`
- Create: `docs/superpowers/specs/2026-12-31-tch-patharray-blockinsert-design.md`
- Create: `docs/superpowers/plans/2026-12-31-tch-patharray-blockinsert.md`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`
- Modify: `src/CadAgent.Data/Tarch/TchOverlay.cs` / `TchOverlayDecoder.cs` / `TchOverlayStore.cs` / `TchSessionSupportMatrix.cs`
- Modify: `src/CadAgent.View/Rendering/TchRenderItems.cs`
- Modify: `tests/CadAgent.Core.Tests/Tarch/TchSupportMatrixTests.cs`
- Modify: `tests/CadAgent.Data.Tests/Tarch/TchOverlayStoreTests.cs` / `TchSessionSupportMatrixTests.cs`
- Modify: `tests/CadAgent.Data.Tests/GateDetectorTests.cs` / `UnparsedCensusTests.cs`
- Modify: `tests/CadAgent.View.Tests/TchRenderItemsTests.cs` / `SupportMatrixNotesTests.cs`
- Modify: `docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md`（+2 行）
