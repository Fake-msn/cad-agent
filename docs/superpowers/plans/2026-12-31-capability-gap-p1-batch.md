# 六项能力缺口 P1 批次整改 · 实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 按 `docs/superpowers/specs/2026-12-31-capability-gap-remediation-design.md` §3 第二批（P1）逐项闭环，并把上一批遗留的 deferred 项（G3-11 真机取证 + 各任务 deferred Minors）显式纳入范围：G3-6 重复句柄 `Material` 根因诊断（+条件性最小去重）、G3-7 AC1018 `TableEntity` 写侧口径定案、G6-2 图签结构化字段提取、G6-3 符号算量子集、G3-11 s1 真机 Verified harness 与取证、deferred Minors 收口波。

**Architecture:** 均为窄域改动：写回诊断通道（读侧通知订阅 + 写侧重复点通知，零行为变更）、写前闸口径与判别力测试、新增图签提取器（复用 `SheetRegistryBuilder` + TCH overlay 文本）、新增旋转/镜像不变指纹与竞争分配（不动既有哈希）、真机取证 harness。**不**整移植 maiyulao `symbol_takeoff.rs`（连带 4 个未移植模块），**不**新增本地 OCR，**不**改既有 golden。

**Tech Stack:** .NET 8 / C#、xUnit、ACadSharp（vendored 于 `src/third-party/ACadSharp`，已含 CadAgent 补丁）、AutoCAD COM（仅 T6 真机取证）。

**Spec:** `docs/superpowers/specs/2026-12-31-capability-gap-remediation-design.md`（§1.3 G3-6/G3-7/G3-11、§1.6 G6-2/G6-3、§2 优先级表、§3 第二批）

## Global Constraints

- 不引入新架构/新依赖；改动必须保持既有全量门禁绿；每个任务收尾跑受影响测试类 + 控制器跑全量门禁。
- fail-closed 优先：任何放宽必须配判别力测试（负向/混合场景，负向必须**隔离分支**——不得被前置守卫抢先拒、不得空泛）；不把披露项写成已修。
- **禁止**从 maiyulao v12+（AGPL）取任何代码；v11.7.0 是唯一 MIT 源；若借 v11.7.0 任何代码/词典，必须在 `THIRD-PARTY-NOTICES.md` 追加条目并注明来源文件与行数。
- 不伪造几何/文本：缺字段输出空串 + 缺失标记，**不猜**；差异一律进 Warnings/Notes，不静默。
- 标本与 `outputs/` 不入库；`.cs`/`.md` 统一 LF；`git diff --check` 通过；不改既有 golden。
- 提交身份用环境变量 `Fake-msn`（`GIT_AUTHOR_NAME`/`GIT_AUTHOR_EMAIL`/`GIT_COMMITTER_NAME`/`GIT_COMMITTER_EMAIL`）；**禁止改 git config**；push/PR/合并需用户逐次授权。
- **不得启动/关闭/杀死任何 CAD 进程**（T6 真机取证除外，且需用户先关闭正在运行的 AutoCAD 2017 后才执行）。
- 每个任务：独立审查（spec 合规 + 质量 + fail-closed 判别力）；审查不通过不得进入下一任务。
- 每个任务在母表 `2026-12-31-capability-gap-remediation-design.md` 更新对应行状态（已闭合/部分闭合/定案维持），遗留项处置写进 SDD ledger。

---

### Task 1: G3-6 重复句柄 `Material` 根因诊断（零行为变更）

**Files:**
- Modify: `src/CadAgent.Data/Writeback/TchWritebackService.cs`（读侧 `:169-172` 订阅 `reader.OnNotification`；写中重复句柄闸 `:273-281` / 判定 `:958-970` 处汇总诊断结论进 `outcome.Notes`）
- Modify: `src/third-party/ACadSharp/ACadSharp/IO/DWG/DwgStreamWriters/DwgObjectWriter.cs`（`registerObject` `:291` `Map.Add` 之前对已存在句柄 `notify(...)`；`enqueueValidObject` `:117-120` 记录入队来源标签）
- Test: `tests/CadAgent.Data.Tests/Writeback/`（新增诊断分类测试；沿用 `TarchGolden.cs:34-52` 标本缺席 `Skip` 口径）
- Docs: 母表 §1.3 G3-6 行状态 + 写回 spec `2026-12-30-tch-writeback-pipeline-design.md:258`

**Interfaces:**
- Consumes: `DwgReader.OnNotification`（`CadReaderBase.cs:18`；`DwgReader.cs:125` 已把 `DwgDocumentBuilder.OnNotification` 转发到 reader，订阅可行，参照 `src/CadAgent.Data/DrawingSession.cs:268`、`:279-281`）；读侧重复句柄告警源 `src/third-party/ACadSharp/ACadSharp/IO/CadDocumentBuilder.cs:366-390`（`"Repeated handle found {h}"` Warning + 降级 `Handle=0`）；写侧 `DwgObjectWriter.notify(reason, NotificationType)`（既有用法 `:155`、`:161`）与 `CadWriterBase.OnNotification`（`:20`，`DwgWriter.cs:54/63` 支持传入）。
- Produces: `outcome.Notes` 中**可区分两类根因**的诊断条目——(a) 读侧出现 `Repeated handle found`（文件本身重复）；(b) 读侧无该告警但写侧同一句柄被入队/注册 ≥2 次（写侧多路径入队）。写侧重复点通知含句柄（十六进制）、对象类型全名、首次入队来源标签。

**背景事实（已核实，勿再探）**：写侧 `enqueueValidObject`（`DwgObjectWriter.cs:117-120`）**无去重**；入队路径共 5 处且互不去重——根字典 `DwgObjectWriter.cs:95`、字典条目 `DwgObjectWriter.Objects.cs:909`（`:18-24`）、XDictionary `DwgObjectWriter.cs:1600` 与 `Objects.cs:1744`、Field 子对象 `Objects.cs:1121-1123`、ImageDefinitionReactor `DwgObjectWriter.Entities.cs:83`。重复时 `registerObject` 的 `Map.Add`（`:291`）抛重复键；`writeRawObjectData` 已有显式守卫（`:239-240` throw `duplicate handle … during raw writeback`）。实测栈：`outputs/tch-writeback-acceptance/gate0/probe-elec01-ac1018-g02.txt:4-6`（Key 358，`ACadSharp.Objects.Material`，documentObjects=22159）、`probe-elec02-ac1027-g02.txt:4`（Key 135591）。现有测试钉住"必须 fail-closed"：`TchIdentityRoundTripTests.cs:121-145`、`Gate0ProbeTests.cs:334-337`（**不得放宽**）。

- [ ] **Step 1**: 写失败测试（红）——合成/纯函数级：给定"读侧有 `Repeated handle found` 告警"与"读侧无告警 + 写侧同句柄入队 2 次"两种输入，断言产出的诊断条目分类不同且各自含句柄与来源；再写一条"写侧重复仍 fail-closed、不产出文件"的负向用例（隔离分支：确认不是被更早的写前闸拒掉）。
- [ ] **Step 2**: 实现诊断通道——读侧订阅通知并收集重复句柄告警；写侧在重复点 `notify`（**不改行为**：仍抛错/仍 fail-closed）；把结论汇总进 `outcome.Notes`。
- [ ] **Step 3**: 跑 `tests/CadAgent.Data.Tests/Writeback/` 全类 + 标本探针（elec-tdbe-01/02），把诊断输出落到 `outputs/tch-writeback-acceptance/gate0/`（不入 git）；确认 identity/门禁数字与改动前一致（零行为变更）。
- [ ] **Step 4**: 更新母表 G3-6 行与写回 spec `:258`（根因结论 + 证据文件路径）；全量门禁；`git diff --check`；提交；派独立审查（判别力：Notes 必须真能区分两类根因，不得两处都写"重复句柄"）。

**验收**：两标本的诊断结论明确归入 (a) 或 (b)；行为零变更（写崩仍 fail-closed、不产出文件）；分类测试红→绿；全量门禁绿。

---

### Task 2: G3-6 条件性最小去重（**仅当 Task 1 判定为 (b) 写侧多路径入队** 才执行）

**Files:**
- Modify: `src/third-party/ACadSharp/ACadSharp/IO/DWG/DwgStreamWriters/DwgObjectWriter.cs`（`enqueueValidObject` 与 5 处入队路径加按句柄的 visited 去重；重复入队 → `notify` + 跳过，**不静默**：进诊断通道）
- Test: `tests/CadAgent.Data.Tests/Writeback/`（合成"同一对象经两条路径可达"夹具）
- Docs: 母表 G3-6 行闭合口径 + 写回 spec 残差表

**Interfaces:**
- Consumes: Task 1 的诊断通道与来源标签；`DwgObjectWriter.Map`（句柄→位置）与 `registerObject`（`:265-292`）。
- Produces: 对象流按句柄唯一写出；去重事件可观察（通知 + Notes），不产生静默丢失。

**Ruling 前置**：若 Task 1 判定为 (a) 文件本身重复句柄，则**本任务不执行**，在 ledger 记 ruling——维持 fail-closed（去重会静默丢对象），母表 G3-6 记"定案维持 + 根因证据"。

- [ ] **Step 1**: 写失败测试（红）——合成夹具让同一 `Material`（或等价非图形对象）经两条入队路径可达：断言去重后写出对象数 == 期望唯一数、且去重事件进了诊断通道；负向：读侧存在 `Repeated handle found` 时**仍 fail-closed**（不得因去重而放行）。
- [ ] **Step 2**: 实现 visited 去重（按句柄），重复入队 notify + 跳过；不改 `writeRawObjectData` 的既有重复守卫语义。
- [ ] **Step 3**: 跑受影响测试类 + 两标本 identity 往返（`written == expected`、门禁①②通过）；全量门禁；提交；派独立审查（重点：去重不得掩盖真实对象丢失——必须保留可观察事件）。

**验收**：两标本 identity 过门禁①②；负向仍 fail-closed；去重事件可观察；全量门禁绿。

---

### Task 3: G3-7 AC1018 `TableEntity` 写侧口径定案（选项 b：明确不支持 + fail-closed）

**Files:**
- Test: `tests/CadAgent.Data.Tests/Writeback/DwgWriteDropPolicyTests.cs`（现有 `:57-77`）、`tests/CadAgent.Data.Tests/Writeback/TchWriteSideDropGateTests.cs`（现有 `:110-126`、`:176-196`）
- Modify（仅当测试暴露缺口）: `src/CadAgent.Data/Writeback/TchWritebackService.cs:216-230`（写前闸 Reason 需点名 TableEntity + 句柄 + 版本门槛）
- Docs: 母表 §1.3 G3-7 行、§2 优先级表；写回 spec `2026-12-30-tch-writeback-pipeline-design.md:281` 与残差表

**Interfaces:**
- Consumes: `DwgWriteDropPolicy.GetEntityDrop`（`src/third-party/ACadSharp/ACadSharp/IO/DwgWriteDropPolicy.cs:64-97`；`TableEntity` 规则在 `:86-88`，`version < ACadVersion.AC1024` → `EntityDropKind.Unsupported`，reason 已含 `（{version} 不支持 TableEntity，需 AC1024+）`）；`TchWritebackLoss` 分级（`src/CadAgent.Core/Cad/Tarch/TchWritebackLoss.cs:47-57`，Unsupported → HardReject）。
- Produces: 定案文档 + 判别力测试（纯函数版本边界 + 标本负向），**不改写侧行为**。

**定案理由（写进 spec，勿改口）**：写侧 pre-R2010 分支直接 `throw new NotImplementedException()`（`DwgObjectWriter.Entities.cs:2841`，分支范围 `:2753-2842`）；现有 `writeTableCell`（`:2535-2602`）是 R2010+ 单元格式，与读侧 AC1018 单元布局**不同构**；`HasLinkedData` 亦直接 throw（`:2553-2565`）；读侧 overrides 仍有 TODO（`DwgObjectReader.Entities.cs:1079`）；且 AC1018 文本保真本就未判定（写回 spec `:259`/`:281`）。补写侧＝新增三段（表头/逐格/overrides）写实现 + 真实 AC1018 TableEntity 往返 + 门禁②直方图 + 真机门③，成本与保真风险远高于收益。**不需要 `KeepUnknownEntities`**（TableEntity 已物化为已知实体）。

- [ ] **Step 1**: 写失败测试（红）——纯函数边界：`GetEntityDrop(tableEntity, AC1023)` → `Unsupported` 且 reason 含 `TableEntity` 与 `需 AC1024+`；`GetEntityDrop(tableEntity, AC1024)` → `None`（正向对照，证明不是无条件拒）。标本负向（`outputs/specimens/tch-extra/elec-notext.dwg`，标本缺席则 `Skip`）：`Ok=false`、Reason 点名 TableEntity + 句柄 + 版本门槛、**不产出文件**；负向必须隔离分支（确认不是被类号闸/其它丢类先拒）。
- [ ] **Step 2**: 若 Reason 未透传到写前闸文案，则改 `TchWritebackService.cs:216-230` 使其点名（最小改动，不改判定）；否则只补测试。
- [ ] **Step 3**: 正向对照：不含 TableEntity 的 AC1018 仍可写回（s3 identity 已有覆盖，勿改其断言）；跑受影响测试类；全量门禁；`git diff --check`；提交；派独立审查。

**验收**：边界正负成对；标本负向满足"报错点名 + 不产出文件"；母表 G3-7 记"选项 b 定案 + 理由 + 不做 a 的成本论证"；全量门禁绿。

---

### Task 4: G6-2 图签结构化字段提取器（自研，复用既有积木）

**Files:**
- Create: `src/CadAgent.Data/ArchInfo/TitleBlockExtractor.cs`（提取器）+ 图签字段记录类型（`TitleBlockFields`：每字段 `string`，缺＝空串；附 `Missing` 列表）
- Modify: `src/CadAgent.Data/ArchInfo/ArchInfoContext.cs`（加 TCH overlay 透传，照 `:28` 的 `TarchDecoded` 先例）；必要时 `src/CadAgent.Data/DrawingSession.cs:95-102` 接线
- Test: `tests/CadAgent.Data.Tests/ArchInfo/TitleBlockExtractorTests.cs`（合成夹具，照 `tests/CadAgent.Data.Tests/SheetRegistryTests.cs:14` 风格）+ 标本对照（`SkippableFact` + `TarchGolden.cs:34-52` 定位口径）
- Docs: 母表 §1.6 G6-2 行、§2 优先级表；若借 v11.7.0 词典则追加 `THIRD-PARTY-NOTICES.md` 条目

**Interfaces:**
- Consumes: `SheetRegistryBuilder`（`src/CadAgent.Data/Sheets/SheetRegistryBuilder.cs:15`；图框判定 `:20-23`；图框 bounds＝块几何经插入变换展开 `:192-217`；已抽字段仅 图号/比例/图别/日期（**属性精确 Tag**）+ 幅面名文字 `:130-140`）；产出 `src/CadAgent.Core/SheetModel.cs:4-7`（**无责任者、无图签区 bbox，只有整框 `FrameBounds`**）；`ArchRouteTarget.TitleBlock`（`src/CadAgent.Core/ArchInfo/ArchRules.cs:12`；默认表 `rules/arch-default.yaml:29-30` = `0-0-BORD`、`图框`）；TCH 文本落点 `TchOverlay.Texts`（`src/CadAgent.Data/Tarch/TchOverlay.cs:22`，经 `TchOverlayDecoder.cs:104,110,370-387,443-463`），来源解码器 `TchDrawingNameDecoder.cs:15,144`（Text/X/Y/Height/Rotation）、`TchDrawingIndexDecoder.cs:11-38`（IndexLabel/DrawingLabel/ScaleText）；`ArchText` 只认 MText/Attribute/Text（`src/CadAgent.Data/ArchInfo/ArchText.cs:11-17`）→ **ArchInfo 侧当前看不到 overlay 文本，必须透传**。
- Produces: `TitleBlockFields`（图名/图号/比例/日期/责任者等，每字段 string，缺＝空串）+ `Missing`（缺失字段名列表）+ 定位来源标记（属性 / overlay 文本 / 邻接）。

**已知坑（勿再探）**：s1 working DXF 的图签标签 TEXT 在 `0-0-BORD` 层（`outputs/spike-xindu/drawings/arch/1114-建施-低碳中心+洗车房__t8_t8_t8.dwg.working.dxf:122572`），ATTDEF Tag 为 `图名_001..004`（`:122602`）+ 492 个 ATTRIB 实例 → **属性 Tag 带后缀，现有精确 `TryGetValue("图号")` 会漏**，必须做 Tag 前缀归一。`LegendAccountingExtractor.TitleBlockBoxes`（`src/CadAgent.Data/ArchInfo/LegendAccountingExtractor.cs:100-109`）是**逐实体 bbox 列表、不是图签区域**，不能直接当 region 用。标本字面值参考：图名 `"DT-1 剖面图"`/`"卫生间1-2大样图"`/`"一层平面图"`/`"总平面图"`（`TchDrawingNameSpecimenTests.cs:59-92`）；图号 `"A20"`/`"H23"`、比例 `"1:50"`（`TchDrawingIndexSpecimenTests.cs:48,93,101`）。可借 v11.7.0 `domains/titleblock.rs`（1298 行，主仓 `E:\随机任务 ·Qoder·\outputs\maiyulao-cad-v1170`，detached `e0c34b0`）的**标签词典与占位符/样板排除口径**（MIT；借则必须加 `THIRD-PARTY-NOTICES.md` 条目）。

**字段来源优先级（写死，勿改序）**：图框属性（Tag 前缀归一）→ TCH overlay 文本（按 X/Y 落入图签窗口）→ 标签-值邻接。缺字段＝空串 + 进 `Missing`，**不猜、不用相邻字段顶替**。

- [ ] **Step 1**: 写失败测试（红）——合成夹具只给图号/比例：断言图名/日期/责任者为**空串且进 `Missing`**；负向：把图名文字移到图签窗口外 → 断言**不得产出**该字段（隔离分支：确认不是被"空集合"提前返回掩盖）；判别力：图名与图号同类标签必须按标签区分，不得互相顶替。
- [ ] **Step 2**: 实现 `TitleBlockExtractor` + overlay 透传；Tag 前缀归一；窗口定位用图框右下角窗口 ∩ titleBlock 层实体簇（自建启发，需在 spec 记录启发式与其边界）。
- [ ] **Step 3**: 标本对照测试（5 标本，标本缺席 `Skip`）；跑受影响测试类；全量门禁；`git diff --check`；提交；派独立审查（重点：缺字段不猜、Tag 归一不误配、窗口启发不吞邻近图框）。

**验收**：合成三用例（缺字段/负向/判别力）红→绿；标本字面值对照通过或标本缺席 Skip 并如实记录；母表 G6-2 行更新；全量门禁绿。

---

### Task 5: G6-3 符号算量子集（旋转/镜像不变指纹 + 竞争分配去重）

**Files:**
- Create: `src/CadAgent.Data/Semantic/InvariantSymbolFingerprint.cs`（**新增**旋转/镜像不变指纹；**不得改** `BlockFingerprint` 既有哈希与归一化）
- Create: `src/CadAgent.Data/Semantic/SymbolTakeoff.cs`（模板匹配 + 竞争分配去重 + 计数/差异输出）
- Modify: `src/CadAgent.Data/Semantic/BlockSymbolMatcher.cs`（对接；保持既有三级判定 `:216-249` 语义不变）
- Test: `tests/CadAgent.Data.Tests/Semantic/`（新增；既有 `BlockSymbolMatcherTests.cs:61-271`、`BlockFingerprintTests.cs` 必须保持绿）
- Docs: 母表 §1.6 G6-3 行、§2 优先级表；写明"子集 + 不整移植理由"

**Interfaces:**
- Consumes: `BlockFingerprint`（`src/CadAgent.Data/Semantic/BlockFingerprint.cs:41`；平移归零 + 最长边归一 + 量化 `:165-189`；`:33` 明示**插入旋转不进块定义**；`Distance` 贪心最近邻 `:959-967`，**无旋转/镜像不变性**）；`BlockSymbolMatcher`（`src/CadAgent.Data/Semantic/BlockSymbolMatcher.cs:45,139`，**internal**；三级判定=哈希精确自动种子 0.9 / 近似仅建议 / 歧义披露 `:216-249`；按块定义分组 `:183-184`；**无碎片聚类、无竞争分配**）；`LegendAccountingExtractor`（`src/CadAgent.Data/ArchInfo/LegendAccountingExtractor.cs:17-98`：图例定义行解析 `:41-66`、框外编号文字计数 `:71-92`、差异/未定义编号披露 `:89,94-95`）；`src/CadAgent.Data/Blocks/BlockInstanceCounter.cs:15`。
- Produces: `SymbolTakeoff` 结果＝按图例模板统计的实例数 + 与图例声明数的 `delta` + `Warnings`（未定义编号、尺寸/歧义一律进 Warnings，不静默）+ 竞争分配后的唯一归属（同一实例不得被两个模板同时计入）。

**范围定案（写进 spec）**：只做 v11.7.0 `symbol_takeoff.rs`（1265 行）的 **Pass2**（不变匹配 + 竞争分配，`:762`）；Pass1（表结构图例提取 `:703`）与 Pass3（0 层聚类 `:864`）**本批不做**。不整移植的理由：连带 `symbol_match.rs`（1492 行，依赖 `rich_ir` + `render::load_cached_doc`）、`dimensions_scale`(GridTableItem)、`scene_ir`、`cad_plugin_api`(RulePack)、rstar RTree（`symbol_takeoff.rs:21-28`）——约 2757 行 + 4 个未移植依赖；而现有 `BlockFingerprint.RawGeometry` / `NormalizedScene` / `ScaleContext` 已能给 Seg/Circ 输入。**不取 v12+（AGPL）任何代码**。

- [ ] **Step 1**: 写失败测试（红）——同一符号的旋转实例、镜像实例、缩放实例必须计数一致（三种变换各一组）；竞争分配：两个相近模板争夺同一实例时，该实例**只归属一个**模板且歧义进 Warnings；差异披露：takeoff 计数与图例声明数不等时 `delta` 非零且进 Warnings（不得静默取整）。
- [ ] **Step 2**: 实现不变指纹（新增类型；旋转/镜像不变；量化口径与既有指纹一致以便对照）+ 竞争分配（按最优匹配唯一归属，冲突披露）+ 计数/差异输出。
- [ ] **Step 3**: 跑 `tests/CadAgent.Data.Tests/Semantic/` 与 `ArchInfo/LegendAccountingExtractorTests.cs`（既有必须绿，证明未破坏精确匹配）；全量门禁；`git diff --check`；提交；派独立审查（重点：不得改既有哈希；歧义必须披露不得静默归属）。

**验收**：旋转/镜像/缩放计数一致；竞争分配唯一归属；差异与歧义进 Warnings；既有符号匹配测试全绿；母表 G6-3 记"子集闭合 + 未做 Pass1/Pass3 理由"；全量门禁绿。

---

### Task 6: G3-11 s1 真机 Verified —— harness 就绪（取证执行需用户先关闭 AutoCAD）

**Files:**
- Create/Modify: `tests/CadAgent.Adapters.Acad.Tests/TchLiveVerifierTests.cs`（现有真机用例只跑 s3 且只走 `WriteIdentity`：`:647-679`；新增 **s1 变体**走 `WriteForDelivery` + `TchLiveVerifier.Gate(deadline)` `:91`）
- Modify（仅接线，不改判定）: 必要时 `src/CadAgent.Adapters.Acad/TchLiveVerifier.cs`（`Verify:98`、真机会话 `AcadLiveSession:417`）
- Docs: 母表 §1.3 G3-11 行、§2 优先级表；写回 spec `:254`（证据缺口）、`:206`（不得把未验证写成通过）

**Interfaces:**
- Consumes: `WriteForDelivery`（`src/CadAgent.Data/Writeback/TchWritebackService.cs:104`；未注入 `liveVerify` 即 Rejected `:111-119`；门禁③ 判定 `:330-355`；通过才落盘 `:358-362`）；`TchLiveVerifier`（`src/CadAgent.Adapters.Acad/TchLiveVerifier.cs:38`）；既有实例守卫 `src/CadAgent.Core/Cad/VendorGuard.cs:18-27`（已有实例时 10s 后抛）；Verified 三判据：无修复框且探针有有效观测 `:188-218`、COM ModelSpace 计数＝文件基线 `:220-227`、句柄抽样 100% 命中 `:232-252`；超时/打开失败/不可用 → **Blocked**。环境：`CADAGENT_RUNTIME=acad`（`TchLiveVerifierTests.cs:653`）。
- Produces: s1 取证 harness（可重复执行、证据落 `outputs/tch-writeback-acceptance/`）+ 一份**如实**的取证结论（Verified 或 Blocked 原文）。

**已知前提（勿再探）**：s1 标本 `outputs/spike-xindu/drawings/arch/1114-建施-低碳中心+洗车房__t8_t8_t8.dwg`（定位 `TarchGolden.cs:42`）；s1 identity 往返 + 门禁①② 通过、`Dropped` 空（`TchIdentityRoundTripTests.cs:96-118`、`TchRoundTripGateSpecimenTests.cs:55-95`）；已知写回阻断只针对其它标本（elec01/02 重复句柄、arch1p 类号重排、notext TableEntity）；s1 仅"AC1027 加密路无 span → 可改字段 71.0%"（spec `:268`），不影响可写回。**硬阻断**：当前 AutoCAD 2017 正在运行（PID 25656）→ 守卫必抛；且历史上有 2017 授权提示框干扰自动化存盘。

- [ ] **Step 1**: 写 s1 harness（默认 **Skip**，除非显式开关 + `CADAGENT_RUNTIME=acad`）：走 `WriteForDelivery` + `TchLiveVerifier.Gate(deadline)`，证据（报告 + 产物 dwg）落 `outputs/tch-writeback-acceptance/`（不入 git），并对 Blocked 情形落**原文**。
- [ ] **Step 2**: 在**不启动 CAD** 的前提下验证 harness 的静态正确性（编译 + 非真机路径单测：未注入 liveVerify → Rejected；注入假 verifier → 判定路径可跑）。
- [ ] **Step 3**: 全量门禁（harness 默认 Skip，不影响数字）；`git diff --check`；提交；派独立审查。
- [ ] **Step 4（需用户授权，停下等待）**: 请用户关闭正在运行的 AutoCAD 2017 后，再执行真机取证；若不可用，交付**诊断报告**（Blocked 原文 + 守卫/授权原因）+ 明确 deferred 理由 + 缺口披露（照 spec `:254` 格式），**不得**把未验证写成通过。

**验收**：harness 就绪且默认不触发真机；非真机路径有测试钉住；取证结论如实（Verified 需三判据全过并归档证据，否则 Blocked 原文 + 披露）。

---

### Task 7: deferred Minors 收口波（P0 批次 6 条小项）

**Files:**
- Modify/Test: `tests/CadAgent.Data.Tests/Writeback/`（第 1 条判别力反例）、`tests/CadAgent.Cli.Tests/DeepReadPreflightTests.cs`（第 2 条顺序断言）、`tests/CadAgent.Cli.Tests/TchOverlaySidecarCliTests.cs` + `src/CadAgent.Cli/CommandRouter.cs`（第 4 条侧车条件保存 / 回退用例）
- Docs: `docs/superpowers/specs/2026-12-24-dim-audit-design.md`（第 3 条）、`docs/superpowers/specs/2026-12-31-tolerance-audit-design.md`（第 6 条）、字体门协议文档（第 2 条"文档仍旧来源"）
- Ledger: `.superpowers/sdd/2026-12-31-capability-gap-p1-batch/progress.md`

**Interfaces:**
- Consumes: P0 批次 ledger `.superpowers/sdd/2026-12-31-capability-gap-p0-batch/progress.md` 的 Minor 条目（`:20`、`:22`、`:25`、`:27`、`:28`、`:30`）。
- Produces: 6 条小项各自的"已修 + 用例"或"维持 deferred + 理由"结论。

**逐条口径（照做，勿扩大范围）**：
1. **门禁② 豁免判别力残留**（ledger `:20`）：补一条反例测试——把 `src/CadAgent.Data/Writeback/TchWritebackService.cs:309-314` 调用处**内联**为类型级豁免时，混合场景测试必须红（做「改坏→必红→还原」探针并把探针结果写进报告；探针代码不得留在提交里）。
2. **T2 五项**（ledger `:22`）：④协议文档补齐新发现来源（**改**）；⑤UDC 用例补顺序断言（**改**）；①双注册表扫描/次、②UDC 发现略宽、③新旋钮 `CADAGENT_TANGENT_ROOTS` —— 逐条判"改/维持"并写理由（默认维持，除非改动 ≤10 行且有测试可钉）。
3. **T3 两项**（ledger `:25`）：dim-audit §7 首条坐标帧 bullet 标为路线史；指针写法统一（docs-only）。
4. **T4 四项**（ledger `:27`）：①侧车每次读命令重存 → 改条件保存（内容变化才写）或维持 + 理由；②源无 TCH 时损坏侧车不自愈 → 补自愈或维持 + 理由；③Save 源哈希窗口 → 维持 + 理由；④回退用例补"源重建含 TCH"覆盖（**改**）。
5. **"不重建"判别用例标本门控**（ledger `:28`）：补一条**合成**对照用例（不依赖标本），使判别力在标本缺席时仍成立。
6. **T5 两项**（ledger `:30`）：容差审计 §1 第 4 行"1e9 余量"措辞按实测修正（不得夸大）；报告中门禁数字标注"由 runner 提供"。

- [ ] **Step 1**: 逐条写失败测试/文档改动（红）——第 1、2⑤、4④、5 条必须有测试；第 3、6 条为 docs-only。
- [ ] **Step 2**: 实现最小改动；第 1 条执行「改坏→必红→还原」探针并记录。
- [ ] **Step 3**: 跑受影响测试类；全量门禁；`git diff --check`；提交；派独立审查（重点：探针代码已删除；维持项理由成立）。

**验收**：6 条各有结论（已修+用例 / 维持+理由）；无探针残留；全量门禁绿。

---

### Task 8: 母表与遗留台账收口（docs-only）

**Files:**
- Modify: `docs/superpowers/specs/2026-12-31-capability-gap-remediation-design.md`（§1.1 G1-1、§1.3 G3-6/G3-7/G3-11、§1.6 G6-2/G6-3、§2 优先级表、§3 批次状态、§4 披露节）
- Modify: `docs/superpowers/specs/2026-12-30-tch-writeback-pipeline-design.md`（残差表 `:254`-`:383` 中与本批相关行的处置）
- Ledger: `.superpowers/sdd/2026-12-31-capability-gap-p1-batch/progress.md`（19 条 deferred Minors 处置表）

**Interfaces:**
- Consumes: Task 1–7 的结论与证据路径；P0 批次 ledger；写回 spec 残差表。
- Produces: 母表状态与实际一致；**19 条 deferred Minors 逐条有处置**（并入本批任务 / 最小替代交付 / 继续 defer + 理由）。

**必须落盘的口径**：
- G1-1 **已闭合**：PR#74 已 squash 合入 main（`befbf91`），本地 main 同步 `7a0cb46`（母表 §1.1/§2 原文仍写"在途/未合"，须改）。
- G6-5 **export 侧仍未做**（依赖 G6-1②），不得因 CLI 侧闭合而写成整体闭合。
- 写回 spec 13 条残差中：与 G3-6 重叠的（`:258` 重复句柄根因）→ 并入 Task 1/2；与 G3-7 重叠的（`:281` TableEntity）→ 并入 Task 3；与 G3-11 重叠的（`:254` 门禁③ 证据）→ 并入 Task 6；其余（`:255` 修复框标题针启发式未用真机损坏样本校准、`:257` Ver18Set=18 特判未复核 / `g_nSaveTArchVer` 未追、`:259` AC1018 文本保真未判定、`:262` 门禁③ 库级 opt-in、`:263` `TchKernelParams` 未被写回消费、`:343` 类号只校验唯一且≥500、`:345` 直通对象 reactor 引用、`:346`/`:381` 字段指纹仅覆盖 DimensionAssociation、`:347` 句柄抽样上限 64、`:382` `CadWriterBase` 类号冲突 / `RawObjectWriteback` 类名不一致异常无单测、`:383` `WriteForDelivery` 登记放行确认仅判定函数层验证）→ 逐条写"继续 defer + 理由 + 触发条件"。
- 不把披露项写成已修；不删历史数字与路线史。

- [ ] **Step 1**: 按上述口径改母表与写回 spec；把 19 条处置表写进 ledger。
- [ ] **Step 2**: `git diff --check`；确认无代码/测试/golden 改动（`git diff --stat` 仅 docs + ledger）；提交；派独立审查（重点：状态与实际一致、披露项未被写成已修）。

**验收**：母表 §1/§2/§3/§4 与实际一致；19 条 Minors 全部有处置；docs-only；全量门禁不变。

---

## 执行顺序与共享面（pre-flight）

| 任务 | 与谁共享文件/接口 | 结论 |
| --- | --- | --- |
| T1 vs T2 | `DwgObjectWriter.cs`、`TchWritebackService.cs`、Writeback 测试 | 严格串行；T2 仅在 T1 判定为 (b) 时执行 |
| T1/T2 vs T3 | `TchWritebackService.cs`（写前闸 Reason）、Writeback 测试 | 串行；T3 不改判定，只补测试/文案 |
| T4 vs T5 | 都在 `src/CadAgent.Data`，但 T4=ArchInfo+Sheets、T5=Semantic；T5 可能读 `LegendAccountingExtractor` | 串行派发，无文件冲突 |
| T6 vs T1–T5 | `tests/CadAgent.Adapters.Acad.Tests`（独立项目） | 无冲突；T6 真机执行需用户授权 |
| T7 vs T1–T3 | Writeback/Cli 测试 | 串行；T7 第 1 条依赖 T1 未改动的调用处 |
| T8 | docs only | 最后执行 |

自洽性：每个任务都写明 Files + 验收；T2 的条件性前置已写明；T6 的外部阻断（AutoCAD 运行中）已写明为"停下等待用户"。
