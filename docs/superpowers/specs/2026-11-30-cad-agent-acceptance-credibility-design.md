# CAD Agent 验收可信度切片设计

日期：2026-11-30
状态：设计已确认，实现计划已生成
分支：待从 `main` 新建
关联：`2026-11-27-item3-generalization-design.md`（CI 盲区与性能/保真残余）、`2026-11-20-cad-agent-terminal-design.md`（真实 Green 事务缺口）

---

## 1. 背景与问题

项1～3已合并 main（PR#37=`c1fbc9a`），但当前“绿色门禁”仍有三类可信度缺口：

1. **语料缺席假绿**：真实语料位于 gitignore 的 `outputs/`，`CorpusTestLocator` 在根目录缺失时返回空表，测试体直接 `return`，xUnit 2.5.3 将其记为 Passed 而非 Skipped。
2. **跨机复跑缺契约**：已有 manifest 长度/SHA 校验和 PerfBaseline 语料发现，但缺独立验收命令、统一报告、环境指纹和明确的失败语义。
3. **真实 Green 只闭合部分事务**：已有 `intake Green → scan → 单层 map → add-text → 审计 → rollback` 自动闭环；34 层与 9 块历史人工映射未形成可持续复跑的全量验收。

本切片不修性能 MISS，不改生产权限模型；它把“到底跑没跑、跑的是哪份数据、失败为何失败”变成可机器判定、可跨机复跑的证据链。

## 2. 目标与非目标

### 2.1 目标

- 新增开发期验收 CLI `CadAgent.Acceptance`，与生产 CLI 隔离。
- 真实语料缺失时默认 fail-closed；只有显式 `smoke` 可不执行真实语料并返回成功。
- 统一 corpus manifest 的创建、校验与跨机复跑契约。
- 在隔离副本上全量自动裁定真实 Green 的层/块映射，并完成 map → tx → verify → rollback。
- 输出固定 JSON/Markdown 报告，记录输入指纹、环境、逐项状态和失败证据。
- 将 xUnit 真实语料用例改为真正 Skipped，消除“Passed 冒充已执行”。
- 提供 Qoder 本地技能包装，不依赖当前已耗尽的 GitHub Actions 额度。

### 2.2 非目标

- 不把性能阈值变成验收门禁；`CadAgent.PerfBaseline` 继续非门禁。
- 不修改生产 CLI/View 的人工确认、责任绑定或权限模型。
- 不自动提交、上传或入库真实 DWG、法院归档文件、真实映射清单。
- 不调用 COM、天正桥或 LLM；本切片只验收纯文件/确定性语义链。
- 不在本切片执行 GitHub Actions；未来可用同一 CLI 接入。

## 3. 已确认决策

1. 承载形态＝独立 `CadAgent.Acceptance` CLI + Qoder 技能薄包装。
2. 第一批全量纳入真实 Green；自动裁定仅允许发生在隔离验收副本。
3. 真实语料不进入 CI；本地技能与未来 CI 共用同一契约。
4. 验收命令默认失败；显式 `smoke` 才允许真实语料 NOT_RUN。
5. 自动裁定必须确定性：唯一候选才确认，同分/无候选/代理项失败，不得静默略过。

## 4. 总体架构

```text
Qoder skill: cad-agent-acceptance
            │  仅解析用户意图、拼装显式路径、调用 CLI、展示摘要
            ▼
CadAgent.Acceptance（开发期 Exe）
  ├─ manifest create / verify
  ├─ profile smoke       → 合成契约与负例
  ├─ profile corpus      → 12 图泛化不变量
  └─ profile green       → 隔离副本全量自动裁定 + 事务闭环
            │
            ├─ 复用 CadAgent.Cli / CommandRouter
            ├─ 复用 CadAgent.Data / SemanticOverlay / DrawingSession
            └─ 复用 CadAgent.Core / Audit / Snapshot / Hash
```

生产项目不得引用 `CadAgent.Acceptance`。验收工具可以引用生产项目，但反向依赖为零。

现有 `CadAgent.PerfBaseline` 与验收工具并列：性能工具回答“快不快”，验收工具回答“是否在同值输入上正确执行”。两者可复用 manifest 校验代码，但报告与退出码语义分离。

## 5. 命令契约

### 5.1 命令

```text
cadagent-acceptance manifest create --root <dir> --out <json> --corpus-id <id>
cadagent-acceptance manifest verify --manifest <json> --root <dir>
cadagent-acceptance run --profile smoke|corpus|green --out <dir> [inputs...]
cadagent-acceptance report --input <report.json> --format json|markdown [--out <file>]
```

- `manifest create` 要求根目录下恰有 `design/`、`structure/`、`plumbing/` 三个角色目录，分别含 4、6、2 个 `.dwg`；生成 v2 manifest，不复制图纸。
- `manifest verify` 只校验，不运行图元测试。
- `run --profile smoke` 不要求真实语料。
- `run --profile corpus` 要求 `--manifest` 与 `--root`；默认从当前仓库定位 `CadAgent.sln`，可用 `--solution` 显式覆盖。
- `run --profile green` 要求 `--scenario`、`--specimen-root` 与 `--work-root`；scenario 的 `specimen.relativePath` 相对 `--specimen-root`，`skillDirs` 相对 scenario 文件。可用 `--specimen` 显式覆盖单个标本路径，但 SHA 必须一致。
- `--out` 必须为空目录或不存在；拒绝覆盖历史证据。
- `corpus` 与 `green` 默认要求 git 工作树干净，确保报告提交号唯一对应被测树；开发期可用 `--allow-dirty` 显式放行，报告标 `dirtyTree=true`。
- 标准输出默认人读摘要；`--json` 输出机器摘要。完整报告始终写盘。

### 5.2 退出码

| 退出码 | 含义 |
|---|---|
| 0 | PASS：所有必需用例执行并通过；smoke 可真实语料 NOT_RUN |
| 1 | FAIL：任一已执行必需用例失败，或输入指纹/安全不变量被破坏 |
| 2 | NOT_RUN / PARTIAL：必需前置缺失，部分或全部必需用例未执行 |
| 3 | 参数、schema、路径或输出目录契约非法 |

任何 `FAIL` 都不得被后续步骤吞掉；任何 `NOT_RUN` 都不得显示为绿色通过。

## 6. 状态模型与报告

### 6.1 总体状态

- `PASS`：所有必需用例执行且通过；允许显式可选跳过，但报告必须列出。
- `FAIL`：至少一个已执行必需用例失败。
- `NOT_RUN`：零个必需用例执行，原因均为前置缺失。
- `PARTIAL`：部分必需用例执行并通过，剩余必需用例因前置缺失未执行。

### 6.2 用例状态

`Passed`、`Failed`、`Skipped`、`MissingPrerequisite`。

每个用例记录：`id`、`profile`、`status`、`reason`、`durationMs`、`inputSha256`、`stdoutRef`、`stderrRef`、结构化 `evidence`。

### 6.3 报告文件

`report.json` 固定包含：

- `schemaVersion`、`runId`、`profile`、`overallStatus`、`exitCode`。
- `startedAtUtc`、`finishedAtUtc`、`durationMs`。
- `gitCommit`、`dirtyTree`、`os`、`architecture`、`dotnetRuntime`、`dotnetSdk`。
- `manifestSha256`、`scenarioSha256`、`skillPackageHashes`。
- `testCommand`、`trxSha256`（corpus profile 调用 xUnit 时必填）。
- `realCorpusExecuted`、`liveGreenExecuted`。
- `cases[]` 与 `summary{passed,failed,skipped,missingPrerequisite}`。

`report.md` 必须首屏显示：总体状态、是否执行真实语料、是否执行真实 Green、通过/失败/跳过数、首要失败原因。默认不写绝对路径，只写 basename、相对路径和 SHA；需要本机排障时可由 `--include-paths` 显式开启。

## 7. Corpus Manifest v2

```json
{
  "schemaVersion": 2,
  "corpusId": "same-project-12",
  "expectedFileCount": 12,
  "roleCounts": { "design": 4, "structure": 6, "plumbing": 2 },
  "files": [
    {
      "relativePath": "design/example.dwg",
      "bytes": 123456,
      "sha256": "<64 hex>",
      "role": "design",
      "required": true
    }
  ]
}
```

校验规则：

- `schemaVersion` 必须为 2；`files` 必须恰有 12 项。
- `relativePath` 只能使用 `/`，不得绝对路径、空段、`.`、`..` 或符号链接越界；manifest 与实际文件均不得为 reparse point。
- 实际 `.dwg` 集合必须与 manifest 完全一致；多文件、少文件、额外文件均失败。
- 逐文件校验字节数与 SHA-256；大小写不敏感的十六进制比较。
- `role` 必须为 `design|structure|plumbing`，角色计数必须为 4/6/2。
- `required=false` 只能用于显式可选样本；本切片默认全部 required。
- manifest 本身不包含法院归档绝对路径、用户姓名或项目敏感标识。

现有 PerfBaseline manifest 可继续使用；验收 manifest 由 `manifest create` 单独生成，避免把性能运行作为验收前置。

## 8. Profile 设计

### 8.1 smoke

必需用例：

1. 合成 DXF 的 intake/scan/map/tx/rollback/audit verify 最小闭环。
2. manifest 缺失、数量错误、重复路径、越界路径、长度错误、SHA 错误均 fail-closed。
3. 语料缺失时报告 `realCorpusExecuted=false`，不得出现“真实语料通过”。
4. 输出目录非空、schema 非法、路径穿越返回退出码 3。
5. 源文件只读与临时目录清理不变量。

smoke 不要求真实语料、AutoCAD、天正桥或 LLM。

### 8.2 corpus

先执行 `manifest verify`，通过后调用带 `Category=RealCorpus` trait 的现有 xUnit 用例并解析 TRX；不得在验收工具中复制第二套断言逻辑。运行范围：

- 索引 ↔ 线性命中等价。
- LOD 语义不变。
- 快照 ↔ 画布结构/像素一致性。
- DXF 往返实体数 + 独立语义签名 + 投影哈希。
- census 状态迁移与 sidecar 信任。
- 每图结果写入报告；任一 required 图失败即 FAIL。

性能数据可引用 PerfBaseline，但本 profile 不设性能阈值。

### 8.3 green

#### 输入 scenario

```json
{
  "schemaVersion": 1,
  "specimen": {
    "relativePath": "16#1116_t3.dwg",
    "sha256": "<64 hex>",
    "expectedGate": "Green",
    "expectedCensusTotal": 0
  },
  "autoAdjudication": {
    "enabled": true,
    "scope": "isolated-copy",
    "layerPolicy": "unique-deterministic",
    "blockPolicy": "unique-deterministic",
    "allowProductionWrites": false
  },
  "skillDirs": ["<skill package directory>"],
  "layerRules": [
    { "layer": "DIM_SYMB", "class": "Annotation" }
  ],
  "transaction": {
    "kind": "add-text",
    "params": { "x": 0, "y": 0, "text": "验收闭环", "height": 350, "layer": "<mapped layer>" }
  },
  "assertions": {
    "requireMappedLayersAtLeast": 1,
    "requireMappedBlocksAtLeast": 0,
    "requireNoAmbiguousItems": true,
    "requireAuditChain": true,
    "requireRollbackHash": true,
    "requireSourceBytesUnchanged": true
  }
}
```

#### 执行步骤

1. 校验 scenario schema 与标本 SHA；复制到唯一临时工作区。
2. `intake` 必须返回 Green、census=0。
3. `semantic scan` 使用 scenario 指定的 skill 包。
4. 自动裁定所有层/块候选：
   - 层：scenario 的 `layerRules` 是唯一显式候选来源；按层名精确匹配，必须恰好命中一条规则。无规则、重复规则或规则类非法即失败，不引入隐藏名称启发式。
   - 块：精确指纹可自动确认；近似仅在唯一候选且距离不超过 `BlockFingerprint.NearThreshold` 时确认；同分/无候选失败。
   - 每个自动决定写入报告：目标、候选、class/symbol、confidence/distance、规则来源。
5. 验收专用 `AcceptanceAdjudicator` 直接更新隔离 overlay：层映射使用非人工 provenance（`LayerInference`），块映射使用 `GeometryInference`，evidence 固定带 `acceptance-auto` 与 runId；同时写入 `acceptance-map` / `acceptance-map-block` 审计事件。不得调用会 stamp `HumanConfirmed` 的生产 `semantic map/map-block`。
6. rescan；按 scenario 断言映射数、剩余歧义数和 overlay 状态。
7. 执行最小 `add-text` 事务；要求 tx-start/tx-commit、before≠after、验链通过。
8. rollback；要求哈希复原、源文件字节不变、工作副本源 DWG 字节不变。
9. 清理临时工作区；保留报告与脱敏日志引用。

#### 隔离与安全

- 自动裁定逻辑只存在于验收工具；生产 `CommandRouter` 不新增 `--auto-confirm`。
- 验收工具通过现有公开/内部服务调用或子进程运行现有命令，但所有副作用限定在临时项目目录。
- 源文件以只读方式打开和复制；运行前后都校验 SHA。
- 不使用 COM、天正桥、LLM 或网络。
- 临时目录使用 GUID；失败也执行清理；清理失败写 WARN 和保留目录路径到报告。

## 9. xUnit 真实语料门控

- Data.Tests 已有 `Xunit.SkippableFact`；View.Tests 增加同版本引用。
- 普通 `[Fact]` 真实语料用例改为 `[SkippableFact]`；`[AvaloniaFact]` 用例使用 `CorpusAvaloniaFactAttribute`，在发现阶段仅当 `CorpusTestLocator.Resolve()==null` 时设置 `Skip`，语料存在但损坏仍进入执行并 FAIL。
- 所有真实语料方法加 `[Trait("Category", "RealCorpus")]`；Green 事务用例加 `[Trait("Category", "RealGreen")]`。
- 语料根存在但 manifest/文件校验失败时不得 Skip，必须抛错并 FAIL。
- “根目录缺失”与“根目录存在但数据损坏”是两种状态：前者 Skipped，后者 Failed。
- 常规 `dotnet test` 允许真实语料 Skipped；验收 CLI 的 `corpus` profile 对同样缺失返回 2。
- `corpus` profile 通过 `dotnet test --filter "Category=RealCorpus" --logger trx` 调用现有测试并解析 TRX，不复制断言逻辑。

## 10. 本地技能契约

技能名：`cad-agent-acceptance`。

技能只做：

- 询问或接收显式 `init-manifest|verify|smoke|corpus|green|report` 模式。
- 调用仓库内 `CadAgent.Acceptance`，传入用户指定的 manifest/scenario/输出目录。
- 展示 `report.md` 首屏摘要和报告路径。
- 提醒真实语料未入库、输出目录 gitignore、不得上传敏感文件。

技能不得：

- 自动推断或公开法院归档绝对路径。
- 自动提交、push、合并或修改生产映射。
- 把真实 DWG、audit.db、overlay 或报告上传到外部服务。
- 在未显示 `realCorpusExecuted/liveGreenExecuted` 的情况下宣称“验收通过”。

## 11. 跨机复跑协议

1. 在来源机执行 `manifest create`，仅传递生成 JSON。
2. 目标机放置同值 DWG 与 manifest，执行 `manifest verify`。
3. 使用同一提交号且工作树干净时执行 `run --profile corpus` 或 `green`；`--allow-dirty` 的报告不得作为跨机验收基线。
4. 比较双方 `report.json` 的输入 SHA、用例状态和证据摘要；性能耗时只作观察。
5. 任一 SHA、文件集合、提交号或必需用例状态不一致，即不得宣称复现。

报告不得依赖来源机绝对路径；环境差异通过环境指纹显式披露。

## 12. 测试策略

### 12.1 常规自动化

新增 `CadAgent.Acceptance.Tests`：

- manifest 创建/校验全部分支与边界。
- 状态机与退出码 0/1/2/3。
- smoke 合成闭环。
- 自动裁定唯一候选、同分、无候选、代理项。
- 源 SHA 变化、输出目录非空、路径穿越、清理失败告警。
- 报告脱敏与 `realCorpusExecuted/liveGreenExecuted` 标志。
- 生产项目无验收工具反向依赖。

### 12.2 真实语料门控

- `corpus` 由本地技能显式运行。
- `green` 由本地技能显式运行，要求真实 T3 标本与 skill 包在场。
- xUnit 中对应用例允许 Skipped，但不得以 Passed 代替。

### 12.3 验收通过标准

- 全解决方案测试通过；真实语料类用例在无语料时显示 Skipped。
- `smoke` 返回 0，报告明确真实语料未执行。
- 本机 `corpus` 返回 0，12/12 required 图通过。
- 本机 `green` 返回 0，自动裁定、事务、验链、rollback、源字节不变量全部通过。
- 输出报告可由另一人在不读取本机绝对路径的情况下复核输入 SHA 与结论。

## 13. 风险与权衡

- **自动裁定仍可能猜错**：只接受唯一确定性候选，歧义即失败；报告保留每个候选供人工复核。
- **真实语料不能进 CI**：CI 只能证明契约与合成路径，不能证明真实图纸；报告用 `realCorpusExecuted=false` 明确区分。
- **新增工具项目成本**：换取生产 CLI 纯净、未来 CI 可复用和清晰退出码。
- **跨机环境差异**：只保证输入与逻辑契约可复跑，不承诺性能数字跨机一致。
- **真实 Green 仍为单项目样本**：通过只表示该标本身份与事务链正确，不外推为任意天正图已完全解析。

## 14. 交付清单

- `tools/CadAgent.Acceptance` 与 `tests/CadAgent.Acceptance.Tests`。
- Corpus manifest / Green scenario JSON Schema。
- xUnit 真实语料 `SkippableFact` 改造。
- Qoder `cad-agent-acceptance` 技能。
- 验收协议文档与本机真实证据目录。
- 全量门禁、smoke、corpus、green 四类结果记录。
