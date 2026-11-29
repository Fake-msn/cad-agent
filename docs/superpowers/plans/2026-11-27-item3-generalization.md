# 项3 泛化验证与阈值校准 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 用 12 张同项目多专业真实图纸 + 对抗合成 + 正确性不变量验证项3性能机制可泛化，并把渲染阈值升级为可配置、可校准、可回归对比。

**Architecture:** 语料复制到 `outputs/` 后由 `CadAgent.PerfBaseline` 统一跑基线并产出结构化 summary/baseline JSON；渲染阈值收敛为无 Avalonia 依赖的 `RenderOptions`（默认值与现状逐值等同），经 `--render-config`/环境变量 JSON 注入；校准、对抗、对比均为工具内的独立纯函数模块，单测覆盖判定逻辑，性能数字不进单元测试。

**Tech Stack:** C#/.NET 8、Avalonia 11.3.2 headless、ACadSharp 3.8.35、xUnit 2.5.3、System.Text.Json。

**Spec:** `docs/superpowers/specs/2026-11-27-item3-generalization-design.md`

## Global Constraints

- 源图纸只读；先复制到 `outputs/perf-baseline/corpus/`，运行只碰副本；源目录零写入、零删除。
- `outputs/` 已 gitignore；语料、工作副本、报告不入库；仅工具/测试/spec/计划/基线 JSON 入库。
- 默认 `RenderOptions` 必须与现行常量**逐值相等**，行为零变化；JSON 非法/越界 fail-open（默认值 + 警告）。
- 验收：每图 3 次取中位；交互 <50ms、命中 <2ms/次、Refined <150ms、快照 <150ms；重建只记录不判定；MISS 只报告不阻断。
- 单元测试不得断言性能时间、不得使用真实计时器/固定 `Task.Delay`；性能数字只由工具与报告承载。
- Windows GBK：dotnet 输出重定向 UTF-8 文件；控制台 ASCII；禁止打印中文到 stdout。
- git 身份仅环境变量：`GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com`；不 push/merge，除非用户显式批准。
- 不 force-kill 外部进程；flake 隔离复跑并留证。

---

## File Structure

| 文件 | 责任 |
|---|---|
| `tools/CadAgent.PerfBaseline/MetricsModel.cs`（新） | 从 `Program.cs` 抽出 `Metrics` + `BaselineEntry`/`BaselineFile` DTO + JSON 序列化 |
| `tools/CadAgent.PerfBaseline/Corpus.cs`（新） | 语料发现、manifest（SHA-256）、corpus 运行编排 |
| `tools/CadAgent.PerfBaseline/Compare.cs`（新） | 基线对比纯函数（PASS/REGRESS/IMPROVED/MISSING/NEW/TARGET_MISS） |
| `tools/CadAgent.PerfBaseline/Calibration.cs`（新） | 分布统计（p50/p90/p99）与阈值建议（只建议） |
| `tools/CadAgent.PerfBaseline/Adversarial.cs`（新） | 对抗语料构造与运行（内存 RenderItem + DXF 场景） |
| `tools/CadAgent.PerfBaseline/Program.cs`（改） | 参数解析、模式路由、输出 |
| `tools/CadAgent.PerfBaseline/baselines/headless-win11.json`（新） | 入库基线（无图、无绝对路径） |
| `tests/CadAgent.PerfBaseline.Tests/*`（新） | Corpus/Compare/Calibration 纯函数单测 |
| `src/CadAgent.View/Rendering/RenderOptions.cs`（新） | 全量阈值记录 + JSON 载入/校验 |
| `src/CadAgent.View/Rendering/RenderItemIndex.cs`（改） | 格参数与文本宽来自 options |
| `src/CadAgent.View/Rendering/RenderItemDrawer.cs`（改） | LOD/预算/文本阈值来自 options |
| `src/CadAgent.View/Controls/DrawingCanvas.cs`（改） | 缓存边距/精绘延时/交互容差来自 options |
| `src/CadAgent.View/Rendering/RenderSnapshotProvider.cs`（改） | 快照使用同一 options |
| `src/CadAgent.View/ViewModels/CanvasViewModel.cs`（改） | 持有 options；Refresh 重建索引沿用 |
| `src/CadAgent.View/ViewModels/MainViewModel.cs` / `MainWindow.cs`（改） | 载入 `CADAGENT_RENDER_CONFIG`，传给画布 |
| `tests/CadAgent.View.Tests/RenderOptionsTests.cs`（新） | 默认等同/JSON 覆盖/校验/fail-open |
| `tests/CadAgent.View.Tests/IndexEquivalencePropertyTests.cs`（新） | 语料+对抗语料索引↔线性全等 |
| `tests/CadAgent.View.Tests/LodSemanticInvarianceTests.cs`（新） | LOD 不改命中/选择 |
| `tests/CadAgent.View.Tests/SnapshotCanvasParityTests.cs`（新） | 快照↔画布结构/像素对拍（语料 gated） |
| `tests/CadAgent.Data.Tests/DxfRoundTripCorpusTests.cs`（新） | 往返「实体数 + 独立语义签名 + 投影哈希」（语料 gated） |
| `tests/CadAgent.Data.Tests/HashProjectionMutationTests.cs`（新） | 每投影字段变异必改哈希 |
| `tests/CadAgent.Data.Tests/CensusCorpusTests.cs`（新） | 语料 census 状态/二开不重读/只读目录 |
| `tests/CadAgent.View.Tests/CorpusTestLocator.cs`（新） | 语料路径/缺失 Skip 共用 helper |

---

## Task 1: 语料清单、`--corpus` 基线与 summary JSON

**Files:**
- Create: `tools/CadAgent.PerfBaseline/Corpus.cs`
- Create: `tools/CadAgent.PerfBaseline/MetricsModel.cs`
- Modify: `tools/CadAgent.PerfBaseline/Program.cs`（抽出 `Metrics`；新增 `--corpus`/`--manifest-out`）
- Create: `tests/CadAgent.PerfBaseline.Tests/CadAgent.PerfBaseline.Tests.csproj`
- Create: `tests/CadAgent.PerfBaseline.Tests/CorpusTests.cs`
- Modify: `tools/CadAgent.PerfBaseline/CadAgent.PerfBaseline.csproj`（InternalsVisibleTo）
- Modify: `CadAgent.sln`

**Interfaces:**
- Produces:
```csharp
internal sealed class Metrics { /* 既有字段原样 */ public string Key = ""; public BaselineEntry ToEntry(); }
internal sealed record BaselineEntry(string Name, string Kind, long SourceBytes, int ItemCount,
    double FrameMs, double HitPerItemMs, double RefinedMs, double SnapshotMs, double RebuildMs,
    double LoadMs, double BuildMs, double IndexMs, double HashMs, long MemoryMb, string? Sha256);
internal sealed record BaselineFile(int SchemaVersion, string MachineTag, DateTime CapturedAtUtc,
    string Framework, string Os, int Samples, Dictionary<string, BaselineEntry> Drawings);
internal static class Corpus
{
    public static IReadOnlyList<string> Discover(string root, bool recursive);
    public static CorpusManifest BuildManifest(string root, bool recursive);
    public static void WriteManifest(CorpusManifest manifest, string outPath);
}
internal sealed record CorpusManifestEntry(string RelativePath, long Bytes, string Sha256, DateTime MtimeUtc);
internal sealed record CorpusManifest(DateTime CapturedAtUtc, IReadOnlyList<CorpusManifestEntry> Files);
```

- [ ] **Step 1: 建测试项目与失败测试**

`tests/CadAgent.PerfBaseline.Tests/CadAgent.PerfBaseline.Tests.csproj`：

```xml
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net8.0</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
    <IsPackable>false</IsPackable>
    <IsTestProject>true</IsTestProject>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="coverlet.collector" Version="6.0.0" />
    <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.8.0" />
    <PackageReference Include="xunit" Version="2.5.3" />
    <PackageReference Include="xunit.runner.visualstudio" Version="2.5.3" />
  </ItemGroup>
  <ItemGroup>
    <Using Include="Xunit" />
    <ProjectReference Include="..\..\tools\CadAgent.PerfBaseline\CadAgent.PerfBaseline.csproj" />
  </ItemGroup>
</Project>
```

`CorpusTests.cs`：

```csharp
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CadAgent.PerfBaseline;
using Xunit;

namespace CadAgent.PerfBaseline.Tests;

public class CorpusTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "corpus-tests-" + Guid.NewGuid().ToString("N"));
    public CorpusTests() => Directory.CreateDirectory(_root);
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void Discover_SortsByRelativePath_AndSkipsWorkingSidecars()
    {
        Directory.CreateDirectory(Path.Combine(_root, "b"));
        File.WriteAllText(Path.Combine(_root, "b", "z.dwg"), "z");
        File.WriteAllText(Path.Combine(_root, "a.dwg"), "a");
        File.WriteAllText(Path.Combine(_root, "a.dwg.working.dxf"), "w");

        var files = Corpus.Discover(_root, recursive: true);

        Assert.Equal(new[] { "a.dwg", Path.Combine("b", "z.dwg") },
            files.Select(f => Path.GetRelativePath(_root, f)));
    }

    [Fact]
    public void Discover_NonRecursive_IgnoresSubdirectories()
    {
        Directory.CreateDirectory(Path.Combine(_root, "sub"));
        File.WriteAllText(Path.Combine(_root, "sub", "x.dwg"), "x");
        File.WriteAllText(Path.Combine(_root, "top.dxf"), "t");

        var files = Corpus.Discover(_root, recursive: false);

        Assert.Single(files);
        Assert.EndsWith("top.dxf", files[0]);
    }

    [Fact]
    public void Manifest_RecordsSha256AndLength()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("hello corpus");
        string p = Path.Combine(_root, "hello.dwg");
        File.WriteAllBytes(p, bytes);

        var manifest = Corpus.BuildManifest(_root, recursive: false);
        var e = Assert.Single(manifest.Files);

        Assert.Equal("hello.dwg", e.RelativePath);
        Assert.Equal(bytes.Length, e.Bytes);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), e.Sha256);
    }

    [Fact]
    public void BaselineFile_RoundTripsThroughJson()
    {
        var file = new BaselineFile(1, "m", new DateTime(2026, 11, 27, 0, 0, 0, DateTimeKind.Utc),
            "net8.0", "win", 3, new Dictionary<string, BaselineEntry>
            {
                ["a.dwg"] = new("a", "drawing", 10, 2, 1, 0.1, 2, 3, 4, 5, 6, 7, 8, 9, null),
            });

        var back = JsonSerializer.Deserialize<BaselineFile>(JsonSerializer.Serialize(file))!;

        Assert.Equal("a.dwg", Assert.Single(back.Drawings).Key);
        Assert.Equal(1, back.Drawings["a.dwg"].FrameMs);
    }
}
```

- [ ] **Step 2: 运行确认失败**

```bash
dotnet test tests/CadAgent.PerfBaseline.Tests -v q > outputs/perf-baseline/t1-red.log 2>&1
```

预期：编译失败（`Corpus`/`MetricsModel` 不存在）。

- [ ] **Step 3: 实现 MetricsModel 与 Corpus**

`MetricsModel.cs`：把 `Program.cs` 内 `private sealed class Metrics` 整段移出，改 `internal sealed class Metrics`，新增：

```csharp
public string Key = "";
public string? Sha256;

public BaselineEntry ToEntry() => new(Name, Kind, SourceBytes, ItemCount,
    InteractiveFrameMs, HitMedianPerCallMs, RefinedFrameMs, SnapshotMs, InteractiveRebuildMedianMs,
    LoadSourceMs < 0 ? LoadWorkingMs : LoadSourceMs, BuildMs, IndexBuildMs, HashColdMs,
    ManagedMb, Sha256);
```

`Corpus.cs`：

```csharp
using System.Security.Cryptography;
using System.Text.Json;

namespace CadAgent.PerfBaseline;
internal sealed record CorpusManifestEntry(string RelativePath, long Bytes, string Sha256, DateTime MtimeUtc);
internal sealed record CorpusManifest(DateTime CapturedAtUtc, IReadOnlyList<CorpusManifestEntry> Files);

internal static class Corpus
{
    public static IReadOnlyList<string> Discover(string root, bool recursive)
    {
        var option = recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
        return Directory.EnumerateFiles(root, "*", option)
            .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".dwg" or ".dxf")
            .Where(f => !f.EndsWith(".working.dxf", StringComparison.OrdinalIgnoreCase))
            .Select(Path.GetFullPath)
            .OrderBy(f => Path.GetRelativePath(root, f), StringComparer.Ordinal)
            .ToList();
    }

    public static CorpusManifest BuildManifest(string root, bool recursive)
    {
        var entries = Discover(root, recursive).Select(f =>
        {
            var fi = new FileInfo(f);
            using FileStream fs = File.OpenRead(f);
            return new CorpusManifestEntry(
                Path.GetRelativePath(root, f), fi.Length,
                Convert.ToHexString(SHA256.HashData(fs)), fi.LastWriteTimeUtc);
        }).ToList();
        return new CorpusManifest(DateTime.UtcNow, entries);
    }

    public static void WriteManifest(CorpusManifest manifest, string outPath)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(outPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        }));
    }
}
```

- [ ] **Step 4: 接入 `--corpus` 与 `--manifest-out`**

`tools/CadAgent.PerfBaseline/CadAgent.PerfBaseline.csproj` 增加（测试项目需访问 internal）：

```xml
<ItemGroup>
  <InternalsVisibleTo Include="CadAgent.PerfBaseline.Tests" />
</ItemGroup>
```

`Program.cs`：

```csharp
private const string Usage =
    "usage: CadAgent.PerfBaseline [--out <file.md>] [--synth 20k|80k|200k] [--drawing <path>]... " +
    "[--corpus <dir> [--no-recursive] [--manifest-out <manifest.json>] [--summary <summary.json>]] " +
    "(no mode = synth 20k/80k/200k)";
```

`TryParseArgs` 增加三个参数（未知/缺值/重复仍报错，沿用现有模式）；`Main` 中：

```csharp
if (corpusDir is not null)
{
    string root = Path.GetFullPath(corpusDir);
    var manifest = Corpus.BuildManifest(root, recursive);
    if (manifestOut is not null) Corpus.WriteManifest(manifest, manifestOut);
    var summary = new BaselineFile(1, MachineTag(), DateTime.UtcNow,
        RuntimeInformation.FrameworkDescription, RuntimeInformation.OSDescription, FrameSamples, new());
    foreach (string d in Corpus.Discover(root, recursive))
    {
        Metrics m = RunDrawing(d); // RunDrawing 签名改为返回 Metrics（删除全局 LastMetrics 写法）
        m.Key = Path.GetRelativePath(root, Path.GetFullPath(d));
        m.Sha256 = manifest.Files.First(e => e.RelativePath == m.Key).Sha256;
        summary.Drawings[m.Key] = m.ToEntry();
    }
    if (summaryOut is not null) File.WriteAllText(summaryOut,
        JsonSerializer.Serialize(summary, new JsonSerializerOptions { WriteIndented = true }));
}
```

`RunDrawing` 改签名返回 `Metrics`（`BenchDrawing` 同样返回）；`Main` 中原 `--drawing` 多张循环也改用返回值。`MachineTag()`：

```csharp
private static string MachineTag() =>
    $"{RuntimeInformation.OSDescription}|{Environment.ProcessorCount}cpu|headless-skia-{FrameWidth}x{FrameHeight}";
```

`--corpus` 与 `--drawing`/`--synth` 互斥；同时给出报错。

- [ ] **Step 5: 单测绿 + 提交**

```bash
dotnet test tests/CadAgent.PerfBaseline.Tests -v q > outputs/perf-baseline/t1-green.log 2>&1
git add tools/CadAgent.PerfBaseline tests/CadAgent.PerfBaseline.Tests CadAgent.sln
git commit -m "feat(tools): 语料清单与 --corpus 基线"
```

- [ ] **Step 6: 复制 12 张语料并跑 M1 基线**

```bash
export CORPUS_SRC="D:/work files/斯拉克文件/金堂县新型城镇化综合实验区安置房项目一号安置点（栖贤雅庭）设计文件CAD归档   通过法院邮件收到10月23日/原版（有电子签名）"
mkdir -p outputs/perf-baseline/corpus/{design,structure,plumbing}
cp "$CORPUS_SRC/设初/图纸目录.dwg" outputs/perf-baseline/corpus/design/
cp "$CORPUS_SRC/设初/地上/商业/16#3.7.dwg" outputs/perf-baseline/corpus/design/
cp "$CORPUS_SRC/设初/地上/商业/17#3.7.dwg" outputs/perf-baseline/corpus/design/
cp "$CORPUS_SRC/设初/地上/地上B户型/B户型 3.7.dwg" outputs/perf-baseline/corpus/design/
for f in 14#_t3 15#_t3 16#_t3 17#_t3 18#_t3 19#_t3; do cp "$CORPUS_SRC/结初/$f.dwg" outputs/perf-baseline/corpus/structure/; done
cp "$CORPUS_SRC/水初/水初-B户型（有签名）.dwg" outputs/perf-baseline/corpus/plumbing/
cp "$CORPUS_SRC/水初/水初-地下室（退1700版）(给排水)（有签名）.dwg" outputs/perf-baseline/corpus/plumbing/

dotnet run -c Release --project tools/CadAgent.PerfBaseline -- \
  --corpus outputs/perf-baseline/corpus \
  --manifest-out outputs/perf-baseline/corpus/manifest.json \
  --summary outputs/perf-baseline/generalization/summary.json \
  --out outputs/perf-baseline/generalization/run.md \
  > outputs/perf-baseline/generalization/run.log 2>&1
```

预期：12 张全部产出指标；summary.json 含 12 键；硬目标逐图 PASS/MISS 在 run.md。

- [ ] **Step 7: 记录 M1 结果并提交（仅报告不入库）**

将 `run.md` 的指标表复制进 `docs/superpowers/plans/2026-11-27-item3-generalization.md` 的执行记录（仅数字，不含绝对路径）。

```bash
git add docs/superpowers/plans/2026-11-27-item3-generalization.md
git commit -m "docs(plan): M1 十二图基线结果"
```

---

## Task 2: 基线对比（非门禁 `--compare`）

**Files:**
- Create: `tools/CadAgent.PerfBaseline/Compare.cs`
- Modify: `tools/CadAgent.PerfBaseline/Program.cs`
- Test: `tests/CadAgent.PerfBaseline.Tests/CompareTests.cs`

**Interfaces:**
```csharp
internal enum Verdict { Pass, Regress, Improve, Missing, New, TargetMiss, Info }
internal sealed record MetricComparison(string Metric, double? Before, double? After, Verdict Verdict);
internal static class Compare
{
    public static Verdict Judge(double before, double after, double tolerancePercent);
    public static IReadOnlyList<MetricComparison> CompareEntries(BaselineEntry? before, BaselineEntry after, double tolerancePercent);
}
```

- [ ] **Step 1: 失败测试**

```csharp
using CadAgent.PerfBaseline;
using Xunit;

namespace CadAgent.PerfBaseline.Tests;

public class CompareTests
{
    private static BaselineEntry Entry(double frame = 10, double hit = 1, double refined = 100, double snap = 100) =>
        new("d", "drawing", 1, 1, frame, hit, refined, snap, 50, 1, 1, 1, 1, 1, null);

    [Theory]
    [InlineData(100, 120, Verdict.Pass)]   // +20% 边界
    [InlineData(100, 120.01, Verdict.Regress)]
    [InlineData(100, 80, Verdict.Improve)] // -20% 边界
    [InlineData(100, 80.01, Verdict.Pass)]
    [InlineData(0, 0, Verdict.Pass)]
    [InlineData(0, 1, Verdict.Regress)]
    public void Judge_BoundaryAndZero(double before, double after, Verdict expected) =>
        Assert.Equal(expected, Compare.Judge(before, after, 20));

    [Fact]
    public void CompareEntries_NewAndMissing()
    {
        var current = Entry();
        Assert.All(Compare.CompareEntries(null, current, 20), c => Assert.Equal(Verdict.New, c.Verdict));
        Assert.All(Compare.CompareEntries(current, null!, 20), c => Assert.Equal(Verdict.Missing, c.Verdict));
    }

    [Fact]
    public void CompareEntries_TargetMissIsFlaggedOnJudgedMetrics()
    {
        var current = Entry(frame: 60, hit: 3, refined: 200, snap: 200); // 全部超绝对目标
        var result = Compare.CompareEntries(Entry(), current, 20);
        Assert.Contains(result, c => c.Metric == "frameMs" && c.Verdict == Verdict.TargetMiss);
        Assert.Contains(result, c => c.Metric == "hitPerItemMs" && c.Verdict == Verdict.TargetMiss);
    }

    [Fact]
    public void CompareEntries_RebuildIsInfoOnly()
    {
        var result = Compare.CompareEntries(Entry(), Entry() with { RebuildMs = 500 }, 20);
        Assert.All(result.Where(c => c.Metric == "rebuildMs"), c => Assert.Equal(Verdict.Info, c.Verdict));
    }
}
```

- [ ] **Step 2: 运行确认失败**

```bash
dotnet test tests/CadAgent.PerfBaseline.Tests -v q > outputs/perf-baseline/t2-red.log 2>&1
```

- [ ] **Step 3: 实现 Compare**

```csharp
namespace CadAgent.PerfBaseline;

internal static class Compare
{
    private const double FrameTarget = 50, HitTarget = 2, RefinedTarget = 150, SnapshotTarget = 150;

    public static Verdict Judge(double before, double after, double tolerancePercent)
    {
        if (!double.IsFinite(before) || before <= 0)
            return after <= before ? Verdict.Pass : Verdict.Regress;
        double hi = before * (1 + tolerancePercent / 100);
        double lo = before * (1 - tolerancePercent / 100);
        return after > hi ? Verdict.Regress : after < lo ? Verdict.Improve : Verdict.Pass;
    }

    public static IReadOnlyList<MetricComparison> CompareEntries(
        BaselineEntry? before, BaselineEntry? after, double tolerancePercent)
    {
        if (after is null)
            return new[] { "frameMs", "hitPerItemMs", "refinedMs", "snapshotMs", "rebuildMs", "loadMs", "buildMs", "indexMs", "hashMs", "memoryMb" }
                .Select(name => new MetricComparison(name, before is null ? null : MetricOf(before, name), null, Verdict.Missing))
                .ToList();

        var list = new List<MetricComparison>
        {
            JudgeEntry("frameMs", before?.FrameMs, after.FrameMs, tolerancePercent, FrameTarget),
            JudgeEntry("hitPerItemMs", before?.HitPerItemMs, after.HitPerItemMs, tolerancePercent, HitTarget),
            JudgeEntry("refinedMs", before?.RefinedMs, after.RefinedMs, tolerancePercent, RefinedTarget),
            JudgeEntry("snapshotMs", before?.SnapshotMs, after.SnapshotMs, tolerancePercent, SnapshotTarget),
            Info("rebuildMs", before?.RebuildMs, after.RebuildMs),
            Info("loadMs", before?.LoadMs, after.LoadMs),
            Info("buildMs", before?.BuildMs, after.BuildMs),
            Info("indexMs", before?.IndexMs, after.IndexMs),
            Info("hashMs", before?.HashMs, after.HashMs),
            Info("memoryMb", before?.MemoryMb, after.MemoryMb),
        };
        return list;
    }

    private static double MetricOf(BaselineEntry e, string name) => name switch
    {
        "frameMs" => e.FrameMs, "hitPerItemMs" => e.HitPerItemMs, "refinedMs" => e.RefinedMs,
        "snapshotMs" => e.SnapshotMs, "rebuildMs" => e.RebuildMs, "loadMs" => e.LoadMs,
        "buildMs" => e.BuildMs, "indexMs" => e.IndexMs, "hashMs" => e.HashMs,
        _ => e.MemoryMb,
    };

    private static MetricComparison JudgeEntry(string name, double? before, double after,
        double tolerance, double target)
    {
        if (before is null) return new(name, null, after, Verdict.New);
        if (after > target) return new(name, before, after, Verdict.TargetMiss);
        return new(name, before, after, Judge(before.Value, after, tolerance));
    }

    private static MetricComparison Info(string name, double? before, double after) =>
        new(name, before, after, before is null ? Verdict.New : Verdict.Info);
}
```

- [ ] **Step 4: 接入 CLI**

`Program.cs` 参数：`--baseline <json>`、`--compare`、`--tolerance <percent>`、`--write-baseline <json>`。

- `--compare` 必须同时给 `--baseline`；缺省 tolerance=20；范围 0–1000。
- `--write-baseline` 与 `--compare` 互斥：把本次 summary 写出后退出。
- 对比输出表（md）：`drawing | metric | before | after | verdict`；汇总 `REGRESS=n, IMPROVE=n, TARGET_MISS=n`。
- 退出码恒 0（性能判定不影响）；仅参数/IO 错误非 0。

```csharp
private static void WriteCompare(BaselineFile baseline, BaselineFile current,
    double tolerance, string outPath)
{
    var lines = new List<string> { "| drawing | metric | before | after | verdict |", "|---|---|---|---|---|" };
    int regress = 0, improve = 0, miss = 0;
    foreach (var (key, after) in current.Drawings.OrderBy(k => k.Key, StringComparer.Ordinal))
    {
        baseline.Drawings.TryGetValue(key, out BaselineEntry? before);
        foreach (var c in Compare.CompareEntries(before, after, tolerance))
        {
            if (c.Verdict == Verdict.Regress) regress++;
            if (c.Verdict == Verdict.Improve) improve++;
            if (c.Verdict == Verdict.TargetMiss) miss++;
            lines.Add($"| {key} | {c.Metric} | {c.Before:0.###} | {c.After:0.###} | {c.Verdict} |");
        }
    }
    lines.Add("");
    lines.Add($"REGRESS={regress} IMPROVE={improve} TARGET_MISS={miss}");
    File.WriteAllText(outPath, string.Join(Environment.NewLine, lines), new UTF8Encoding(false));
}
```

- [ ] **Step 5: 单测绿 + 提交**

```bash
dotnet test tests/CadAgent.PerfBaseline.Tests -v q > outputs/perf-baseline/t2-green.log 2>&1
git add tools/CadAgent.PerfBaseline tests/CadAgent.PerfBaseline.Tests
git commit -m "feat(tools): 非门禁基线对比 --compare"
```

---

## Task 3: RenderOptions 配置化（默认值零变化）

**Files:**
- Create: `src/CadAgent.View/Rendering/RenderOptions.cs`
- Modify: `src/CadAgent.View/Rendering/RenderItemIndex.cs`
- Modify: `src/CadAgent.View/Rendering/RenderItemDrawer.cs`
- Modify: `src/CadAgent.View/Controls/DrawingCanvas.cs`
- Modify: `src/CadAgent.View/Rendering/RenderSnapshotProvider.cs`
- Modify: `src/CadAgent.View/ViewModels/CanvasViewModel.cs`
- Modify: `src/CadAgent.View/ViewModels/MainViewModel.cs`
- Modify: `src/CadAgent.View/MainWindow.cs`
- Test: `tests/CadAgent.View.Tests/RenderOptionsTests.cs`

**Interfaces:**
```csharp
public sealed record RenderOptions
{
    public static RenderOptions Default { get; } = new();
    public IndexOptions Index { get; init; } = new();
    public QualityOptions Quality { get; init; } = new();
    public SelectionOptions Selection { get; init; } = new();
    public CacheOptions Cache { get; init; } = new();
    public InteractionOptions Interaction { get; init; } = new();
    public TextOptions Text { get; init; } = new();

    public RenderOptionsLoadResult Validate();
    public static RenderOptionsLoadResult Load(string? path);
}
public sealed record RenderOptionsLoadResult(RenderOptions Options, IReadOnlyList<string> Warnings);
public sealed record IndexOptions { public int MinCellsPerAxis { get; init; } = 32; public int MaxCellsPerAxis { get; init; } = 512; public int MaxCellsPerItem { get; init; } = 64; }
public sealed record QualityOptions
{
    public QualityThresholds Refined { get; init; } = new() { HatchMinAreaPx2 = 4, HatchMaxPoints = 2000, TinyExtentPx = 0.5, SimplifyStepPx = 0.5, TextSkipBelowPx = 2, TextSimplifyBelowPx = 6 };
    public QualityThresholds Interactive { get; init; } = new() { HatchMinAreaPx2 = 16, HatchMaxPoints = 500, TinyExtentPx = 1.0, SimplifyStepPx = 1.0, TextSkipBelowPx = 4, TextSimplifyBelowPx = 10 };
    public QualityThresholds For(RenderQuality quality) => quality == RenderQuality.Refined ? Refined : Interactive;
}
public sealed record QualityThresholds
{
    public double HatchMinAreaPx2 { get; init; }
    public int HatchMaxPoints { get; init; }
    public double TinyExtentPx { get; init; }
    public double SimplifyStepPx { get; init; }
    public double TextSkipBelowPx { get; init; }
    public double TextSimplifyBelowPx { get; init; }
}
public sealed record SelectionOptions { public int MaxPoints { get; init; } = 2000; public double MaxViewportFraction { get; init; } = 0.25; }
public sealed record CacheOptions { public double MarginPx { get; init; } = 128; public int IdleRefineMs { get; init; } = 150; }
public sealed record InteractionOptions { public double WheelZoomBase { get; init; } = 1.2; public double PickTolerancePx { get; init; } = 5; }
public sealed record TextOptions { public double WidthPerHeight { get; init; } = 0.6; }
```

- [ ] **Step 1: 失败测试（默认等同 + JSON 覆盖 + 校验/fail-open）**

```csharp
using System.Text.Json;
using CadAgent.View.Rendering;
using Xunit;

namespace CadAgent.View.Tests;

public class RenderOptionsTests
{
    [Fact]
    public void Default_MatchesLegacyConstants()
    {
        var o = RenderOptions.Default;
        Assert.Equal(32, o.Index.MinCellsPerAxis);
        Assert.Equal(512, o.Index.MaxCellsPerAxis);
        Assert.Equal(64, o.Index.MaxCellsPerItem);
        Assert.Equal(4, o.Quality.Refined.HatchMinAreaPx2);
        Assert.Equal(2000, o.Quality.Refined.HatchMaxPoints);
        Assert.Equal(0.5, o.Quality.Refined.TinyExtentPx);
        Assert.Equal(0.5, o.Quality.Refined.SimplifyStepPx);
        Assert.Equal(2, o.Quality.Refined.TextSkipBelowPx);
        Assert.Equal(6, o.Quality.Refined.TextSimplifyBelowPx);
        Assert.Equal(16, o.Quality.Interactive.HatchMinAreaPx2);
        Assert.Equal(500, o.Quality.Interactive.HatchMaxPoints);
        Assert.Equal(2000, o.Selection.MaxPoints);
        Assert.Equal(0.25, o.Selection.MaxViewportFraction);
        Assert.Equal(128, o.Cache.MarginPx);
        Assert.Equal(150, o.Cache.IdleRefineMs);
        Assert.Equal(0.6, o.Text.WidthPerHeight);
    }

    [Fact]
    public void Load_PartialJson_OverridesOnlyGivenFields()
    {
        string path = Path.Combine(Path.GetTempPath(), "render-options-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, """{ "quality": { "refined": { "hatchMaxPoints": 1234 } }, "cache": { "marginPx": 64 } }""");
        try
        {
            var result = RenderOptions.Load(path);
            Assert.Empty(result.Warnings);
            Assert.Equal(1234, result.Options.Quality.Refined.HatchMaxPoints);
            Assert.Equal(4, result.Options.Quality.Refined.HatchMinAreaPx2);
            Assert.Equal(64, result.Options.Cache.MarginPx);
            Assert.Equal(150, result.Options.Cache.IdleRefineMs);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Load_InvalidJson_FallsBackToDefaultWithWarning()
    {
        string path = Path.Combine(Path.GetTempPath(), "render-options-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, "{ not json");
        try
        {
            var result = RenderOptions.Load(path);
            Assert.Equal(2000, result.Options.Quality.Refined.HatchMaxPoints);
            Assert.Contains(result.Warnings, w => w.Contains("config invalid", StringComparison.Ordinal));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Load_OutOfRange_ClampsFieldToDefaultWithWarning()
    {
        string path = Path.Combine(Path.GetTempPath(), "render-options-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, """{ "index": { "minCellsPerAxis": 0, "maxCellsPerAxis": 99999 }, "selection": { "maxViewportFraction": 2 } }""");
        try
        {
            var result = RenderOptions.Load(path);
            Assert.Equal(32, result.Options.Index.MinCellsPerAxis);
            Assert.Equal(512, result.Options.Index.MaxCellsPerAxis);
            Assert.Equal(0.25, result.Options.Selection.MaxViewportFraction);
            Assert.NotEmpty(result.Warnings);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Load_MissingFile_WarnsButKeepsDefault()
    {
        var result = RenderOptions.Load(Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".json"));
        Assert.Equal(2000, result.Options.Quality.Refined.HatchMaxPoints);
        Assert.Single(result.Warnings);
    }
}
```

- [ ] **Step 2: 运行确认失败**

```bash
dotnet test tests/CadAgent.View.Tests --filter "FullyQualifiedName~RenderOptionsTests" -v q > outputs/perf-baseline/t3-red.log 2>&1
```

- [ ] **Step 3: 实现 RenderOptions 与校验**

`RenderOptions.cs` 使用 `System.Text.Json`（camelCase、忽略注释/尾逗号）。校验规则按 spec §3.2：格数 1–4096、每项 1–1024、点数/面积/占比 >0、占比 ≤1、边距 ≥0、延时 ≥0、文本宽高比 0.1–2、文本 simplify>skip>0、滚轮 1.01–4、容差 0.1–50。每个越界字段回退默认并追加警告（含字段名与原值）。

```csharp
public RenderOptionsLoadResult Validate()
{
    var warnings = new List<string>();
    int minCells = Check("index.minCellsPerAxis", Index.MinCellsPerAxis, 1, 4096, 32, warnings);
    var index = new IndexOptions
    {
        MinCellsPerAxis = minCells,
        MaxCellsPerAxis = Check("index.maxCellsPerAxis", Index.MaxCellsPerAxis, minCells, 4096, 512, warnings),
        MaxCellsPerItem = Check("index.maxCellsPerItem", Index.MaxCellsPerItem, 1, 1024, 64, warnings),
    };
    // Quality/Selection/Cache/Interaction/Text：逐字段校验（越界回默认 + 警告）。
    return new RenderOptionsLoadResult(new RenderOptions
    {
        Index = index, Quality = ValidateQuality(Quality, warnings), Selection = ValidateSelection(Selection, warnings),
        Cache = ValidateCache(Cache, warnings), Interaction = ValidateInteraction(Interaction, warnings),
        Text = ValidateText(Text, warnings),
    }, warnings);
}

private static QualityOptions ValidateQuality(QualityOptions value, List<string> w)
{
    var d = new QualityOptions();
    return new QualityOptions
    {
        Refined = ValidateThresholds("quality.refined", value.Refined, d.Refined, w),
        Interactive = ValidateThresholds("quality.interactive", value.Interactive, d.Interactive, w),
    };
}

private static QualityThresholds ValidateThresholds(string name, QualityThresholds t, QualityThresholds d, List<string> w)
{
    double skip = Check($"{name}.textSkipBelowPx", t.TextSkipBelowPx, 0.1, 32, d.TextSkipBelowPx, w);
    double simplify = Check($"{name}.textSimplifyBelowPx", t.TextSimplifyBelowPx, skip + 0.1, 64, d.TextSimplifyBelowPx, w);
    return new QualityThresholds
    {
        HatchMinAreaPx2 = Check($"{name}.hatchMinAreaPx2", t.HatchMinAreaPx2, 0.01, 4096, d.HatchMinAreaPx2, w),
        HatchMaxPoints = Check($"{name}.hatchMaxPoints", t.HatchMaxPoints, 1, 1_000_000, d.HatchMaxPoints, w),
        TinyExtentPx = Check($"{name}.tinyExtentPx", t.TinyExtentPx, 0.01, 16, d.TinyExtentPx, w),
        SimplifyStepPx = Check($"{name}.simplifyStepPx", t.SimplifyStepPx, 0.01, 16, d.SimplifyStepPx, w),
        TextSkipBelowPx = skip, TextSimplifyBelowPx = simplify,
    };
}

private static SelectionOptions ValidateSelection(SelectionOptions value, List<string> w)
{
    var d = new SelectionOptions();
    return new SelectionOptions
    {
        MaxPoints = Check("selection.maxPoints", value.MaxPoints, 1, 1_000_000, d.MaxPoints, w),
        MaxViewportFraction = Check("selection.maxViewportFraction", value.MaxViewportFraction, 0.001, 1, d.MaxViewportFraction, w),
    };
}

private static CacheOptions ValidateCache(CacheOptions value, List<string> w)
{
    var d = new CacheOptions();
    return new CacheOptions
    {
        MarginPx = Check("cache.marginPx", value.MarginPx, 0, 1024, d.MarginPx, w),
        IdleRefineMs = Check("cache.idleRefineMs", value.IdleRefineMs, 0, 5000, d.IdleRefineMs, w),
    };
}

private static InteractionOptions ValidateInteraction(InteractionOptions value, List<string> w)
{
    var d = new InteractionOptions();
    return new InteractionOptions
    {
        WheelZoomBase = Check("interaction.wheelZoomBase", value.WheelZoomBase, 1.01, 4, d.WheelZoomBase, w),
        PickTolerancePx = Check("interaction.pickTolerancePx", value.PickTolerancePx, 0.1, 50, d.PickTolerancePx, w),
    };
}

private static TextOptions ValidateText(TextOptions value, List<string> w)
{
    var d = new TextOptions();
    return new TextOptions { WidthPerHeight = Check("text.widthPerHeight", value.WidthPerHeight, 0.1, 2, d.WidthPerHeight, w) };
}

private static int Check(string name, int value, int min, int max, int fallback, List<string> warnings)
{
    if (value < min || value > max) { warnings.Add($"{name}={value} out of [{min},{max}], using {fallback}"); return fallback; }
    return value;
}
private static double Check(string name, double value, double min, double max, double fallback, List<string> warnings)
{
    if (!double.IsFinite(value) || value < min || value > max) { warnings.Add($"{name}={value} out of [{min},{max}], using {fallback}"); return fallback; }
    return value;
}
public static RenderOptionsLoadResult Load(string? path)
{
    if (string.IsNullOrWhiteSpace(path)) return new(Default, Array.Empty<string>());
    if (!File.Exists(path)) return new(Default, new[] { $"config not found: {path}" });
    try
    {
        var parsed = JsonSerializer.Deserialize<RenderOptions>(File.ReadAllText(path), new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true,
        }) ?? Default;
        return parsed.Validate();
    }
    catch (Exception ex) when (ex is JsonException or IOException)
    {
        return new(Default, new[] { $"config invalid: {ex.Message}" });
    }
}
```

注意：`RenderOptions` 及子记录必须用**属性初始化器**而非主构造函数，缺省字段才能在部分 JSON 中保留默认值。

- [ ] **Step 4: 消费方改造（默认参数保持兼容）**

`RenderItemIndex`：

```csharp
// options 参数**不设默认值**：与既有 (items, int=32, int=512, int=64) 重载同时存在时，
// `new RenderItemIndex(items)` 会因两个全可选构造而歧义（CS0121）。
public RenderItemIndex(IReadOnlyList<RenderItem> items, RenderOptions options)
    : this(items, options.Index, options.Text) { }

private RenderItemIndex(IReadOnlyList<RenderItem> items, IndexOptions index, TextOptions text)
{
    int min = index.MinCellsPerAxis, max = index.MaxCellsPerAxis, perItem = index.MaxCellsPerItem;
    // 原构造体逐行搬入（保留既有 min/max/perItem 语义），文本命中盒宽度改用 text.WidthPerHeight。
}

// 既有 int 重载签名与默认值原样保留（既有 12+ 处测试调用不改）。
```

`CanvasViewModel` 侧调用改为 `new RenderItemIndex(items, Options)`。

`RenderItemDrawer`：

```csharp
private readonly RenderOptions _options;
public RenderItemDrawer(RenderOptions? options = null) => _options = options ?? RenderOptions.Default;

public static RenderDecision DecideText(double screenFontPx, RenderQuality quality, QualityOptions? qualityOptions = null)
{
    var t = (qualityOptions ?? new QualityOptions()).For(quality);
    if (!double.IsFinite(screenFontPx) || screenFontPx <= 0) return RenderDecision.Skip;
    return screenFontPx < t.TextSkipBelowPx ? RenderDecision.Skip
        : screenFontPx < t.TextSimplifyBelowPx ? RenderDecision.Simplified : RenderDecision.Full;
}
```

同样改造 `DecideHatch`/`DecideTiny`/`IsOverBudget`（`SelectionOptions? selection = null`）。实例 `Draw`/`DrawSelection` 内部统一用 `_options.Quality` 与 `_options.Selection`；`Simplify` 调用传 `_options.Quality.For(quality).SimplifyStepPx`。静态旧签名保留（委托默认 options），既有测试不改即通过。

`DrawingCanvas`：

```csharp
public DrawingCanvas(CanvasViewModel viewModel, RenderOptions? options = null)
{
    _options = options ?? RenderOptions.Default;
    ...
}
private readonly RenderOptions _options;
```

- `CacheMargin` 常量替换为 `_options.Cache.MarginPx`（含外扩位图尺寸、`PanBy` 命中判定、`CacheProjection` 偏移）。
- `DefaultIdleRefineMs` 替换为 `_options.Cache.IdleRefineMs`（`IdleRefineMs` 测试 seam 仍优先）。
- `WheelZoomBase`/`PickTolerancePixels` 替换为 `_options.Interaction`。
- 文本边距 `_textMarginAscentWorld = 1.2 * maxHeight` 保持；宽度用 `_options.Text.WidthPerHeight`。
- `IsOverBudget` 调用传 `_options.Selection`。

`RenderSnapshotProvider`：

```csharp
public RenderSnapshotProvider(DrawingSession session, RenderOptions? options = null)
{
    _options = options ?? RenderOptions.Default;
    ...
}
private sealed class SnapshotControl(..., RenderOptions options) { _drawer = new RenderItemDrawer(options); }
```

`CanvasViewModel`：

```csharp
public CanvasViewModel(IReadOnlyList<RenderItem> items, RenderOptions? options = null)
{
    Options = options ?? RenderOptions.Default;
    Items = items;
    Index = new RenderItemIndex(items, Options);
}
public RenderOptions Options { get; }
```

`Refresh` 重建索引传 `Options`。

`MainViewModel`：

```csharp
public RenderOptions RenderOptions { get; }
public IReadOnlyList<string> RenderConfigWarnings { get; }

public MainViewModel(string drawingPath, string projectDir, IReadOnlyList<string>? skillDirs = null)
    : this(drawingPath, projectDir, skillDirs, RenderOptions.Load(Environment.GetEnvironmentVariable("CADAGENT_RENDER_CONFIG"))) { }

internal MainViewModel(string drawingPath, string projectDir, IReadOnlyList<string>? skillDirs, RenderOptionsLoadResult render)
{
    RenderOptions = render.Options;
    RenderConfigWarnings = render.Warnings;
    // 原构造体移入此 ctor
}
```

`MainWindow` 构造末尾参数加 `RenderOptions? renderOptions = null`；`Canvas = new CanvasViewModel(items, renderOptions ?? vm.RenderOptions)`，`_canvasControl = new DrawingCanvas(Canvas, renderOptions ?? vm.RenderOptions)`。

- [ ] **Step 5: 默认行为零变化验证**

```bash
dotnet test tests/CadAgent.View.Tests --filter "FullyQualifiedName~RenderOptionsTests|FullyQualifiedName~RenderItemDrawer|FullyQualifiedName~DrawingCanvasCache|FullyQualifiedName~CanvasHeadless" -v q > outputs/perf-baseline/t3-focused.log 2>&1
dotnet test tests/CadAgent.View.Tests -v q > outputs/perf-baseline/t3-view.log 2>&1
```

预期：RenderOptionsTests 5/5；既有 LOD/缓存/裁剪测试全绿；默认值逐值等同。

- [ ] **Step 6: 提交**

```bash
git add src/CadAgent.View tests/CadAgent.View.Tests/RenderOptionsTests.cs
git commit -m "feat(view): RenderOptions 阈值配置化（默认零变化）"
```

---

## Task 4: 分布校准（`--calibrate`，只建议）

**Files:**
- Create: `tools/CadAgent.PerfBaseline/Calibration.cs`
- Modify: `tools/CadAgent.PerfBaseline/Program.cs`
- Test: `tests/CadAgent.PerfBaseline.Tests/CalibrationTests.cs`

**Interfaces:**
```csharp
internal sealed record CalibrationStat(string Kind, int Count, double P50, double P90, double P99);
internal sealed record CalibrationReport(string Drawing, string Discipline,
    IReadOnlyList<CalibrationStat> AtFit, IReadOnlyList<CalibrationStat> AtZoom2, IReadOnlyList<CalibrationStat> AtZoom8,
    RenderOptions Suggested);
internal static class Calibration
{
    public static CalibrationReport Run(string drawingPath, string discipline, RenderOptions options);
    public static RenderOptions Suggest(IReadOnlyList<CalibrationStat> atFit, RenderOptions current);
    public static double Percentile(IReadOnlyList<double> sorted, double p);
}
```

- [ ] **Step 1: 失败测试**

```csharp
using CadAgent.PerfBaseline;
using CadAgent.View.Rendering;
using Xunit;

namespace CadAgent.PerfBaseline.Tests;

public class CalibrationTests
{
    [Theory]
    [InlineData(new double[] { 1, 2, 3, 4, 5 }, 0.5, 3)]
    [InlineData(new double[] { 1, 2, 3, 4, 5 }, 0.9, 4.6)]
    [InlineData(new double[] { 1 }, 0.99, 1)]
    public void Percentile_LinearInterpolation(double[] values, double p, double expected) =>
        Assert.Equal(expected, Calibration.Percentile(values, p), 6);

    [Fact]
    public void Suggest_StaysWithinBoundedRanges()
    {
        var stats = new[]
        {
            new CalibrationStat("Hatch", 10, 1, 2, double.PositiveInfinity),
            new CalibrationStat("HatchPoints", 10, 10, 20, double.PositiveInfinity),
            new CalibrationStat("MinExtentPx", 10, 0.1, 0.2, 3),
        };
        var suggested = Calibration.Suggest(stats, RenderOptions.Default);
        Assert.InRange(suggested.Quality.Refined.HatchMaxPoints, 100, 20000);
        Assert.InRange(suggested.Quality.Refined.HatchMinAreaPx2, 0.5, 64);
        Assert.InRange(suggested.Quality.Refined.TinyExtentPx, 0.25, 2);
    }

    [Fact]
    public void Suggest_DoesNotMutateCurrent()
    {
        var current = RenderOptions.Default with { Selection = new SelectionOptions { MaxPoints = 777 } };
        var suggested = Calibration.Suggest(Array.Empty<CalibrationStat>(), current);
        Assert.Equal(777, current.Selection.MaxPoints);
        Assert.Equal(777, suggested.Selection.MaxPoints);
    }
}
```

- [ ] **Step 2: 运行确认失败**

```bash
dotnet test tests/CadAgent.PerfBaseline.Tests --filter "FullyQualifiedName~CalibrationTests" -v q > outputs/perf-baseline/t4-red.log 2>&1
```

- [ ] **Step 3: 实现统计与建议**

`Calibration.cs`：

- 对每个 RenderItem 用 `CanvasProjection.FitView(bounds, 1600, 1000)`；`zoom` 用 `projection with { Scale = projection.Scale * zoom }`（保持原点，仅分布用途）。
- 统计：Hatch 投影面积、Hatch 点数、Polyline 点数、文本长度×字高、图元屏幕包围盒最长边。
- `Percentile` 先排序（忽略 NaN/Inf），线性插值。
- `Suggest`：
  - `HatchMaxPoints = clamp((int)p95(hatchPoints), 100, 20000)`
  - `HatchMinAreaPx2 = clamp(p10(hatchArea), 0.5, 64)`
  - `TinyExtentPx = clamp(p10(minExtent), 0.25, 2)`
  - `SimplifyStepPx = clamp(p10(segmentPx), 0.25, 2)`（无数据保持默认）
  - 其余字段保持 `current`；返回新记录，绝不修改入参。
- 每个建议值在报告中附 `rationale`（统计名/分位/夹取范围）。

- [ ] **Step 4: CLI 与输出**

`--calibrate --corpus <dir> --out <dir>`：逐图 `Calibration.Run`，输出：
- `suggested-render-options.json`（合并各图建议的中位数，仍只建议）
- `calibration-report.md`：每图 fit/2×/8× 的 p50/p90/p99 表 + 建议值 + 理由
- 失败/无语料 → 非零退出，不产出半成品。

- [ ] **Step 5: 单测绿 + 提交**

```bash
dotnet test tests/CadAgent.PerfBaseline.Tests -v q > outputs/perf-baseline/t4-green.log 2>&1
git add tools/CadAgent.PerfBaseline tests/CadAgent.PerfBaseline.Tests
git commit -m "feat(tools): 阈值分布校准（只建议）"
```

---

## Task 5: 对抗合成

**Files:**
- Create: `tools/CadAgent.PerfBaseline/Adversarial.cs`
- Modify: `tools/CadAgent.PerfBaseline/Program.cs`
- Test: `tests/CadAgent.View.Tests/AdversarialLodTests.cs`

**Interfaces:**
```csharp
internal sealed record AdversarialCase(string Name, IReadOnlyList<RenderItem> Items);
internal static class Adversarial
{
    public static IReadOnlyList<AdversarialCase> BuildInMemory();
    public static IReadOnlyList<AdversarialCase> BuildDxfBacked(string tempDir);
    public static AdversarialVerdict Verify(AdversarialCase c);
}
internal sealed record AdversarialVerdict(string Name, int Items, bool IndexMatchesLinear, bool NoException, string? Error);
```

- [ ] **Step 1: 失败测试（索引/LOD 正确性）**

```csharp
using CadAgent.View.Rendering;
using Xunit;

namespace CadAgent.View.Tests;

public class AdversarialLodTests
{
    [Fact]
    public void DenseCluster_IndexMatchesLinear_AndSelectionBudgetTriggers()
    {
        var items = Enumerable.Range(0, 2000)
            .Select(i => new RenderItem(RenderKind.Line, new[] { (0.0, 0.0), (10.0, 10.0) }, "0", 0xFFFFFF, null, 0, 0, ((ulong)i + 1).ToString()))
            .ToList();
        var index = new RenderItemIndex(items);
        var vm = new CanvasViewModel(items);
        var bounds = RenderModelBuilder.Bounds(items);
        vm.Fit(bounds, 800, 600);

        for (int x = 0; x < 10; x++)
        for (int y = 0; y < 10; y++)
            Assert.Equal(LinearFirst(items, x, y, 5 / vm.Scale), vm.HitTest(x, y, 5 / vm.Scale));

        Assert.True(RenderItemDrawer.IsOverBudget(CanvasProjection.From(vm), items[0], null),
            "单个覆盖全视口的图元应触发选中预算（>25% 视口）");
    }

    [Fact]
    public void NonFinitePoints_AreSkippedWithoutThrowing()
    {
        var pts = new[] { (double.NaN, 1.0), (1.0, double.PositiveInfinity), (2.0, 2.0), (3.0, 3.0) };
        var item = new RenderItem(RenderKind.Polyline, pts, "0", 0xFFFFFF, null, 0, 0, "1");
        var index = new RenderItemIndex(new[] { item });

        var ex = Record.Exception(() => index.Query((0, 0, 10, 10), null));
        Assert.Null(ex);
    }

    private static int? LinearFirst(IReadOnlyList<RenderItem> items, double x, double y, double tol)
    {
        for (int i = 0; i < items.Count; i++)
            if (RenderItemIndex.Hits(items[i], x, y, tol)) return i;
        return null;
    }
}
```

- [ ] **Step 2: 运行确认失败/通过基线**
```bash
dotnet test tests/CadAgent.View.Tests --filter "FullyQualifiedName~AdversarialLodTests" -v q > outputs/perf-baseline/t5-view.log 2>&1
```

- [ ] **Step 3: 实现对抗场景**

`Adversarial.BuildInMemory()`：

| 名称 | 构造 |
|---|---|
| `million-lines` | 1,000,000 个 Line，2 点，网格分布 |
| `text-storm` | 50,000 个 Text，长度 1–200 交替 |
| `giant-hatch` | 1 个 Hatch，100,000 点 |
| `many-layers` | 200,000 个 Line，轮转 1,000 层名 |
| `dense-cluster` | 10,000 个 Line 全部同一 bbox |
| `outliers` | 100,000 网格线 + 1 个点在 (1e9,1e9) |
| `non-finite` | 混入 NaN/Inf 点的 Polyline/Hatch |
| `zero-length` | 零长线/零半径圆弧 |
| `deep-blocks` | `BuildDxfBacked` 写 5 层嵌套块 + 10,000 实例后 Load |
| `dxf-only` | `BuildDxfBacked` 写纯 DXF 后 Load（与 DWG 同指标口径） |

`Verify`：构造索引与 `CanvasViewModel`，对 10×10 网格探针比对线性参考；捕获异常；返回 `IndexMatchesLinear`/`NoException`。

`deep-blocks`/`dxf-only` 的 DXF 构造（ACadSharp 现有 API；`using ACadSharp; using ACadSharp.Entities; using ACadSharp.Tables;`）：

```csharp
public static string WriteDeepBlocksDxf(string dir)
{
    string path = Path.Combine(dir, "deep-blocks.dxf");
    using var doc = new CadDocument();
    var leaf = new BlockRecord("LEAF");
    leaf.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 1, 0)));
    doc.BlockRecords.Add(leaf);
    BlockRecord current = leaf;
    for (int i = 1; i < 5; i++)
    {
        var parent = new BlockRecord($"LEVEL{i}");
        parent.Entities.Add(new Insert(current) { InsertPoint = XYZ.Zero });
        doc.BlockRecords.Add(parent);
        current = parent;
    }
    for (int i = 0; i < 10000; i++)
        doc.Entities.Add(new Insert(current) { InsertPoint = new XYZ(i % 100, i / 100, 0) });
    DxfWriter.Write(path, doc);
    return path;
}
```

- [ ] **Step 4: CLI `--adversarial [--only <name>]`**

逐场景输出一行：`name | items | build | index | frame | hit | indexMatchesLinear | status`；断言失败只标 FAIL，不中断。

- [ ] **Step 5: 运行对抗 + 提交**

```bash
dotnet run -c Release --project tools/CadAgent.PerfBaseline -- \
  --adversarial --out outputs/perf-baseline/generalization/adversarial.md \
  > outputs/perf-baseline/generalization/adversarial.log 2>&1

dotnet test tests/CadAgent.View.Tests --filter "FullyQualifiedName~AdversarialLodTests" -v q > outputs/perf-baseline/t5-view2.log 2>&1
git add tools/CadAgent.PerfBaseline tests/CadAgent.View.Tests/AdversarialLodTests.cs
git commit -m "feat(tools): 对抗合成场景与索引一致性"
```

---

## Task 6: 正确性不变量

**Files:**
- Create: `tests/CadAgent.View.Tests/CorpusTestLocator.cs`
- Create: `tests/CadAgent.View.Tests/IndexEquivalencePropertyTests.cs`
- Create: `tests/CadAgent.View.Tests/LodSemanticInvarianceTests.cs`
- Create: `tests/CadAgent.View.Tests/SnapshotCanvasParityTests.cs`
- Create: `tests/CadAgent.Data.Tests/DxfRoundTripCorpusTests.cs`
- Create: `tests/CadAgent.Data.Tests/HashProjectionMutationTests.cs`
- Create: `tests/CadAgent.Data.Tests/CensusCorpusTests.cs`
- Modify: `src/CadAgent.View/Rendering/RenderSnapshotProvider.cs`（暴露快照计数 seam）

**Interfaces:**
```csharp
internal static class CorpusTestLocator
{
    public static string? Resolve(); // CADAGENT_GENERALIZATION_CORPUS 或 outputs/perf-baseline/corpus；不存在→null
    public static IReadOnlyList<string> Drawings(); // 存在时按相对路径排序
}
```

- [ ] **Step 1: 语料定位 helper（Skip 语义）**

```csharp
internal static class CorpusTestLocator
{
    public static string? Resolve()
    {
        string? env = Environment.GetEnvironmentVariable("CADAGENT_GENERALIZATION_CORPUS");
        string path = env ?? Path.Combine(FindRepoRoot(), "outputs", "perf-baseline", "corpus");
        return Directory.Exists(path) ? path : null;
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CadAgent.sln"))) dir = dir.Parent;
        return dir?.FullName ?? AppContext.BaseDirectory;
    }

    public static IReadOnlyList<string> Drawings() =>
        Resolve() is { } root
            ? Directory.EnumerateFiles(root, "*.dwg", SearchOption.AllDirectories)
                .OrderBy(f => Path.GetRelativePath(root, f), StringComparer.Ordinal).ToList()
            : Array.Empty<string>();
}
```

- [ ] **Step 2: 索引↔线性性质测试（扩展现有 `LinearFirstHit`）**

```csharp
[Fact]
public void FirstHit_CorpusAndAdversarial_MatchesLinearReference()
{
    var drawings = CorpusTestLocator.Drawings();
    if (drawings.Count == 0) return; // CI 无语料：等价 Skip（不 Assert.Fail）

    foreach (string path in drawings.Take(3))
    {
        var session = DrawingSession.Load(CopyToTemp(path));
        var items = RenderModelBuilder.Build(session);
        foreach (int seed in new[] { 11, 22, 33 })
        {
            var rnd = new Random(seed);
            var index = new RenderItemIndex(items);
            var bounds = RenderModelBuilder.Bounds(items);
            int hits = 0;
            for (int p = 0; p < 200; p++)
            {
                double x = bounds.MinX + rnd.NextDouble() * (bounds.MaxX - bounds.MinX);
                double y = bounds.MinY + rnd.NextDouble() * (bounds.MaxY - bounds.MinY);
                foreach (double tol in new[] { 0.5, 5, 50 })
                {
                    int? expected = LinearFirstHit(items, x, y, tol, null);
                    Assert.Equal(expected, index.FirstHit(x, y, tol, null));
                    if (expected is not null) hits++;
                }
            }
            Assert.True(hits > 0, $"{path} seed={seed} 无命中，等价不可信");
        }
    }
}
```

本文件内定义（不要引用 `RenderItemIndexTests` 的 private helper）：

```csharp
private static int? LinearFirstHit(IReadOnlyList<RenderItem> items, double x, double y, double tol, HashSet<string>? hidden)
{
    for (int i = 0; i < items.Count; i++)
    {
        RenderItem it = items[i];
        if (hidden is not null && hidden.Contains(it.Layer)) continue;
        if (RenderItemIndex.Hits(it, x, y, tol)) return i;
    }
    return null;
}

private static string CopyToTemp(string source)
{
    string dir = Path.Combine(Path.GetTempPath(), "corpus-case-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    string copy = Path.Combine(dir, Path.GetFileName(source));
    File.Copy(source, copy);
    return copy;
}
```

- [ ] **Step 3: LOD 语义不变**

```csharp
[Fact]
public void Lod_Quality_DoesNotChangeHitOrSelection()
{
    var items = SyntheticMixedItems();
    var vm = new CanvasViewModel(items);
    var bounds = RenderModelBuilder.Bounds(items);
    vm.Fit(bounds, 800, 600);
    var canvas = new DrawingCanvas(vm);
    canvas.Measure(new Size(800, 600));
    canvas.Arrange(new Rect(0, 0, 800, 600));

    foreach (var quality in new[] { RenderQuality.Interactive, RenderQuality.Refined })
    {
        canvas.SetQualityForTests(quality);
        Assert.Equal(0, vm.HitTest(1, 1, 5 / vm.Scale));
        vm.Select(vm.HitTest(1, 1, 5 / vm.Scale));
        Assert.Equal(items[0].Handle, vm.SelectedHandle);
    }
}
```

`SyntheticMixedItems()`（本测试文件内）：

```csharp
private static IReadOnlyList<RenderItem> SyntheticMixedItems() => new[]
{
    new RenderItem(RenderKind.Line, new[] { (0.0, 0.0), (2.0, 2.0) }, "0", 0xFFFFFF, null, 0, 0, "1"),
    new RenderItem(RenderKind.Circle, new[] { (5.0, 5.0) }, "0", 0xFFFFFF, null, 0, 0, "2"),
    new RenderItem(RenderKind.Text, new[] { (1.0, 1.0) }, "0", 0xFFFFFF, "A", 1.0, 0, "3"),
};
```

- [ ] **Step 4: 快照↔画布一致性（语料 gated）**

`RenderSnapshotProvider` 新增：

```csharp
internal int LastSnapshotItemCount { get; private set; }
internal bool LastSnapshotDowngraded { get; private set; }
```

`DrawingCanvas` 新增只读 seam（委托内部 drawer 计数）：

```csharp
internal int LastDrawnItemCount => _drawer.LastDrawnItemCount;
```

`SnapshotControl.Render` 末尾写入 drawer 计数。布局 provider 与生产画布同源使用 `ComposeLayout`（纸面图元→视口内模型→锁定视口框）。测试对每张语料图至少覆盖模型全幅和模型半幅 `CropToFrameIntersect` 瓦片；纸面布局若真实语料可渲染则纳入，本批缺失时由合成 `LayoutDxf` 夹具补足，不把真实语料缺失伪装成已覆盖。同 bounds/1600×1000 下，`provider.RenderPng` 与 `DrawingCanvas`（ForceRefined、DisableCache）渲染帧：
- `LastSnapshotItemCount == canvas.LastDrawnItemCount`（允许 ±1，仅容边界舍入）
- decision/bbox/文本 skip/降级集合两侧一致，且比较集与真实降级不得 vacuous。
- 像素抽样（每 16×16 取 1 点）差异率 < 2%。

- [ ] **Step 5: DXF 往返「实体数 + 独立语义签名 + 投影哈希」（语料 gated）**

```csharp
[Fact]
public void SaveWorking_Reload_PreservesEntityCountSemanticSignatureAndProjectedHash()
{
    foreach (string path in CorpusTestLocator.Drawings())
    {
        string copy = CopyToTemp(path);
        var session = DrawingSession.Load(copy);
        int before = session.Doc.Entities.Count;
        string hashBefore = session.ComputeHash();
        string signatureBefore = SemanticSignature(session);
        session.SaveWorking();
        session.Reload();
        int after = session.Doc.Entities.Count;
        string hashAfter = session.ComputeHash();
        string signatureAfter = SemanticSignature(session);
        Assert.True(before == after, $"{path}: entities {before} -> {after}");
        Assert.True(signatureBefore == signatureAfter, $"{path}: independent semantic signature changed after roundtrip");
        Assert.True(hashBefore == hashAfter, $"{path}: projected hash changed after roundtrip");
    }
}
```

独立签名不调用 `ComputeHash/ProjectEntity`；所有 double 以 `G12`（12 位有效数字，约 1e-12 相对精度）和 `|value|<1e-12` 近零归零吸收 1-ULP 文本漂移，角度另按 `2π` 取模作为 DXF 跨周期写出的预防性容差（本批实测仍是 1-ULP），并以约 2e-9 相对几何变化钉测判别力。Hatch 边界样条覆盖 XY/结点与有理权重；非有理样条的 Z/派生权重不参与几何。未单列实体类型只纳入公共字段。实体计数和投影哈希仍严格相等。

若某图失败：保留失败并输出首个差异句柄；按 spec §10 决定修复或披露，不得 `Skip` 掩盖。

- [ ] **Step 6: 哈希投影变异**

```csharp
[Fact]
public void Hash_Changes_ForEveryProjectedField()
{
    using var doc = new CadDocument();
    var line = new Line(new XYZ(0, 0, 0), new XYZ(1, 1, 0)) { Layer = "0" };
    doc.Entities.Add(line);
    var session = new DrawingSession("mem", doc);
    string baseline = session.ComputeHash();

    line.StartPoint = new XYZ(2, 2, 0);
    session.InvalidateHash();
    Assert.NotEqual(baseline, session.ComputeHash());

    line.StartPoint = new XYZ(0, 0, 0);
    session.InvalidateHash();
    Assert.Equal(baseline, session.ComputeHash());
}
```

对 Text/Insert 属性/Hatch/Unknown 每类至少一个字段重复同一模式（Theory 或独立 Fact）。

- [ ] **Step 7: census 语料状态**

对 12 图：`Load` 成功；`Unparsed.TotalCount` 记录；二开（移走源）成功；只读项目目录仍能加载；sidecar 尽力写不抛。只读目录用占位文件模拟（无需 ACL）：

```csharp
[Fact]
public void Load_WhenCadagentPathIsAFile_StillOpens()
{
    var drawings = CorpusTestLocator.Drawings();
    if (drawings.Count == 0) return; // 无语料静默跳过（CI 无新增 skip 计数）

    string project = Path.Combine(Path.GetTempPath(), "ro-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(project);
    File.WriteAllText(Path.Combine(project, ".cadagent"), "not a directory");
    string copy = CopyToTemp(drawings[0]);

    bool saved = UnparsedCensusStore.Save(project, copy, UnparsedCensus.Empty);

    Assert.False(saved); // 尽力写：目录不可用不抛、不阻断打开
}
```

- [ ] **Step 8: 全量 View/Data 测试 + 提交**

```bash
dotnet test tests/CadAgent.View.Tests -v q > outputs/perf-baseline/t6-view.log 2>&1
dotnet test tests/CadAgent.Data.Tests -v q > outputs/perf-baseline/t6-data.log 2>&1
git add tests/CadAgent.View.Tests tests/CadAgent.Data.Tests src/CadAgent.View/Rendering/RenderSnapshotProvider.cs
git commit -m "test: 泛化正确性不变量（索引/LOD/快照/往返/哈希/census）"
```

---

## Task 7: 回归工具、M4 验收与文档闭环

**Files:**
- Modify: `tools/CadAgent.PerfBaseline/Program.cs`
- Create: `tools/CadAgent.PerfBaseline/baselines/headless-win11.json`
- Modify: `docs/superpowers/specs/2026-11-27-item3-generalization-design.md`（追加 §13 结果）
- Modify: `docs/superpowers/plans/2026-11-27-item3-generalization.md`（执行记录）

- [ ] **Step 1: 生成入库基线**

```bash
dotnet run -c Release --project tools/CadAgent.PerfBaseline -- \
  --corpus outputs/perf-baseline/corpus \
  --write-baseline tools/CadAgent.PerfBaseline/baselines/headless-win11.json \
  --out outputs/perf-baseline/generalization/baseline-run.md \
  > outputs/perf-baseline/generalization/baseline-run.log 2>&1
```

确认 JSON 无绝对路径、无图、含 12 键与 SHA-256。

- [ ] **Step 2: 跑对比（非门禁）**

```bash
dotnet run -c Release --project tools/CadAgent.PerfBaseline -- \
  --corpus outputs/perf-baseline/corpus \
  --baseline tools/CadAgent.PerfBaseline/baselines/headless-win11.json \
  --compare --tolerance 20 \
  --out outputs/perf-baseline/generalization/regression.md \
  > outputs/perf-baseline/generalization/regression.log 2>&1
echo "exit=$?"   # 必须为 0（性能判定不影响退出码）
```

- [ ] **Step 3: 跑校准与对抗并落报告**

```bash
dotnet run -c Release --project tools/CadAgent.PerfBaseline -- \
  --calibrate --corpus outputs/perf-baseline/corpus \
  --out outputs/perf-baseline/generalization/ \
  > outputs/perf-baseline/generalization/calibration.log 2>&1

dotnet run -c Release --project tools/CadAgent.PerfBaseline -- \
  --adversarial --out outputs/perf-baseline/generalization/adversarial.md \
  > outputs/perf-baseline/generalization/adversarial.log 2>&1
```

- [ ] **Step 4: spec §13 结果注记**

在 spec 末尾追加 `## 13. 泛化验证结果`，内容必须来自 `summary.json`/`regression.md`/`calibration-report.md`/`adversarial.md`：

- 12 图逐图：frame/hit/refined/snapshot 的中位数与 PASS/MISS；重建中位数（仅记录）。
- 回归对比：REGRESS/IMPROVE/TARGET_MISS 计数；是否有 >20% 退化及归因。
- 校准：建议值与默认值差异；是否采纳（未采纳须说明理由）。
- 对抗：每场景索引一致/异常/帧与命中数字。
- 不变量：DXF 往返是否全等；若不等，列出图纸与差异类型。
- 结论措辞：仅声明“同项目多专业 12 图验证”，不外推“任意大图”。

- [ ] **Step 5: 计划执行记录**

在 `docs/superpowers/plans/2026-11-27-item3-generalization.md` 末尾追加执行记录：任务提交、测试计数、门禁日志路径、残留风险。

- [ ] **Step 6: 全量门禁**

```bash
dotnet build CadAgent.sln > outputs/perf-baseline/generalization/build.log 2>&1
dotnet test CadAgent.sln > outputs/perf-baseline/generalization/gate.log 2>&1
```

预期：0 failed；既有 2 个设计跳过；新增语料测试在语料缺失时静默跳过（不增加 skip 计数）。

- [ ] **Step 7: 提交**

```bash
git add tools/CadAgent.PerfBaseline docs/superpowers/specs/2026-11-27-item3-generalization-design.md docs/superpowers/plans/2026-11-27-item3-generalization.md
git commit -m "docs(spec): 项3 泛化验证结果与回归基线"
```

---

## Self-Review 记录

- Spec 覆盖：语料/manifest（T1）、绝对目标+中位（T1/T7）、RenderOptions（T3）、JSON 优先级与 fail-open（T3）、校准（T4）、对抗（T5）、六类不变量（T6）、回归工具（T2/T7）、里程碑（T1–T7）。
- 类型一致性：`RenderOptions`/`QualityOptions`/`SelectionOptions`/`CacheOptions`/`InteractionOptions`/`TextOptions` 在 T3 定义，T4/T5/T6 消费同名；`BaselineFile`/`BaselineEntry` 在 T1 定义，T2/T7 复用。
- 无占位：T3 校验明确字段范围与回退；T7 的结果注记要求“来自生成文件”，不写“待填”。

---

## 执行记录

### M1（Task 1）：十二图语料基线 — 2026-11-27

- 提交：`0a1d74b` feat(tools): 语料清单与 --corpus 基线；`33d5a66` fix(tools): 基线 JSON 采用 camelCase
  契约（`BaselineJson.Options` + `--reserialize` 迁移路径）；本 docs 提交记录 M1 结果。
- 测试：`tests/CadAgent.PerfBaseline.Tests` 5 通过 / 0 失败 / 0 跳过（`outputs/perf-baseline/t1-final.log`）。
- 语料：`outputs/perf-baseline/corpus/` 12 图（design 4 / structure 6 / plumbing 2），逐图 SHA-256 对照原件
  12/12 OK（`corpus-sha-verify.txt`，fail=0）；manifest 12 条目。
- summary.json 已由 `--reserialize` 原地转为 camelCase 契约（数值逐字节保留，未重跑基准）。
- 首轮基线在 7/12 处随子代理回合中断，证据保留 `generalization/run-partial-7.log`；完整 12 图由主控后台
  重跑（`generalization/run.log` ok=12 failed=0，`.NET 8.0.34` · Win10.0.26320 · 8cpu · headless Skia 1600×1000）。
- 硬目标口径：交互帧 <50ms、命中 <2ms/次、Refined <150ms、快照 <150ms、模拟重建 <50ms；语义项
  （hash/srcUntouched/noReread/rebuildVerified）12/12 全 PASS。snapshot 列为冷首渲（括号内 warm=min2）。
  注：下表 snapshot 列为 `冷(暖)` 双口径展示；回归工具判定口径取**暖值**（spec §2.2「快照 RenderPng（暖）」，
  Task 2 修复轮已将 summary.json 的 snapshotMs 投影改为暖值，冷值另存 snapshotColdMs 仅记录）。

| 相对路径 | items | frame med | per-hit | refined | snapshot 冷(暖) | rebuild med | 判定 |
|---|---|---|---|---|---|---|---|
| design/16#3.7.dwg | 46,937 | 2.19ms | 0.003ms | 92.9ms | 603ms (192) | 68.7ms | frame/hit/refined PASS；rebuild/snapshot TARGET |
| design/17#3.7.dwg | 48,166 | 2.22ms | 0.003ms | 80.0ms | 188ms (181) | 69.1ms | frame/hit/refined PASS；rebuild/snapshot TARGET |
| design/B户型 3.7.dwg | 958,135 | 3.93ms | 0.011ms | 1517.2ms | 2085ms (2003) | 1254.4ms | frame/hit PASS；refined/snapshot/rebuild TARGET |
| design/图纸目录.dwg | 57,252 | 3.16ms | 0.001ms | 116.8ms | 412ms (330) | 89.3ms | frame/hit/refined PASS；rebuild/snapshot TARGET |
| plumbing/水初-B户型（有签名）.dwg | 143,785 | 2.29ms | 0.002ms | 216.4ms | 302ms (289) | 197.9ms | frame/hit PASS；refined/rebuild/snapshot TARGET |
| plumbing/水初-地下室（退1700版）(给排水)（有签名）.dwg | 48,170 | 4.96ms | 0.002ms | 87.6ms | 157ms (153) | 84.5ms | frame/hit/refined PASS；rebuild/snapshot TARGET |
| structure/14#_t3.dwg | 10,361 | 2.24ms | 0.001ms | 23.0ms | 88ms (82) | 22.6ms | 全 PASS（verified-empty 信任路径首次实证） |
| structure/15#_t3.dwg | 10,502 | 2.47ms | 0.001ms | 25.9ms | 80ms (77) | 20.1ms | 全 PASS |
| structure/16#_t3.dwg | 12,130 | 2.13ms | 0.000ms | 25.4ms | 76ms (74) | 21.2ms | 全 PASS |
| structure/17#_t3.dwg | 12,464 | 2.42ms | 0.001ms | 25.0ms | 82ms (79) | 22.8ms | 全 PASS |
| structure/18#_t3.dwg | 9,889 | 1.86ms | 0.001ms | 20.1ms | 77ms (75) | 18.2ms | 全 PASS |
| structure/19#_t3.dwg | 14,844 | 2.36ms | 0.001ms | 31.5ms | 85ms (83) | 23.6ms | 全 PASS |

- 结论：泛化缺口集中在冷全量绘制路径 —— `design/B户型 3.7.dwg`（958k items，refined 1517ms / snapshot
  2085ms / rebuild 1254ms 最坏情形）与 `plumbing/水初-B户型`（144k items，refined 216ms）；blit 帧与命中
  12/12 达标；structure 六图（含 verified-empty 真实图首个证据）全 PASS。后续 Task 3/4 以两 TARGET 图为校准靶。


### M3（Task 4）：阈值分布校准（只建议不自动应用）— 2026-11-28

- 提交：`feat(tools): 阈值分布校准（只建议）` —— `tools/CadAgent.PerfBaseline/Calibration.cs`（新增：
  `CalibrationStat/CalibrationReport/Calibration.Run/Suggest/Percentile/Rationale/DisciplineFromPath`）、
  `Program.cs`（`--calibrate --corpus <dir> [--out <dir>]`，与 --synth/--drawing/对比/summary/render-config
  全部互斥，不产基线指标行；先写暂存目录再移入，语料缺失/为空/任一图失败 → 非零退出零产出）、
  `tests/CadAgent.PerfBaseline.Tests/CalibrationTests.cs`（16 例：插值/夹取/非变异/空统计/rationale/
  专业归组/CLI 参数面/失败零产出/小合成 DXF 端到端，不读真实语料）。
- 测试：PerfBaseline.Tests 64 通过 / 0 失败（`outputs/perf-baseline/t4-tests.log`；RED 见 t4-red.log）；
  `dotnet build CadAgent.sln` 0 error（t4-build-sln.log）。
- 真实校准（12 图语料，fit/2×/8× · 1600×1000，逐图 1.1–15.2s，`generalization/calibration.log`）：
  产物 `generalization/suggested-render-options.json`（applied=false，suggested 节可直接 --render-config 注入）
  与 `generalization/calibration-report.md`（每图三档 p50/p90/p99 表 + 每建议值 rationale）。

| 字段 | 默认 | 建议（逐图建议的跨图上中位） | 依据（atFit 分布） |
|---|---|---|---|
| quality.refined.hatchMaxPoints | 2000 | ~~5842~~ → **5301**（跨图上中位） | ~~p95 由 p50/p90/p99 锚点插值~~ → 单图内逐图 p95(HatchPoints) 实测插值范围 624–6784（某图 5300.8）；12 个逐图 p95 再排序取上中位 5301（第 7 序值，真中位 3570.5） |
| quality.refined.hatchMinAreaPx2 | 4 | ~~0.5~~（外推伪值）→ **0.5**（实测夹取） | ~~p10 外推恒 ≤0~~ → 实测 p10(Hatch 面积 px²) 逐图 0.001–0.196，全部低于区间下限 0.5 → 夹取 |
| quality.refined.tinyExtentPx | 0.5 | ~~0.25~~（外推伪值）→ **0.25**（实测夹取） | 实测 p10(MinExtentPx) 逐图 0.006–0.047 < 0.25 → 夹取 |
| quality.refined.simplifyStepPx | 0.5 | ~~0.25~~（外推伪值）→ **0.25**（实测夹取） | 实测 p10(SegmentPx) 逐图 0.006–0.043 < 0.25 → 夹取 |
| 其余全部字段（index/selection/cache/interaction/text、interactive 档、refined 文本阈值） | 默认 | 默认 | 校准不触碰 |

- **决策：默认值维持（suggested 不应用）**。理由：① 三个 p10 类建议全部被夹取区间下限钉死
  （raw≤0），信息量≈0，仅说明语料分布左尾远比默认阈值更细；② 方向上一致偏「保留更多图元」
  （面积/微元/抽稀阈值下调 + hatch 上限上调 2.9×），将直接加重 M1 定位的冷全量绘制瓶颈
  （B户型 refined 1517ms / snapshot 2085ms 的 TARGET 图正是靠这些降级保护）；③ 无正确性证据表明
  现默认过度降级（不变量测试全绿），「明显更优」不成立。故按 spec §4 硬规则维持默认，
  建议值仅存档供人工评审（如需按专业试验可用 --render-config 注入 suggested 节）。

#### M3 修订（Task 4 复审 Fix round 1，2026-11-28）

- 提交：`fix(tools): 校准改真实样本分位并补视口/缓存级统计`。评审四项全部修复：
  ① p10 不再由锚点外推伪造——`CalibrationStat` 扩为 P10/P50/P90/P95/P99，全部从原始样本排序数组
  实测插值；锚点回退仅用于无样本统计并在 rationale 标注 interpolated；rationale/合并理由措辞改
  "measured pXX(...) from N samples"；去掉 `StatsAt(1)` 双重全量计算与 `hatch@fit p50=` 打印 P99
  的标签 bug。② spec §4 补齐视口级/缓存级统计（下表）。③ 产物落盘改原子：
  `PublishArtifacts` 先全量写暂存、备份既有文件后成对移入，任一失败逐字节回滚
  （判别测试：中途失败后旧两产物字节不变）。④ 删除重言式 `Suggest_StaysWithinBoundedRanges`，
  替换为「实测 p10 越界→夹取」+「实测 p10 带内→原样直通（对旧外推代码必红）」两例。
- 测试：PerfBaseline.Tests **70 通过 / 0 失败**（`outputs/perf-baseline/t4-fix1.log`）；
  `dotnet build CadAgent.sln` 0 error。真实语料重跑（12 图，rc=0，逐图 3.2–41.8s，
  `generalization/calibration.log`）产物已重生成。
- 实测分位（atFit，全部来自样本插值；合并=逐图中位）：

| 统计 | 逐图实测 p10（或 p95）范围 | 默认在分布中的位置 | 合并建议 |
|---|---|---|---|
| p10(Hatch 面积 px²) | 0.001–0.196 | 默认 4：9/12 图 ≥p95（其中 5 图 ≥p99），2 图落在 p50–p90 | 0.5（12/12 夹下限） |
| p10(MinExtentPx) | 0.006–0.047 | 默认 0.5：9/12 图在 p50–p90 段 | 0.25（12/12 夹下限） |
| p10(SegmentPx) | 0.006–0.043 | 默认 0.5：9/12 图在 p50–p90 段，3 图 ≥p90 | 0.25（12/12 夹下限） |
| p95(HatchPoints) | 单图内插值 624–6784（含 5300.8） | 默认 2000：12/12 图在 p90–p99 段 | 5301（12 个逐图 p95 的跨图上中位，非单图 p95/非混合样本 p95） |

- 视口级统计（spec §4，16×16 网格探针近似选中候选）：fit 可见图元 9,889–958,135/图
  （B户型 958k 最重）、视口内 Hatch 点 ≤5.50M、文本 ≤6,059 项；点击选中候选极稀疏
  （p50=0、p90≤6、p99≤98 项/探针）→ selection.maxPoints=2000 预算余量巨大，无需调整。
- 缓存级平移复用（cache.marginPx=128，10 帧/步长）：32px=80%、64px=70%、128px=50% 命中率，
  12 图完全一致（边距语义的决定性结果：每 5/3/2 帧一次越界重建）→「越界重建频率」模拟估计
  = 20%/30%/50% 帧，与 M1 blit 帧全 PASS 相互印证；无按图差异，不构成阈值调整依据。
- **维持默认的决定在实测口径下重申**：实测 p10 三项仍全部落在各自区间下限之外（0.001–0.196 <
  0.5；0.006–0.047 < 0.25；0.006–0.043 < 0.25），**没有任何一项实测 p10 落入带内**，
  「夹下限、信息量≈0」的旧结论不再依赖伪造外推而由真实样本确认；单图 p95(HatchPoints) 可为 5300.8，
  合并建议 5301 则是 12 个逐图 p95 的跨图上中位，两者不得混称。该建议仍是「放宽降级」方向单一侧证据，不足以推翻 ②③ 两条既有理由。结论不变：
  defaults RETAINED，suggested 仅存档（`applied=false`）。

### M-adversarial（Task 5）：对抗合成场景与索引一致性 — 2026-11-28

- 提交：`feat(tools): 对抗合成场景与索引一致性` —— `tools/CadAgent.PerfBaseline/Adversarial.cs`（新增：
  `AdversarialCase/AdversarialVerdict/BuildInMemory/BuildDxfCase/Verify/ComposeMd`，10 场景按 spec §5 表构造，
  deep-blocks/dxf-only 经 %TEMP% DXF→`DrawingSession.Load`→`RenderModelBuilder.Build` 后与 in-memory 同口径）、
  `Program.cs`（`--adversarial [--only <name>] [--out <file.md>]`，与其它全部模式互斥；断言 FAIL 非门禁恒 0 退出，
  非零仅参数/IO 错误；控制台 ASCII）、`tests/CadAgent.PerfBaseline.Tests/AdversarialArgsTests.cs`（+6 例参数面）、
  `tests/CadAgent.View.Tests/AdversarialLodTests.cs`（新增 4 例，小体量替身，不断耗时）。
- 口径（决策 1/2/4/5）：in-memory 度量走 `CanvasViewModel`+`DrawingCanvas` headless 窗口（BenchFrames 同法），
  不经快照/hash/load 指标；帧与 2,000 次命中各 **1 样本**（adversarial: 1 sample），≥10s 记 `>10s` 继续；
  indexMatchesLinear = 16×16 探针网格 × 容差 0/2/5px 对独立线性 `Hits` 扫描全等（正确性断言，
  索引路径顺序执行、线性扫描并行）；每步独立 try/catch，异常入 verdict 不外抛。
- 测试：View.Tests 过滤 **4/4 通过**（`outputs/perf-baseline/t5-view.log`）、全量 **671/671 通过**
  （t5-view-full.log）；PerfBaseline.Tests **76/76 通过**（t5-tool.log，70→+6）。
- 真实运行（`--adversarial --out outputs/perf-baseline/generalization/adversarial.md`，rc=0，
  总耗时 ~13s，`generalization/adversarial.log`）：

  > **本表为 Bounds 修复（`ff33ff9`）前的首轮快照，已被同分支重跑取代。**现行产物
  > `outputs/perf-baseline/generalization/adversarial.md`（生成 2026-11-28 01:48:03，10/10 PASS）才是
  > spec §13.4 的引用口径，逐值见下文「M-invariants 结果（Task 6）」节的完整重跑表。保留本表只为记录 Task 5 当时的观测。

| case | items | index build | refined frame | pan frame | hit/次(2000) | indexMatchesLinear | noException | status |
|---|---|---|---|---|---|---|---|---|
| million-lines | 1,000,000 | 267.5ms | 1355.1ms | 1.8ms | 0.019ms (2000) | PASS | PASS | PASS |
| text-storm | 50,000 | 15.9ms | 71.2ms | 2.1ms | 0.057ms (2000) | PASS | PASS | PASS |
| giant-hatch | 1 | 0.7ms | 22ms | 2.1ms | 0.000ms (0) | PASS | PASS | PASS |
| many-layers | 200,000 | 31.1ms | 252.8ms | 2.8ms | 0.003ms (2000) | PASS | PASS | PASS |
| dense-cluster | 10,000 | 0.5ms | 72.9ms | 2.3ms | 0.247ms (37) | PASS | PASS | PASS |
| outliers | 100,001 | 4.8ms | 122.7ms | 1.8ms | 0.002ms (0) | PASS | PASS | PASS |
| non-finite | 2,051 | 0.3ms | 3ms | 3.5ms | 0.000ms (0) | PASS | PASS | PASS |
| zero-length | 10,100 | 0.8ms | 17.9ms | 2ms | 0.000ms (1761) | PASS | PASS | PASS |
| deep-blocks | 0 | 0ms | -（无内容） | - | - | PASS | PASS | PASS（vacuous） |
| dxf-only | 50,000 | 24.9ms | 57.3ms | 1.8ms | 0.003ms (1984) | PASS | PASS | PASS |

- **10/10 正确性 PASS**：无异常逃逸、索引↔线性逐点全等（含 ±Inf/NaN、零长退化、1e9 离群、
  10,000 项重叠簇）。LOD 证据面：text-storm refined textSkipped=25,000（1.5px 档全跳）、giant-hatch
  hatchDowngraded=1 且 item0 触发选中预算、million/many-layers pan 全 blit。
- **超 §8 目标的记录（非门禁，只标注）**：首轮 million-lines refined 冷帧 1355ms（目标 <150ms，超 9×）与
  many-layers 252.8ms（超 69%）——百万级 Refined 全量绘制本就是 M1 定位的瓶颈形状，对抗口径
  1 样本、无预热（首帧含 JIT/Skia 一次性成本）。**现行重跑值**（`adversarial.md`，Bounds 修复后）：
  million-lines refined 冷帧 **1424.5ms**（index build 316.3ms）、many-layers **262.1ms**、
  pan blit **1.5–2.2ms**（million-lines 2ms、dense-cluster 1.8ms）、命中最差
  **0.246ms/次**（dense-cluster，10,000 同 bbox 候选全扫 37 命中仍 <2ms）——结论不变：交互/命中全达标、
  仅冷全量 refined 越目标。
- **诚实缺口两条（→ Task 6 输入）**：
  ① `RenderModelBuilder.Bounds` 只跳 NaN、不滤 ±Infinity——非有限场景下返回 ±Inf 矩形，
  生产 fit 会退化（本工具以独立有限凸包回退后才完成该场景验证；View 行为未改，留 Task 6 钉不变量）。
  ② deep-blocks 5 层嵌套 × 10,000 实例经 `MaxInsertDepth=2` 守卫后 expandedItems=0（skipped=10000，
  防指数展开属设计行为），故该场景对帧/命中指标 **vacuous**——它证明的是「展开有界、不崩、
  不误报」，不是深展开性能；如需真实深展开性能口径，需调低嵌套层数或提高守卫深度（未做，超本任务范围）。

### M-invariants 结果（Task 6）：正确性不变量 — 2026-11-28

> **历史记录（仅保留 Task 6 审计读数）**：以下「往返 0/12」「两红」不是当前验收；Task 8/9 已闭合 A/B 缺陷，PR#37 fix wave 2 起验收改为「实体数 + 独立语义签名 + 投影哈希」。最终结果以文末「PR37 fix wave 2 最终门禁」为准。

- 提交：`fix(view): 幅面包围盒忽略非有限坐标（Task5 移交）`、`test: 泛化正确性不变量（索引/LOD/快照/往返/哈希/census）`、
  `fix(tools): 深度守卫实义场景与 --only 懒建`。
- 新增不变量（spec §6.1–§6.6，语料缺失时 `return` 静默返回——因 xUnit 2.5.3 无运行时 `Assert.Skip`，
  CI 里计为 **Passed 而非 Skipped**（spec §8「CI 可见性」），语料在场时真实跑满 12 图；只断正确性、无计时断言）：
  `tests/CadAgent.View.Tests/`：`CorpusTestLocator.cs`、`IndexEquivalencePropertyTests.cs`（§6.1：语料 12 图×
  2,000 图元等距抽样×3 种子×200 探针×容差 {0.5,5,50}，含隐藏层对拍面与「均匀+图元锚定」混合取点防零命中误伤；
  对抗替身面；outliers 1e9 定向溢出表探针 4/4）、`LodSemanticInvarianceTests.cs`（§6.2：两档命中索引与
  SelectedSource 全等，语面前 3 图各烘 Interactive/Refined 帧后 100 探针×3 容差对拍）、
  `SnapshotCanvasParityTests.cs`（§6.3：同 rect/1600×1000/Refined 下 provider 帧计数 vs 画布帧计数 ±1、
  16×16 像素抽样差异率 <2%，`RenderSnapshotProvider` 补 LastSnapshotItemCount/Downgraded seam）；
  `tests/CadAgent.Data.Tests/`：`DxfRoundTripCorpusTests.cs`（§6.4）、`HashProjectionMutationTests.cs`
  （§6.5：L/E/P/B/A/ADEF/Insert/Hatch/Unknown/Proxy 11 例单字段变异+还原）、`CensusCorpusTests.cs`（§6.6）。
- Task5 四项移交闭环：① `RenderModelBuilder.Bounds` 非有限守卫改为「任一分量 NaN/±Inf 整体跳过」
  （生产修复，`Expand` 单点；全非有限回落单位幅面约定），`RenderModelTests` 钉 ±Inf/全非有限两例；
  ② deep-blocks 非实义 → View 侧补实义不变量 `Build_TwoLevelNestingWithLeafGeometry_ExpandsToExactGeometryCount`
  （items=16/skipped=1 精确计数）与 `Build_FiveLevelChain_DepthGuardZeroItemsAllSkipped`（items=0/skipped=10000
  钉死 MaxInsertDepth=2 阈值），工具报告以「场景语义」标签如实披露 deep-blocks 对帧/命中口径 vacuous by design；
  ③ outliers 定向探针（工具+View 双侧，见 §6.1）；④ `--only` 惰性场景构造（`InMemoryFactories` 工厂表，
  单场景运行不再白建 million-lines；证据 `outputs/perf-baseline/t6-only-outliers.log`：scope=outliers 1.4s）。
  另补对抗内存列（spec §5 输出行，PeakWorkingSet64 窗口增量）与非有限场景缓存键复核（pan blitOnly 已恢复 True）。
- 测试计数（语料在场，本机全量）：Core **292/292**（7s，t6-core.log）、View **681/681**（3m57s，t6-view-final.log，
  671→+10 例）、PerfBaseline **77/77**（894ms，t6-tool.log，76→+1）、Data **699/701**（4m1s，t6-data-final.log，
  687→+14 例）——唯一 2 例失败均为语料级往返不变量（下列开放发现），未弱化、未跳过。
- 全 sln 门禁（`t6-sln.log`，rc=1）：Cli 371/372（skip1）、Zwcad 16/16、Report 31/31、TArchBridge 76/76、
  Llm 33/33 全绿；Data 699/701（上述 2 例语料不变量，**套件红按纪律保留**）；Acad.Tests **167/181**——
  8 例失败全为 `Acad*LiveTests` 真机用例（「无可用厂商运行时」/COM 断言，环境性、非本任务 diff 引入，
  留真机环境跟进）。
- `--adversarial` 重跑（Bounds 修复后，rc=0，10/10 PASS，~14s，`outputs/perf-baseline/generalization/adversarial.md`
  生成于 2026-11-28 01:48:03 —— **现行口径**，spec §13.4 即引用下表）：
  non-finite 场景不再走独立有限凸包回退（生产修复后直出有限幅面，pan blitOnly=True）；outliers 注记
  `outlier probe: 4/4 hits #100000`；表新增 memory 列（million-lines 422MB、many-layers 90.6MB 为峰值头两名）。

| case | items | index build | refined frame | pan frame | hit/次(2000) | memory | indexMatchesLinear | noException | status |
|---|---|---|---|---|---|---|---|---|---|
| million-lines | 1,000,000 | 316.3ms | 1424.5ms | 2ms | 0.019ms (2000) | 422MB | PASS | PASS | PASS |
| text-storm | 50,000 | 23ms | 64.2ms | 1.7ms | 0.052ms (2000) | 40.1MB | PASS | PASS | PASS |
| giant-hatch | 1 | 1.4ms | 21.9ms | 1.7ms | 0.000ms (0) | 5.8MB | PASS | PASS | PASS |
| many-layers | 200,000 | 49.3ms | 262.1ms | 2.2ms | 0.003ms (2000) | 90.6MB | PASS | PASS | PASS |
| dense-cluster | 10,000 | 2ms | 73.3ms | 1.8ms | 0.246ms (37) | 5.8MB | PASS | PASS | PASS |
| outliers | 100,001 | 10.9ms | 132.3ms | 1.8ms | 0.001ms (0) | 36.1MB | PASS | PASS | PASS |
| non-finite | 2,051 | 0.3ms | 8.6ms | 1.5ms | 0.001ms (1457) | 0MB | PASS | PASS | PASS |
| zero-length | 10,100 | 0.8ms | 16.3ms | 1.8ms | 0.000ms (1761) | 4.2MB | PASS | PASS | PASS |
| deep-blocks | 0 | 0ms | - | - | - (0) | 0MB | PASS | PASS | PASS |
| dxf-only | 50,000 | 29.2ms | 51.2ms | 1.9ms | 0.003ms (1984) | 0MB | PASS | PASS | PASS |

  deep-blocks 行如实标注为 vacuous：产物注记 `topEntities=10000 expandedItems=0 skipped=10000` +
  `empty item set (expansion guard?) - probes/frames vacuous`——该场景**不承载**深度守卫的证明责任，
  守卫由 `RenderModelTests.Build_TwoLevelNestingWithLeafGeometry_ExpandsToExactGeometryCount` /
  `Build_FiveLevelChain_DepthGuardZeroItemsAllSkipped` 钉全（见下条移交②）。
- **§6.4 DXF 往返「实体数 + 独立语义签名 + 投影哈希」（12 行，全部执行，0/12 通过 → 开放发现）**（逐图全文见
  `outputs/perf-baseline/generalization/roundtrip-corpus.md`）：

| 图纸 | 实体数 before→after | 计数 | 哈希 | 首差异（截断） |
|---|---|---|---|---|
| design/16#3.7.dwg | 1263→1259 | FAIL | FAIL | #234 E\|30417 Insert 铝格栅01 rotation 2.4157633467291957→…196（且丢 4 实体） |
| design/17#3.7.dwg | 1560→1560 | OK | FAIL | #172 E\|12386 Insert asda333 rotation 5.55735600025493→…931（1 ULP） |
| design/B户型 3.7.dwg | 11298→11298 | OK | FAIL | #4324 E\|35561 Insert JB-AC(i)-Li rotation 0.6108652381980145→…146（1 ULP） |
| design/图纸目录.dwg | 3975→3975 | OK | FAIL | #1139 E\|888669 Arc █HVAC█签名 startAngle 5.647159789857652→…653（1 ULP） |
| plumbing/水初-B户型（有签名）.dwg | 8183→8183 | OK | FAIL | #6885 E\|890099 Insert LG-QQ rotation …119392→…119394（1 ULP） |
| plumbing/水初-地下室（退1700版）(给排水)（有签名）.dwg | 8162→8162 | OK | FAIL | #661 E\|1378 Insert 建筑-汽车 rotation 2.046681234631465E-10→…4653E-10（1 ULP） |
| structure/14#_t3.dwg | 290→290 | OK | FAIL | #94386 B\|A$C2A423464\|2056 Insert rotation 1.1747737400101081→…084（1 ULP） |
| structure/15#_t3.dwg | 440→438 | FAIL | FAIL | 句柄集合差：丢 2 个 Insert@E（E|572214/E|793114，块引用未解析 Block==null，writer 未写出）（首轮「块 *A100 变化」系行序错位假象，修复轮已订正） |
| structure/16#_t3.dwg | 404→404 | OK | FAIL | #92442 B\|*D8152\|1639 Arc endAngle 5.013739251595456→…457（1 ULP） |
| structure/17#_t3.dwg | 406→406 | OK | FAIL | #92507 B\|*D8182\|903 Insert rotation 1.2685241782037018→…702（1 ULP） |
| structure/18#_t3.dwg | 217→217 | OK | FAIL | #94427 B\|A$C2A423464\|1874 Insert rotation 1.1747737400101081→…084（1 ULP） |
| structure/19#_t3.dwg | 462→462 | OK | FAIL | #310 E\|1175 Insert jc3 rotation 5.557356014128863→…864（1 ULP） |

  失败分两类（`哈希` 列 12/12 FAIL、`计数` 列 2/12 FAIL，即下表读数）：**A 位数漂移（纯 A 10/12 =
  计数 OK 仅哈希红；另 2 图 A+B 叠加）**——SaveWorking 以文本写出 DXF、Reload 读回后
  rotation/angle 存在 1 ULP 级差异（如 …957 vs …96），哈希投影按 `:R` 全精度收录即显红：
  往返并非逐字段完全一致属 ACadSharp DXF 文本序列化/角度单位换算的既有行为，影响是同一图纸
  「存→读→再算哈希」不再自等（churn 检测会误报变更），修复面在写出精度或哈希容差，
  二者都超 Task 6 授权，**按 spec §10 留待裁定**。**B 实体丢失（2/12，修复轮句柄集合差定型）**——
  design/16#3.7.dwg 丢 4 个、structure/15#_t3.dwg 丢 2 个，全部为**模型空间 Insert**（类型直方图
  `Insert@E -4/-2`），投影行块名字段为空 = `insert.Block == null`（DwgReader 悬空块引用，非 proxy
  类）；类型限定的写出件探测（group-0 类型+group-5 十六进制句柄配对）判得 **6/6 全部
  `writer 未写出`**——丢在 ACadSharp DxfWriter 静默弃写，不是 reader、更不是首轮误读的
  「块 *A100/TCH_PROXY 往返被弃」（该结论源自行序错位假象 + 十进制句柄误配 hex 的假阳性，
  修复轮已用 DxfWriterFidelityProbeTests + 类型限定判据订正）。两图 census TotalCount 前后一致
  （731→731、0→0），即丢失发生在 census 不可见处。**均保留为失败（套件红）**，未做任何弱化。
- §6.6 census 语料状态：12 图 Load 全成功、Unparsed 计数逐图披露（40367 最高）、sidecar 尽力写全 True、
  Green（census=0）5 图 verifiedEmpty 二开成功、只读项目目录（.cadagent 占为文件）不阻断打开且 Save 返回 false——
  仅此 2 图实体数漂移 FAIL（同上 B 类）。表见 `outputs/perf-baseline/generalization/census-corpus.md`。

### M-invariants 修复轮（Task 6 Fix round 1）：复审收口 — 2026-11-28

- 复审 Critical（B 类未定型）收口：`DxfRoundTripCorpusTests` 弃「行序首差」改**句柄集合差**
  （全空间 `where|handle→类型/投影行` 映射；missing/added + `类型@空间族` 直方图Δ + 丢失句柄
  写出件探测）。两处判据坑同批修复并写入产物口径说明：①`Handle.ToString()` 十进制 vs DXF
  十六进制（假阴性）；②写出件句柄重编号，裸 group-5 匹配在 design/16# 假阳性（命中 OBJECTS
  节 331 硬指针链）→ 类型限定记录配对（group-0 类型 + group-5 hex 句柄，且严格 (code,value)
  行对锚定——值行恰为 "5" 之类不得当代码行，防把 writer 丢失误判成 reader 丢失）。
- 定型结论（覆盖首轮误读）：两图丢失均为**模型空间 null 块引用 Insert**——
  design/16#3.7 `Insert@E -4`（E|607586/677511/712427/712428）、structure/15#_t3 `Insert@E -2`
  （E|572214/793114），6/6 `在写出件=no(writer未写出)`。机制：DwgReader 悬空块引用 →
  ACadSharp DxfWriter 静默弃写（无异常无通知）。`DxfWriterFidelityProbeTests` 钉住周边事实：
  注册命名块 Insert 往返存活（对照）、空块名 BlockRecord 与 null-Block Insert 均不可内存构造
  （该形态只来自 DwgReader）。「*A100/TCH_PROXY」读数作废。
- 复审 Important：`DrawingSession.ComputeHash` 文档注释改为实测口径（会话内稳定；文本往返
  ±ULP 漂移 + null 块 Insert 丢弃）；`DrawingSessionHashTests` 拆零角度平凡夹具
  （`..._ZeroAngleFixture`）+ 非零角度内存起步漂移钉测（`_AClassDefectPin`，修复后翻 Equal）；
  spec §10 新增「跨机阻断项」条目（A/B 两类的缺陷名、检测命令、CI 不可见性与语料重建要求）。
- 复审 Important（§6.3）：`SnapshotCanvasParityTests` 补结构对拍
  `provider.LastSnapshotDowngraded == (canvas.LastHatchDowngraded > 0)`（seam 脱离零断言）+
  `comparedSheets > 0` 防空幅面 continue 全体 vacuous。
- 复审 Minor 收口：§6.1 种子 3→10（对齐 spec 口径，实测增时 ~40s/全量）；
  `LodSemanticInvarianceTests` 死变量 `_ = frameLog` 删除；`DrawStrike` 全非有限图元整条跳过
  （修复 Bounds 单位幅面回落 (0,0,1,1) 在单位对角线画虚假删除线的真实缺陷——变异测试证实：
  撤守卫则新钉测红）；`Adversarial.InMemoryFactories` 物化计数器 + `SelectInMemory` 抽出，
  `AdversarialArgsTests.SelectInMemory_FilterDoesNotConstruct_...` 把惰性从日志证据升级为断言。
- 验证（交接复跑实录）：Data **703/705**（同 2 例语料红——DxfRoundTripCorpusTests + CensusCorpusTests，
  红面已带定型输出；判据加固为严格 (code,value) 行对锚定后 6/6 仍为 `writer 未写出`，产物已重生成）、
  View **682/682** 全绿、PerfBaseline **78/78** 全绿
  （日志 `t6f-data.log`/`t6f-view.log`/`t6f-tool.log`）。A/B 两类可分别修复（写出精度/换算 vs
  null 块写出弃丢），互不纠缠，留 M4/Task 7 裁定。

### M4（Task 7）：回归工具、验收闭环与文档 — 2026-11-29

> **历史记录（已被最终记录取代）**：本节 4/9/7、自比 0/0/7 与「两红/残留风险」均保留当时审计口径；现行跨运行与门禁结论以文末最终记录为准，不得据历史数字判定当前状态。

Task 7 为文档/收口任务（全量解决方案门禁由主控另跑）。入库物 = 基线 JSON + spec §13 + 计划执行记录 + 三处
Task6 复审遗留 Minor 加固；`outputs/` 产物不入库。

#### Task 1–7 汇总（提交 · 测试计数 · review · Ruling）

| 任务 | 实现/收口提交 | 套件测试计数（语料在场） | Review 结论 | 关键 Ruling |
|---|---|---|---|---|
| T1 语料/`--corpus`/summary | `0a1d74b`·`33d5a66`·`c5008f8` | PerfBaseline 5 | 规格✅ 无 Critical | 键统一正斜杠（spec 胜）、`--reserialize` 先验后写并入 T2；顶层键名以实现为准 |
| T2 非门禁 `--compare` | `c50040b`·`f9870a8`·`a850e85` | PerfBaseline 41→44 | 通过 无 Critical | 判定带对称闭区间、TARGET_MISS 严格不覆盖判定、snapshotMs=暖+snapshotColdMs 信息项；selfcompare REGRESS=0/IMPROVE=0/TARGET_MISS=8 |
| T3 RenderOptions | `813bd25`·`b52f355`·`34d2c58` | View 655→667、Data 687、PerfBaseline 48 | Approved（I-1 闭环） | STJ 嵌套整体替换 → 改可空 DTO 叠加保 partial overlay；像素判别注入证据（tiny=1000 亮像素降 >4×） |
| T4 校准 `--calibrate` | `3bf0725`·`77ee41a`·`0a510ac` | PerfBaseline 64→70 | 统计族驳回→修复通过 | p10 由锚点外推（Critical）→改排序样本直算；补视口/缓存级；产物原子发布；**defaults RETAINED** |
| T5 对抗合成 | `354d6f9`·`1e32409` | View 671、PerfBaseline 76 | Approved 无 Critical | 1 样本口径记录不门禁；deep-blocks vacuous 披露诚实；移交 Bounds±Inf/深度实义/缓存键/惰性 |
| T6 正确性不变量 | `ff33ff9`·`7dcbd71`·`565ec12`·`78f50e6`·`a22bfc0`·`f0965f7`·`509a3d2`·`b92cb4f` | View 682、PerfBaseline 78、Data **703/705** | Approved（§6.3/§6.6 收口） | **DXF 往返 0/12 → A/B 两类真实缺陷定型**（B=writer 静默丢 null 块 Insert、15#_t3 Green 仍丢；A=1-ULP 角度漂移）；语料红列跨机阻断项 |
| T7 回归/文档/加固 | `headless-win11.json`（基线）· 本 docs 提交 · `test(data,view)` 提交 | Data 703/705、View 682/682、PerfBaseline 78/78 | 全量门禁（稳定性修复后）**2465/0/15** | 跨运行对比非门禁（snapshot 口径变更剔除）；三处 Task6 遗留 Minor 收口 |

- Task 7 回归产物（`outputs/`，不入库）：`baselines/headless-win11.json`（12 键 camelCase/正斜杠、SHA 齐）、
  `generalization/{regression.md,regression.log}`（M1→新：REGRESS=4 IMPROVE=9 TARGET_MISS=7；剔 snapshot 后
  REGRESS=4 全噪声、IMPROVE=6、TARGET_MISS=2）、`selfcompare-new.json.md`（新基线自比 0/0/7）。
- Task 7 三处 Minor 加固（各自钉测、`dotnet test` 复绿）：
  ① `DxfRoundTripCorpusTests.SafeRead` 由「失败=不存在」同判改**三态**（Read/Missing/Unreadable），写出件不可判时
     丢失句柄标 `missing`/`unreadable` 而非「writer 未写出」，并写入产物附录；正常 6/6 仍 Read→`no(writer未写出)`。
  ② 订正「写出件会重编句柄」不实注释——实测存活实体句柄**跨往返保持**（共有句柄可按 E|handle 对齐即证），
     裸 group-5 假阳性源于丢失句柄 hex 出现在其他记录 331 硬指针链，非重编。
  ③ A 类钉测新增「每角度分量 |Δ| ≤ 1e-9」数值断言（量级由测试承载）；`SnapshotCanvasParityTests` 新增
     `downgradedSheets > 0` **存在性断言**（两侧同 false 时降级 facet 不得静默通过；语料确有降级、断言绿）。

#### 残留风险 / 后续项

1. **项3b 两项修复（另分支，未在本切片实施）**：B 类工作副本静默丢实体 → 写出占位实体保句柄；A 类 1-ULP →
   ComputeHash 投影 F12 量化。验收 = DXF 往返 12/12 转绿（`_AClassDefectPin` NotEqual 翻 Equal 为修复信号）。
2. **快照 / 交互档重建 TARGET 未达**：warm snapshot 在 16#/17#/B户型/图纸目录/水初-B 五图 ≥150ms（B户型 1504ms）、
   模拟重建多图 >50ms（B户型 1209ms）——本切片只验证「是否同档」并定位瓶颈，不承诺修复；后续按专业分块/
   增量精绘/快照并发化。
3. **B户型 类超密图元（958k items）冷全量 refined 1359ms**：现有 LOD 降级（hatch/text 预算）不足以把冷帧压到 150ms，
   需更强 LOD（更激进抽稀/近似）或**分块绘制**（tile 化首屏只画可见块、idle 补全），属独立性能切片。
4. **跨机验收前**须按 manifest+SHA 重建同值语料复跑往返/census 两红（CI 无语料时两红用例静默返回、
   计为 Passed 而非 Skipped —— 恒绿盲区，spec §8/§10 阻断项）。
5. AcAd live 真机用例环境性失败（Acad.Tests 8 例）与本分支无关，留真机环境跟进；残留 acad.exe 走 COM 优雅退出。

#### 整分支终审（Ready for pre-merge gate）文档订正 — 2026-11-29

终审判定 Ready for pre-merge gate，仅余文档项，本轮全部落笔（不动代码/测试，不重跑基准）：

1. **spec §13.4 对抗数字换现行口径**：由 Bounds 修复前首轮的 refined 冷帧 1355ms / hit 0.247ms /
   pan 1.8–3.5ms 改为产物 `adversarial.md`（2026-11-28 01:48 重跑）逐值 —— 1424.5ms、index build 316.3ms、
   hit 0.246ms、pan 1.5–2.2ms（逐场景列出）、memory 422MB/90.6MB/40.1MB/36.1MB/5.8MB/5.8MB/4.2MB/0MB×3；
   deep-blocks 行改为引用注记原文 `expandedItems=0 skipped=10000` + `probes/frames vacuous`，并写明守卫
   由 `RenderModelTests` 两例钉全、不由 perf 承载。计划 M-adversarial 首轮表加「已被重跑取代」横幅并同步
   结论数字。
2. **spec §7.3 基线示例对齐实现**（Task 1 裁定的落地）：示例键改为
   `schemaVersion/machineTag/capturedAtUtc/framework/os/samples/drawings` + 条目 16 键（含 `snapshotMs`
   暖值 min-of-2、`snapshotColdMs`、`memoryMb`、`sha256`），数值取 `structure/15#_t3.dwg` 真实条目。
3. **CI 可见性写明**：语料 gated 用例无语料时 `return`，xUnit 2.5.3 无运行时 `Assert.Skip` → CI 报
   **Passed 而非 Skipped**；spec §6/§8/§9/§10/§13.6 与计划 Task 6 记录同口径改述，避免把绿读成
   「真实图纸已验证」。
4. **§13 数字与产物对拍**：§13.1 十二行逐值 = `regression-run.md`/`headless-win11.json`（无差异）；
   §13.2 = `regression.md`（REGRESS=4/IMPROVE=9/TARGET_MISS=7）、`selfcompare-new.json.md`（0/0/7）；
   §13.3 = `calibration-report.md`（p10 0.001–0.196 / 0.006–0.047 / 0.006–0.043、p95 合并 5301 上中位、
   applied=false）；订正 §13.5/§10 往返分类读数：`哈希` 列 **12/12 FAIL**、`计数` 列 **2/12 FAIL**，
   「A 类 10/12」明确为纯 A（计数 OK）口径。

---

### Task 8: 占位保留悬空块 Insert（B 类静默丢实体）

**Files:**
- Modify: `src/CadAgent.Data/DrawingSession.cs`
- Create: `tests/CadAgent.Data.Tests/NullBlockInsertPlaceholderTests.cs`
- Modify: `tests/CadAgent.Data.Tests/DxfRoundTripCorpusTests.cs`（转绿验收）+ `CensusCorpusTests.cs`

**Interfaces:**
```csharp
// DrawingSession 新增（写入前预处理，只读语义不变）
public const string NullBlockPlaceholderName = "CADAGENT$NULLBLOCK";
public int DanglingInsertCount { get; private set; }
private int PrepareDanglingInserts();   // 挂占位块记录，返回被保护实体数
```

- [ ] **Step 1 探针（先证可行，失败即停并回报，不得改成拒写）**：合成一个 `Insert` 指向不存在块名的 DXF → `DxfReader` 读回（`Block` 为 null）→ `PrepareDanglingInserts()` → `DxfWriter.Write` → 再读回。断言：实体数守恒、**句柄字符串保持原值**、图层/插入点/缩放/旋转逐字段等值、块名变为占位名。若句柄被重编号或仍被丢弃 → 停止本任务并回报证据。
- [ ] **Step 2 失败测试（RED）**：`PrepareDanglingInserts` 未实现前，`SaveWorking → Reload` 后 `Doc.Entities.Count` 减少。
- [ ] **Step 3 实现（GREEN）**：`SaveWorking` 与 `CaptureState` 写盘前调用 `PrepareDanglingInserts()`：遍历 `Doc.Entities`、各 paper layout 关联块、`BlockRecords`（`Layout is null`）中的 `Insert`，对 `insert.Block is null` 者：若 `Doc.BlockRecords` 无 `CADAGENT$NULLBLOCK` 则新建空块记录，赋 `insert.Block = placeholder`；计数写入 `DanglingInsertCount`。占位块**不参与** `ComputeHash` 的 `B|` 行投影（按名排除），避免占位本身被读成内容变更。
- [ ] **Step 4 语料验收**：`DxfRoundTripCorpusTests` 与 `CensusCorpusTests` 12/12 转绿；`roundtrip-corpus.md` 重新生成并把 B 类结论改为「已修复（占位保留）」，A 类段落保留至 Task 9。
- [ ] **Step 5 披露**：View 状态栏/`DrawingSummary` 暴露 `悬空块引用 N 个已占位保留`（N=0 时不显示）；spec §13.5 B 类条目标注修复方案与残余风险（占位块渲染无几何 → 与修复前视觉一致）。
- [ ] **Step 6 提交**：`fix(data): 悬空块 Insert 占位保留（B 类静默丢实体）`

---

### Task 9: ComputeHash 投影量化（A 类 1-ULP 漂移）

**Files:**
- Modify: `src/CadAgent.Data/DrawingSession.cs`（`ProjectEntity` 全部浮点格式化）
- Modify: `tests/CadAgent.Data.Tests/DxfRoundTripCorpusTests.cs`、`DrawingSessionHashTests.cs`
- Modify: `tools/CadAgent.PerfBaseline/baselines/headless-win11.json`（哈希口径变更 → 重跑刷新）

- [ ] **Step 1 失败测试**：非零 rotation 的 Insert / 起始角非整的 Arc，经 `SaveWorking → Reload` 后 `ComputeHash` 必须等值（当前 NotEqual）。
- [ ] **Step 2 实现**：`ProjectEntity` 内所有 `:R` 浮点插值改为 `:F12`（invariant，1e-12 量子），覆盖 Line 端点、Text/MText 插入点与字高、Polyline 顶点、Arc/Circle 圆心/半径/角度、Insert 插入点/三轴缩放/旋转、ADEF 字段、属性插入点/字高。**命中/编辑语义不变**（仅投影文本化）。
- [ ] **Step 3 口径披露**：spec §12/§13.5 记录：历史审计条目哈希值保持原样、不追溯重算；分辨率 1e-12 以内的改动不再可见；`_AClassDefectPin` 由 `NotEqual` 改为 `Equal`（含 ≤1e-9 量级断言删除或改为等值断言）。
- [ ] **Step 4 回归基线刷新**：语料重跑 `--corpus outputs/perf-baseline/corpus --write-baseline tools/CadAgent.PerfBaseline/baselines/headless-win11.json`（哈希量化后 hashMs 与派生判定会变），并在 plan 记录新旧 hashMs 对照。
- [ ] **Step 5 全量门禁**（含语料在场；历史预期，已被最终记录取代）：预期 2466/0/2（两项红色转绿）。
- [ ] **Step 6 提交**：`fix(data): 哈希投影 F12 量化（A 类往返漂移）`


---

## 执行记录 · Task 8（B 类占位保留，项3b 同 PR 内闭合）

- 提交：见 git log（`fix(data): 悬空块 Insert 占位保留（B 类静默丢实体）`）。
- 实现：`PrepareDanglingInserts()` 于 `SaveWorking`/`CaptureState` 前挂 `CADAGENT$NULLBLOCK`（反射 set 非公共
  `Insert.Block`，setter 缺失即抛）；`DanglingInsertCount` 于 Load/Reload/RestoreState 刷新；占位块排除 `B|` 投影、
  `E|` 块名段按占位名归一 null；状态栏披露（N=0 不显示）。
- 探针（`NullBlockInsertPlaceholderTests`）：null-Block Insert 被 writer 整条弃写；挂占位后写出+读回句柄字符串逐字保持、
  字段等值 → 方案可行，无需退回拒写。
- 语料：实体数 1263→1263、440→440（丢失 0），`CensusCorpusTests` 转绿；`DxfRoundTripCorpusTests` 仍红 1 例
  （哈希 A 类，Task 9 处理）。日志 `outputs/perf-baseline/t8-{corpus,view}.log`。

---

## 执行记录 · Task 9（A 类 F12 量化，项3b 同 PR 内闭合）

- 提交：`fix(data): 哈希投影 F12 量化（A 类往返漂移）`。
- 实现：`ProjectEntity` 40 处 `:R` → `:F12`（invariant，1e-12 量子；仅哈希投影，命中/编辑语义不变）。
- 钉测：`Hash_NonZeroRotation_Drifts_AcrossTextRoundTrip_AClassDefectPin` →
  `Hash_NonZeroRotation_SurvivesTextRoundTrip_AfterF12Quantization`（跨往返 Equal；漂移仍 ≤1e-9 以证明吸收的是噪声）。
- 语料：`dotnet test --filter DxfRoundTrip|CensusCorpus|NullBlock|Hash_NonZeroRotation` → **14/14 通过**；
  `roundtrip-corpus.md` 12/12 计数+哈希 OK（`t9-corpus.log`）。Data 套件红面归零。
- 口径披露：F12 改变全部图纸哈希值；历史审计条目不追溯重算；1e-12 内几何改动不再可区分。
- 基线刷新：`headless-win11.json` 按新口径重跑（`t9-baseline-run.md/log`）；冷哈希变化 −39%…+68%
  （18#_t3 160→270ms 最重，信息项非判定），其余指标同档。**F12 边界**：量子为绝对 1e-12，`|v|≥2^13` 时 1 ULP 超量子，
  大坐标漂移仍会改哈希；当前安全依赖 ACadSharp 对非角度 double 精确写出（探针 0 漂移），升级须重验。

---

## 执行记录 · 项3b 收口（T8+T9）

- 全量门禁（`t9-sln.log`，10 工程）：**2474 通过 / 0 失败 / 2 跳过（总 2476）**——Data 713（含往返/census 转绿）、
  View 684、Cli 371+1、Acad 180+1、Zwcad 16、Core 292、PerfBaseline 78、Report 31、Llm 33、TArchBridge 76。
- 分支待办：push / 更新 PR#37 / 合并前 ISTQB 审查，均需用户显式批准。

---

## 执行记录 · 最终稳定性门禁

- 两轮 sln 并行各出现一个不同 Data flake（ACadSharp DxfTablesSectionReader 静态竞态 NRE；SheetScopeGate 临时目录文件占用）。
  修复：`AcadIoCollection` 禁用 6 个 ACadSharp IO 测试类并行；SheetScopeGate.Dispose 4 次有界重试（`f7d167e`）。
- 最终全 sln（`t89f-sln-final.log`，10 工程）：**2465 通过 / 0 失败 / 15 跳过（总 2480）**。
  跳过 = 14 个 Acad 真机环境用例（无可用运行时）+ 1 个 Cli 真实标本 gate；Data 717/717、View 684/684。

---

## 执行记录 · 合并前 ISTQB 双透镜修复（2026-11-29）

- 透镜 A（测试质量）与 B（覆盖/回归）均 Yes-with-fixes、无 Critical。
- 生产修复：MainWindow 工具点击容差统一读 `Canvas.Options.Interaction.PickTolerancePx`；PerfBaseline 状态判据改用暖快照，
  rebuild/hash-repeat 仅 INFO；RenderOptions 回退后强制 `maxCellsPerAxis >= minCellsPerAxis`；spec §13 全面对齐当前
  `headless-win11.json`（TARGET_MISS=8、水初-地下室暖快照 155.6ms=MISS、跨运行 REGRESS=5/IMPROVE=4）。
- 判别性加固：RenderOptions 冻结 legacy 常量并逐组行为注入；语料根存在时强制 manifest 12 图+SHA 校验；
  census 纳入 saved/verifiedEmpty 判定并补 Green→Yellow/伪造 sidecar；哈希投影逐字段变异矩阵；快照逐项 decision/bbox/
  text-skip 对拍；P/B 占位哈希中性；writer-vs-reader 三态故障注入；工具状态/epsilon/异常类型/隐藏层命中/证据链 Minor。
- 性能保护：逐图元决策采集改为 `CaptureDecisionsForTests` opt-in（默认关闭，生产零字典分配）；新增默认关闭断言。
- 验证：PerfBaseline 84/84、View 定向 30/30 + 对拍 2/2、Data 定向 91/91；全 sln build 0 error。

---

## 执行记录 · 合并前审查最终门禁（历史，PR#37 fix wave 2 前）

- scoped 复审剩余项已闭合：决策采集容器改懒分配（默认无字典，provider 用静态空集合）、哈希变异补 `P|layout.Name`、
  spec/计划测试计数同步。
- 最终全 sln（`istqb-final2-sln.log`，10 工程）：**2550 通过 / 0 失败 / 15 跳过（总 2565）**——
  Data 787、View 693、PerfBaseline 84、Core 292、Cli 371+1、Acad 167+14、Zwcad 16、Report 31、Llm 33、TArchBridge 76。

---

## 执行记录 · PR#37 fix wave 2 最终门禁（2026-11-30）

- 独立复审：无 Blocker。提交前必办项已闭合；复审补丁进一步把 `FindViewportByHandle`/`ComposeSheetLayout` 抽成生产单点，MainWindow/provider/tests 共用，并补齐清理告警、RecordInDxf 空行剔除、AllInserts 占位块排除与陈旧注释订正。
- 定向验证：Data **33/33**（`pr37-wave2-postfix-data-targeted.log`），View **57/57**（`pr37-wave2-postfix-view-targeted.log`）。
- 最终全 sln 两轮（`pr37-wave2-gate1-rerun.log`、`pr37-wave2-gate2-rerun.log`）：两轮均为 **2613 通过 / 0 失败 / 15 跳过（总 2628）**。
  分工程：Core 292、Data 823、View 714、Cli 371+1 skip、Acad 167+14 skip、Zwcad 16、PerfBaseline 90、Llm 33、Report 31、TArchBridge 76。
- 当前口径：DXF 往返 12/12 的实体数 + 独立语义签名 + 投影哈希全 OK；真实语料模型全幅/半幅瓦片与可渲染布局均走快照↔画布对拍，本批无真实可渲染布局时由合成夹具保证 facet 非 vacuous。
- 残余与适用边界详见 spec §13.7；性能基线未因布局内容同源修复重跑，历史数字不冒充新布局 provider 的性能读数。
