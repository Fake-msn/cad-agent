# 六项能力缺口 P0 批次整改 · 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 按 `docs/superpowers/specs/2026-12-31-capability-gap-remediation-design.md` §3 第一批（P0）逐项闭环：G3-2 句柄级豁免、G5-2 字体目录发现、G4-1 路线史文档改写、G6-5 CLI 侧车加载、G2-1 四项容差清单审。

**Architecture:** 均为窄域改动：写回门禁豁免粒度、字体前置检查的搜索目录、CLI `LoadWithCensus` 传 `persistedTch`、文档与审计清单；不改架构、不引入新依赖。

**Tech Stack:** .NET 8 / C#、xUnit、ACadSharp、Ghidra/REA 不涉及（无逆向）。

**Spec:** `docs/superpowers/specs/2026-12-31-capability-gap-remediation-design.md`（§1.2/§1.3/§1.4/§1.5/§1.6、§2、§3）

## Global Constraints

- 不引入新架构/新依赖；改动必须保持既有全量门禁绿；每个任务收尾跑受影响测试类 + 控制器跑全量门禁。
- fail-closed 优先：任何放宽必须配判别力测试（负向/混合场景）；不把披露项写成已修。
- 提交身份用环境变量 `Fake-msn`；push/PR/合并需用户逐次授权；标本/`outputs/` 不入库；`.cs/.md` 统一 LF；`git diff --check` 通过。
- 每个任务：独立审查（spec 合规 + 质量 + 判别力）。

---

### Task 1: G3-2 门禁② VisualStyle 豁免改句柄级

**Files:**
- Modify: `src/CadAgent.Data/Writeback/TchWritebackService.cs`（`EvaluateDocuments` 调用处 `registeredDrops.Select(d => d.TypeFullName)` → 空；`exemptObjectHandles` → `d.Handle` + `d.CollateralHandles`）
- Test: `tests/CadAgent.Data.Tests/Writeback/TchWritebackDeliveryGateTests.cs` 或新增 gate 级混合场景测试
- Docs: 更新写回 spec 的 G3-2 / 豁免口径行

**Interfaces:**
- Consumes: `TchRoundTripGate.EvaluateDocuments(before, after, exemptObjectTypes, exemptObjectHandles)`；`TchDroppedItem(Handle, CollateralHandles)`。
- Produces: 豁免仅按句柄（登记 drop 的 Handle + CollateralHandles）；同类未登记对象丢失仍判失败。

- [ ] **Step 1**: 写失败测试（混合场景：捕获的 VisualStyle 若丢失必须被门禁② 抓到；仅登记 drop 的句柄被豁免）→ 红。
- [ ] **Step 2**: 改服务接线；跑 Writeback 相关测试类 → 绿（修正受影响的旧断言，说明理由）。
- [ ] **Step 3**: 全量门禁（控制器后台跑）；提交；独立审查。

---

### Task 2: G5-2 字体目录发现补齐（天正 SYS + AutoCAD UserDataCache\Support）

**Files:**
- Modify: `src/CadAgent.Cli/DeepReadPreflight.cs`（`FontSearchDirectories` 增发现目录；保留 `CADAGENT_FONT_PATHS` 覆盖与 `InstalledFontDirs` seam）
- Test: `tests/CadAgent.Cli.Tests/…DeepReadPreflight*`（按现有 seam 风格）
- Docs: spec/plan 记录新增目录与发现方式

**验收**：字体搜索目录包含 `\Tangent\*\sys*` 与 AutoCAD `UserDataCache\Support`（存在才加、去重、失败不抛）；有测试钉住；`CADAGENT_FONT_PATHS` 行为不变。

---

### Task 3: G4-1 路线史文档改写

**Files:**
- Modify: 含「tarchDimension2 全 0」表述的文档（grep 定位；dim-audit 相关 spec/plan）
- 仅文档改动；不改任何断言/golden。

**验收**：改为「路线史存档 + 指向 #65 §3.3.1 closure」；`git diff --check` 干净。

---

### Task 4: G6-5 CLI `LoadWithCensus` 加载 TCH overlay 侧车

**Files:**
- Modify: `src/CadAgent.Cli/CommandRouter.cs`（`LoadWithCensus` 读取 `TchOverlayStore.Load(projectDir, drawingPath)` 并传 `DrawingSession.Load(..., persistedTch: …)`；按既有 `UnparsedCensusStore.LoadTrusted` 信任口径处理源哈希不匹配/坏侧车 → fail-safe 回退重建）
- Test: `tests/CadAgent.Cli.Tests/…`（侧车命中时不重建；侧车失效时回退；源重建次数可观察）

**验收**：有效侧车命中走 persistedTch（不再每次源重建）；失效/损坏侧车安全回退；测试钉住两条路径。

---

### Task 5: G2-1 四项容差清单审

**Files:**
- Create: `docs/superpowers/specs/2026-12-31-tolerance-audit-design.md`（四项：Affine、ManualRoomGeometry、SheetModel、NativeLive BboxTolerance）
- Modify（仅几何/比例相关且判据充分处）：对应代码 + 等价性对照用例；其余写明「不改 + 理由」。

**验收**：四项各有结论（改/不改 + 理由）；改处有前后等价性用例；全量门禁不变绿。

---

### Task 6（暂缓，记入 ledger）：G3-11 s1 真机 Verified 取证

需要 AutoCAD 真机会话（本机有 CAD2017 授权弹窗干扰史），本轮不派；在 ledger 记 deferred。
