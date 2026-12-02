# 验收可信度后续补强实施计划（2026-12-02）

> 关联 spec：`docs/superpowers/specs/2026-12-02-acceptance-followups-design.md`
> 基线：main `d484450`（PR#38 已合并）。

## Global Constraints

- 每个任务先写失败测试（RED）再实现；禁止为绿灯放宽验收口径。
- 不把真实 DWG/overlay/audit.db/报告/绝对路径写入 git；临时件只放 `%TEMP%` 或 `outputs/`（gitignored）。
- 提交身份仅用环境变量 `Fake-msn`；push/PR/合并逐次授权。
- 2D 建筑施工图口径；不承诺 3D 模型语义。

---

### Task 1（P0）：GreenRunner 决策 case 崩溃防护

**Files**：`tools/CadAgent.Acceptance/GreenRunner.cs`、`GreenRunner.Support.cs`、`GreenRunnerTests.cs`

- [ ] RED：构造 Decision 含 null Target/Value，断言 Run 返回 Fail/1（含 `green-decision` 失败 case），不得异常逃逸。
- [ ] 将决策 case 创建纳入 RunCase 包装（或对字段做 null 守卫并生成失败 case）。
- [ ] GREEN：聚焦 GreenRunnerTests + Acceptance 全套。

### Task 2（P0）：裁定器阶段二部分写入契约化

**Files**：`AcceptanceAdjudicator.cs`、`AcceptanceAdjudicatorTests.cs`

- [ ] RED：注入在 Commit 中途抛异常的 IAuditStore；断言 Errors 非空、结果为失败、异常不逃逸，且已写入项在 Errors 中可定位。
- [ ] 明确契约：校验阶段全量零写入；提交阶段失败逐项捕获并转 Errors（文档注释 + spec 加注）。
- [ ] GREEN。

### Task 3（P0）：`acceptance-auto:` 冒充修复

**Files**：`src/CadAgent.Core/SemanticModel.cs`、`ConventionLibrary.cs`、`AcceptanceAdjudicator.cs`、相关测试

- [ ] RED：手工映射 `ConfirmedBy="acceptance-auto:fake"` 且新增来源字段为 Human 时，rescan 仍应为 HumanConfirmed。
- [ ] 为 `LayerMapping` 增加可选来源字段（默认 Human；JSON 旧值兼容），验收写入 Automated；`IsAcceptanceAutoMapping` 以来源为准（前缀仅作旧数据回退）。
- [ ] 覆盖：真实样本重扫 provenance、旧 overlay 反序列化、人工映射不变。
- [ ] GREEN（Data + Acceptance）。

### Task 4（P1）：指纹失败原因词表统一

**Files**：`BlockSymbolMatcher.cs`、`RealBlockFingerprintTests.cs`、spec 词表

- [ ] RED：9 层链真实块断言 reason=“指纹预算超限”；TransformOverflow 归入同词表或独立词并更新测试。
- [ ] 同步真实块 reason 断言集合与文档词表。
- [ ] GREEN（Data）。

### Task 5（P1）：AutoSeed 证据/类别强校验

**Files**：`AcceptanceAdjudicator.cs`、`AcceptanceAdjudicatorTests.cs`

- [ ] RED：overlay 中存在同类但 evidence 不匹配（非 acceptance 前缀/不同符号）的 GeometryInference 标注时，AutoSeed 应报 `annotation-mismatch`。
- [ ] 校验 handle 对应标注的 evidence 前缀/符号名与 seed 一致，且 class 解析一致。
- [ ] GREEN。

### Task 6（P1）：CorpusRunner 失败分支与去重策略测试

**Files**：`CorpusRunner.cs`、`CorpusRunnerTests.cs`

- [ ] RED：TRX 目录不可读（文件占位目录）、聚合哈希失败（锁定文件）两条分支产生 `trx` Failed。
- [ ] 跨项目同名用例：断言 evidence.project 区分，并在报告文档注明“Id 非全局唯一”。
- [ ] `--solution` 扩展名校验（仅 `.sln`）与错误码测试；超时参数化（默认 30 分钟）测试。
- [ ] GREEN。

### Task 7（P1）：Green 正例与清理失败

**Files**：`GreenRunner.cs/Tests`

- [ ] RED：干净树 + allowDirty=false → Pass；清理失败（注入删除失败 seam）→ `green-cleanup` Failed、liveGreenExecuted=false、保留 basename。
- [ ] 决策 evidence 补候选字段（symbol/candidates/distance）；重复 decision id 策略（去重或证据区分）并测试。
- [ ] GREEN。

### Task 8（P1）：Markdown 渲染去重

**Files**：`Program.cs`、`AcceptanceReportWriter.cs`、新增 `ReportMarkdownRenderer`、测试

- [ ] RED：同一报告经 CLI `report --format markdown` 与 Writer 渲染字节级一致。
- [ ] 抽取公共渲染器，两处调用；补 Writer/CLI 等价测试。
- [ ] GREEN（Acceptance）。

### Task 9（P2）：符号指纹清单与深层披露

**Files**：`outputs/acceptance`（不入库）、验收报告字段、指纹注释

- [ ] 生成 `block-symbol-hashes.tsv`（name/file/hash）并与场景符号逐项比对；验收可复现实验记录。
- [ ] 深度/预算/TransformOverflow 在报告 Evidence 中披露块名与原因。
- [ ] 块级 Polyline3D/Dimension/3DFace 策略裁定：默认“忽略并计数披露”，不参与哈希；若需参与另立切片。

### Task 10（P2）：真实标本矩阵与 CI

**Files**：`.github/workflows/acceptance.yml`、`docs/verification/acceptance-credibility-protocol.md`、真实 scenario（不入库）

- [ ] 按 spec §3.1 列表逐份导出并执行 scan/green；记录等级/census/歧义/状态与失败原因。
- [ ] hosted：`dotnet test`（排除 RequiresAutoCAD）+ smoke；self-hosted：corpus/green/vision；无产物上传。
- [ ] 环境套件实跑通过后，门禁去掉 `RealVisionScanE2ETests`；`RequiresAutoCAD` 仅在可交互机器纳入并在报告披露。
- [ ] 双门禁前后各一轮证据日志。

## 执行顺序

T1→T2→T3（P0）→ T4→T5→T6→T7→T8（P1）→ T9→T10（P2）。
每完成一个 Task：聚焦测试 → 相关全套 → 单 commit（环境身份）→ 记录于 `.superpowers/sdd/2026-11-30-cad-agent-acceptance-credibility/progress.md`。
