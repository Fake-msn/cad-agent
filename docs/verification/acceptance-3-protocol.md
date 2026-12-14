# 验收/CI 协议（切片 #3）

## 1. CI 等价口径（Task 1 实测）

- CI 运行环境：windows-latest，无真实语料（standards-src 不在 git）。
- 冻结 filter（方法级，最小排除）：`FullyQualifiedName!~Zwcad&FullyQualifiedName!=CadAgent.Data.Tests.RulePackageDataTests.ElectricalPackage_Excerpts_Verbatim_FromExtraction&FullyQualifiedName!=CadAgent.Data.Tests.RulePackageDataTests.ModelPackage_Loads_OneRule_FileNaming_ExcerptVerbatim`
- filter 单一真相为 `.github/ci-test-filter.txt`（ci/acceptance 两 workflow 共用）
- 排除清单（逐条：用例 / 实测失败首行原因 / 为何环境性）：
  | 排除项 | 实测失败原因 | 判定 |
  |---|---|---|
  | FullyQualifiedName!~Zwcad | live 用例需真机会话 | 环境性 |
  | FullyQualifiedName!=CadAgent.Data.Tests.RulePackageDataTests.ElectricalPackage_Excerpts_Verbatim_FromExtraction | System.IO.DirectoryNotFoundException：Could not find a part of the path '...\standards-src\extraction-electrical.md'（比对 extraction 语料逐字摘录，RulePackageDataTests.cs:107 File.ReadAllText） | 环境性：真实语料不在 git |
  | FullyQualifiedName!=CadAgent.Data.Tests.RulePackageDataTests.ModelPackage_Loads_OneRule_FileNaming_ExcerptVerbatim | System.IO.DirectoryNotFoundException：Could not find a part of the path '...\standards-src\extraction-model.md'（比对 extraction 语料逐字摘录，RulePackageDataTests.cs:184 File.ReadAllText） | 环境性：真实语料不在 git |
- 不入排除（如实标注）：RulePackageDataTests 类内其余 4 方法（ElectricalPackage_Loads_FourRules_ManifestExact_AliasesEmpty、ElectricalPackage_CheckTypesAndGrades_MatchCheckers、ElectricalPackage_Whitelists_Exact_14_11_11_D9Order、BothPackages_ComposeWithBuiltin_NoIdCollision）无语料可通过（examples 包在 git），不属环境性项，照常入 CI。
- 无语料态（standards-src 改名移走）实跑结果：3263 通过 / 0 失败 / 39 跳过
- 有语料态（本机）复跑结果：3263 通过 / 0 失败 / 39 跳过
- 口径差异结论：CI 与本机门禁的覆盖差仅为两个需语料的方法；本机门禁未被放宽。

## 1b. 本地等价门禁（CI 平台不可用时兜底）

```bash
dotnet restore CadAgent.sln
dotnet build CadAgent.sln --no-restore -v q --nologo
dotnet test CadAgent.sln --no-build --nologo -v q --filter "FullyQualifiedName!~Zwcad&FullyQualifiedName!=CadAgent.Data.Tests.RulePackageDataTests.ElectricalPackage_Excerpts_Verbatim_FromExtraction&FullyQualifiedName!=CadAgent.Data.Tests.RulePackageDataTests.ModelPackage_Loads_OneRule_FileNaming_ExcerptVerbatim"
dotnet run --project tools/CadAgent.Acceptance -- run --profile smoke --out outputs/acceptance-3/smoke-local
```

（与 ci.yml/acceptance.yml 同口径；报告落 outputs/ 不入 git。）

## 2. 三 profile 跑批记录（Task 5 实测，2026-12-14）

| profile | 执行 | passed | failed | skipped | 报告位置 | 备注 |
|---|---|---|---|---|---|---|
| smoke | 是 | 15 | 0 | 0 | outputs/acceptance-3/smoke | 含两新链 + 合并前补强负路径 clause-verify-tampered（2026-12-15 复跑 15/0/0，smoke-premerge） |
| corpus | 否 | - | - | - | outputs/acceptance-3/corpus | 未执行（缺 manifest/语料根） |
| green | 否 | - | - | - | outputs/acceptance-3/green | 未执行（缺 scenario/真机会话） |

失败用例清单（如有，逐条 id + reason 摘要）：无

corpus/green 后续执行用法（供用户补跑；不造 manifest、不伪造通过）：

- 建清单：`manifest create --root <dir> --out <json> --corpus-id <id>`；校验：`manifest verify --manifest <json> --root <dir>`；跑批：`run --profile corpus --manifest <json> --root <dir> --out outputs/acceptance-3/corpus`
- green：`run --profile green --scenario <json> --specimen-root <dir> --work-root <dir> --out outputs/acceptance-3/green`（需真机会话；未授权/无会话则跳过记录，不得 kill 他方 CAD 会话）

## 3. 两新链结果

| 链 | 用例 | 状态 | 变异自证 |
|---|---|---|---|
| 布灯 | lighting-propose / lighting-confirm / lighting-write | Passed / Passed / Passed | 夹具块名 LAMPX→lighting-write Failed（块预检）（已实测） |
| 条款 | clause-index / clause-search / clause-verify | Passed / Passed / Passed | 改已建 clause-index.json 摘录→clause-verify Failed（「Text 未在源文件逐字出现」）（已实测） |
| 条款（负路径常驻） | clause-verify-tampered | Passed | R7 索引侧变异固化为常驻 case：篡改已建索引摘录后 verify 必须拒绝，反相包装判别（错误放行→Failed）；与 #7 Verify_TamperedText_FailsExitOne 同机制（合并前测试补强，2026-12-15） |

## 4. 未执行项与边界

- 真机协议批量执行（#6/#1/#7 逐图记录表）不在本切片。
- corpus/green 以本机实跑为准；CI 无语料，不等价（见 §1）。
- CI 首次实跑结论：**已通过**（2026-12-14，PR#48 首跑，run 49373399163，windows-latest build-and-test pass，3m38s；无 AutoCAD 环境未暴露差异，未追加排除——口径校准站住）。
- acceptance.yml 手动触发结论：**已通过**（2026-12-15，合并进 main 后 `gh workflow run acceptance.yml`，run 49384911906，smoke job 3m39s pass；artifact `acceptance-smoke-report` 可下载，下载实测 15/15 case Passed（含两新链+负路径，CI 无语料态）且 report.json/md 脱敏两查 paths-ok+hostname-ok。合并前实证 workflow_dispatch 404 的前置问题已随合并消除）。

## 5. 脱敏校验（交付物口径）

- 检查对象：本协议文档、spec 回填、`outputs/acceptance-3/**/report.json|report.md` 等**交付物**。
- 检查口径（稳健，任意盘符，勿只查单个盘符字母）：`grep -rlE '[A-Za-z]:[\\/]' <对象>` 与机名 `$(hostname)` 两查，命中即不通过。
- 实测（2026-12-14）：交付物 paths-ok + hostname-ok。
- 实测（2026-12-15）：acceptance.yml artifact（report.json/md）两查 paths-ok + hostname-ok。
- 边界：`outputs/acceptance-3/r1/run*.log` 为 Task 1 口径校准的**原始跑批日志**（本地证据件、非交付物、不入 git），按其性质含本机临时路径——不适用交付物脱敏检查，仅作证据留存。
