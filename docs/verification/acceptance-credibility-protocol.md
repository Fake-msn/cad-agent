# 验收可信度跨机复跑协议

适用版本：`CadAgent.Acceptance`（`tools/CadAgent.Acceptance`，报告 `schemaVersion=1`、corpus manifest `schemaVersion=2`、green scenario `schemaVersion=1`）。
设计依据：`docs/superpowers/specs/2026-11-30-cad-agent-acceptance-credibility-design.md`。
本协议只描述**开发期本地/跨机**验收；真实语料与真实标本不进入 CI、不入库。

---

## 1. 退出码与状态定义

| 退出码 | 总体状态 | 含义 | 典型触发 |
| ---: | --- | --- | --- |
| 0 | `Pass`（PASS） | 全部必需用例执行并通过 | smoke 闭环绿；corpus 真实语料执行且有结果；green 全链通过 |
| 1 | `Fail`（FAIL） | 任一已执行必需用例失败，或输入指纹/安全不变量被破坏 | SHA 不符、manifest 集合不一致、裁定歧义、验链失败、回滚未复原 |
| 2 | `NotRun` / `Partial` | 必需前置缺失，全部或部分必需用例未执行 | 语料/manifest 缺失、TRX 零结果、测试被 Skip |
| 3 | 参数非法 | 参数、schema、路径或输出目录契约非法（不写报告） | 缺 `--out`、输出目录非空、scenario 校验失败、未知参数 |

用例级状态（`cases[].status`）：

- `Passed`：真实执行并通过。
- `Failed`：真实执行并失败（`reason` 写明首因）。
- `Skipped`：显式可选跳过，报告必须列出。
- `MissingPrerequisite`：该用例因前置缺失未执行。

硬语义：

- `NOT_RUN` 从不显示为通过；`FAIL` 不被后续步骤吞掉。
- `smoke` 报告不得出现 `realCorpusExecuted=true` 或 `liveGreenExecuted=true`（`report` 命令会拒绝这种报告）。
- `liveGreenExecuted` 只在 green 整体 `Pass` 时为 `true`；corpus 恒为 `false`。
- `realCorpusExecuted` 只在 corpus 有真实执行结果（`Passed+Failed>0`）时为 `true`。

---

## 2. 输入示例与 SHA 校验

### 2.1 corpus manifest v2（完整 12 项示例）

```json
{
  "schemaVersion": 2,
  "corpusId": "same-project-12",
  "expectedFileCount": 12,
  "roleCounts": { "design": 4, "structure": 6, "plumbing": 2 },
  "files": [
    { "relativePath": "design/plan-01.dwg", "bytes": 123456, "sha256": "<64 位 hex>", "role": "design", "required": true },
    { "relativePath": "design/plan-02.dwg", "bytes": 123456, "sha256": "<64 位 hex>", "role": "design", "required": true },
    { "relativePath": "design/plan-03.dwg", "bytes": 123456, "sha256": "<64 位 hex>", "role": "design", "required": true },
    { "relativePath": "design/plan-04.dwg", "bytes": 123456, "sha256": "<64 位 hex>", "role": "design", "required": true },
    { "relativePath": "structure/detail-01.dwg", "bytes": 123456, "sha256": "<64 位 hex>", "role": "structure", "required": true },
    { "relativePath": "structure/detail-02.dwg", "bytes": 123456, "sha256": "<64 位 hex>", "role": "structure", "required": true },
    { "relativePath": "structure/detail-03.dwg", "bytes": 123456, "sha256": "<64 位 hex>", "role": "structure", "required": true },
    { "relativePath": "structure/detail-04.dwg", "bytes": 123456, "sha256": "<64 位 hex>", "role": "structure", "required": true },
    { "relativePath": "structure/detail-05.dwg", "bytes": 123456, "sha256": "<64 位 hex>", "role": "structure", "required": true },
    { "relativePath": "structure/detail-06.dwg", "bytes": 123456, "sha256": "<64 位 hex>", "role": "structure", "required": true },
    { "relativePath": "plumbing/pipe-01.dwg", "bytes": 123456, "sha256": "<64 位 hex>", "role": "plumbing", "required": true },
    { "relativePath": "plumbing/pipe-02.dwg", "bytes": 123456, "sha256": "<64 位 hex>", "role": "plumbing", "required": true }
  ]
}
```

`files` 必须恰 12 项（4 design / 6 structure / 2 plumbing）；下面的命令由 `manifest create` 直接生成，不要手写裁剪版。

校验规则（`manifest verify` 全量执行）：

- `schemaVersion` 必须为 2；`files` 恰 12 项；角色计数必须 4/6/2。
- `relativePath` 只用 `/`，禁绝对路径、空段、`.`、`..`、符号链接/reparse point 越界。
- 实际 `.dwg` 集合与 manifest 完全一致（多/少/额外均失败）；逐文件比对字节数与 SHA-256（hex 大小写不敏感）。
- `role ∈ {design, structure, plumbing}`；本切片全部 `required=true`。

生成（只生成 JSON，不复制图纸）：

```bash
dotnet run --project tools/CadAgent.Acceptance -- manifest create \
  --root <语料根> --out <不存在的 manifest.json> --corpus-id <id>
```

`--out` 目标必须**不存在且唯一**：CLI 用 `File.Move(..., overwrite:false)` 原子写入，目标已存在时直接 `exit 1`（`无法读取或写入文件`），不会覆盖历史清单。二次运行前先显式检查目标（`test -f <out> && echo exists`），或用带唯一后缀的新名字（如 `corpus-manifest-2.json`）。

### 2.2 green scenario v1（最小示例）

```json
{
  "schemaVersion": 1,
  "specimen": {
    "relativePath": "example.dwg",
    "sha256": "<64 位 hex>",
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
  "skillDirs": [],
  "layerRules": [
    { "layer": "DIM_SYMB", "class": "Annotation" }
  ],
  "transaction": {
    "kind": "add-text",
    "params": { "x": 0, "y": 0, "text": "验收闭环", "height": 350, "layer": "DIM_SYMB" }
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

- `specimen.relativePath` 相对 `--specimen-root`；`skillDirs` 相对 scenario 文件所在目录（`[]` 表示只用内置规则）。
- `layerRules` 是**唯一**显式层候选来源，层名精确（大小写不敏感）且唯一；类名必须是已定义的 `SemanticClass`（非 `Unknown`）。
- 未知 JSON 成员一律拒绝（不允许“多写的字段被忽略”）。

### 2.3 SHA 校验命令

```bash
# 单文件（Linux/macOS/Git Bash）
sha256sum <file>

# Windows 原生
certutil -hashfile <file> SHA256

# 目录内容指纹（相对路径 + 内容，按序，与 green 报告的 skill 哈希同口径）
find <dir> -type f -printf '%P\n' | sort | while read -r f; do \
  printf '%s\n' "$f"; cat "<dir>/$f"; done | sha256sum

# 校验报告是否对应同一份 manifest
sha256sum <manifest.json>          # 必须等于 report.json 的 manifestSha256
sha256sum <scenario.json>          # 必须等于 report.json 的 scenarioSha256
```

核对口径：`manifestSha256` / `scenarioSha256` 是**输入文件字节的 SHA-256**；`skillPackageHashes.builtin` 是内置规则 JSON 的 SHA-256，`skillPackageHashes["skill:<包名>"]` 是包目录内容指纹。Corpus 报告的 `trxSha256` 是全部 TRX 按文件名排序后 `name:sha256\n` 拼接再取 SHA-256（含默认文件名，含机器名与时间戳，**只作本次证据指纹**，不作可复现摘要）。

---

## 3. 三个 profile 的完整命令

公共前提：在仓库根执行；`--out` 目录必须不存在或为空；`corpus` / `green` 默认要求工作树干净。

```bash
# 0) 准备输出目录（父目录可先建，具体 --out 子目录由 CLI 创建）
mkdir -p outputs/acceptance
```

```bash
# 1) smoke：合成 DXF 闭环（intake/scan/map/tx/rollback/audit/源字节/清理共 8 个用例），不需要真实语料
dotnet run --project tools/CadAgent.Acceptance -- run --profile smoke --out outputs/acceptance/smoke

# 2) corpus：先整体构建，再把 CLI 产物复制到仓库外执行（子进程 dotnet test 会重建 sln）
dotnet build CadAgent.sln -c Release
mkdir -p <仓库外临时目录>/acceptance-cli
cp -r tools/CadAgent.Acceptance/bin/Release/net8.0/. <仓库外临时目录>/acceptance-cli/
dotnet <仓库外临时目录>/acceptance-cli/CadAgent.Acceptance.dll manifest create \
  --root outputs/perf-baseline/corpus --out outputs/acceptance/corpus-manifest.json --corpus-id same-project-12
dotnet <仓库外临时目录>/acceptance-cli/CadAgent.Acceptance.dll manifest verify \
  --manifest outputs/acceptance/corpus-manifest.json --root outputs/perf-baseline/corpus
dotnet <仓库外临时目录>/acceptance-cli/CadAgent.Acceptance.dll run --profile corpus \
  --manifest outputs/acceptance/corpus-manifest.json --root outputs/perf-baseline/corpus \
  --out outputs/acceptance/corpus
# 需要指定解决方案时追加： --solution CadAgent.sln
# 仅开发期允许脏树时追加： --allow-dirty（其报告不得作为跨机验收基线）

# 3) green：scenario / specimen-root / work-root 必须由用户显式给出，不写入仓库
dotnet run --project tools/CadAgent.Acceptance -- run --profile green \
  --scenario <用户指定 scenario.json> --specimen-root <用户指定标本根> \
  --work-root <临时工作根> --out outputs/acceptance/green
# 单标本覆盖： --specimen <文件>（SHA 必须与 scenario 一致）

# 4) report：读取 report.json 重新渲染（跨机复核用）
dotnet run --project tools/CadAgent.Acceptance -- report \
  --input outputs/acceptance/corpus/report.json --format markdown
dotnet run --project tools/CadAgent.Acceptance -- report \
  --input outputs/acceptance/corpus/report.json --format json --out <新文件>
```

首屏必须展示的三行摘要（缺一不可）：

```text
验收状态：Pass（exit 0）
真实语料未执行（realCorpusExecuted=false）
真实 Green 未执行（liveGreenExecuted=false）
```

操作注意：

- corpus 会在子进程里 `dotnet test <sln>`，该命令会重建整个 solution（含 `tools/CadAgent.Acceptance` 自身），
  运行中的 dll 会被替换（进程消失、无 report、exit 1；Task 4 实证）。因此 corpus **必须**先 `dotnet build`，
  再把 CLI 输出目录复制到仓库外（如 `$RUNNER_TEMP/acceptance-cli`）后用 `dotnet <…>/CadAgent.Acceptance.dll` 执行；
  不要在 `dotnet run --project` 里直接跑 corpus。
- `manifest create` 的 `--out` 必须不存在且唯一；二次运行会因目标已存在而 `exit 1`（见 §2.1）。
- corpus 报告的 `cases` 是 xUnit 用例清单（本切片 7 条），**不提供逐图结果**；12/12 逐图结论来自 `manifest verify` 的指纹校验。
- 语料目录自带的旧 manifest 可能是 v1（缺 `schemaVersion/corpusId/roleCounts`），`verify` 会 `Fail/1`；用 `manifest create` 在验收输出目录生成 v2，**不要**改写语料目录内文件。
- 多项目 solution 的 TRX 会按项目分别生成，CLI 按文件名合并；若执行项目数多于非空 TRX 数，判 `Fail/1`（防止同名覆盖丢用例）。

---

## 4. 跨机比较字段

来源机与目标机各自产出 `report.json` 后，按下表逐项比对；任一不符即“未复现”，不得宣称通过。

| 字段 | 来源 | 比较方式 |
| --- | --- | --- |
| `gitCommit` | 报告 | 必须完全相等（被测树身份） |
| `dirtyTree` | 报告 | 必须为 `false`；任一为 `true` 则该报告不得作基线 |
| `manifestSha256` | 报告 | 必须相等，且等于双方 `sha256sum <manifest>` |
| `scenarioSha256` | 报告 | 必须相等（green） |
| `skillPackageHashes` | 报告 | 键集合与每个值都相等（含 `builtin`） |
| `profile` / `schemaVersion` | 报告 | 必须相等 |
| `overallStatus` / `exitCode` | 报告 | 必须相等且自洽（见 §1） |
| `realCorpusExecuted` / `liveGreenExecuted` | 报告 | 必须相等；两者都 false 时不得声明“验收通过” |
| `cases[].id` / `cases[].status` | 报告 | 用例 id 集合与逐项状态必须一致 |
| `cases[].inputSha256` | 报告 | 相同 id 的输入指纹必须相等 |
| `testCommand` | 报告 | 命令形态一致（路径按占位符比较） |
| `trxSha256` | 报告 | 只作观察；含机器名/时间戳，允许不同 |
| `durationMs` / `startedAtUtc` | 报告 | 只作观察；允许不同 |

环境差异通过 `os` / `architecture` / `dotnetRuntime` / `dotnetSdk` 显式披露，不做等价性要求。

复核流程（目标机）：

1. 放置同值 DWG 与 manifest/scenario（SHA 与来源机一致）。
2. `manifest verify`（或 green 的 scenario 校验 + 标本 SHA）通过。
3. 切到同一 `gitCommit` 且工作树干净，执行同 profile 命令。
4. 按上表比对；报告不含来源机绝对路径，故可直接交换 `report.json` / `report.md`。

---

## 5. 真实语料与报告的安全边界

- 真实 DWG、法院归档文件、真实映射清单**不入库**：语料与标本位于 gitignore 的 `outputs/` 或仓库外目录。
- 验收工具与技能都**不推断**归档路径；路径只来自用户显式输入，报告中只保留 basename/相对路径与 SHA。
- 不上传 DWG、overlay（`.cadagent/semantic.json`）、`audit.db`、`report.json/md` 或日志到任何外部服务（含 LLM/云端）。
- `green` 只在 `--work-root` 下的唯一 GUID 隔离目录内写入；源标本以只读方式打开和复制，运行前后校验 SHA；失败也执行清理，清理失败写 `WARN:` 并把 `green-cleanup` 记为 `Failed`。
- `green` 的自动裁定只写验收副本的 overlay，provenance 为 `LayerInference`/`GeometryInference`（evidence 带 `acceptance-auto:<runId>`），**不调用**会 stamp `HumanConfirmed` 的生产 `semantic map` / `map-block`；生产人工确认不受影响。
- `--out` 拒绝覆盖：历史证据目录只能新增唯一子目录，不删除、不改写。
- 报告脱敏：路径、用户名、机器名在写入前替换；需要本机排障时才由代码层 `includePaths` 显式开启（CLI 当前不暴露该开关）。
- 真实语料用例在 xUnit 中缺语料时为 `Skipped`（不是 `Passed`）；根存在但数据损坏时 `Failed`。

---

## 6. GitHub Actions 额度恢复后的接入（本切片不执行远端 CI）

本切片只在本地运行，未修改任何 workflow，也不触发远端 CI。额度恢复后按下面契约接入：
**托管 runner（`windows-latest`）只跑 `smoke`**；`corpus` / `green` 必须在具备真实语料与凭证的机器上运行
（自托管 runner 或人工本地机），不得下放到托管 runner。

```yaml
name: acceptance
on:
  workflow_dispatch:
    inputs:
      profile:
        description: smoke|corpus|green
        required: true
        default: smoke
      scenario_path: { description: green 用 scenario 绝对路径（仅自托管）, required: false }
      specimen_root: { description: green 用标本根（仅自托管）, required: false }
jobs:
  smoke:
    # 托管 runner：无真实语料，只验证合成闭环契约
    if: inputs.profile == 'smoke'
    runs-on: windows-latest
    steps:
      - uses: actions/checkout@v4
      - run: dotnet build CadAgent.sln -c Release
      - run: >
          dotnet run --no-build --project tools/CadAgent.Acceptance -c Release --
          run --profile smoke --out outputs/acceptance/smoke-${{ github.run_id }}
  local-corpus-green:
    # corpus/green：只能在本机 / 自托管 runner（持有 outputs/perf-baseline/corpus 或真实标本）
    if: inputs.profile != 'smoke'
    runs-on: [self-hosted, windows]
    steps:
      - uses: actions/checkout@v4
      - run: dotnet build CadAgent.sln -c Release
      # corpus 子进程 dotnet test 会重建 sln 并替换运行中的 dll，必须先复制 CLI 产物到仓库外
      - if: inputs.profile == 'corpus'
        shell: pwsh
        run: |
          $cli = Join-Path $env:RUNNER_TEMP "acceptance-cli"
          Copy-Item tools/CadAgent.Acceptance/bin/Release/net8.0/* $cli -Recurse -Force
          $manifest = Join-Path $env:RUNNER_TEMP "corpus-manifest-${{ github.run_id }}.json"
          dotnet $cli/CadAgent.Acceptance.dll manifest create `
            --root outputs/perf-baseline/corpus --out $manifest --corpus-id same-project-12
          dotnet $cli/CadAgent.Acceptance.dll manifest verify --manifest $manifest --root outputs/perf-baseline/corpus
          dotnet $cli/CadAgent.Acceptance.dll run --profile corpus `
            --manifest $manifest --root outputs/perf-baseline/corpus `
            --out outputs/acceptance/corpus-${{ github.run_id }}
      # green：scenario 与标本根由 runner 本机路径显式给出，不写进仓库；green 不跑 dotnet test，可直接用 dotnet run
      - if: inputs.profile == 'green'
        shell: pwsh
        run: |
          dotnet run --no-build --project tools/CadAgent.Acceptance -c Release -- run --profile green `
            --scenario "${{ inputs.scenario_path }}" --specimen-root "${{ inputs.specimen_root }}" `
            --work-root $env:RUNNER_TEMP --out outputs/acceptance/green-${{ github.run_id }}
```

接入纪律：

- **不上传任何验收产物**：不写 `actions/upload-artifact`，`report.json/md`、TRX、日志、DWG、overlay、`audit.db` 一律留在 runner 工作目录，由人工在机器上复核（或用 `report` 复渲染）。
- 托管 runner 只跑 `smoke`；`corpus`/`green` 固定到持有真实语料的机器，且工作树干净（`dirtyTree=false`）。
- `corpus` 不能用 `dotnet run --project`：其子进程 `dotnet test` 会重建 sln 并替换运行中的 dll；必须先构建、再把 CLI 输出目录复制到仓库外执行。
- `manifest create` 的 `--out` 每轮必须唯一（上面用 `github.run_id`）；目标已存在会 `exit 1`。
- `--out` 目录同样每轮唯一（`corpus-<run_id>` / `green-<run_id>`），不要复用历史证据目录。
- 远端 CI 的结果与本地报告用 §4 的字段做等价性比较；`trxSha256`/耗时只作观察。

## 7. 环境套件实测与门禁口径（2026-12-04）

- 真实云端视觉 E2E：本机实测通过（1m12s，qwen3-vl 出境链）；本地门禁可去掉 `RealVisionScanE2ETests` 排除；CI 仅限具备标本/DPAPI 密钥的 self-hosted。
- RequiresAutoCAD：桥 NETLOAD 信任后套件 10s 完成（1 pass / 14 skip，跳过项为缺少指定标本/环境）；`TRUSTEDPATHS` 条目不得带引号且须显式 `SECURELOAD=1`。本地可纳入门禁，CI 仅 self-hosted 且已信任桥的交互式机器。
- 其余环境类排除（与真实标本/云服务相关）必须在具备条件的机器实跑通过后才能移除。
