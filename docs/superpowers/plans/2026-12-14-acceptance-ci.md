# 验收/CI（切片 #3）实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 建立 PR 门禁 CI 与手动 smoke 验收入口，给布灯链与条款链各补 smoke 级验收用例，并在本机完成三 profile 回归复核与留证回填。

**Architecture:** 双 GitHub Actions workflow（`ci.yml` PR 门禁 / `acceptance.yml` 手动 smoke）+ `tools/CadAgent.Acceptance` 内两条新链用例（复用既有 `ExecuteCase`/`CliRunner` 注册面）+ 本机三 profile 跑批与协议回填。CI filter 由**口径校准实测**冻结（模拟 CI 无语料环境），每条排除写明理由。

**Tech Stack:** GitHub Actions（windows-latest、actions/setup-dotnet@v4、actions/upload-artifact@v4）/ .NET 8 / 既有 `tools/CadAgent.Acceptance`（`run --profile smoke|corpus|green`、报告 `includePaths=false`）。

**Spec:** `docs/superpowers/specs/2026-12-14-acceptance-ci-design.md`（已提交 19382de；与本计划冲突以 spec 为准）。

## Global Constraints

- **语料/图纸不入 git、不上传、不进 CI**（D3-4）；工作流 `permissions: contents: read`、无 secrets、无外呼。
- **不放宽本机门禁迁就 CI**：CI filter 只允许排除**实测确认的环境性**用例，每条排除在工作流注释与协议文档写明理由；口径内失败必红。
- **不伪造通过**：语料/manifest/真机会话缺失→非零退出或如实标注未执行；不造空 manifest。
- **不改用例迁就通过**；失败用例如实入报告并走修复波。
- **脱敏**：报告与回填文档不含绝对路径/机名/用户名（`includePaths=false`）；报告落 `outputs/` 不入 git。
- **不 kill 他方 CAD 会话**（green 未授权/无会话→跳过并记录）。
- 既有命令面（实测）：`dotnet run --project tools/CadAgent.Acceptance -- run --profile smoke --out <dir>`；corpus 需 `--manifest <json> --root <dir>`；green 需 `--scenario <json> --specimen-root <dir> --work-root <dir>`；`manifest create|verify`。
- 既有代码形状（实测）：`SmokeRunner.ExecuteCase(List<AcceptanceCase> cases, string id, string inputSha256, string tempRoot, Func<CliResult> action, Func<CliResult,string?>? validate = null, Action<CliResult>? onSuccess = null)`（当前 private，本计划改为 internal 供新链文件调用）；`CliRunner.Run(string projectDir, params string[] args) → CliResult(int ExitCode, string Stdout, string Stderr)`（自动追加 `--project`）；`AcceptanceCase(Id, Profile, Status, Reason, DurationMs, InputSha256, StdoutRef, StderrRef, Evidence)`。
- 本机门禁基线（主检出实跑）：`dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad"` = **3287 通过 / 0 失败 / 17 跳过**（含真实语料，语料门控用例转真执行）。**worktree 内基线以实跑为准**，每个任务报告写实际数字。
- worktree 门禁：跑全量前确认根目录 `standards-src` 在（不在则从主检出 `E:\随机任务 ·Qoder·\standards-src` 复制，不入 git）；**T1 会临时移开它做口径校准，任务结束前必须恢复并复跑确认**。
- 提交身份用环境变量（不改 git config）：`GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com`；绝不 `git push`。

---

### Task 1: CI 口径校准 + ci.yml（PR 门禁）

**Files:**
- Create: `.github/workflows/ci.yml`
- Create: `docs/verification/acceptance-3-protocol.md`（本任务只写「CI 等价口径」一节，其余节由 T5 回填）
- Test: 无新增单元测试——本任务的验证是**口径实测**（命令与结果即证据）

**Interfaces:**
- Consumes: 既有解决方案与测试项目；本机 `standards-src` 夹具。
- Produces: 冻结的 CI 测试 filter（写进 `ci.yml` 与协议文档「CI 等价口径」节，含每条排除的实测理由）；`ci.yml`（PR/push 门禁）。

- [ ] **Step 1: 模拟 CI 环境实跑（无真实语料）**

把 worktree 根的 `standards-src` **临时改名**为 `standards-src.ci-calibration`（同一目录内 rename，任务结束必须改回），然后跑：

```bash
dotnet test CadAgent.sln --nologo -v q --filter "FullyQualifiedName!~Zwcad"
```

Expected: 出现若干失败/跳过（**预期至少** `RulePackageDataTests` 因缺 extraction 源失败——历史已知环境性）。把完整失败清单（项目名+用例名+首行原因）记录到报告。**不得**在此步骤直接加排除。

- [ ] **Step 2: 判定并追加最小排除直至全绿**

对 Step 1 的每个失败项逐条判定：
- 若失败原因是「缺真实语料/夹具不在 git」或「需真机 CAD 会话」→ 属环境性，加入排除；
- 若原因是代码缺陷或口径内断言失败 → **不得排除**，记录为待修（如实写进报告，本任务不修）。

排除用 `--filter` 追加 `&` 组合（vstest 语法），例如：

```bash
dotnet test CadAgent.sln --nologo -v q --filter "FullyQualifiedName!~Zwcad&FullyQualifiedName!~RulePackageDataTests"
```

逐轮追加、逐轮实跑，直到**在无 standards-src 的状态下全绿**。每加一条排除，记录：被排除的用例类名、失败首行原因、为何属环境性。最终 filter 字符串与排除清单写入报告。

- [ ] **Step 3: 恢复语料并复跑确认本机口径未被放宽**

```bash
mv standards-src.ci-calibration standards-src
dotnet test CadAgent.sln --nologo -v q --filter "FullyQualifiedName!~Zwcad"
```

Expected: 恢复后本机口径仍全绿（0 失败；数字与任务开始前基线一致，允许跳过数差异如实记录）。若此步不绿，说明 Step 2 误排了口径内用例——回到 Step 2 重判。**此步不通过不得进入 Step 4。**

- [ ] **Step 4: 写 ci.yml（filter 用 Step 2 冻结值，逐字）**

`.github/workflows/ci.yml`：

```yaml
name: ci

on:
  push:
    branches: [main]
  pull_request:

permissions:
  contents: read

jobs:
  build-and-test:
    runs-on: windows-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: '8.x'
      - name: restore
        run: dotnet restore CadAgent.sln
      - name: build
        run: dotnet build CadAgent.sln --no-restore -v q --nologo
      - name: test
        # 排除口径由本仓库口径校准实测冻结（见 docs/verification/acceptance-3-protocol.md「CI 等价口径」）：
        #   - FullyQualifiedName!~Zwcad：Zwcad live 用例需真机会话，环境性
        #   - <Step 2 追加的每条排除，逐条一行注释写明用例类与实测失败原因>
        # 真实语料/图纸不在 git，CI 不跑 corpus/green；口径内失败必红，不得用 filter 掩盖。
        run: dotnet test CadAgent.sln --no-build --nologo -v q --filter "<Step 2 冻结的 filter 字符串>"
```

（`<...>` 两处占位在实现时替换为 Step 2 的实际值——**替换后不得残留尖括号**；注释中的排除理由逐条对应 Step 2 记录。）

- [ ] **Step 5: YAML 语法校验**

用本机可用的解析器校验语法（按可用性择一，并在报告写明所用工具）：
- 若已装 `actionlint`：`actionlint .github/workflows/ci.yml`；
- 否则用 PowerShell 读回并做最小结构自检（确认 `name:`/`on:`/`jobs:`/`runs-on:`/`steps:` 键存在、缩进为 2 空格、无 Tab）：

```bash
powershell -NoProfile -Command '$y = Get-Content .github/workflows/ci.yml -Raw; foreach ($k in "name:","on:","jobs:","runs-on:","steps:") { if ($y -notmatch [regex]::Escape($k)) { throw "缺键 $k" } }; if ($y -match "`t") { throw "含 Tab" }; "yaml-structure-ok"'
```

Expected: 输出 `yaml-structure-ok`（或 actionlint 无错误）。

- [ ] **Step 6: 写协议文档「CI 等价口径」节并提交**

`docs/verification/acceptance-3-protocol.md`（本任务只写这一节，其余节留给 T5）：

```markdown
# 验收/CI 协议（切片 #3）

## 1. CI 等价口径（Task 1 实测）

- CI 运行环境：windows-latest，无真实语料（standards-src 不在 git）。
- 冻结 filter：`<Step 2 的 filter 字符串>`
- 排除清单（逐条：用例类 / 实测失败首行原因 / 为何环境性）：
  | 排除项 | 实测失败原因 | 判定 |
  |---|---|---|
  | FullyQualifiedName!~Zwcad | live 用例需真机会话 | 环境性 |
  | <Step 2 追加项…> | <原因> | 环境性 |
- 无语料态实跑结果：<Step 2 最终数字>
- 有语料态（本机）复跑结果：<Step 3 数字>
- 口径差异结论：CI 与本机门禁的覆盖差仅为上述环境性项；本机门禁未被放宽。

## 1b. 本地等价门禁（CI 平台不可用时兜底）

```bash
dotnet restore CadAgent.sln
dotnet build CadAgent.sln --no-restore -v q --nologo
dotnet test CadAgent.sln --no-build --nologo -v q --filter "<Step 2 的 filter 字符串>"
dotnet run --project tools/CadAgent.Acceptance -- run --profile smoke --out outputs/acceptance-3/smoke-local
```

（与 ci.yml/acceptance.yml 同口径；报告落 outputs/ 不入 git。）
```

```bash
git add .github/workflows/ci.yml docs/verification/acceptance-3-protocol.md
git commit -m "ci: PR 门禁工作流与实测冻结的测试口径"
```

### Task 2: acceptance.yml（手动 smoke 验收入口）+ filter 单一真相

**Files:**
- Create: `.github/workflows/acceptance.yml`
- Create: `.github/ci-test-filter.txt`
- Modify: `.github/workflows/ci.yml`（test 步骤改为读 filter 文件，行为不变）
- Test: 无新增单元测试——验证是**本机实跑 smoke 命令 + YAML 结构自检**

**Interfaces:**
- Consumes: Task 1 的 `ci.yml` 与冻结 filter 字符串。
- Produces: `.github/ci-test-filter.txt`（filter 单一真相，ci/acceptance 两 workflow 共用）；`acceptance.yml`（`workflow_dispatch` → 同口径 build+test + `run --profile smoke` + 脱敏报告 artifact）。

- [ ] **Step 1: 抽 filter 为单一真相文件**

把 Task 1 冻结的 filter 字符串**逐字**写入 `.github/ci-test-filter.txt`（单行、无引号、无换行以外的空白），并把 `ci.yml` 的 test 步骤改为读文件（行为不变）：

```yaml
      - name: test
        shell: pwsh
        run: |
          $filter = (Get-Content .github/ci-test-filter.txt -Raw).Trim()
          dotnet test CadAgent.sln --no-build --nologo -v q --filter $filter
```

（保留 Task 1 写在 test 步骤上方的排除理由注释块，注释位置不变。并在协议文档 §1 的「冻结 filter」行后补一句：**filter 单一真相为 `.github/ci-test-filter.txt`（ci/acceptance 两 workflow 共用）**。）

- [ ] **Step 2: 写 acceptance.yml**

```yaml
name: acceptance

on:
  workflow_dispatch:

permissions:
  contents: read

jobs:
  smoke:
    runs-on: windows-latest
    steps:
      - uses: actions/checkout@v4
      - uses: actions/setup-dotnet@v4
        with:
          dotnet-version: '8.x'
      - name: restore
        run: dotnet restore CadAgent.sln
      - name: build
        run: dotnet build CadAgent.sln --no-restore -v q --nologo
      - name: test
        shell: pwsh
        run: |
          $filter = (Get-Content .github/ci-test-filter.txt -Raw).Trim()
          dotnet test CadAgent.sln --no-build --nologo -v q --filter $filter
      - name: acceptance smoke
        # 只跑仓库内合成夹具口径；corpus/green 需真实语料/真机会话，不在 CI 执行（语料不上传原则）。
        run: dotnet run --project tools/CadAgent.Acceptance -- run --profile smoke --out artifacts/acceptance-smoke
      - name: upload report
        if: always()
        uses: actions/upload-artifact@v4
        with:
          name: acceptance-smoke-report
          path: artifacts/acceptance-smoke/
```

- [ ] **Step 3: YAML 结构自检（两文件）**

```bash
powershell -NoProfile -Command 'foreach ($f in ".github/workflows/ci.yml",".github/workflows/acceptance.yml") { $y = Get-Content $f -Raw; foreach ($k in "name:","on:","jobs:","runs-on:","steps:") { if ($y -notmatch [regex]::Escape($k)) { throw "$f 缺键 $k" } }; if ($y -match "`t") { throw "$f 含 Tab" } }; "yaml-structure-ok"'
```

Expected: `yaml-structure-ok`。

- [ ] **Step 4: 本机实跑 smoke 命令（验证命令面与报告生成）**

```bash
dotnet run --project tools/CadAgent.Acceptance -- run --profile smoke --out outputs/acceptance-3/smoke-t2
```

Expected: 退出码 0；`outputs/acceptance-3/smoke-t2/report.json` 与 `report.md` 生成；报告 `cases` 含既有 synthetic-* 用例（此时**尚无** lighting/clause 链——T3/T4 加入）。若退出码非 0，如实记录失败用例（**不改用例迁就通过**）。

- [ ] **Step 5: 脱敏校验（报告不得含绝对路径/机名）**

```bash
grep -rnE 'C:\\|D:\\|/Users/|/home/' outputs/acceptance-3/smoke-t2 && { echo "报告含绝对路径"; exit 1; } || echo "paths-ok"
HN=$(hostname); grep -rnF "$HN" outputs/acceptance-3/smoke-t2 && { echo "报告含机名"; exit 1; } || echo "hostname-ok"
```

Expected: 两行分别输出 `paths-ok` 与 `hostname-ok`。若命中，先查是否 `includePaths` 被打开或报告写入了路径/机名——**修报告生成口径，不得放宽本检查**。

- [ ] **Step 6: 提交**

```bash
git add .github/workflows/acceptance.yml .github/workflows/ci.yml .github/ci-test-filter.txt
git commit -m "ci: 手动 smoke 验收入口与测试 filter 单一真相"
```
（`outputs/` 报告不入 git。）

### Task 3: 布灯链 smoke 验收用例（propose→confirm→write）

**Files:**
- Create: `tools/CadAgent.Acceptance/SmokeLightingChain.cs`
- Modify: `tools/CadAgent.Acceptance/SmokeRunner.cs`（`ExecuteCase` 由 `private` 改 `internal`；`Run` 内注册一行新链调用）
- Test: 验收用例本身即测试（`run --profile smoke` 报告可见）；不新增 xUnit 测试

**Interfaces:**
- Consumes: `SmokeRunner.ExecuteCase(List<AcceptanceCase> cases, string id, string inputSha256, string tempRoot, Func<CliResult> action, Func<CliResult,string?>? validate = null, Action<CliResult>? onSuccess = null)`（本任务改 internal）；`CliRunner.Run(projectDir, params string[] args) → CliResult`；`AcceptanceCase`；既有 `CreateSyntheticDrawing` 的 ACadSharp 用法（**实现前先读它**，照其 API 写夹具）。
- Produces: `internal static class SmokeLightingChain { internal static void Run(List<AcceptanceCase> cases, string tempRoot, string projectDir) }`——三条用例 `lighting-propose` / `lighting-confirm` / `lighting-write`（链式：前一条失败则后续不跑，如实留报告）。

- [ ] **Step 1: 跑 smoke 确认基线（新链尚不存在）**

```bash
dotnet run --project tools/CadAgent.Acceptance -- run --profile smoke --out outputs/acceptance-3/smoke-t3-before
```

Expected: 退出码 0；`report.json` 的 `cases` **不含** `lighting-*`（证明后续新增可被观察）。

- [ ] **Step 2: 实现新链**

`tools/CadAgent.Acceptance/SmokeRunner.cs`：把 `private static void ExecuteCase(` 改为 `internal static void ExecuteCase(`（其余逐字不动）；在 `Run` 方法内既有 `synthetic-source-bytes` 用例**之后**（仍在 `try` 块内、`finally` 之前）加一行：

```csharp
            SmokeLightingChain.Run(cases, tempRoot, projectDir);
```

（**不 gate 在既有链的 `WasPassed` 上**——新链独立执行，既有链失败不掩盖新链结果。）

新建 `tools/CadAgent.Acceptance/SmokeLightingChain.cs`：

```csharp
using System.Security.Cryptography;
using System.Text.Json;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Core;

namespace CadAgent.Acceptance;

/// <summary>
/// 切片#3：布灯链 smoke（propose→confirm→write）。合成夹具：含 LAMP 块的 DXF + 预置已确认房间 overlay
/// + 项目级 grid 规则。断言：提案 1 个、确认置 Confirmed、写图后 Insert 数=4（6000×6000 房间/3000 间距=2×2）。
/// </summary>
internal static class SmokeLightingChain
{
    private const string GridYaml = """
        id: grid-default
        source:
          standard: project-local
          clause: slice-1-default
          excerpt: 验收合成网格，非规范条文
          verification: pending-original
        force: recommended
        severity: low
        check:
          type: lighting-grid
          params:
            spacingMm: 3000
            block: LAMP
        """;

    internal static void Run(List<AcceptanceCase> cases, string tempRoot, string projectDir)
    {
        string drawingPath = Path.Combine(projectDir, "lighting.dxf");
        CreateFixture(drawingPath);
        string sha = Sha256File(drawingPath);

        string agentDir = Path.Combine(projectDir, ".cadagent");
        Directory.CreateDirectory(Path.Combine(agentDir, "rules"));
        File.WriteAllText(Path.Combine(agentDir, "rules", "grid.yaml"), GridYaml);
        SeedOverlay(agentDir);

        SmokeRunner.ExecuteCase(cases, "lighting-propose", sha, tempRoot,
            () => CliRunner.Run(projectDir, "lighting", "propose"),
            r => JsonInt(r, "proposed") == 1 ? null : $"propose 产出提案数={JsonInt(r, "proposed")}（期望 1）");
        if (Failed(cases, "lighting-propose")) return;

        SmokeRunner.ExecuteCase(cases, "lighting-confirm", sha, tempRoot,
            () => CliRunner.Run(projectDir, "lighting", "confirm", "--room", "room-1"),
            r => JsonStr(r, "status") == "Confirmed" ? null : $"confirm 后 status={JsonStr(r, "status")}（期望 Confirmed）");
        if (Failed(cases, "lighting-confirm")) return;

        SmokeRunner.ExecuteCase(cases, "lighting-write", sha, tempRoot,
            () => CliRunner.Run(projectDir, "lighting", "write", "--drawing", drawingPath),
            _ =>
            {
                int inserts = CountInserts(drawingPath);
                return inserts == 4 ? null : $"写图后 Insert 数={inserts}（期望 4）";
            });
    }

    private static bool Failed(List<AcceptanceCase> cases, string id) =>
        cases.Any(c => c.Id == id && c.Status != CaseStatus.Passed);

    /// <summary>取 stdout 末个非空行按 JSON 解析（propose 可能先输出 skip 行）。</summary>
    private static JsonElement LastJson(CliResult r)
    {
        string line = r.Stdout.Split('\n').Select(s => s.Trim()).Last(s => s.Length > 0);
        return JsonDocument.Parse(line).RootElement.Clone();
    }

    private static int JsonInt(CliResult r, string name) => LastJson(r).GetProperty(name).GetInt32();

    private static string JsonStr(CliResult r, string name) => LastJson(r).GetProperty(name).GetString() ?? "";

    private static void CreateFixture(string path)
    {
        // 照 SmokeRunner.CreateSyntheticDrawing 的 ACadSharp 用法写：建 CadDocument + BlockRecord("LAMP")，
        // 用 DxfWriter 落盘（块内可放一个 Circle 以免空块被写器丢弃；形状不参与断言）。
        var doc = new CadDocument();
        var block = new BlockRecord("LAMP");
        doc.BlockRecords.Add(block);
        block.Entities.Add(new Circle { Center = new CSMath.XYZ(0, 0, 0), Radius = 50 });
        using var fs = File.Create(path);
        DxfWriter.Write(fs, doc);
    }

    private static void SeedOverlay(string agentDir)
    {
        var overlay = new SemanticOverlay();
        overlay.UpsertRoomCandidate(new RoomCandidate(
            "room-1", "商铺", "S0",
            new[] { 0d, 0, 6000, 0, 6000, 6000, 0, 6000 },
            new InscribeRect(0, 0, 6000, 6000),
            36, 0.75, Provenance.GeometryInference,
            Array.Empty<string>(), RoomCandidateFlags.None, "poly-1",
            true, "acceptance", DateTimeOffset.UtcNow));
        overlay.Save(Path.Combine(agentDir, "semantic.json"));
    }

    private static int CountInserts(string path)
    {
        // 读回写图后的 DXF 数 Insert（照仓库既有 ACadSharp 读法：DxfReader/LoadDxf 二选一，以实际 API 为准）
        using var reader = new DxfReader(path);
        return reader.Read().Entities.OfType<Insert>().Count();
    }

    private static string Sha256File(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
```

（`DxfReader`/`Circle`/`BlockRecord.Entities` 等 API 以仓库实际可编译为准：实现者先读 `SmokeRunner.CreateSyntheticDrawing` 与 `src/CadAgent.Data/DrawingSession.cs` 的读图用法，**API 形状不符时改夹具写法，不得改断言口径**；若 `tools/CadAgent.Acceptance.csproj` 未引用 `CadAgent.Core`，补 ProjectReference。）

- [ ] **Step 3: 跑 smoke 确认新链可见且通过**

```bash
dotnet run --project tools/CadAgent.Acceptance -- run --profile smoke --out outputs/acceptance-3/smoke-t3
```

Expected: 退出码 0；`report.json` 的 `cases` 含 `lighting-propose`/`lighting-confirm`/`lighting-write` 且三者 `status=Passed`。若失败：读 `reason`/`evidence` 定位——**修实现或夹具，不改断言迁就**。

- [ ] **Step 4: 变异自证（新链真判别）**

临时把夹具块名与规则块名错开（`CreateFixture` 的 `BlockRecord("LAMP")` 改 `"LAMPX"`，`grid.yaml` 仍为 `LAMP`）→ 跑 smoke → Expected: `lighting-write` **Failed**（块预检拒写）。随后 `git checkout -- tools/CadAgent.Acceptance/SmokeLightingChain.cs` 还原并复跑 Step 3 确认全绿。报告写变异结果。

- [ ] **Step 5: 提交**

```bash
git add tools/CadAgent.Acceptance/SmokeLightingChain.cs tools/CadAgent.Acceptance/SmokeRunner.cs
git commit -m "test(acceptance): 布灯链 smoke 验收用例（propose/confirm/write）"
```

### Task 4: 条款链 smoke 验收用例（index→search→verify）

**Files:**
- Create: `tools/CadAgent.Acceptance/SmokeClauseChain.cs`
- Modify: `tools/CadAgent.Acceptance/SmokeRunner.cs`（`Run` 内再注册一行新链调用）
- Test: 验收用例本身即测试（`run --profile smoke` 报告可见）

**Interfaces:**
- Consumes: Task 3 已改 internal 的 `SmokeRunner.ExecuteCase`；`CliRunner.Run`；`AcceptanceCase`。
- Produces: `internal static class SmokeClauseChain { internal static void Run(List<AcceptanceCase> cases, string tempRoot, string projectDir) }`——三条用例 `clause-index` / `clause-search` / `clause-verify`（链式）。

- [ ] **Step 1: 实现新链**

`tools/CadAgent.Acceptance/SmokeRunner.cs`：在 Task 3 注册行之后加：

```csharp
            SmokeClauseChain.Run(cases, tempRoot, projectDir);
```

新建 `tools/CadAgent.Acceptance/SmokeClauseChain.cs`：

```csharp
using System.Security.Cryptography;
using System.Text.Json;

namespace CadAgent.Acceptance;

/// <summary>
/// 切片#3：条款链 smoke（clause index→search→verify）。合成夹具：临时 standards 目录
/// （extraction md 已核验层 + MinerU JSON 原始层）。断言：索引条目数≥2、检索命中已核验条款 Id、
/// verify 逐字回指通过。CLI 需显式 --standards（不依赖 CWD）。
/// </summary>
internal static class SmokeClauseChain
{
    private const string ExtractionMd = """
        ## 1. 标准身份

        | 项 | 值 | 依据 |
        |---|---|---|
        | 源文件 | `standards-src/MinerU_建筑电气制图标准__20261120133023.json` | 源文件名 |
        | 标准号/年份 | **转换件内不存在** ⚠ | checks.txt |

        ## 3. 规则条文清单

        | # | 条文 | 情态 | 逐字摘录（节选） | 机器可检解释 | 状态 |
        |---|---|---|---|---|---|
        | A1 | 3.1.1（JSON页7/正文p4） | 应 | "图线宽度应根据图纸类型选用" | 基准线宽 | TEXT |
        """;

    private const string MinerUJson = """
        { "pdf_info": [ { "page_idx": 6, "para_blocks": [
          { "type": "title", "lines": [ { "spans": [ { "content": "3.1 图线" } ] } ] },
          { "type": "text",  "lines": [ { "spans": [ { "content": "图线宽度应根据图纸类型选用" } ] } ] } ] } ] }
        """;

    internal static void Run(List<AcceptanceCase> cases, string tempRoot, string projectDir)
    {
        string std = Path.Combine(tempRoot, "clause-standards");
        Directory.CreateDirectory(std);
        File.WriteAllText(Path.Combine(std, "extraction-electrical.md"), ExtractionMd);
        File.WriteAllText(Path.Combine(std, "MinerU_建筑电气制图标准__20261120133023.json"), MinerUJson);
        string sha = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(std, "extraction-electrical.md"))));

        SmokeRunner.ExecuteCase(cases, "clause-index", sha, tempRoot,
            () => CliRunner.Run(projectDir, "clause", "index", "--standards", std),
            r => JsonInt(r, "entries") >= 2 ? null : $"索引条目数={JsonInt(r, "entries")}（期望 ≥2）");
        if (Failed(cases, "clause-index")) return;

        SmokeRunner.ExecuteCase(cases, "clause-search", sha, tempRoot,
            () => CliRunner.Run(projectDir, "clause", "search", "线宽", "--standards", std, "--json"),
            r => r.Stdout.Contains("MinerU_建筑电气制图标准#3.1.1", StringComparison.Ordinal)
                ? null : "检索未命中已核验条款 #3.1.1");
        if (Failed(cases, "clause-search")) return;

        SmokeRunner.ExecuteCase(cases, "clause-verify", sha, tempRoot,
            () => CliRunner.Run(projectDir, "clause", "verify",
                "MinerU_建筑电气制图标准#3.1.1", "--standards", std),
            r => r.Stdout.Contains("核验通过", StringComparison.Ordinal) ? null : "verify 未通过");
    }

    private static bool Failed(List<AcceptanceCase> cases, string id) =>
        cases.Any(c => c.Id == id && c.Status != CaseStatus.Passed);

    private static int JsonInt(CliResult r, string name)
    {
        string line = r.Stdout.Split('\n').Select(s => s.Trim()).Last(s => s.Length > 0);
        return JsonDocument.Parse(line).RootElement.GetProperty(name).GetInt32();
    }
}
```

（`ExtractionMd`/`MinerUJson` 用 C# 原始字符串字面量 `"""`——**注意 `"""` 内的 `"` 不需转义**；若编译器版本不支持 raw string，则改用逐字字符串并把 `"` 写 `""`。）

- [ ] **Step 2: 跑 smoke 确认新链可见且通过**

```bash
dotnet run --project tools/CadAgent.Acceptance -- run --profile smoke --out outputs/acceptance-3/smoke-t4
```

Expected: 退出码 0；`cases` 含 `clause-index`/`clause-search`/`clause-verify` 三条且 `Passed`（连同 Task 3 的 `lighting-*` 一并可见）。

- [ ] **Step 3: 变异自证**

临时把 `ExtractionMd` 中摘录文本改成源文件里不存在的字样（`"图线宽度应根据图纸类型选用"` → `"篡改后的文本"`）→ 跑 smoke → Expected: `clause-verify` **Failed**（逐字回指失败）。随后 `git checkout -- tools/CadAgent.Acceptance/SmokeClauseChain.cs` 还原并复跑 Step 2 确认全绿。报告写变异结果。

- [ ] **Step 4: 提交**

```bash
git add tools/CadAgent.Acceptance/SmokeClauseChain.cs tools/CadAgent.Acceptance/SmokeRunner.cs
git commit -m "test(acceptance): 条款链 smoke 验收用例（index/search/verify）"
```

---

### Task 5: 本机三 profile 跑批 + 脱敏校验 + 协议回填 + spec 回填

**Files:**
- Modify: `docs/verification/acceptance-3-protocol.md`（补 §2 三 profile 记录表、§3 两新链结果、§4 未执行项）
- Modify: `docs/superpowers/specs/2026-12-14-acceptance-ci-design.md`（末尾追加「## 10. 实施回填」）
- Test: 无新增测试——本任务验证是跑批结果与脱敏校验

**Interfaces:**
- Consumes: Task 1-4 交付；既有 `manifest create|verify`、`run --profile`、`report`。
- Produces: 协议文档完整记录表 + spec 回填段；`outputs/acceptance-3/**` 报告（**不入 git**）。

- [ ] **Step 1: smoke 跑批（含两新链）**

```bash
dotnet run --project tools/CadAgent.Acceptance -- run --profile smoke --out outputs/acceptance-3/smoke
```

Expected: 退出码 0；`cases` 含既有 synthetic-* 与 `lighting-*`/`clause-*` 全通过。数字（passed/failed/skipped）记录到报告。

- [ ] **Step 2: corpus 跑批（需真实语料；缺则如实记未执行）**

先查本机是否已有 manifest 与语料根（真实图纸不在 git，路径由用户提供）：

```bash
ls outputs/acceptance*/manifest*.json docs/verification/*manifest*.json 2>/dev/null || echo "no-manifest-found"
```

- **若找到** manifest 与对应 `--root`：跑
  ```bash
  dotnet run --project tools/CadAgent.Acceptance -- manifest verify --manifest <json> --root <dir>
  dotnet run --project tools/CadAgent.Acceptance -- run --profile corpus --manifest <json> --root <dir> --out outputs/acceptance-3/corpus
  ```
- **若未找到**：**不造 manifest、不改口径**——在协议文档 §2 记「corpus 未执行（缺 manifest/语料根）」，并把 `manifest create` 的用法写进文档供用户后续执行（`manifest create --root <dir> --out <json> --corpus-id <id>`）。

- [ ] **Step 3: green 跑批（需真机会话；缺则如实记未执行）**

```bash
ls outputs/acceptance*/scenario*.json docs/verification/*scenario*.json 2>/dev/null || echo "no-scenario-found"
```

- **若找到** scenario + specimen/work 根：跑
  ```bash
  dotnet run --project tools/CadAgent.Acceptance -- run --profile green --scenario <json> --specimen-root <dir> --work-root <dir> --out outputs/acceptance-3/green
  ```
- **若未找到或无真机会话**：记「green 未执行（缺 scenario/标本/真机会话）」；**不得 kill 他方 CAD 会话**、不得伪造通过。

- [ ] **Step 4: 脱敏校验（全部报告 + 协议文档）**

```bash
grep -rnE 'C:\\|D:\\|/Users/|/home/' outputs/acceptance-3 docs/verification/acceptance-3-protocol.md && { echo "含绝对路径"; exit 1; } || echo "paths-ok"
HN=$(hostname); grep -rnF "$HN" outputs/acceptance-3 docs/verification/acceptance-3-protocol.md && { echo "含机名"; exit 1; } || echo "hostname-ok"
```

Expected: `paths-ok` + `hostname-ok`。命中则**修报告生成口径或文档措辞**，不得放宽检查。

- [ ] **Step 5: 协议文档回填**

在 `docs/verification/acceptance-3-protocol.md` 追加（数字用实跑，缺项写未执行）：

```markdown
## 2. 三 profile 跑批记录（Task 5 实测，YYYY-MM-DD）

| profile | 执行 | passed | failed | skipped | 报告位置 | 备注 |
|---|---|---|---|---|---|---|
| smoke | 是 | <数> | <数> | <数> | outputs/acceptance-3/smoke | 含两新链 |
| corpus | 是/否 | <数或 -> | <数或 -> | <数或 -> | outputs/acceptance-3/corpus | 未执行时写缺 manifest/语料根 |
| green | 是/否 | <数或 -> | <数或 -> | <数或 -> | outputs/acceptance-3/green | 未执行时写缺 scenario/真机会话 |

失败用例清单（如有，逐条 id + reason 摘要）：<逐条列；无则写「无」>

## 3. 两新链结果

| 链 | 用例 | 状态 | 变异自证 |
|---|---|---|---|
| 布灯 | lighting-propose / lighting-confirm / lighting-write | <Passed/Failed 逐条> | 块名错开→write 必红（已实测） |
| 条款 | clause-index / clause-search / clause-verify | <逐条> | 摘录篡改→verify 必红（已实测） |

## 4. 未执行项与边界

- 真机协议批量执行（#6/#1/#7 逐图记录表）不在本切片。
- corpus/green 以本机实跑为准；CI 无语料，不等价（见 §1）。
- CI 首次实跑结论：<PR 上实测后回填；本任务未触发则写「待首个 PR 触发」>。
- acceptance.yml 手动触发结论：<手动触发实测后回填；未触发则写「待手动触发」，不得写成已通过>。
```

- [ ] **Step 6: spec §10 回填并提交**

spec 末尾追加：

```markdown
## 10. 实施回填（YYYY-MM-DD 实测）

- 提交链：T1…T4 各提交哈希 + 本回填提交。
- CI 口径：冻结 filter 与排除清单见 docs/verification/acceptance-3-protocol.md §1（无语料态实跑 <数>/0 失败；有语料态复跑 <数>/0 失败）。
- 三 profile：见协议 §2（未执行项如实）。
- 两新链：见协议 §3（含变异自证）。
- 残余边界（与 §7 合并核对）：CI 与本机覆盖差仅为实测环境性项；corpus/green 不可在 CI 复现；两新链为 smoke 级合成夹具。
- 未执行项：真机协议批量执行；CI 首次实跑（待首个 PR）。
```

```bash
git add docs/verification/acceptance-3-protocol.md docs/superpowers/specs/2026-12-14-acceptance-ci-design.md
git commit -m "docs: 验收/CI 跑批记录与 spec 实施回填"
```
