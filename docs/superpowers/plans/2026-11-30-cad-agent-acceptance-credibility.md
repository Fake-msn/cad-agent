# CAD Agent 验收可信度切片 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 建立可跨机复跑的验收契约，消除真实语料缺席假绿，并在隔离副本上完成真实 Green 的全量自动裁定、事务、验链与 rollback。

**Architecture:** 新增开发期 `CadAgent.Acceptance` CLI 和测试项目，生产项目不反向引用；corpus profile 通过 `Category=RealCorpus` 调用现有 xUnit，运行后合并所有测试项目生成的 TRX（每项目唯一文件名），green profile 通过验收专用裁定器直接写隔离 overlay，使用非人工 provenance 与 `acceptance-*` 审计事件。Qoder 技能只做 CLI 薄包装。

**Tech Stack:** .NET 8、C#、xUnit 2.5.3、Xunit.SkippableFact 1.4.13、System.Text.Json、ACadSharp 3.8.35、现有 CadAgent.Cli/Data/Core。

**Spec:** `docs/superpowers/specs/2026-11-30-cad-agent-acceptance-credibility-design.md`

## Global Constraints

- 真实 DWG、法院归档文件、真实映射清单、audit.db、overlay 与验收报告一律留在 gitignore 的 `outputs/`，不得提交或上传。
- 自动裁定只允许在隔离验收副本；生产 CLI/View 不新增 `--auto-confirm`，不改变人工确认责任。
- 默认缺语料返回退出码 2；只有显式 `smoke` 可无真实语料返回 0。
- 不调用 COM、天正桥、LLM 或网络；性能阈值不进入验收门禁。
- 报告默认不写绝对路径；`--include-paths` 才显式开启。
- `corpus`/`green` 默认要求 git 工作树干净；`--allow-dirty` 报告必须标 `dirtyTree=true`。
- 所有提交只用环境变量身份：`GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com`，不改 git config。
- Windows GBK 终端不直接 print 中文；dotnet 输出重定向 UTF-8 文件后读取。
- 每个任务按“失败测试 → 实现 → 绿测 → 提交”执行；提交前检查 `git status` 与 `git diff --check`。

---

## 文件结构

| 文件 | 职责 |
|---|---|
| `tools/CadAgent.Acceptance/CadAgent.Acceptance.csproj` | 开发期验收 Exe，引用 Core/Data/Cli |
| `tools/CadAgent.Acceptance/Program.cs` | 参数解析、profile 路由、退出码 |
| `tools/CadAgent.Acceptance/AcceptanceModels.cs` | 状态、用例、报告、退出码 |
| `tools/CadAgent.Acceptance/AcceptanceReportWriter.cs` | 原子 JSON/Markdown 报告与路径脱敏 |
| `tools/CadAgent.Acceptance/CorpusManifest.cs` | v2 manifest 模型与 schema 常量 |
| `tools/CadAgent.Acceptance/CorpusManifestService.cs` | create/verify、路径/数量/SHA/reparse 校验 |
| `tools/CadAgent.Acceptance/TrxSummary.cs` | TRX 逐用例与汇总解析 |
| `tools/CadAgent.Acceptance/SmokeRunner.cs` | 合成闭环与 smoke 报告 |
| `tools/CadAgent.Acceptance/CorpusRunner.cs` | 调 dotnet test RealCorpus，解析 TRX |
| `tools/CadAgent.Acceptance/GreenScenario.cs` | Green scenario 模型与校验 |
| `tools/CadAgent.Acceptance/AcceptanceAdjudicator.cs` | 隔离层/块自动裁定与非人工 provenance |
| `tools/CadAgent.Acceptance/GreenRunner.cs` | 标本复制、intake/scan/map/tx/verify/rollback |
| `tools/CadAgent.Acceptance/CliRunner.cs` | CommandRouter 子进程/进程内调用与输出捕获 |
| `tools/CadAgent.Acceptance/schemas/corpus-manifest-v2.schema.json` | manifest JSON Schema |
| `tools/CadAgent.Acceptance/schemas/green-scenario-v1.schema.json` | scenario JSON Schema |
| `tests/CadAgent.Acceptance.Tests/` | 验收工具单元/集成测试 |
| `tests/CadAgent.Data.Tests/CorpusTestLocator.cs` | 增加 `Exists` 明确状态 |
| `tests/CadAgent.View.Tests/CorpusTestLocator.cs` | 增加 `Exists` 明确状态 |
| `tests/CadAgent.View.Tests/CorpusAvaloniaFactAttribute.cs` | Avalonia 真实语料发现阶段 Skip |
| `src/CadAgent.Data/CadAgent.Data.csproj` | 验收工具/测试 IVT |
| Data/View 真实语料用例 | 改 `SkippableFact` + `Category=RealCorpus` |
| `skills/cad-agent-acceptance/SKILL.md` | 仓库内技能源 |
| `C:\Users\aaa12\.qoder-cn\skills\cad-agent-acceptance\SKILL.md` | 本机安装副本 |
| `docs/verification/acceptance-credibility-protocol.md` | 跨机复跑与证据协议 |

---

### Task 1: 验收 CLI 骨架、状态机与报告

**Files:**
- Create: `tools/CadAgent.Acceptance/CadAgent.Acceptance.csproj`
- Create: `tools/CadAgent.Acceptance/Program.cs`
- Create: `tools/CadAgent.Acceptance/AcceptanceModels.cs`
- Create: `tools/CadAgent.Acceptance/AcceptanceReportWriter.cs`
- Create: `tests/CadAgent.Acceptance.Tests/CadAgent.Acceptance.Tests.csproj`
- Create: `tests/CadAgent.Acceptance.Tests/AcceptanceStatusTests.cs`
- Create: `tests/CadAgent.Acceptance.Tests/AcceptanceReportWriterTests.cs`
- Modify: `src/CadAgent.Data/CadAgent.Data.csproj`（验收工具与测试 IVT）
- Modify: `CadAgent.sln`

**Interfaces:**
- Produces:
  - `enum AcceptanceStatus { Pass, Fail, NotRun, Partial }`
  - `enum CaseStatus { Passed, Failed, Skipped, MissingPrerequisite }`
  - `sealed record AcceptanceCase(string Id, string Profile, CaseStatus Status, string Reason, long DurationMs, string? InputSha256, string? StdoutRef, string? StderrRef, IReadOnlyDictionary<string,string> Evidence)`
  - `sealed record AcceptanceReport(string SchemaVersion, string RunId, string Profile, AcceptanceStatus OverallStatus, int ExitCode, DateTimeOffset StartedAtUtc, DateTimeOffset FinishedAtUtc, long DurationMs, string GitCommit, bool DirtyTree, string Os, string Architecture, string DotnetRuntime, string DotnetSdk, string? ManifestSha256, string? ScenarioSha256, IReadOnlyDictionary<string,string> SkillPackageHashes, string? TestCommand, string? TrxSha256, bool RealCorpusExecuted, bool LiveGreenExecuted, IReadOnlyList<AcceptanceCase> Cases)`
  - `static class AcceptanceExitCodes { public const int Success=0, Failure=1, NotRun=2, Invalid=3; public static int For(AcceptanceStatus status); }`
  - `static class AcceptanceReportWriter { public static void Write(string outputDir, AcceptanceReport report, bool includePaths=false); }`

- [ ] **Step 1: 创建失败测试**

```csharp
using CadAgent.Acceptance;

namespace CadAgent.Acceptance.Tests;

public sealed class AcceptanceStatusTests
{
    [Theory]
    [InlineData(AcceptanceStatus.Pass, 0)]
    [InlineData(AcceptanceStatus.Fail, 1)]
    [InlineData(AcceptanceStatus.NotRun, 2)]
    [InlineData(AcceptanceStatus.Partial, 2)]
    public void ExitCode_IsStable(AcceptanceStatus status, int expected)
        => Assert.Equal(expected, AcceptanceExitCodes.For(status));
}

public sealed class AcceptanceReportWriterTests
{
    [Fact]
    public void Write_EmitsJsonAndMarkdown_AndRedactsAbsolutePathByDefault()
    {
        string dir = Path.Combine(Path.GetTempPath(), "acceptance-report-" + Guid.NewGuid().ToString("N"));
        var report = NewReport();
        AcceptanceReportWriter.Write(dir, report);

        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "report.json")));
        string md = File.ReadAllText(Path.Combine(dir, "report.md"));
        Assert.Equal("Pass", json.RootElement.GetProperty("overallStatus").GetString());
        Assert.Contains("真实语料未执行", md);
        Assert.DoesNotContain(Path.GetTempPath(), json);
    }

    private static AcceptanceReport NewReport() => new(
        "1", Guid.NewGuid().ToString("N"), "smoke", AcceptanceStatus.Pass, 0,
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1, "abc", false, "win", "x64", "8.0", "8.0",
        null, null, new Dictionary<string, string>(), null, null, false, false,
        new[] { new AcceptanceCase("smoke", "smoke", CaseStatus.Passed, "ok", 1, null, null, null,
            new Dictionary<string, string> { ["path"] = Path.Combine(Path.GetTempPath(), "secret.dwg") }) });
}
```

- [ ] **Step 2: 运行测试确认 RED**

```bash
dotnet test tests/CadAgent.Acceptance.Tests/CadAgent.Acceptance.Tests.csproj --logger "console;verbosity=normal"
```

Expected: 项目/类型不存在，构建失败。

- [ ] **Step 3: 实现骨架与报告**

`CadAgent.Acceptance.csproj`：

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <ProjectReference Include="..\..\src\CadAgent.Core\CadAgent.Core.csproj" />
    <ProjectReference Include="..\..\src\CadAgent.Data\CadAgent.Data.csproj" />
    <ProjectReference Include="..\..\src\CadAgent.Cli\CadAgent.Cli.csproj" />
  </ItemGroup>
</Project>
```

测试项目引用验收工具、`Microsoft.NET.Test.Sdk` 17.8.0、xUnit 2.5.3、xUnit.runner.visualstudio 2.5.3，并 `dotnet sln CadAgent.sln add` 两个项目。

`src/CadAgent.Data/CadAgent.Data.csproj` 的 `InternalsVisibleTo` 增加：

```xml
<InternalsVisibleTo Include="CadAgent.Acceptance" />
<InternalsVisibleTo Include="CadAgent.Acceptance.Tests" />
```

供验收工具与其测试使用 `DrawingSession(string, CadDocument)` 内存构造；不扩大其他程序集可见性。

`AcceptanceExitCodes`：

```csharp
public static int For(AcceptanceStatus status) => status switch
{
    AcceptanceStatus.Pass => Success,
    AcceptanceStatus.Fail => Failure,
    AcceptanceStatus.NotRun or AcceptanceStatus.Partial => NotRun,
    _ => Invalid,
};
```

`AcceptanceReportWriter.Write`：

1. `Directory.CreateDirectory(outputDir)`；拒绝已存在的 `report.json`/`report.md`。
2. 深拷贝 report；当 `includePaths=false` 时，将 Evidence 中以 `path`、`file`、`root`、`directory` 为键的值替换为 basename。
3. `JsonSerializerOptions { WriteIndented=true, Converters={new JsonStringEnumConverter()} }`。
4. 先写 `report.json.tmp`/`report.md.tmp`，再 `File.Move(..., overwrite:false)`；失败删除本次 tmp。
5. Markdown 首屏输出：总体状态、`realCorpusExecuted`、`liveGreenExecuted`、计数、首个失败原因。

`Program.cs` 此步只实现 `--help` 和非法参数返回 3；profile 路由在后续任务补全。

- [ ] **Step 4: 运行测试确认 GREEN**

```bash
dotnet test tests/CadAgent.Acceptance.Tests/CadAgent.Acceptance.Tests.csproj --logger "console;verbosity=normal"
```

Expected: 全部通过。

- [ ] **Step 5: 提交**

```bash
git add tools/CadAgent.Acceptance tests/CadAgent.Acceptance.Tests src/CadAgent.Data/CadAgent.Data.csproj CadAgent.sln
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(acceptance): 验收CLI骨架与报告状态机"
```

---

### Task 2: Corpus Manifest v2 创建与严格校验

**Files:**
- Create: `tools/CadAgent.Acceptance/CorpusManifest.cs`
- Create: `tools/CadAgent.Acceptance/CorpusManifestService.cs`
- Create: `tools/CadAgent.Acceptance/schemas/corpus-manifest-v2.schema.json`
- Create: `tests/CadAgent.Acceptance.Tests/CorpusManifestServiceTests.cs`
- Modify: `tools/CadAgent.Acceptance/Program.cs`

**Interfaces:**
- Produces:
  - `sealed record CorpusManifest(int SchemaVersion, string CorpusId, int ExpectedFileCount, IReadOnlyDictionary<string,int> RoleCounts, IReadOnlyList<CorpusManifestFile> Files)`
  - `sealed record CorpusManifestFile(string RelativePath, long Bytes, string Sha256, string Role, bool Required)`
  - `static class CorpusManifestService { public static CorpusManifest Create(string root, string corpusId); public static CorpusManifest Verify(string manifestPath, string root); }`
  - `static string Sha256File(string path)`

- [ ] **Step 1: 写失败测试**

```csharp
public sealed class CorpusManifestServiceTests
{
    [Fact]
    public void Create_RequiresExactRoleCounts_AndVerifyRoundTrips()
    {
        using var corpus = new SyntheticCorpus();
        string manifest = Path.Combine(corpus.Root, "manifest.json");
        CorpusManifestService.Create(corpus.Root, "same-project-12");
        var loaded = CorpusManifestService.Verify(manifest, corpus.Root);
        Assert.Equal(12, loaded.Files.Count);
        Assert.Equal(4, loaded.RoleCounts["design"]);
        Assert.Equal(6, loaded.RoleCounts["structure"]);
        Assert.Equal(2, loaded.RoleCounts["plumbing"]);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("count")]
    [InlineData("duplicate")]
    [InlineData("outside")]
    [InlineData("length")]
    [InlineData("sha")]
    public void Verify_InvalidInput_FailsClosed(string mode)
    {
        using var corpus = new SyntheticCorpus();
        string manifest = Path.Combine(corpus.Root, "manifest.json");
        CorpusManifestService.Create(corpus.Root, "same-project-12");
        string json = File.ReadAllText(manifest);
        if (mode == "count") json = json.Replace("\"expectedFileCount\": 12", "\"expectedFileCount\": 11");
        if (mode == "duplicate") json = json.Replace("\"design/drawing-01.dwg\"", "\"design/drawing-00.dwg\"");
        if (mode == "outside") json = json.Replace("\"design/drawing-00.dwg\"", "\"../outside.dwg\"");
        if (mode == "length") json = json.Replace("\"bytes\": 1", "\"bytes\": 2");
        if (mode == "sha") json = json.Replace(new string('A', 64), new string('0', 64));
        if (mode == "missing") File.Delete(manifest);
        File.WriteAllText(manifest, json);
        Assert.Throws<InvalidDataException>(() => CorpusManifestService.Verify(manifest, corpus.Root));
    }

    [Fact]
    public void Verify_ReparsePoint_FailsClosed()
    {
        using var corpus = new SyntheticCorpus();
        string outside = Path.Combine(Path.GetTempPath(), "acceptance-outside-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outside);
        File.WriteAllBytes(Path.Combine(outside, "drawing-00.dwg"), new byte[] { 1 });
        string junction = Path.Combine(corpus.Root, "design", "junction");
        var psi = new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junction}\" \"{outside}\"")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        using var process = System.Diagnostics.Process.Start(psi)!;
        string stdout = process.StandardOutput.ReadToEnd();
        string stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        try
        {
            Assert.True(process.ExitCode == 0, $"创建 junction 失败: {stdout} {stderr}");
            string manifest = Path.Combine(corpus.Root, "manifest.json");
            CorpusManifestService.Create(corpus.Root, "same-project-12");
            Assert.Throws<InvalidDataException>(() => CorpusManifestService.Verify(manifest, corpus.Root));
        }
        finally
        {
            if (Directory.Exists(junction)) Directory.Delete(junction);
            Directory.Delete(outside, recursive: true);
        }
    }
}
```

`SyntheticCorpus` 在 `%TEMP%\acceptance-corpus-<guid>` 下创建 4/6/2 个单字节 `.dwg` 占位文件，`Dispose` 递归删除；测试不读取真实 DWG。

- [ ] **Step 2: 运行测试确认 RED**

```bash
dotnet test tests/CadAgent.Acceptance.Tests/CadAgent.Acceptance.Tests.csproj --filter FullyQualifiedName~CorpusManifestServiceTests
```

Expected: `CorpusManifestService` 不存在。

- [ ] **Step 3: 实现 manifest 服务与 CLI**

`Create`：

1. `root = Path.GetFullPath(root)`；拒绝 root 或任一角色目录/文件为 reparse point。
2. 枚举 `design|structure|plumbing` 下 `*.dwg`，要求数量严格 4/6/2。
3. 相对路径统一 `/`；按 Ordinal 排序；逐文件 `Bytes=FileInfo.Length`、`Sha256=Sha256File`。
4. 输出 v2 JSON，`WriteIndented=true`，先 tmp 后原子 Move。

`Verify`：

1. 读取 JSON；`schemaVersion==2`、`files.Count==12`、`expectedFileCount==12`、角色计数 4/6/2。
2. 拒绝空段、绝对路径、`.`、`..`、重复相对路径、非 `.dwg`、非 64 hex SHA。
3. 实际文件集合与 manifest 完全一致；额外/缺失文件均抛 `InvalidDataException`。
4. 逐文件检查 reparse point、长度、SHA；比较 SHA 用 `OrdinalIgnoreCase`。

CLI：

```text
manifest create --root <dir> --out <json> --corpus-id <id>
manifest verify --manifest <json> --root <dir>
```

成功输出 `{ok:true,corpusId,files:12}`；任何校验异常输出 `{ok:false,error}` 并返回 1；参数错误返回 3。

- [ ] **Step 4: 运行测试确认 GREEN**

```bash
dotnet test tests/CadAgent.Acceptance.Tests/CadAgent.Acceptance.Tests.csproj --filter FullyQualifiedName~CorpusManifestServiceTests
```

Expected: 全部通过。

- [ ] **Step 5: 提交**

```bash
git add tools/CadAgent.Acceptance tests/CadAgent.Acceptance.Tests
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(acceptance): corpus manifest v2 创建与严格校验"
```

---

### Task 3: smoke profile 与 report 命令

**Files:**
- Create: `tools/CadAgent.Acceptance/CliRunner.cs`
- Create: `tools/CadAgent.Acceptance/SmokeRunner.cs`
- Create: `tests/CadAgent.Acceptance.Tests/SmokeRunnerTests.cs`
- Modify: `tools/CadAgent.Acceptance/Program.cs`

**Interfaces:**
- Produces:
  - `sealed record CliResult(int ExitCode, string Stdout, string Stderr)`
  - `static class CliRunner { public static CliResult Run(string projectDir, params string[] args); }`
  - `static class SmokeRunner { public static AcceptanceReport Run(string outputDir, bool allowDirty); }`

- [ ] **Step 1: 写失败测试**

```csharp
public sealed class SmokeRunnerTests
{
    [Fact]
    public void Run_SyntheticClosure_PassesAndMarksRealCorpusNotExecuted()
    {
        string outDir = Path.Combine(Path.GetTempPath(), "acceptance-smoke-" + Guid.NewGuid().ToString("N"));
        AcceptanceReport report = SmokeRunner.Run(outDir, allowDirty: true);
        Assert.Equal(AcceptanceStatus.Pass, report.OverallStatus);
        Assert.False(report.RealCorpusExecuted);
        Assert.False(report.LiveGreenExecuted);
        Assert.Contains(report.Cases, c => c.Id == "synthetic-tx-rollback" && c.Status == CaseStatus.Passed);
    }

    [Fact]
    public void Run_NonEmptyOutputDirectory_ReturnsInvalid()
    {
        string outDir = Path.Combine(Path.GetTempPath(), "acceptance-smoke-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "keep.txt"), "keep");
        AcceptanceReport report = SmokeRunner.Run(outDir, allowDirty: true);
        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.Equal(3, report.ExitCode);
    }
}
```

- [ ] **Step 2: 运行测试确认 RED**

```bash
dotnet test tests/CadAgent.Acceptance.Tests/CadAgent.Acceptance.Tests.csproj --filter FullyQualifiedName~SmokeRunnerTests
```

Expected: `SmokeRunner` 不存在。

- [ ] **Step 3: 实现 smoke**

`CliRunner.Run`：

```csharp
var stdout = new StringWriter();
var stderr = new StringWriter();
string[] full = args.Append("--project").Append(projectDir).ToArray();
int code = CommandRouter.Run(full, stdout, stderr);
return new CliResult(code, stdout.ToString(), stderr.ToString());
```

`SmokeRunner.Run`：

1. 校验输出目录不存在或为空；否则返回 Fail/3。
2. 在 `%TEMP%\acceptance-smoke-<guid>` 创建项目与合成 DXF：至少一条 `Line`，层 `DIM_SYMB`。
3. 依次执行并断言：
   - `intake <dxf>` → 0。
   - `semantic scan --drawing <dxf>` → 0。
   - `semantic map --layer DIM_SYMB --class Annotation --drawing <dxf>` → 0。
   - 写最小 `add-text` plan，`run <plan> --drawing <dxf>` → 0 且 `ok=true`。
   - 解析 `txId`，`rollback <txId> --drawing <dxf>` → 0。
   - `audit verify` → 0。
4. 每个步骤一个 `AcceptanceCase`；任一失败即 Fail/1。
5. 源 DXF 字节前后相同；临时目录 finally 清理，失败清理写 WARN。
6. `realCorpusExecuted=false`、`liveGreenExecuted=false`，报告首屏写“真实语料未执行”。
7. 写报告，返回 Pass/0。

`Program.cs` 增加：

```text
run --profile smoke --out <dir> [--allow-dirty]
report --input <report.json> --format json|markdown [--out <file>]
```

- [ ] **Step 4: 运行测试确认 GREEN**

```bash
dotnet test tests/CadAgent.Acceptance.Tests/CadAgent.Acceptance.Tests.csproj --filter FullyQualifiedName~SmokeRunnerTests
```

Expected: 全部通过。

- [ ] **Step 5: 提交**

```bash
git add tools/CadAgent.Acceptance tests/CadAgent.Acceptance.Tests
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(acceptance): smoke 合成闭环与报告命令"
```

---

### Task 4: 真实语料 Skipped 语义与 corpus TRX 复跑

**Files:**
- Modify: `tests/CadAgent.Data.Tests/CorpusTestLocator.cs`
- Modify: `tests/CadAgent.View.Tests/CorpusTestLocator.cs`
- Modify: `tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj`
- Modify: `tests/CadAgent.Data.Tests/DxfRoundTripCorpusTests.cs`
- Modify: `tests/CadAgent.Data.Tests/CensusCorpusTests.cs`
- Modify: `tests/CadAgent.View.Tests/IndexEquivalencePropertyTests.cs`
- Modify: `tests/CadAgent.View.Tests/LodSemanticInvarianceTests.cs`
- Modify: `tests/CadAgent.View.Tests/SnapshotCanvasParityTests.cs`
- Create: `tools/CadAgent.Acceptance/TrxSummary.cs`
- Create: `tools/CadAgent.Acceptance/CorpusRunner.cs`
- Create: `tests/CadAgent.Acceptance.Tests/TrxSummaryTests.cs`
- Create: `tests/CadAgent.Acceptance.Tests/CorpusRunnerTests.cs`
- Create: `tests/CadAgent.View.Tests/CorpusAvaloniaFactAttribute.cs`

**Interfaces:**
- Produces:
  - `CorpusTestLocator.Exists`：根目录存在且 manifest/文件校验通过；损坏抛错，不返回 false。
  - `sealed record TrxCase(string Name, string Outcome, long DurationMs, string? Message)`
  - `sealed record TrxSummary(int Total, int Passed, int Failed, int NotExecuted, IReadOnlyList<TrxCase> Cases)`
  - `static class TrxSummaryReader { public static TrxSummary Read(string trxPath); }`
  - `static class CorpusRunner { public static AcceptanceReport Run(string manifestPath, string root, string solutionPath, string outputDir, bool allowDirty); }`

- [ ] **Step 1: 写失败测试**

```csharp
public sealed class TrxSummaryTests
{
    [Fact]
    public void Read_ParsesPassedFailedAndNotExecuted()
    {
        string trx = Path.Combine(Path.GetTempPath(), "acceptance-" + Guid.NewGuid().ToString("N") + ".trx");
        File.WriteAllText(trx, """
            <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
              <Results>
                <UnitTestResult testName="passed" outcome="Passed" duration="00:00:00.1" />
                <UnitTestResult testName="failed" outcome="Failed" duration="00:00:00.2"><Output><ErrorInfo><Message>boom</Message></ErrorInfo></Output></UnitTestResult>
                <UnitTestResult testName="skipped" outcome="NotExecuted" duration="00:00:00" />
              </Results>
            </TestRun>
            """);
        var summary = TrxSummaryReader.Read(trx);
        Assert.Equal(3, summary.Total);
        Assert.Equal(1, summary.Passed);
        Assert.Equal(1, summary.Failed);
        Assert.Equal(1, summary.NotExecuted);
    }
}
```

- [ ] **Step 2: 运行测试确认 RED**

```bash
dotnet test tests/CadAgent.Acceptance.Tests/CadAgent.Acceptance.Tests.csproj --filter FullyQualifiedName~TrxSummaryTests
```

Expected: `TrxSummary` 不存在。

- [ ] **Step 3: 实现 Skipped 与 TRX runner**

`CorpusTestLocator` 两份增加：

```csharp
public static bool Exists
{
    get
    {
        string? root = Resolve();
        return root is not null && EnsureValid(root);
    }
}
```

`Resolve()==null` → `Exists=false`；`EnsureValid(root)` 抛错 → 测试失败，不吞。

View.Tests csproj 增加：

```xml
<PackageReference Include="Xunit.SkippableFact" Version="1.4.13" />
```

将以下真实语料方法加 `[Trait("Category", "RealCorpus")]`：

- Data `DxfRoundTripCorpusTests.SaveWorking_Reload_PreservesEntityCountSemanticSignatureAndProjectedHash` → `[SkippableFact]`
- Data `CensusCorpusTests.Census_CorpusStates_LoadReopenAndSidecarBestEffort` → `[SkippableFact]`
- Data `CensusCorpusTests.Census_GreenToYellowSourceReplacement_InvalidatesTrustAndRewritesSidecar` → `[SkippableFact]`
- View `IndexEquivalencePropertyTests.FirstHit_Corpus_MatchesLinearReference` → `[SkippableFact]`
- View `LodSemanticInvarianceTests.Lod_Quality_DoesNotChangeHitOrSelection_CorpusGated` → `[CorpusAvaloniaFact]`
- View `SnapshotCanvasParityTests.Snapshot_AndCanvas_Agree_CorpusGated` → `[CorpusAvaloniaFact]`

普通 Fact 入口：

```csharp
Skip.If(CorpusTestLocator.Resolve() is null, "真实泛化语料未配置或不存在");
CorpusTestLocator.EnsureValid();
var drawings = CorpusTestLocator.Drawings();
```

`CorpusAvaloniaFactAttribute`：

```csharp
public sealed class CorpusAvaloniaFactAttribute : AvaloniaFactAttribute
{
    public CorpusAvaloniaFactAttribute()
    {
        if (CorpusTestLocator.Resolve() is null)
            Skip = "真实泛化语料未配置或不存在";
    }
}
```

发现阶段只判断根目录是否存在，不读取 SHA；根存在但损坏时测试照常执行并由 `EnsureValid` 抛错。删除所有 `if (drawings.Count == 0) return;` 假绿分支。

`TrxSummaryReader.Read` 用 `XDocument`，忽略 XML namespace，读取 `UnitTestResult@testName/@outcome/@duration` 与 `ErrorInfo/Message`；outcome 映射 Passed/Failed/NotExecuted，其他值抛 `InvalidDataException`。`TrxCase` 末尾可选 `Source`：优先从 `TestDefinitions/UnitTest@TestMethod@codeBase` 取被测程序集名（如 `CadAgent.Data.Tests.dll`），取不到时回退 TRX 文件 basename；默认 TRX 名含计算机名/用户名，仅作兜底且用途经脱敏后再入报告。

`CorpusRunner.Run`：

1. `CorpusManifestService.Verify`；失败返回 NotRun/2 或 Fail/1（manifest 存在但损坏=Fail）。
2. 校验 solution 存在；默认仓库根 `CadAgent.sln`。
3. 执行（**不得固定 LogFileName**，否则各测试项目同名 TRX 会互相覆盖）：

```bash
dotnet test <solution> --filter "Category=RealCorpus" --logger trx --results-directory <out>/trx
```

4. stdout/stderr 写 `<out>/logs/dotnet-test.stdout.log` / `.stderr.log`。
5. 枚举 `<out>/trx/*.trx`，逐个用 `TrxSummaryReader.Read` 并合并 `Cases`。零个 TRX（dotnet 退出码为 0）→ MissingPrerequisite + NotRun/2，退出码非 0 仍 Fail；`Passed+Failed==0` → NotRun/2；合并后 `Failed>0` → Fail/1；全部 Passed → Pass/0。默认 TRX 名仅精确到秒，用 stdout 中 `... <Assembly>.dll (netX.Y)` 的实际项目数兜底：项目数大于含结果的 TRX 数（`Total>0`）时 Fail；未匹配过滤器的项目会生成空 TRX，不能按文件数比较。
6. `realCorpusExecuted = 合并后 Passed+Failed>0`；`TestCommand` 入报告；`TrxSha256` 为按文件名 Ordinal 排序的 `name:sha256\n` 聚合 SHA-256。
7. 每个合并后的 TRX result 转 `AcceptanceCase`，Evidence 含 `project=<Source>`，保留失败 message；`Cases.Count` 必须等于合并后 Total。

- [ ] **Step 4: 运行测试确认 GREEN**

```bash
dotnet test tests/CadAgent.Acceptance.Tests/CadAgent.Acceptance.Tests.csproj --filter FullyQualifiedName~TrxSummaryTests
dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "Category=RealCorpus"
dotnet test tests/CadAgent.View.Tests/CadAgent.View.Tests.csproj --filter "Category=RealCorpus"
```

Expected: Acceptance.Tests 绿；真实语料在场时 Data/View 绿，不在场时显示 Skipped 而非 Passed。

- [ ] **Step 5: 提交**

```bash
git add tools/CadAgent.Acceptance tests/CadAgent.Acceptance.Tests tests/CadAgent.Data.Tests tests/CadAgent.View.Tests
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(acceptance): 真实语料Skipped与corpus TRX复跑"
```

---

### Task 5: Green scenario 与隔离自动裁定器

**Files:**
- Create: `tools/CadAgent.Acceptance/GreenScenario.cs`
- Create: `tools/CadAgent.Acceptance/AcceptanceAdjudicator.cs`
- Create: `tools/CadAgent.Acceptance/schemas/green-scenario-v1.schema.json`
- Create: `tests/CadAgent.Acceptance.Tests/AcceptanceAdjudicatorTests.cs`
- Create: `tests/CadAgent.Acceptance.Tests/GreenScenarioTests.cs`

**Interfaces:**
- Produces:
  - `sealed record GreenLayerRule(string Layer, SemanticClass Class)`
  - `sealed record GreenScenario(int SchemaVersion, GreenSpecimen Specimen, GreenAutoAdjudication AutoAdjudication, IReadOnlyList<string> SkillDirs, IReadOnlyList<GreenLayerRule> LayerRules, GreenTransaction Transaction, GreenAssertions Assertions)`
  - `sealed record GreenSpecimen(string RelativePath, string Sha256, string ExpectedGate, int ExpectedCensusTotal)`
  - `sealed record GreenAutoAdjudication(bool Enabled, string Scope, string LayerPolicy, string BlockPolicy, bool AllowProductionWrites)`
  - `sealed record GreenTransaction(string Kind, IReadOnlyDictionary<string,string> Params)`
  - `sealed record GreenAssertions(int RequireMappedLayersAtLeast, int RequireMappedBlocksAtLeast, bool RequireNoAmbiguousItems, bool RequireAuditChain, bool RequireRollbackHash, bool RequireSourceBytesUnchanged)`
  - `sealed record AdjudicationDecision(string Target, string Kind, string Value, double? Confidence, double? Distance, string Rule)`
  - `sealed record AdjudicationResult(IReadOnlyList<AdjudicationDecision> Decisions, IReadOnlyList<string> Errors)`
  - `static class AcceptanceAdjudicator { public static AdjudicationResult Apply(DrawingSession session, SemanticOverlay overlay, ScanResult scan, GreenScenario scenario, string runId, IAuditStore audit, IIdentityProvider identity); }`

- [ ] **Step 1: 写失败测试**

```csharp
public sealed class AcceptanceAdjudicatorTests
{
    [Fact]
    public void Apply_UniqueLayerRule_WritesNonHumanProvenanceAndAcceptanceAudit()
    {
        var doc = new CadDocument();
        doc.Entities.Add(new Line { StartPoint = new XYZ(0,0,0), EndPoint = new XYZ(10,0,0), Layer = new Layer("DIM_SYMB") });
        var session = new DrawingSession("mem", doc);
        var overlay = new SemanticOverlay();
        var scan = new ScanResult(overlay, new[] { new AmbiguousLayer("DIM_SYMB", 1, new[]{"1"}, "DIM_SYMB") });
        var scenario = new GreenScenario(1, new("x.dwg", new string('A',64), "Green", 0),
            new(true, "isolated-copy", "unique-deterministic", "unique-deterministic", false),
            Array.Empty<string>(), new[] { new GreenLayerRule("DIM_SYMB", SemanticClass.Annotation) },
            new("add-text", new Dictionary<string,string>()), new(1,0,true,true,true,true));
        using var audit = new SqliteAuditStore(Path.Combine(Path.GetTempPath(), "acceptance-audit-" + Guid.NewGuid().ToString("N") + ".db"));
        var result = AcceptanceAdjudicator.Apply(session, overlay, scan, scenario, "run1", audit, new FakeIdentity());

        Assert.Empty(result.Errors);
        Assert.Single(result.Decisions);
        Assert.Contains(overlay.Annotations, a => a.Provenance == Provenance.LayerInference && a.Class == SemanticClass.Annotation);
        Assert.Contains(audit.ReadAll(), r => r.Entry.Kind == "acceptance-map");
    }

    [Fact]
    public void Apply_MissingOrDuplicateLayerRule_FailsClosed()
    {
        var doc = new CadDocument();
        doc.Entities.Add(new Line { StartPoint = new XYZ(0,0,0), EndPoint = new XYZ(10,0,0), Layer = new Layer("DIM_SYMB") });
        var session = new DrawingSession("mem", doc);
        var overlay = new SemanticOverlay();
        var scan = new ScanResult(overlay, new[] { new AmbiguousLayer("DIM_SYMB", 1, new[]{"1"}, "DIM_SYMB") });
        var scenario = new GreenScenario(1, new("x.dwg", new string('A',64), "Green", 0),
            new(true, "isolated-copy", "unique-deterministic", "unique-deterministic", false),
            Array.Empty<string>(), Array.Empty<GreenLayerRule>(),
            new("add-text", new Dictionary<string,string>()), new(1,0,true,true,true,true));
        using var audit = new SqliteAuditStore(Path.Combine(Path.GetTempPath(), "acceptance-audit-" + Guid.NewGuid().ToString("N") + ".db"));
        var result = AcceptanceAdjudicator.Apply(session, overlay, scan, scenario, "run1", audit, new FakeIdentity());
        Assert.NotEmpty(result.Errors);
        Assert.Empty(overlay.Mappings);
    }
}
```

测试项目内只定义最小 `FakeIdentity`：

```csharp
private sealed class FakeIdentity : IIdentityProvider
{
    public OperatorIdentity Current { get; } = new("acceptance-test", Role.Draw);
}
```

审计使用临时 `SqliteAuditStore`，测试结束 `ClearAllPools` 后删除 db 及 `-wal/-shm`。

- [ ] **Step 2: 运行测试确认 RED**

```bash
dotnet test tests/CadAgent.Acceptance.Tests/CadAgent.Acceptance.Tests.csproj --filter FullyQualifiedName~AcceptanceAdjudicatorTests
```

Expected: `AcceptanceAdjudicator`/scenario 类型不存在。

- [ ] **Step 3: 实现 scenario 校验与裁定**

`GreenScenario` 校验：

- `schemaVersion==1`、`expectedGate=="Green"`、`expectedCensusTotal==0`。
- `autoAdjudication.enabled==true`、`scope=="isolated-copy"`、`allowProductionWrites==false`。
- `layerPolicy=="unique-deterministic"`、`blockPolicy=="unique-deterministic"`。
- `skillDirs` 相对 scenario 文件解析；每个目录必须存在且 `SkillLoader.LoadDirectory` 成功。
- `layerRules` 层名不得重复；class 必须可解析为 `SemanticClass` 且非 Unknown。
- `transaction.kind=="add-text"`；params 必须含 `x/y/text/height/layer`。

`AcceptanceAdjudicator.Apply`：

1. 层：遍历 `scan.Ambiguous`，按 `LayerName` 精确查 `scenario.LayerRules`；命中数≠1 → Errors 添加 `layer:<name>:missing|duplicate`。
2. 命中后取该层实体句柄，`overlay.ConfirmMapping(new LayerMapping(layer, cls, $"acceptance-auto:{runId}", DateTimeOffset.UtcNow))`；逐句柄删除旧标注并 `UpsertAnnotation(new SemanticAnnotation(handle, cls, Provenance.LayerInference, 1.0, $"acceptance-auto:{runId}:layer:{layer}"))`。
3. 写审计（`hash = session.ComputeHash()`，overlay-only 前后相等）：

```csharp
audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(),
    runId, "acceptance", "acceptance-map", layer,
    JsonSerializer.Serialize(new { layer, @class = cls.ToString(), runId, policy = "unique-deterministic" }),
    hash, hash, "", ""));
```

4. 块：`scan.BlockMatch.AutoSeeds` 记录 Decisions；`Suggestions` 仅当 `Candidates.Count==1 && Distance<=BlockFingerprint.NearThreshold` 才应用；用 `BlockWalker.Walk` 找实例，写 `Provenance.GeometryInference`，审计 kind `acceptance-map-block`。
5. `BlockMatch.Ambiguous` 或 suggestion 多候选/无候选 → Errors；不静默跳过。
6. 返回 Decisions/Errors；Errors 非空时 GreenRunner 必须 Fail/1。

- [ ] **Step 4: 运行测试确认 GREEN**

```bash
dotnet test tests/CadAgent.Acceptance.Tests/CadAgent.Acceptance.Tests.csproj --filter "FullyQualifiedName~AcceptanceAdjudicatorTests|FullyQualifiedName~GreenScenarioTests"
```

Expected: 全部通过。

- [ ] **Step 5: 提交**

```bash
git add tools/CadAgent.Acceptance tests/CadAgent.Acceptance.Tests
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(acceptance): Green场景与隔离自动裁定器"
```

---

### Task 6: Green 全链 runner 与合成集成测试

**Files:**
- Create: `tools/CadAgent.Acceptance/GreenRunner.cs`
- Create: `tests/CadAgent.Acceptance.Tests/GreenRunnerTests.cs`
- Create: `tests/CadAgent.Acceptance.Tests/AcceptanceFixture.cs`
- Modify: `tools/CadAgent.Acceptance/Program.cs`

**Interfaces:**
- Consumes: Task 2 `CorpusManifestService.Sha256File`、Task 3 `CliRunner`、Task 5 `GreenScenario`/`AcceptanceAdjudicator`。
- Produces:
  - `static class GreenRunner { public static AcceptanceReport Run(string scenarioPath, string specimenRoot, string workRoot, string outputDir, bool allowDirty, string? specimenOverride=null); }`

- [ ] **Step 1: 写失败测试**

```csharp
public sealed class GreenRunnerTests
{
    [Fact]
    public void Run_SyntheticGreen_PassesAndPreservesSourceBytes()
    {
        using var fixture = new AcceptanceFixture();
        string scenario = fixture.WriteScenario();
        string outDir = Path.Combine(Path.GetTempPath(), "acceptance-green-" + Guid.NewGuid().ToString("N"));
        byte[] before = File.ReadAllBytes(fixture.SpecimenPath);
        AcceptanceReport report = GreenRunner.Run(scenario, fixture.Root, fixture.Root, outDir, allowDirty: true);

        Assert.Equal(AcceptanceStatus.Pass, report.OverallStatus);
        Assert.True(report.LiveGreenExecuted);
        Assert.Contains(report.Cases, c => c.Id == "green-rollback" && c.Status == CaseStatus.Passed);
        Assert.Equal(before, File.ReadAllBytes(fixture.SpecimenPath));
    }

    [Fact]
    public void Run_WrongSpecimenSha_FailsBeforeCopy()
    {
        using var fixture = new AcceptanceFixture();
        string scenario = fixture.WriteScenario(sha: new string('0',64));
        string outDir = Path.Combine(Path.GetTempPath(), "acceptance-green-" + Guid.NewGuid().ToString("N"));
        AcceptanceReport report = GreenRunner.Run(scenario, fixture.Root, fixture.Root, outDir, allowDirty: true);
        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.False(report.LiveGreenExecuted);
    }
}
```

`AcceptanceFixture` 用 ACadSharp 创建临时 DXF：模型空间一条 `Line`，层 `DIM_SYMB`；scenario 含 `layerRules:[{"layer":"DIM_SYMB","class":"Annotation"}]`、`add-text` plan 参数与 Green/census=0 断言。

- [ ] **Step 2: 运行测试确认 RED**

```bash
dotnet test tests/CadAgent.Acceptance.Tests/CadAgent.Acceptance.Tests.csproj --filter FullyQualifiedName~GreenRunnerTests
```

Expected: `GreenRunner` 不存在。

- [ ] **Step 3: 实现 GreenRunner**

1. 读 scenario 并校验；解析 `specimenRoot + relativePath` 或 `specimenOverride`。
2. 校验 specimen SHA；不匹配立即 Fail/1，`liveGreenExecuted=false`。
3. 在 `workRoot/acceptance-green-<guid>` 创建项目，复制标本为 `<name>.dwg`；记录源 SHA。
4. `CliRunner.Run(project,"intake",copy)`；解析 stdout JSON，断言 `level=="Green"`、`unsupported` 为空、`unparsed` 缺如或总数 0。
5. 加载 skill 包：`SkillLoader.LoadDirectory` + `SkillSet.Compose(BuiltinRules.Load(), packages)`。
6. 直接 `SemanticScanner.Scan(session, existingOverlay, ruleSet.MergedAliases, symbolPackages: packages)`；保存 overlay；写 `acceptance-scan` 审计，params 含 annotation/ambiguous/block 计数、rulePackVersion、runId。
7. `AcceptanceAdjudicator.Apply`；Errors 非空即 Fail/1；保存 overlay。
8. 再 Scan 一次，断言 `Ambiguous.Count==0`（或 scenario 显式阈值）、映射数达到 scenario 最小值；写 `acceptance-rescan` 审计。
9. 生成 `add-text` plan JSON，`CliRunner.Run(project,"run",plan,"--drawing",copy)`；断言 `ok=true`，取 `txId`。
10. 打开 `SqliteAuditStore`：断言存在 `tx-start`/`tx-commit`、before≠after、`VerifyChain==true`、无 `run-rejected`。
11. `CliRunner.Run(project,"rollback",txId,"--drawing",copy)`；重新 `DrawingSession.Load(copy).ComputeHash()` 等于 tx-start.BeforeHash。
12. 校验源标本字节和复制 DWG 字节均未变；`CliRunner.Run(project,"audit","verify")` → 0。
13. finally 清理工作目录；清理失败写 WARN 并在报告 Evidence 保留目录 basename。
14. 每步一个 AcceptanceCase；全通过 Pass/0，`liveGreenExecuted=true`。

`Program.cs` 增加：

```text
run --profile green --scenario <json> --specimen-root <dir> --work-root <dir> --out <dir> [--specimen <file>] [--allow-dirty]
```

- [ ] **Step 4: 运行测试确认 GREEN**

```bash
dotnet test tests/CadAgent.Acceptance.Tests/CadAgent.Acceptance.Tests.csproj --filter FullyQualifiedName~GreenRunnerTests
```

Expected: 合成 Green 全链通过；错误 SHA 在复制前失败。

- [ ] **Step 5: 提交**

```bash
git add tools/CadAgent.Acceptance tests/CadAgent.Acceptance.Tests
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(acceptance): Green隔离全链与事务回滚"
```

---

### Task 7: 本地技能、协议文档与真实验收

**Files:**
- Create: `skills/cad-agent-acceptance/SKILL.md`
- Create: `C:\Users\aaa12\.qoder-cn\skills\cad-agent-acceptance\SKILL.md`
- Create: `docs/verification/acceptance-credibility-protocol.md`
- Modify: `docs/superpowers/specs/2026-11-30-cad-agent-acceptance-credibility-design.md`（追加执行记录，不改设计决策）
- Modify: `CadAgent.sln`（仅当 Task 1 未加入时补）

**Interfaces:**
- Consumes: Task 1–6 CLI。
- Produces: `init-manifest|verify|smoke|corpus|green|report` 技能流程与真实证据。

- [ ] **Step 1: 写技能失败检查**

运行：

```bash
dotnet run --project tools/CadAgent.Acceptance -- --help
```

Expected: 当前尚无已安装技能/命令，检查失败；记录 RED。

- [ ] **Step 2: 实现本地技能**

使用 `skill-creator` 创建 `cad-agent-acceptance`，仓库源与本机安装副本内容一致：

- `init-manifest`：要求用户显式给出语料根，调用 `manifest create`。
- `verify`：调用 `manifest verify`，展示 12 图与 SHA 结果。
- `smoke`：调用 `run --profile smoke`，首屏必须显示“真实语料未执行”。
- `corpus`：调用 `run --profile corpus`，展示 TRX 汇总与报告路径。
- `green`：调用 `run --profile green`，要求显式 scenario/specimen-root/work-root。
- `report`：读取 `report.json`，重新渲染 Markdown。

技能硬约束：

- 不自动推断法院归档路径，不自动提交/推送/合并。
- 不上传 DWG、overlay、audit.db、报告。
- 未显示 `realCorpusExecuted/liveGreenExecuted` 不得宣称“验收通过”。

- [ ] **Step 3: 写协议文档**

`docs/verification/acceptance-credibility-protocol.md` 必须包含：

1. 四类退出码与状态定义。
2. manifest/scenario 最小示例与 SHA 校验命令。
3. smoke/corpus/green 的完整命令。
4. 跨机比较字段：commit、manifest SHA、scenario SHA、skill hash、用例状态。
5. 真实语料与报告的安全边界。
6. GitHub Actions 额度恢复后的接入命令；本切片不执行远端 CI。

- [ ] **Step 4: 提交技能与协议后，在干净树上跑验收**

```bash
git add skills/cad-agent-acceptance docs/verification/acceptance-credibility-protocol.md
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "feat(acceptance): 本地技能与跨机复跑协议"
mkdir -p outputs/acceptance
dotnet test CadAgent.sln --no-restore --logger "console;verbosity=normal" > outputs/acceptance/sln-gate1.log 2>&1
dotnet run --project tools/CadAgent.Acceptance -- run --profile smoke --out outputs/acceptance/smoke
dotnet run --project tools/CadAgent.Acceptance -- manifest create --root outputs/perf-baseline/corpus --out outputs/acceptance/corpus-manifest.json --corpus-id same-project-12
dotnet run --project tools/CadAgent.Acceptance -- manifest verify --manifest outputs/acceptance/corpus-manifest.json --root outputs/perf-baseline/corpus
dotnet run --project tools/CadAgent.Acceptance -- run --profile corpus --manifest outputs/acceptance/corpus-manifest.json --root outputs/perf-baseline/corpus --out outputs/acceptance/corpus
```

真实 Green 命令由用户显式提供 scenario 与标本根后执行；不得把路径写进计划或提交：

```bash
dotnet run --project tools/CadAgent.Acceptance -- run --profile green --scenario <用户指定scenario> --specimen-root <用户指定根> --work-root <用户指定工作根> --out outputs/acceptance/green
```

Expected：

- 全 sln 0 失败；真实语料缺席的用例显示 Skipped。
- smoke Pass/0，`realCorpusExecuted=false`。
- corpus Pass/0，12/12 required 图执行。
- green Pass/0，自动裁定、tx、验链、rollback、源字节不变量全通过。
- 第一轮全 sln 绿后再跑第二轮并保存 `sln-gate2.log`。

- [ ] **Step 5: 追加执行记录并提交**

在 spec 末尾追加：

- 实际命令、提交号、smoke/corpus/green 状态。
- 两轮全 sln 计数。
- 真实证据路径（只写 `outputs/acceptance/...` 相对路径）。
- 未覆盖项与失败项；不得删改原设计决策。

```bash
git add docs/superpowers/specs/2026-11-30-cad-agent-acceptance-credibility-design.md
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit -m "docs(acceptance): 记录真实验收与双门禁结果"
```

本机技能副本不属于 git 提交；提交前确认仓库源与本机副本 SHA 相同。

---

## 执行后总体验收

- [ ] `dotnet test CadAgent.sln` 两轮均 0 失败。
- [ ] `smoke` 明确真实语料未执行。
- [ ] `corpus` 12/12 required 图执行并通过。
- [ ] `green` 隔离副本全量自动裁定通过，生产人工确认未改。
- [ ] `report.json` 可由另一人在不读取本机绝对路径的情况下复核。
- [ ] 无真实 DWG、overlay、audit.db、报告或敏感路径进入 git。
- [ ] push、PR 更新、合并分别等待用户显式授权。
