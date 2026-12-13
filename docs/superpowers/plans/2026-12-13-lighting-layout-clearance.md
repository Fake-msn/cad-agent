# 半自动布灯+净距（切片 #1）实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 以已确认房间+障碍物为输入，规则驱动生成布灯提案，净距校核+确定性微调，人工房间级确认后写图。

**Architecture:** 确定性规划引擎（LightingPlanner/ClearanceChecker/NudgeSolver，纯函数无 IO）+ 规则加载器（复用 RuleLoader 口径）+ 提案存储（原子 JSON）+ CLI 薄壳（propose/proposals/confirm/write，写图复用既有 plan 引擎 RunPlan）。无 LLM、无时钟依赖、无随机。

**Tech Stack:** .NET 8 / C# / xUnit / ACadSharp / YamlDotNet / System.Text.Json（沿用既有依赖，不新增包）。

**Spec:** `docs/superpowers/specs/2026-12-13-lighting-layout-clearance-design.md`（已提交 511560f；与本计划冲突以 spec 为准）。

## Global Constraints

- 冻结契约不得改语义：RoomCandidate/ObstacleItem/Rule/RuleLoader/SemanticOverlay 既有成员只加性扩展。
- **`ClearanceRule` 已存在于 `src/CadAgent.Core/RoomModel.cs:56-59`**（#2 预留给 #1，形状 `Class, Kind, MinDistanceMm, Standard, Clause, Force`）——本切片只在其尾部加可选参数，**不新建同名类型**（spec §3 的包装式定义据此落地为加性扩展，见 Task 1）。
- 微调四要素钉死（spec D1-5）：步长 100mm、**步长主序**方向次序（+X→−X→+Y→−Y）、半径上限 `spacing/2`（向下取 100mm 整数倍）、首个合规解；穷尽→原位+Violation。
- 规则诚实性（spec D1-3/I6）：种子规则 `source.standard=project-local`、`clause=slice-1-default`、`verification=pending-original`，Excerpt 明写「切片#1 默认几何净距，非规范条文」；不得编国标号。
- 确定性（spec I1）：同输入同输出；除临时文件名 GUID 外无随机/时钟依赖。
- 先落盘后审计（#2 纪律）：proposal.json / 写图产物 Save 成功后才记账；失败不记成功账。
- CLI 惯例：`CommandRouter.Run(string[] args, TextWriter stdout, TextWriter stderr)`；agentDir 由 `--project` 派生（无 `--agent-dir`）；失败 stderr 明文+exit 1；只读命令成功路径不写审计；overlay/proposal 损坏用 `LoadOrReject`（intake-rejected 留痕+exit 1）。
- 审计 kind 固定：`lighting-proposed` / `lighting-confirmed` / `lighting-rejected` / `lighting-stale` / `lighting-written`（AuditEntry 的 source 字段用 `"lighting"`）。
- 退出码 0/1/2：2=无任何提案 / 无已确认提案。
- 测试夹具事实（#6 实测）：测试图用 `.dxf`；CLI 测试一律 `--project`；纯 DXF 夹具 `Sheets.Count=1`（"S0(单幅面)"）、TEXT 不进 SheetRecord.Name；临时目录用 GUID + `IDisposable` 清理 + `Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools()`。
- `ObstacleItem.Bbox` 真实为 **6 分量** `[minX,minY,minZ,maxX,maxY,maxZ]`（#2 R11）——净距计算取 `[0],[1],[3],[4]`。
- `ObstacleItem.GeometryAvailable=false`（bbox null/退化）= 存在但不可测，**必须按障碍处理不得当无障碍**（#2 口径）：本切片记入提案 `UnmeasurableObstacles` 披露，不静默忽略。
- 写图复用既有 `insert-block` 处理器（`params {block,x,y,scale?,rotation?,space?,layout?}`，块不存在→失败）与既有 plan 引擎（`run` 的 RunPlan 路径，含闸口/快照/审计）；本切片只给 `insert-block` 加**可选** `layer` 参数（加性，缺省行为逐字不变）。
- 提交身份用环境变量（不改 git config）：`GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com`；绝不 `git push`。
- 仓库根 `rules/` 目录新建；种子 YAML 以 EmbeddedResource 嵌入 `CadAgent.Core`（`LoadBuiltin()` 读取），仓库文件与嵌入内容同源。

---

### Task 1: Core 模型加性扩展（ClearanceRule 尾参 + LightingModel）

**Files:**
- Modify: `src/CadAgent.Core/RoomModel.cs:56-59`（ClearanceRule 加可选尾参）
- Create: `src/CadAgent.Core/Lighting/LightingModel.cs`
- Test: `tests/CadAgent.Core.Tests/LightingModelTests.cs`

**Interfaces:**
- Consumes: 既有 `SemanticClass`/`RuleForce`/`RuleSeverity`/`RuleScope`/`Rule`（namespace `CadAgent.Core`）。
- Produces（后续任务逐字依赖）：
  - `ClearanceRule(SemanticClass Class, string Kind, double MinDistanceMm, string Standard, string Clause, RuleForce Force, string? Id = null, string? Excerpt = null, string? Verification = null, RuleSeverity Severity = RuleSeverity.Medium, RuleScope? Scope = null)`
  - `GridRule(Rule Base, double SpacingMm, string Block, string Layer, double EdgeOffsetMm, double? MaxSpacingMm, IReadOnlyList<string> ScopeRooms)`
  - `GridSpec(int Rows, int Cols, double Spacing, double StartX, double StartY)`
  - `LuminairePoint(double X, double Y, string Block, string Layer, bool Nudged, bool SizeKnown)`
  - `NudgeAudit(double FromX, double FromY, double ToX, double ToY, int StepIndex, string Direction, string Reason)`
  - `ClearanceViolation(string RuleId, double X1, double Y1, double X2, double Y2, double Actual, double Required, SemanticClass TargetKind)`
  - `enum ProposalStatus { Proposed, Confirmed, Rejected, Stale, Written }`
  - `LightingProposal(string RoomId, string SheetId, GridSpec Grid, IReadOnlyList<LuminairePoint> Points, string RuleRef, IReadOnlyList<ClearanceViolation> Violations, IReadOnlyList<NudgeAudit> Nudges, ProposalStatus Status, string SourceHash, string? ConfirmedBy = null, DateTimeOffset? ConfirmedTs = null, string? RejectReason = null, IReadOnlyList<string>? UnmeasurableObstacles = null)`

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Core.Tests/LightingModelTests.cs`：

```csharp
using System.Text.Json;
using CadAgent.Core;

namespace CadAgent.Core.Tests;

public class LightingModelTests
{
    [Fact]
    public void ClearanceRule_LegacySixArgConstruction_StillCompilesAndDefaultsNewFields()
    {
        var r = new ClearanceRule(SemanticClass.Wall, "*", 300, "project-local", "slice-1-default", RuleForce.Mandatory);
        Assert.Null(r.Id);
        Assert.Null(r.Excerpt);
        Assert.Null(r.Verification);
        Assert.Equal(RuleSeverity.Medium, r.Severity);
        Assert.Null(r.Scope);
    }

    [Fact]
    public void ClearanceRule_WithSourceFields_KeepsAllValues()
    {
        var scope = new RuleScope("electrical", "plan");
        var r = new ClearanceRule(SemanticClass.Wall, "*", 300, "project-local", "slice-1-default",
            RuleForce.Mandatory, "clr-wall", "默认几何净距，非规范条文", "pending-original",
            RuleSeverity.High, scope);
        Assert.Equal("clr-wall", r.Id);
        Assert.Equal("pending-original", r.Verification);
        Assert.Equal(RuleSeverity.High, r.Severity);
        Assert.Equal(scope, r.Scope);
    }

    [Fact]
    public void LightingProposal_JsonRoundTrip_PreservesPointsViolationsNudgesAndStatus()
    {
        var p = new LightingProposal("room-1", "S0",
            new GridSpec(2, 3, 3000, 1500, 1500),
            new[]
            {
                new LuminairePoint(1500, 1500, "LAMP", "0", false, true),
                new LuminairePoint(4500, 1500, "LAMP", "0", true, true),
            },
            "grid-default",
            new[] { new ClearanceViolation("clr-wall", 4500, 1500, 4700, 1500, 200, 300, SemanticClass.Wall) },
            new[] { new NudgeAudit(4600, 1500, 4500, 1500, 1, "-X", "clr-wall") },
            ProposalStatus.Confirmed, "hash-abc", "Fake-msn",
            DateTimeOffset.Parse("2026-12-13T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            null, new[] { "obs-9" });

        string json = JsonSerializer.Serialize(p);
        var back = JsonSerializer.Deserialize<LightingProposal>(json)!;

        Assert.Equal(p.RoomId, back.RoomId);
        Assert.Equal(2, back.Points.Count);
        Assert.Equal(4500, back.Points[1].X);
        Assert.True(back.Points[1].Nudged);
        Assert.Equal("clr-wall", back.Violations[0].RuleId);
        Assert.Equal(SemanticClass.Wall, back.Violations[0].TargetKind);
        Assert.Equal(1, back.Nudges[0].StepIndex);
        Assert.Equal("-X", back.Nudges[0].Direction);
        Assert.Equal(ProposalStatus.Confirmed, back.Status);
        Assert.Equal("Fake-msn", back.ConfirmedBy);
        Assert.Equal(new[] { "obs-9" }, back.UnmeasurableObstacles);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --nologo -v q`
Expected: FAIL（CS0246 `LuminairePoint`/`LightingProposal` 未定义）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Core/RoomModel.cs` 的 `ClearanceRule` 改为（既有 6 参构造逐字兼容）：

```csharp
/// <summary>净距规则（院标 skill 提供；#1 消费。无配置 → 内置默认并标 rule-source=builtin-default）。
/// 切片#1 加性尾参：Id/Excerpt/Verification/Severity/Scope（Rule YAML 映射，旧 6 参构造逐字兼容）。</summary>
public sealed record ClearanceRule(
    SemanticClass Class, string Kind, double MinDistanceMm,
    string Standard, string Clause, RuleForce Force,
    string? Id = null, string? Excerpt = null, string? Verification = null,
    RuleSeverity Severity = RuleSeverity.Medium, RuleScope? Scope = null);
```

新建 `src/CadAgent.Core/Lighting/LightingModel.cs`：

```csharp
namespace CadAgent.Core;

/// <summary>切片#1：布灯提案数据模型（确定性引擎产出；写图前须人工确认）。</summary>
public sealed record GridRule(Rule Base, double SpacingMm, string Block, string Layer,
    double EdgeOffsetMm, double? MaxSpacingMm, IReadOnlyList<string> ScopeRooms);

public sealed record GridSpec(int Rows, int Cols, double Spacing, double StartX, double StartY);

public sealed record LuminairePoint(double X, double Y, string Block, string Layer,
    bool Nudged, bool SizeKnown);

public sealed record NudgeAudit(double FromX, double FromY, double ToX, double ToY,
    int StepIndex, string Direction, string Reason);

public sealed record ClearanceViolation(string RuleId, double X1, double Y1, double X2, double Y2,
    double Actual, double Required, SemanticClass TargetKind);

public enum ProposalStatus { Proposed, Confirmed, Rejected, Stale, Written }

public sealed record LightingProposal(string RoomId, string SheetId, GridSpec Grid,
    IReadOnlyList<LuminairePoint> Points, string RuleRef,
    IReadOnlyList<ClearanceViolation> Violations, IReadOnlyList<NudgeAudit> Nudges,
    ProposalStatus Status, string SourceHash,
    string? ConfirmedBy = null, DateTimeOffset? ConfirmedTs = null, string? RejectReason = null,
    IReadOnlyList<string>? UnmeasurableObstacles = null);
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --nologo -v q`
Expected: PASS（3 新例全绿，既有 Core 用例 0 失败）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Core/RoomModel.cs src/CadAgent.Core/Lighting/LightingModel.cs tests/CadAgent.Core.Tests/LightingModelTests.cs
git commit -m "feat(core): 布灯提案数据模型与 ClearanceRule 加性尾参"
```

### Task 2: 规则加载器（ClearanceRuleLoader + LightingRuleLoader + 内置种子）

**Files:**
- Create: `src/CadAgent.Core/Rules/ClearanceRuleLoader.cs`
- Create: `src/CadAgent.Core/Lighting/LightingRuleLoader.cs`
- Create: `rules/clearance/wall.yaml`、`rules/clearance/obstacle.yaml`、`rules/clearance/luminaire.yaml`
- Modify: `src/CadAgent.Core/CadAgent.Core.csproj`（EmbeddedResource 三条目）
- Test: `tests/CadAgent.Core.Tests/ClearanceRuleLoaderTests.cs`

**Interfaces:**
- Consumes: `RuleLoader.LoadYaml(string) → Rule`（既有；camelCase YAML、`CheckSpec.Params` 为 `Dictionary<string, object>`，数值可能是 double 或 string、列表为 `List<object>`）；Task 1 的 `ClearanceRule`/`GridRule`。
- Produces:
  - `ClearanceRuleLoader.LoadYaml(string yaml) → IReadOnlyList<ClearanceRule>`（`Check.Type!="clearance"` → 空列表；一条规则按 `params.targets` 每个类别展开成一条 ClearanceRule）
  - `ClearanceRuleLoader.LoadDirectory(string dir) → IReadOnlyList<ClearanceRule>`（`*.yaml` Ordinal 排序，非 clearance 文件跳过）
  - `ClearanceRuleLoader.LoadBuiltin() → IReadOnlyList<ClearanceRule>`（读嵌入资源 `cadagent.clearance.*`）
  - `LightingRuleLoader.ParseGridRule(Rule rule) → GridRule?`（`Check.Type!="lighting-grid"` → null）
  - `LightingRuleLoader.LoadGridRules(string dir) → IReadOnlyList<GridRule>`（目录不存在→空列表，不抛）

**规格偏差说明（实现者必读）**：spec §3 写单文件 `rules/clearance-seed.yaml`，但 `RuleLoader.LoadYaml` 只反序列化**单文档** YAML；故种子拆为 `rules/clearance/` 下三个文件（wall/obstacle/luminaire），语义与 spec 一致。种子 `force` 一律 `recommended`（数值待院标确认，不得冒充强制条文）；Mandatory 拦截能力由测试夹具覆盖。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Core.Tests/ClearanceRuleLoaderTests.cs`：

```csharp
using CadAgent.Core;

namespace CadAgent.Core.Tests;

public class ClearanceRuleLoaderTests
{
    private const string ValidYaml = @"
id: clr-test
source:
  standard: project-local
  clause: slice-1-default
  excerpt: 测试用默认净距，非规范条文
  verification: pending-original
modal: 应
force: recommended
severity: medium
check:
  type: clearance
  params:
    minMm: 300
    targets:
      - Wall
      - Column
    kind: ""*""
suggestion: 微调挪位
";

    [Fact]
    public void LoadYaml_ValidRule_ExpandsOneEntryPerTargetAndKeepsSource()
    {
        var rules = ClearanceRuleLoader.LoadYaml(ValidYaml);
        Assert.Equal(2, rules.Count);
        Assert.Equal(SemanticClass.Wall, rules[0].Class);
        Assert.Equal(SemanticClass.Column, rules[1].Class);
        Assert.All(rules, r =>
        {
            Assert.Equal(300, r.MinDistanceMm);
            Assert.Equal("*", r.Kind);
            Assert.Equal("project-local", r.Standard);
            Assert.Equal("slice-1-default", r.Clause);
            Assert.Equal("pending-original", r.Verification);
            Assert.Equal(RuleForce.Recommended, r.Force);
            Assert.Equal("clr-test", r.Id);
            Assert.Equal("测试用默认净距，非规范条文", r.Excerpt);
        });
    }

    [Theory]
    [InlineData("minMm: 0")]
    [InlineData("minMm: -100")]
    public void LoadYaml_NonPositiveMinMm_Throws(string minMmLine)
    {
        string yaml = ValidYaml.Replace("minMm: 300", minMmLine);
        var ex = Assert.Throws<InvalidRuleException>(() => ClearanceRuleLoader.LoadYaml(yaml));
        Assert.Contains("minMm", ex.Message);
    }

    [Fact]
    public void LoadYaml_MissingMinMm_Throws()
    {
        string yaml = ValidYaml.Replace("    minMm: 300\n", "");
        var ex = Assert.Throws<InvalidRuleException>(() => ClearanceRuleLoader.LoadYaml(yaml));
        Assert.Contains("minMm", ex.Message);
    }

    [Fact]
    public void LoadYaml_UnknownTarget_Throws()
    {
        string yaml = ValidYaml.Replace("- Column", "- NotAClass");
        var ex = Assert.Throws<InvalidRuleException>(() => ClearanceRuleLoader.LoadYaml(yaml));
        Assert.Contains("NotAClass", ex.Message);
    }

    [Fact]
    public void LoadYaml_EmptyTargets_Throws()
    {
        string yaml = ValidYaml.Replace("      - Wall\n      - Column\n", "");
        var ex = Assert.Throws<InvalidRuleException>(() => ClearanceRuleLoader.LoadYaml(yaml));
        Assert.Contains("targets", ex.Message);
    }

    [Fact]
    public void LoadYaml_NonClearanceType_ReturnsEmpty()
    {
        string yaml = ValidYaml.Replace("type: clearance", "type: lighting-grid");
        Assert.Empty(ClearanceRuleLoader.LoadYaml(yaml));
    }

    [Fact]
    public void LoadBuiltin_SeedRules_AreThreeHonestDefaults()
    {
        var rules = ClearanceRuleLoader.LoadBuiltin();
        Assert.Equal(3, rules.Count);
        Assert.All(rules, r =>
        {
            Assert.Equal("project-local", r.Standard);
            Assert.Equal("slice-1-default", r.Clause);
            Assert.Equal("pending-original", r.Verification);
            Assert.Equal(RuleForce.Recommended, r.Force);
            Assert.Contains("非规范条文", r.Excerpt!);
        });
        Assert.Contains(rules, r => r.Class == SemanticClass.Wall && r.MinDistanceMm == 300);
        Assert.Contains(rules, r => r.Class == SemanticClass.Lighting && r.MinDistanceMm == 600);
        Assert.Contains(rules, r => r.Class == SemanticClass.Column && r.MinDistanceMm == 300);
    }

    [Fact]
    public void ParseGridRule_ValidGridRule_KeepsParams()
    {
        var rule = RuleLoader.LoadYaml(@"
id: grid-default
source:
  standard: project-local
  clause: slice-1-default
  excerpt: 测试网格规则
  verification: pending-original
force: recommended
severity: low
check:
  type: lighting-grid
  params:
    spacingMm: 3000
    block: LAMP
    layer: LIGHT
    edgeOffsetMm: 1500
    maxSpacingMm: 3600
    scopeRooms:
      - 商铺
");
        var g = LightingRuleLoader.ParseGridRule(rule)!;
        Assert.Equal(3000, g.SpacingMm);
        Assert.Equal("LAMP", g.Block);
        Assert.Equal("LIGHT", g.Layer);
        Assert.Equal(1500, g.EdgeOffsetMm);
        Assert.Equal(3600, g.MaxSpacingMm);
        Assert.Equal(new[] { "商铺" }, g.ScopeRooms);
    }

    [Fact]
    public void ParseGridRule_NonGridType_ReturnsNull()
    {
        var rule = RuleLoader.LoadYaml(ValidYaml);
        Assert.Null(LightingRuleLoader.ParseGridRule(rule));
    }

    [Fact]
    public void ParseGridRule_MissingBlock_Throws()
    {
        var rule = RuleLoader.LoadYaml(@"
id: grid-bad
source:
  standard: project-local
  clause: slice-1-default
  excerpt: 缺 block
  verification: pending-original
force: recommended
severity: low
check:
  type: lighting-grid
  params:
    spacingMm: 3000
");
        var ex = Assert.Throws<InvalidRuleException>(() => LightingRuleLoader.ParseGridRule(rule));
        Assert.Contains("block", ex.Message);
    }

    [Fact]
    public void LoadGridRules_MissingDirectory_ReturnsEmpty()
    {
        Assert.Empty(LightingRuleLoader.LoadGridRules(
            Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid().ToString("N"))));
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --nologo -v q`
Expected: FAIL（CS0103 `ClearanceRuleLoader`/`LightingRuleLoader` 未定义）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Core/Rules/ClearanceRuleLoader.cs`：

```csharp
using System.Collections;
using System.Globalization;

namespace CadAgent.Core;

/// <summary>
/// 切片#1：净距规则加载。复用 <see cref="RuleLoader"/> 的 YAML/来源/效力校验口径
/// （InvalidRuleException 一致），只额外校验 check.type=="clearance" 的 params：
/// minMm>0、targets 非空且全为合法 SemanticClass。一条 YAML 规则按 targets 展开为多条
/// <see cref="ClearanceRule"/>（既有记录形状 Class/Kind/MinDistanceMm/Standard/Clause/Force）。
/// </summary>
public static class ClearanceRuleLoader
{
    public static IReadOnlyList<ClearanceRule> LoadYaml(string yaml)
    {
        var rule = RuleLoader.LoadYaml(yaml);
        if (!string.Equals(rule.Check.Type, "clearance", StringComparison.OrdinalIgnoreCase))
            return Array.Empty<ClearanceRule>();
        var p = rule.Check.Params;
        if (!p.TryGetValue("minMm", out var minObj))
            throw new InvalidRuleException($"{rule.Id}: check.params.minMm 必填");
        double minMm = ToDouble(minObj, rule.Id, "minMm");
        if (minMm <= 0)
            throw new InvalidRuleException($"{rule.Id}: check.params.minMm 必须 > 0（实际 {minMm}）");
        if (!p.TryGetValue("targets", out var targetsObj) || targetsObj is not IEnumerable targets || targetsObj is string)
            throw new InvalidRuleException($"{rule.Id}: check.params.targets 必填且为列表");
        string kind = p.TryGetValue("kind", out var k) && k?.ToString() is { Length: > 0 } ks ? ks : "*";
        var list = new List<ClearanceRule>();
        foreach (var t in targets)
        {
            string name = t?.ToString() ?? "";
            if (!Enum.TryParse<SemanticClass>(name, ignoreCase: true, out var cls) ||
                !Enum.IsDefined(cls) || cls == SemanticClass.Unknown)
                throw new InvalidRuleException($"{rule.Id}: check.params.targets 含非法 SemanticClass '{name}'");
            list.Add(new ClearanceRule(cls, kind, minMm,
                rule.Source.Standard, rule.Source.Clause, rule.Force,
                rule.Id, rule.Source.Excerpt, rule.Source.Verification, rule.Severity, rule.Scope));
        }
        if (list.Count == 0)
            throw new InvalidRuleException($"{rule.Id}: check.params.targets 不能为空");
        return list;
    }

    public static IReadOnlyList<ClearanceRule> LoadDirectory(string dir)
    {
        var all = new List<ClearanceRule>();
        foreach (var path in Directory.EnumerateFiles(dir, "*.yaml").OrderBy(x => x, StringComparer.Ordinal))
        {
            try { all.AddRange(LoadYaml(File.ReadAllText(path))); }
            catch (InvalidRuleException ex)
            { throw new InvalidRuleException($"{Path.GetFileName(path)}: {ex.Message}", ex); }
        }
        return all;
    }

    /// <summary>内置种子规则（嵌入资源 cadagent.clearance.*）：工程默认几何净距，非规范条文。</summary>
    public static IReadOnlyList<ClearanceRule> LoadBuiltin()
    {
        var asm = typeof(ClearanceRuleLoader).Assembly;
        var names = asm.GetManifestResourceNames()
            .Where(n => n.StartsWith("cadagent.clearance.", StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal);
        var all = new List<ClearanceRule>();
        foreach (var n in names)
        {
            using var s = asm.GetManifestResourceStream(n)!;
            using var reader = new StreamReader(s);
            all.AddRange(LoadYaml(reader.ReadToEnd()));
        }
        return all;
    }

    private static double ToDouble(object? value, string ruleId, string field) => value switch
    {
        double d => d,
        int i => i,
        long l => l,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => throw new InvalidRuleException($"{ruleId}: check.params.{field} 不是数字（实际 '{value}'）"),
    };
}
```

`src/CadAgent.Core/Lighting/LightingRuleLoader.cs`：

```csharp
using System.Collections;
using System.Globalization;

namespace CadAgent.Core;

/// <summary>切片#1：排布规则加载（check.type=="lighting-grid"）。缺目录→空列表（缺规则是缺输入，不猜）。</summary>
public static class LightingRuleLoader
{
    public static GridRule? ParseGridRule(Rule rule)
    {
        if (!string.Equals(rule.Check.Type, "lighting-grid", StringComparison.OrdinalIgnoreCase))
            return null;
        var p = rule.Check.Params;
        double spacing = ReqDouble(p, rule.Id, "spacingMm");
        if (spacing <= 0)
            throw new InvalidRuleException($"{rule.Id}: check.params.spacingMm 必须 > 0（实际 {spacing}）");
        if (!p.TryGetValue("block", out var blockObj) || blockObj?.ToString() is not { Length: > 0 } block)
            throw new InvalidRuleException($"{rule.Id}: check.params.block 必填（灯具块名）");
        string layer = p.TryGetValue("layer", out var l) && l?.ToString() is { Length: > 0 } ls ? ls : "0";
        double edge = p.TryGetValue("edgeOffsetMm", out var e) ? ToDouble(e, rule.Id, "edgeOffsetMm") : spacing / 2;
        if (edge < 0)
            throw new InvalidRuleException($"{rule.Id}: check.params.edgeOffsetMm 不能为负");
        double? maxSpacing = p.TryGetValue("maxSpacingMm", out var m) ? ToDouble(m, rule.Id, "maxSpacingMm") : null;
        var rooms = new List<string>();
        if (p.TryGetValue("scopeRooms", out var r) && r is IEnumerable en && r is not string)
            foreach (var item in en) if (item?.ToString() is { Length: > 0 } name) rooms.Add(name);
        return new GridRule(rule, spacing, block, layer, edge, maxSpacing, rooms);
    }

    public static IReadOnlyList<GridRule> LoadGridRules(string dir)
    {
        if (!Directory.Exists(dir)) return Array.Empty<GridRule>();
        var list = new List<GridRule>();
        foreach (var path in Directory.EnumerateFiles(dir, "*.yaml").OrderBy(x => x, StringComparer.Ordinal))
        {
            Rule rule;
            try { rule = RuleLoader.LoadYaml(File.ReadAllText(path)); }
            catch (InvalidRuleException ex)
            { throw new InvalidRuleException($"{Path.GetFileName(path)}: {ex.Message}", ex); }
            var g = ParseGridRule(rule);
            if (g is not null) list.Add(g);
        }
        return list;
    }

    private static double ReqDouble(Dictionary<string, object> p, string ruleId, string field)
    {
        if (!p.TryGetValue(field, out var v))
            throw new InvalidRuleException($"{ruleId}: check.params.{field} 必填");
        return ToDouble(v, ruleId, field);
    }

    private static double ToDouble(object? value, string ruleId, string field) => value switch
    {
        double d => d,
        int i => i,
        long l => l,
        string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) => parsed,
        _ => throw new InvalidRuleException($"{ruleId}: check.params.{field} 不是数字（实际 '{value}'）"),
    };
}
```

`rules/clearance/wall.yaml`：

```yaml
# 切片#1 内置种子：工程默认几何净距，非规范条文；数值待院标/规范确认后替换。
id: clearance-luminaire-wall
source:
  standard: project-local
  clause: slice-1-default
  excerpt: 切片#1 默认几何净距，非规范条文
  verification: pending-original
modal: 宜
force: recommended
severity: medium
check:
  type: clearance
  params:
    minMm: 300
    targets:
      - Wall
    kind: "*"
suggestion: 灯具距墙不足时按确定性微调算法挪位；数值待院标确认后替换
```

`rules/clearance/obstacle.yaml`（id `clearance-luminaire-obstacle`，targets 依次为 Column / Equipment / Device / Door / Window，`minMm: 300`，其余字段与 wall.yaml 同）。

`rules/clearance/luminaire.yaml`（id `clearance-luminaire-neighbor`，targets 为 Lighting，`minMm: 600`，suggestion「相邻灯具间距不足时按确定性微调算法挪位；数值待院标确认后替换」，其余同）。

`src/CadAgent.Core/CadAgent.Core.csproj` 在现有 ItemGroup 之后追加：

```xml
  <ItemGroup>
    <EmbeddedResource Include="..\..\rules\clearance\wall.yaml" LogicalName="cadagent.clearance.wall.yaml" />
    <EmbeddedResource Include="..\..\rules\clearance\obstacle.yaml" LogicalName="cadagent.clearance.obstacle.yaml" />
    <EmbeddedResource Include="..\..\rules\clearance\luminaire.yaml" LogicalName="cadagent.clearance.luminaire.yaml" />
  </ItemGroup>
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --nologo -v q`
Expected: PASS（12 新例全绿；`LoadBuiltin` 三条种子可加载）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Core/Rules/ClearanceRuleLoader.cs src/CadAgent.Core/Lighting/LightingRuleLoader.cs rules/clearance src/CadAgent.Core/CadAgent.Core.csproj tests/CadAgent.Core.Tests/ClearanceRuleLoaderTests.cs
git commit -m "feat(rules): 净距/排布规则加载器与诚实标注内置种子"
```

### Task 3: ClearanceChecker（净距校核）

**Files:**
- Create: `src/CadAgent.Data/Semantic/ClearanceChecker.cs`
- Test: `tests/CadAgent.Data.Tests/ClearanceCheckerTests.cs`

**Interfaces:**
- Consumes: Task 1 的 `LuminairePoint`/`ClearanceViolation`/`ClearanceRule`；既有 `ObstacleItem`（`Bbox` 6 分量、`Class`、`Kind`、`GeometryAvailable`）。
- Produces: `ClearanceChecker.Check(LuminairePoint point, double halfSize, IReadOnlyList<ObstacleItem> obstacles, IReadOnlyList<LuminairePoint> others, IReadOnlyList<ClearanceRule> rules) → IReadOnlyList<ClearanceViolation>`
  - 语义：`gap = 距离 - halfSize`（点↔障碍取点到 bbox 的最近距离；点↔邻灯取中心距 − 2×halfSize）；`gap < rule.MinDistanceMm` → 违规；同一目标多规则命中只报 Required 最大的一条（最严）；`Class==Lighting` 的规则作用于 `others`，其余按 `rule.Class == obstacle.Class && (rule.Kind=="*" || OrdinalIgnoreCase 相等)` 匹配；`GeometryAvailable=false` 的障碍不参与测量（由调用方记入 `UnmeasurableObstacles` 披露）；无规则匹配 → 空列表。**`others` 由调用方保证不含当前点自身**（checker 不做自跳过——坐标重合的邻灯必须是零距离违规，禁假绿）。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/ClearanceCheckerTests.cs`：

```csharp
using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

public class ClearanceCheckerTests
{
    private static ObstacleItem Box(string handle, SemanticClass cls, string kind,
        double minX, double minY, double maxX, double maxY, bool geometry = true) =>
        new(handle, cls, kind, new[] { minX, minY, 0, maxX, maxY, 0 }, null,
            ObstacleSource.Native, "S0", geometry);

    private static ClearanceRule Rule(SemanticClass cls, double minMm, string kind = "*") =>
        new(cls, kind, minMm, "project-local", "slice-1-default", RuleForce.Recommended,
            "clr-" + cls, "测试", "pending-original");

    [Fact]
    public void Check_PointNearWall_ReportsGapMinusHalfSize()
    {
        var p = new LuminairePoint(1000, 1000, "LAMP", "0", false, true);
        var walls = new[] { Box("w1", SemanticClass.Wall, "wall", 1100, 0, 1200, 2000) };
        var v = ClearanceChecker.Check(p, 50, walls, Array.Empty<LuminairePoint>(),
            new[] { Rule(SemanticClass.Wall, 300) });
        Assert.Single(v);
        Assert.Equal("clr-Wall", v[0].RuleId);
        Assert.Equal(SemanticClass.Wall, v[0].TargetKind);
        Assert.Equal(100, v[0].Actual);      // 点到 bbox 边 100 − halfSize 50
        Assert.Equal(300, v[0].Required);
    }

    [Fact]
    public void Check_GapMeetsRequirement_NoViolation()
    {
        var p = new LuminairePoint(1000, 1000, "LAMP", "0", false, true);
        var walls = new[] { Box("w1", SemanticClass.Wall, "wall", 1400, 0, 1500, 2000) };
        Assert.Empty(ClearanceChecker.Check(p, 50, walls, Array.Empty<LuminairePoint>(),
            new[] { Rule(SemanticClass.Wall, 300) }));
    }

    [Fact]
    public void Check_PointInsideObstacleBbox_ReportsZeroGap()
    {
        var p = new LuminairePoint(1000, 1000, "LAMP", "0", false, true);
        var cols = new[] { Box("c1", SemanticClass.Column, "column", 900, 900, 1100, 1100) };
        var v = ClearanceChecker.Check(p, 0, cols, Array.Empty<LuminairePoint>(),
            new[] { Rule(SemanticClass.Column, 300) });
        Assert.Single(v);
        Assert.Equal(0, v[0].Actual);
    }

    [Fact]
    public void Check_NeighborLuminaire_UsesCenterDistanceMinusBothHalfSizes()
    {
        var p = new LuminairePoint(0, 0, "LAMP", "0", false, true);
        var others = new[] { new LuminairePoint(700, 0, "LAMP", "0", false, true) };
        var v = ClearanceChecker.Check(p, 50, Array.Empty<ObstacleItem>(), others,
            new[] { Rule(SemanticClass.Lighting, 600) });
        Assert.Single(v);
        Assert.Equal(600, v[0].Actual);      // 700 − 2×50
        Assert.Equal(SemanticClass.Lighting, v[0].TargetKind);
    }

    [Fact]
    public void Check_MultipleRulesSameTarget_ReportsStrictestOnly()
    {
        var p = new LuminairePoint(1000, 1000, "LAMP", "0", false, true);
        var walls = new[] { Box("w1", SemanticClass.Wall, "wall", 1100, 0, 1200, 2000) };
        var v = ClearanceChecker.Check(p, 0, walls, Array.Empty<LuminairePoint>(),
            new[] { Rule(SemanticClass.Wall, 100), Rule(SemanticClass.Wall, 300) });
        Assert.Single(v);
        Assert.Equal(300, v[0].Required);
    }

    [Fact]
    public void Check_KindMismatch_RuleNotApplied()
    {
        var p = new LuminairePoint(1000, 1000, "LAMP", "0", false, true);
        var walls = new[] { Box("w1", SemanticClass.Wall, "wall", 1100, 0, 1200, 2000) };
        Assert.Empty(ClearanceChecker.Check(p, 0, walls, Array.Empty<LuminairePoint>(),
            new[] { Rule(SemanticClass.Wall, 300, "partition") }));
    }

    [Fact]
    public void Check_GeometryUnavailableObstacle_IsSkippedNotTreatedAsClear()
    {
        var p = new LuminairePoint(1000, 1000, "LAMP", "0", false, true);
        var obs = new[] { new ObstacleItem("u1", SemanticClass.Wall, "wall", null, null,
            ObstacleSource.Native, "S0", false) };
        Assert.Empty(ClearanceChecker.Check(p, 0, obs, Array.Empty<LuminairePoint>(),
            new[] { Rule(SemanticClass.Wall, 300) }));
    }

    [Fact]
    public void Check_NoMatchingRule_ReturnsEmpty()
    {
        var p = new LuminairePoint(1000, 1000, "LAMP", "0", false, true);
        var walls = new[] { Box("w1", SemanticClass.Wall, "wall", 1100, 0, 1200, 2000) };
        Assert.Empty(ClearanceChecker.Check(p, 0, walls, Array.Empty<LuminairePoint>(),
            new[] { Rule(SemanticClass.Column, 300) }));
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q`
Expected: FAIL（CS0103 `ClearanceChecker` 未定义）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Data/Semantic/ClearanceChecker.cs`：

```csharp
using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>
/// 切片#1：净距校核（纯函数）。gap = 距离 − 灯具半边长 halfSize；gap &lt; 规则 MinDistanceMm 即违规。
/// 点↔障碍/墙：点到 ObstacleItem.Bbox（6 分量 [minX,minY,minZ,maxX,maxY,maxZ]）的最近距离；
/// 点↔邻灯：中心距 − 2×halfSize（Class==Lighting 的规则）。同一目标多规则命中只报 Required 最大者。
/// GeometryAvailable=false 的障碍不参与测量（存在但不可测，由调用方记入 UnmeasurableObstacles 披露，
/// 不得当作无障碍）。规则匹配：rule.Class==目标类别 且 (rule.Kind=="*" 或 OrdinalIgnoreCase 相等)。
/// </summary>
public static class ClearanceChecker
{
    public static IReadOnlyList<ClearanceViolation> Check(
        LuminairePoint point, double halfSize,
        IReadOnlyList<ObstacleItem> obstacles, IReadOnlyList<LuminairePoint> others,
        IReadOnlyList<ClearanceRule> rules)
    {
        var result = new List<ClearanceViolation>();
        foreach (var o in obstacles)
        {
            if (!o.GeometryAvailable || o.Bbox is null || o.Bbox.Length < 6) continue;
            double gap = DistanceToBbox(point.X, point.Y, o.Bbox) - halfSize;
            if (gap < 0) gap = 0;
            AppendStrictest(result, rules, o.Class, o.Kind, point.X, point.Y,
                NearestPointX(point.X, o.Bbox), NearestPointY(point.Y, o.Bbox), gap);
        }
        foreach (var other in others)
        {
            double gap = Math.Sqrt(Sq(other.X - point.X) + Sq(other.Y - point.Y)) - 2 * halfSize;
            if (gap < 0) gap = 0;
            AppendStrictest(result, rules, SemanticClass.Lighting, "*", point.X, point.Y, other.X, other.Y, gap);
        }
        return result;
    }

    private static void AppendStrictest(List<ClearanceViolation> into, IReadOnlyList<ClearanceRule> rules,
        SemanticClass cls, string kind, double x1, double y1, double x2, double y2, double gap)
    {
        ClearanceRule? strictest = null;
        foreach (var r in rules)
        {
            if (r.Class != cls) continue;
            if (!string.Equals(r.Kind, "*", StringComparison.Ordinal) &&
                !string.Equals(r.Kind, kind, StringComparison.OrdinalIgnoreCase)) continue;
            if (gap >= r.MinDistanceMm) continue;
            if (strictest is null || r.MinDistanceMm > strictest.MinDistanceMm) strictest = r;
        }
        if (strictest is null) return;
        into.Add(new ClearanceViolation(strictest.Id ?? strictest.Class.ToString(), x1, y1, x2, y2,
            gap, strictest.MinDistanceMm, cls));
    }

    private static double DistanceToBbox(double x, double y, double[] b)
    {
        double dx = Math.Max(Math.Max(b[0] - x, 0), x - b[3]);
        double dy = Math.Max(Math.Max(b[1] - y, 0), y - b[4]);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double NearestPointX(double x, double[] b) => Math.Clamp(x, b[0], b[3]);
    private static double NearestPointY(double y, double[] b) => Math.Clamp(y, b[1], b[4]);
    private static double Sq(double v) => v * v;
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q`
Expected: PASS（8 新例全绿）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Semantic/ClearanceChecker.cs tests/CadAgent.Data.Tests/ClearanceCheckerTests.cs
git commit -m "feat(semantic): 净距校核（点↔障碍/墙/邻灯，取最严规则）"
```

### Task 4: NudgeSolver（确定性微调）

**Files:**
- Create: `src/CadAgent.Data/Semantic/NudgeSolver.cs`
- Test: `tests/CadAgent.Data.Tests/NudgeSolverTests.cs`

**Interfaces:**
- Consumes: Task 1 的 `LuminairePoint`/`NudgeAudit`/`ClearanceViolation`；Task 3 的 `ClearanceChecker.Check`。
- Produces:
  - `NudgeResult(LuminairePoint Point, NudgeAudit? Audit, IReadOnlyList<ClearanceViolation> Remaining)`
  - `NudgeSolver.TrySolve(LuminairePoint point, double halfSize, double spacing, IReadOnlyList<ObstacleItem> obstacles, IReadOnlyList<LuminairePoint> others, IReadOnlyList<ClearanceRule> rules) → NudgeResult`
  - 算法（逐字钉死）：步长 `StepMm=100`；上限 `radiusCap = floor(spacing/2/100)*100`；枚举**步长主序、方向次序** `(offset,+X)→(offset,−X)→(offset,+Y)→(offset,−Y)`，offset=100,200,…,radiusCap；取**首个** `ClearanceChecker.Check` 返回空列表的候选；全部不合规→原位返回 + `Audit=null` + 原位违规列表。

**测试用例几何已逐条手算验证**（实现者若发现断言与算法不一致，先复核几何再改测试，不得放宽断言）：

| 用例 | 构造 | 期望 |
|---|---|---|
| 四向皆合规 | 障碍方框 (950,950)-(1050,1050)、规则 Wall/20；点 (1000,1000) 在框内 gap=0 | 步 1 **+X**（四向 gap 均 50，+X 优先） |
| −X 先于 +Y | 方框 (950,950)-(1200,1050)、Wall/20 | 步 1 **−X**（+X 仍在框内） |
| +Y 先于 −Y | 方框 (800,950)-(1200,1050)、Wall/20 | 步 1 **+Y**（±X 仍在框内） |
| 步长主序 | 左墙 (0,0)-(800,900) Wall/250 + 邻灯 (1050,1000) Lighting/100 | 步 1 **+Y**（+X 步1 被邻灯挡、+X 步2 才合规——方向主序会选 +X 步2） |
| 半径上限穷尽 | 四面墙距 200、Wall/300、spacing=1500（上限 700） | `Audit=null`、原位、Remaining 非空 |
| 已合规 | 无障碍 | 无审计、未动、Remaining 空 |

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/NudgeSolverTests.cs`：

```csharp
using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

public class NudgeSolverTests
{
    private static ObstacleItem Box(string handle, SemanticClass cls,
        double minX, double minY, double maxX, double maxY) =>
        new(handle, cls, "any", new[] { minX, minY, 0, maxX, maxY, 0 }, null,
            ObstacleSource.Native, "S0", true);

    private static ClearanceRule Rule(SemanticClass cls, double minMm) =>
        new(cls, "*", minMm, "project-local", "slice-1-default", RuleForce.Recommended,
            "clr-" + cls, "测试", "pending-original");

    private static LuminairePoint At(double x, double y) =>
        new(x, y, "LAMP", "0", false, true);

    [Fact]
    public void TrySolve_AllDirectionsCompliant_PicksPlusXAtStepOne()
    {
        var obs = new[] { Box("c", SemanticClass.Wall, 950, 950, 1050, 1050) };
        var r = NudgeSolver.TrySolve(At(1000, 1000), 0, 3000, obs,
            Array.Empty<LuminairePoint>(), new[] { Rule(SemanticClass.Wall, 20) });
        Assert.Equal(1100, r.Point.X);
        Assert.Equal(1000, r.Point.Y);
        Assert.True(r.Point.Nudged);
        Assert.Equal(1, r.Audit!.StepIndex);
        Assert.Equal("+X", r.Audit.Direction);
        Assert.Equal(1000, r.Audit.FromX);
        Assert.Equal(1100, r.Audit.ToX);
        Assert.Empty(r.Remaining);
    }

    [Fact]
    public void TrySolve_PlusXBlocked_PicksMinusXBeforePlusY()
    {
        var obs = new[] { Box("c", SemanticClass.Wall, 950, 950, 1200, 1050) };
        var r = NudgeSolver.TrySolve(At(1000, 1000), 0, 3000, obs,
            Array.Empty<LuminairePoint>(), new[] { Rule(SemanticClass.Wall, 20) });
        Assert.Equal("-X", r.Audit!.Direction);
        Assert.Equal(900, r.Point.X);
        Assert.Equal(1, r.Audit.StepIndex);
    }

    [Fact]
    public void TrySolve_BothXBlocked_PicksPlusYBeforeMinusY()
    {
        var obs = new[] { Box("c", SemanticClass.Wall, 800, 950, 1200, 1050) };
        var r = NudgeSolver.TrySolve(At(1000, 1000), 0, 3000, obs,
            Array.Empty<LuminairePoint>(), new[] { Rule(SemanticClass.Wall, 20) });
        Assert.Equal("+Y", r.Audit!.Direction);
        Assert.Equal(1100, r.Point.Y);
        Assert.Equal(1000, r.Point.X);
    }

    [Fact]
    public void TrySolve_StepMajorOrder_StepOnePlusYBeatsStepTwoPlusX()
    {
        var obs = new[] { Box("w", SemanticClass.Wall, 0, 0, 800, 900) };
        var others = new[] { At(1050, 1000) };
        var rules = new[] { Rule(SemanticClass.Wall, 250), Rule(SemanticClass.Lighting, 100) };
        var r = NudgeSolver.TrySolve(At(1000, 1000), 0, 3000, obs, others, rules);
        Assert.Equal("+Y", r.Audit!.Direction);
        Assert.Equal(1, r.Audit.StepIndex);
        Assert.Equal(1000, r.Point.X);
        Assert.Equal(1100, r.Point.Y);
    }

    [Fact]
    public void TrySolve_NoSolutionWithinRadiusCap_ReturnsOriginalWithRemaining()
    {
        var obs = new[]
        {
            Box("l", SemanticClass.Wall, 0, 0, 800, 2000),
            Box("r", SemanticClass.Wall, 1200, 0, 2000, 2000),
            Box("t", SemanticClass.Wall, 0, 1200, 2000, 2000),
            Box("b", SemanticClass.Wall, 0, 0, 2000, 800),
        };
        var r = NudgeSolver.TrySolve(At(1000, 1000), 0, 1500, obs,
            Array.Empty<LuminairePoint>(), new[] { Rule(SemanticClass.Wall, 300) });
        Assert.Null(r.Audit);
        Assert.False(r.Point.Nudged);
        Assert.Equal(1000, r.Point.X);
        Assert.Equal(1000, r.Point.Y);
        Assert.NotEmpty(r.Remaining);
    }

    [Fact]
    public void TrySolve_AlreadyCompliant_ReturnsOriginalWithoutAudit()
    {
        var r = NudgeSolver.TrySolve(At(1000, 1000), 0, 3000,
            Array.Empty<ObstacleItem>(), Array.Empty<LuminairePoint>(),
            new[] { Rule(SemanticClass.Wall, 300) });
        Assert.Null(r.Audit);
        Assert.False(r.Point.Nudged);
        Assert.Empty(r.Remaining);
    }

    [Fact]
    public void TrySolve_SameInputTwice_ProducesIdenticalResult()
    {
        var obs = new[] { Box("c", SemanticClass.Wall, 950, 950, 1050, 1050) };
        var rules = new[] { Rule(SemanticClass.Wall, 20) };
        var a = NudgeSolver.TrySolve(At(1000, 1000), 0, 3000, obs, Array.Empty<LuminairePoint>(), rules);
        var b = NudgeSolver.TrySolve(At(1000, 1000), 0, 3000, obs, Array.Empty<LuminairePoint>(), rules);
        Assert.Equal(a.Point, b.Point);
        Assert.Equal(a.Audit, b.Audit);
        Assert.Equal(a.Remaining.Count, b.Remaining.Count);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q`
Expected: FAIL（CS0103 `NudgeSolver`/`NudgeResult` 未定义）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Data/Semantic/NudgeSolver.cs`：

```csharp
using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>微调结果：解算后的点（未动则 Nudged=false）、审计（未动为 null）、未解冲突。</summary>
public sealed record NudgeResult(LuminairePoint Point, NudgeAudit? Audit,
    IReadOnlyList<ClearanceViolation> Remaining);

/// <summary>
/// 切片#1：净距冲突确定性微调（spec D1-5）。四要素钉死：步长 100mm、步长主序的方向次序
/// (+X→−X→+Y→−Y)、半径上限 floor(spacing/2/100)*100、首个合规解。穷尽→原位+未解违规
/// （不扩大半径、不静默挪出规则）。纯函数：同输入同输出。
/// </summary>
public static class NudgeSolver
{
    public const double StepMm = 100;

    private static readonly (string Name, double Dx, double Dy)[] Directions =
    {
        ("+X", 1, 0), ("-X", -1, 0), ("+Y", 0, 1), ("-Y", 0, -1),
    };

    public static NudgeResult TrySolve(LuminairePoint point, double halfSize, double spacing,
        IReadOnlyList<ObstacleItem> obstacles, IReadOnlyList<LuminairePoint> others,
        IReadOnlyList<ClearanceRule> rules)
    {
        var initial = ClearanceChecker.Check(point, halfSize, obstacles, others, rules);
        if (initial.Count == 0)
            return new NudgeResult(point, null, initial);

        double cap = Math.Floor(spacing / 2 / StepMm) * StepMm;
        for (double offset = StepMm; offset <= cap + 1e-9; offset += StepMm)
        {
            int stepIndex = (int)Math.Round(offset / StepMm);
            foreach (var (name, dx, dy) in Directions)
            {
                var candidate = point with
                {
                    X = point.X + dx * offset,
                    Y = point.Y + dy * offset,
                    Nudged = true,
                };
                if (ClearanceChecker.Check(candidate, halfSize, obstacles, others, rules).Count != 0)
                    continue;
                var audit = new NudgeAudit(point.X, point.Y, candidate.X, candidate.Y,
                    stepIndex, name, initial[0].RuleId);
                return new NudgeResult(candidate, audit, Array.Empty<ClearanceViolation>());
            }
        }
        return new NudgeResult(point, null, initial);
    }
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q`
Expected: PASS（7 新例全绿）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Semantic/NudgeSolver.cs tests/CadAgent.Data.Tests/NudgeSolverTests.cs
git commit -m "feat(semantic): 净距冲突确定性微调（步长主序/上限 spacing/2/首个合规解）"
```

### Task 5: LightingPlanner（房间→提案装配）

**Files:**
- Create: `src/CadAgent.Data/Semantic/LightingPlanner.cs`
- Test: `tests/CadAgent.Data.Tests/LightingPlannerTests.cs`

**Interfaces:**
- Consumes: Task 1 的 `LightingProposal`/`GridRule`/`GridSpec`/`LuminairePoint`/`NudgeAudit`/`ClearanceViolation`/`ProposalStatus`；Task 2 的 `ClearanceRule` 列表；Task 3 `ClearanceChecker.Check`；Task 4 `NudgeSolver.TrySolve`；既有 `RoomCandidate`/`ObstacleItem`。
- Produces:
  - `PlanResult(LightingProposal? Proposal, string? SkipReason)`
  - `LightingPlanner.Plan(RoomCandidate room, IReadOnlyList<ObstacleItem> obstacles, IReadOnlyList<GridRule> gridRules, IReadOnlyList<ClearanceRule> clearanceRules, string sourceHash, double blockHalfSize) → PlanResult`
  - 语义：房间不合格（`!Confirmed`/`Rejected`/`Flags` 含 `Assumed` 或 `Rotated`/`InscribeRect is null`/宽或深 ≤0）→ `Proposal=null`+SkipReason；网格规则匹配（`ScopeRooms` 空=全部；非空须含 `room.Name`，OrdinalIgnoreCase）——无匹配→不提案「无匹配排布规则」；多条匹配→取 `ScopeRooms` 非空者为窄，仍并列→不提案「排布规则并列」；行列公式与 `layout-lighting` 逐字一致（起点 `rect.X+edgeOffsetMm`、步长 `SpacingMm`、`< rect.X+rect.Width` 计列）；`cols==0||rows==0` → 不提案「区域小于间距」；`blockHalfSize<0` → 不提案（不猜）；点位按行主序（y 外层、x 内层）逐点：先 `Check`，有冲突则 `TrySolve`（`others`=已放置点，不含当前点）；`GeometryAvailable=false` 的障碍记入 `UnmeasurableObstacles`；`blockHalfSize==0` → 全部点 `SizeKnown=false` 并在 `RuleRef` 追加「净距按灯具中心计算（块几何不可得）」披露串。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/LightingPlannerTests.cs`：

```csharp
using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

public class LightingPlannerTests
{
    private static RoomCandidate Room(
        string id = "room-1", string? name = "商铺", bool confirmed = true, bool rejected = false,
        RoomCandidateFlags flags = RoomCandidateFlags.None, InscribeRect? rect = null) =>
        new(id, name, "S0", new[] { 0d, 0, 6000, 0, 6000, 6000, 0, 6000 },
            rect ?? new InscribeRect(0, 0, 6000, 6000), 36, 0.75, Provenance.GeometryInference,
            Array.Empty<string>(), flags, "poly-hash", confirmed, confirmed ? "Fake-msn" : null,
            confirmed ? DateTimeOffset.Parse("2026-12-13T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture) : null,
            rejected);

    private static GridRule Grid(double spacing = 3000, string block = "LAMP",
        IReadOnlyList<string>? rooms = null) =>
        new(new Rule("grid-default",
                new RuleSource("project-local", "slice-1-default", "测试网格", "pending-original"),
                "", RuleForce.Recommended, RuleSeverity.Low, new RuleScope(), new CheckSpec("lighting-grid", new()),
                ""),
            spacing, block, "0", spacing / 2, null, rooms ?? Array.Empty<string>());

    private static readonly ClearanceRule Wall300 =
        new(SemanticClass.Wall, "*", 300, "project-local", "slice-1-default", RuleForce.Recommended,
            "clr-Wall", "测试", "pending-original");

    [Fact]
    public void Plan_ConfirmedRectRoom_ProducesGridMatchingLayoutLightingFormula()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid() }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.NotNull(r.Proposal);
        var p = r.Proposal!;
        Assert.Equal("room-1", p.RoomId);
        Assert.Equal("S0", p.SheetId);
        Assert.Equal(2, p.Grid.Cols);          // 0+1500, 4500 < 6000
        Assert.Equal(2, p.Grid.Rows);
        Assert.Equal(4, p.Points.Count);
        Assert.Equal(1500, p.Points[0].X);
        Assert.Equal(1500, p.Points[0].Y);
        Assert.Equal(4500, p.Points[1].X);      // 行主序：x 内层
        Assert.Equal("LAMP", p.Points[0].Block);
        Assert.False(p.Points[0].SizeKnown);    // blockHalfSize=0 → 未知
        Assert.Equal(ProposalStatus.Proposed, p.Status);
        Assert.Equal("hash-1", p.SourceHash);
        Assert.Contains("净距按灯具中心计算", p.RuleRef);
    }

    [Fact]
    public void Plan_UnconfirmedRoom_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(confirmed: false), Array.Empty<ObstacleItem>(),
            new[] { Grid() }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.Null(r.Proposal);
        Assert.Contains("未确认", r.SkipReason!);
    }

    [Fact]
    public void Plan_RejectedRoom_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(rejected: true), Array.Empty<ObstacleItem>(),
            new[] { Grid() }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.Null(r.Proposal);
        Assert.Contains("已驳回", r.SkipReason!);
    }

    [Fact]
    public void Plan_AssumedRoom_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(flags: RoomCandidateFlags.Assumed), Array.Empty<ObstacleItem>(),
            new[] { Grid() }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.Null(r.Proposal);
        Assert.Contains("Assumed", r.SkipReason!);
    }

    [Fact]
    public void Plan_RotatedRoomWithoutInscribeRect_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(flags: RoomCandidateFlags.Rotated, rect: null),
            Array.Empty<ObstacleItem>(), new[] { Grid() }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.Null(r.Proposal);
        Assert.Contains("内接矩形", r.SkipReason!);
    }

    [Fact]
    public void Plan_NoMatchingGridRule_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid(rooms: new[] { "办公室" }) }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.Null(r.Proposal);
        Assert.Contains("无匹配排布规则", r.SkipReason!);
    }

    [Fact]
    public void Plan_TiedGridRules_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid(), Grid(spacing: 2500) }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.Null(r.Proposal);
        Assert.Contains("并列", r.SkipReason!);
    }

    [Fact]
    public void Plan_ScopeRoomsRuleBeatsWildcard()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid(spacing: 4000), Grid(spacing: 2500, rooms: new[] { "商铺" }) },
            Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.NotNull(r.Proposal);
        Assert.Equal(2500, r.Proposal!.Grid.Spacing);
    }

    [Fact]
    public void Plan_SpacingLargerThanRoom_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid(spacing: 12000) }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.Null(r.Proposal);
        Assert.Contains("区域小于间距", r.SkipReason!);
    }

    [Fact]
    public void Plan_ConflictingPoint_IsNudgedAndAudited()
    {
        var wall = new ObstacleItem("w1", SemanticClass.Wall, "any",
            new[] { 0d, 0, 0, 1300, 6000, 0 }, null, ObstacleSource.Native, "S0", true);
        var r = LightingPlanner.Plan(Room(), new[] { wall },
            new[] { Grid() }, new[] { Wall300 }, "hash-1", 0);
        Assert.NotNull(r.Proposal);
        var p = r.Proposal!;
        Assert.NotEmpty(p.Nudges);
        Assert.Contains(p.Nudges, n => n.Direction == "+X" && n.StepIndex == 1);
        Assert.Contains(p.Points, pt => pt.Nudged);
    }

    [Fact]
    public void Plan_UnmeasurableObstacle_IsDisclosedNotIgnored()
    {
        var u = new ObstacleItem("u1", SemanticClass.Wall, "any", null, null,
            ObstacleSource.Native, "S0", false);
        var r = LightingPlanner.Plan(Room(), new[] { u },
            new[] { Grid() }, new[] { Wall300 }, "hash-1", 0);
        Assert.NotNull(r.Proposal);
        Assert.Equal(new[] { "u1" }, r.Proposal!.UnmeasurableObstacles);
    }

    [Fact]
    public void Plan_NegativeHalfSize_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid() }, Array.Empty<ClearanceRule>(), "hash-1", -1);
        Assert.Null(r.Proposal);
        Assert.Contains("halfSize", r.SkipReason!);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q`
Expected: FAIL（CS0103 `LightingPlanner`/`PlanResult` 未定义）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Data/Semantic/LightingPlanner.cs`：

```csharp
using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>规划结果：提案或跳过原因（不猜——缺规则/不合格房间只披露原因，不造提案）。</summary>
public sealed record PlanResult(LightingProposal? Proposal, string? SkipReason);

/// <summary>
/// 切片#1：房间→布灯提案装配（纯函数）。房间必须已确认且有内接矩形；排布规则必须唯一匹配；
/// 行列公式与 layout-lighting 逐字一致；点位行主序逐点净距校核+确定性微调；
/// GeometryAvailable=false 的障碍记入 UnmeasurableObstacles 披露（不得当无障碍）。
/// </summary>
public static class LightingPlanner
{
    public static PlanResult Plan(RoomCandidate room, IReadOnlyList<ObstacleItem> obstacles,
        IReadOnlyList<GridRule> gridRules, IReadOnlyList<ClearanceRule> clearanceRules,
        string sourceHash, double blockHalfSize)
    {
        if (room.Rejected) return Skip("房间已驳回");
        if (!room.Confirmed) return Skip("房间未确认");
        if ((room.Flags & RoomCandidateFlags.Assumed) != 0) return Skip("房间标记 Assumed（无闭合墙环，禁止自动布灯）");
        if ((room.Flags & RoomCandidateFlags.Rotated) != 0 || room.InscribeRect is null)
            return Skip("房间无内接矩形（旋转/退化，禁止自动布灯）");
        var rect = room.InscribeRect;
        if (rect.Width <= 0 || rect.Depth <= 0) return Skip("内接矩形退化（宽或深 ≤ 0）");
        if (blockHalfSize < 0) return Skip("blockHalfSize 不能为负");

        var matched = gridRules.Where(g => Matches(g, room)).ToList();
        if (matched.Count == 0) return Skip("无匹配排布规则（scopeRooms 不含该房间名）");
        var narrow = matched.Where(g => g.ScopeRooms.Count > 0).ToList();
        if (narrow.Count == 1) matched = narrow;
        else if (narrow.Count > 1) return Skip("排布规则并列（多条 scopeRooms 规则同时命中）");
        else if (matched.Count > 1) return Skip("排布规则并列（多条通配规则同时命中）");
        var grid = matched[0];

        int cols = 0, rows = 0;
        for (double px = rect.X + grid.EdgeOffsetMm; px < rect.X + rect.Width; px += grid.SpacingMm) cols++;
        for (double py = rect.Y + grid.EdgeOffsetMm; py < rect.Y + rect.Depth; py += grid.SpacingMm) rows++;
        if (cols == 0 || rows == 0) return Skip("区域小于间距，无可用点位");

        bool sizeKnown = blockHalfSize > 0;
        var unmeasurable = obstacles.Where(o => !o.GeometryAvailable || o.Bbox is null || o.Bbox.Length < 6)
            .Select(o => o.Handle).OrderBy(h => h, StringComparer.Ordinal).ToList();

        var points = new List<LuminairePoint>();
        var nudges = new List<NudgeAudit>();
        var remaining = new List<ClearanceViolation>();
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                double x = rect.X + grid.EdgeOffsetMm + c * grid.SpacingMm;
                double y = rect.Y + grid.EdgeOffsetMm + r * grid.SpacingMm;
                var p = new LuminairePoint(x, y, grid.Block, grid.Layer, false, sizeKnown);
                var solved = NudgeSolver.TrySolve(p, blockHalfSize, grid.SpacingMm,
                    obstacles, points, clearanceRules);
                points.Add(solved.Point);
                if (solved.Audit is not null) nudges.Add(solved.Audit);
                remaining.AddRange(solved.Remaining);
            }
        }

        string ruleRef = grid.Base.Id;
        if (!sizeKnown) ruleRef += "；净距按灯具中心计算（块几何不可得）";
        var proposal = new LightingProposal(room.Id, room.SheetId ?? "",
            new GridSpec(rows, cols, grid.SpacingMm, rect.X + grid.EdgeOffsetMm, rect.Y + grid.EdgeOffsetMm),
            points, ruleRef, remaining, nudges, ProposalStatus.Proposed, sourceHash,
            null, null, null, unmeasurable);
        return new PlanResult(proposal, null);
    }

    private static bool Matches(GridRule g, RoomCandidate room)
    {
        if (g.ScopeRooms.Count == 0) return true;
        return room.Name is not null &&
               g.ScopeRooms.Any(n => string.Equals(n, room.Name, StringComparison.OrdinalIgnoreCase));
    }

    private static PlanResult Skip(string reason) => new(null, reason);
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q`
Expected: PASS（12 新例全绿）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Semantic/LightingPlanner.cs tests/CadAgent.Data.Tests/LightingPlannerTests.cs
git commit -m "feat(semantic): 房间布灯提案装配（规则唯一匹配/网格公式/逐点校核微调）"
```

### Task 6: 提案存储（原子写 + 源哈希）

**Files:**
- Create: `src/CadAgent.Core/Lighting/LightingProposalStore.cs`
- Test: `tests/CadAgent.Core.Tests/LightingProposalStoreTests.cs`

**Interfaces:**
- Consumes: Task 1 的 `LightingProposal`；既有 `RoomCandidate`/`ObstacleItem`（只读取值）。
- Produces:
  - `LightingProposalStore.Load(string path) → List<LightingProposal>`（文件不存在→空列表；JSON 损坏→抛 `JsonException`/`InvalidDataException`，由 CLI 走 `LoadOrReject` 留痕，不静默当空）
  - `LightingProposalStore.Save(string path, IEnumerable<LightingProposal> proposals)`（tmp `path+"."+Guid+"` .tmp` + `File.Move(overwrite)`；失败清理 tmp）
  - `LightingProposalStore.ComputeSourceHash(RoomCandidate room, IReadOnlyList<ObstacleItem> obstacles) → string`（SHA-256 over `room.Id|room.PolygonHash` + 排序后每个障碍 `Handle|Bbox 六分量`；小写 hex）

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Core.Tests/LightingProposalStoreTests.cs`：

```csharp
using System.Text.Json;
using CadAgent.Core;

namespace CadAgent.Core.Tests;

public class LightingProposalStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lighting-store-" + Guid.NewGuid().ToString("N"));

    public LightingProposalStoreTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static LightingProposal Proposal(string roomId = "room-1", ProposalStatus status = ProposalStatus.Proposed) =>
        new(roomId, "S0", new GridSpec(1, 1, 3000, 1500, 1500),
            new[] { new LuminairePoint(1500, 1500, "LAMP", "0", false, false) },
            "grid-default", Array.Empty<ClearanceViolation>(), Array.Empty<NudgeAudit>(),
            status, "hash-1");

    [Fact]
    public void SaveThenLoad_RoundTripPreservesProposal()
    {
        string path = Path.Combine(_dir, "proposals.json");
        LightingProposalStore.Save(path, new[] { Proposal() });
        var back = LightingProposalStore.Load(path);
        Assert.Single(back);
        Assert.Equal("room-1", back[0].RoomId);
        Assert.Equal(1500, back[0].Points[0].X);
        Assert.Equal(ProposalStatus.Proposed, back[0].Status);
        Assert.Equal("hash-1", back[0].SourceHash);
    }

    [Fact]
    public void Save_LeavesNoTmpFileBehind()
    {
        string path = Path.Combine(_dir, "proposals.json");
        LightingProposalStore.Save(path, new[] { Proposal() });
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Save_OverwritesExistingFileWithNewContent()
    {
        string path = Path.Combine(_dir, "proposals.json");
        LightingProposalStore.Save(path, new[] { Proposal("room-1") });
        LightingProposalStore.Save(path, new[] { Proposal("room-2", ProposalStatus.Confirmed) });
        var back = LightingProposalStore.Load(path);
        Assert.Single(back);
        Assert.Equal("room-2", back[0].RoomId);
        Assert.Equal(ProposalStatus.Confirmed, back[0].Status);
    }

    [Fact]
    public void Load_MissingFile_ReturnsEmptyList()
    {
        Assert.Empty(LightingProposalStore.Load(Path.Combine(_dir, "nope.json")));
    }

    [Fact]
    public void Load_CorruptJson_ThrowsInsteadOfSilentlyEmpty()
    {
        string path = Path.Combine(_dir, "proposals.json");
        File.WriteAllText(path, "{ this is not json");
        Assert.ThrowsAny<Exception>(() => LightingProposalStore.Load(path));
    }

    [Fact]
    public void ComputeSourceHash_SameInputs_StableAndOrderIndependent()
    {
        var room = new RoomCandidate("room-1", "商铺", "S0", new[] { 0d, 0, 1, 0, 1, 1, 0, 1 },
            new InscribeRect(0, 0, 1000, 1000), 1, 0.75, Provenance.GeometryInference,
            Array.Empty<string>(), RoomCandidateFlags.None, "poly-hash", true, "Fake-msn", null);
        var a = new ObstacleItem("o1", SemanticClass.Wall, "any", new[] { 0d, 0, 0, 1, 1, 0 }, null,
            ObstacleSource.Native, "S0", true);
        var b = new ObstacleItem("o2", SemanticClass.Column, "any", new[] { 2d, 2, 0, 3, 3, 0 }, null,
            ObstacleSource.Native, "S0", true);
        string h1 = LightingProposalStore.ComputeSourceHash(room, new[] { a, b });
        string h2 = LightingProposalStore.ComputeSourceHash(room, new[] { b, a });
        Assert.Equal(h1, h2);
        Assert.Equal(64, h1.Length);
    }

    [Fact]
    public void ComputeSourceHash_ChangedObstacleBbox_ChangesHash()
    {
        var room = new RoomCandidate("room-1", "商铺", "S0", new[] { 0d, 0, 1, 0, 1, 1, 0, 1 },
            new InscribeRect(0, 0, 1000, 1000), 1, 0.75, Provenance.GeometryInference,
            Array.Empty<string>(), RoomCandidateFlags.None, "poly-hash", true, "Fake-msn", null);
        var a = new ObstacleItem("o1", SemanticClass.Wall, "any", new[] { 0d, 0, 0, 1, 1, 0 }, null,
            ObstacleSource.Native, "S0", true);
        var a2 = new ObstacleItem("o1", SemanticClass.Wall, "any", new[] { 0d, 0, 0, 2, 2, 0 }, null,
            ObstacleSource.Native, "S0", true);
        Assert.NotEqual(
            LightingProposalStore.ComputeSourceHash(room, new[] { a }),
            LightingProposalStore.ComputeSourceHash(room, new[] { a2 }));
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --nologo -v q`
Expected: FAIL（CS0103 `LightingProposalStore` 未定义）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Core/Lighting/LightingProposalStore.cs`：

```csharp
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CadAgent.Core;

/// <summary>
/// 切片#1：提案存储。原子写（tmp+GUID+Move，覆盖既有文件；失败清理 tmp）；
/// Load 不吞损坏（抛异常由 CLI LoadOrReject 留痕拒绝，不静默当空）；源哈希覆盖
/// 房间 Id|PolygonHash 与排序后的障碍 Handle|Bbox（stale 判据）。
/// </summary>
public static class LightingProposalStore
{
    public static List<LightingProposal> Load(string path)
    {
        if (!File.Exists(path)) return new List<LightingProposal>();
        string json = File.ReadAllText(path);
        return JsonSerializer.Deserialize<List<LightingProposal>>(json)
               ?? throw new InvalidDataException($"提案文件为空或无法解析: {path}");
    }

    public static void Save(string path, IEnumerable<LightingProposal> proposals)
    {
        string dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(proposals.ToList()));
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            throw;
        }
    }

    public static string ComputeSourceHash(RoomCandidate room, IReadOnlyList<ObstacleItem> obstacles)
    {
        var sb = new StringBuilder();
        sb.Append(room.Id).Append('|').Append(room.PolygonHash).Append('\n');
        foreach (var o in obstacles.OrderBy(o => o.Handle, StringComparer.Ordinal))
        {
            sb.Append(o.Handle).Append('|');
            if (o.Bbox is { Length: > 0 })
                foreach (double v in o.Bbox)
                    sb.Append(v.ToString("R", CultureInfo.InvariantCulture)).Append(',');
            sb.Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --nologo -v q`
Expected: PASS（7 新例全绿）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Core/Lighting/LightingProposalStore.cs tests/CadAgent.Core.Tests/LightingProposalStoreTests.cs
git commit -m "feat(core): 布灯提案原子存储与源哈希"
```

### Task 7: CLI propose + proposals（提案生成与只读列表）

**Files:**
- Create: `src/CadAgent.Cli/CommandRouter.Lighting.cs`
- Modify: `src/CadAgent.Cli/CommandRouter.cs`（`case "building":` 之后加一行 `case "lighting":`）
- Test: `tests/CadAgent.Cli.Tests/LightingProposeCliTests.cs`

**Interfaces:**
- Consumes: Task 2 `LightingRuleLoader.LoadGridRules`/`ClearanceRuleLoader.LoadBuiltin`+`LoadDirectory`；Task 5 `LightingPlanner.Plan`；Task 6 `LightingProposalStore.Load/Save/ComputeSourceHash`；既有 `SemanticOverlay.Load/Save`、`LoadOrReject`、`OpenAudit`、`Identity`、`GetOption`、`SemanticJsonOpts`、`AuditEntry`。
- Produces（本任务只落 propose/proposals；confirm/write 由 Task 8/9 追加到同一 partial 的 switch）：
  - `internal static string LightingProposalPath(string agentDir)` = `Path.Combine(agentDir, "lighting-proposals.json")`
  - `private static int Lighting(string[] args, string[] positional, string agentDir, string session, TextWriter stdout, TextWriter stderr)`（子命令 propose|proposals，其余返回未知子命令 exit 1）
  - CLI 语义：`lighting propose [--room <id>] [--rules <dir>] [--half-size <mm>]`——默认规则目录 `agentDir/rules`；净距规则＝内置种子 + 规则目录里的 clearance 文件；`--half-size` 缺省 0（SizeKnown=false 并披露，不猜块几何）；**未传 `--room` 时整体替换提案，传了则只替换该房间、保留其他房间既有提案**；先 Save 后记 `lighting-proposed`；有提案 exit 0、无提案 exit 2；跳过原因逐条 stdout `skip\t<roomId>\t<reason>`。`lighting proposals [--json]` 只读（成功不写审计；文件损坏→`intake-rejected` 留痕 + exit 1）。

**规格偏差说明**：spec §4「灯具占位优先取块定义 bbox」在 #1 落地为显式 `--half-size` 操作员输入（缺省未知+披露）；块定义 bbox 自动提取留后续（避免在无真块语料下自造几何口径）。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Cli.Tests/LightingProposeCliTests.cs`：

```csharp
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Cli;
using CadAgent.Core.Audit;

namespace CadAgent.Cli.Tests;

/// <summary>切片#1 T7：lighting propose/proposals。夹具直接预置 semantic.json（已确认房间+障碍）
/// 与 agentDir/rules/grid.yaml；审计经 SqliteAuditStore.ReadAll 读回。</summary>
public class LightingProposeCliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lighting-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string _agentDir;

    public LightingProposeCliTests()
    {
        _agentDir = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(Path.Combine(_agentDir, "rules"));
        File.WriteAllText(Path.Combine(_agentDir, "rules", "grid.yaml"), @"
id: grid-default
source:
  standard: project-local
  clause: slice-1-default
  excerpt: 测试网格规则
  verification: pending-original
force: recommended
severity: low
check:
  type: lighting-grid
  params:
    spacingMm: 3000
    block: LAMP
");
        SeedOverlay();
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static RoomCandidate Room(string id, bool confirmed) =>
        new(id, "商铺", "S0", new[] { 0d, 0, 6000, 0, 6000, 6000, 0, 6000 },
            new InscribeRect(0, 0, 6000, 6000), 36, 0.75, Provenance.GeometryInference,
            Array.Empty<string>(), RoomCandidateFlags.None, "poly-" + id, confirmed,
            confirmed ? "Fake-msn" : null, confirmed ? DateTimeOffset.UtcNow : null);

    private void SeedOverlay()
    {
        var overlay = new SemanticOverlay();
        overlay.UpsertRoomCandidate(Room("room-1", confirmed: true));
        overlay.UpsertObstacle(new ObstacleItem("w1", SemanticClass.Wall, "any",
            new[] { 0d, 0, 0, 1300, 6000, 0 }, null, ObstacleSource.Native, "S0", true));
        overlay.Save(Path.Combine(_agentDir, "semantic.json"));
    }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.Append("--project").Append(_dir).ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    private List<string> Kinds() =>
        new SqliteAuditStore(Path.Combine(_agentDir, "audit.db")).ReadAll().Select(r => r.Entry.Kind).ToList();

    [Fact]
    public void Propose_ConfirmedRoom_WritesProposalThenAudit()
    {
        var (code, stdout, _) = Run("lighting", "propose");
        Assert.Equal(0, code);
        string path = Path.Combine(_agentDir, "lighting-proposals.json");
        Assert.True(File.Exists(path));
        var rows = JsonSerializer.Deserialize<List<LightingProposal>>(File.ReadAllText(path))!;
        Assert.Single(rows);
        Assert.Equal("room-1", rows[0].RoomId);
        Assert.Equal(ProposalStatus.Proposed, rows[0].Status);
        Assert.Equal(4, rows[0].Points.Count);
        Assert.Contains("净距按灯具中心计算", rows[0].RuleRef);
        Assert.Contains("\"proposed\":1", stdout.Replace(" ", ""));
        Assert.Contains("lighting-proposed", Kinds());
    }

    [Fact]
    public void Propose_ConflictingPoint_RecordsNudge()
    {
        Run("lighting", "propose");
        var rows = JsonSerializer.Deserialize<List<LightingProposal>>(
            File.ReadAllText(Path.Combine(_agentDir, "lighting-proposals.json")))!;
        Assert.NotEmpty(rows[0].Nudges);
        Assert.Contains(rows[0].Nudges, n => n.Direction == "+X" && n.StepIndex == 1);
    }

    [Fact]
    public void Propose_NoConfirmedRooms_ExitsTwoWithSkipDisclosure()
    {
        var overlay = new SemanticOverlay();
        overlay.UpsertRoomCandidate(Room("room-x", confirmed: false));
        overlay.Save(Path.Combine(_agentDir, "semantic.json"));
        var (code, stdout, _) = Run("lighting", "propose");
        Assert.Equal(2, code);
        Assert.Contains("skip", stdout);
        Assert.Contains("room-x", stdout);
        Assert.Contains("未确认", stdout);
    }

    [Fact]
    public void Propose_NoGridRule_ExitsTwoWithSkipDisclosure()
    {
        File.Delete(Path.Combine(_agentDir, "rules", "grid.yaml"));
        var (code, stdout, _) = Run("lighting", "propose");
        Assert.Equal(2, code);
        Assert.Contains("无匹配排布规则", stdout);
    }

    [Fact]
    public void Propose_RoomFilter_KeepsOtherRoomProposals()
    {
        var overlay = SemanticOverlay.Load(Path.Combine(_agentDir, "semantic.json"));
        overlay.UpsertRoomCandidate(Room("room-2", confirmed: true));
        overlay.Save(Path.Combine(_agentDir, "semantic.json"));
        Run("lighting", "propose");
        Run("lighting", "propose", "--room", "room-2");
        var rows = JsonSerializer.Deserialize<List<LightingProposal>>(
            File.ReadAllText(Path.Combine(_agentDir, "lighting-proposals.json")))!;
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => r.RoomId == "room-1");
        Assert.Contains(rows, r => r.RoomId == "room-2");
    }

    [Fact]
    public void Propose_UnknownRoomFilter_ExitsOne()
    {
        var (code, _, err) = Run("lighting", "propose", "--room", "nope");
        Assert.Equal(1, code);
        Assert.Contains("nope", err);
    }

    [Fact]
    public void Propose_NegativeHalfSize_ExitsOne()
    {
        var (code, _, err) = Run("lighting", "propose", "--half-size", "-5");
        Assert.Equal(1, code);
        Assert.Contains("--half-size", err);
    }

    [Fact]
    public void Propose_CorruptOverlay_ExitsOneWithIntakeRejected()
    {
        File.WriteAllText(Path.Combine(_agentDir, "semantic.json"), "{ not json");
        var (code, _, _) = Run("lighting", "propose");
        Assert.Equal(1, code);
        Assert.Contains("intake-rejected", Kinds());
    }

    [Fact]
    public void Proposals_Json_ListsProposal()
    {
        Run("lighting", "propose");
        var (code, stdout, _) = Run("lighting", "proposals", "--json");
        Assert.Equal(0, code);
        Assert.Contains("room-1", stdout);
        Assert.Contains("\"status\":\"Proposed\"", stdout.Replace(" ", ""));
    }

    [Fact]
    public void Proposals_CorruptFile_ExitsOneWithIntakeRejected()
    {
        File.WriteAllText(Path.Combine(_agentDir, "lighting-proposals.json"), "{ not json");
        var (code, _, _) = Run("lighting", "proposals");
        Assert.Equal(1, code);
        Assert.Contains("intake-rejected", Kinds());
    }

    [Fact]
    public void Proposals_NoProposalsYet_ExitsZeroWithGuidance()
    {
        var (code, stdout, _) = Run("lighting", "proposals");
        Assert.Equal(0, code);
        Assert.Contains("lighting propose", stdout);
    }

    [Fact]
    public void Propose_ProposalSaveFails_ExitsOneWithoutLightingProposedAudit()
    {
        // 先落盘后审计的次序判别：把提案路径占成目录 → Save 必失败 → 不得留下 lighting-proposed 账。
        Directory.CreateDirectory(Path.Combine(_agentDir, "lighting-proposals.json"));
        var (code, _, err) = Run("lighting", "propose");
        Assert.Equal(1, code);
        Assert.Contains("落盘失败", err);
        Assert.DoesNotContain("lighting-proposed", Kinds());
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --nologo -v q`
Expected: FAIL（CS0103 `LightingProposalPath`/子命令未接线 → `lighting` 走未知命令）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Cli/CommandRouter.cs` 的 switch（`case "building":` 之后）加一行：

```csharp
                case "lighting": return Lighting(args, positional, agentDir, session, stdout, stderr);
```

新建 `src/CadAgent.Cli/CommandRouter.Lighting.cs`：

```csharp
using System.Globalization;
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli;

/// <summary>
/// 切片#1：布灯提案编排（spec §5）。propose 确定性生成提案（先落盘后审计）；
/// proposals 只读；confirm/write 见后续任务。规则来源：agentDir/rules（--rules 覆盖）+
/// 内置净距种子（诚实标注 project-local）。
/// </summary>
public static partial class CommandRouter
{
    internal static string LightingProposalPath(string agentDir) =>
        Path.Combine(agentDir, "lighting-proposals.json");

    private static int Lighting(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 2)
        {
            stderr.WriteLine("lighting 需要子命令: propose|proposals");
            return 1;
        }
        return positional[1] switch
        {
            "propose" => LightingPropose(args, agentDir, session, stdout, stderr),
            "proposals" => LightingProposals(args, agentDir, session, stdout, stderr),
            _ => UnknownLightingSubcommand(positional[1], stderr),
        };
    }

    private static int UnknownLightingSubcommand(string sub, TextWriter stderr)
    {
        stderr.WriteLine($"未知 lighting 子命令: {sub}（可用: propose|proposals）");
        return 1;
    }

    private static int LightingPropose(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string? roomFilter = GetOption(args, "--room");
        double halfSize = 0;
        if (GetOption(args, "--half-size") is string hs &&
            (!double.TryParse(hs, NumberStyles.Float, CultureInfo.InvariantCulture, out halfSize) || halfSize < 0))
        {
            stderr.WriteLine($"无法解析 --half-size: {hs}（须为非负数）");
            return 1;
        }
        string rulesDir = GetOption(args, "--rules") ?? Path.Combine(agentDir, "rules");

        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        string overlayPath = SemanticOverlayPath(agentDir);
        var overlay = LoadOrReject(() => SemanticOverlay.Load(overlayPath), overlayPath, session, audit, op, stderr);
        if (overlay is null) return 1;

        IReadOnlyList<GridRule> gridRules;
        IReadOnlyList<ClearanceRule> clearance;
        try
        {
            gridRules = LightingRuleLoader.LoadGridRules(rulesDir);
            var extra = Directory.Exists(rulesDir)
                ? ClearanceRuleLoader.LoadDirectory(rulesDir)
                : Array.Empty<ClearanceRule>();
            clearance = ClearanceRuleLoader.LoadBuiltin().Concat(extra).ToList();
        }
        catch (InvalidRuleException ex)
        {
            stderr.WriteLine($"规则加载失败: {ex.Message}");
            return 1;
        }

        var rooms = overlay.RoomCandidates
            .Where(r => r.Confirmed && !r.Rejected)
            .Where(r => roomFilter is null || string.Equals(r.Id, roomFilter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.Id, StringComparer.Ordinal)
            .ToList();
        if (roomFilter is not null && rooms.Count == 0)
        {
            stderr.WriteLine($"房间不存在或未确认: {roomFilter}");
            return 1;
        }

        var fresh = new List<LightingProposal>();
        var skips = new List<string>();
        foreach (var room in rooms)
        {
            var obstacles = overlay.Obstacles
                .Where(o => room.SheetId is null || o.SheetId is null ||
                            string.Equals(o.SheetId, room.SheetId, StringComparison.Ordinal))
                .ToList();
            string hash = LightingProposalStore.ComputeSourceHash(room, obstacles);
            var result = LightingPlanner.Plan(room, obstacles, gridRules, clearance, hash, halfSize);
            if (result.Proposal is null) { skips.Add($"{room.Id}\t{result.SkipReason}"); continue; }
            fresh.Add(result.Proposal);
        }

        string proposalPath = LightingProposalPath(agentDir);
        var merged = new List<LightingProposal>();
        if (roomFilter is not null)
        {
            try { merged.AddRange(LightingProposalStore.Load(proposalPath)); } catch { /* 损坏由 proposals 暴露；此处按空合并 */ }
            merged.RemoveAll(p => fresh.Any(f => string.Equals(f.RoomId, p.RoomId, StringComparison.OrdinalIgnoreCase)));
        }
        merged.AddRange(fresh);
        merged = merged.OrderBy(p => p.RoomId, StringComparer.Ordinal).ToList();

        try
        {
            LightingProposalStore.Save(proposalPath, merged);        // 先落盘后审计：失败不记账
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"提案落盘失败: {ex.Message}");
            return 1;
        }
        audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
            "lighting", "lighting-proposed", proposalPath,
            JsonSerializer.Serialize(new { count = rooms.Count, proposed = fresh.Count, skipped = skips.Count }),
            "", "", "", ""));
        foreach (var s in skips) stdout.WriteLine($"skip\t{s}");
        stdout.WriteLine(JsonSerializer.Serialize(new
        {
            proposed = fresh.Count,
            skipped = skips.Count,
            rooms = fresh.Select(p => new
            {
                roomId = p.RoomId, points = p.Points.Count,
                nudges = p.Nudges.Count, violations = p.Violations.Count,
            }),
        }, SemanticJsonOpts));
        return fresh.Count == 0 ? 2 : 0;
    }

    private static int LightingProposals(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string path = LightingProposalPath(agentDir);
        List<LightingProposal> rows;
        try
        {
            rows = LightingProposalStore.Load(path);
        }
        catch (Exception ex)
        {
            using (var audit = OpenAudit(agentDir))
            {
                var op = Identity(agentDir).Current;
                audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                    "lighting", "intake-rejected", path,
                    JsonSerializer.Serialize(new { Error = ex.Message, File = path }), "", "", "", ""));
            }
            stderr.WriteLine(ex.Message);
            return 1;
        }

        if (args.Contains("--json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                proposals = rows.Select(p => new
                {
                    roomId = p.RoomId, sheetId = p.SheetId, status = p.Status.ToString(),
                    points = p.Points.Count, nudges = p.Nudges.Count, violations = p.Violations.Count,
                    ruleRef = p.RuleRef, sourceHash = p.SourceHash, confirmedBy = p.ConfirmedBy,
                    unmeasurableObstacles = p.UnmeasurableObstacles ?? Array.Empty<string>(),
                }),
            }, SemanticJsonOpts));
            return 0;
        }
        if (rows.Count == 0) { stdout.WriteLine("无布灯提案（需先 lighting propose）"); return 0; }
        foreach (var p in rows.OrderBy(p => p.RoomId, StringComparer.Ordinal))
            stdout.WriteLine($"{p.RoomId}\t{p.Status}\tpoints={p.Points.Count}\tnudges={p.Nudges.Count}\t"
                + $"violations={p.Violations.Count}\t{p.RuleRef}");
        return 0;
    }
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --nologo -v q`
Expected: PASS（11 新例全绿）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Cli/CommandRouter.Lighting.cs src/CadAgent.Cli/CommandRouter.cs tests/CadAgent.Cli.Tests/LightingProposeCliTests.cs
git commit -m "feat(cli): lighting propose/proposals（提案生成与只读列表）"
```

### Task 8: CLI confirm（房间级确认/驳回/幂等/Stale）

**Files:**
- Modify: `src/CadAgent.Cli/CommandRouter.Lighting.cs`（switch 加 `confirm`；新增 `LightingConfirm` + `MarkStale`）
- Test: `tests/CadAgent.Cli.Tests/LightingConfirmCliTests.cs`

**Interfaces:**
- Consumes: Task 6 `LightingProposalStore.Load/Save/ComputeSourceHash`；既有 `SemanticOverlay.Load`、`LoadOrReject`、`OpenAudit`、`Identity`。
- Produces:
  - `private static int LightingConfirm(string[] args, string agentDir, string session, TextWriter stdout, TextWriter stderr)`
  - 语义：`--room <id>` 必填（缺→stderr 含 `--room`、exit 1）；`--reject` 可选（带 `--reason <text>`）；幂等（已 Confirmed 再 confirm 同结果、不重复记账——已同状态且无变化时 exit 0 且不写审计）；**Mandatory 未解冲突（提案 `Violations` 中存在对应规则 Force=Mandatory）→ 拒绝确认 exit 1**，stderr 列出规则 Id；驳回写 `RejectReason`+`Status=Rejected`+审计 `lighting-rejected`；Stale（`ComputeSourceHash` 与提案 `SourceHash` 不符）→ 提案转 `Stale`、落盘、审计 `lighting-stale`、exit 1 并提示重新 propose；未知 room → exit 1；先落盘后审计。
  - Mandatory 判定：propose 阶段的 `ClearanceViolation` 只带 RuleId——confirm 时用「净距规则集」反查 Force（内置种子 + agentDir/rules 的 clearance 文件），RuleId 命中 Mandatory 即拒。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Cli.Tests/LightingConfirmCliTests.cs`：

```csharp
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Cli;
using CadAgent.Core.Audit;

namespace CadAgent.Cli.Tests;

/// <summary>切片#1 T8：lighting confirm——确认/驳回/幂等/Mandatory 拒确认/Stale。</summary>
public class LightingConfirmCliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lighting-confirm-" + Guid.NewGuid().ToString("N"));
    private readonly string _agentDir;

    public LightingConfirmCliTests()
    {
        _agentDir = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(Path.Combine(_agentDir, "rules"));
        File.WriteAllText(Path.Combine(_agentDir, "rules", "grid.yaml"), @"
id: grid-default
source:
  standard: project-local
  clause: slice-1-default
  excerpt: 测试网格规则
  verification: pending-original
force: recommended
severity: low
check:
  type: lighting-grid
  params:
    spacingMm: 3000
    block: LAMP
");
        SeedOverlay();
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static RoomCandidate Room(string id, string polyHash = "poly-1") =>
        new(id, "商铺", "S0", new[] { 0d, 0, 6000, 0, 6000, 6000, 0, 6000 },
            new InscribeRect(0, 0, 6000, 6000), 36, 0.75, Provenance.GeometryInference,
            Array.Empty<string>(), RoomCandidateFlags.None, polyHash, true, "Fake-msn", DateTimeOffset.UtcNow);

    private void SeedOverlay(string polyHash = "poly-1")
    {
        var overlay = new SemanticOverlay();
        overlay.UpsertRoomCandidate(Room("room-1", polyHash));
        overlay.Save(Path.Combine(_agentDir, "semantic.json"));
    }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.Append("--project").Append(_dir).ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    private string ProposalPath => Path.Combine(_agentDir, "lighting-proposals.json");

    private List<LightingProposal> Rows() =>
        JsonSerializer.Deserialize<List<LightingProposal>>(File.ReadAllText(ProposalPath))!;

    private List<string> Kinds() =>
        new SqliteAuditStore(Path.Combine(_agentDir, "audit.db")).ReadAll().Select(r => r.Entry.Kind).ToList();

    [Fact]
    public void Confirm_MissingRoomOption_ExitsOneWithOptionName()
    {
        Run("lighting", "propose");
        var (code, _, err) = Run("lighting", "confirm");
        Assert.Equal(1, code);
        Assert.Contains("--room", err);
    }

    [Fact]
    public void Confirm_UnknownRoom_ExitsOne()
    {
        Run("lighting", "propose");
        var (code, _, err) = Run("lighting", "confirm", "--room", "nope");
        Assert.Equal(1, code);
        Assert.Contains("nope", err);
    }

    [Fact]
    public void Confirm_ProposedRoom_SetsConfirmedAndAudits()
    {
        Run("lighting", "propose");
        var (code, stdout, _) = Run("lighting", "confirm", "--room", "room-1");
        Assert.Equal(0, code);
        var p = Rows().Single();
        Assert.Equal(ProposalStatus.Confirmed, p.Status);
        Assert.False(string.IsNullOrWhiteSpace(p.ConfirmedBy));   // 操作者身份来自本机角色配置，不钉具体账号
        Assert.NotNull(p.ConfirmedTs);
        Assert.Contains("lighting-confirmed", Kinds());
        Assert.Contains("room-1", stdout);
    }

    [Fact]
    public void Confirm_Twice_IsIdempotentAndDoesNotDoubleAudit()
    {
        Run("lighting", "propose");
        Run("lighting", "confirm", "--room", "room-1");
        int before = Kinds().Count(k => k == "lighting-confirmed");
        var (code, _, _) = Run("lighting", "confirm", "--room", "room-1");
        Assert.Equal(0, code);
        Assert.Equal(before, Kinds().Count(k => k == "lighting-confirmed"));
        Assert.Equal(ProposalStatus.Confirmed, Rows().Single().Status);
    }

    [Fact]
    public void Reject_SetsRejectedWithReasonAndAudits()
    {
        Run("lighting", "propose");
        var (code, _, _) = Run("lighting", "confirm", "--room", "room-1", "--reject", "--reason", "间距过大");
        Assert.Equal(0, code);
        var p = Rows().Single();
        Assert.Equal(ProposalStatus.Rejected, p.Status);
        Assert.Equal("间距过大", p.RejectReason);
        Assert.Contains("lighting-rejected", Kinds());
    }

    [Fact]
    public void Confirm_MandatoryUnresolvedViolation_RefusesWithRuleId()
    {
        File.WriteAllText(Path.Combine(_agentDir, "rules", "mandatory.yaml"), @"
id: clr-mandatory-wall
source:
  standard: project-local
  clause: slice-1-default
  excerpt: 测试强制净距
  verification: pending-original
force: mandatory
severity: high
check:
  type: clearance
  params:
    minMm: 5000
    targets:
      - Wall
");
        var overlay = SemanticOverlay.Load(Path.Combine(_agentDir, "semantic.json"));
        overlay.UpsertObstacle(new ObstacleItem("w1", SemanticClass.Wall, "any",
            new[] { 0d, 0, 0, 5000, 6000, 0 }, null, ObstacleSource.Native, "S0", true));
        overlay.Save(Path.Combine(_agentDir, "semantic.json"));
        Run("lighting", "propose");
        var (code, _, err) = Run("lighting", "confirm", "--room", "room-1");
        Assert.Equal(1, code);
        Assert.Contains("clr-mandatory-wall", err);
        Assert.Equal(ProposalStatus.Proposed, Rows().Single().Status);
        Assert.DoesNotContain("lighting-confirmed", Kinds());
    }

    [Fact]
    public void Confirm_StaleSourceHash_MarksStaleAndExitsOne()
    {
        Run("lighting", "propose");
        SeedOverlay(polyHash: "poly-changed");     // 房间多边形哈希变化 → 源哈希不符
        var (code, _, err) = Run("lighting", "confirm", "--room", "room-1");
        Assert.Equal(1, code);
        Assert.Equal(ProposalStatus.Stale, Rows().Single().Status);
        Assert.Contains("lighting-stale", Kinds());
        Assert.Contains("propose", err);
    }

    [Fact]
    public void Confirm_StaleThenRepropose_CanConfirmAgain()
    {
        Run("lighting", "propose");
        SeedOverlay(polyHash: "poly-changed");
        Run("lighting", "confirm", "--room", "room-1");
        Run("lighting", "propose");
        var (code, _, _) = Run("lighting", "confirm", "--room", "room-1");
        Assert.Equal(0, code);
        Assert.Equal(ProposalStatus.Confirmed, Rows().Single().Status);
    }

    [Fact]
    public void Confirm_NoProposals_ExitsTwo()
    {
        var (code, _, _) = Run("lighting", "confirm", "--room", "room-1");
        Assert.Equal(2, code);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --nologo -v q`
Expected: FAIL（`confirm` 走未知子命令 → exit 1 与期望不符）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Cli/CommandRouter.Lighting.cs` 的 switch 增加 `"confirm" => LightingConfirm(args, agentDir, session, stdout, stderr),`（`proposals` 之后），并把未知子命令提示改为 `propose|proposals|confirm`；新增：

```csharp
    private static int LightingConfirm(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string? roomId = GetOption(args, "--room");
        if (roomId is null)
        {
            stderr.WriteLine("用法: lighting confirm 需 --room <房间Id>（必填）");
            return 1;
        }
        bool reject = args.Contains("--reject");
        string? reason = GetOption(args, "--reason");

        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        string overlayPath = SemanticOverlayPath(agentDir);
        var overlay = LoadOrReject(() => SemanticOverlay.Load(overlayPath), overlayPath, session, audit, op, stderr);
        if (overlay is null) return 1;

        string proposalPath = LightingProposalPath(agentDir);
        List<LightingProposal> rows;
        try { rows = LightingProposalStore.Load(proposalPath); }
        catch (Exception ex)
        {
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "lighting", "intake-rejected", proposalPath,
                JsonSerializer.Serialize(new { Error = ex.Message, File = proposalPath }), "", "", "", ""));
            stderr.WriteLine(ex.Message);
            return 1;
        }
        if (rows.Count == 0) { stderr.WriteLine("无布灯提案（需先 lighting propose）"); return 2; }

        int idx = rows.FindIndex(p => string.Equals(p.RoomId, roomId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) { stderr.WriteLine($"提案不存在: {roomId}"); return 1; }
        var cur = rows[idx];

        var room = overlay.RoomCandidates.FirstOrDefault(
            r => string.Equals(r.Id, cur.RoomId, StringComparison.OrdinalIgnoreCase));
        if (room is null) { stderr.WriteLine($"房间不存在于 overlay: {cur.RoomId}"); return 1; }
        var obstacles = overlay.Obstacles
            .Where(o => room.SheetId is null || o.SheetId is null ||
                        string.Equals(o.SheetId, room.SheetId, StringComparison.Ordinal))
            .ToList();
        string currentHash = LightingProposalStore.ComputeSourceHash(room, obstacles);
        if (!string.Equals(currentHash, cur.SourceHash, StringComparison.Ordinal))
        {
            rows[idx] = cur with { Status = ProposalStatus.Stale };
            LightingProposalStore.Save(proposalPath, rows);
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "lighting", "lighting-stale", cur.RoomId,
                JsonSerializer.Serialize(new { reason = "房间/障碍源哈希变化", proposalHash = cur.SourceHash, currentHash }),
                "", "", "", ""));
            stderr.WriteLine($"提案已过期（房间或障碍已变化）：{cur.RoomId}，请重新 lighting propose");
            return 1;
        }

        if (reject)
        {
            if (cur.Status == ProposalStatus.Rejected && string.Equals(cur.RejectReason, reason ?? "", StringComparison.Ordinal))
            {
                stdout.WriteLine(JsonSerializer.Serialize(new { roomId = cur.RoomId, status = "Rejected", idempotent = true }, SemanticJsonOpts));
                return 0;                                   // 幂等：不重复记账
            }
            rows[idx] = cur with { Status = ProposalStatus.Rejected, RejectReason = reason ?? "" };
            LightingProposalStore.Save(proposalPath, rows);
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "lighting", "lighting-rejected", cur.RoomId,
                JsonSerializer.Serialize(new { reason = reason ?? "" }), "", "", "", ""));
            stdout.WriteLine(JsonSerializer.Serialize(new { roomId = cur.RoomId, status = "Rejected" }, SemanticJsonOpts));
            return 0;
        }

        if (cur.Status == ProposalStatus.Confirmed)
        {
            stdout.WriteLine(JsonSerializer.Serialize(new { roomId = cur.RoomId, status = "Confirmed", idempotent = true }, SemanticJsonOpts));
            return 0;                                       // 幂等：不重复记账
        }

        string rulesDir = GetOption(args, "--rules") ?? Path.Combine(agentDir, "rules");
        var mandatory = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in ClearanceRuleLoader.LoadBuiltin())
            if (r.Force == RuleForce.Mandatory && r.Id is not null) mandatory.Add(r.Id);
        if (Directory.Exists(rulesDir))
            foreach (var r in ClearanceRuleLoader.LoadDirectory(rulesDir))
                if (r.Force == RuleForce.Mandatory && r.Id is not null) mandatory.Add(r.Id);

        var blocking = cur.Violations.Where(v => mandatory.Contains(v.RuleId)).ToList();
        if (blocking.Count > 0)
        {
            foreach (var v in blocking)
                stderr.WriteLine($"存在未解强制净距冲突（规则 {v.RuleId}，实际 {v.Actual:F0} < 要求 {v.Required:F0}），不可确认");
            return 1;
        }

        rows[idx] = cur with
        {
            Status = ProposalStatus.Confirmed,
            ConfirmedBy = op.Account,
            ConfirmedTs = DateTimeOffset.UtcNow,
        };
        LightingProposalStore.Save(proposalPath, rows);      // 先落盘后审计
        audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
            "lighting", "lighting-confirmed", cur.RoomId,
            JsonSerializer.Serialize(new { points = cur.Points.Count, nudges = cur.Nudges.Count, violations = cur.Violations.Count }),
            "", "", "", ""));
        stdout.WriteLine(JsonSerializer.Serialize(new { roomId = cur.RoomId, status = "Confirmed" }, SemanticJsonOpts));
        return 0;
    }
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --nologo -v q`
Expected: PASS（9 新例全绿）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Cli/CommandRouter.Lighting.cs tests/CadAgent.Cli.Tests/LightingConfirmCliTests.cs
git commit -m "feat(cli): lighting confirm（确认/驳回/幂等/Mandatory 拒确认/Stale）"
```

### Task 9: CLI write（写图：生成计划→复用既有引擎→Written）

**Files:**
- Modify: `src/CadAgent.Data/Handlers/InsertBlockHandler.cs`（加**可选** `layer` 参数，缺省行为逐字不变）
- Modify: `src/CadAgent.Cli/CommandRouter.Lighting.cs`（switch 加 `write`；新增 `LightingWrite`）
- Test: `tests/CadAgent.Data.Tests/InsertBlockHandlerLayerTests.cs`
- Test: `tests/CadAgent.Cli.Tests/LightingWriteCliTests.cs`

**Interfaces:**
- Consumes: Task 6 `LightingProposalStore`；Task 8 的确认态；既有 `DrawingSession.Load`、`RunPlan(string[] args, string planPath, string drawingPath, string agentDir, string session, TextWriter stdout, TextWriter stderr)`（private static，同 partial 类内可调）、`insert-block` 处理器、计划 JSON 格式 `{"planId":string,"steps":[{"kind":string,"params":object}]}`。
- Produces:
  - `private static int LightingWrite(string[] args, string agentDir, string session, TextWriter stdout, TextWriter stderr)`
  - 语义：`--drawing <绝对路径>` 必填（缺→stderr 含 `--drawing`、exit 1）；无 Confirmed 提案→exit 2；Stale（源哈希不符）→exit 1+`lighting-stale` 记账、不写图；**块不存在→exit 1、提案保持 Confirmed、不写图不记账**；流程：生成计划 JSON（每个点一条 `insert-block`，params `{block,x,y,layer}`）写 `agentDir/lighting-write.plan.json` → 调 `RunPlan`（复用闸口/快照/审计/回滚）→ 返回 0 才把提案转 `Written`、Save、记 `lighting-written`（先落盘后审计）；非 0 → 原样返回该退出码、提案状态不变。
  - `InsertBlockHandler`：params 含 `layer` 时 `insert.Layer = HandlerHelpers.ResolveLayer(s, layer)`；不含时逐字保持现行为。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/InsertBlockHandlerLayerTests.cs`：

```csharp
using System.Text.Json;
using ACadSharp.Entities;
using CadAgent.Data.Handlers;

namespace CadAgent.Data.Tests;

public class InsertBlockHandlerLayerTests
{
    private static (CadAgent.Data.DrawingSession Session, string BlockName) NewSessionWithBlock()
    {
        string path = Path.Combine(Path.GetTempPath(), "insert-layer-" + Guid.NewGuid().ToString("N") + ".dxf");
        File.WriteAllText(path, "0\nSECTION\n2\nBLOCKS\n0\nBLOCK\n8\n0\n2\nLAMP\n70\n0\n10\n0\n20\n0\n30\n0\n3\nLAMP\n1\n\n0\nENDBLK\n0\nENDSEC\n0\nSECTION\n2\nENTITIES\n0\nENDSEC\n0\nEOF\n");
        return (CadAgent.Data.DrawingSession.Load(path), "LAMP");
    }

    [Fact]
    public void Apply_WithLayerParam_SetsInsertLayer()
    {
        var (session, block) = NewSessionWithBlock();
        string json = JsonSerializer.Serialize(new { block, x = 100, y = 200, layer = "0" });
        var result = new InsertBlockHandler().Apply(session, JsonDocument.Parse(json).RootElement);
        Assert.True(result.Ok);
        var insert = session.Doc.Entities.OfType<Insert>().Single();
        Assert.Equal("0", insert.Layer.Name);
    }

    [Fact]
    public void Apply_WithoutLayerParam_KeepsDefaultLayer()
    {
        var (session, block) = NewSessionWithBlock();
        string json = JsonSerializer.Serialize(new { block, x = 100, y = 200 });
        var result = new InsertBlockHandler().Apply(session, JsonDocument.Parse(json).RootElement);
        Assert.True(result.Ok);
        var insert = session.Doc.Entities.OfType<Insert>().Single();
        Assert.Equal("0", insert.Layer.Name);     // ACadSharp 默认层 0
    }
}
```

（若 ACadSharp 不接受上述内联最小 BLOCKS 段，改用 ACadSharp API 在测试内构造 `CadDocument`＋`BlockRecord` 并 `DxfWriter.Write` 到临时文件后再 `DrawingSession.Load`——决策规则：先试内联，解析失败即换 API 构造，不得跳过该测试。）

`tests/CadAgent.Cli.Tests/LightingWriteCliTests.cs`：

```csharp
using System.Text.Json;
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Cli;
using CadAgent.Core.Audit;

namespace CadAgent.Cli.Tests;

/// <summary>切片#1 T9：lighting write——计划生成、块预检、引擎复用、Written 状态与审计。</summary>
public class LightingWriteCliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lighting-write-" + Guid.NewGuid().ToString("N"));
    private readonly string _agentDir;
    private readonly string _dwg;

    public LightingWriteCliTests()
    {
        _agentDir = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(Path.Combine(_agentDir, "rules"));
        File.WriteAllText(Path.Combine(_agentDir, "rules", "grid.yaml"), @"
id: grid-default
source:
  standard: project-local
  clause: slice-1-default
  excerpt: 测试网格规则
  verification: pending-original
force: recommended
severity: low
check:
  type: lighting-grid
  params:
    spacingMm: 3000
    block: LAMP
");
        _dwg = Path.Combine(_dir, "plan.dxf");
        File.WriteAllText(_dwg,
            "0\nSECTION\n2\nBLOCKS\n0\nBLOCK\n8\n0\n2\nLAMP\n70\n0\n10\n0\n20\n0\n30\n0\n3\nLAMP\n1\n\n0\nENDBLK\n0\nENDSEC\n"
            + "0\nSECTION\n2\nENTITIES\n0\nENDSEC\n0\nEOF\n");
        var overlay = new SemanticOverlay();
        overlay.UpsertRoomCandidate(new RoomCandidate("room-1", "商铺", "S0",
            new[] { 0d, 0, 6000, 0, 6000, 6000, 0, 6000 }, new InscribeRect(0, 0, 6000, 6000),
            36, 0.75, Provenance.GeometryInference, Array.Empty<string>(), RoomCandidateFlags.None,
            "poly-1", true, "Fake-msn", DateTimeOffset.UtcNow));
        overlay.Save(Path.Combine(_agentDir, "semantic.json"));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.Append("--project").Append(_dir).ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    private string ProposalPath => Path.Combine(_agentDir, "lighting-proposals.json");

    private List<LightingProposal> Rows() =>
        JsonSerializer.Deserialize<List<LightingProposal>>(File.ReadAllText(ProposalPath))!;

    private List<string> Kinds() =>
        new SqliteAuditStore(Path.Combine(_agentDir, "audit.db")).ReadAll().Select(r => r.Entry.Kind).ToList();

    private void ProposeAndConfirm()
    {
        Run("lighting", "propose");
        Run("lighting", "confirm", "--room", "room-1");
    }

    [Fact]
    public void Write_MissingDrawingOption_ExitsOneWithOptionName()
    {
        ProposeAndConfirm();
        var (code, _, err) = Run("lighting", "write");
        Assert.Equal(1, code);
        Assert.Contains("--drawing", err);
    }

    [Fact]
    public void Write_NoConfirmedProposals_ExitsTwo()
    {
        Run("lighting", "propose");
        var (code, _, _) = Run("lighting", "write", "--drawing", _dwg);
        Assert.Equal(2, code);
    }

    [Fact]
    public void Write_MissingBlock_ExitsOneAndKeepsProposalConfirmed()
    {
        File.WriteAllText(Path.Combine(_agentDir, "rules", "grid.yaml"),
            File.ReadAllText(Path.Combine(_agentDir, "rules", "grid.yaml")).Replace("block: LAMP", "block: NOPE"));
        ProposeAndConfirm();
        var (code, _, err) = Run("lighting", "write", "--drawing", _dwg);
        Assert.Equal(1, code);
        Assert.Contains("NOPE", err);
        Assert.Equal(ProposalStatus.Confirmed, Rows().Single().Status);
        Assert.DoesNotContain("lighting-written", Kinds());
    }

    [Fact]
    public void Write_ConfirmedProposal_InsertsBlocksMarksWrittenAndAudits()
    {
        ProposeAndConfirm();
        var (code, _, _) = Run("lighting", "write", "--drawing", _dwg);
        Assert.Equal(0, code);
        Assert.Equal(ProposalStatus.Written, Rows().Single().Status);
        Assert.Contains("lighting-written", Kinds());
        var session = CadAgent.Data.DrawingSession.Load(_dwg);
        Assert.Equal(4, session.Doc.Entities.OfType<Insert>().Count());
    }

    [Fact]
    public void Write_StaleProposal_RefusesAndAuditsStale()
    {
        ProposeAndConfirm();
        var overlay = SemanticOverlay.Load(Path.Combine(_agentDir, "semantic.json"));
        overlay.UpsertRoomCandidate(overlay.RoomCandidates[0] with { PolygonHash = "poly-changed" });
        overlay.Save(Path.Combine(_agentDir, "semantic.json"));
        var (code, _, err) = Run("lighting", "write", "--drawing", _dwg);
        Assert.Equal(1, code);
        Assert.Contains("lighting-stale", Kinds());
        Assert.Contains("propose", err);
        Assert.Equal(ProposalStatus.Stale, Rows().Single().Status);
    }

    [Fact]
    public void Write_Twice_DoesNotDuplicateInserts()
    {
        ProposeAndConfirm();
        Run("lighting", "write", "--drawing", _dwg);
        var (code, _, _) = Run("lighting", "write", "--drawing", _dwg);
        Assert.Equal(2, code);                 // 首次写后提案转 Written，二次写无已确认提案 → exit 2
        var session = CadAgent.Data.DrawingSession.Load(_dwg);
        Assert.Equal(4, session.Doc.Entities.OfType<Insert>().Count());
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q` 与 `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --nologo -v q`
Expected: FAIL（layer 未生效 / `write` 走未知子命令）

- [ ] **Step 3: 最小实现**

`src/CadAgent.Data/Handlers/InsertBlockHandler.cs`：在构造 Insert 之后、加入集合之前加：

```csharp
        if (p.TryGetProperty("layer", out var layerEl) && layerEl.ValueKind == JsonValueKind.String)
        {
            var layer = HandlerHelpers.ResolveLayer(s, layerEl.GetString()!);
            if (layer is not null) insert.Layer = layer;
        }
```

`src/CadAgent.Cli/CommandRouter.Lighting.cs` switch 增加 `"write" => LightingWrite(args, agentDir, session, stdout, stderr),`，未知子命令提示改为 `propose|proposals|confirm|write`；新增：

```csharp
    private static int LightingWrite(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string? drawingPath = GetOption(args, "--drawing");
        if (drawingPath is null)
        {
            stderr.WriteLine("用法: lighting write 需 --drawing <绝对路径>（必填）");
            return 1;
        }

        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        string overlayPath = SemanticOverlayPath(agentDir);
        var overlay = LoadOrReject(() => SemanticOverlay.Load(overlayPath), overlayPath, session, audit, op, stderr);
        if (overlay is null) return 1;

        string proposalPath = LightingProposalPath(agentDir);
        List<LightingProposal> rows;
        try { rows = LightingProposalStore.Load(proposalPath); }
        catch (Exception ex)
        {
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "lighting", "intake-rejected", proposalPath,
                JsonSerializer.Serialize(new { Error = ex.Message, File = proposalPath }), "", "", "", ""));
            stderr.WriteLine(ex.Message);
            return 1;
        }

        var targets = rows.Where(p => p.Status == ProposalStatus.Confirmed)
            .OrderBy(p => p.RoomId, StringComparer.Ordinal).ToList();
        if (targets.Count == 0) { stderr.WriteLine("无已确认提案（需先 lighting confirm）"); return 2; }

        // stale 判据：房间/障碍源哈希变化即拒写（不猜、不写过期提案）
        foreach (var p in targets)
        {
            var room = overlay.RoomCandidates.FirstOrDefault(
                r => string.Equals(r.Id, p.RoomId, StringComparison.OrdinalIgnoreCase));
            if (room is null) { stderr.WriteLine($"房间不存在于 overlay: {p.RoomId}"); return 1; }
            var obstacles = overlay.Obstacles
                .Where(o => room.SheetId is null || o.SheetId is null ||
                            string.Equals(o.SheetId, room.SheetId, StringComparison.Ordinal)).ToList();
            string current = LightingProposalStore.ComputeSourceHash(room, obstacles);
            if (!string.Equals(current, p.SourceHash, StringComparison.Ordinal))
            {
                int si = rows.FindIndex(x => string.Equals(x.RoomId, p.RoomId, StringComparison.OrdinalIgnoreCase));
                rows[si] = p with { Status = ProposalStatus.Stale };
                LightingProposalStore.Save(proposalPath, rows);
                audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                    "lighting", "lighting-stale", p.RoomId,
                    JsonSerializer.Serialize(new { reason = "房间/障碍源哈希变化", proposalHash = p.SourceHash, currentHash = current }),
                    "", "", "", ""));
                stderr.WriteLine($"提案已过期：{p.RoomId}，请重新 lighting propose 后确认");
                return 1;
            }
        }

        // 块预检：块不存在即拒（不写图、不记账、提案保持 Confirmed）
        DrawingSession drawing;
        try { drawing = DrawingSession.Load(drawingPath); }
        catch (Exception ex) { stderr.WriteLine($"图纸加载失败: {ex.Message}"); return 1; }
        foreach (string block in targets.SelectMany(t => t.Points.Select(pt => pt.Block)).Distinct(StringComparer.Ordinal))
        {
            if (!drawing.Doc.BlockRecords.TryGetValue(block, out _))
            {
                stderr.WriteLine($"块不存在: {block}（不造块；请先在图纸中定义灯具块）");
                return 1;
            }
        }

        var steps = new List<object>();
        foreach (var p in targets)
            foreach (var pt in p.Points.OrderBy(pt => pt.Y).ThenBy(pt => pt.X))
                steps.Add(new { kind = "insert-block", @params = new { block = pt.Block, x = pt.X, y = pt.Y, layer = pt.Layer } });
        string planJson = JsonSerializer.Serialize(new { planId = "lighting-write", steps });
        string planPath = Path.Combine(agentDir, "lighting-write.plan.json");
        File.WriteAllText(planPath, planJson);

        int rc = RunPlan(args, planPath, drawingPath, agentDir, session, stdout, stderr);
        if (rc != 0) return rc;                       // 引擎拒绝/失败：提案状态不变、不记成功账

        for (int i = 0; i < rows.Count; i++)
            if (rows[i].Status == ProposalStatus.Confirmed) rows[i] = rows[i] with { Status = ProposalStatus.Written };
        LightingProposalStore.Save(proposalPath, rows);     // 先落盘后审计
        audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
            "lighting", "lighting-written", proposalPath,
            JsonSerializer.Serialize(new { rooms = targets.Select(t => t.RoomId), points = targets.Sum(t => t.Points.Count) }),
            "", "", "", ""));
        stdout.WriteLine(JsonSerializer.Serialize(new
        {
            written = targets.Count,
            points = targets.Sum(t => t.Points.Count),
            rooms = targets.Select(t => t.RoomId),
        }, SemanticJsonOpts));
        return 0;
    }
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --nologo -v q` 与 `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --nologo -v q`
Expected: PASS（Data 2 新例、Cli 6 新例全绿）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Handlers/InsertBlockHandler.cs src/CadAgent.Cli/CommandRouter.Lighting.cs tests/CadAgent.Data.Tests/InsertBlockHandlerLayerTests.cs tests/CadAgent.Cli.Tests/LightingWriteCliTests.cs
git commit -m "feat(cli): lighting write（计划生成+引擎复用+块预检+Written 记账）"
```

### Task 10: 真机协议 + 全量门禁 + spec 回填

**Files:**
- Create: `docs/verification/lighting-protocol.md`
- Modify: `docs/superpowers/specs/2026-12-13-lighting-layout-clearance-design.md`（追加「§10 实施回填」段）
- Test: 无新增测试（本任务跑全量门禁两轮）

**Interfaces:**
- Consumes: Task 1-9 全部交付；既有 `docs/verification/storey-description-protocol.md` 的文档结构（前置/命令清单/逐图记录模板/跨机比较字段/诚实边界）。
- Produces: 协议文档 + spec 回填段（含实际提交链、两轮门禁数字、残余边界如实记录）。

- [ ] **Step 1: 写协议文档**

`docs/verification/lighting-protocol.md`，必须包含（逐节写实，不写占位）：

```markdown
# 布灯提案真机验收协议（切片 #1）

## 0. 前置
- 已完成 `semantic scan`（含深读，产出 RoomCandidates/Obstacles）且目标房间已 `semantic confirm-room`。
- 项目目录 `<project>/.cadagent/rules/` 至少一份 `lighting-grid` 规则（示例见下）；净距规则用内置种子或同目录 clearance 规则。
- 图纸为 `.dxf`（写图经 DxfWriter 原子落盘）；灯具块已在图中定义（块名与规则 `block` 一致）。
- 写图前确认 `run` 闸口可通过（非 Red/Yellow）。

### 规则文件示例（`rules/grid.yaml`）
id: grid-default
source: { standard: project-local, clause: slice-1-default, excerpt: 项目默认网格，非规范条文, verification: pending-original }
force: recommended
severity: low
check:
  type: lighting-grid
  params: { spacingMm: 3000, block: LAMP, layer: LIGHT }

## 1. 命令清单（全链路）
1. `cadagent semantic scan --drawing <abs> --project <dir>`
2. `cadagent semantic rooms --drawing <abs> --project <dir>`（确认目标房间 `confirmed=true`）
3. `cadagent lighting propose --project <dir> [--room <id>] [--half-size <mm>]`
4. `cadagent lighting proposals --project <dir> --json`
5. `cadagent lighting confirm --project <dir> --room <id>`（驳回：`--reject --reason "..."`）
6. `cadagent lighting write --drawing <abs> --project <dir>`
7. 读回：`cadagent semantic scan --drawing <abs> --project <dir>` 后核对插入块数与提案点数一致。

## 2. 逐图记录模板
| 图纸 | 房间Id | 幅面 | 网格(rows×cols) | 点数 | 微调数 | 未解冲突数 | 不可测障碍数 | Mandatory 冲突 | 写图结果 |
|---|---|---|---|---|---|---|---|---|---|
|  |  |  |  |  |  |  |  |  |  |

## 3. 跨机比较字段
commit、图纸 SHA-256、提案 `sourceHash`、规则文件内容哈希、`--half-size` 取值、点位数、微调数、未解冲突数、`lighting-*` 审计 kind 序列。

## 4. 诚实边界（验收必须逐条核对）
- 未确认/已驳回/Assumed/旋转房间**不提案**，只披露跳过原因。
- 无匹配或并列排布规则→不提案（缺规则是缺输入，不猜间距）。
- `--half-size` 缺省 0 → 全部点 `SizeKnown=false`、净距按灯具中心计算并在 `RuleRef` 披露；块几何自动提取**未实现**。
- `GeometryAvailable=false` 的障碍不参与测量，但记入 `UnmeasurableObstacles` 披露（不得当无障碍）。
- 微调穷尽（半径上限 spacing/2）→原位保留+未解冲突，不扩大半径、不静默挪出规则。
- Mandatory 未解冲突→拒绝确认；种子规则为 recommended，数值待院标确认后替换。
- 块不存在→write 拒绝，不造块；写图失败提案状态不变、不记成功账。

## 5. 真机留证
- `lighting proposals --json` 原始输出、审计 `lighting-*` 序列、写入前后图纸哈希对比。
- 报告不含绝对路径/机名/用户名。
```

- [ ] **Step 2: 跑全量门禁第一轮**

Run:
```bash
dotnet build CadAgent.sln -v q --nologo
dotnet test CadAgent.sln --no-build --nologo -v q
```
Expected: build 0 err；各项目 0 失败（Core/Data/Cli 必看；Adapters.Zwcad 环境性失败按 #6 §14.2 口径记录，不计回归）。

- [ ] **Step 3: 跑全量门禁第二轮（确定性复核）**

同 Step 2 命令再跑一遍；两轮数字须一致（Adapters.Acad 并行抖动例外的计数差异如实记录）。

- [ ] **Step 3.5: 变异心算自查（spec §7）**

逐条临时改坏实现→跑对应测试→确认必红→还原（不留改动）：

| 变异 | 预期必红用例 |
|---|---|
| `NudgeSolver` 方向次序改为 `+Y→+X→−X→−Y` | `TrySolve_BothXBlocked_PicksPlusYBeforeMinusY` / `TrySolve_AllDirectionsCompliant_PicksPlusXAtStepOne` |
| 步长 `StepMm` 改 200 | `TrySolve_StepMajorOrder_StepOnePlusYBeatsStepTwoPlusX` |
| 半径上限改 `spacing`（放宽） | `TrySolve_NoSolutionWithinRadiusCap_ReturnsOriginalWithRemaining` |
| `LightingConfirm` 删 Mandatory 拦截 | `Confirm_MandatoryUnresolvedViolation_RefusesWithRuleId` |
| `LightingPlanner` 并列规则取第一条而非拒绝 | `Plan_TiedGridRules_SkipsWithReason` |
| 审计移到 Save 之前 | `Propose_ProposalSaveFails_ExitsOneWithoutLightingProposedAudit` |

任一变异下测试仍绿＝该测试是假绿，必须在本任务内补强断言（不得留到终审）。

- [ ] **Step 4: spec 回填**

在 spec 末尾追加：

```markdown
## 10. 实施回填（YYYY-MM-DD 实测）

- 提交链：T1…T9 各提交哈希 + 本回填提交。
- 门禁：两轮全量数字（分项目通过/失败/跳过）。
- 实现现状：ClearanceRule 加性尾参（未新建同名类型）；种子规则拆为 rules/clearance/ 三文件并以 EmbeddedResource 内置；`--half-size` 操作员输入替代块 bbox 自动提取；write 复用 run 引擎（闸口/快照/回滚）。
- 残余边界（与 §9 合并核对）：块几何自动提取未实现；L 形/异形排布未做；灯具选型与照度计算未做；种子数值为工程默认值；Mandatory 拦截仅对规则集中 force=mandatory 的规则生效。
- 未执行项：真机协议未在本切片执行（留待验收），逐图记录表为空属诚实状态。
```

（日期写实际执行日；数字写实跑结果，不得复制 #6 数字。）

- [ ] **Step 5: 提交**

```bash
git add docs/verification/lighting-protocol.md docs/superpowers/specs/2026-12-13-lighting-layout-clearance-design.md
git commit -m "docs: 布灯真机验收协议与 spec 实施回填"
```
