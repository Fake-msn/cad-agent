# ②建筑信息读出 Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 给一张原生天正 T8 建筑图，自动炸开副本后离线读出楼层/层高、房间（深化）、轴网、围护与垂直交通、图例定义→实例按层对账五项建筑信息，产出结构化 JSON（事实可回指）+ 按楼层分账报告。

**Architecture:** 真机段薄（Adapters.Acad 新增炸开预处理：副本上 `_EXPLODE ALL` + 白名单弹框应答 + 轮询 + 存盘）与离线段厚（Data/ArchInfo 五个提取器，全部吃 `BlockWalker` 单次遍历的 `WalkedEntity` 流）分离；Core 新增契约记录与可配置层名路由规则（镜像 `BaseRules` 风格）；CLI 新增 `archinfo extract`。炸开失败只降级（`Coverage=Degraded`），离线段照常产出。

**Tech Stack:** .NET 8 / C#、ACadSharp 3.8.35（文件读）、YamlDotNet 16.2.1（规则 YAML，Core 已引用）、AutoCAD COM（仅炸开段）、xunit（`DxfFixture` 夹具风格）、Win32 P/Invoke（弹框白名单应答）。

**Spec:** `docs/superpowers/specs/2026-12-17-arch-info-extraction-design.md`

## Global Constraints

- 原件只读：开工前 SHA 记账、完工后核对不变；一切写盘只落工作副本与产物目录（`<project>/.cadagent/archinfo/`）。
- 每条事实带稳定 `FactId` + 来源（图幅/层/句柄）+ 置信度（规则命中 0.95 / 推断 0.5）；无出处结论禁止。
- 缺数据不吞身份：识别不了的实体/房间/定义进 `Unassigned*`/`Ambiguous*`/`Warnings`，不静默丢弃、不凭空造。
- `Coverage` 三态随行：`Exploded` / `Partial` / `Degraded`；表-实例差异逐条披露不调和。
- 弹框白名单应答：仅「忽略绘图次序」=是、「是否将改动保存到」=是（存工作副本）；**未知弹框不点**，留窗口文本证据并降级。
- 产物脱敏：JSON/报告不得出现绝对路径、机名、用户名（两查：正则 `[A-Za-z]:[\\/]` 与 `Environment.MachineName`）。
- 规则可配置：内置默认表（嵌入资源 `cadagent.arch.default.yaml`）← 项目 `<project>/.cadagent/arch-rules.yaml` ← `--rules <yaml>`（后者最高）。
- 门禁：`dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad"` 全量基线 **3531/0/4** 不劣化。
- 真实样本/标本**不入 git**；测试夹具一律 `DxfFixture.CreateTempDxf` + `DrawingSession.Load`（合成 DXF）。
- 提交身份用环境变量（`GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com`），不改 git config。
- 类型匹配顺序铁律：`MText` / `AttributeEntity` 分支必须先于 `TextEntity`（见 `src/CadAgent.Data/Handlers/TextHandlers.cs:100` 注释；顺序错会漏 MText）。

## Rulings（计划层裁定）

- **R1 intake `.working.dxf` 落点不做全局修改**：spec §6 列了「改落项目目录」，但 `DrawingSession.WorkingPathFor` 是全仓共享行为（SaveWorking/Reload/多套件依赖），改它爆炸半径过大。本计划以 **copy-first** 规避——②的一切读写都发生在 `<project>/.cadagent/archinfo/` 下的副本上，原件目录不会被写；该已知坑在验收协议文档中披露。代价：全局 intake 直接对源图跑时仍会留 `.working.dxf`（现状不变）。
- **R2 `Partial` 判定阈值**：残留 TCH / 原图 TCH **> 10%** 记 `Partial`，≤10% 记 `Exploded`，未执行炸开记 `Degraded`（阈值常量 `ArchInfoContext.PartialResidualRatio`）。
- **R3 未路由图层不静默丢弃**：`ArchInfoContext` 把未命中路由的层名按实体数 Top10 记入 `Warnings`（不变量 3）。

## 执行顺序（依赖，非编号顺序）

`T1 → T2 → T3 → T4 → T5 → T6 → T7 → T8 → **T10 → T9** → T11`

Task 9（CLI）依赖 Task 10 的 `AcadRuntime.ExplodeAll`/`ExplodeOptions`/`ExplodeResult`，**必须先做 Task 10 再做 Task 9**；
Task 10 自身只依赖既有 `AcadRuntime`，可与 T4-T8 并行理解但执行仍串行（SDD 一次一个实现代理）。


---

### Task 1: Core 契约记录与稳定 FactId

**Files:**
- Create: `src/CadAgent.Core/ArchInfo/ArchInfoModel.cs`
- Test: `tests/CadAgent.Core.Tests/ArchInfoModelTests.cs`

**Interfaces:**
- Consumes: 既有 `CadAgent.Core.StoreyRecord`、`CadAgent.Core.Provenance`（`SemanticModel.cs`）。
- Produces: `ArchCoverage`、`ArchElementKind`、`RoomFunction`、`ArchConfidence`、`ArchBbox`、`ArchPoint`、`ArchResidualClass`、`ArchFactId.For(kind, sheetId, handle, ordinal)`、`ElevationFact`、`StoreyHeightFact`、`RoomDetailFact`、`AxisFact`、`EnvelopeFact`、`LegendDefFact`、`LegendInstanceFact`、`ArchResiduals`、`ArchFacts`——Task 2-11 全部依赖这些类型名与字段顺序。

- [ ] **Step 1: 写失败测试**

```csharp
using System.Text.Json;
using System.Text.Json.Serialization;
using CadAgent.Core;

namespace CadAgent.Core.Tests;

public class ArchInfoModelTests
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    [Fact]
    public void ArchFacts_JsonRoundTrip_PreservesFactsEnumsAndResiduals()
    {
        var facts = new ArchFacts(
            Storeys: Array.Empty<StoreyRecord>(),
            DesignNoteEvidence: Array.Empty<FloorEvidence>(),
            Elevations: new[] { new ElevationFact("elevation:-:12", null, "±0.000", 0.0, "12", ArchConfidence.Rule, Provenance.LayerInference) },
            StoreyHeights: new[] { new StoreyHeightFact("height:-:1", 1, 0.0, 3.3, null, "相邻标高差", ArchConfidence.Inferred, Provenance.GeometryInference) },
            Rooms: new[] { new RoomDetailFact("room:-:5", "变配电室", 61.64, RoomFunction.ElectricalRoom, true, null, "5",
                new ArchPoint(501300, 1100), new ArchBbox(0, 0, 4000, 8400), "房名+面积紧邻配对", ArchConfidence.Rule, Provenance.LayerInference) },
            Axes: Array.Empty<AxisFact>(),
            Envelope: Array.Empty<EnvelopeFact>(),
            LegendDefs: Array.Empty<LegendDefFact>(),
            LegendInstances: Array.Empty<LegendInstanceFact>(),
            UnassignedRoomTexts: new[] { "卫生间预留点位" },
            AmbiguousAxisLabels: Array.Empty<string>(),
            Residuals: new ArchResiduals(2177, 110, new[] { new ArchResidualClass("TCH_DIMENSION2", 32) }),
            Coverage: ArchCoverage.Partial,
            Warnings: new[] { "未路由图层 3 个" });

        var json = JsonSerializer.Serialize(facts, Opts);
        var back = JsonSerializer.Deserialize<ArchFacts>(json, Opts)!;

        Assert.Equal(ArchCoverage.Partial, back.Coverage);
        Assert.Equal(RoomFunction.ElectricalRoom, back.Rooms[0].Function);
        Assert.True(back.Rooms[0].ElectricalRelevant);
        Assert.Equal(61.64, back.Rooms[0].AreaM2);
        Assert.Equal(110, back.Residuals.ResidualTchCount);
        Assert.Equal("TCH_DIMENSION2", back.Residuals.ResidualClasses[0].ClassName);
        Assert.Equal("卫生间预留点位", back.UnassignedRoomTexts[0]);
    }

    [Fact]
    public void ArchFactId_For_IsStableAndKindScoped()
    {
        Assert.Equal("room:S1:5", ArchFactId.For("room", "S1", "5", 0));
        Assert.Equal("room:S1:5", ArchFactId.For("room", "S1", "5", 0));
        Assert.Equal("room:-:0", ArchFactId.For("room", null, null, 0));
        Assert.NotEqual(ArchFactId.For("room", "S1", "5", 0), ArchFactId.For("axis", "S1", "5", 0));
    }

    [Fact]
    public void ArchBbox_JsonRoundTrip_KeepsCoordinates()
    {
        // 回归钉：几何字段必须用记录类型——System.Text.Json 默认不序列化 ValueTuple 字段
        var json = JsonSerializer.Serialize(new ArchBbox(1, 2, 3, 4), Opts);
        var back = JsonSerializer.Deserialize<ArchBbox>(json, Opts)!;
        Assert.Equal(1, back.MinX);
        Assert.Equal(4, back.MaxY);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~ArchInfoModelTests"`
Expected: FAIL（`ArchFacts`/`ArchFactId` 等类型不存在，CS0246）

- [ ] **Step 3: 实现契约记录**

```csharp
using System.Globalization;

namespace CadAgent.Core;

/// <summary>②建筑信息读出覆盖状态（spec §2 不变量 4）。</summary>
public enum ArchCoverage { Exploded, Partial, Degraded }

/// <summary>围护与垂直交通元素种类（spec §4 EnvelopeFact.Kind）。</summary>
public enum ArchElementKind { Wall, CurtainWall, Door, Window, Opening, Column, Stair, Elevator, PipeWell }

/// <summary>房间功能分类（spec §5.2；电气相关房间单列）。</summary>
public enum RoomFunction { Unknown, Shop, Office, Stair, Toilet, ElectricalRoom, FireControl, EquipmentRoom, Garage, Other }

/// <summary>置信度口径沿用 #6（0.95 规则命中单值 / 0.5 推断）。</summary>
public static class ArchConfidence
{
    public const double Rule = 0.95;
    public const double Inferred = 0.5;
}

/// <summary>包围盒。必须用记录而非 ValueTuple——System.Text.Json 默认不序列化 ValueTuple 字段。</summary>
public sealed record ArchBbox(double MinX, double MinY, double MaxX, double MaxY);

public sealed record ArchPoint(double X, double Y);

public sealed record ArchResidualClass(string ClassName, int Count);

/// <summary>稳定 FactId：kind:幅面:句柄（无句柄时退化为序号）。</summary>
public static class ArchFactId
{
    public static string For(string kind, string? sheetId, string? handle, int ordinal) =>
        $"{kind}:{sheetId ?? "-"}:{handle ?? ordinal.ToString(CultureInfo.InvariantCulture)}";
}

public sealed record ElevationFact(
    string FactId, string? SheetId, string Text, double ValueMeters, string? Handle,
    double Confidence, Provenance Provenance);

public sealed record StoreyHeightFact(
    string FactId, int? FloorNumber, double ElevationMeters, double? HeightMeters, string? SheetId,
    string Evidence, double Confidence, Provenance Provenance);

public sealed record RoomDetailFact(
    string FactId, string? Name, double? AreaM2, RoomFunction Function, bool ElectricalRelevant,
    string? SheetId, string? Handle, ArchPoint? Centroid, ArchBbox? Bbox,
    string Evidence, double Confidence, Provenance Provenance);

public sealed record AxisFact(
    string FactId, string? Label, bool IsHorizontal, double Position, IReadOnlyList<double> Spans,
    string? SheetId, string? Handle, IReadOnlyList<string> DimensionEvidence,
    double Confidence, Provenance Provenance);

public sealed record EnvelopeFact(
    string FactId, ArchElementKind Kind, string Layer, string? SheetId, string? Handle,
    ArchBbox? Bbox, string Evidence, double Confidence, Provenance Provenance);

public sealed record LegendDefFact(
    string FactId, string Code, string? Description, int? DeclaredCount, string? SheetId, string? Handle,
    string Evidence, double Confidence, Provenance Provenance);

public sealed record LegendInstanceFact(
    string FactId, string Code, string? SheetId, int? FloorNumber, int Count,
    IReadOnlyList<string> SampleHandles, int? DeclaredCount, int? Delta,
    string Evidence, double Confidence, Provenance Provenance);

public sealed record ArchResiduals(
    int OriginalTchCount, int ResidualTchCount, IReadOnlyList<ArchResidualClass> ResidualClasses);

public sealed record ArchFacts(
    IReadOnlyList<StoreyRecord> Storeys,
    IReadOnlyList<FloorEvidence> DesignNoteEvidence,
    IReadOnlyList<ElevationFact> Elevations,
    IReadOnlyList<StoreyHeightFact> StoreyHeights,
    IReadOnlyList<RoomDetailFact> Rooms,
    IReadOnlyList<AxisFact> Axes,
    IReadOnlyList<EnvelopeFact> Envelope,
    IReadOnlyList<LegendDefFact> LegendDefs,
    IReadOnlyList<LegendInstanceFact> LegendInstances,
    IReadOnlyList<string> UnassignedRoomTexts,
    IReadOnlyList<string> AmbiguousAxisLabels,
    ArchResiduals Residuals,
    ArchCoverage Coverage,
    IReadOnlyList<string> Warnings);
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~ArchInfoModelTests"`
Expected: PASS（3/3）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Core/ArchInfo/ArchInfoModel.cs tests/CadAgent.Core.Tests/ArchInfoModelTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(archinfo): Core 契约记录与稳定 FactId"
```


---

### Task 2: 层名路由规则模型 + 加载器 + 内置默认表

**Files:**
- Create: `src/CadAgent.Core/ArchInfo/ArchRules.cs`
- Create: `rules/arch-default.yaml`
- Modify: `src/CadAgent.Core/CadAgent.Core.csproj`（加一行 EmbeddedResource）
- Test: `tests/CadAgent.Core.Tests/ArchRulesTests.cs`

**Interfaces:**
- Consumes: `YamlDotNet`（Core 已有 16.2.1）、既有 `InvalidRuleException`。
- Produces: `ArchRouteTarget`、`ArchLayerRoute`、`ArchRoomKeyword`、`ArchRuleSet`（含 `Empty`/`Merge`）、`ArchRuleMatcher.Match(rules, layerName)`、`ArchRuleLoader.LoadYaml/LoadDefault/TryLoadYamlOrFallback`、`ArchRuleSources.Load(agentDir, rulesPath, warnings)`——Task 3-9 用 `Match` 做层名路由，Task 5 用 `RoomKeywords` 做功能分类。

- [ ] **Step 1: 写失败测试**

```csharp
using CadAgent.Core;

namespace CadAgent.Core.Tests;

public class ArchRulesTests
{
    private const string Sample = """
version: 1
routes:
  - { pattern: "A-WALL", target: wall }
  - { pattern: "HT-A-*", target: ignore }
roomKeywords:
  - { keyword: "变配电", function: electricalRoom, electricalRelevant: true }
""";

    [Fact]
    public void LoadYaml_ParsesRoutesAndKeywords()
    {
        var set = ArchRuleLoader.LoadYaml(Sample);
        Assert.Equal(2, set.Routes.Count);
        Assert.Equal(ArchRouteTarget.Wall, set.Routes[0].Target);
        Assert.False(set.Routes[0].IsGlob);
        Assert.True(set.Routes[1].IsGlob);
        Assert.Single(set.RoomKeywords);
        Assert.True(set.RoomKeywords[0].ElectricalRelevant);
    }

    [Fact]
    public void Match_ExactBeatsGlob_AndIsCaseInsensitive()
    {
        var set = ArchRuleLoader.LoadYaml(Sample);
        Assert.Equal(ArchRouteTarget.Wall, ArchRuleMatcher.Match(set, "a-wall")!.Target);
        Assert.Equal(ArchRouteTarget.Ignore, ArchRuleMatcher.Match(set, "HT-A-Door")!.Target);
        Assert.Null(ArchRuleMatcher.Match(set, "RANDOM_LAYER"));
    }

    [Fact]
    public void LoadYaml_RejectsUnknownTargetAndNumericTargetAndEmptyPattern()
    {
        Assert.Throws<InvalidRuleException>(() => ArchRuleLoader.LoadYaml("routes:\n  - { pattern: X, target: bogus }"));
        Assert.Throws<InvalidRuleException>(() => ArchRuleLoader.LoadYaml("routes:\n  - { pattern: X, target: 3 }"));
        Assert.Throws<InvalidRuleException>(() => ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"\", target: wall }"));
    }

    [Fact]
    public void Merge_KeepsOverrideFirst_ForExactThenGlob()
    {
        var baseSet = ArchRuleLoader.LoadYaml(Sample);
        var over = ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"HT-A-Door\", target: door }");
        var merged = ArchRuleSet.Merge(new[] { over, baseSet });
        Assert.Equal(ArchRouteTarget.Door, ArchRuleMatcher.Match(merged, "HT-A-Door")!.Target);
        Assert.Equal(ArchRouteTarget.Wall, ArchRuleMatcher.Match(merged, "A-WALL")!.Target);
    }

    [Fact]
    public void LoadDefault_ReadsEmbeddedTable_AndCoversReconLayers()
    {
        var set = ArchRuleLoader.LoadDefault();
        Assert.NotEmpty(set.Routes);
        foreach (var layer in new[] { "A-WALL", "A-CURTWALL", "A-STAIR", "A-EVTR", "AXIS", "A-ANN0-ELEV", "A-SPACE", "面积计算", "0-0-BORD" })
            Assert.NotNull(ArchRuleMatcher.Match(set, layer));
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~ArchRulesTests"`
Expected: FAIL（类型不存在，CS0246）

- [ ] **Step 3: 实现规则模型与加载器**

```csharp
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace CadAgent.Core;

/// <summary>层名路由目标（spec §5；未列出=不路由，进 Warnings）。</summary>
public enum ArchRouteTarget
{
    Wall, CurtainWall, Door, Window, Opening, Column, Stair, Elevator, PipeWell,
    AxisLine, AxisLabel, ElevationText, RoomLabel, RoomArea, TitleBlock, DimensionText, Ignore,
}

/// <summary>单条路由：Pattern 为层名（精确）或 glob（含 * / ?）；IsGlob 加载期按是否含通配符判定。</summary>
public sealed record ArchLayerRoute(string Pattern, ArchRouteTarget Target, bool IsGlob);

public sealed record ArchRoomKeyword(string Keyword, RoomFunction Function, bool ElectricalRelevant);

/// <summary>规则集（精确与 glob 各保持原相对顺序；Match 先精确后 glob）。</summary>
public sealed record ArchRuleSet(IReadOnlyList<ArchLayerRoute> Routes, IReadOnlyList<ArchRoomKeyword> RoomKeywords)
{
    public static ArchRuleSet Empty { get; } = new(Array.Empty<ArchLayerRoute>(), Array.Empty<ArchRoomKeyword>());

    public static ArchRuleSet Merge(IEnumerable<ArchRuleSet> sets) => new(
        sets.SelectMany(s => s.Routes).ToList(),
        sets.SelectMany(s => s.RoomKeywords).ToList());
}

public static class ArchRuleMatcher
{
    public static ArchLayerRoute? Match(ArchRuleSet rules, string layerName)
    {
        if (string.IsNullOrEmpty(layerName)) return null;
        foreach (var r in rules.Routes.Where(r => !r.IsGlob))
            if (string.Equals(r.Pattern, layerName, StringComparison.OrdinalIgnoreCase)) return r;
        foreach (var r in rules.Routes.Where(r => r.IsGlob))
            if (GlobToRegex(r.Pattern).IsMatch(layerName)) return r;
        return null;
    }

    private static Regex GlobToRegex(string pattern)
    {
        var escaped = Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".");
        return new Regex("^" + escaped + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}

public static class ArchRuleLoader
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance).Build();

    private sealed class RuleSetDto
    {
        public int Version { get; set; }
        public List<RouteDto?>? Routes { get; set; }
        public List<KeywordDto?>? RoomKeywords { get; set; }
    }

    private sealed class RouteDto
    {
        public string? Pattern { get; set; }
        public string? Target { get; set; }
    }

    private sealed class KeywordDto
    {
        public string? Keyword { get; set; }
        public string? Function { get; set; }
        public bool ElectricalRelevant { get; set; }
    }

    /// <summary>测试缝：非 null 时 LoadDefault 用它代替嵌入资源。</summary>
    internal static Func<string?>? DefaultYamlSourceForTests;

    public static ArchRuleSet LoadYaml(string yaml)
    {
        RuleSetDto? dto;
        try { dto = Deserializer.Deserialize<RuleSetDto>(yaml); }
        catch (YamlException ex) { throw new InvalidRuleException($"invalid arch-rules YAML (line {ex.Start.Line}): {ex.Message}", ex); }
        if (dto is null) throw new InvalidRuleException("invalid arch-rules YAML: empty document");

        var routes = new List<ArchLayerRoute>();
        foreach (var r in dto.Routes ?? new List<RouteDto?>())
        {
            if (r is null) throw new InvalidRuleException("routes[] 项不可为 null");
            if (string.IsNullOrWhiteSpace(r.Pattern)) throw new InvalidRuleException("routes[].pattern 不能为空");
            // TryParse 会把数字/逗号列表解析为数值——IsDefined 否决越界、名字回环否决非字面名（与 BaseRuleLoader 同款守卫）
            if (!Enum.TryParse<ArchRouteTarget>(r.Target, ignoreCase: true, out var target)
                || !Enum.IsDefined(typeof(ArchRouteTarget), target)
                || !string.Equals(target.ToString(), r.Target, StringComparison.OrdinalIgnoreCase))
                throw new InvalidRuleException($"routes[].target 非法: '{r.Target}'");
            routes.Add(new ArchLayerRoute(r.Pattern, target, r.Pattern.Contains('*') || r.Pattern.Contains('?')));
        }

        var keywords = new List<ArchRoomKeyword>();
        foreach (var k in dto.RoomKeywords ?? new List<KeywordDto?>())
        {
            if (k is null || string.IsNullOrWhiteSpace(k.Keyword)) throw new InvalidRuleException("roomKeywords[].keyword 不能为空");
            if (!Enum.TryParse<RoomFunction>(k.Function, ignoreCase: true, out var fn)
                || !Enum.IsDefined(typeof(RoomFunction), fn)
                || !string.Equals(fn.ToString(), k.Function, StringComparison.OrdinalIgnoreCase))
                throw new InvalidRuleException($"roomKeywords[].function 非法: '{k.Function}'");
            keywords.Add(new ArchRoomKeyword(k.Keyword, fn, k.ElectricalRelevant));
        }

        return new ArchRuleSet(routes, keywords);
    }

    public static ArchRuleSet LoadDefault()
    {
        var src = DefaultYamlSourceForTests?.Invoke();
        if (src is not null) return LoadYaml(src);
        using var stream = typeof(ArchRuleLoader).Assembly.GetManifestResourceStream("cadagent.arch.default.yaml")
            ?? throw new InvalidRuleException("内置 arch-default.yaml 缺失（LogicalName 必须精确为 cadagent.arch.default.yaml）");
        using var reader = new StreamReader(stream);
        return LoadYaml(reader.ReadToEnd());
    }

    public static ArchRuleSet TryLoadYamlOrFallback(string? yaml, List<string> warnings)
    {
        if (yaml is null) return LoadDefault();
        try { return LoadYaml(yaml); }
        catch (InvalidRuleException ex) { warnings.Add($"arch-rules 加载失败，已回退内置默认表: {ex.Message}"); return LoadDefault(); }
    }
}

/// <summary>三层来源（默认 ← 项目 ← --rules），后层优先。</summary>
public static class ArchRuleSources
{
    public static ArchRuleSet Load(string agentDir, string? rulesPath, List<string> warnings)
    {
        var sets = new List<ArchRuleSet> { ArchRuleLoader.LoadDefault() };
        // agentDir 已是 <project>/.cadagent（CommandRouter.Run 拼接），项目规则直接放其下
        var projectPath = Path.Combine(agentDir, "arch-rules.yaml");
        if (File.Exists(projectPath))
        {
            try { sets.Add(ArchRuleLoader.LoadYaml(File.ReadAllText(projectPath))); }
            catch (InvalidRuleException ex) { warnings.Add($"项目 arch-rules.yaml 忽略: {ex.Message}"); }
        }
        if (!string.IsNullOrWhiteSpace(rulesPath) && File.Exists(rulesPath))
        {
            try { sets.Add(ArchRuleLoader.LoadYaml(File.ReadAllText(rulesPath))); }
            catch (InvalidRuleException ex) { warnings.Add($"--rules 忽略: {ex.Message}"); }
        }
        return ArchRuleSet.Merge(sets.Reverse<ArchRuleSet>());
    }
}
```

- [ ] **Step 4: 写内置默认表**

`rules/arch-default.yaml`（层名来自 2026-12-17 侦察实测的僵尸层分布）：

```yaml
version: 1
routes:
  - { pattern: "A-WALL", target: wall }
  - { pattern: "WALL", target: wall }
  - { pattern: "HT-A-Wall", target: wall }
  - { pattern: "A-CURTWALL", target: curtainWall }
  - { pattern: "HT-A-Wall-Curt", target: curtainWall }
  - { pattern: "A-COLUMN", target: column }
  - { pattern: "HT-S-Cols", target: column }
  - { pattern: "HT-A-Door", target: door }
  - { pattern: "A-WBLK", target: door }
  - { pattern: "A-WINDOW", target: window }
  - { pattern: "A-WINDOW-TEXT", target: window }
  - { pattern: "HT-A-Wind-Iden", target: window }
  - { pattern: "A-STAIR", target: stair }
  - { pattern: "A-EVTR", target: elevator }
  - { pattern: "AXIS", target: axisLine }
  - { pattern: "A-0-AXIS", target: axisLine }
  - { pattern: "HT-A-Grid-Iden", target: axisLine }
  - { pattern: "A-AXIS_TEXT", target: axisLabel }
  - { pattern: "AXIS_TEXT", target: axisLabel }
  - { pattern: "HT-A-Grid-Text", target: axisLabel }
  - { pattern: "A-ANN0-ELEV", target: elevationText }
  - { pattern: "DIM_ELEV", target: elevationText }
  - { pattern: "A-SPACE", target: roomLabel }
  - { pattern: "HT-A-Spac-Iden", target: roomLabel }
  - { pattern: "SPACE_HATCH", target: roomArea }
  - { pattern: "面积计算", target: roomArea }
  - { pattern: "0-0-BORD", target: titleBlock }
  - { pattern: "图框", target: titleBlock }
  - { pattern: "PUB_DIM", target: dimensionText }
  - { pattern: "DIM_SYMB", target: dimensionText }
  - { pattern: "A-ANNO-DIMS", target: dimensionText }
roomKeywords:
  - { keyword: "变配电", function: electricalRoom, electricalRelevant: true }
  - { keyword: "配电", function: electricalRoom, electricalRelevant: true }
  - { keyword: "消防控制", function: fireControl, electricalRelevant: true }
  - { keyword: "机房", function: equipmentRoom, electricalRelevant: true }
  - { keyword: "卫生间", function: toilet }
  - { keyword: "商铺", function: shop }
  - { keyword: "楼梯", function: stair }
  - { keyword: "办公", function: office }
  - { keyword: "车库", function: garage }
```

- [ ] **Step 5: 接嵌入资源**

`src/CadAgent.Core/CadAgent.Core.csproj` 的 EmbeddedResource ItemGroup 末尾加一行：

```xml
    <!-- LogicalName 必须精确为 cadagent.arch.default.yaml（ArchRuleLoader.LoadDefault 按此名取流；
         默认命名空间前缀会静默失配 → LoadDefault 恒抛）。 -->
    <EmbeddedResource Include="..\..\rules\arch-default.yaml" LogicalName="cadagent.arch.default.yaml" />
```

- [ ] **Step 6: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~ArchRulesTests"`
Expected: PASS（5/5）

- [ ] **Step 7: 提交**

```bash
git add src/CadAgent.Core/ArchInfo/ArchRules.cs rules/arch-default.yaml src/CadAgent.Core/CadAgent.Core.csproj tests/CadAgent.Core.Tests/ArchRulesTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(archinfo): 层名路由规则模型+加载器+内置默认表"
```


---

### Task 3: ArchInfoContext（离线读图 + 实体流 + Coverage/Residuals）

**Files:**
- Create: `src/CadAgent.Data/ArchInfo/ArchInfoContext.cs`
- Create: `src/CadAgent.Data/ArchInfo/ArchText.cs`
- Test: `tests/CadAgent.Data.Tests/ArchInfo/ArchInfoContextTests.cs`

**Interfaces:**
- Consumes: `DrawingSession`（`.Doc`/`.Sheets`/`.Unparsed`）、`BlockWalker.Walk(doc, sheets)`、`UnparsedCensus.Classes/TotalCount`、`ArchRuleSet`/`ArchRuleMatcher`（Task 2）、`ArchResiduals`/`ArchResidualClass`/`ArchCoverage`（Task 1）。
- Produces: `ArchInfoContext.Build(exploded, original, rules)`（`original == null` → `Degraded`）、`ArchInfoContext.PartialResidualRatio`、`ArchText.TryGet(Entity)`（文本取值，MText/ATTRIB 先于 TextEntity）——Task 4-9 的统一入口。

- [ ] **Step 1: 写失败测试**

```csharp
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;
using CSMath;

namespace CadAgent.Data.Tests;

public class ArchInfoContextTests : IDisposable
{
    private readonly string _path = DxfFixture.CreateTempDxf(doc =>
    {
        doc.Layers.Add(new Layer("A-WALL"));
        doc.Layers.Add(new Layer("RANDOM_LAYER"));
        var wall = doc.Layers.First(l => l.Name == "A-WALL");
        var rnd = doc.Layers.First(l => l.Name == "RANDOM_LAYER");
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(6000, 0), Layer = wall });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 100), Value = "±0.000", Height = 300, Layer = wall });
        doc.Entities.Add(new MText { InsertPoint = (XYZ)new XY(0, 200), Value = "商铺", Height = 300, Layer = rnd });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 300), EndPoint = (XYZ)new XY(100, 300), Layer = rnd });
    });

    public void Dispose() => File.Delete(_path);

    private static ArchRuleSet Rules() => ArchRuleLoader.LoadYaml(
        "routes:\n  - { pattern: \"A-WALL\", target: wall }");

    [Fact]
    public void Build_OriginalNull_IsDegraded_AndWalksEntities()
    {
        var ctx = ArchInfoContext.Build(DrawingSession.Load(_path), original: null, Rules());
        Assert.Equal(ArchCoverage.Degraded, ctx.Coverage);
        Assert.Equal(4, ctx.Walked.Count);
        Assert.Equal(0, ctx.Residuals.OriginalTchCount);
    }

    [Fact]
    public void Build_UnroutedLayers_GoToWarnings_NotSilentlyDropped()
    {
        var ctx = ArchInfoContext.Build(DrawingSession.Load(_path), original: null, Rules());
        Assert.Contains(ctx.Warnings, w => w.Contains("RANDOM_LAYER"));
    }

    [Fact]
    public void Build_ResidualRatio_Above10Percent_IsPartial_AtOrBelow_IsExploded()
    {
        var orig = DrawingSession.Load(_path);
        var exploded = DrawingSession.Load(_path);
        // 注入 census：Build 只读 Unparsed.Classes/TotalCount，这里用测试缝覆盖计数
        var ctxPartial = ArchInfoContext.Build(exploded, orig, Rules(),
            censusOverride: new ArchResiduals(2177, 300, Array.Empty<ArchResidualClass>()));
        Assert.Equal(ArchCoverage.Partial, ctxPartial.Coverage);

        var ctxExploded = ArchInfoContext.Build(exploded, orig, Rules(),
            censusOverride: new ArchResiduals(2177, 110, Array.Empty<ArchResidualClass>()));
        Assert.Equal(ArchCoverage.Exploded, ctxExploded.Coverage);
    }

    [Fact]
    public void ArchText_TryGet_ReadsTextMTextAndAttribute()
    {
        Assert.Equal("±0.000", ArchText.TryGet(new TextEntity { Value = "±0.000" }));
        Assert.Equal("商铺", ArchText.TryGet(new MText { Value = "商铺" }));
        Assert.Equal("M1", ArchText.TryGet(new AttributeEntity { Value = "M1" }));
        Assert.Null(ArchText.TryGet(new Line()));
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~ArchInfoContextTests"`
Expected: FAIL（类型不存在）

- [ ] **Step 3: 实现 ArchText**

```csharp
using ACadSharp.Entities;

namespace CadAgent.Data.ArchInfo;

/// <summary>
/// 实体文本取值。**分支顺序铁律**：MText / AttributeEntity 必须先于 TextEntity
/// （见 TextHandlers.cs:100 注释——顺序错会漏 MText）。
/// </summary>
public static class ArchText
{
    public static string? TryGet(Entity entity) => entity switch
    {
        MText m => m.Value,
        AttributeEntity a => a.Value,
        TextEntity t => t.Value,
        _ => null,
    };
}
```

- [ ] **Step 4: 实现 ArchInfoContext**

```csharp
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.ArchInfo;

/// <summary>
/// ②离线段统一上下文（spec §3）：一次块遍历 + 幅面 + 规则 + census 残留 + Coverage 三态。
/// R2：残留/原图 &gt; 10% 记 Partial；original == null（未炸开）记 Degraded。
/// R3：未路由图层 Top10 进 Warnings，不静默丢弃（不变量 3）。
/// </summary>
public sealed record ArchInfoContext(
    DrawingSession Session,
    IReadOnlyList<WalkedEntity> Walked,
    IReadOnlyList<SheetRecord> Sheets,
    ArchRuleSet Rules,
    ArchResiduals Residuals,
    ArchCoverage Coverage,
    IReadOnlyList<string> Warnings)
{
    public const double PartialResidualRatio = 0.10;
    private const int MaxWarningLayers = 10;

    /// <summary>censusOverride 仅供测试注入计数（生产从两个 session 的 Unparsed 读）。</summary>
    public static ArchInfoContext Build(DrawingSession exploded, DrawingSession? original, ArchRuleSet rules,
        ArchResiduals? censusOverride = null)
    {
        var walked = BlockWalker.Walk(exploded.Doc, exploded.Sheets).ToList();
        var residuals = censusOverride ?? ReadResiduals(exploded, original);
        var coverage = original is null
            ? ArchCoverage.Degraded
            : residuals.OriginalTchCount > 0 && (double)residuals.ResidualTchCount / residuals.OriginalTchCount > PartialResidualRatio
                ? ArchCoverage.Partial
                : ArchCoverage.Exploded;

        var warnings = new List<string>();
        var unrouted = walked
            .Where(w => ArchRuleMatcher.Match(rules, w.CanonicalLayer) is null)
            .GroupBy(w => w.CanonicalLayer, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Take(MaxWarningLayers)
            .Select(g => $"未路由图层 '{g.Key}'（{g.Count()} 实体）");
        warnings.AddRange(unrouted);

        return new ArchInfoContext(exploded, walked, exploded.Sheets, rules, residuals, coverage, warnings);
    }

    private static ArchResiduals ReadResiduals(DrawingSession exploded, DrawingSession? original)
    {
        var residual = exploded.Unparsed;
        var classes = residual.Classes
            .Select(c => new ArchResidualClass(c.CppClassName, c.Count))
            .OrderByDescending(c => c.Count)
            .ToList();
        var originalCount = original?.Unparsed.TotalCount ?? 0;
        return new ArchResiduals(originalCount, residual.TotalCount, classes);
    }
}
```

- [ ] **Step 5: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~ArchInfoContextTests"`
Expected: PASS（4/4）

- [ ] **Step 6: 提交**

```bash
git add src/CadAgent.Data/ArchInfo/ArchInfoContext.cs src/CadAgent.Data/ArchInfo/ArchText.cs tests/CadAgent.Data.Tests/ArchInfo/ArchInfoContextTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(archinfo): 离线上下文+Coverage三态+文本取值助手"
```


---

### Task 4: 标高与层高提取（ElevationExtractor）

**Files:**
- Create: `src/CadAgent.Data/ArchInfo/ElevationExtractor.cs`
- Test: `tests/CadAgent.Data.Tests/ArchInfo/ElevationExtractorTests.cs`

**Interfaces:**
- Consumes: `ArchInfoContext`（Task 3）、`ArchText`、`ArchRuleMatcher`（Task 2）、`StoreyParser.Parse(SheetRecord)`（既有 #6）、`ArchFactId`/`ArchConfidence`（Task 1）。
- Produces: `ElevationExtractor.Extract(ctx) → ElevationResult(IReadOnlyList<ElevationFact> Elevations, IReadOnlyList<StoreyHeightFact> Heights, IReadOnlyList<string> Warnings)`——Task 9 组装消费。

- [ ] **Step 1: 写失败测试**

```csharp
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;
using CSMath;

namespace CadAgent.Data.Tests;

public class ElevationExtractorTests : IDisposable
{
    private readonly string _path = DxfFixture.CreateTempDxf(doc =>
    {
        doc.Layers.Add(new Layer("A-ANN0-ELEV"));
        doc.Layers.Add(new Layer("A-WALL"));
        var elev = doc.Layers.First(l => l.Name == "A-ANN0-ELEV");
        var wall = doc.Layers.First(l => l.Name == "A-WALL");
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 0), Value = "±0.000", Height = 300, Layer = elev });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 1000), Value = "3.300", Height = 300, Layer = elev });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 2000), Value = "6.600", Height = 300, Layer = elev });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 3000), Value = "标高见说明", Height = 300, Layer = elev });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 4000), Value = "9.900", Height = 300, Layer = wall });
    });

    public void Dispose() => File.Delete(_path);

    private static ArchInfoContext Ctx() => ArchInfoContext.Build(DrawingSession.Load(_path), null,
        ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"A-ANN0-ELEV\", target: elevationText }\n  - { pattern: \"A-WALL\", target: wall }"));

    [Fact]
    public void Extract_OnlyRoutedLayers_ParsesValues()
    {
        var r = ElevationExtractor.Extract(Ctx());
        Assert.Equal(3, r.Elevations.Count);            // 9.900 在 A-WALL 上，不属标高
        Assert.Contains(r.Elevations, e => e.Text == "±0.000" && e.ValueMeters == 0.0);
        Assert.Contains(r.Elevations, e => e.Text == "6.600" && e.ValueMeters == 6.6);
    }

    [Fact]
    public void Extract_AdjacentDifferences_BecomeStoreyHeights()
    {
        var r = ElevationExtractor.Extract(Ctx());
        Assert.Equal(2, r.Heights.Count);
        Assert.All(r.Heights, h => Assert.Equal(3.3, h.HeightMeters!.Value, 3));
        Assert.All(r.Heights, h => Assert.Equal(ArchConfidence.Inferred, h.Confidence));
    }

    [Fact]
    public void Extract_UnparsableText_GoesToWarnings_NotFacts()
    {
        var r = ElevationExtractor.Extract(Ctx());
        Assert.Contains(r.Warnings, w => w.Contains("标高见说明"));
        Assert.DoesNotContain(r.Elevations, e => e.Text == "标高见说明");
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~ElevationExtractorTests"`
Expected: FAIL（类型不存在）

- [ ] **Step 3: 实现提取器**

```csharp
using System.Globalization;
using System.Text.RegularExpressions;
using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.ArchInfo;

public sealed record ElevationResult(
    IReadOnlyList<ElevationFact> Elevations,
    IReadOnlyList<StoreyHeightFact> Heights,
    IReadOnlyList<string> Warnings);

/// <summary>
/// 标高/层高（spec §5.1）：只吃 ElevationText 路由层的文字；相邻标高差=层高推断（置信 0.5）。
/// 无法解析的文字进 Warnings，不进事实（不变量 3）。
/// </summary>
public static class ElevationExtractor
{
    private static readonly Regex ValueRx = new(@"(?<v>[±+\-]?\s*\d+(?:\.\d+)?)", RegexOptions.Compiled);

    public static ElevationResult Extract(ArchInfoContext ctx)
    {
        var warnings = new List<string>();
        var elevations = new List<ElevationFact>();
        var ordinal = 0;

        foreach (var w in ctx.Walked)
        {
            if (ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target != ArchRouteTarget.ElevationText) continue;
            var text = ArchText.TryGet(w.Entity);
            if (string.IsNullOrWhiteSpace(text)) continue;

            var m = ValueRx.Match(text);
            var raw = m.Success ? m.Groups["v"].Value.Replace("±", "").Replace(" ", "") : null;
            if (raw is null || !double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
            {
                warnings.Add($"标高文字无法解析: '{text}'（{w.HandlePath}）");
                continue;
            }

            elevations.Add(new ElevationFact(
                ArchFactId.For("elevation", w.SheetId, w.HandlePath, ordinal++),
                w.SheetId, text, value, w.HandlePath, ArchConfidence.Rule, Provenance.LayerInference));
        }

        var heights = new List<StoreyHeightFact>();
        foreach (var group in elevations.GroupBy(e => e.SheetId))
        {
            var ordered = group.OrderByDescending(e => e.ValueMeters).ToList();
            var floors = FloorsFor(ctx, group.Key);
            for (var i = 0; i + 1 < ordered.Count; i++)
            {
                var upper = ordered[i];
                var lower = ordered[i + 1];
                var h = upper.ValueMeters - lower.ValueMeters;
                if (h <= 0) continue;
                heights.Add(new StoreyHeightFact(
                    ArchFactId.For("height", upper.SheetId, upper.Handle, heights.Count),
                    floors.Count == 1 ? floors[0] : null,
                    upper.ValueMeters, h, upper.SheetId,
                    $"相邻标高差 {upper.Text} - {lower.Text}",
                    ArchConfidence.Inferred, Provenance.GeometryInference));
            }
        }

        return new ElevationResult(elevations, heights, warnings);
    }

    private static IReadOnlyList<int> FloorsFor(ArchInfoContext ctx, string? sheetId)
    {
        var sheet = ctx.Sheets.FirstOrDefault(s => s.SheetId == sheetId);
        return sheet is null ? Array.Empty<int>() : StoreyParser.Parse(sheet).Floors;
    }
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~ElevationExtractorTests"`
Expected: PASS（3/3）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/ArchInfo/ElevationExtractor.cs tests/CadAgent.Data.Tests/ArchInfo/ElevationExtractorTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(archinfo): 标高与层高提取器"
```


---

### Task 5: 房间深化提取（RoomDetailExtractor）

**Files:**
- Create: `src/CadAgent.Data/ArchInfo/RoomDetailExtractor.cs`
- Test: `tests/CadAgent.Data.Tests/ArchInfo/RoomDetailExtractorTests.cs`

**Interfaces:**
- Consumes: `ArchInfoContext`、`ArchText`、`ArchRuleMatcher`、`ArchRuleSet.RoomKeywords`（Task 2）、`ArchFactId`。
- Produces: `RoomDetailExtractor.Extract(ctx) → RoomDetailResult(IReadOnlyList<RoomDetailFact> Rooms, IReadOnlyList<string> UnassignedTexts, IReadOnlyList<string> Warnings)`、`RoomDetailExtractor.MaxPairDistance`（房名-面积配对距离常量）。

- [ ] **Step 1: 写失败测试**

```csharp
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;
using CSMath;

namespace CadAgent.Data.Tests;

public class RoomDetailExtractorTests : IDisposable
{
    private readonly string _path = DxfFixture.CreateTempDxf(doc =>
    {
        doc.Layers.Add(new Layer("A-SPACE"));
        doc.Layers.Add(new Layer("面积计算"));
        var space = doc.Layers.First(l => l.Name == "A-SPACE");
        var area = doc.Layers.First(l => l.Name == "面积计算");
        // 房名 + 面积紧邻配对（16#1116 先例）
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 0), Value = "商铺", Height = 300, Layer = space });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(600, 0), Value = "61.64", Height = 300, Layer = area });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(50000, 0), Value = "变配电室", Height = 300, Layer = space });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(50600, 0), Value = "12.50", Height = 300, Layer = area });
        // 无面积、无闭合多段线 → 未归属
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(90000, 0), Value = "卫生间预留点位", Height = 300, Layer = space });
    });

    public void Dispose() => File.Delete(_path);

    private static ArchInfoContext Ctx() => ArchInfoContext.Build(DrawingSession.Load(_path), null,
        ArchRuleLoader.LoadYaml("""
routes:
  - { pattern: "A-SPACE", target: roomLabel }
  - { pattern: "面积计算", target: roomArea }
roomKeywords:
  - { keyword: "变配电", function: electricalRoom, electricalRelevant: true }
  - { keyword: "商铺", function: shop }
"""));

    [Fact]
    public void Extract_PairsNameWithNearestArea_AndClassifies()
    {
        var r = RoomDetailExtractor.Extract(Ctx());
        var shop = r.Rooms.Single(x => x.Name == "商铺");
        Assert.Equal(61.64, shop.AreaM2!.Value, 2);
        Assert.Equal(RoomFunction.Shop, shop.Function);
        Assert.False(shop.ElectricalRelevant);

        var elec = r.Rooms.Single(x => x.Name == "变配电室");
        Assert.Equal(RoomFunction.ElectricalRoom, elec.Function);
        Assert.True(elec.ElectricalRelevant);
    }

    [Fact]
    public void Extract_NameWithoutArea_GoesToUnassigned_NotDropped()
    {
        var r = RoomDetailExtractor.Extract(Ctx());
        Assert.Contains("卫生间预留点位", r.UnassignedTexts);
        Assert.DoesNotContain(r.Rooms, x => x.Name == "卫生间预留点位");
    }

    [Fact]
    public void Extract_ClosedPolylineOnRoomAreaLayer_ProvidesGeometricAreaFallback()
    {
        // 几何兜底：房名落在闭合多段线内时，面积=多边形面积（mm²→m²）
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Layers.Add(new Layer("A-SPACE"));
            doc.Layers.Add(new Layer("面积计算"));
            var space = doc.Layers.First(l => l.Name == "A-SPACE");
            var area = doc.Layers.First(l => l.Name == "面积计算");
            var poly = new LwPolyline { Layer = area, IsClosed = true };
            poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(0, 0) });
            poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(4000, 0) });
            poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(4000, 2500) });
            poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(0, 2500) });
            doc.Entities.Add(poly);
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(1000, 1000), Value = "办公", Height = 300, Layer = space });
        });
        try
        {
            var ctx = ArchInfoContext.Build(DrawingSession.Load(path), null,
                ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"A-SPACE\", target: roomLabel }\n  - { pattern: \"面积计算\", target: roomArea }"));
            var room = RoomDetailExtractor.Extract(ctx).Rooms.Single(x => x.Name == "办公");
            Assert.Equal(10.0, room.AreaM2!.Value, 2);   // 4000×2500 mm² = 10 m²
            Assert.Equal(Provenance.GeometryInference, room.Provenance);
        }
        finally { File.Delete(path); }
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~RoomDetailExtractorTests"`
Expected: FAIL（类型不存在）

- [ ] **Step 3: 实现提取器**

```csharp
using System.Globalization;
using System.Text.RegularExpressions;
using ACadSharp.Entities;
using CadAgent.Core;

namespace CadAgent.Data.ArchInfo;

public sealed record RoomDetailResult(
    IReadOnlyList<RoomDetailFact> Rooms,
    IReadOnlyList<string> UnassignedTexts,
    IReadOnlyList<string> Warnings);

/// <summary>
/// 房间深化（spec §5.2）：房名+面积文字紧邻配对优先；闭合多段线几何面积兜底；
/// 功能分类走规则关键词表；配不上对的房名进 UnassignedTexts（不变量 3）。
/// </summary>
public static class RoomDetailExtractor
{
    public const double MaxPairDistance = 5000.0;
    private static readonly Regex AreaRx = new(@"^(?<v>\d+(?:\.\d+)?)\s*(?:m2|㎡|m²)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static RoomDetailResult Extract(ArchInfoContext ctx)
    {
        var warnings = new List<string>();
        var unassigned = new List<string>();
        var rooms = new List<RoomDetailFact>();

        var names = ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target == ArchRouteTarget.RoomLabel)
            .Select(w => (Walked: w, Text: ArchText.TryGet(w.Entity)))
            .Where(x => !string.IsNullOrWhiteSpace(x.Text) && !AreaRx.IsMatch(x.Text!))
            .ToList();

        var areaTexts = ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target == ArchRouteTarget.RoomArea)
            .Select(w => (Walked: w, Text: ArchText.TryGet(w.Entity)))
            .Where(x => x.Text is not null && AreaRx.IsMatch(x.Text))
            .ToList();

        var polys = ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target == ArchRouteTarget.RoomArea
                        && w.Entity is LwPolyline { IsClosed: true })
            .Select(w => (Walked: w, Points: w.WorldPoints.ToList()))
            .Where(p => p.Points.Count >= 3)
            .ToList();

        var ordinal = 0;
        foreach (var (nameWalked, nameText) in names)
        {
            var (fn, electrical) = Classify(ctx.Rules, nameText!);
            var nearest = areaTexts
                .Select(a => (a, Dist: Distance(nameWalked.WorldX, nameWalked.WorldY, a.Walked.WorldX, a.Walked.WorldY)))
                .Where(x => x.Dist <= MaxPairDistance)
                .OrderBy(x => x.Dist)
                .Select(x => x.a)
                .FirstOrDefault();

            if (nearest.Text is not null
                && double.TryParse(AreaRx.Match(nearest.Text).Groups["v"].Value,
                    NumberStyles.Float, CultureInfo.InvariantCulture, out var areaM2))
            {
                rooms.Add(new RoomDetailFact(
                    ArchFactId.For("room", nameWalked.SheetId, nameWalked.HandlePath, ordinal++),
                    nameText, areaM2, fn, electrical, nameWalked.SheetId, nameWalked.HandlePath,
                    new ArchPoint(nameWalked.WorldX, nameWalked.WorldY), null,
                    $"房名+面积紧邻配对（距离≤{MaxPairDistance}）",
                    ArchConfidence.Rule, Provenance.LayerInference));
                continue;
            }

            var poly = polys.FirstOrDefault(p => Contains(p.Points, nameWalked.WorldX, nameWalked.WorldY));
            if (poly.Points is not null)
            {
                rooms.Add(new RoomDetailFact(
                    ArchFactId.For("room", nameWalked.SheetId, nameWalked.HandlePath, ordinal++),
                    nameText, PolygonAreaM2(poly.Points), fn, electrical, nameWalked.SheetId, nameWalked.HandlePath,
                    new ArchPoint(nameWalked.WorldX, nameWalked.WorldY), BboxOf(poly.Points),
                    "闭合多段线几何面积兜底", ArchConfidence.Inferred, Provenance.GeometryInference));
                continue;
            }

            unassigned.Add(nameText!);
        }

        return new RoomDetailResult(rooms, unassigned, warnings);
    }

    private static (RoomFunction Fn, bool Electrical) Classify(ArchRuleSet rules, string name)
    {
        foreach (var k in rules.RoomKeywords)
            if (name.Contains(k.Keyword, StringComparison.OrdinalIgnoreCase))
                return (k.Function, k.ElectricalRelevant);
        return (RoomFunction.Unknown, false);
    }

    private static double Distance(double x1, double y1, double x2, double y2) =>
        Math.Sqrt((x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2));

    private static bool Contains(IReadOnlyList<(double X, double Y)> poly, double x, double y)
    {
        var inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var (xi, yi) = poly[i];
            var (xj, yj) = poly[j];
            if (yi > y != yj > y && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
        }
        return inside;
    }

    private static double PolygonAreaM2(IReadOnlyList<(double X, double Y)> poly)
    {
        double sum = 0;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            sum += (poly[j].X + poly[i].X) * (poly[j].Y - poly[i].Y);
        return Math.Abs(sum) / 2.0 / 1_000_000.0;   // mm² → m²
    }

    private static ArchBbox BboxOf(IReadOnlyList<(double X, double Y)> poly) => new(
        poly.Min(p => p.X), poly.Min(p => p.Y), poly.Max(p => p.X), poly.Max(p => p.Y));
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~RoomDetailExtractorTests"`
Expected: PASS（3/3）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/ArchInfo/RoomDetailExtractor.cs tests/CadAgent.Data.Tests/ArchInfo/RoomDetailExtractorTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(archinfo): 房间深化提取器（配对+几何兜底+功能分类）"
```


---

### Task 6: 轴网提取（AxisGridExtractor）

**Files:**
- Create: `src/CadAgent.Data/ArchInfo/AxisGridExtractor.cs`
- Test: `tests/CadAgent.Data.Tests/ArchInfo/AxisGridExtractorTests.cs`

**Interfaces:**
- Consumes: `ArchInfoContext`、`ArchText`、`ArchRuleMatcher`、`ArchFactId`。
- Produces: `AxisGridExtractor.Extract(ctx) → AxisGridResult(IReadOnlyList<AxisFact> Axes, IReadOnlyList<string> AmbiguousLabels, IReadOnlyList<string> Warnings)`、常量 `MaxSnapDistance`/`PositionTolerance`。

- [ ] **Step 1: 写失败测试**

```csharp
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;
using CSMath;

namespace CadAgent.Data.Tests;

public class AxisGridExtractorTests : IDisposable
{
    private static string Make(Func<CadDocument, Table, Table, Table> _ = null!) => DxfFixture.CreateTempDxf(doc =>
    {
        doc.Layers.Add(new Layer("AXIS"));
        doc.Layers.Add(new Layer("A-AXIS_TEXT"));
        doc.Layers.Add(new Layer("PUB_DIM"));
        var axis = doc.Layers.First(l => l.Name == "AXIS");
        var text = doc.Layers.First(l => l.Name == "A-AXIS_TEXT");
        var dim = doc.Layers.First(l => l.Name == "PUB_DIM");
        foreach (var x in new[] { 0.0, 6000.0, 12000.0 })
            doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(x, 0), EndPoint = (XYZ)new XY(x, 8000), Layer = axis });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(100, 8300), Value = "1", Height = 300, Layer = text });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(6100, 8300), Value = "2", Height = 300, Layer = text });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(12100, 8300), Value = "3", Height = 300, Layer = text });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(3000, 8500), Value = "6000", Height = 300, Layer = dim });
    });

    private readonly string _path = Make();

    public void Dispose() => File.Delete(_path);

    private static ArchRuleSet Rules() => ArchRuleLoader.LoadYaml("""
routes:
  - { pattern: "AXIS", target: axisLine }
  - { pattern: "A-AXIS_TEXT", target: axisLabel }
  - { pattern: "PUB_DIM", target: dimensionText }
""");

    [Fact]
    public void Extract_ClustersVerticalAxes_WithLabelsAndSpans()
    {
        var r = AxisGridExtractor.Extract(ArchInfoContext.Build(DrawingSession.Load(_path), null, Rules()));
        Assert.Equal(3, r.Axes.Count);
        Assert.All(r.Axes, a => Assert.False(a.IsHorizontal));
        Assert.Equal(new[] { "1", "2", "3" }, r.Axes.OrderBy(a => a.Position).Select(a => a.Label).ToArray());
        Assert.Equal(new[] { 6000.0, 6000.0 }, r.Axes.OrderBy(a => a.Position).First().Spans.ToArray());
    }

    [Fact]
    public void Extract_MatchingDimensionText_BecomesEvidenceAndRuleConfidence()
    {
        var r = AxisGridExtractor.Extract(ArchInfoContext.Build(DrawingSession.Load(_path), null, Rules()));
        var first = r.Axes.OrderBy(a => a.Position).First();
        Assert.Contains("6000", first.DimensionEvidence);
        Assert.Equal(ArchConfidence.Rule, first.Confidence);
    }

    [Fact]
    public void Extract_TwoDifferentLabelsOnSameAxis_GoesToAmbiguous_NotGuessed()
    {
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Layers.Add(new Layer("AXIS"));
            doc.Layers.Add(new Layer("A-AXIS_TEXT"));
            var axis = doc.Layers.First(l => l.Name == "AXIS");
            var text = doc.Layers.First(l => l.Name == "A-AXIS_TEXT");
            doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(0, 8000), Layer = axis });
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(100, 8300), Value = "1", Height = 300, Layer = text });
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(-100, 8300), Value = "1a", Height = 300, Layer = text });
        });
        try
        {
            var r = AxisGridExtractor.Extract(ArchInfoContext.Build(DrawingSession.Load(path), null, Rules()));
            Assert.Contains("1", r.AmbiguousLabels);
            Assert.Contains("1a", r.AmbiguousLabels);
            Assert.Null(r.Axes.Single().Label);
        }
        finally { File.Delete(path); }
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~AxisGridExtractorTests"`
Expected: FAIL（类型不存在）

- [ ] **Step 3: 实现提取器**

```csharp
using System.Globalization;
using System.Text.RegularExpressions;
using ACadSharp.Entities;
using CadAgent.Core;

namespace CadAgent.Data.ArchInfo;

public sealed record AxisGridResult(
    IReadOnlyList<AxisFact> Axes,
    IReadOnlyList<string> AmbiguousLabels,
    IReadOnlyList<string> Warnings);

/// <summary>
/// 轴网（spec §5.3）：轴线按方向+位置聚类；轴号吸附最近轴线端；轴距=相邻轴间距；
/// PUB_DIM 标注文字互核（有证据=0.95，无=0.5）；同轴多号进 AmbiguousLabels 绝不猜（不变量 3）。
/// </summary>
public static class AxisGridExtractor
{
    public const double MaxSnapDistance = 3000.0;
    public const double PositionTolerance = 1.0;
    private static readonly Regex LabelRx = new(@"^[A-Za-z0-9]{1,3}$", RegexOptions.Compiled);

    public static AxisGridResult Extract(ArchInfoContext ctx)
    {
        var ambiguous = new List<string>();
        var warnings = new List<string>();

        var labels = ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target == ArchRouteTarget.AxisLabel)
            .Select(w => (W: w, Text: ArchText.TryGet(w.Entity)))
            .Where(x => x.Text is not null && LabelRx.IsMatch(x.Text))
            .ToList();

        var dims = ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target == ArchRouteTarget.DimensionText)
            .Select(w => ArchText.TryGet(w.Entity))
            .Where(t => t is not null && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            .Select(t => (Text: t!, Value: double.Parse(t!, NumberStyles.Float, CultureInfo.InvariantCulture)))
            .ToList();

        var lines = ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target == ArchRouteTarget.AxisLine)
            .Where(w => w.Entity is Line or LwPolyline && w.WorldPoints.Count >= 2)
            .Select(w => (W: w, IsHorizontal: IsHorizontal(w), Pos: Position(w)))
            .ToList();

        var axes = new List<AxisFact>();
        var ordinal = 0;
        foreach (var group in lines.GroupBy(l => (l.IsHorizontal, Key: Math.Round(l.Pos / PositionTolerance))))
        {
            var ordered = group.OrderBy(l => l.Pos).ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                var cur = ordered[i];
                var spans = new List<double>();
                for (var j = i + 1; j < ordered.Count; j++)
                    spans.Add(Math.Abs(ordered[j].Pos - cur.Pos));

                var label = SnapLabel(labels, cur.W, ambiguous);
                var evidence = spans
                    .SelectMany(s => dims.Where(d => Math.Abs(d.Value - s) <= PositionTolerance).Select(d => d.Text))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                axes.Add(new AxisFact(
                    ArchFactId.For("axis", cur.W.SheetId, cur.W.HandlePath, ordinal++),
                    label, cur.IsHorizontal, cur.Pos, spans, cur.W.SheetId, cur.W.HandlePath, evidence,
                    evidence.Count > 0 ? ArchConfidence.Rule : ArchConfidence.Inferred,
                    Provenance.LayerInference));
            }
        }

        return new AxisGridResult(axes, ambiguous, warnings);
    }

    private static bool IsHorizontal(Semantic.WalkedEntity w)
    {
        var first = w.WorldPoints[0];
        var last = w.WorldPoints[^1];
        return Math.Abs(last.X - first.X) >= Math.Abs(last.Y - first.Y);
    }

    private static double Position(Semantic.WalkedEntity w) =>
        IsHorizontal(w) ? w.WorldPoints[0].Y : w.WorldPoints[0].X;

    private static string? SnapLabel(
        IReadOnlyList<(Semantic.WalkedEntity W, string? Text)> labels,
        Semantic.WalkedEntity axis,
        List<string> ambiguous)
    {
        var candidates = labels
            .Select(l => (l.Text, Dist: MinDistanceToAxis(axis, l.W)))
            .Where(x => x.Dist <= MaxSnapDistance)
            .OrderBy(x => x.Dist)
            .Select(x => x.Text!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (candidates.Count == 0) return null;
        if (candidates.Count > 1) { ambiguous.AddRange(candidates); return null; }
        return candidates[0];
    }

    private static double MinDistanceToAxis(Semantic.WalkedEntity axis, Semantic.WalkedEntity label)
    {
        var min = double.MaxValue;
        foreach (var p in axis.WorldPoints)
        {
            var d = Math.Sqrt((p.X - label.WorldX) * (p.X - label.WorldX) + (p.Y - label.WorldY) * (p.Y - label.WorldY));
            if (d < min) min = d;
        }
        return min;
    }
}
```

> 注：`Semantic.WalkedEntity` 实际命名空间为 `CadAgent.Data.Semantic`——实现时用 `using CadAgent.Data.Semantic;` 后直接写 `WalkedEntity`（上面签名中的 `Semantic.` 前缀仅为压缩篇幅，**不得照抄**）。

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~AxisGridExtractorTests"`
Expected: PASS（3/3）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/ArchInfo/AxisGridExtractor.cs tests/CadAgent.Data.Tests/ArchInfo/AxisGridExtractorTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(archinfo): 围护与垂直交通提取器（含门洞缺口）"
```


---

### Task 7: 围护与垂直交通提取（EnvelopeExtractor）

**Files:**
- Create: `src/CadAgent.Data/ArchInfo/EnvelopeExtractor.cs`
- Test: `tests/CadAgent.Data.Tests/ArchInfo/EnvelopeExtractorTests.cs`

**Interfaces:**
- Consumes: `ArchInfoContext`、`ArchRuleMatcher`（`ArchRouteTarget` → `ArchElementKind` 映射）、`ArchFactId`。
- Produces: `EnvelopeExtractor.Extract(ctx) → EnvelopeResult(IReadOnlyList<EnvelopeFact> Items, IReadOnlyList<string> Warnings)`、常量 `GapMin`/`GapMax`（洞口判定）。

- [ ] **Step 1: 写失败测试**

```csharp
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;
using CSMath;

namespace CadAgent.Data.Tests;

public class EnvelopeExtractorTests : IDisposable
{
    private readonly string _path = DxfFixture.CreateTempDxf(doc =>
    {
        foreach (var n in new[] { "A-WALL", "HT-A-Door", "A-WINDOW", "A-STAIR", "A-EVTR" })
            doc.Layers.Add(new Layer(n));
        var wall = doc.Layers.First(l => l.Name == "A-WALL");
        var door = doc.Layers.First(l => l.Name == "HT-A-Door");
        var win = doc.Layers.First(l => l.Name == "A-WINDOW");
        var stair = doc.Layers.First(l => l.Name == "A-STAIR");
        var evtr = doc.Layers.First(l => l.Name == "A-EVTR");
        // 一道墙中间留 900 门洞缺口
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(3000, 0), Layer = wall });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(3900, 0), EndPoint = (XYZ)new XY(9000, 0), Layer = wall });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(3000, 0), EndPoint = (XYZ)new XY(3900, 0), Layer = door });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(1000, 3000), EndPoint = (XYZ)new XY(2500, 3000), Layer = win });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 5000), EndPoint = (XYZ)new XY(2000, 5000), Layer = stair });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 6000), EndPoint = (XYZ)new XY(2000, 6000), Layer = evtr });
    });

    public void Dispose() => File.Delete(_path);

    private static ArchInfoContext Ctx() => ArchInfoContext.Build(DrawingSession.Load(_path), null,
        ArchRuleLoader.LoadYaml("""
routes:
  - { pattern: "A-WALL", target: wall }
  - { pattern: "HT-A-Door", target: door }
  - { pattern: "A-WINDOW", target: window }
  - { pattern: "A-STAIR", target: stair }
  - { pattern: "A-EVTR", target: elevator }
"""));

    [Fact]
    public void Extract_MapsLayersToKinds_WithBbox()
    {
        var r = EnvelopeExtractor.Extract(Ctx());
        Assert.Contains(r.Items, i => i.Kind == ArchElementKind.Wall && i.Layer == "A-WALL");
        Assert.Contains(r.Items, i => i.Kind == ArchElementKind.Door);
        Assert.Contains(r.Items, i => i.Kind == ArchElementKind.Window);
        Assert.Contains(r.Items, i => i.Kind == ArchElementKind.Stair);
        Assert.Contains(r.Items, i => i.Kind == ArchElementKind.Elevator);
        Assert.All(r.Items, i => Assert.NotNull(i.Bbox));
    }

    [Fact]
    public void Extract_CollinearWallGap_BecomesOpening()
    {
        var r = EnvelopeExtractor.Extract(Ctx());
        var openings = r.Items.Where(i => i.Kind == ArchElementKind.Opening).ToList();
        Assert.Single(openings);
        Assert.Equal(900, openings[0].Bbox!.MaxX - openings[0].Bbox!.MinX, 3);
    }

    [Fact]
    public void Extract_GapOutsideRange_IsNotOpening()
    {
        // 缺口 > GapMax（4000）不算洞口（避免把房间隔断误判成门洞）
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Layers.Add(new Layer("A-WALL"));
            var wall = doc.Layers.First(l => l.Name == "A-WALL");
            doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(1000, 0), Layer = wall });
            doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(9000, 0), EndPoint = (XYZ)new XY(10000, 0), Layer = wall });
        });
        try
        {
            var ctx = ArchInfoContext.Build(DrawingSession.Load(path), null,
                ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"A-WALL\", target: wall }"));
            Assert.DoesNotContain(EnvelopeExtractor.Extract(ctx).Items, i => i.Kind == ArchElementKind.Opening);
        }
        finally { File.Delete(path); }
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~EnvelopeExtractorTests"`
Expected: FAIL（类型不存在）

- [ ] **Step 3: 实现提取器**

```csharp
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.ArchInfo;

public sealed record EnvelopeResult(IReadOnlyList<EnvelopeFact> Items, IReadOnlyList<string> Warnings);

/// <summary>
/// 围护与垂直交通（spec §5.4）：层名路由→ArchElementKind；bbox 取世界坐标点集；
/// 共线墙段之间的缺口（GapMin..GapMax）=洞口（门洞缺口先例）。
/// </summary>
public static class EnvelopeExtractor
{
    public const double GapMin = 300.0;
    public const double GapMax = 4000.0;
    private const double CollinearTolerance = 1.0;

    private static readonly IReadOnlyDictionary<ArchRouteTarget, ArchElementKind> KindMap =
        new Dictionary<ArchRouteTarget, ArchElementKind>
        {
            [ArchRouteTarget.Wall] = ArchElementKind.Wall,
            [ArchRouteTarget.CurtainWall] = ArchElementKind.CurtainWall,
            [ArchRouteTarget.Door] = ArchElementKind.Door,
            [ArchRouteTarget.Window] = ArchElementKind.Window,
            [ArchRouteTarget.Opening] = ArchElementKind.Opening,
            [ArchRouteTarget.Column] = ArchElementKind.Column,
            [ArchRouteTarget.Stair] = ArchElementKind.Stair,
            [ArchRouteTarget.Elevator] = ArchElementKind.Elevator,
            [ArchRouteTarget.PipeWell] = ArchElementKind.PipeWell,
        };

    public static EnvelopeResult Extract(ArchInfoContext ctx)
    {
        var items = new List<EnvelopeFact>();
        var ordinal = 0;

        foreach (var w in ctx.Walked)
        {
            var route = ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer);
            if (route is null || !KindMap.TryGetValue(route.Target, out var kind)) continue;
            if (w.WorldPoints.Count == 0) continue;

            items.Add(new EnvelopeFact(
                ArchFactId.For("envelope", w.SheetId, w.HandlePath, ordinal++),
                kind, w.CanonicalLayer, w.SheetId, w.HandlePath, BboxOf(w.WorldPoints),
                $"层名路由 '{w.CanonicalLayer}' → {kind}", ArchConfidence.Rule, Provenance.LayerInference));
        }

        items.AddRange(DetectOpenings(ctx, ref ordinal));
        return new EnvelopeResult(items, Array.Empty<string>());
    }

    private static IEnumerable<EnvelopeFact> DetectOpenings(ArchInfoContext ctx, ref int ordinal)
    {
        var walls = ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target == ArchRouteTarget.Wall
                        && w.Entity is Line && w.WorldPoints.Count >= 2)
            .Select(w => (W: w, Horizontal: IsHorizontal(w), Pos: IsHorizontal(w) ? w.WorldPoints[0].Y : w.WorldPoints[0].X,
                          Start: IsHorizontal(w) ? Math.Min(w.WorldPoints[0].X, w.WorldPoints[^1].X) : Math.Min(w.WorldPoints[0].Y, w.WorldPoints[^1].Y),
                          End: IsHorizontal(w) ? Math.Max(w.WorldPoints[0].X, w.WorldPoints[^1].X) : Math.Max(w.WorldPoints[0].Y, w.WorldPoints[^1].Y)))
            .ToList();

        foreach (var group in walls.GroupBy(x => (x.Horizontal, Key: Math.Round(x.Pos / CollinearTolerance))))
        {
            var ordered = group.OrderBy(x => x.Start).ToList();
            for (var i = 0; i + 1 < ordered.Count; i++)
            {
                var gap = ordered[i + 1].Start - ordered[i].End;
                if (gap < GapMin || gap > GapMax) continue;

                var sheetId = ordered[i].W.SheetId;
                var bbox = ordered[i].Horizontal
                    ? new ArchBbox(ordered[i].End, ordered[i].Pos, ordered[i + 1].Start, ordered[i].Pos)
                    : new ArchBbox(ordered[i].Pos, ordered[i].End, ordered[i].Pos, ordered[i + 1].Start);

                yield return new EnvelopeFact(
                    ArchFactId.For("opening", sheetId, ordered[i].W.HandlePath, ordinal++),
                    ArchElementKind.Opening, ordered[i].W.CanonicalLayer, sheetId, ordered[i].W.HandlePath, bbox,
                    $"共线墙段缺口 {gap:F0}（{GapMin:F0}..{GapMax:F0}）",
                    ArchConfidence.Inferred, Provenance.GeometryInference);
            }
        }
    }

    private static bool IsHorizontal(WalkedEntity w)
    {
        var first = w.WorldPoints[0];
        var last = w.WorldPoints[^1];
        return Math.Abs(last.X - first.X) >= Math.Abs(last.Y - first.Y);
    }

    private static ArchBbox BboxOf(IReadOnlyList<(double X, double Y)> pts) => new(
        pts.Min(p => p.X), pts.Min(p => p.Y), pts.Max(p => p.X), pts.Max(p => p.Y));
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~EnvelopeExtractorTests"`
Expected: PASS（3/3）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/ArchInfo/EnvelopeExtractor.cs tests/CadAgent.Data.Tests/ArchInfo/EnvelopeExtractorTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(archinfo): 围护与垂直交通提取器（含门洞缺口）"
```


---

### Task 8: 图例定义→实例按层对账（LegendAccountingExtractor）

**Files:**
- Create: `src/CadAgent.Data/ArchInfo/LegendAccountingExtractor.cs`
- Test: `tests/CadAgent.Data.Tests/ArchInfo/LegendAccountingExtractorTests.cs`

**Interfaces:**
- Consumes: `ArchInfoContext`、`ArchText`、`ArchRuleMatcher`、`StoreyParser.Parse`（楼层归属）、`ArchFactId`。
- Produces: `LegendAccountingExtractor.Extract(ctx) → LegendResult(IReadOnlyList<LegendDefFact> Defs, IReadOnlyList<LegendInstanceFact> Instances, IReadOnlyList<string> Warnings)`、常量 `MaxSampleHandles`。

- [ ] **Step 1: 写失败测试**

```csharp
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;
using CSMath;

namespace CadAgent.Data.Tests;

public class LegendAccountingExtractorTests : IDisposable
{
    private readonly string _path = DxfFixture.CreateTempDxf(doc =>
    {
        foreach (var n in new[] { "0-0-BORD", "A-WINDOW-TEXT" }) doc.Layers.Add(new Layer(n));
        var bord = doc.Layers.First(l => l.Name == "0-0-BORD");
        var mark = doc.Layers.First(l => l.Name == "A-WINDOW-TEXT");
        // 图框区（y<2000 为图框区）：定义行
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(10000, 0), Layer = bord });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 2000), EndPoint = (XYZ)new XY(10000, 2000), Layer = bord });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(100, 1000), Value = "M1 900x2100 6", Height = 200, Layer = bord });
        // 图中实例（y>2000）：M1×3、C2×1（C2 无定义）
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(1000, 5000), Value = "M1", Height = 200, Layer = mark });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(2000, 5000), Value = "M1", Height = 200, Layer = mark });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(3000, 5000), Value = "M1", Height = 200, Layer = mark });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(4000, 5000), Value = "C2", Height = 200, Layer = mark });
    });

    public void Dispose() => File.Delete(_path);

    private static ArchInfoContext Ctx() => ArchInfoContext.Build(DrawingSession.Load(_path), null,
        ArchRuleLoader.LoadYaml("""
routes:
  - { pattern: "0-0-BORD", target: titleBlock }
  - { pattern: "A-WINDOW-TEXT", target: window }
"""));

    [Fact]
    public void Extract_ParsesDefFromTitleBlock_WithDeclaredCount()
    {
        var def = LegendAccountingExtractor.Extract(Ctx()).Defs.Single(d => d.Code == "M1");
        Assert.Equal(6, def.DeclaredCount);
        Assert.Contains("900x2100", def.Description);
    }

    [Fact]
    public void Extract_CountsInstancesOutsideTitleBlock_AndDisclosesDelta()
    {
        var inst = LegendAccountingExtractor.Extract(Ctx()).Instances.Single(i => i.Code == "M1");
        Assert.Equal(3, inst.Count);
        Assert.Equal(6, inst.DeclaredCount);
        Assert.Equal(-3, inst.Delta);
        Assert.NotEmpty(inst.SampleHandles);
    }

    [Fact]
    public void Extract_UndefinedCodeInDrawing_GoesToWarnings()
    {
        var r = LegendAccountingExtractor.Extract(Ctx());
        Assert.Contains(r.Warnings, w => w.Contains("C2"));
        Assert.DoesNotContain(r.Instances, i => i.Code == "C2");
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~LegendAccountingExtractorTests"`
Expected: FAIL（类型不存在）

- [ ] **Step 3: 实现提取器**

```csharp
using System.Globalization;
using System.Text.RegularExpressions;
using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.ArchInfo;

public sealed record LegendResult(
    IReadOnlyList<LegendDefFact> Defs,
    IReadOnlyList<LegendInstanceFact> Instances,
    IReadOnlyList<string> Warnings);

/// <summary>
/// 图例·表定义→实例按层对账（spec §5.5）：图框区（TitleBlock 路由层 bbox）内解析定义行；
/// 框外编号文字按 (code, 幅面) 计数；表-实例差异如实披露（不变量 5）；未定义编号进 Warnings。
/// </summary>
public static class LegendAccountingExtractor
{
    public const int MaxSampleHandles = 5;
    private static readonly Regex DefRx = new(@"^(?<code>[A-Z]{1,3}\d{1,4})\s*(?<rest>.*)$", RegexOptions.Compiled);
    private static readonly Regex DeclaredRx = new(@"(?<n>\d+)\s*(?:个|樘|扇)?\s*$", RegexOptions.Compiled);
    private static readonly Regex CodeRx = new(@"^[A-Z]{1,3}\d{1,4}$", RegexOptions.Compiled);

    public static LegendResult Extract(ArchInfoContext ctx)
    {
        var warnings = new List<string>();
        var titleBoxes = TitleBlockBoxes(ctx);

        var defs = new List<LegendDefFact>();
        var defTexts = ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target == ArchRouteTarget.TitleBlock)
            .Select(w => (W: w, Text: ArchText.TryGet(w.Entity)))
            .Where(x => !string.IsNullOrWhiteSpace(x.Text));

        var ordinal = 0;
        foreach (var (w, text) in defTexts)
        {
            var m = DefRx.Match(text!);
            if (!m.Success) continue;
            var code = m.Groups["code"].Value;
            var rest = m.Groups["rest"].Value.Trim();
            int? declared = null;
            var dm = DeclaredRx.Match(rest);
            if (dm.Success && int.TryParse(dm.Groups["n"].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n))
            {
                declared = n;
                rest = rest[..dm.Index].Trim();
            }
            defs.Add(new LegendDefFact(
                ArchFactId.For("legenddef", w.SheetId, w.HandlePath, ordinal++),
                code, string.IsNullOrEmpty(rest) ? null : rest, declared, w.SheetId, w.HandlePath,
                "图框区定义行解析", ArchConfidence.Rule, Provenance.LayerInference));
        }

        var known = defs.Select(d => d.Code).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unknownCodes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var instances = ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target != ArchRouteTarget.TitleBlock)
            .Select(w => (W: w, Text: ArchText.TryGet(w.Entity)))
            .Where(x => x.Text is not null && CodeRx.IsMatch(x.Text))
            .Where(x => !InTitleBlock(titleBoxes, x.W))
            .GroupBy(x => (Code: x.Text!.ToUpperInvariant(), x.W.SheetId));

        var result = new List<LegendInstanceFact>();
        foreach (var g in instances)
        {
            if (!known.Contains(g.Key.Code)) { unknownCodes.Add(g.Key.Code); continue; }
            var def = defs.First(d => string.Equals(d.Code, g.Key.Code, StringComparison.OrdinalIgnoreCase));
            var floors = FloorsFor(ctx, g.Key.SheetId);
            var count = g.Count();
            result.Add(new LegendInstanceFact(
                ArchFactId.For("legendinst", g.Key.SheetId, g.First().W.HandlePath, result.Count),
                g.Key.Code, g.Key.SheetId, floors.Count == 1 ? floors[0] : null, count,
                g.Take(MaxSampleHandles).Select(x => x.W.HandlePath).ToList(),
                def.DeclaredCount, def.DeclaredCount is null ? null : count - def.DeclaredCount,
                "图框区定义 + 框外编号文字计数",
                ArchConfidence.Rule, Provenance.LayerInference));
        }

        foreach (var code in unknownCodes.OrderBy(c => c, StringComparer.Ordinal))
            warnings.Add($"图中出现未定义编号 '{code}'（无图框区定义行，未对账）");

        return new LegendResult(defs, result, warnings);
    }

    private static IReadOnlyList<ArchBbox> TitleBlockBoxes(ArchInfoContext ctx) =>
        ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target == ArchRouteTarget.TitleBlock
                        && w.WorldPoints.Count > 0)
            .Select(w => new ArchBbox(w.WorldPoints.Min(p => p.X), w.WorldPoints.Min(p => p.Y),
                                      w.WorldPoints.Max(p => p.X), w.WorldPoints.Max(p => p.Y)))
            .ToList();

    private static bool InTitleBlock(IReadOnlyList<ArchBbox> boxes, WalkedEntity w) =>
        boxes.Any(b => w.WorldX >= b.MinX && w.WorldX <= b.MaxX && w.WorldY >= b.MinY && w.WorldY <= b.MaxY);

    private static IReadOnlyList<int> FloorsFor(ArchInfoContext ctx, string? sheetId)
    {
        var sheet = ctx.Sheets.FirstOrDefault(s => s.SheetId == sheetId);
        return sheet is null ? Array.Empty<int>() : StoreyParser.Parse(sheet).Floors;
    }
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~LegendAccountingExtractorTests"`
Expected: PASS（3/3）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/ArchInfo/LegendAccountingExtractor.cs tests/CadAgent.Data.Tests/ArchInfo/LegendAccountingExtractorTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(archinfo): ArchFacts组装+报告+CLI archinfo extract"
```


---

### Task 9: ArchFacts 组装 + 报告 + CLI `archinfo extract`

**Files:**
- Create: `src/CadAgent.Data/ArchInfo/ArchFactsAssembler.cs`
- Create: `src/CadAgent.Data/ArchInfo/ArchInfoService.cs`
- Create: `src/CadAgent.Data/ArchInfo/ArchInfoReport.cs`
- Create: `src/CadAgent.Cli/CommandRouter.ArchInfo.cs`
- Modify: `src/CadAgent.Cli/CommandRouter.cs`（加 `case "archinfo"` 与用法行）
- Test: `tests/CadAgent.Data.Tests/ArchInfo/ArchInfoServiceTests.cs`、`tests/CadAgent.Cli.Tests/ArchInfoCliTests.cs`

**Interfaces:**
- Consumes: Task 3-8 全部结果类型、`StoreyParser`/`StoreyRecord`、`DrawingSession.Load`、`ArchRuleSources.Load`。
- Produces: `ArchFactsAssembler.Assemble(ctx, elevation, room, axis, envelope, legend) → ArchFacts`、`ArchInfoService.Run(exploded, original, rules) → ArchFacts`、`ArchInfoReport.Render(facts, drawingName) → string`、`ArchInfoJson.Serialize(facts) → string`、`CommandRouter.ArchInfo(...)`（CLI 入口，Task 11 跑批消费）。

- [ ] **Step 1: 写失败测试（服务层）**

```csharp
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;
using CSMath;

namespace CadAgent.Data.Tests;

public class ArchInfoServiceTests : IDisposable
{
    private readonly string _path = DxfFixture.CreateTempDxf(doc =>
    {
        foreach (var n in new[] { "A-WALL", "A-SPACE", "面积计算", "A-ANN0-ELEV" }) doc.Layers.Add(new Layer(n));
        var wall = doc.Layers.First(l => l.Name == "A-WALL");
        var space = doc.Layers.First(l => l.Name == "A-SPACE");
        var area = doc.Layers.First(l => l.Name == "面积计算");
        var elev = doc.Layers.First(l => l.Name == "A-ANN0-ELEV");
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(6000, 0), Layer = wall });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(1000, 1000), Value = "变配电室", Height = 300, Layer = space });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(1600, 1000), Value = "12.50", Height = 300, Layer = area });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 2000), Value = "±0.000", Height = 300, Layer = elev });
    });

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void Run_OriginalNull_YieldsDegradedFactsWithAllBoards()
    {
        var facts = ArchInfoService.Run(DrawingSession.Load(_path), original: null,
            ArchRuleLoader.LoadDefault());
        Assert.Equal(ArchCoverage.Degraded, facts.Coverage);
        Assert.Single(facts.Rooms);
        Assert.True(facts.Rooms[0].ElectricalRelevant);
        Assert.Single(facts.Elevations);
        Assert.NotEmpty(facts.Envelope);
    }

    [Fact]
    public void Render_Report_HasPerFloorSection_AndNoAbsolutePath()
    {
        var facts = ArchInfoService.Run(DrawingSession.Load(_path), null, ArchRuleLoader.LoadDefault());
        var md = ArchInfoReport.Render(facts, "sample1.dwg");
        Assert.Contains("# sample1.dwg 建筑信息", md);
        Assert.Contains("覆盖率", md);
        Assert.DoesNotMatch(@"[A-Za-z]:[\\/]", md);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~ArchInfoServiceTests"`
Expected: FAIL（类型不存在）

- [ ] **Step 3: 实现组装器/服务/报告/JSON**

```csharp
// src/CadAgent.Data/ArchInfo/ArchFactsAssembler.cs
using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.ArchInfo;

public static class ArchFactsAssembler
{
    public static ArchFacts Assemble(ArchInfoContext ctx, ElevationResult elevation, RoomDetailResult room,
        AxisGridResult axis, EnvelopeResult envelope, LegendResult legend)
    {
        var storeys = ctx.Sheets.Select(sheet =>
        {
            var parsed = StoreyParser.Parse(sheet);
            return new StoreyRecord(sheet.SheetId, parsed.FloorLabel, parsed.Floors, parsed.Kind,
                parsed.Evidence, parsed.Confidence, Provenance.LayerInference,
                parsed.RequiresConfirmation, Confirmed: false, ConfirmedBy: null, ConfirmedTs: null);
        }).ToList();

        var warnings = ctx.Warnings
            .Concat(elevation.Warnings).Concat(room.Warnings).Concat(axis.Warnings)
            .Concat(envelope.Warnings).Concat(legend.Warnings)
            .ToList();

        // spec §5.1：与设计说明层数证据对账（#6 DesignNoteFloorScanner 复用）
        var designNote = DesignNoteFloorScanner.Scan(ctx.Walked);

        return new ArchFacts(storeys, designNote, elevation.Elevations, elevation.Heights, room.Rooms,
            axis.Axes, envelope.Items, legend.Defs, legend.Instances,
            room.UnassignedTexts, axis.AmbiguousLabels, ctx.Residuals, ctx.Coverage, warnings);
    }
}
```

```csharp
// src/CadAgent.Data/ArchInfo/ArchInfoService.cs
using CadAgent.Core;

namespace CadAgent.Data.ArchInfo;

/// <summary>离线段编排（spec §3）：上下文 → 五个提取器 → 组装。</summary>
public static class ArchInfoService
{
    public static ArchFacts Run(DrawingSession exploded, DrawingSession? original, ArchRuleSet rules)
    {
        var ctx = ArchInfoContext.Build(exploded, original, rules);
        return ArchFactsAssembler.Assemble(ctx,
            ElevationExtractor.Extract(ctx),
            RoomDetailExtractor.Extract(ctx),
            AxisGridExtractor.Extract(ctx),
            EnvelopeExtractor.Extract(ctx),
            LegendAccountingExtractor.Extract(ctx));
    }
}
```

```csharp
// src/CadAgent.Data/ArchInfo/ArchInfoReport.cs
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CadAgent.Core;

namespace CadAgent.Data.ArchInfo;

public static class ArchInfoJson
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize(ArchFacts facts) => JsonSerializer.Serialize(facts, Opts);
}

/// <summary>人类可读报告（spec §3）：按楼层分账表。脱敏：只写图名，不写路径（不变量 7）。</summary>
public static class ArchInfoReport
{
    public static string Render(ArchFacts facts, string drawingName)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {drawingName} 建筑信息");
        sb.AppendLine();
        sb.AppendLine($"> 覆盖率: {facts.Coverage}；残留 TCH {facts.Residuals.ResidualTchCount}/{facts.Residuals.OriginalTchCount}");
        sb.AppendLine();

        sb.AppendLine("## 楼层分账");
        foreach (var floor in facts.Storeys.GroupBy(s => s.FloorLabel ?? "未归属"))
        {
            var sheetIds = floor.Select(s => s.SheetId).ToHashSet(StringComparer.Ordinal);
            sb.AppendLine($"### {floor.Key}");
            sb.AppendLine($"- 房间 {facts.Rooms.Count(r => r.SheetId is not null && sheetIds.Contains(r.SheetId))}");
            sb.AppendLine($"- 轴线 {facts.Axes.Count(a => a.SheetId is not null && sheetIds.Contains(a.SheetId))}");
            sb.AppendLine($"- 围护/交通 {facts.Envelope.Count(e => e.SheetId is not null && sheetIds.Contains(e.SheetId))}");
            foreach (var inst in facts.LegendInstances.Where(i => i.SheetId is not null && sheetIds.Contains(i.SheetId)))
                sb.AppendLine($"- 图例 {inst.Code}: 实数 {inst.Count}"
                    + (inst.DeclaredCount is null ? "" : $" / 表声明 {inst.DeclaredCount} / 差异 {inst.Delta}"));
            sb.AppendLine();
        }

        sb.AppendLine("## 层数核对");
        foreach (var e in facts.DesignNoteEvidence)
            sb.AppendLine($"- 设计说明证据: 地上 {e.Above?.ToString() ?? "未提供"} / 地下 {e.Below?.ToString() ?? "未提供"}（{e.Text}）");
        sb.AppendLine();
        sb.AppendLine("## 待人工清单");
        foreach (var t in facts.UnassignedRoomTexts) sb.AppendLine($"- 未归属房名: {t}");
        foreach (var t in facts.AmbiguousAxisLabels) sb.AppendLine($"- 轴号歧义: {t}");
        foreach (var w in facts.Warnings) sb.AppendLine($"- {w}");
        return sb.ToString();
    }
}
```

- [ ] **Step 4: 跑服务层测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~ArchInfoServiceTests"`
Expected: PASS（2/2）

- [ ] **Step 5: 写 CLI 失败测试**

```csharp
using System.Text.Json;
using CadAgent.Cli;

namespace CadAgent.Cli.Tests;

public class ArchInfoCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("archinfo-cli").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string MakeDxf()
    {
        var doc = new ACadSharp.CadDocument();
        var wall = new ACadSharp.Tables.Layer("A-WALL");
        var space = new ACadSharp.Tables.Layer("A-SPACE");
        var area = new ACadSharp.Tables.Layer("面积计算");
        doc.Layers.Add(wall); doc.Layers.Add(space); doc.Layers.Add(area);
        doc.Entities.Add(new ACadSharp.Entities.Line
        {
            StartPoint = (CSMath.XYZ)new CSMath.XY(0, 0),
            EndPoint = (CSMath.XYZ)new CSMath.XY(6000, 0),
            Layer = wall,
        });
        doc.Entities.Add(new ACadSharp.Entities.TextEntity
        {
            InsertPoint = (CSMath.XYZ)new CSMath.XY(1000, 1000), Value = "变配电室", Height = 300, Layer = space,
        });
        doc.Entities.Add(new ACadSharp.Entities.TextEntity
        {
            InsertPoint = (CSMath.XYZ)new CSMath.XY(1600, 1000), Value = "12.50", Height = 300, Layer = area,
        });
        var path = Path.Combine(Path.GetTempPath(), $"archinfo-cli-{Guid.NewGuid():N}.dxf");
        using var fs = File.Create(path);
        ACadSharp.IO.DxfWriter.Write(fs, doc);
        return path;
    }

    [Fact]
    public void Extract_NoExplode_YieldsDegradedJsonAndReport_WithoutAbsolutePaths()
    {
        var path = MakeDxf();
        var sw = new StringWriter(); var ew = new StringWriter();
        var rc = CommandRouter.Run(new[] { "archinfo", "extract", path, "--project", _dir, "--no-explode" }, sw, ew);
        Assert.Equal(0, rc);

        using var doc = JsonDocument.Parse(sw.ToString());
        Assert.Equal("Degraded", doc.RootElement.GetProperty("coverage").GetString());
        Assert.True(doc.RootElement.GetProperty("rooms").GetArrayLength() >= 1);

        Assert.DoesNotMatch(@"[A-Za-z]:[\\/]", sw.ToString());
        Assert.DoesNotContain(Environment.MachineName, sw.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(_dir, ".cadagent", "archinfo", "report.md")));
    }

    [Fact]
    public void Extract_MissingDrawing_ExitsOneWithMessage()
    {
        var sw = new StringWriter(); var ew = new StringWriter();
        var rc = CommandRouter.Run(new[] { "archinfo", "extract", Path.Combine(_dir, "nope.dwg"), "--project", _dir, "--no-explode" }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("不存在", ew.ToString());
    }
}
```

> 说明：CLI 测试用**本工程内的 10 行夹具**（`MakeDxf`），不引入对 `CadAgent.Data.Tests` 的项目引用；
> `ACadSharp` 经 Cli→Data 传递引用可用；若编译报缺包，在 `tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj` 显式加 `<PackageReference Include="ACadSharp" Version="3.8.35" />`。

- [ ] **Step 6: 实现 CLI**

`src/CadAgent.Cli/CommandRouter.ArchInfo.cs`：

```csharp
using System.Security.Cryptography;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;

namespace CadAgent.Cli;

public static partial class CommandRouter
{
    /// <summary>
    /// archinfo extract <图纸> [--project <目录>] [--rules <yaml>] [--no-explode]
    /// 原件只读：SHA 记账 → 副本入 <project>/.cadagent/archinfo/ → 炸开（可 --no-explode 跳过）→
    /// 离线抽取 → JSON stdout + report.md。炸开失败只降级（Coverage=Degraded）。
    /// </summary>
    private static int ArchInfo(string[] args, string[] positional, string agentDir, TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3 || positional[1] != "extract")
        {
            stderr.WriteLine("用法: archinfo extract <图纸路径> [--project <目录>] [--rules <yaml>] [--no-explode]");
            return 1;
        }

        var source = positional[2];
        if (!File.Exists(source)) { stderr.WriteLine($"图纸不存在: {Path.GetFileName(source)}"); return 1; }

        var rulesPath = GetOption(args, "--rules");
        var noExplode = args.Contains("--no-explode");
        // agentDir 已是 <project>/.cadagent（CommandRouter.Run 拼接）
        var outDir = Path.Combine(agentDir, "archinfo");
        Directory.CreateDirectory(outDir);

        var shaBefore = Sha256(source);
        // 保留原扩展名（DXF 输入不能被改名成 .dwg——ACadSharp 按扩展名选 reader）
        var workCopy = Path.Combine(outDir,
            Path.GetFileNameWithoutExtension(source) + ".work" + Path.GetExtension(source));
        File.Copy(source, workCopy, overwrite: true);

        var warnings = new List<string>();
        var rules = ArchRuleSources.Load(agentDir, rulesPath, warnings);

        DrawingSession? exploded = null;
        DrawingSession? original = null;
        if (!noExplode)
        {
            var explodedPath = Path.Combine(outDir, Path.GetFileNameWithoutExtension(source) + ".exploded.dwg");
            var result = TryExplode(workCopy, explodedPath, warnings);   // Task 10 接入点；失败仅记 warning
            if (result && File.Exists(explodedPath))
            {
                exploded = DrawingSession.Load(explodedPath);
                original = DrawingSession.Load(source);
            }
        }
        exploded ??= DrawingSession.Load(workCopy);

        var facts = ArchInfoService.Run(exploded, original, rules);
        var name = Path.GetFileName(source);
        File.WriteAllText(Path.Combine(outDir, "archinfo.json"), ArchInfoJson.Serialize(facts));
        File.WriteAllText(Path.Combine(outDir, "report.md"), ArchInfoReport.Render(facts, name));

        if (Sha256(source) != shaBefore) { stderr.WriteLine("原件 SHA 变化——中止（违反不变量 1）"); return 1; }

        stdout.WriteLine(ArchInfoJson.Serialize(facts));
        return 0;
    }

    private static bool TryExplode(string workCopy, string explodedPath, List<string> warnings)
    {
        try
        {
            // Task 10 提供 AcadRuntime.ExplodeAll；此处仅编排，异常一律降级
            using var runtime = new CadAgent.Adapters.Acad.AcadRuntime();
            runtime.Open(workCopy);
            var result = runtime.ExplodeAll(new ExplodeOptions(TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(30)));
            if (result.UnknownDialogs.Count > 0 || !result.Completed)
            {
                warnings.Add($"炸开未完成（{result.FailureReason ?? "未知弹框"}），降级为普通实体流");
                runtime.Close(false);
                return false;
            }
            runtime.SaveAs(explodedPath);
            runtime.Close(false);
            return true;
        }
        catch (Exception ex) { warnings.Add($"炸开不可用: {ex.GetType().Name}"); return false; }
    }

    private static string Sha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }
}
```

`src/CadAgent.Cli/CommandRouter.cs` 加：

```csharp
case "archinfo": return ArchInfo(args, positional, agentDir, session, stdout, stderr);
```

并把用法行补上 `archinfo extract`（`CommandRouter.cs` 的用法字符串）。

- [ ] **Step 7: 跑 CLI 测试确认通过**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~ArchInfoCliTests"`
Expected: PASS（2/2）

- [ ] **Step 8: 提交**

```bash
git add src/CadAgent.Data/ArchInfo/ArchFactsAssembler.cs src/CadAgent.Data/ArchInfo/ArchInfoService.cs \
        src/CadAgent.Data/ArchInfo/ArchInfoReport.cs src/CadAgent.Cli/CommandRouter.ArchInfo.cs \
        src/CadAgent.Cli/CommandRouter.cs \
        tests/CadAgent.Data.Tests/ArchInfo/ArchInfoServiceTests.cs tests/CadAgent.Cli.Tests/ArchInfoCliTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(archinfo): ArchFacts组装+报告+CLI archinfo extract"
```


---

### Task 10: 真机炸开预处理（ExplodeAll + 白名单弹框应答）

**Files:**
- Modify: `src/CadAgent.Adapters.Acad/AcadRuntime.cs`（类声明改 `partial`，一行）
- Create: `src/CadAgent.Adapters.Acad/AcadRuntime.Explode.cs`
- Create: `src/CadAgent.Adapters.Acad/ExplodeDialogResponder.cs`
- Test: `tests/CadAgent.Adapters.Acad.Tests/ExplodeDialogPolicyTests.cs`（纯函数单测）
- Test: `tests/CadAgent.Adapters.Acad.Tests/ExplodePreprocessorLiveTests.cs`（真机 live，四道守卫）

**Interfaces:**
- Consumes: `AcadRuntime` 既有 `Open`/`SaveAs`/`Close`/`RetryBusy`（同文件私有）与 `_app`/`_doc` 字段。
- Produces: `ExplodeOptions(TimeSpan DialogPoll, TimeSpan Deadline)`、`ExplodeResult(bool CommandSent, bool Completed, IReadOnlyList<string> DialogsAnswered, IReadOnlyList<string> UnknownDialogs, double ElapsedSeconds, string? FailureReason)`、`ExplodeDialogPolicy.Decide(title, staticTexts) → DialogDecision`、`ExplodeDialogResponder.ScanAndAnswer(processId, answered, unknown)`、`AcadRuntime.ExplodeAll(ExplodeOptions)`——Task 9 的 `TryExplode` 消费。

- [ ] **Step 1: 写失败测试（策略纯函数）**

```csharp
using CadAgent.Adapters.Acad;

namespace CadAgent.Adapters.Acad.Tests;

public class ExplodeDialogPolicyTests
{
    [Fact]
    public void Decide_DrawOrderWarning_IsWhitelistedClickYes()
    {
        var d = ExplodeDialogPolicy.Decide("AutoCAD 警告",
            new[] { "该操作可能会花费较长时间。", "是否对该操作忽略绘图次序？" });
        Assert.True(d.IsWhitelisted);
        Assert.True(d.ShouldClickYes);
    }

    [Fact]
    public void Decide_SaveChangesPrompt_IsWhitelistedClickYes()
    {
        var d = ExplodeDialogPolicy.Decide("AutoCAD", new[] { "是否将改动保存到 work.dwg？" });
        Assert.True(d.IsWhitelisted);
        Assert.True(d.ShouldClickYes);
    }

    [Fact]
    public void Decide_UnknownDialog_IsNotWhitelisted_NeverClicks()
    {
        var d = ExplodeDialogPolicy.Decide("AutoCAD", new[] { "是否删除图层？" });
        Assert.False(d.IsWhitelisted);
        Assert.False(d.ShouldClickYes);
        Assert.Contains("是否删除图层", d.Reason);
    }

    [Fact]
    public void Decide_EmptyTexts_IsNotWhitelisted()
    {
        var d = ExplodeDialogPolicy.Decide("AutoCAD", Array.Empty<string>());
        Assert.False(d.IsWhitelisted);
        Assert.False(d.ShouldClickYes);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Adapters.Acad.Tests/CadAgent.Adapters.Acad.Tests.csproj --filter "FullyQualifiedName~ExplodeDialogPolicyTests"`
Expected: FAIL（类型不存在）

- [ ] **Step 3: 实现策略与应答器**

```csharp
// src/CadAgent.Adapters.Acad/ExplodeDialogResponder.cs
using System.Runtime.InteropServices;
using System.Text;

namespace CadAgent.Adapters.Acad;

public sealed record DialogDecision(bool IsWhitelisted, bool ShouldClickYes, string Reason);

/// <summary>
/// 弹框白名单（spec 不变量 6）：仅两类自动应答，其余一律不点、留证降级。
/// 判定是纯函数（可单测）；Win32 扫描/点击在 ExplodeDialogResponder。
/// </summary>
public static class ExplodeDialogPolicy
{
    private const string DrawOrderMarker = "忽略绘图次序";
    private const string SaveMarker = "是否将改动保存到";

    public static DialogDecision Decide(string title, IReadOnlyList<string> staticTexts)
    {
        var joined = string.Join(" ", staticTexts);
        if (joined.Contains(DrawOrderMarker, StringComparison.Ordinal))
            return new DialogDecision(true, true, "绘图次序警告 → 是（性能无损，侦察实证）");
        if (joined.Contains(SaveMarker, StringComparison.Ordinal))
            return new DialogDecision(true, true, "保存确认 → 是（存工作副本，原件不动）");
        return new DialogDecision(false, false,
            $"未知弹框不点: title='{title}' text='{joined}'");
    }
}

public static class ExplodeDialogResponder
{
    private delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr h, EnumProc cb, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint f, uint dx, uint dy, uint d, IntPtr e);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int L, T, R, B; }

    /// <summary>
    /// 扫描目标进程的可见 #32770 弹框：白名单命中 → 鼠标点「是」（侦察实证：BM_CLICK/UIA Invoke 均无效，鼠标点击有效）；
    /// 未命中 → 记 unknown，**绝不点击**。
    /// </summary>
    public static void ScanAndAnswer(int processId, List<string> answered, List<string> unknown)
    {
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (pid != (uint)processId || !IsWindowVisible(h)) return true;
            var cls = Text(h, GetClassNameW);
            if (cls != "#32770") return true;

            var title = Text(h, GetWindowTextW);
            var statics = new List<string>();
            IntPtr yesButton = IntPtr.Zero;
            EnumChildWindows(h, (h2, _) =>
            {
                var c2 = Text(h2, GetClassNameW);
                var t2 = Text(h2, GetWindowTextW);
                if (c2 == "Static" && !string.IsNullOrWhiteSpace(t2)) statics.Add(t2);
                if (c2 == "Button" && t2.StartsWith("是", StringComparison.Ordinal)) yesButton = h2;
                return true;
            }, IntPtr.Zero);

            var decision = ExplodeDialogPolicy.Decide(title, statics);
            if (!decision.IsWhitelisted) { unknown.Add(decision.Reason); return true; }
            if (yesButton == IntPtr.Zero) { unknown.Add($"白名单弹框无「是」按钮: {decision.Reason}"); return true; }

            GetWindowRect(yesButton, out var r);
            SetCursorPos((r.L + r.R) / 2, (r.T + r.B) / 2);
            Thread.Sleep(150);
            mouse_event(0x0002, 0, 0, 0, IntPtr.Zero);   // LEFTDOWN
            mouse_event(0x0004, 0, 0, 0, IntPtr.Zero);   // LEFTUP
            answered.Add(decision.Reason);
            return true;
        }, IntPtr.Zero);
    }

    private static string Text(IntPtr h, Func<IntPtr, StringBuilder, int, int> getter)
    {
        var sb = new StringBuilder(512);
        getter(h, sb, sb.Capacity);
        return sb.ToString();
    }
}
```

- [ ] **Step 4: 实现 ExplodeAll（partial）**

`src/CadAgent.Adapters.Acad/AcadRuntime.cs` 类声明改一行：
`public sealed class AcadRuntime : ICadRuntime` → `public sealed partial class AcadRuntime : ICadRuntime`

`src/CadAgent.Adapters.Acad/AcadRuntime.Explode.cs`：

```csharp
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace CadAgent.Adapters.Acad;

public sealed record ExplodeOptions(TimeSpan DialogPoll, TimeSpan Deadline);

public sealed record ExplodeResult(
    bool CommandSent, bool Completed,
    IReadOnlyList<string> DialogsAnswered, IReadOnlyList<string> UnknownDialogs,
    double ElapsedSeconds, string? FailureReason);

public sealed partial class AcadRuntime
{
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);

    /// <summary>
    /// 真机炸开（spec §3）：在**已打开的副本**上发 _EXPLODE ALL；命令期间 COM 会拒调
    /// （RPC_E_CALL_REJECTED）→ 轮询 CMDACTIVE + 逐轮扫描弹框；未知弹框 → 立即失败不点。
    /// </summary>
    public ExplodeResult ExplodeAll(ExplodeOptions options)
    {
        var answered = new List<string>();
        var unknown = new List<string>();
        var sw = Stopwatch.StartNew();

        var hwnd = (int)Run(() => (int)_app!.HWND);
        GetWindowThreadProcessId(new IntPtr(hwnd), out var pid);

        Run(() => { _doc!.SendCommand("_.EXPLODE\nALL\n\n"); });

        while (sw.Elapsed < options.Deadline)
        {
            ExplodeDialogResponder.ScanAndAnswer((int)pid, answered, unknown);
            if (unknown.Count > 0)
                return new ExplodeResult(true, false, answered, unknown, sw.Elapsed.TotalSeconds, "unknown-dialog");

            var busy = 1;
            try { busy = (int)Run(() => (int)_doc!.GetVariable("CMDACTIVE")); }
            catch (CadRuntimeException) { busy = 1; }   // 拒调=仍在执行
            if (busy == 0)
                return new ExplodeResult(true, true, answered, unknown, sw.Elapsed.TotalSeconds, null);

            Thread.Sleep(options.DialogPoll);
        }

        return new ExplodeResult(true, false, answered, unknown, sw.Elapsed.TotalSeconds, "deadline");
    }
}
```

- [ ] **Step 5: 跑策略单测确认通过**

Run: `dotnet test tests/CadAgent.Adapters.Acad.Tests/CadAgent.Adapters.Acad.Tests.csproj --filter "FullyQualifiedName~ExplodeDialogPolicyTests"`
Expected: PASS（4/4）

- [ ] **Step 6: 写真机 live 测试**

```csharp
using System.Security.Cryptography;
using CadAgent.Adapters.Acad;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>
/// 炸开链真机验收（spec §7.3）。守卫链与 BaseBindLiveTests.cs 同款（照抄其四道守卫与 Skip 原因写法：
/// 任何 Skip 必须写出**实际路径**——缺环境导致的 Skip 是预期行为，不是失败）。
/// 标本 local-only：环境变量 CADAGENT_ARCHINFO_SPECIMEN 指向原生 T8 建筑图副本。
/// </summary>
[Collection("AcadLive")]
[Trait("Category", "RequiresAutoCAD")]
public class ExplodePreprocessorLiveTests
{
    [SkippableFact]
    public void ExplodeAll_OnT8Specimen_CompletesWithoutUnknownDialogs_AndKeepsOriginalUntouched()
    {
        // —— 四道守卫（照 BaseBindLiveTests）——
        Skip.IfNot(Environment.GetEnvironmentVariable("CADAGENT_RUNTIME") == "acad",
            "未设 CADAGENT_RUNTIME=acad：真机授权门");
        var specimen = Environment.GetEnvironmentVariable("CADAGENT_ARCHINFO_SPECIMEN");
        Skip.If(string.IsNullOrWhiteSpace(specimen) || !File.Exists(specimen),
            $"标本不存在（实际路径: {specimen ?? "<未设 CADAGENT_ARCHINFO_SPECIMEN>"}）");
        // 其余两道守卫（外来实例/桥与字体环境）按 BaseBindLiveTests 现成实现复制

        var work = Path.Combine(Path.GetTempPath(), $"archinfo-live-{Guid.NewGuid():N}.dwg");
        var exploded = Path.ChangeExtension(work, ".exploded.dwg");
        File.Copy(specimen!, work, overwrite: true);
        var shaBefore = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(specimen!)));

        try
        {
            using var runtime = new AcadRuntime();
            runtime.Open(work);
            var result = runtime.ExplodeAll(new ExplodeOptions(TimeSpan.FromSeconds(2), TimeSpan.FromMinutes(30)));
            Assert.True(result.Completed, $"炸开未完成: {result.FailureReason}");
            Assert.Empty(result.UnknownDialogs);
            runtime.SaveAs(exploded);
            runtime.Close(false);

            Assert.True(File.Exists(exploded));
            Assert.True(new FileInfo(exploded).Length > new FileInfo(work).Length, "炸开产物应大于副本（物化图元）");
            Assert.Equal(shaBefore, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(specimen!))));
        }
        finally
        {
            foreach (var p in new[] { work, exploded })
                if (File.Exists(p)) File.Delete(p);
        }
    }
}
```

- [ ] **Step 7: 跑 live 测试（需 `CADAGENT_RUNTIME=acad` + 标本环境变量；无环境则 Skip 并打印实际路径）**

Run: `CADAGENT_RUNTIME=acad CADAGENT_ARCHINFO_SPECIMEN=<本地 T8 副本> dotnet test tests/CadAgent.Adapters.Acad.Tests/CadAgent.Adapters.Acad.Tests.csproj --filter "FullyQualifiedName~ExplodePreprocessorLiveTests"`
Expected: PASS（1/1）；无环境时 Skip（原因含实际路径）

- [ ] **Step 8: 提交**

```bash
git add src/CadAgent.Adapters.Acad/AcadRuntime.cs src/CadAgent.Adapters.Acad/AcadRuntime.Explode.cs \
        src/CadAgent.Adapters.Acad/ExplodeDialogResponder.cs \
        tests/CadAgent.Adapters.Acad.Tests/ExplodeDialogPolicyTests.cs \
        tests/CadAgent.Adapters.Acad.Tests/ExplodePreprocessorLiveTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(archinfo): 真机炸开预处理+白名单弹框应答+live验收"
```


---

### Task 11: 验收协议 + 三张样本真图对拍

**Files:**
- Create: `docs/verification/arch-info-protocol.md`
- Create（gitignored 产物）: `outputs/archinfo-acceptance/`（跑批产物与脱敏报告）

**Interfaces:**
- Consumes: Task 9 CLI `archinfo extract`、Task 10 炸开链。
- Produces: 验收协议文档（差异如实、不设硬门禁）+ 门禁数字回填。

- [ ] **Step 1: 写协议骨架**

`docs/verification/arch-info-protocol.md`（体例同 `docs/verification/base-drawing-protocol.md`）：

```markdown
# ②建筑信息读出验收协议

> 状态：协议就绪；真图跑批结果见 §1，人工抽样见 §2（待填）。
> 标本 local-only（不入 git）；产物目录 gitignored：outputs/archinfo-acceptance/。

## 1. 三张样本对拍表（机器跑批，差异如实）
| 样本 | 幅面数 | TCH 前→后 | Coverage | 房间 | 轴线 | 围护/交通 | 图例对账（差异行） | 残留/未归属 |
|---|---|---|---|---|---|---|---|---|
| 低碳中心+洗车房 | | | | | | | | |
| 公交停车楼-平面 | | | | | | | | |
| 总平面 | | | | | | | | |

## 2. 人工抽样核对（待用户填）
| 样本 | 项 | 人工读数 | 机器输出 | 一致？ |
|---|---|---|---|---|
（房名/面积/轴距/每层图例实例数 各抽 N 条）

## 3. 已知坑与边界（如实披露，非缺陷即设计现状）
- R1：intake 直接对源图跑会在源目录留 `.working.dxf`；②以 copy-first 规避（全局落点未改）。
- 字体门目录发现漏天正 SYS 与 AutoCAD UserDataCache（侦察 §4.5）。
- COM/PS 中文路径勿走 argv（用环境变量或 $PSScriptRoot）。
- 炸不动的残留 TCH（110 级）只 census 披露，不重试。

## 4. 门禁数字
（回填：dotnet test !~Zwcad 全量）
```

- [ ] **Step 2: 三张样本跑批（原件只读，产物入 outputs/archinfo-acceptance/）**

> 下面三条命令里的 `<样本N绝对路径>` 是**故意不写进计划的本地路径**（真实样本不入 git）；
> 执行时由控制器从本机样本目录取（`D:\work files\斯拉克文件\测试图纸\@新都高堆公交场站-用于agent实验20261211\建筑图纸\`），跑批产物只落 gitignored 目录。

```bash
# 每张图一条（--project 指向 gitignored 产物目录；标本路径不入 git）
CADAGENT_RUNTIME=acad dotnet run --project src/CadAgent.Cli -- archinfo extract "<样本1绝对路径>" --project outputs/archinfo-acceptance/s1
CADAGENT_RUNTIME=acad dotnet run --project src/CadAgent.Cli -- archinfo extract "<样本2绝对路径>" --project outputs/archinfo-acceptance/s2
CADAGENT_RUNTIME=acad dotnet run --project src/CadAgent.Cli -- archinfo extract "<样本3绝对路径>" --project outputs/archinfo-acceptance/s3
```

- [ ] **Step 3: 回填 §1 表 + 脱敏两查**

跑批后把每张图的 `archinfo.json` 关键计数填入 §1（差异行原样照抄，不调和）；
脱敏两查必须过：

```bash
grep -rlE '[A-Za-z]:[\\/]' outputs/archinfo-acceptance/ docs/verification/arch-info-protocol.md   # 应无命中
grep -rl "$(hostname)" outputs/archinfo-acceptance/ docs/verification/arch-info-protocol.md        # 应无命中
```

- [ ] **Step 4: 回填 §4 门禁数字**

```bash
dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad" > /tmp/gate.log 2>&1; echo "RC=$?"
```
把通过/失败/跳过数写进 §4（基线 3531/0/4，**不得劣化**；退出码取真值不接管道）。

- [ ] **Step 5: 提交**

```bash
git add docs/verification/arch-info-protocol.md
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "docs: ②建筑信息读出验收协议+三样本对拍回填"
```
