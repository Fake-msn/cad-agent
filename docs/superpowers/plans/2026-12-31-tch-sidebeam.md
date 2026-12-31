# 楼梯侧梁（`TDbStair::GetSideBeam`）补齐 · 实施计划

**Goal:** `TCH_RECTSTAIR` flags bit20/21 与 `TCH_LINESTAIR` flags170 3DFlag bit1/bit2 按 `TDbStair::ExplodeOrDraw2d @0x1c434e20` 341–521 直线分支重建侧梁并进入既有 `Segments` 曲线表。

**Architecture:** `TchLineStairDecoder.Build` 内实现 `OffsetStraight` + 侧梁 3 曲线追加 + 踏步线改用偏移侧起点；`TchRectStairDecoder` 映射 bit20→side=startSide / bit21→side=1−startSide，以 rect d1d0 作为子跑 d1a0 透传；overlay 复用既有 `LineStairs`/`RectStairs`。

**Tech Stack:** .NET 8 / C#、xUnit、ACadSharp、Ghidra 12.1.4 + REA（只读逆向）。

**Spec:** `docs/superpowers/specs/2026-12-31-tch-sidebeam-design.md`

## Global Constraints

- 只读逆向：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（SHA `0983e339…`），不改 REA 脚本/JDK/jadx/rea.mjs，不 `rea mcp add`。
- 不伪造几何：`TDbCurveStair` 弧侧梁交点裁剪分支、XData `T20d1` 不建模（spec §3 披露）；其余未观测 flags 位仍 fail-closed。
- 含侧梁位但 `legacy stairOwn<=2` 的 `TCH_LINESTAIR` fail-closed（+0x1a0 未随载荷读入）。
- 标本/`outputs/` 不入库；变更 `.cs/.md` 统一 LF；`git diff --check` 通过。
- 提交身份用环境变量 Fake-msn，不改 git config；不 push/PR/合并。

---

### Task 1: Core 侧梁几何 + RectStair bit20/21

**Files:**
- Modify: `src/CadAgent.Core/Cad/Tarch/TchLineStairDecoder.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchRectStairDecoder.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchLineStairDecoderTests.cs`
- Test: `tests/CadAgent.Core.Tests/Tarch/TchRectStairDecoderTests.cs`

**Interfaces:**
- Consumes: `TchLineStairDecoder.Build(..., d198, d1a0, d1a8, ...)`；`TchRectStairDecoder` 已解析的 `d1c8/d1d0`。
- Produces: `TchLineStairDecoder.OffsetStraight(Pt p1, Pt p2, double dist)`；`Build` 侧梁分支；`allowedFlags = 0x77260Fu`；`Build` 增 `rectD1c8/rectD1d0`。

- [x] **Step 1: 写失败测试** — LineStair 侧梁 0/1/双侧/旋转/stream/2DFlag 冒烟；RectStair bit20/21/双侧/startSide=1/kind0 冒烟；负向替换/新增。
- [x] **Step 2: 跑测试确认红** — 原 0x21(LineStair)、0x200000(RectStair) 负向断言按预期失败。
- [x] **Step 3: 实现** — 见 spec §2；`DecodeLegacy` 增 `stairOwn<=2` + 侧梁位 fail-closed。
- [x] **Step 4: 跑 Core + Data 子集确认绿** — Core 31/31；Data 54/54。
- [x] **Step 5: Data overlay 用例** — `LineStairV5(flags170: 0x21)` → `overlay.LineStairs` 15 条折线。
- [ ] **Step 6: 全量门禁 + 提交** — `dotnet test CadAgent.sln -v minimal` 0 失败并回填 spec §5 closure。

### Task 2: 文档与收口

- [x] **Step 1:** 新增 `docs/superpowers/specs/2026-12-31-tch-sidebeam-design.md` 与 `docs/superpowers/plans/2026-12-31-tch-sidebeam.md`。
- [x] **Step 2:** 父 spec `2026-12-31-tch-reverse-gap-inventory-design.md` §1.2 `TCH_RECTSTAIR`/`TCH_LINESTAIR` 行更新。
- [ ] **Step 3:** 全量门禁数字写入 spec §5 与本报告；提交。
