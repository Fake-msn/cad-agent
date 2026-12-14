# 验收/CI 协议（切片 #3）

## 1. CI 等价口径（Task 1 实测）

- CI 运行环境：windows-latest，无真实语料（standards-src 不在 git）。
- 冻结 filter：`FullyQualifiedName!~Zwcad&FullyQualifiedName!~RulePackageDataTests`
- 排除清单（逐条：用例类 / 实测失败首行原因 / 为何环境性）：
  | 排除项 | 实测失败原因 | 判定 |
  |---|---|---|
  | FullyQualifiedName!~Zwcad | live 用例需真机会话 | 环境性 |
  | FullyQualifiedName!~RulePackageDataTests | System.IO.DirectoryNotFoundException：Could not find a part of the path '...\standards-src\extraction-electrical.md' / '...\standards-src\extraction-model.md'（RulePackageDataTests 比对 extraction 语料逐字摘录） | 环境性：真实语料/夹具不在 git |
- 无语料态实跑结果：3259 通过 / 0 失败 / 39 跳过
- 有语料态（本机）复跑结果：3265 通过 / 0 失败 / 39 跳过
- 口径差异结论：CI 与本机门禁的覆盖差仅为上述环境性项；本机门禁未被放宽。

## 1b. 本地等价门禁（CI 平台不可用时兜底）

```bash
dotnet restore CadAgent.sln
dotnet build CadAgent.sln --no-restore -v q --nologo
dotnet test CadAgent.sln --no-build --nologo -v q --filter "FullyQualifiedName!~Zwcad&FullyQualifiedName!~RulePackageDataTests"
dotnet run --project tools/CadAgent.Acceptance -- run --profile smoke --out outputs/acceptance-3/smoke-local
```

（与 ci.yml/acceptance.yml 同口径；报告落 outputs/ 不入 git。）
