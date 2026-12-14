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
