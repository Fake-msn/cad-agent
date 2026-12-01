---
name: cad-agent-acceptance
description: Run the repository's development-time acceptance CLI CadAgent.Acceptance (manifest create/verify, run --profile smoke|corpus|green, report) for CAD Agent credibility checks. Use when the user asks to 验收/复跑/校验语料清单/跑 smoke 或 corpus 或 green/生成验收报告, mentions realCorpusExecuted or liveGreenExecuted, or wants to verify a drawing/corpus across machines.
---

# CAD Agent 验收（CadAgent.Acceptance）

只做六件事：把用户显式给出的路径拼成 CLI 参数、调用仓库内验收 CLI、展示首屏摘要与报告路径。
不做任何推断、不写生产映射、不碰 git 远端。

## 0. 前置（每次必做）

1. 在仓库根执行；CLI 入口为 `dotnet run --project tools/CadAgent.Acceptance -- <子命令>`（例外：`corpus` 必须从仓库外的产物副本执行，见 §4）。
2. `--out` 目录必须**不存在或为空**：CLI 拒绝覆盖历史证据。已存在时换唯一子目录（如 `...-2`），不要删除旧证据。
3. `corpus` / `green` 默认要求 git 工作树干净；脏树只能由用户显式同意后加 `--allow-dirty`，且其报告**不得**作为跨机验收基线。
4. 真实语料、真实标本、scenario、skill 包路径**只能来自用户明确给出**；缺参数就停下来问，不猜。

## 1. 六个流程

### init-manifest（要求用户给出语料根）

```bash
dotnet run --project tools/CadAgent.Acceptance -- manifest create \
  --root <用户给出的语料根> --out <用户指定的新 json> --corpus-id <用户给出的 id>
```

- 语料根下必须恰有 `design/`(4)、`structure/`(6)、`plumbing/`(2) 三个角色目录、共 12 个 `.dwg`。
- 只生成 v2 manifest，不复制图纸、不改语料根。成功输出 `{"ok":true,"corpusId":...,"files":12}`。
- 不覆盖既有 manifest：目标 json 已存在时换名。

### verify（展示 12 图与 SHA 结果）

```bash
dotnet run --project tools/CadAgent.Acceptance -- manifest verify \
  --manifest <manifest.json> --root <语料根>
```

- 退出 0 即 12/12 文件集合、字节数、SHA-256、角色计数全部一致；退出 1 表示指纹被破坏或缺文件。
- 汇报时逐项列出 `relativePath` 与校验结论（可用报告里的 manifest SHA 作总指纹），不要只说“通过”。

### smoke（首屏必须显示“真实语料未执行”）

```bash
dotnet run --project tools/CadAgent.Acceptance -- run --profile smoke --out <新目录>
```

- 只跑合成 DXF 闭环（8 个用例：intake → scan → map → tx → rollback → audit verify → 源字节不变 → 临时目录清理），不要求真实语料。
- smoke **不含** manifest 用例；manifest 的集合/长度/SHA 校验属 `verify` 流程（负例由 `tests/CadAgent.Acceptance.Tests` 覆盖）。
- 必须原样展示 CLI 的三行摘要，其中第二行必须是“真实语料未执行（realCorpusExecuted=false）”。
  看不到这一行就不能说 smoke 通过。

### corpus（展示 TRX 汇总与报告路径）

```bash
# 先构建，再从仓库外副本执行（子进程 dotnet test 会重建 sln 并替换运行中的 dll）
dotnet build CadAgent.sln -c Release
cp -r tools/CadAgent.Acceptance/bin/Release/net8.0/. <仓库外临时目录>/acceptance-cli/
dotnet <仓库外临时目录>/acceptance-cli/CadAgent.Acceptance.dll run --profile corpus \
  --manifest <manifest.json> --root <语料根> --out <新目录> [--solution <sln>] [--allow-dirty]
```

- 内部执行 `dotnet test <sln> --filter "Category=RealCorpus" --logger trx`，合并全部 TRX 后写报告。
- 汇报：`overallStatus`、`realCorpusExecuted`、用例数（passed/failed/skipped）、`trxSha256`、`<out>/report.json` 路径。
- Pass 的必要条件：`manifest` 12/12 指纹校验通过 **且** `RealCorpus` 用例全部 `Passed`（此时 `realCorpusExecuted=true`、exit 0）。
- 报告的 `cases` 是 xUnit 用例清单（本切片 7 条），**不提供逐图结果**；逐图结论来自 `manifest verify`，不要声称“12/12 图都有执行结果”。
- `NotRun/2` 表示语料前置缺失，不是通过。

### green（要求显式 scenario / specimen-root / work-root）

```bash
dotnet run --project tools/CadAgent.Acceptance -- run --profile green \
  --scenario <用户给出的 scenario.json> --specimen-root <用户给出的标本根> \
  --work-root <临时工作根> --out <新目录> [--specimen <单文件覆盖>] [--allow-dirty]
```

- 三个路径必须由用户给出（`--work-root` 建议用系统临时目录）；`specimen.relativePath` 相对 `--specimen-root`，`skillDirs` 相对 scenario 文件。
- scenario 要求：`expectedGate=Green`、`expectedCensusTotal=0`、`autoAdjudication.scope=isolated-copy`、`allowProductionWrites=false`、策略 `unique-deterministic`、`layerRules` 层名唯一、`transaction.kind=add-text` 且含 x/y/text/height/layer。
- 只读源标本；复制到 `work-root/acceptance-green-<guid>/` 后自动裁定，不调用生产 `semantic map`（不 stamp `HumanConfirmed`）。
- 汇报：`Pass/0` 与否、自动裁定数（层/块）、tx id、验链结果、rollback 复原、源/副本字节是否不变。
- 层/块无法由显式证据唯一决定时，**不得**补充“看起来对”的规则——按失败记录真实原因。

### report（读取 report.json，重新渲染 Markdown）

```bash
dotnet run --project tools/CadAgent.Acceptance -- report --input <report.json> --format markdown [--out <新文件>]
```

- 不加 `--out` 时打印到 stdout；加 `--out` 时目标文件必须不存在。
- 用它复核“脱敏、可跨机复核”：Markdown 首屏应含总体状态、真实语料/真实 Green 是否执行、通过/失败/跳过数、首个失败原因，且不含本机绝对路径。

## 2. 硬约束（逐字执行）

- 不自动推断法院归档路径，不自动提交/推送/合并。
- 不上传 DWG、overlay、audit.db、报告。
- 未显示 `realCorpusExecuted/liveGreenExecuted` 不得宣称“验收通过”。

以上三条在每次汇报中重复一次，并附上实际取到的两个布尔值。

## 3. 汇报模板

```text
命令：<实际执行的命令行，绝对路径改为 <repo>/… 或 <每用户给出的路径> 占位>
状态：Pass/0 或 Fail/1 或 NotRun/2 或 参数非法/3
realCorpusExecuted=<true|false>  liveGreenExecuted=<true|false>
用例：通过 X / 失败 Y / 跳过 Z / 缺少前置 W
证据：<out>/report.json（另有 report.md / logs/ / trx/）
首要失败原因：<无 或 case id + reason>
```

## 4. 已知操作坑（真实踩过）

- **CLI 自身 dll 被重写**：corpus 会在子进程里 `dotnet test <sln>`，该命令会重建整个 solution 并替换运行中的验收 dll（进程消失、无 report、exit 1）。规避：先 `dotnet build CadAgent.sln -c Release`，再把 `tools/CadAgent.Acceptance/bin/Release/net8.0` 复制到仓库外，用 `dotnet <副本>/CadAgent.Acceptance.dll run --profile corpus …` 执行；不要用 `dotnet run --project` 跑 corpus。
- **manifest 版本与覆盖**：仓库内语料目录自带的旧 manifest 可能是 v1，`verify` 会直接失败；用 `manifest create` 在验收输出目录生成 v2，不要改写语料目录里的文件。`manifest create` 的 `--out` 目标必须不存在（CLI 不覆盖，已存在即 exit 1），二次运行换唯一名字。
- **TRX 同名覆盖**：多项目 solution 下 `dotnet test` 各自写 TRX；CLI 已按文件合并，但 `trxSha256` 含默认文件名（含机器名/时间戳），只能当本次证据指纹，不能当可复现摘要。
- **GBK 终端**：中文摘要直接 print 可能乱码；把 stdout 重定向到文件再读取。

## 5. 参考

- 协议：`docs/verification/acceptance-credibility-protocol.md`
- 设计：`docs/superpowers/specs/2026-11-30-cad-agent-acceptance-credibility-design.md`
- 代码：`tools/CadAgent.Acceptance/`
