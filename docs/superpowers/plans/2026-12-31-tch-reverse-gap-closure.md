# 天正 TCH 读写未逆向缺口闭环 · 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 按 `docs/superpowers/specs/2026-12-31-tch-reverse-gap-inventory-design.md` 的清单，逐任务完成未点亮类解码与已点亮类 fail-closed 残余，每任务强制独立审查（fail-closed 核对）。

**Architecture:** 沿用既有天正解码管线：`TchXxxDecoder`（Core）→ `TchOverlay` 字段/侧车（Data）→ `TchRenderItems`（View）→ `TchSupportMatrix` 点亮 + 标本/合成测试；逆向用 REA（Ghidra 只读）解 `tch_kernal.arx`。

**Tech Stack:** .NET 8 / C#、xUnit、ACadSharp、Ghidra 12.1.4 / REA 6.7.0（只读）。

**Spec:** `docs/superpowers/specs/2026-12-31-tch-reverse-gap-inventory-design.md`

## Global Constraints

- 只读逆向：`C:\Tangent\TArchT20V10\sys22x64\tch_kernal.arx`（SHA `0983e339…`）；不改 REA 脚本/JDK/jadx/rea.mjs，不 `rea mcp add`。
- 不伪造几何/文本：运行期配置（`g_nArrowLen` 等）与 `TDbText` 文字渲染继续披露。
- fail-closed：未支持分支必须拒绝（返回 null / 不支持），且每个任务至少 1 条负向用例；不得把披露项写成已支持。
- 每次任务收尾：`dotnet test CadAgent.sln -v minimal` 全绿，数字写进该任务 spec §closure。
- 提交身份用环境变量 `Fake-msn`；push/PR/合并需用户逐次授权。标本/`outputs/` 不入库；`.cs/.md` 统一 LF；`git diff --check` 通过。
- 独立审查：每个任务必须派独立 Reviewer（spec 合规 + 质量 + fail-closed 核对），审查不通过不得进入下一任务。

---

### Task 1: `TCH_HANDRAIL`（30 实例）解码与点亮

**Files:**
- Create: `src/CadAgent.Core/Cad/Tarch/TchHandRailDecoder.cs`
- Modify: `src/CadAgent.Data/Tarch/TchOverlay.cs` / `TchOverlayDecoder.cs` / `TchOverlayStore.cs` / `TchSessionSupportMatrix.cs`
- Modify: `src/CadAgent.View/Rendering/TchRenderItems.cs`
- Modify: `src/CadAgent.Core/Cad/Tarch/TchSupportMatrix.cs`（静态矩阵 24 → 25）
- Test: `tests/CadAgent.Core.Tests/Tarch/TchHandRailDecoderTests.cs`、`tests/CadAgent.Core.Tests/Tarch/TchSupportMatrixTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchHandRailSpecimenTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchOverlayStoreTests.cs`、`tests/CadAgent.Data.Tests/Tarch/TchSessionSupportMatrixTests.cs`、`tests/CadAgent.View.Tests/TchRenderItemsTests.cs`
- Docs: `docs/superpowers/specs/2026-12-31-tch-handrail-design.md`、父 spec 行

**Interfaces:**
- Consumes: `TchPayloadCodec`（entity fields/字符串）、`TchPointScan.TessellateOutline`、`TchOverlayDecoder` 现有 `isXxx` 分支模板、`TchGeomRecord`/`TchGeomPolyline`。
- Produces: `TchHandRailGeom`（`PathPolylines`/`SidePolylines`/`SideSegments` 等）、`TchOverlay.Handrails`。

**背景**：census `TCH_HANDRAIL` s1 4 + s3 26 = 30。RE 已知：`TDbHandRail::GetSidePoly2d @0x1c3e40e0`（`GetBaseline2d` 压缩尾点 + 侧别 `+0x15c` 1/2/其它 → 单线或 ±w/2 双线，宽度 `+0x200` 默认 60）、`TDbHandRail::ExplodeOrDraw2d @0x1c3e1f40`（不看 style，首尾连线，temp stair 2DFlag 2/4 裁剪）。需 RE：`TDbHandRail::dwgInFields @0x1c3e4e30`（容器 own 与字段序）、`TDbHandRail` 构造函数默认值、`GetBaseline2d` 尾点压缩条件。

- [ ] **Step 1**: 写合成测试（先红）：最小载荷 → 解码 null。
- [ ] **Step 2**: REA 只读解 `dwgInFields`/ctor/`GetSidePoly2d`，写 spec §RE 事实表。
- [ ] **Step 3**: 实现解码 + overlay/侧车/矩阵/渲染接线；fail-closed 分支（未知 own/ver/侧别非法）返回 null 并配负向用例。
- [ ] **Step 4**: 标本测试：s1 4/4、s3 26/26 解出；支持矩阵 24→25 与计数测试同步。
- [ ] **Step 5**: 全量门禁 + `git diff --check` + 提交；派独立审查（fail-closed 核对）。

---

### Task 2: `TCH_CABLETRY`（30 实例）解码与点亮

**Files:** 同 Task 1 模板（`TchCableTrayDecoder.cs`、overlay 字段 `CableTrays` 等）。
**背景**：census elec-01 7 + elec-02 23 = 30。RE 起点：`TDbCableTray::dwgInFields`、`GetOutline/GetSidePoly2d/ExplodeOrDraw2d`（类名以 REA `search_procedures` 确认）。
**验收**：elec-01 7/7、elec-02 23/23；负向用例 ≥1；矩阵 25→26；全量门禁绿；独立审查通过。

---

### Task 3: `TCH_EFITTING`（19 实例）解码与点亮

**背景**：elec-01 3 + elec-02 16 = 19。
**验收**：19/19；负向用例 ≥1；矩阵 26→27；独立审查通过。

---

### Task 4: 管线族 `TCH_PIPE`（15） + `TCH_PIPEFITTING`（35） + `TCH_PIPEVALVE`（4） + `TCH_FLANGE`（4） + `TCH_DOUBLELINEPIPE`（2）

**背景**：同为给排水管线族（s3）。可拆为 2 个任务：4a PIPE+PIPEFITTING（50）；4b PIPEVALVE/FLANGE/DOUBLELINEPIPE（10）。
**验收**：逐类 100% 解出；负向用例 ≥1/类；矩阵逐类递增；独立审查通过。

---

### Task 5: `TCH_EQUIPMENT`（202 实例，最大类）解码与点亮

**背景**：s1 15 + s3 121 + elec-02 66 = 202。
**验收**：202/202；负向用例 ≥1；矩阵递增；独立审查通过。

---

### Task 6: `TCH_PATH_ARRAY`（12） + `TCH_BLOCK_INSERT`（8）

**验收**：20/20；负向用例 ≥1/类；矩阵递增；独立审查通过。

---

### Task 7: 小类 `TCH_WATERTANK`（1） + `TCH_RECT`（1）

**验收**：2/2；负向用例 ≥1/类；矩阵递增；独立审查通过。

---

### Task 8: 已点亮类 fail-closed 残余 — 侧梁（`TDbStair::GetSideBeam @0x1c43a550`）

**Files:** `TchRectStairDecoder.cs`、`TchLineStairDecoder.cs`、`TchOverlayDecoder.cs`、测试。
**背景**：`TchRectStairDecoder` flags bit20/21 仍 fail-closed；`TDbStair::ExplodeOrDraw2d` 341–521 行（`tdbstair_explode.c`）用 `GetSideBeam(0/1)` + `TGGeDirectionCurve::Offset` + 交点裁剪 + bulge。
**验收**：bit20/21 两根侧梁可解；未建模分支仍拒绝（负向用例）；全量门禁绿；独立审查通过。

---

### Task 9: 写回缺口（`feat/tch-writeback` 分支）

**背景**：Gate 0 结论——`AcDbObjects` LZ77 原位补丁否决、整文件重写 2/4 标本写崩于重复句柄 `Material`、需 `KeepUnknownEntities` + 捕获补三段位长。
**验收**：整文件重写 4/4 标本往返保真门禁①②通过；写回覆盖扩展文档化；独立审查通过。

---

### Task 10: 文件外依赖披露收口

**背景**：`g_nArrowLen`/`g_nArrowWidth`（`LoadConfig @0x1c0384e0` 运行期写入）；字体/样式/世界视口；`TchGlobalConfig` 剩余字段。
**验收**：spec 披露表更新；如可配置化则给出接口而不写死数值；独立审查通过。
