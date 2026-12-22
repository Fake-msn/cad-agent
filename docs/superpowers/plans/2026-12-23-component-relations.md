# 构件关系面（图形语义补盲 + 系统/空间关系知识）Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 新增独立、加性的「关系面」模块（`cadagent relate` 命令族）：把电气平面图上的构件挂到 系统 / 房间 / 楼层 三类边上，产出可回指的 `relations.json` + 清册报告，提供确定性清册查询与带引 LLM 问答；视觉层扩「符号类别 + 标注归属」为认不出的块补盲（过信才用）。

**Architecture:** 在既有管线产出（`semantic.json` overlay 的 annotations/roomCandidates/storeys、`arch-info.json` 对账、`BlockWalker` 几何）之上加一层离线纯数据提取（`RelationExtractor`）+ 规则词表（YAML）+ 存储/报告 + CLI 命令族 `relate extract|list|room|system|show|ask`。`--vision` 时经既有 View 进程 headless 路径渲染符号瓦片 → `VisionReader` 加性图形读图 → 过信闸入边。不碰 #2/#6/#7/#1 冻结契约。

**Tech Stack:** .NET 8 / C#、xunit、`System.Text.Json`、YamlDotNet（Core 已有）、ACadSharp、Avalonia headless（View，仅 `--vision` 渲染）、既有 `EgressPolicy`/`LlmConfigStore`/`DpapiKeyProtector`/`SqliteAuditStore`。

**Spec:** `docs/superpowers/specs/2026-12-23-component-relations-design.md`

## Global Constraints

- **默认路径确定性**：无 `--vision` 时零 LLM、零网络；同输入同输出（JSON 无时间戳）。
- **事实可回指**：每条构件/边带稳定 `FactId` + 挂接键（`Handle`/`SheetId`/`RoomCandidate.Id`/`FloorFactId`）+ `Provenance` + `Confidence` + `Evidence`。
- **不猜不吞**：多系统并列 / 房间重叠 / 视觉不过信 → `RelationAmbiguity`；无归属 → `Residuals`（NoSystem/NoRoom/NoFloor）；不静默丢弃、不硬塞。
- **视觉补盲只过信才入边**；`--vision` 走 `EgressPolicy` 出境闸（`BlockedLocalOnly` 拒；首次须 `--confirm-egress`）。
- **词表诚实**：默认系统词表是 project-local 种子（非规范条文），YAML 可覆写（`<agentDir>/relations.yaml` ← `--rules`）。
- **加性不改冻结契约**：不修改 #2（`ArchFacts`）、#6（`StoreyModel`/`RoomCandidate`）、#7（`ClauseRecord`）、#1（`LightingProposal`）既有记录与语义；既有 `VisionReader` 的 `Prompt`/`VisionClaim`/vision-scan 行为逐字不变（新增并行图形入口）。
- **派生层不写回**：`relate ask` 答案只进 stdout + 审计，不回写 `relations.json`。
- **脱敏**：JSON/报告无绝对路径、无机名/用户名；密钥仅 env/DPAPI，不落盘。
- **原件只读**：`relate extract` 纯读，SHA 前后核对，变异即中止（沿 #2 不变量 1）；`DrawingSession.Load` 只在 `<agentDir>/relations/` 的工作副本上做（不碰源图侧 sidecar）。
- **审计先落盘后审计**（`relate-extract` / `relate-ask`）。
- 提交身份用环境变量（不改 git config）：
  `GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com git commit ...`
- 测试夹具一律临时目录；零 warning；`dotnet test` rc 存变量打印（勿用管道掩退出码）；真网络调用不进 CI。
- 门禁：`dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad"` 不劣化（基线以当前主检出为准；0 失败 + 通过数不降）。

## Rulings（计划层裁定）

- **R-1**：`Provenance` 枚举**末尾追加** `RuleInference`（`SemanticModel.cs`；既有 JSON 字符串枚举兼容，同 `NativeParameter`/`NativeExplode` 先例），供 `SystemEdge.Provenance` 用（规则命中非既有任何 Provenance 语义）。
- **R-2**：`ComponentFact` 的坐标/文字标注来自 `BlockWalker.Walk` 的 `WalkedEntity`（`WorldX/WorldY`、`Entity is TextEntity/MText → ArchText.TryGet`）；抽提器输入是 `SemanticOverlay + IReadOnlyList<WalkedEntity>`（纯数据、可单测，不需文件 IO）。
- **R-3**：文字标注「邻近」口径：同 `SheetId`、距离锚点 ≤ `RelationExtractor.LabelRadius = 1000.0`（世界单位）、按(距离, HandlePath Ordinal)排序；`Code` = 首个匹配 `^[A-Z]{1,4}-?[0-9]+[A-Za-z]?$` 的标注文本；`Name` = 首个不匹配该形态的标注文本；都取不到→null。
- **R-4**：房间判定按 `RoomCandidate.SheetId == 构件 SheetId`（Ordinal，null==null 也算同）过滤候选；点在多边形内**含边界**（ray-casting + on-segment）。
- **R-5**：`relate` 全部子命令（extract/list/room/system/show/ask）都接受可选 `--rules <yaml>`（默认层 ← `<agentDir>/relations.yaml` ← `--rules`），以便查询侧重算 `rules` 哈希做 stale 守卫。
- **R-6**：视觉补盲触发对象：`BlockWalker` 的 `Insert`（块名非空）按块名分组，**组内没有任何 `ComponentClasses` 级 annotation** 的块组 → 候选（每块取首 HandlePath 代表，按块名 Ordinal 排序，上限 `--vision-max-blocks 20`）——与 spec §5.5「BlockMatchResult.Ambiguous/Suggestions 的块名+SampleHandles」语义等价（两者都是未被自动种子识别的块），且不依赖未持久化的 scan stdout。
- **R-7**：`--vision` 渲染走既有 View headless 模式先例（`CadAgent.View --vision-scan`）：新增 `--vision-graphic` headless 入口（读 blocks JSON → 逐块渲染瓦片 PNG → `VisionReader.ReadGraphicTileAsync` → stdout 返回 claims JSON）；CLI 侧用 `VisionGraphicRunner` 测试缝注入（生产进程拉起 View dll）。符号瓦片：以代表实例锚点为中心、世界半宽 500、400×400 px。
- **R-8**：`label-attach` 的「GT 归一命中」= 同 `SheetId` 的 `WalkedEntity` 文字（`ArchText.TryGet`）trim+去空白归一后与 claim.Text 归一相等；命中才作为 `RelationLabelHint` 挂 Name/Code（由 `RelationExtractor` 应用到同块名构件，覆盖/补充文字标注推导）。
- **R-9**：`relations.json` 落点 `<project>/.cadagent/relations/relations.json`，报告 `<project>/.cadagent/relations/relations-report.md`；JSON 选项=camelCase + 枚举字符串 + `WhenWritingNull`（沿 `ArchInfoJson`）。

---

### Task 1: Core 关系模型 + 系统词表规则（`RelationModel` / `RelationRules`）

**Files:**
- Create: `src/CadAgent.Core/Relations/RelationModel.cs`
- Create: `src/CadAgent.Core/Relations/RelationRules.cs`
- Create: `rules/relations-default.yaml`
- Modify: `src/CadAgent.Core/CadAgent.Core.csproj`（加 EmbeddedResource `relations-default.yaml`，LogicalName=`cadagent.relations.default.yaml`）
- Modify: `src/CadAgent.Core/SemanticModel.cs`（`Provenance` 末尾追加 `RuleInference`，见 R-1）
- Test: `tests/CadAgent.Core.Tests/RelationRulesTests.cs`

**Interfaces:**
- Consumes: `SemanticClass`/`Provenance`（Core）、`InvalidRuleException`（Core.Rules）、YamlDotNet。
- Produces: 记录 `ComponentFact/SystemEdge/RoomEdge/FloorEdge/RelationAmbiguity/RelationResiduals/RelationFacts`；`RelationSystemSpec`/`RelationRuleSet`/`RelationRuleLoader.LoadYaml/LoadDefault/DefaultYamlText`、`RelationRuleSources.Load(agentDir, rulesPath, warnings, out effectiveHash)`、`RelationSystemMatch`、`RelationSystemMatcher.Match(rules, code, names, cls)`——T2–T8 全部消费。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Core.Tests/RelationRulesTests.cs`：
```csharp
using CadAgent.Core;

namespace CadAgent.Core.Tests;

public class RelationRulesTests
{
    [Fact]
    public void LoadDefault_HasFourSeedSystems_AndDefaultComponentClasses()
    {
        var r = RelationRuleLoader.LoadDefault();
        Assert.Equal(new[] { SemanticClass.Lighting, SemanticClass.Equipment, SemanticClass.Device }, r.ComponentClasses);
        Assert.Contains(r.Systems, s => s.Code == "lighting" && s.CodePrefix.Contains("AL") && s.Classes.Contains(SemanticClass.Lighting));
        Assert.Contains(r.Systems, s => s.Code == "fire" && s.NameKeywords.Contains("消防"));
        Assert.Equal(4, r.Systems.Count);
    }

    [Fact]
    public void Match_Priority_CodePrefixBeatsKeywordBeatsClass()
    {
        var r = RelationRuleLoader.LoadDefault();
        // 编号前缀（AL→照明）优先于 Name 关键词（"消防"会分给 fire 但 codePrefix 先定）
        var (m, amb) = RelationSystemMatcher.Match(r, "AL1", new[] { "消防" }, SemanticClass.Equipment);
        Assert.NotNull(m);
        Assert.Equal("lighting", m!.System);
        Assert.Equal("lighting/codePrefix/AL", m.RuleId);
        Assert.Equal(0.95, m.Confidence, 3);
        Assert.Empty(amb);

        // 无前缀 → 关键词
        var (m2, _) = RelationSystemMatcher.Match(r, null, new[] { "排风机" }, SemanticClass.Equipment);
        Assert.Equal("power", m2!.System);
        Assert.Equal(0.85, m2.Confidence, 3);

        // 都无 → 类
        var (m3, _) = RelationSystemMatcher.Match(r, null, new[] { "无名件" }, SemanticClass.Lighting);
        Assert.Equal("lighting", m3!.System);
        Assert.Equal("lighting/classes/Lighting", m3.RuleId);
        Assert.Equal(0.70, m3.Confidence, 3);
    }

    [Fact]
    public void Match_MultipleSystemsAtSameTier_IsAmbiguous()
    {
        var r = RelationRuleLoader.LoadDefault();
        // 关键词命中 power(风机) 与 fire(消防) 两个系统 → 不猜
        var (m, amb) = RelationSystemMatcher.Match(r, null, new[] { "消防风机" }, SemanticClass.Equipment);
        Assert.Null(m);
        Assert.Equal(new[] { "fire", "power" }, amb);
    }

    [Fact]
    public void Match_NoHit_ReturnsNullEmpty()
    {
        var r = RelationRuleLoader.LoadDefault();
        var (m, amb) = RelationSystemMatcher.Match(r, null, new[] { "zzz" }, SemanticClass.Auxiliary);
        Assert.Null(m);
        Assert.Empty(amb);
    }

    [Fact]
    public void LoadYaml_BadClassOrDuplicateCode_Throws()
    {
        Assert.Throws<InvalidRuleException>(() => RelationRuleLoader.LoadYaml("version: 1\nsystems:\n  - { code: a, classes: [NotAClass] }\n"));
        Assert.Throws<InvalidRuleException>(() => RelationRuleLoader.LoadYaml("version: 1\nsystems:\n  - { code: a }\n  - { code: A }\n"));
    }

    [Fact]
    public void Sources_Merge_LaterSameCodeOverrides_AndHashChanges()
    {
        var dir = Path.Combine(Path.GetTempPath(), "relrules-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, ".cadagent"));
        var w = new List<string>();
        var r1 = RelationRuleSources.Load(Path.Combine(dir, ".cadagent"), null, w, out var h1);
        Assert.Equal(4, r1.Systems.Count);
        // 项目层覆写 lighting（换前缀），追加 hvac
        File.WriteAllText(Path.Combine(dir, ".cadagent", "relations.yaml"),
            "version: 1\nsystems:\n  - { code: lighting, label: 照明, classes: [Lighting], nameKeywords: [照明], codePrefix: [\"LGT\"] }\n  - { code: hvac, label: 暖通, nameKeywords: [风管] }\n");
        var r2 = RelationRuleSources.Load(Path.Combine(dir, ".cadagent"), null, w, out var h2);
        Assert.NotEqual(h1, h2);
        Assert.Contains(r2.Systems, s => s.Code == "lighting" && s.CodePrefix.Contains("LGT") && !s.CodePrefix.Contains("AL"));
        Assert.Contains(r2.Systems, s => s.Code == "hvac");
        Assert.Equal(5, r2.Systems.Count);
        Directory.Delete(dir, true);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~RelationRulesTests"`
Expected: FAIL（类型不存在，CS0246）

- [ ] **Step 3: 写实现**

`src/CadAgent.Core/Relations/RelationModel.cs`：
```csharp
namespace CadAgent.Core;

/// <summary>构件关系面（spec 2026-12-23 §4）——加性新契约，不改 #2/#6/#7/#1 记录。</summary>
public sealed record ComponentFact(
    string FactId, string Handle, string? SheetId, SemanticClass Class,
    string? Name, string? Code, double X, double Y,
    Provenance Provenance, double Confidence, string Evidence);

public sealed record SystemEdge(
    string FactId, string ComponentId, string System, string RuleId,
    Provenance Provenance, double Confidence, string Evidence);

public sealed record RoomEdge(
    string FactId, string ComponentId, string RoomId, string? RoomName, bool RoomConfirmed,
    double Confidence, string Evidence);

public sealed record FloorEdge(
    string FactId, string ComponentId, string SheetId, string? FloorFactId,
    int? FloorNumber, FloorKind? Kind, double Confidence, string Evidence);

public sealed record RelationAmbiguity(
    string Kind, string? Handle, string? SheetId, string Reason, string Evidence);

public sealed record RelationResiduals(
    IReadOnlyList<string> NoSystem, IReadOnlyList<string> NoRoom, IReadOnlyList<string> NoFloor);

public sealed record RelationFacts(
    int Version,
    string DrawingName,
    IReadOnlyDictionary<string, string> SourceHashes,
    IReadOnlyList<ComponentFact> Components,
    IReadOnlyList<SystemEdge> SystemEdges,
    IReadOnlyList<RoomEdge> RoomEdges,
    IReadOnlyList<FloorEdge> FloorEdges,
    IReadOnlyList<RelationAmbiguity> Ambiguities,
    RelationResiduals Residuals,
    IReadOnlyList<string> Warnings);
```

`src/CadAgent.Core/SemanticModel.cs` 修改（Provenance 行）：
```csharp
// 切片 Relations：RuleInference 追加于枚举末尾（系统词表规则命中；同上口径：仅尾部追加）
public enum Provenance { NativeObject, LayerInference, GeometryInference, LlmInference, HumanConfirmed, NativeParameter, NativeExplode, RuleInference }
```

`rules/relations-default.yaml`（project-local 种子词表，非规范条文）：
```yaml
# 构件关系面默认系统词表（project-local 种子，非规范条文；项目可在 <.cadagent>/relations.yaml 覆写）
version: 1
componentClasses: [Lighting, Equipment, Device]
systems:
  - { code: lighting, label: 照明, classes: [Lighting], nameKeywords: [照明, 灯具], codePrefix: ["AL", "ZM"] }
  - { code: power,    label: 动力, nameKeywords: [动力, 风机, 水泵], codePrefix: ["AP", "DL"] }
  - { code: fire,     label: 消防, nameKeywords: [消防, 应急, 火灾], codePrefix: ["XF", "ALE"] }
  - { code: weak,     label: 弱电, nameKeywords: [弱电, 通信, 网络, 监控], codePrefix: ["RD"] }
```

`src/CadAgent.Core/CadAgent.Core.csproj` 的 `<ItemGroup>`（EmbeddedResource 旁）加：
```xml
    <!-- LogicalName 必须精确为 cadagent.relations.default.yaml（RelationRuleLoader.LoadDefault 按此名取流）。 -->
    <EmbeddedResource Include="..\..\rules\relations-default.yaml" LogicalName="cadagent.relations.default.yaml" />
```

`src/CadAgent.Core/Relations/RelationRules.cs`：
```csharp
using System.Security.Cryptography;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace CadAgent.Core;

public sealed record RelationSystemSpec(
    string Code, string Label,
    IReadOnlyList<SemanticClass> Classes,
    IReadOnlyList<string> NameKeywords,
    IReadOnlyList<string> CodePrefix,
    double? Confidence = null);

public sealed record RelationRuleSet(
    IReadOnlyList<SemanticClass> ComponentClasses,
    IReadOnlyList<RelationSystemSpec> Systems)
{
    public static RelationRuleSet Empty { get; } =
        new(Array.Empty<SemanticClass>(), Array.Empty<RelationSystemSpec>());
}

public static class RelationRuleLoader
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance).Build();

    private sealed class RuleSetDto
    {
        public int Version { get; set; }
        public List<string>? ComponentClasses { get; set; }
        public List<SystemDto?>? Systems { get; set; }
    }

    private sealed class SystemDto
    {
        public string? Code { get; set; }
        public string? Label { get; set; }
        public List<string>? Classes { get; set; }
        public List<string>? NameKeywords { get; set; }
        public List<string>? CodePrefix { get; set; }
        public double? Confidence { get; set; }
    }

    internal static Func<string?>? DefaultYamlSourceForTests;

    public static RelationRuleSet LoadYaml(string yaml)
    {
        RuleSetDto? dto;
        try { dto = Deserializer.Deserialize<RuleSetDto>(yaml); }
        catch (YamlException ex) { throw new InvalidRuleException($"invalid relations YAML (line {ex.Start.Line}): {ex.Message}", ex); }
        if (dto is null) throw new InvalidRuleException("invalid relations YAML: empty document");

        var componentClasses = ParseClasses(dto.ComponentClasses, "componentClasses");
        var systems = new List<RelationSystemSpec>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in dto.Systems ?? new List<SystemDto?>())
        {
            if (s is null) throw new InvalidRuleException("systems[] 项不可为 null");
            if (string.IsNullOrWhiteSpace(s.Code)) throw new InvalidRuleException("systems[].code 不能为空");
            string code = s.Code.Trim();
            if (!seen.Add(code)) throw new InvalidRuleException($"systems[].code 重复: '{code}'");
            var classes = ParseClasses(s.Classes, $"systems[{code}].classes");
            var kw = (s.NameKeywords ?? new List<string>()).Where(k => !string.IsNullOrWhiteSpace(k)).Select(k => k.Trim()).ToList();
            var px = (s.CodePrefix ?? new List<string>()).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
            if (s.Confidence is { } c && (c <= 0 || c > 1)) throw new InvalidRuleException($"systems[{code}].confidence 须在 (0,1]: {c}");
            systems.Add(new RelationSystemSpec(code, string.IsNullOrWhiteSpace(s.Label) ? code : s.Label!.Trim(), classes, kw, px, s.Confidence));
        }
        return new RelationRuleSet(componentClasses, systems);
    }

    private static List<SemanticClass> ParseClasses(List<string>? raw, string where)
    {
        var list = new List<SemanticClass>();
        foreach (var r in raw ?? new List<string>())
        {
            if (!Enum.TryParse<SemanticClass>(r, ignoreCase: true, out var c) || !Enum.IsDefined(typeof(SemanticClass), c)
                || !string.Equals(c.ToString(), r, StringComparison.OrdinalIgnoreCase) || c == SemanticClass.Unknown)
                throw new InvalidRuleException($"{where} 非法: '{r}'");
            if (!list.Contains(c)) list.Add(c);
        }
        return list;
    }

    public static RelationRuleSet LoadDefault() => LoadYaml(DefaultYamlText());

    public static string DefaultYamlText()
    {
        var src = DefaultYamlSourceForTests?.Invoke();
        if (src is not null) return src;
        using var stream = typeof(RelationRuleLoader).Assembly.GetManifestResourceStream("cadagent.relations.default.yaml")
            ?? throw new InvalidRuleException("内置 relations-default.yaml 缺失（LogicalName 必须精确为 cadagent.relations.default.yaml）");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}

/// <summary>三层来源（默认 ← &lt;agentDir&gt;/relations.yaml ← --rules）：同 code 覆盖、新 code 追加；返回生效哈希。</summary>
public static class RelationRuleSources
{
    public static RelationRuleSet Load(string agentDir, string? rulesPath, List<string> warnings, out string effectiveHash)
    {
        var layers = new List<string> { RelationRuleLoader.DefaultYamlText() };
        var projectPath = Path.Combine(agentDir, "relations.yaml");
        if (File.Exists(projectPath))
        {
            try { layers.Add(File.ReadAllText(projectPath)); }
            catch (Exception ex) { warnings.Add($"项目 relations.yaml 忽略: {ex.Message}"); }
        }
        if (!string.IsNullOrWhiteSpace(rulesPath))
        {
            if (File.Exists(rulesPath))
            {
                try { layers.Add(File.ReadAllText(rulesPath)); }
                catch (Exception ex) { warnings.Add($"--rules 忽略: {ex.Message}"); }
            }
            else warnings.Add($"--rules 文件不存在，已忽略: {Path.GetFileName(rulesPath)}");
        }

        RelationRuleSet merged = RelationRuleSet.Empty;
        foreach (var y in layers)
        {
            RelationRuleSet one;
            try { one = RelationRuleLoader.LoadYaml(y); }
            catch (InvalidRuleException ex) { warnings.Add($"relations 规则层忽略: {ex.Message}"); continue; }
            merged = Merge(merged, one);
        }
        if (merged.Systems.Count == 0) merged = RelationRuleLoader.LoadDefault();
        effectiveHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n---layers---\n", layers)))).ToLowerInvariant();
        return merged;
    }

    public static RelationRuleSet Merge(RelationRuleSet lower, RelationRuleSet upper)
    {
        var list = lower.Systems.ToList();
        foreach (var s in upper.Systems)
        {
            int i = list.FindIndex(x => string.Equals(x.Code, s.Code, StringComparison.OrdinalIgnoreCase));
            if (i >= 0) list[i] = s; else list.Add(s);
        }
        var classes = upper.ComponentClasses.Count > 0 ? upper.ComponentClasses : lower.ComponentClasses;
        return new RelationRuleSet(classes, list);
    }
}

public sealed record RelationSystemMatch(string System, string RuleId, double Confidence);

/// <summary>系统归属匹配（spec §5.2）：① codePrefix ② nameKeywords ③ classes；首个有命中的档位定胜负；
/// 同档多系统→不猜（AmbiguousSystems 非空）；同系统多规则取首条。</summary>
public static class RelationSystemMatcher
{
    public const double CodePrefixConfidence = 0.95;
    public const double NameKeywordConfidence = 0.85;
    public const double ClassConfidence = 0.70;

    public static (RelationSystemMatch? Match, IReadOnlyList<string> AmbiguousSystems) Match(
        RelationRuleSet rules, string? code, IReadOnlyList<string> names, SemanticClass cls)
    {
        var hits = Tier1(rules, code);
        if (hits.Count == 0) hits = Tier2(rules, names);
        if (hits.Count == 0) hits = Tier3(rules, cls);
        if (hits.Count == 0) return (null, Array.Empty<string>());
        if (hits.Count > 1) return (null, hits.Select(h => h.System).OrderBy(s => s, StringComparer.Ordinal).ToList());
        return (hits[0], Array.Empty<string>());
    }

    private static List<RelationSystemMatch> Tier1(RelationRuleSet rules, string? code)
    {
        var hits = new List<RelationSystemMatch>();
        if (string.IsNullOrEmpty(code)) return hits;
        foreach (var s in rules.Systems)
            foreach (var p in s.CodePrefix)
                if (code!.StartsWith(p, StringComparison.OrdinalIgnoreCase))
                { hits.Add(new RelationSystemMatch(s.Code, $"{s.Code}/codePrefix/{p}", s.Confidence ?? CodePrefixConfidence)); break; }
        return hits;
    }

    private static List<RelationSystemMatch> Tier2(RelationRuleSet rules, IReadOnlyList<string> names)
    {
        var hits = new List<RelationSystemMatch>();
        if (names.Count == 0) return hits;
        foreach (var s in rules.Systems)
            foreach (var kw in s.NameKeywords)
                if (names.Any(n => !string.IsNullOrEmpty(n) && n.Contains(kw, StringComparison.OrdinalIgnoreCase)))
                { hits.Add(new RelationSystemMatch(s.Code, $"{s.Code}/nameKeywords/{kw}", s.Confidence ?? NameKeywordConfidence)); break; }
        return hits;
    }

    private static List<RelationSystemMatch> Tier3(RelationRuleSet rules, SemanticClass cls)
    {
        var hits = new List<RelationSystemMatch>();
        foreach (var s in rules.Systems)
            if (s.Classes.Contains(cls))
                hits.Add(new RelationSystemMatch(s.Code, $"{s.Code}/classes/{cls}", s.Confidence ?? ClassConfidence));
        return hits;
    }
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Core.Tests/CadAgent.Core.Tests.csproj --filter "FullyQualifiedName~RelationRulesTests"`
Expected: PASS（6/6）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Core/Relations/RelationModel.cs src/CadAgent.Core/Relations/RelationRules.cs \
        src/CadAgent.Core/SemanticModel.cs src/CadAgent.Core/CadAgent.Core.csproj rules/relations-default.yaml \
        tests/CadAgent.Core.Tests/RelationRulesTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(relate): Core关系模型+系统词表YAML规则（三层来源/优先级/歧义判定）"
```

---

### Task 2: Data 提取器 `RelationExtractor`（构件种子 / 系统 / 房间 / 楼层 / 歧义 / 残差）

**Files:**
- Create: `src/CadAgent.Data/Relations/RelationExtractor.cs`
- Test: `tests/CadAgent.Data.Tests/Relations/RelationExtractorTests.cs`

**Interfaces:**
- Consumes: T1 记录与 `RelationRuleSet`/`RelationSystemMatcher`；既有 `SemanticOverlay`（`Annotations`/`RoomCandidates`/`Storeys`）、`WalkedEntity`（`BlockWalker`）、`ArchText.TryGet`、`ArchFacts`/`RoomDetailFact`、`RoomCandidate`、`StoreyRecord`、`FloorKind`。
- Produces: `RelationLabelHint(string BlockName, string Text)`、`RelationInput(...)`、`RelationExtractor.Extract(input) → RelationFacts`、`RelationExtractor.PointInPolygon(poly, x, y)`、`RelationExtractor.LabelRadius`、`RelationExtractor.Version`——T4/T5/T6/T7/T8 消费。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/Relations/RelationExtractorTests.cs`：
```csharp
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Data.Semantic;
using CadAgent.Data.Relations;

namespace CadAgent.Data.Tests;

public class RelationExtractorTests
{
    private static WalkedEntity W(ACadSharp.Entities.Entity e, string handle, double x, double y, string? sheet = "S0") =>
        new(e, handle, "0", x, y, sheet, Array.Empty<(double X, double Y)>());

    private static SemanticOverlay Overlay(params SemanticAnnotation[] ann) => new() { Annotations = ann.ToList() };

    private static RoomCandidate Room(string id, string? name, string sheet, double area = 1.0, bool confirmed = true) =>
        new(id, name, sheet, new double[] { 0, 0, 1000, 0, 1000, 1000, 0, 1000 }, null, area, 0.9,
            Provenance.GeometryInference, Array.Empty<string>(), RoomCandidateFlags.None, "ph", confirmed, null, null);

    private static StoreyRecord Storey(string sheet, params int[] floors) =>
        new(sheet, "1F", floors.ToList(), FloorKind.Upper, "图名", 0.95, Provenance.LayerInference, false, false, null, null);

    private static RelationInput Input(SemanticOverlay overlay, List<WalkedEntity> walked,
        IEnumerable<RoomCandidate>? rooms = null, IEnumerable<StoreyRecord>? storeys = null,
        ArchFacts? arch = null, IReadOnlyList<RelationLabelHint>? hints = null)
    {
        overlay.RoomCandidates = (rooms ?? Array.Empty<RoomCandidate>()).ToList();
        overlay.Storeys = (storeys ?? Array.Empty<StoreyRecord>()).ToList();
        return new RelationInput(overlay, walked, arch, RelationRuleLoader.LoadDefault(), "a.dwg",
            new Dictionary<string, string> { ["semantic"] = "h" }, LabelHints: hints);
    }

    [Fact]
    public void Extract_Seed_SystemByCodePrefix_RoomInside_FloorSingle()
    {
        var walked = new List<WalkedEntity>
        {
            W(new Line(), "H1", 100, 100),
            W(new TextEntity { Value = "AL1" }, "T1", 100, 100),
            W(new TextEntity { Value = "照明配电箱" }, "T2", 150, 100),
        };
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H1", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S0")),
            walked, new[] { Room("R1", "变配电室", "S0") }, new[] { Storey("S0", 1) }));
        var c = Assert.Single(facts.Components);
        Assert.Equal("comp:S0:H1", c.FactId);
        Assert.Equal("AL1", c.Code);
        Assert.Equal("照明配电箱", c.Name);
        var sy = Assert.Single(facts.SystemEdges);
        Assert.Equal("lighting", sy.System);
        Assert.Equal("lighting/codePrefix/AL", sy.RuleId);
        Assert.Equal(0.95, sy.Confidence, 3);
        Assert.Equal(Provenance.RuleInference, sy.Provenance);
        var re = Assert.Single(facts.RoomEdges);
        Assert.Equal("R1", re.RoomId);
        Assert.True(re.RoomConfirmed);
        var fe = Assert.Single(facts.FloorEdges);
        Assert.Equal(1, fe.FloorNumber);
        Assert.Equal("floor:1", fe.FloorFactId);
        Assert.Equal(FloorKind.Upper, fe.Kind);
        Assert.Empty(facts.Residuals.NoSystem);
        Assert.Empty(facts.Residuals.NoRoom);
        Assert.Empty(facts.Residuals.NoFloor);
    }

    [Fact]
    public void Extract_MissingAnchor_NoRoom_WithWarning()
    {
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("HX", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S0")),
            new List<WalkedEntity>(), new[] { Room("R1", "变配电室", "S0") }));
        var c = Assert.Single(facts.Components);
        Assert.Contains(facts.Warnings, w => w.Contains("缺坐标"));
        Assert.Contains("comp:S0:HX", facts.Residuals.NoRoom);
        Assert.Empty(facts.RoomEdges);
    }

    [Fact]
    public void Extract_NoMatch_ResidualsAllThree()
    {
        var walked = new List<WalkedEntity> { W(new Line(), "H2", 100, 100) };
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H2", SemanticClass.Equipment, Provenance.LayerInference, 0.8, "设备", "S0")), walked));
        Assert.Contains("comp:S0:H2", facts.Residuals.NoSystem);
        Assert.Contains("comp:S0:H2", facts.Residuals.NoRoom);
        Assert.Contains("comp:S0:H2", facts.Residuals.NoFloor);
    }

    [Fact]
    public void Extract_AmbiguousSystem_NotGuessed()
    {
        var walked = new List<WalkedEntity>
        {
            W(new Line(), "H1", 100, 100),
            W(new TextEntity { Value = "消防风机" }, "T1", 100, 100),
        };
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H1", SemanticClass.Equipment, Provenance.LayerInference, 0.8, "设备", "S0")), walked));
        Assert.Empty(facts.SystemEdges);
        Assert.Contains(facts.Ambiguities, a => a.Kind == "system-ambiguous" && a.Reason.Contains("fire") && a.Reason.Contains("power"));
        Assert.Contains("comp:S0:H1", facts.Residuals.NoSystem);
    }

    [Fact]
    public void Extract_RoomOverlap_Ambiguity_AndNoRoom()
    {
        var walked = new List<WalkedEntity> { W(new Line(), "H1", 100, 100) };
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H1", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S0")),
            walked, new[] { Room("R1", "房1", "S0"), Room("R2", "房2", "S0") }));
        Assert.Empty(facts.RoomEdges);
        Assert.Contains(facts.Ambiguities, a => a.Kind == "room-overlap");
        Assert.Contains("comp:S0:H1", facts.Residuals.NoRoom);
    }

    [Fact]
    public void Extract_SharedStorey_MultipleFloorEdges_DistinctFactIds()
    {
        var walked = new List<WalkedEntity> { W(new Line(), "H1", 100, 100) };
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H1", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S0")),
            walked, null, new[] { Storey("S0", 1, 2) }));
        Assert.Equal(new[] { "rel-floor:S0:H1:1", "rel-floor:S0:H1:2" }, facts.FloorEdges.Select(e => e.FactId));
        Assert.Equal(new[] { 1, 2 }, facts.FloorEdges.Select(e => e.FloorNumber!.Value));
    }

    [Fact]
    public void Extract_LabelHints_ApplyNameCode_Override()
    {
        var walked = new List<WalkedEntity> { W(new Line(), "H1", 100, 100) };
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H1", SemanticClass.Equipment, Provenance.LlmInference, 0.9, "视觉补盲", "S0")),
            walked, hints: new[] { new RelationLabelHint("BLK-X", "PF-1") }));
        // 无块名(Line 非 Insert) → hint 不作用：不猜
        Assert.Null(Assert.Single(facts.Components).Code);
    }

    [Fact]
    public void Extract_ArchInfoReconcile_MissingRoom_Warns()
    {
        var walked = new List<WalkedEntity> { W(new Line(), "H1", 100, 100) };
        var arch = new ArchFacts(Array.Empty<StoreyRecord>(), Array.Empty<FloorEvidence>(), Array.Empty<ElevationFact>(),
            Array.Empty<StoreyHeightFact>(),
            new[] { new RoomDetailFact("room:1", "别的房", 9.0, RoomFunction.Office, false, "S0", "h", null, null, "e", 0.9, Provenance.GeometryInference) },
            Array.Empty<AxisFact>(), Array.Empty<EnvelopeFact>(), Array.Empty<LegendDefFact>(), Array.Empty<LegendInstanceFact>(),
            Array.Empty<string>(), Array.Empty<string>(),
            new ArchResiduals(0, 0, Array.Empty<ArchResidualClass>()), ArchCoverage.Exploded, Array.Empty<string>());
        var facts = RelationExtractor.Extract(Input(
            Overlay(new SemanticAnnotation("H1", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S0")),
            walked, new[] { Room("R1", "变配电室", "S0") }, new[] { Storey("S0", 1) }, arch));
        Assert.Contains(facts.Warnings, w => w.Contains("变配电室") && w.Contains("对账"));
    }

    [Fact]
    public void PointInPolygon_BoundaryInclusive_AndOutside()
    {
        var sq = new double[] { 0, 0, 1000, 0, 1000, 1000, 0, 1000 };
        Assert.True(RelationExtractor.PointInPolygon(sq, 500, 500));
        Assert.True(RelationExtractor.PointInPolygon(sq, 0, 500));      // 边界
        Assert.True(RelationExtractor.PointInPolygon(sq, 1000, 1000));  // 顶点
        Assert.False(RelationExtractor.PointInPolygon(sq, 1001, 500));
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~RelationExtractorTests"`
Expected: FAIL（类型不存在）

- [ ] **Step 3: 写实现**

`src/CadAgent.Data/Relations/RelationExtractor.cs`：
```csharp
using System.Text.RegularExpressions;
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Data.ArchInfo;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Relations;

/// <summary>视觉 label-attach 过信后的标注提示（R-8）：按块名挂到同块名构件。</summary>
public sealed record RelationLabelHint(string BlockName, string Text);

public sealed record RelationInput(
    SemanticOverlay Overlay,
    IReadOnlyList<WalkedEntity> Walked,
    ArchFacts? ArchInfo,
    RelationRuleSet Rules,
    string DrawingName,
    IReadOnlyDictionary<string, string> SourceHashes,
    IReadOnlyList<SemanticAnnotation>? ExtraAnnotations = null,
    IReadOnlyList<RelationLabelHint>? LabelHints = null);

/// <summary>
/// 构件关系面确定性提取（spec §5）：构件种子→系统→房间→楼层 三类边 + 歧义 + 残差 + arch-info 对账。
/// 纯数据（无 IO/无 LLM）；同输入同输出（排序：SheetId Ordinal → Handle Ordinal）。
/// </summary>
public static class RelationExtractor
{
    public const int Version = 1;
    public const double LabelRadius = 1000.0;
    private static readonly Regex CodeRx = new(@"^[A-Z]{1,4}-?[0-9]+[A-Za-z]?$", RegexOptions.Compiled);

    public static RelationFacts Extract(RelationInput input)
    {
        var warnings = new List<string>();
        var comps = new List<ComponentFact>();
        var sysEdges = new List<SystemEdge>();
        var roomEdges = new List<RoomEdge>();
        var floorEdges = new List<FloorEdge>();
        var amb = new List<RelationAmbiguity>();
        var noSystem = new List<string>();
        var noRoom = new List<string>();
        var noFloor = new List<string>();

        var walkedByHandle = new Dictionary<string, WalkedEntity>(StringComparer.Ordinal);
        foreach (var w in input.Walked) walkedByHandle[w.HandlePath] = w;

        var labels = new List<(string Handle, string? SheetId, double X, double Y, string Text)>();
        foreach (var w in input.Walked)
        {
            var t = ArchText.TryGet(w.Entity);
            if (!string.IsNullOrWhiteSpace(t)) labels.Add((w.HandlePath, w.SheetId, w.WorldX, w.WorldY, t!.Trim()));
        }

        var seeds = input.Overlay.Annotations.Concat(input.ExtraAnnotations ?? Array.Empty<SemanticAnnotation>())
            .Where(a => input.Rules.ComponentClasses.Contains(a.Class))
            .GroupBy(a => (a.SheetId, a.TargetHandle))
            .Select(g => g.OrderByDescending(a => a.Confidence).ThenBy(a => a.Provenance.ToString(), StringComparer.Ordinal).First())
            .OrderBy(a => a.SheetId ?? "", StringComparer.Ordinal).ThenBy(a => a.TargetHandle, StringComparer.Ordinal)
            .ToList();

        foreach (var a in seeds)
        {
            string sheet = a.SheetId ?? "-";
            string compId = $"comp:{sheet}:{a.TargetHandle}";
            bool hasAnchor = walkedByHandle.TryGetValue(a.TargetHandle, out var w);
            double x = 0, y = 0; string? blockName = null;
            if (hasAnchor)
            {
                x = w!.WorldX; y = w.WorldY;
                if (w.Entity is Insert ins) blockName = ins.Block?.Name;
            }
            else warnings.Add($"构件缺坐标: {a.TargetHandle}");

            string? code = null, name = null;
            if (hasAnchor)
            {
                var texts = labels.Where(l => string.Equals(l.SheetId, a.SheetId, StringComparison.Ordinal))
                    .Select(l => (l, d: (l.X - x) * (l.X - x) + (l.Y - y) * (l.Y - y)))
                    .Where(t => t.d <= LabelRadius * LabelRadius)
                    .OrderBy(t => t.d).ThenBy(t => t.l.Handle, StringComparer.Ordinal)
                    .Select(t => t.l.Text).ToList();
                code = texts.FirstOrDefault(t => CodeRx.IsMatch(t));
                name = texts.FirstOrDefault(t => !CodeRx.IsMatch(t));
            }
            if (input.LabelHints is { Count: > 0 } && blockName is not null)
            {
                foreach (var h in input.LabelHints.Where(h => string.Equals(h.BlockName, blockName, StringComparison.Ordinal)))
                {
                    if (CodeRx.IsMatch(h.Text)) code = h.Text; else name = h.Text;
                }
            }

            comps.Add(new ComponentFact(compId, a.TargetHandle, a.SheetId, a.Class, name, code, x, y,
                a.Provenance, a.Confidence, a.Evidence));

            var names = new List<string> { a.Evidence };
            if (!string.IsNullOrEmpty(name)) names.Add(name!);
            if (!string.IsNullOrEmpty(blockName)) names.Add(blockName!);
            var (match, ambSystems) = RelationSystemMatcher.Match(input.Rules, code, names, a.Class);
            if (match is not null)
                sysEdges.Add(new SystemEdge($"rel-sys:{sheet}:{a.TargetHandle}", compId, match.System, match.RuleId,
                    Provenance.RuleInference, match.Confidence, $"matched:{match.RuleId}"));
            else
            {
                if (ambSystems.Count > 1)
                    amb.Add(new RelationAmbiguity("system-ambiguous", a.TargetHandle, a.SheetId,
                        "多系统并列命中: " + string.Join(",", ambSystems), $"code={code ?? ""}"));
                noSystem.Add(compId);
            }

            if (!hasAnchor) noRoom.Add(compId);
            else
            {
                var hitRooms = input.Overlay.RoomCandidates
                    .Where(r => string.Equals(r.SheetId, a.SheetId, StringComparison.Ordinal) && PointInPolygon(r.Polygon, x, y))
                    .OrderBy(r => r.Id, StringComparer.Ordinal).ToList();
                if (hitRooms.Count == 1)
                {
                    var r = hitRooms[0];
                    roomEdges.Add(new RoomEdge($"rel-room:{sheet}:{a.TargetHandle}", compId, r.Id, r.Name, r.Confirmed, 1.0,
                        $"point-in-polygon(confirmed={r.Confirmed.ToString().ToLowerInvariant()})"));
                }
                else
                {
                    if (hitRooms.Count > 1)
                        amb.Add(new RelationAmbiguity("room-overlap", a.TargetHandle, a.SheetId,
                            "落在多个房间候选内: " + string.Join(",", hitRooms.Select(r => r.Id)), ""));
                    noRoom.Add(compId);
                }
            }

            var storey = input.Overlay.Storeys.FirstOrDefault(s => string.Equals(s.SheetId, a.SheetId, StringComparison.Ordinal));
            if (storey is null || storey.Floors.Count == 0) noFloor.Add(compId);
            else
                foreach (int f in storey.Floors)
                    floorEdges.Add(new FloorEdge(
                        storey.Floors.Count == 1 ? $"rel-floor:{sheet}:{a.TargetHandle}" : $"rel-floor:{sheet}:{a.TargetHandle}:{f}",
                        compId, a.SheetId ?? "-", $"floor:{f}", f, storey.Kind, storey.Confidence, storey.Evidence));
        }

        if (input.ArchInfo is not null)
        {
            foreach (var re in roomEdges)
            {
                if (string.IsNullOrEmpty(re.RoomName)) continue;
                var arch = input.ArchInfo.Rooms.FirstOrDefault(r => string.Equals(r.Name, re.RoomName, StringComparison.Ordinal));
                if (arch is null)
                    warnings.Add($"arch-info 对账：房间 '{re.RoomName}' 未在 ArchFacts.Rooms 找到（不调和）");
                else
                {
                    var rc = input.Overlay.RoomCandidates.FirstOrDefault(c => string.Equals(c.Id, re.RoomId, StringComparison.Ordinal));
                    if (rc is not null && arch.AreaM2 is { } aa && Math.Max(aa, rc.AreaM2) > 0
                        && Math.Abs(aa - rc.AreaM2) / Math.Max(aa, rc.AreaM2) > 0.2)
                        warnings.Add($"arch-info 对账：房间 '{re.RoomName}' 面积不一致 candidate={rc.AreaM2:0.##} arch={aa:0.##}（不调和）");
                }
            }
        }

        return new RelationFacts(Version, input.DrawingName, input.SourceHashes, comps, sysEdges, roomEdges, floorEdges,
            amb, new RelationResiduals(noSystem, noRoom, noFloor), warnings);
    }

    /// <summary>点在多边形内（含边界；poly 为 [x1,y1,x2,y2,…] 平铺世界坐标）。</summary>
    public static bool PointInPolygon(IReadOnlyList<double> poly, double x, double y)
    {
        int n = poly.Count / 2;
        if (n < 3) return false;
        bool inside = false;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double xi = poly[i * 2], yi = poly[i * 2 + 1], xj = poly[j * 2], yj = poly[j * 2 + 1];
            if (OnSegment(xi, yi, xj, yj, x, y)) return true;
            if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
        }
        return inside;
    }

    private static bool OnSegment(double x1, double y1, double x2, double y2, double px, double py)
    {
        const double eps = 1e-9;
        double cross = (x2 - x1) * (py - y1) - (y2 - y1) * (px - x1);
        if (Math.Abs(cross) > eps) return false;
        return px >= Math.Min(x1, x2) - eps && px <= Math.Max(x1, x2) + eps
            && py >= Math.Min(y1, y2) - eps && py <= Math.Max(y1, y2) + eps;
    }
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~RelationExtractorTests"`
Expected: PASS（9/9）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Relations/RelationExtractor.cs tests/CadAgent.Data.Tests/Relations/RelationExtractorTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(relate): RelationExtractor确定性提取（构件种子/系统/房间/楼层/歧义/残差/archinfo对账）"
```

---

### Task 3: 存储/JSON/报告 `RelationJson` / `RelationStore` / `RelationReport`

**Files:**
- Create: `src/CadAgent.Data/Relations/RelationStore.cs`
- Create: `src/CadAgent.Data/Relations/RelationReport.cs`
- Test: `tests/CadAgent.Data.Tests/Relations/RelationStoreTests.cs`

**Interfaces:**
- Consumes: T1 记录；`RelationRuleSources.Load`（T1）。
- Produces: `RelationJson.Serialize/Deserialize`、`RelationStore.DirFor/PathFor/ReportPathFor/Save/Load/Sha256Hex/ComputeSourceHashes(agentDir, rulesPath, warnings)/CheckStale(facts, current)`、`RelationReport.Render(facts, drawingName)`——T4–T8 消费。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/Relations/RelationStoreTests.cs`：
```csharp
using CadAgent.Core;
using CadAgent.Data.Relations;

namespace CadAgent.Data.Tests;

public class RelationStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "relstore-" + Guid.NewGuid().ToString("N"));
    public RelationStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static RelationFacts Sample() => new(1, "a.dwg",
        new Dictionary<string, string> { ["semantic"] = "s1", ["archinfo"] = "<absent>", ["rules"] = "r1" },
        new[] { new ComponentFact("comp:S0:H1", "H1", "S0", SemanticClass.Lighting, "照明配电箱", "AL1", 100, 100, Provenance.LayerInference, 0.8, "照明层") },
        new[] { new SystemEdge("rel-sys:S0:H1", "comp:S0:H1", "lighting", "lighting/codePrefix/AL", Provenance.RuleInference, 0.95, "matched:lighting/codePrefix/AL") },
        new[] { new RoomEdge("rel-room:S0:H1", "comp:S0:H1", "R1", "变配电室", true, 1.0, "point-in-polygon(confirmed=true)") },
        new[] { new FloorEdge("rel-floor:S0:H1", "comp:S0:H1", "S0", "floor:1", 1, FloorKind.Upper, 0.95, "图名") },
        Array.Empty<RelationAmbiguity>(),
        new RelationResiduals(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>()),
        Array.Empty<string>());

    [Fact]
    public void Json_RoundTrip_IsCamelCase_EnumString_AndNoTimestamps()
    {
        string json = RelationJson.Serialize(Sample());
        Assert.Contains("\"drawingName\": \"a.dwg\"", json);
        Assert.Contains("\"class\": \"Lighting\"", json);
        Assert.DoesNotContain("Timestamp", json);
        var back = RelationJson.Deserialize(json)!;
        Assert.Equal("comp:S0:H1", back.Components[0].FactId);
        Assert.Equal("lighting", back.SystemEdges[0].System);
        Assert.Equal(FloorKind.Upper, back.FloorEdges[0].Kind);
    }

    [Fact]
    public void Store_SaveLoad_RoundTrip_AndReport_NoAbsolutePath()
    {
        string path = RelationStore.PathFor(Path.Combine(_dir, ".cadagent"));
        RelationStore.Save(path, Sample());
        var back = RelationStore.Load(path)!;
        Assert.Single(back.Components);
        string md = RelationReport.Render(back, "a.dwg");
        Assert.Contains("a.dwg", md);
        Assert.Contains("lighting", md);
        Assert.Contains("变配电室", md);
        Assert.DoesNotMatch(@"[A-Za-z]:[\\/]", md);
    }

    [Fact]
    public void ComputeSourceHashes_And_CheckStale()
    {
        string agent = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(agent);
        File.WriteAllText(Path.Combine(agent, "semantic.json"), "{}");
        var w = new List<string>();
        var h = RelationStore.ComputeSourceHashes(agent, null, w);
        Assert.Equal("semantic", h.First(kv => kv.Value == RelationStore.Sha256Hex(Path.Combine(agent, "semantic.json"))).Key);
        Assert.Equal("<absent>", h["archinfo"]);

        var facts = Sample() with { SourceHashes = h };
        Assert.Null(RelationStore.CheckStale(facts, h));

        File.WriteAllText(Path.Combine(agent, "semantic.json"), "{\"x\":1}");
        var h2 = RelationStore.ComputeSourceHashes(agent, null, w);
        Assert.Equal("关系事实已过期，请重新 relate extract", RelationStore.CheckStale(facts, h2));
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~RelationStoreTests"`
Expected: FAIL（类型不存在）

- [ ] **Step 3: 写实现**

`src/CadAgent.Data/Relations/RelationStore.cs`：
```csharp
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CadAgent.Core;

namespace CadAgent.Data.Relations;

/// <summary>relations.json 序列化（沿 ArchInfoJson 口径：camelCase + 枚举字符串 + WhenWritingNull + 中文不转义）。</summary>
public static class RelationJson
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize(RelationFacts facts) => JsonSerializer.Serialize(facts, Opts);

    public static RelationFacts? Deserialize(string json) => JsonSerializer.Deserialize<RelationFacts>(json, Opts);
}

/// <summary>relations.json / relations-report.md 落盘 + 源哈希 stale 守卫。</summary>
public static class RelationStore
{
    public const string FileName = "relations.json";
    public const string ReportFileName = "relations-report.md";
    public static string DirFor(string agentDir) => Path.Combine(agentDir, "relations");
    public static string PathFor(string agentDir) => Path.Combine(DirFor(agentDir), FileName);
    public static string ReportPathFor(string agentDir) => Path.Combine(DirFor(agentDir), ReportFileName);

    public static void Save(string path, RelationFacts facts)
    {
        string? dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllText(tmp, RelationJson.Serialize(facts)); File.Move(tmp, path, overwrite: true); }
        catch { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } throw; }
    }

    public static RelationFacts? Load(string path)
    {
        if (!File.Exists(path)) return null;
        var f = RelationJson.Deserialize(File.ReadAllText(path));
        if (f is null) throw new InvalidDataException("relations.json 为空或无法解析");
        return f;
    }

    public static string Sha256Hex(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    /// <summary>当前源哈希（stale 比较基准）：semantic / archinfo（无则 &lt;absent&gt;）/ rules（生效规则 sha256）。</summary>
    public static Dictionary<string, string> ComputeSourceHashes(string agentDir, string? rulesPath, List<string> warnings)
    {
        string semanticPath = Path.Combine(agentDir, "semantic.json");
        string archPath = Path.Combine(agentDir, "archinfo", "arch-info.json");
        RelationRuleSources.Load(agentDir, rulesPath, warnings, out string rulesHash);
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["semantic"] = File.Exists(semanticPath) ? Sha256Hex(semanticPath) : "<absent>",
            ["archinfo"] = File.Exists(archPath) ? Sha256Hex(archPath) : "<absent>",
            ["rules"] = rulesHash,
        };
    }

    public static string? CheckStale(RelationFacts facts, IReadOnlyDictionary<string, string> current)
    {
        if (facts.SourceHashes.Count != current.Count) return "关系事实已过期，请重新 relate extract";
        foreach (var kv in current)
            if (!facts.SourceHashes.TryGetValue(kv.Key, out var old) || !string.Equals(old, kv.Value, StringComparison.Ordinal))
                return "关系事实已过期，请重新 relate extract";
        return null;
    }
}
```

`src/CadAgent.Data/Relations/RelationReport.cs`：
```csharp
using System.Text;
using CadAgent.Core;

namespace CadAgent.Data.Relations;

/// <summary>人类可读清册报告（spec §4）：按系统/房间/楼层汇总 + 歧义/残差；脱敏只写图名不写路径。</summary>
public static class RelationReport
{
    public static string Render(RelationFacts f, string drawingName)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {drawingName} 构件关系面");
        sb.AppendLine();
        sb.AppendLine($"> 构件 {f.Components.Count}；系统边 {f.SystemEdges.Count}；房间边 {f.RoomEdges.Count}；楼层边 {f.FloorEdges.Count}；歧义 {f.Ambiguities.Count}；残差 NoSystem {f.Residuals.NoSystem.Count} / NoRoom {f.Residuals.NoRoom.Count} / NoFloor {f.Residuals.NoFloor.Count}");
        sb.AppendLine();
        sb.AppendLine("## 按系统");
        sb.AppendLine();
        sb.AppendLine("| 系统 | 构件数 |");
        sb.AppendLine("|---|---|");
        foreach (var g in f.SystemEdges.GroupBy(e => e.System).OrderBy(g => g.Key, StringComparer.Ordinal))
            sb.AppendLine($"| {g.Key} | {g.Count()} |");
        sb.AppendLine();
        sb.AppendLine("## 按房间");
        sb.AppendLine();
        sb.AppendLine("| 房间 | 构件数 | 已确认 |");
        sb.AppendLine("|---|---|---|");
        foreach (var g in f.RoomEdges.GroupBy(e => (e.RoomId, e.RoomName)).OrderBy(g => g.Key.RoomId, StringComparer.Ordinal))
            sb.AppendLine($"| {g.Key.RoomName ?? g.Key.RoomId} ({g.Key.RoomId}) | {g.Count()} | {g.All(x => x.RoomConfirmed)} |");
        sb.AppendLine();
        sb.AppendLine("## 按楼层");
        sb.AppendLine();
        sb.AppendLine("| 楼层 | 构件数 |");
        sb.AppendLine("|---|---|");
        foreach (var g in f.FloorEdges.GroupBy(e => e.FloorNumber?.ToString() ?? "-").OrderBy(g => g.Key, StringComparer.Ordinal))
            sb.AppendLine($"| {g.Key} | {g.Count()} |");
        sb.AppendLine();
        sb.AppendLine("## 歧义");
        sb.AppendLine();
        foreach (var a in f.Ambiguities) sb.AppendLine($"- [{a.Kind}] {a.Handle}: {a.Reason}");
        if (f.Ambiguities.Count == 0) sb.AppendLine("（无）");
        sb.AppendLine();
        sb.AppendLine("## 残差");
        sb.AppendLine();
        foreach (var id in f.Residuals.NoSystem) sb.AppendLine($"- NoSystem: {id}");
        foreach (var id in f.Residuals.NoRoom) sb.AppendLine($"- NoRoom: {id}");
        foreach (var id in f.Residuals.NoFloor) sb.AppendLine($"- NoFloor: {id}");
        sb.AppendLine();
        sb.AppendLine("## Warnings");
        sb.AppendLine();
        foreach (var w in f.Warnings) sb.AppendLine($"- {w}");
        if (f.Warnings.Count == 0) sb.AppendLine("（无）");
        return sb.ToString();
    }
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~RelationStoreTests"`
Expected: PASS（3/3）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Relations/RelationStore.cs src/CadAgent.Data/Relations/RelationReport.cs \
        tests/CadAgent.Data.Tests/Relations/RelationStoreTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(relate): RelationJson/Store/Report（落盘+stale源哈希守卫+清册报告）"
```

---

### Task 4: CLI `relate extract`（确定性路径，不含 `--vision`）+ 路由 + 审计

**Files:**
- Create: `src/CadAgent.Cli/CommandRouter.Relate.cs`
- Modify: `src/CadAgent.Cli/CommandRouter.cs`（`Run` switch 加 `case "relate":`；`Usage` 文本加 `relate extract`）
- Test: `tests/CadAgent.Cli.Tests/RelateExtractCliTests.cs`

**Interfaces:**
- Consumes: T1 `RelationRuleSources.Load(agentDir, rulesPath, warnings, out hash)`、T2 `RelationExtractor.Extract(RelationInput)`、T3 `RelationStore`/`RelationReport`/`RelationJson`；既有 `SemanticOverlay.Load`、`DrawingSession.Load`、`BlockWalker.Walk`、`ArchFacts`、`OpenAudit`/`Identity`/`AuditEntry`、`DeleteStaleWorkingSidecar`/`Sha256`（`CommandRouter.ArchInfo.cs` 的 private 助手，同一 partial 类可用）。
- Produces: CLI `cadagent relate extract <图纸> [--project] [--rules <yaml>]`（后续 T5/T6/T7/T8 在 `Relate` switch 上继续加分支）；落盘 `<agentDir>/relations/relations.json` + `relations-report.md`；审计 `relate-extract`。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Cli.Tests/RelateExtractCliTests.cs`：
```csharp
using System.Text.Json;
using CadAgent.Cli;
using CadAgent.Core;
using CadAgent.Core.Audit;
using CadAgent.Data;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli.Tests;

public class RelateExtractCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("relate-extract-").FullName;

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string MakeDxf()
    {
        var doc = new ACadSharp.CadDocument();
        var layer = new ACadSharp.Tables.Layer("0");
        doc.Layers.Add(layer);
        doc.Entities.Add(new ACadSharp.Entities.Circle { Center = (CSMath.XYZ)new CSMath.XY(100, 100), Radius = 50, Layer = layer });
        doc.Entities.Add(new ACadSharp.Entities.TextEntity { InsertPoint = (CSMath.XYZ)new CSMath.XY(120, 100), Value = "AL1", Height = 30, Layer = layer });
        var path = Path.Combine(_dir, "a.dxf");
        using var fs = File.Create(path);
        ACadSharp.IO.DxfWriter.Write(fs, doc);
        return path;
    }

    private void SeedProject(string dxf)
    {
        var agent = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(agent);
        using var d = DrawingSession.Load(dxf);
        var walked = BlockWalker.Walk(d.Doc, d.Sheets).ToList();
        var comp = walked.First(w => w.Entity is ACadSharp.Entities.Circle);
        var overlay = new SemanticOverlay();
        overlay.Annotations.Add(new SemanticAnnotation(comp.HandlePath, SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", comp.SheetId));
        overlay.RoomCandidates.Add(new RoomCandidate("R1", "变配电室", comp.SheetId,
            new double[] { 0, 0, 1000, 0, 1000, 1000, 0, 1000 }, null, 1.0, 0.9, Provenance.GeometryInference,
            Array.Empty<string>(), RoomCandidateFlags.None, "ph", true, null, null));
        overlay.Storeys.Add(new StoreyRecord(comp.SheetId!, "1F", new[] { 1 }, FloorKind.Upper, "图名", 0.95,
            Provenance.LayerInference, false, false, null, null));
        overlay.Save(Path.Combine(agent, "semantic.json"));
    }

    [Fact]
    public void Extract_WritesRelations_Report_Audit_NoAbsolutePaths()
    {
        string dxf = MakeDxf();
        SeedProject(dxf);
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "extract", dxf, "--project", _dir }, sw, ew);
        Assert.Equal(0, rc);
        using var jd = JsonDocument.Parse(sw.ToString());
        Assert.Equal(1, jd.RootElement.GetProperty("components").GetArrayLength());
        Assert.Equal("lighting", jd.RootElement.GetProperty("systemEdges")[0].GetProperty("system").GetString());
        Assert.True(File.Exists(Path.Combine(_dir, ".cadagent", "relations", "relations.json")));
        Assert.True(File.Exists(Path.Combine(_dir, ".cadagent", "relations", "relations-report.md")));
        Assert.DoesNotMatch(@"[A-Za-z]:[\\/]", sw.ToString());
        var audit = new SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db")).ReadAll();
        Assert.Contains(audit, r => r.Entry.Kind == "relate-extract");
    }

    [Fact]
    public void Extract_MissingSemantic_Exit1WithGuidance()
    {
        string dxf = MakeDxf();
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "extract", dxf, "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("semantic.json", ew.ToString());
    }

    [Fact]
    public void Extract_Usage_Exit1()
    {
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "extract" }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("用法", ew.ToString());
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~RelateExtractCliTests"`
Expected: FAIL（`relate` 命令未注册 → exit 1 / 解析失败）

- [ ] **Step 3: 写实现**

`src/CadAgent.Cli/CommandRouter.Relate.cs`：
```csharp
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using CadAgent.Core;
using CadAgent.Core.Llm;
using CadAgent.Data;
using CadAgent.Data.Relations;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli;

public static partial class CommandRouter
{
    private static readonly JsonSerializerOptions RelationArchJsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private static int Relate(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 2)
        {
            stderr.WriteLine("relate 需要子命令: extract|list|room|system|show|ask");
            return 1;
        }
        return positional[1] switch
        {
            "extract" => RelateExtract(args, positional, agentDir, session, stdout, stderr),
            _ => UnknownRelateSubcommand(positional[1], stderr),
        };
    }

    private static int UnknownRelateSubcommand(string sub, TextWriter stderr)
    {
        stderr.WriteLine($"未知 relate 子命令: {sub}（可用: extract|list|room|system|show|ask）");
        return 1;
    }

    /// <summary>relate extract &lt;图纸&gt; [--project] [--rules]：纯读原件→work copy→提取→落盘→审计。</summary>
    private static int RelateExtract(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3)
        {
            stderr.WriteLine("用法: cadagent relate extract <图纸路径> [--project <dir>] [--rules <yaml>] [--vision] [--confirm-egress] [--vision-max-blocks <N>]");
            return 1;
        }
        string source = positional[2];
        if (!File.Exists(source)) { stderr.WriteLine($"图纸不存在: {Path.GetFileName(source)}"); return 1; }

        string semanticPath = Path.Combine(agentDir, "semantic.json");
        if (!File.Exists(semanticPath))
        {
            stderr.WriteLine("缺少 semantic.json：请先 semantic scan --drawing <图纸> [--skill <技能包>]");
            return 1;
        }
        SemanticOverlay overlay;
        try { overlay = SemanticOverlay.Load(semanticPath); }
        catch (Exception ex) { stderr.WriteLine($"semantic.json 损坏: {ex.Message}"); return 1; }
        if (overlay.RoomCandidates.Count == 0)
        {
            stderr.WriteLine("无 RoomCandidates：请先运行 semantic rooms（房间候选）");
            return 1;
        }
        if (overlay.Storeys.Count == 0)
        {
            stderr.WriteLine("无 Storeys：请先运行 semantic storeys（楼层归属）");
            return 1;
        }

        var warnings = new List<string>();
        var rules = RelationRuleSources.Load(agentDir, GetOption(args, "--rules"), warnings, out var rulesHash);

        var shaBefore = RelateSha256(source);
        var dir = RelationStore.DirFor(agentDir);
        Directory.CreateDirectory(dir);
        var workCopy = Path.Combine(dir, Path.GetFileNameWithoutExtension(source) + ".work" + Path.GetExtension(source));
        File.Copy(source, workCopy, overwrite: true);
        DeleteStaleWorkingSidecar(workCopy);
        DrawingSession doc;
        try { doc = DrawingSession.Load(workCopy); }
        catch (Exception ex) { stderr.WriteLine($"读图失败: {ex.Message}"); return 1; }
        var walked = BlockWalker.Walk(doc.Doc, doc.Sheets).ToList();

        ArchFacts? archInfo = null;
        string archPath = Path.Combine(agentDir, "archinfo", "arch-info.json");
        if (File.Exists(archPath))
        {
            try { archInfo = JsonSerializer.Deserialize<ArchFacts>(File.ReadAllText(archPath), RelationArchJsonOpts); }
            catch (Exception ex) { warnings.Add($"arch-info 对账跳过（读取失败: {ex.Message}）"); }
        }
        else warnings.Add("arch-info 对账跳过（无 arch-info.json）");

        var hashes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["semantic"] = RelationStore.Sha256Hex(semanticPath),
            ["archinfo"] = File.Exists(archPath) ? RelationStore.Sha256Hex(archPath) : "<absent>",
            ["rules"] = rulesHash,
        };

        var facts = RelationExtractor.Extract(new RelationInput(overlay, walked, archInfo, rules,
            Path.GetFileName(source), hashes));
        facts = facts with { Warnings = warnings.Concat(facts.Warnings).ToList() };

        if (RelateSha256(source) != shaBefore) { stderr.WriteLine("原件 SHA 变化——中止（违反不变量 9）"); return 1; }

        RelationStore.Save(RelationStore.PathFor(agentDir), facts);
        File.WriteAllText(RelationStore.ReportPathFor(agentDir), RelationReport.Render(facts, Path.GetFileName(source)));

        using (var audit = OpenAudit(agentDir))
        {
            var op = Identity(agentDir).Current;
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "relate", "relate-extract", Path.GetFileName(source),
                JsonSerializer.Serialize(new
                {
                    components = facts.Components.Count,
                    systemEdges = facts.SystemEdges.Count,
                    roomEdges = facts.RoomEdges.Count,
                    floorEdges = facts.FloorEdges.Count,
                    ambiguities = facts.Ambiguities.Count,
                    noSystem = facts.Residuals.NoSystem.Count,
                    noRoom = facts.Residuals.NoRoom.Count,
                    noFloor = facts.Residuals.NoFloor.Count,
                    sourceHashes = hashes.ToDictionary(kv => kv.Key, kv => kv.Value.Length > 8 ? kv.Value[..8] : kv.Value),
                }), "", "", "", ""));
        }
        stdout.WriteLine(RelationJson.Serialize(facts));
        return 0;
    }

    private static string RelateSha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs));
    }
}
```

`src/CadAgent.Cli/CommandRouter.cs` 修改：
- `Run` 的 switch 加一行（`case "archinfo"` 之后）：
```csharp
                case "relate": return Relate(args, positional, agentDir, session, stdout, stderr);
```
- `Usage` 文本 `archinfo extract|view>` 改为 `archinfo extract|relate extract|view>`。

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~RelateExtractCliTests"`
Expected: PASS（3/3）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Cli/CommandRouter.Relate.cs src/CadAgent.Cli/CommandRouter.cs \
        tests/CadAgent.Cli.Tests/RelateExtractCliTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(relate): CLI relate extract（overlay/archinfo/规则/落盘/审计/stale哈希）"
```

---

### Task 5: CLI 确定性查询 `relate list|room|system|show` + stale 守卫

**Files:**
- Modify: `src/CadAgent.Cli/CommandRouter.Relate.cs`（加 `list/room/system/show` 分支与实现）
- Test: `tests/CadAgent.Cli.Tests/RelateQueryCliTests.cs`

**Interfaces:**
- Consumes: T3 `RelationStore.Load/ComputeSourceHashes/CheckStale/PathFor`、T1 记录、`SemanticJsonOpts`。
- Produces: CLI `relate list [--system <S>] [--room <id>] [--floor <n>] [--class <c>] [--json]`、`relate room <roomId>`、`relate system <S>`、`relate show <factId>`；无命中 exit 2；stale exit 1。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Cli.Tests/RelateQueryCliTests.cs`：
```csharp
using System.Text.Json;
using CadAgent.Cli;
using CadAgent.Core;
using CadAgent.Data.Relations;

namespace CadAgent.Cli.Tests;

public class RelateQueryCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("relate-q-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private void Seed()
    {
        var agent = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(Path.Combine(agent, "relations"));
        var hashes = RelationStore.ComputeSourceHashes(agent, null, new List<string>());
        var f = new RelationFacts(1, "a.dwg", hashes,
            new[]
            {
                new ComponentFact("comp:S0:H1", "H1", "S0", SemanticClass.Lighting, "照明配电箱", "AL1", 100, 100, Provenance.LayerInference, 0.8, "照明层"),
                new ComponentFact("comp:S0:H2", "H2", "S0", SemanticClass.Equipment, "无名", null, 200, 100, Provenance.LayerInference, 0.8, "设备"),
            },
            new[] { new SystemEdge("rel-sys:S0:H1", "comp:S0:H1", "lighting", "lighting/codePrefix/AL", Provenance.RuleInference, 0.95, "m") },
            new[] { new RoomEdge("rel-room:S0:H1", "comp:S0:H1", "R1", "变配电室", true, 1.0, "pip") },
            new[] { new FloorEdge("rel-floor:S0:H1", "comp:S0:H1", "S0", "floor:1", 1, FloorKind.Upper, 0.95, "e") },
            Array.Empty<RelationAmbiguity>(),
            new RelationResiduals(new[] { "comp:S0:H2" }, new[] { "comp:S0:H2" }, new[] { "comp:S0:H2" }),
            Array.Empty<string>());
        RelationStore.Save(RelationStore.PathFor(agent), f);
    }

    [Fact]
    public void List_BySystem_Json_ReturnsRow()
    {
        Seed();
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "list", "--system", "lighting", "--json", "--project", _dir }, sw, ew);
        Assert.Equal(0, rc);
        using var d = JsonDocument.Parse(sw.ToString());
        Assert.Equal(1, d.RootElement.GetProperty("count").GetInt32());
        Assert.Equal("AL1", d.RootElement.GetProperty("rows")[0].GetProperty("code").GetString());
    }

    [Fact]
    public void List_NoHit_Exit2()
    {
        Seed();
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "list", "--system", "fire", "--project", _dir }, sw, ew);
        Assert.Equal(2, rc);
    }

    [Fact]
    public void Room_And_System_ShowRowsWithCount()
    {
        Seed();
        var sw = new StringWriter(); var ew = new StringWriter();
        Assert.Equal(0, CommandRouter.Run(new[] { "relate", "room", "R1", "--project", _dir }, sw, ew));
        Assert.Contains("变配电室", sw.ToString());
        Assert.Contains("计数: 1", sw.ToString());
        sw = new StringWriter(); ew = new StringWriter();
        Assert.Equal(0, CommandRouter.Run(new[] { "relate", "system", "lighting", "--project", _dir }, sw, ew));
        Assert.Contains("计数: 1", sw.ToString());
    }

    [Fact]
    public void Show_Detail_And_Unknown_Exit2()
    {
        Seed();
        var sw = new StringWriter(); var ew = new StringWriter();
        Assert.Equal(0, CommandRouter.Run(new[] { "relate", "show", "comp:S0:H1", "--project", _dir }, sw, ew));
        Assert.Contains("lighting", sw.ToString());
        Assert.Contains("R1", sw.ToString());
        sw = new StringWriter(); ew = new StringWriter();
        Assert.Equal(2, CommandRouter.Run(new[] { "relate", "show", "nope", "--project", _dir }, sw, ew));
    }

    [Fact]
    public void Stale_SourceChanged_Exit1()
    {
        Seed();
        File.WriteAllText(Path.Combine(_dir, ".cadagent", "semantic.json"), "{\"changed\":1}");
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "list", "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("过期", ew.ToString());
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~RelateQueryCliTests"`
Expected: FAIL（未知子命令 exit 1 ≠ 期望）

- [ ] **Step 3: 写实现**

`src/CadAgent.Cli/CommandRouter.Relate.cs` 修改：
- `Relate(...)` switch 加：
```csharp
            "list" => RelateList(args, agentDir, stdout, stderr),
            "room" => RelateRoomOrSystem(args, positional, agentDir, stdout, stderr, byRoom: true),
            "system" => RelateRoomOrSystem(args, positional, agentDir, stdout, stderr, byRoom: false),
            "show" => RelateShow(args, positional, agentDir, stdout, stderr),
```
- 下方追加实现：

```csharp
    private sealed record RelateRow(string FactId, string Handle, string? SheetId, string Class,
        string? Name, string? Code, string System, string? RoomId, string? RoomName, int? FloorNumber, string? Kind);

    private static (RelationFacts? Facts, int Code) LoadRelationsOrFail(string[] args, string agentDir, TextWriter stderr)
    {
        string path = RelationStore.PathFor(agentDir);
        if (!File.Exists(path)) { stderr.WriteLine("关系事实未建：请先 relate extract <图纸>"); return (null, 1); }
        RelationFacts? facts;
        try { facts = RelationStore.Load(path); }
        catch (Exception ex) { stderr.WriteLine($"relations.json 损坏: {ex.Message}"); return (null, 1); }
        var current = RelationStore.ComputeSourceHashes(agentDir, GetOption(args, "--rules"), new List<string>());
        var stale = RelationStore.CheckStale(facts!, current);
        if (stale is not null) { stderr.WriteLine(stale); return (null, 1); }
        return (facts, 0);
    }

    private static List<RelateRow> BuildRelateRows(RelationFacts f, string? system, string? roomId, int? floor, string? cls)
    {
        var rows = new List<RelateRow>();
        foreach (var c in f.Components)
        {
            string sy = f.SystemEdges.FirstOrDefault(e => e.ComponentId == c.FactId)?.System ?? "";
            var rm = f.RoomEdges.FirstOrDefault(e => e.ComponentId == c.FactId);
            var fls = f.FloorEdges.Where(e => e.ComponentId == c.FactId).ToList();
            if (fls.Count == 0) rows.Add(new RelateRow(c.FactId, c.Handle, c.SheetId, c.Class.ToString(), c.Name, c.Code, sy, rm?.RoomId, rm?.RoomName, null, null));
            else foreach (var fe in fls)
                rows.Add(new RelateRow(c.FactId, c.Handle, c.SheetId, c.Class.ToString(), c.Name, c.Code, sy, rm?.RoomId, rm?.RoomName, fe.FloorNumber, fe.Kind?.ToString()));
        }
        return rows
            .Where(r => system is null || string.Equals(r.System, system, StringComparison.OrdinalIgnoreCase))
            .Where(r => roomId is null || string.Equals(r.RoomId, roomId, StringComparison.Ordinal))
            .Where(r => floor is null || r.FloorNumber == floor)
            .Where(r => cls is null || string.Equals(r.Class, cls, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.System, StringComparer.Ordinal).ThenBy(r => r.RoomId ?? "", StringComparer.Ordinal)
            .ThenBy(r => r.Handle, StringComparer.Ordinal).ThenBy(r => r.FloorNumber ?? 0)
            .ToList();
    }

    private static string RelateLine(RelateRow r) =>
        $"{r.FactId}\t{r.System}\t{r.RoomName ?? "-"}\t{r.FloorNumber?.ToString() ?? "-"}\t{r.Class}\t{r.Name ?? ""}";

    private static int RelateList(string[] args, string agentDir, TextWriter stdout, TextWriter stderr)
    {
        int? floor = null;
        if (GetOption(args, "--floor") is { Length: > 0 } fl)
        {
            if (!int.TryParse(fl, out int fv)) { stderr.WriteLine($"--floor 不是整数: {fl}"); return 1; }
            floor = fv;
        }
        var load = LoadRelationsOrFail(args, agentDir, stderr);
        if (load.Facts is null) return 1;
        var rows = BuildRelateRows(load.Facts, GetOption(args, "--system"), GetOption(args, "--room"), floor, GetOption(args, "--class"));
        if (rows.Count == 0) { stdout.WriteLine("无命中"); return 2; }
        if (args.Contains("--json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                rows = rows.Select(r => new
                {
                    factId = r.FactId, handle = r.Handle, sheetId = r.SheetId, @class = r.Class,
                    name = r.Name, code = r.Code, system = r.System, roomId = r.RoomId,
                    roomName = r.RoomName, floorNumber = r.FloorNumber, kind = r.Kind,
                }),
                count = rows.Count,
            }, SemanticJsonOpts));
            return 0;
        }
        foreach (var r in rows) stdout.WriteLine(RelateLine(r));
        return 0;
    }

    private static int RelateRoomOrSystem(string[] args, string[] positional, string agentDir,
        TextWriter stdout, TextWriter stderr, bool byRoom)
    {
        if (positional.Length < 3)
        {
            stderr.WriteLine(byRoom ? "用法: cadagent relate room <roomId>" : "用法: cadagent relate system <系统code>");
            return 1;
        }
        var load = LoadRelationsOrFail(args, agentDir, stderr);
        if (load.Facts is null) return 1;
        var rows = byRoom
            ? BuildRelateRows(load.Facts, null, positional[2], null, null)
            : BuildRelateRows(load.Facts, positional[2], null, null, null);
        if (rows.Count == 0) { stdout.WriteLine("无命中"); return 2; }
        foreach (var r in rows) stdout.WriteLine(RelateLine(r));
        stdout.WriteLine($"计数: {rows.Count}");
        return 0;
    }

    private static int RelateShow(string[] args, string[] positional, string agentDir, TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3) { stderr.WriteLine("用法: cadagent relate show <factId>"); return 1; }
        var load = LoadRelationsOrFail(args, agentDir, stderr);
        if (load.Facts is null) return 1;
        var f = load.Facts;
        var c = f.Components.FirstOrDefault(x => string.Equals(x.FactId, positional[2], StringComparison.Ordinal));
        if (c is null) { stdout.WriteLine("无命中"); return 2; }
        var sy = f.SystemEdges.FirstOrDefault(e => e.ComponentId == c.FactId);
        var rm = f.RoomEdges.FirstOrDefault(e => e.ComponentId == c.FactId);
        var fls = f.FloorEdges.Where(e => e.ComponentId == c.FactId).ToList();
        stdout.WriteLine($"Id: {c.FactId}");
        stdout.WriteLine($"Handle: {c.Handle}  Sheet: {c.SheetId ?? "-"}  Class: {c.Class}");
        stdout.WriteLine($"Name: {c.Name ?? ""}  Code: {c.Code ?? ""}");
        stdout.WriteLine($"X,Y: {c.X:0.###},{c.Y:0.###}  Confidence: {c.Confidence}  Provenance: {c.Provenance}  Evidence: {c.Evidence}");
        if (sy is not null) stdout.WriteLine($"System: {sy.System}  Rule: {sy.RuleId}  Confidence: {sy.Confidence}  Evidence: {sy.Evidence}");
        if (rm is not null) stdout.WriteLine($"Room: {rm.RoomId} {rm.RoomName ?? ""}  Confirmed: {rm.RoomConfirmed}  Evidence: {rm.Evidence}");
        foreach (var fe in fls) stdout.WriteLine($"Floor: {fe.FloorNumber?.ToString() ?? "-"} {fe.Kind}  Confidence: {fe.Confidence}  Evidence: {fe.Evidence}");
        return 0;
    }
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~RelateQueryCliTests"`
Expected: PASS（5/5）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Cli/CommandRouter.Relate.cs tests/CadAgent.Cli.Tests/RelateQueryCliTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(relate): CLI确定性查询 relate list/room/system/show（stale守卫/exit2无命中）"
```

---

### Task 6: `relate ask` 带引问答（`RelationRecall` + `RelationAskService` + CLI）

**Files:**
- Create: `src/CadAgent.Data/Relations/RelationRecall.cs`
- Create: `src/CadAgent.Data/Relations/RelationAskService.cs`
- Modify: `src/CadAgent.Cli/CommandRouter.Relate.cs`（加 `"ask"` 分支 + `RelateAsk`）
- Test: `tests/CadAgent.Data.Tests/Relations/RelationAskTests.cs`、`tests/CadAgent.Cli.Tests/RelateAskCliTests.cs`

**Interfaces:**
- Consumes: T3 `RelationStore`/`RelationFacts`；既有 `ClauseSearch.Tokenize`（internal，同 Data 程序集）、`ClauseAskService.HashQuestion`、`ILlmClient`/`ChatRequest`/`ChatMessage`/`ChatResponse`、`LlmConfigStore`/`EgressPolicy`/`DpapiKeyProtector`/`OpenAiClient`/`LlmClientFactory`、`OpenAudit`/`Identity`/`AuditEntry`。
- Produces: `RelationHit(FactId, Text, Score)`、`RelationRecall.Search(facts, query, topK=16)`、`RelationAskResult`、`RelationAskService.SystemPrompt/BuildPrompt/ExtractCitations/ValidateCitations/Ask`；CLI `relate ask <问题> [--top-k 16] [--profile <name>] [--confirm-egress] [--rules <yaml>]`（exit 0/3/1）。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/Relations/RelationAskTests.cs`：
```csharp
using CadAgent.Core;
using CadAgent.Core.Llm;
using CadAgent.Data.Relations;

namespace CadAgent.Data.Tests;

public class RelationAskTests
{
    private static RelationFacts Facts() => new(1, "a.dwg",
        new Dictionary<string, string>(),
        new[]
        {
            new ComponentFact("comp:S0:H1", "H1", "S0", SemanticClass.Lighting, "照明配电箱", "AL1", 100, 100, Provenance.LayerInference, 0.8, "照明层"),
            new ComponentFact("comp:S0:H2", "H2", "S0", SemanticClass.Equipment, "排风机", "PF-1", 200, 100, Provenance.LayerInference, 0.8, "设备"),
        },
        new[] { new SystemEdge("rel-sys:S0:H1", "comp:S0:H1", "lighting", "lighting/codePrefix/AL", Provenance.RuleInference, 0.95, "m") },
        new[] { new RoomEdge("rel-room:S0:H1", "comp:S0:H1", "R1", "变配电室", true, 1.0, "pip") },
        new[] { new FloorEdge("rel-floor:S0:H1", "comp:S0:H1", "S0", "floor:1", 1, FloorKind.Upper, 0.95, "e") },
        Array.Empty<RelationAmbiguity>(),
        new RelationResiduals(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>()), Array.Empty<string>());

    private sealed class FakeLlm : ILlmClient
    {
        public int Calls;
        public Func<int, string> Reply;
        public FakeLlm(Func<int, string> reply) => Reply = reply;
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        { Calls++; return Task.FromResult(new ChatResponse(Reply(Calls), new TokenUsage(1, 1), "fake-model")); }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    [Fact]
    public void Recall_Query照明_FindsComponentAndSystemEdge()
    {
        var hits = RelationRecall.Search(Facts(), "照明配电箱", 16);
        Assert.Contains(hits, h => h.FactId == "comp:S0:H1");
        Assert.All(hits, h => Assert.True(h.Score > 0));
    }

    [Fact]
    public void BuildPrompt_ListsIdsAndText()
    {
        var hits = RelationRecall.Search(Facts(), "照明配电箱", 16);
        string p = RelationAskService.BuildPrompt("照明配电箱有哪些？", hits);
        Assert.Contains("ID=comp:S0:H1", p);
        Assert.Contains("照明配电箱", p);
        Assert.Contains("照明配电箱有哪些？", p);
    }

    [Fact]
    public void Ask_CitationsInRecall_Succeeds()
    {
        var hits = new[] { new RelationHit("comp:S0:H1", "照明配电箱 AL1", 1.2) };
        var llm = new FakeLlm(_ => "有一个照明配电箱 [fact:comp:S0:H1]。");
        var r = RelationAskService.Ask("照明配电箱有哪些？", hits, llm);
        Assert.True(r.Ok);
        Assert.Contains("comp:S0:H1", r.CitedIds);
    }

    [Fact]
    public void Ask_ZeroCitation_Refuses()
    {
        var hits = new[] { new RelationHit("comp:S0:H1", "照明配电箱 AL1", 1.2) };
        var r = RelationAskService.Ask("q", hits, new FakeLlm(_ => "无引用回答"));
        Assert.False(r.Ok);
        Assert.Contains("引用", r.RefusalReason);
    }

    [Fact]
    public void Ask_CitationOutsideRecall_Refuses()
    {
        var hits = new[] { new RelationHit("comp:S0:H1", "照明配电箱 AL1", 1.2) };
        var r = RelationAskService.Ask("q", hits, new FakeLlm(_ => "见 [fact:comp:other]。"));
        Assert.False(r.Ok);
        Assert.Contains("comp:other", r.RefusalReason);
    }

    [Fact]
    public void Ask_LlmThrowsTwice_RefusesAfterBoundedRetry()
    {
        var hits = new[] { new RelationHit("comp:S0:H1", "照明配电箱 AL1", 1.2) };
        var llm = new FakeLlm(_ => throw new LlmException("boom"));
        var r = RelationAskService.Ask("q", hits, llm);
        Assert.False(r.Ok);
        Assert.Equal(2, llm.Calls);
    }
}
```

`tests/CadAgent.Cli.Tests/RelateAskCliTests.cs`：
```csharp
using CadAgent.Cli;
using CadAgent.Core;
using CadAgent.Core.Audit;
using CadAgent.Core.Llm;
using CadAgent.Data.Relations;

namespace CadAgent.Cli.Tests;

public class RelateAskCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("relate-ask-").FullName;
    private readonly FakeLlm _llm = new();

    private sealed class FakeLlm : ILlmClient
    {
        public string Reply = "";
        public int Calls;
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        { Calls++; return Task.FromResult(new ChatResponse(Reply, new TokenUsage(1, 1), "chat-model")); }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    public RelateAskCliTests()
    {
        var agent = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(Path.Combine(agent, "relations"));
        var store = LlmConfigStore.Load(Path.Combine(agent, "llm-profiles.json"));
        store.Upsert(new ProviderProfile("chat", "https://example.test/v1", "chat-model", false, DataPolicy.CloudAllowed, new ProfileLimits()));
        store.SetActive("chat");
        store.Save();
        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", "sk-test");
        CommandRouter.LlmClientFactory = (p, k) => _llm;
        var hashes = RelationStore.ComputeSourceHashes(agent, null, new List<string>());
        RelationStore.Save(RelationStore.PathFor(agent), new RelationFacts(1, "a.dwg", hashes,
            new[] { new ComponentFact("comp:S0:H1", "H1", "S0", SemanticClass.Lighting, "照明配电箱", "AL1", 100, 100, Provenance.LayerInference, 0.8, "照明层") },
            new[] { new SystemEdge("rel-sys:S0:H1", "comp:S0:H1", "lighting", "lighting/codePrefix/AL", Provenance.RuleInference, 0.95, "m") },
            new[] { new RoomEdge("rel-room:S0:H1", "comp:S0:H1", "R1", "变配电室", true, 1.0, "pip") },
            Array.Empty<FloorEdge>(), Array.Empty<RelationAmbiguity>(),
            new RelationResiduals(Array.Empty<string>(), Array.Empty<string>(), new[] { "comp:S0:H1" }), Array.Empty<string>()));
    }

    public void Dispose()
    {
        CommandRouter.LlmClientFactory = null;
        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", null);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Ask_WithoutConfirmEgress_ExitsOne_NoLlmCall()
    {
        _llm.Reply = "有一个 [fact:comp:S0:H1]。";
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "ask", "照明配电箱", "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("--confirm-egress", ew.ToString());
        Assert.Equal(0, _llm.Calls);
    }

    [Fact]
    public void Ask_WithConfirm_CitedAnswer_Audit()
    {
        _llm.Reply = "有一个照明配电箱 [fact:comp:S0:H1]。";
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "ask", "照明配电箱", "--confirm-egress", "--project", _dir }, sw, ew);
        Assert.Equal(0, rc);
        Assert.Contains("派生回答，非原文", sw.ToString());
        Assert.Contains("comp:S0:H1", sw.ToString());
        var audit = new SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db")).ReadAll();
        Assert.Contains(audit, r => r.Entry.Kind == "relate-ask");
    }

    [Fact]
    public void Ask_CitationOutsideRecall_ExitsThree()
    {
        _llm.Reply = "见 [fact:comp:other]。";
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "ask", "照明配电箱", "--confirm-egress", "--project", _dir }, sw, ew);
        Assert.Equal(3, rc);
        Assert.Contains("拒答", ew.ToString());
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~RelationAskTests"`
Expected: FAIL（类型不存在）

- [ ] **Step 3: 写实现**

`src/CadAgent.Data/Relations/RelationRecall.cs`：
```csharp
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Relations;

public sealed record RelationHit(string FactId, string Text, double Score);

/// <summary>关系事实 BM25 召回（口径沿用 ClauseSearch：字母数字词+CJK 二元组；排序 分数降序→FactId Ordinal）。</summary>
public static class RelationRecall
{
    private const double K1 = 1.2;
    private const double B = 0.75;

    public static IReadOnlyList<RelationHit> Search(RelationFacts facts, string query, int topK = 16)
    {
        var qTokens = ClauseSearch.Tokenize(query).ToList();
        if (qTokens.Count == 0) return Array.Empty<RelationHit>();
        var docs = Docs(facts).ToList();
        if (docs.Count == 0) return Array.Empty<RelationHit>();
        var docTokens = docs.Select(d => ClauseSearch.Tokenize(d.Text).ToList()).ToList();
        double avgDl = docTokens.Count == 0 ? 0 : docTokens.Average(t => (double)t.Count);
        if (avgDl <= 0) return Array.Empty<RelationHit>();
        int n = docs.Count;
        var df = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var tokens in docTokens)
            foreach (var t in tokens.Distinct(StringComparer.Ordinal))
                df[t] = df.GetValueOrDefault(t) + 1;
        var hits = new List<RelationHit>();
        for (int di = 0; di < docs.Count; di++)
        {
            var tokens = docTokens[di];
            var tf = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var t in tokens) tf[t] = tf.GetValueOrDefault(t) + 1;
            double score = 0;
            foreach (var qt in qTokens.Distinct(StringComparer.Ordinal))
            {
                if (!tf.TryGetValue(qt, out int f) || f == 0) continue;
                int docFreq = df.GetValueOrDefault(qt);
                double idf = Math.Log(1 + (n - docFreq + 0.5) / (docFreq + 0.5));
                double denom = f + K1 * (1 - B + B * tokens.Count / avgDl);
                score += idf * (f * (K1 + 1)) / denom;
            }
            if (score > 0) hits.Add(new RelationHit(docs[di].FactId, docs[di].Text, score));
        }
        var ordered = hits.OrderByDescending(h => h.Score).ThenBy(h => h.FactId, StringComparer.Ordinal).ToList();
        return topK > 0 ? ordered.Take(topK).ToList() : ordered;
    }

    internal static IEnumerable<(string FactId, string Text)> Docs(RelationFacts f)
    {
        foreach (var c in f.Components)
            yield return (c.FactId, $"{c.FactId} 构件 {c.Class} {c.Name} {c.Code} {c.Evidence}");
        foreach (var e in f.SystemEdges)
            yield return (e.FactId, $"{e.FactId} 系统 {e.System} {e.Evidence}");
        foreach (var e in f.RoomEdges)
            yield return (e.FactId, $"{e.FactId} 房间 {e.RoomName} {e.RoomId}");
        foreach (var e in f.FloorEdges)
            yield return (e.FactId, $"{e.FactId} 楼层 {e.FloorNumber} {e.Kind}");
    }
}
```

`src/CadAgent.Data/Relations/RelationAskService.cs`：
```csharp
using System.Text;
using System.Text.RegularExpressions;
using CadAgent.Core;
using CadAgent.Core.Llm;

namespace CadAgent.Data.Relations;

public sealed record RelationAskResult(bool Ok, string? Answer, string? RefusalReason,
    IReadOnlyList<RelationHit> Recalled, IReadOnlyList<string> CitedIds, string? Model);

/// <summary>relate ask 带引问答（沿 clause ask 先例）：引用 [fact:FactId] 强制 ≥1 且 ∈ 召回集（fail-closed）。</summary>
public static class RelationAskService
{
    public const string SystemPrompt =
        "你是电气设计图纸清册助手。只依据提供的关系事实条目回答；引用事实时必须在相应句末标注 [fact:事实ID]，" +
        "ID 必须逐字取自编号表，不得编造事实、ID 或条目内未载的内容。";

    private static readonly Regex CitationRx = new(@"\[fact:([^\]]+?)\]", RegexOptions.Compiled);

    public static string BuildPrompt(string question, IReadOnlyList<RelationHit> hits)
    {
        var sb = new StringBuilder();
        sb.AppendLine("【关系事实表】");
        for (int i = 0; i < hits.Count; i++) sb.AppendLine($"[{i + 1}] ID={hits[i].FactId} {hits[i].Text}");
        sb.AppendLine("【问题】");
        sb.AppendLine(question);
        sb.AppendLine("请依据以上事实作答，每个结论后用 [fact:ID] 标注出处（ID 取自上表 ID= 后的原文）。");
        return sb.ToString();
    }

    public static IReadOnlyList<string> ExtractCitations(string answer) =>
        CitationRx.Matches(answer).Select(m => m.Groups[1].Value.Trim()).Distinct(StringComparer.Ordinal).ToList();

    public static string? ValidateCitations(string answer, IReadOnlyList<RelationHit> hits)
    {
        var cited = ExtractCitations(answer);
        if (cited.Count == 0) return "答案未包含任何 [fact:ID] 引用";
        var allowed = new HashSet<string>(hits.Select(h => h.FactId), StringComparer.Ordinal);
        var bad = cited.Where(c => !allowed.Contains(c)).ToList();
        if (bad.Count > 0) return "答案引用了不在召回集合的事实: " + string.Join(", ", bad);
        return null;
    }

    public static RelationAskResult Ask(string question, IReadOnlyList<RelationHit> hits, ILlmClient client)
    {
        if (hits.Count == 0)
            return new RelationAskResult(false, null, "召回为空", hits, Array.Empty<string>(), null);
        var req = new ChatRequest(new[]
        {
            new ChatMessage("system", SystemPrompt),
            new ChatMessage("user", BuildPrompt(question, hits)),
        }, MaxTokens: 1024, Temperature: 0.1);

        ChatResponse? resp = null;
        string? lastErr = null;
        for (int attempt = 0; attempt < 2 && resp is null; attempt++)
        {
            try { resp = client.ChatAsync(req).GetAwaiter().GetResult(); }
            catch (Exception ex) { lastErr = ex.Message; }
        }
        if (resp is null)
            return new RelationAskResult(false, null, $"LLM 调用失败: {lastErr}", hits, Array.Empty<string>(), null);
        var cited = ExtractCitations(resp.Content);
        string? invalid = ValidateCitations(resp.Content, hits);
        if (invalid is not null)
            return new RelationAskResult(false, resp.Content, invalid, hits, cited, resp.Model);
        return new RelationAskResult(true, resp.Content, null, hits, cited, resp.Model);
    }
}
```

`src/CadAgent.Cli/CommandRouter.Relate.cs` 修改：
- 文件头加 `using CadAgent.Data.Clauses;`（`ClauseAskService.HashQuestion`）与 `using CadAgent.Llm;`（`DpapiKeyProtector`/`OpenAiClient`）。
- `Relate` switch 加：`"ask" => RelateAsk(args, positional, agentDir, session, stdout, stderr),`
- 追加实现：

```csharp
    private static int RelateAsk(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3)
        {
            stderr.WriteLine("用法: cadagent relate ask <问题> [--top-k 16] [--profile <name>] [--confirm-egress] [--rules <yaml>]");
            return 1;
        }
        string question = positional[2];
        int topK = 16;
        if (GetOption(args, "--top-k") is { Length: > 0 } tk && (!int.TryParse(tk, out topK) || topK <= 0))
        { stderr.WriteLine($"--top-k 须为正整数: {tk}"); return 1; }

        var load = LoadRelationsOrFail(args, agentDir, stderr);
        if (load.Facts is null) return 1;

        var store = LlmConfigStore.Load(Path.Combine(agentDir, "llm-profiles.json"));
        string? chatName = GetOption(args, "--profile") ?? store.ActiveProfileName;
        var chatProfile = chatName is null ? null
            : store.Profiles.FirstOrDefault(p => string.Equals(p.Name, chatName, StringComparison.OrdinalIgnoreCase));
        if (chatProfile is null) { stderr.WriteLine("未配置聊天 profile（llm add/llm use，或 --profile <name>）"); return 1; }
        var egress = new EgressPolicy(agentDir);
        var decision = egress.Evaluate(chatProfile, drawingData: true);
        if (decision == EgressDecision.BlockedLocalOnly)
        { stderr.WriteLine($"数据出境被本地约束阻止（local-only 或 profile 仅限 localhost，profile={chatProfile.Name}）"); return 1; }
        if (decision == EgressDecision.NeedsFirstCloudConsent)
        {
            if (!args.Contains("--confirm-egress"))
            { stderr.WriteLine($"LLM 出境未确认（profile={chatProfile.Name}, policy={chatProfile.DataPolicy}）：加 --confirm-egress 确认"); return 1; }
            egress.ConfirmCloudConsent();
            using (var consentAudit = OpenAudit(agentDir))
            {
                var op = Identity(agentDir).Current;
                consentAudit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                    "relate", "egress-consent", chatProfile.Name,
                    JsonSerializer.Serialize(new { profile = chatProfile.Name, endpoint = chatProfile.Endpoint }), "", "", "", ""));
            }
        }
        var protector = new DpapiKeyProtector(Path.Combine(agentDir, "keys"));
        string? chatKey = DpapiKeyProtector.ResolveKey(protector, chatProfile.Name);
        if (string.IsNullOrEmpty(chatKey)) { stderr.WriteLine($"未找到档案 {chatProfile.Name} 的密钥（<agentDir>/keys/ 或 CADAGENT_LLM_API_KEY）"); return 1; }

        var hits = RelationRecall.Search(load.Facts!, question, topK);
        if (hits.Count == 0) { stderr.WriteLine("召回为空，拒答"); return 1; }

        RelationAskResult result;
        ILlmClient client = LlmClientFactory?.Invoke(chatProfile, chatKey) ?? new OpenAiClient(chatProfile, chatKey);
        try { result = RelationAskService.Ask(question, hits, client); }
        finally { (client as IDisposable)?.Dispose(); }

        string qHash = ClauseAskService.HashQuestion(question);
        var recalledIds = hits.Select(h => h.FactId).ToList();
        using (var audit = OpenAudit(agentDir))
        {
            var op = Identity(agentDir).Current;
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "relate", "relate-ask", qHash,
                JsonSerializer.Serialize(new
                {
                    questionHash = qHash, recalled = recalledIds, cited = result.CitedIds,
                    model = result.Model ?? chatProfile.Model, refused = !result.Ok, reason = result.RefusalReason,
                }), "", "", "", ""));
        }
        if (!result.Ok)
        {
            int code = result.Answer is null ? 1 : 3;
            stderr.WriteLine(code == 3 ? $"拒答（引用链 fail-closed）: {result.RefusalReason}" : $"拒答: {result.RefusalReason}");
            return code;
        }
        stdout.WriteLine("派生回答，非原文（仅供参考，[fact:ID] 回指关系事实）：");
        stdout.WriteLine(result.Answer);
        stdout.WriteLine($"引用: {string.Join(", ", result.CitedIds)}");
        return 0;
    }
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~RelationAskTests"`（6/6）与 `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~RelateAskCliTests"`（3/3）
Expected: PASS

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Relations/RelationRecall.cs src/CadAgent.Data/Relations/RelationAskService.cs \
        src/CadAgent.Cli/CommandRouter.Relate.cs \
        tests/CadAgent.Data.Tests/Relations/RelationAskTests.cs tests/CadAgent.Cli.Tests/RelateAskCliTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(relate): relate ask带引问答（BM25召回+[fact:ID]fail-closed+出境闸+审计）"
```

---

### Task 7: 视觉补盲数据层（`VisionReader` 加性图形入口 + `RelationVisionGate`）

**Files:**
- Modify: `src/CadAgent.Data/Vision/VisionReader.cs`（加性：`GraphicPrompt`/`VisionGraphicClaim`/`VisionGraphicTileRead`/`ReadGraphicTileAsync`/`ParseGraphicClaims`；既有 `Prompt`/`ParseClaims`/`ReadTileAsync` 逐字不变）
- Create: `src/CadAgent.Data/Relations/RelationVisionGate.cs`
- Test: `tests/CadAgent.Data.Tests/Relations/RelationVisionTests.cs`

**Interfaces:**
- Consumes: 既有 `VisionReader`/`ILlmClient`/`ChatRequest`；T2 `RelationLabelHint`；`SemanticOverlay`/`WalkedEntity`/`Insert`/`ArchText.TryGet`。
- Produces: `VisionGraphicClaim(Kind, Text, Region, Confidence)`、`VisionReader.ReadGraphicTileAsync(png, ct?)`、`VisionReader.ParseGraphicClaims(content)`（internal）；`VisionBlockCandidate(BlockName, Instances, Handle, SheetId)`、`VisionGateResult(ExtraAnnotations, LabelHints, Ambiguities)`、`RelationVisionGate.FindCandidates(overlay, walked, maxBlocks=20)`、`RelationVisionGate.Gate(candidates, claimsByBlock, walked)`、`RelationVisionGate.ParseGraphicResults(json)`、`MinConfidence=0.8`、`AcceptedConfidence=0.9`——T8 消费。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Data.Tests/Relations/RelationVisionTests.cs`：
```csharp
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data.Relations;
using CadAgent.Data.Semantic;
using CadAgent.Data.Vision;
using CSMath;

namespace CadAgent.Data.Tests;

public class RelationVisionTests
{
    private static WalkedEntity WI(string handle, double x, double y, string blockName, string sheet = "S0")
    {
        var blk = new BlockRecord(blockName);
        return new WalkedEntity(new Insert(blk) { InsertPoint = (XYZ)new XY(x, y) }, handle, "0", x, y, sheet, Array.Empty<(double X, double Y)>());
    }

    private static WalkedEntity WT(string handle, double x, double y, string text) =>
        new(new TextEntity { InsertPoint = (XYZ)new XY(x, y), Value = text }, handle, "0", x, y, "S0", Array.Empty<(double X, double Y)>());

    private sealed class FakeLlm : CadAgent.Core.ILlmClient
    {
        public string Reply = "";
        public Task<CadAgent.Core.ChatResponse> ChatAsync(CadAgent.Core.ChatRequest r, CancellationToken ct = default)
            => Task.FromResult(new CadAgent.Core.ChatResponse(Reply, new CadAgent.Core.TokenUsage(1, 1), "fake"));
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    [Fact]
    public void ParseGraphicClaims_ValidAndInvalid()
    {
        var (claims, err) = VisionReader.ParseGraphicClaims(
            "{\"claims\":[{\"kind\":\"symbol-class\",\"text\":\"Equipment\",\"region\":\"center\",\"confidence\":0.9}," +
            "{\"kind\":\"label-attach\",\"text\":\"PF-1\",\"region\":\"left\",\"confidence\":0.85}," +
            "{\"kind\":\"bogus\",\"text\":\"x\",\"region\":\"r\",\"confidence\":0.9}]}");
        Assert.Null(err);
        Assert.Equal(2, claims.Count);
        Assert.Equal("symbol-class", claims[0].Kind);
        Assert.Equal("Equipment", claims[0].Text);
        var (bad, berr) = VisionReader.ParseGraphicClaims("not json");
        Assert.Empty(bad);
        Assert.NotNull(berr);
    }

    [Fact]
    public void ReadGraphicTile_UsesGraphicPrompt_AndParsesClaims()
    {
        var llm = new FakeLlm { Reply = "{\"claims\":[{\"kind\":\"symbol-class\",\"text\":\"Lighting\",\"region\":\"c\",\"confidence\":0.9}]}" };
        var reader = new VisionReader(llm);
        var read = reader.ReadGraphicTileAsync(new byte[] { 1, 2, 3 }).GetAwaiter().GetResult();
        Assert.Single(read.Claims);
        Assert.Null(read.ParseError);
    }

    [Fact]
    public void FindCandidates_UnannotatedInsertBlocks_GroupedByBlockName()
    {
        var overlay = new SemanticOverlay();
        overlay.Annotations.Add(new SemanticAnnotation("I-ANNOT", SemanticClass.Lighting, Provenance.LayerInference, 0.8, "照明层", "S0"));
        var walked = new List<WalkedEntity>
        {
            WI("I-1", 0, 0, "BLK-X"), WI("I-2", 100, 0, "BLK-X"),
            WI("I-ANNOT", 200, 0, "BLK-OK"),
            WI("I-3", 300, 0, "BLK-Y"),
        };
        var cs = RelationVisionGate.FindCandidates(overlay, walked, 20);
        Assert.Equal(new[] { "BLK-X", "BLK-Y" }, cs.Select(c => c.BlockName));
        Assert.Equal(2, cs[0].Instances);
        Assert.Equal("I-1", cs[0].Handle);
    }

    [Fact]
    public void Gate_SymbolClass_OverTrust_AddsAnnotations_And_LabelAttachNeedsGtMatch()
    {
        var cands = new[] { new VisionBlockCandidate("BLK-X", 2, "I-1", "S0") };
        var claims = new Dictionary<string, IReadOnlyList<VisionGraphicClaim>>
        {
            ["BLK-X"] = new[]
            {
                new VisionGraphicClaim("symbol-class", "Equipment", "center", 0.9),
                new VisionGraphicClaim("label-attach", "PF-1", "left", 0.85),
                new VisionGraphicClaim("label-attach", "不存在的字", "right", 0.85),
                new VisionGraphicClaim("symbol-class", "Unknown", "center", 0.9),
            },
        };
        var walked = new List<WalkedEntity>
        {
            WI("I-1", 0, 0, "BLK-X"), WI("I-2", 100, 0, "BLK-X"),
            WT("T-1", 10, 10, "PF-1"),
        };
        var g = RelationVisionGate.Gate(cands, claims, walked);
        Assert.Equal(2, g.ExtraAnnotations.Count);
        Assert.All(g.ExtraAnnotations, a => Assert.Equal(SemanticClass.Equipment, a.Class));
        Assert.All(g.ExtraAnnotations, a => Assert.Equal(Provenance.LlmInference, a.Provenance));
        Assert.All(g.ExtraAnnotations, a => Assert.Equal(0.9, a.Confidence, 3));
        Assert.Contains(g.LabelHints, h => h.BlockName == "BLK-X" && h.Text == "PF-1");
        Assert.DoesNotContain(g.LabelHints, h => h.Text == "不存在的字");
        Assert.Contains(g.Ambiguities, a => a.Kind == "vision-rejected" && a.Reason.Contains("不存在的字"));
        Assert.Contains(g.Ambiguities, a => a.Kind == "vision-rejected" && a.Reason.Contains("Unknown"));
    }

    [Fact]
    public void Gate_LowConfidence_Rejected()
    {
        var cands = new[] { new VisionBlockCandidate("BLK-X", 1, "I-1", "S0") };
        var claims = new Dictionary<string, IReadOnlyList<VisionGraphicClaim>>
        {
            ["BLK-X"] = new[] { new VisionGraphicClaim("symbol-class", "Equipment", "c", 0.79) },
        };
        var g = RelationVisionGate.Gate(cands, claims, new List<WalkedEntity> { WI("I-1", 0, 0, "BLK-X") });
        Assert.Empty(g.ExtraAnnotations);
        Assert.Single(g.Ambiguities);
        Assert.Equal("vision-rejected", g.Ambiguities[0].Kind);
    }

    [Fact]
    public void ParseGraphicResults_ReadsViewOutput()
    {
        var d = RelationVisionGate.ParseGraphicResults(
            "{\"results\":[{\"block\":\"BLK-X\",\"claims\":[{\"kind\":\"symbol-class\",\"text\":\"Device\",\"region\":\"c\",\"confidence\":0.9}],\"parseError\":null}]}");
        Assert.Single(d);
        Assert.Equal("Device", d["BLK-X"][0].Text);
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~RelationVisionTests"`
Expected: FAIL（类型不存在）

- [ ] **Step 3: 写实现**

`src/CadAgent.Data/Vision/VisionReader.cs` 加性修改（在 `VisionTileRead` 记录下方加图形读图类型；在类内追加 `GraphicPrompt` 常量与 `ReadGraphicTileAsync`/`ParseGraphicClaims`）：
```csharp
public sealed record VisionGraphicClaim(string Kind, string Text, string Region, double Confidence);
public sealed record VisionGraphicTileRead(IReadOnlyList<VisionGraphicClaim> Claims, TokenUsage Usage, string? ParseError);
```
（类内）
```csharp
    /// <summary>图形语义补盲 prompt（加性并行入口；既有 Prompt/ReadTileAsync 逐字不变）。</summary>
    public const string GraphicPrompt =
        "你是建筑电气施工图读图引擎。这张图是 CAD 渲染瓦片（深色背景为渲染底色非图纸内容）。" +
        "只输出一个 JSON 对象：{\"claims\":[{\"kind\":\"symbol-class\"|\"label-attach\",\"text\":\"…\",\"region\":\"瓦片内相对位置\",\"confidence\":0.0~1.0}]}。" +
        "kind=symbol-class 时 text 必须是 Lighting/Equipment/Device 三者之一；kind=label-attach 时 text 是紧邻符号的设备编号或名称文字。" +
        "不可读/模糊区域给低 confidence；看不到的不要编造；不要输出 JSON 以外文字。";

    public async Task<VisionGraphicTileRead> ReadGraphicTileAsync(byte[] png, CancellationToken ct = default)
    {
        string dataUrl = "data:image/png;base64," + Convert.ToBase64String(png);
        var resp = await _client.ChatAsync(new ChatRequest(
            new[] { new ChatMessage("user", GraphicPrompt) }, 2048, ImageUrl: dataUrl), ct);
        var (claims, error) = ParseGraphicClaims(resp.Content);
        return new VisionGraphicTileRead(claims, resp.Usage, error);
    }

    internal static (IReadOnlyList<VisionGraphicClaim> Claims, string? Error) ParseGraphicClaims(string content)
    {
        string? json = TryExtractJson(content);
        if (json == null) return (Array.Empty<VisionGraphicClaim>(), "视觉输出非 JSON: " + Truncate(content));
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("claims", out var arr) || arr.ValueKind != JsonValueKind.Array)
                return (Array.Empty<VisionGraphicClaim>(), "视觉 JSON 缺 claims 数组");
            var list = new List<VisionGraphicClaim>();
            foreach (var e in arr.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.Object) continue;
                if (!e.TryGetProperty("kind", out var k) || k.ValueKind != JsonValueKind.String) continue;
                if (!e.TryGetProperty("text", out var t) || t.ValueKind != JsonValueKind.String) continue;
                if (!e.TryGetProperty("region", out var r) || r.ValueKind != JsonValueKind.String) continue;
                if (!e.TryGetProperty("confidence", out var c) || c.ValueKind != JsonValueKind.Number) continue;
                if (!c.TryGetDouble(out var conf) || conf < 0 || conf > 1) continue;
                string kind = k.GetString()!;
                if (kind is not ("symbol-class" or "label-attach")) continue;
                list.Add(new VisionGraphicClaim(kind, t.GetString()!, r.GetString()!, conf));
            }
            return (list, null);
        }
        catch (JsonException ex)
        {
            return (Array.Empty<VisionGraphicClaim>(), "视觉 JSON 解析失败: " + ex.Message);
        }
    }
```

`src/CadAgent.Data/Relations/RelationVisionGate.cs`：
```csharp
using System.Text.Json;
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Data.ArchInfo;
using CadAgent.Data.Semantic;
using CadAgent.Data.Vision;

namespace CadAgent.Data.Relations;

public sealed record VisionBlockCandidate(string BlockName, int Instances, string Handle, string? SheetId);

public sealed record VisionGateResult(
    IReadOnlyList<SemanticAnnotation> ExtraAnnotations,
    IReadOnlyList<RelationLabelHint> LabelHints,
    IReadOnlyList<RelationAmbiguity> Ambiguities);

/// <summary>视觉补盲（spec §5.5）：候选（无组件类 annotation 的块组）+ 过信闸（R-6/R-8）。</summary>
public static class RelationVisionGate
{
    public const double MinConfidence = 0.8;
    public const double AcceptedConfidence = 0.9;
    private static readonly HashSet<string> AllowedClasses = new(StringComparer.Ordinal) { "Lighting", "Equipment", "Device" };

    public static IReadOnlyList<VisionBlockCandidate> FindCandidates(
        SemanticOverlay overlay, IReadOnlyList<WalkedEntity> walked, int maxBlocks = 20)
    {
        var compHandles = overlay.Annotations
            .Where(a => a.Class is SemanticClass.Lighting or SemanticClass.Equipment or SemanticClass.Device)
            .Select(a => a.TargetHandle).ToHashSet(StringComparer.Ordinal);
        var list = new List<VisionBlockCandidate>();
        var groups = walked.Where(w => w.Entity is Insert ins && ins.Block is not null && !string.IsNullOrEmpty(ins.Block.Name))
            .GroupBy(w => ((Insert)w.Entity).Block!.Name, StringComparer.Ordinal);
        foreach (var g in groups)
        {
            if (g.Any(x => compHandles.Contains(x.HandlePath))) continue;
            var ordered = g.OrderBy(x => x.HandlePath, StringComparer.Ordinal).ToList();
            list.Add(new VisionBlockCandidate(g.Key, ordered.Count, ordered[0].HandlePath, ordered[0].SheetId));
        }
        return list.OrderBy(c => c.BlockName, StringComparer.Ordinal).Take(maxBlocks).ToList();
    }

    public static VisionGateResult Gate(
        IReadOnlyList<VisionBlockCandidate> candidates,
        IReadOnlyDictionary<string, IReadOnlyList<VisionGraphicClaim>> claimsByBlock,
        IReadOnlyList<WalkedEntity> walked)
    {
        var extra = new List<SemanticAnnotation>();
        var hints = new List<RelationLabelHint>();
        var amb = new List<RelationAmbiguity>();
        var handlesByBlock = walked.Where(w => w.Entity is Insert ins && ins.Block is not null)
            .GroupBy(w => ((Insert)w.Entity).Block!.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key,
                g => g.OrderBy(x => x.HandlePath, StringComparer.Ordinal).Select(x => (x.HandlePath, x.SheetId)).ToList(),
                StringComparer.Ordinal);
        static string Norm(string s) => new string(s.Where(c => !char.IsWhiteSpace(c)).ToArray());
        var gtTexts = new HashSet<string>(walked.Select(w => ArchText.TryGet(w.Entity))
            .Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => Norm(t!)), StringComparer.Ordinal);

        foreach (var c in candidates)
        {
            if (!claimsByBlock.TryGetValue(c.BlockName, out var claims) || claims.Count == 0)
            {
                amb.Add(new RelationAmbiguity("vision-rejected", c.Handle, c.SheetId, "无视觉 claims", ""));
                continue;
            }
            foreach (var cl in claims)
            {
                if (cl.Kind == "symbol-class")
                {
                    bool ok = AllowedClasses.Contains(cl.Text) && cl.Confidence >= MinConfidence && !string.IsNullOrWhiteSpace(cl.Region);
                    if (!ok)
                    {
                        amb.Add(new RelationAmbiguity("vision-rejected", c.Handle, c.SheetId,
                            $"symbol-class 不过信: {cl.Text}@{cl.Confidence}", cl.Region));
                        continue;
                    }
                    if (Enum.TryParse<SemanticClass>(cl.Text, true, out var cls) && Enum.IsDefined(typeof(SemanticClass), cls))
                    {
                        foreach (var (h, sheet) in handlesByBlock.GetValueOrDefault(c.BlockName) ?? new List<(string, string?)>())
                            extra.Add(new SemanticAnnotation(h, cls, Provenance.LlmInference, AcceptedConfidence,
                                $"视觉补盲: {cl.Text}", sheet));
                    }
                }
                else
                {
                    if (cl.Confidence >= MinConfidence && gtTexts.Contains(Norm(cl.Text)))
                        hints.Add(new RelationLabelHint(c.BlockName, cl.Text.Trim()));
                    else
                        amb.Add(new RelationAmbiguity("vision-rejected", c.Handle, c.SheetId,
                            $"label-attach 不过信(无 GT 命中或低置信): {cl.Text}", cl.Region));
                }
            }
        }
        return new VisionGateResult(extra, hints, amb);
    }

    /// <summary>解析 View `--vision-graphic` 的 stdout JSON：{"results":[{"block","claims":[…]}]}。</summary>
    public static Dictionary<string, IReadOnlyList<VisionGraphicClaim>> ParseGraphicResults(string json)
    {
        var dict = new Dictionary<string, IReadOnlyList<VisionGraphicClaim>>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out var arr) || arr.ValueKind != JsonValueKind.Array) return dict;
        foreach (var r in arr.EnumerateArray())
        {
            if (!r.TryGetProperty("block", out var b) || b.ValueKind != JsonValueKind.String) continue;
            var list = new List<VisionGraphicClaim>();
            if (r.TryGetProperty("claims", out var cs) && cs.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in cs.EnumerateArray())
                {
                    string? kind = c.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
                    string? text = c.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                    string? region = c.TryGetProperty("region", out var rg) && rg.ValueKind == JsonValueKind.String ? rg.GetString() : null;
                    if (kind is null || text is null || region is null) continue;
                    double conf = c.TryGetProperty("confidence", out var cf) && cf.ValueKind == JsonValueKind.Number && cf.TryGetDouble(out var dv) ? dv : 0;
                    list.Add(new VisionGraphicClaim(kind, text, region, conf));
                }
            }
            dict[b.GetString()!] = list;
        }
        return dict;
    }
}
```

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Data.Tests/CadAgent.Data.Tests.csproj --filter "FullyQualifiedName~RelationVisionTests"`
Expected: PASS（6/6）

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.Data/Vision/VisionReader.cs src/CadAgent.Data/Relations/RelationVisionGate.cs \
        tests/CadAgent.Data.Tests/Relations/RelationVisionTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(relate): VisionReader加性图形入口+RelationVisionGate过信闸（符号类别/标注归属）"
```

---

### Task 8: `relate extract --vision` 接线（View headless `--vision-graphic` + CLI relay）

**Files:**
- Create: `src/CadAgent.View/VisionGraphicMode.cs`
- Modify: `src/CadAgent.View/Program.cs`（`--vision-graphic` headless 分支，先于窗口分支）
- Modify: `src/CadAgent.Cli/CommandRouter.Relate.cs`（`--vision`/`--confirm-egress`/`--vision-max-blocks`、`VisionGraphicRunnerForTests` 测试缝、`RunVisionGraphic`；`RelateExtract` 末尾 extract 输入加 `ExtraAnnotations`/`LabelHints` 与 vision 歧义合并）
- Test: `tests/CadAgent.Cli.Tests/RelateVisionCliTests.cs`

**Interfaces:**
- Consumes: T7 `RelationVisionGate.FindCandidates/Gate/ParseGraphicResults`、`VisionReader.ReadGraphicTileAsync`；既有 `RenderSnapshotProvider(doc, RenderOptions)`/`RenderPng(sheetId, rect, w, h)`（View）、`BuildVisionScanArgs`（Cli）。
- Produces: View `--vision-graphic` headless 入口；CLI `--vision` 路径 + `CommandRouter.VisionGraphicRunnerForTests`（测试缝）。

- [ ] **Step 1: 写失败测试**

`tests/CadAgent.Cli.Tests/RelateVisionCliTests.cs`：
```csharp
using System.Text.Json;
using CadAgent.Cli;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli.Tests;

public class RelateVisionCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("relate-vision-").FullName;

    public void Dispose()
    {
        CommandRouter.VisionGraphicRunnerForTests = null;
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string MakeDxf(out string insertHandle)
    {
        var doc = new ACadSharp.CadDocument();
        var layer = new ACadSharp.Tables.Layer("0");
        doc.Layers.Add(layer);
        var blk = new ACadSharp.Tables.BlockRecord("BLK-X");
        doc.BlockRecords.Add(blk);
        var ins = new ACadSharp.Entities.Insert(blk) { InsertPoint = (CSMath.XYZ)new CSMath.XY(500, 500), Layer = layer };
        doc.Entities.Add(ins);
        doc.Entities.Add(new ACadSharp.Entities.TextEntity { InsertPoint = (CSMath.XYZ)new CSMath.XY(520, 500), Value = "PF-1", Height = 30, Layer = layer });
        var path = Path.Combine(_dir, "a.dxf");
        using var fs = File.Create(path);
        ACadSharp.IO.DxfWriter.Write(fs, doc);
        insertHandle = "?";
        return path;
    }

    private void SeedProject(string dxf)
    {
        var agent = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(agent);
        using var d = DrawingSession.Load(dxf);
        var walked = BlockWalker.Walk(d.Doc, d.Sheets).ToList();
        var ins = walked.First(w => w.Entity is ACadSharp.Entities.Insert);
        var overlay = new SemanticOverlay();
        overlay.RoomCandidates.Add(new RoomCandidate("R1", "变配电室", ins.SheetId,
            new double[] { 0, 0, 1000, 0, 1000, 1000, 0, 1000 }, null, 1.0, 0.9, Provenance.GeometryInference,
            Array.Empty<string>(), RoomCandidateFlags.None, "ph", true, null, null));
        overlay.Storeys.Add(new StoreyRecord(ins.SheetId!, "1F", new[] { 1 }, FloorKind.Upper, "图名", 0.95,
            Provenance.LayerInference, false, false, null, null));
        overlay.Save(Path.Combine(agent, "semantic.json"));
    }

    [Fact]
    public void Extract_Vision_OverTrust_AddsComponent()
    {
        string dxf = MakeDxf(out _);
        SeedProject(dxf);
        CommandRouter.VisionGraphicRunnerForTests = gargs =>
            (0, "{\"results\":[{\"block\":\"BLK-X\",\"claims\":[{\"kind\":\"symbol-class\",\"text\":\"Equipment\",\"region\":\"center\",\"confidence\":0.9}],\"parseError\":null}]}", "");
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "extract", dxf, "--vision", "--confirm-egress", "--project", _dir }, sw, ew);
        Assert.Equal(0, rc);
        using var jd = JsonDocument.Parse(sw.ToString());
        var comps = jd.RootElement.GetProperty("components");
        Assert.Equal(1, comps.GetArrayLength());
        Assert.Equal("Equipment", comps[0].GetProperty("class").GetString());
        Assert.Equal("LlmInference", comps[0].GetProperty("provenance").GetString());
    }

    [Fact]
    public void Extract_Vision_WithoutConfirmEgress_ExitsOne()
    {
        string dxf = MakeDxf(out _);
        SeedProject(dxf);
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "extract", dxf, "--vision", "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("--confirm-egress", ew.ToString());
    }
}
```

- [ ] **Step 2: 跑测试确认失败**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~RelateVisionCliTests"`
Expected: FAIL（`--vision` 未实现 / 无 `VisionGraphicRunnerForTests`）

- [ ] **Step 3: 写实现**

`src/CadAgent.View/VisionGraphicMode.cs`：
```csharp
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Core.Llm;
using CadAgent.Data;
using CadAgent.Data.Semantic;
using CadAgent.Data.Vision;
using CadAgent.Llm;
using CadAgent.View.Rendering;

namespace CadAgent.View;

/// <summary>relate --vision 的 headless 图形读图入口：blocks JSON → 逐块渲染瓦片 → VisionReader.ReadGraphicTileAsync → stdout JSON。</summary>
internal static class VisionGraphicMode
{
    private const int TileSize = 400;
    private const double HalfWorld = 500.0;
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed class BlockReq { public string? Block { get; set; } public string? Handle { get; set; } }

    public static int Run(string[] args, TextWriter stdout, TextWriter stderr,
        ILlmClient? clientOverride = null, ProviderProfile? profileOverride = null)
    {
        string? drawing = GetOption(args, "--drawing");
        string? blocksPath = GetOption(args, "--blocks");
        if (drawing is null || blocksPath is null || !File.Exists(blocksPath))
        {
            stderr.WriteLine("用法: CadAgent.View --vision-graphic --drawing <file> --project <dir> --blocks <json> [--confirm-egress] [--name <profile>]");
            return 1;
        }
        string project = GetOption(args, "--project") ?? Directory.GetCurrentDirectory();
        string agentDir = Path.Combine(project, ".cadagent");
        bool confirmEgress = args.Contains("--confirm-egress");

        ProviderProfile? profile = profileOverride;
        if (profile is null)
        {
            var store = LlmConfigStore.Load(Path.Combine(agentDir, "llm-profiles.json"));
            string? name = GetOption(args, "--name") ?? store.ActiveProfileName;
            if (name is null) { stderr.WriteLine("无活动 profile，请先 llm use 或 --name 指定"); return 1; }
            profile = store.Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (profile is null) { stderr.WriteLine($"profile 不存在: {name}"); return 1; }
        }
        string? key = null;
        if (clientOverride is null)
        {
            var protector = new DpapiKeyProtector(Path.Combine(agentDir, "keys"));
            key = DpapiKeyProtector.ResolveKey(protector, profile.Name);
            if (string.IsNullOrEmpty(key)) { stderr.WriteLine("无可用密钥（llm add --key 或 CADAGENT_LLM_API_KEY）"); return 1; }
        }
        var egress = new EgressPolicy(agentDir);
        var decision = egress.Evaluate(profile, drawingData: true);
        if (decision == EgressDecision.BlockedLocalOnly) { stderr.WriteLine("数据出境被本地约束阻止（local-only）"); return 1; }
        if (decision == EgressDecision.NeedsFirstCloudConsent)
        {
            if (!confirmEgress) { stderr.WriteLine($"首次云端出境需 --confirm-egress 明确确认（图纸数据将发送至 {profile.Endpoint}）"); return 1; }
            egress.ConfirmCloudConsent();
        }

        var doc = DrawingSession.Load(drawing);
        var walked = BlockWalker.Walk(doc.Doc, doc.Sheets).ToList();
        var byHandle = walked.GroupBy(w => w.HandlePath).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var reqs = JsonSerializer.Deserialize<List<BlockReq>>(File.ReadAllText(blocksPath)) ?? new();
        var provider = new RenderSnapshotProvider(doc, RenderOptions.Default);
        ILlmClient client = clientOverride ?? new OpenAiClient(profile!, key!);
        var reader = new VisionReader(client);

        var rendered = new List<(string Block, byte[] Png)>();
        foreach (var r in reqs)
        {
            if (r.Block is null || r.Handle is null) continue;
            if (!byHandle.TryGetValue(r.Handle, out var w) || w.SheetId is null) continue;
            var rect = (w.WorldX - HalfWorld, w.WorldY - HalfWorld, w.WorldX + HalfWorld, w.WorldY + HalfWorld);
            rendered.Add((r.Block, provider.RenderPng(w.SheetId, rect, TileSize, TileSize)));
        }
        var results = new List<object>();
        foreach (var (block, png) in rendered)
        {
            var read = reader.ReadGraphicTileAsync(png).GetAwaiter().GetResult();
            results.Add(new { block, claims = read.Claims, parseError = read.ParseError });
        }
        stdout.WriteLine(JsonSerializer.Serialize(new { results }, JsonOpts));
        return 0;
    }

    private static string? GetOption(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
```

`src/CadAgent.View/Program.cs` 修改（`--vision-scan` 分支之后加）：
```csharp
        if (args.Contains("--vision-graphic"))
        {
            Console.OutputEncoding = System.Text.Encoding.UTF8;
            return VisionGraphicMode.Run(args, Console.Out, Console.Error);
        }
```

`src/CadAgent.Cli/CommandRouter.Relate.cs` 修改：
1. 加测试缝与运行器（放在 `RelateSha256` 上方）：
```csharp
    /// <summary>测试缝：--vision 图形读图 relay（生产 null → 拉起 View dll 进程）。</summary>
    internal static Func<string[], (int Code, string Stdout, string Stderr)>? VisionGraphicRunnerForTests;

    private static (int Code, string Stdout, string Stderr) RunVisionGraphic(string[] gargs)
    {
        if (VisionGraphicRunnerForTests is { } fake) return fake(gargs);
        string viewDll = Path.Combine(AppContext.BaseDirectory, "CadAgent.View.dll");
        if (!File.Exists(viewDll)) return (1, "", "未找到视图程序集");
        var psi = new System.Diagnostics.ProcessStartInfo("dotnet", BuildVisionScanArgs(viewDll, gargs))
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        using var proc = System.Diagnostics.Process.Start(psi)!;
        var o = proc.StandardOutput.ReadToEndAsync();
        var e = proc.StandardError.ReadToEndAsync();
        proc.WaitForExit();
        return (proc.ExitCode, o.GetAwaiter().GetResult(), e.GetAwaiter().GetResult());
    }
```
2. `RelateExtract` 中，`var facts = RelationExtractor.Extract(new RelationInput(...));` 那段替换为：
```csharp
        IReadOnlyList<SemanticAnnotation>? extraAnn = null;
        IReadOnlyList<RelationLabelHint>? labelHints = null;
        List<RelationAmbiguity>? visionAmb = null;
        if (args.Contains("--vision"))
        {
            if (!args.Contains("--confirm-egress"))
            {
                stderr.WriteLine("--vision 需 --confirm-egress 明确确认首次云端出境");
                return 1;
            }
            int maxBlocks = 20;
            if (GetOption(args, "--vision-max-blocks") is { Length: > 0 } mb && (!int.TryParse(mb, out maxBlocks) || maxBlocks <= 0))
            { stderr.WriteLine($"--vision-max-blocks 须为正整数: {mb}"); return 1; }
            var candidates = RelationVisionGate.FindCandidates(overlay, walked, maxBlocks);
            if (candidates.Count == 0) warnings.Add("--vision：无认不出块（候选 0），跳过视觉补盲");
            else
            {
                string blocksPath = Path.Combine(dir, "vision-blocks.json");
                File.WriteAllText(blocksPath, JsonSerializer.Serialize(candidates.Select(c => new { block = c.BlockName, handle = c.Handle })));
                var gargs = new List<string> { "--vision-graphic", "--drawing", workCopy,
                    "--project", Path.GetDirectoryName(Path.GetFullPath(agentDir))!, "--blocks", blocksPath, "--confirm-egress" };
                if (GetOption(args, "--profile") is { Length: > 0 } vp) { gargs.Add("--name"); gargs.Add(vp); }
                var (vrc, vout, verr) = RunVisionGraphic(gargs.ToArray());
                if (vrc != 0) { stderr.WriteLine($"视觉补盲读图失败（exit {vrc}）: {verr.Trim()}"); return 1; }
                var gated = RelationVisionGate.Gate(candidates, RelationVisionGate.ParseGraphicResults(vout), walked);
                extraAnn = gated.ExtraAnnotations;
                labelHints = gated.LabelHints;
                visionAmb = gated.Ambiguities.ToList();
            }
        }
        var facts = RelationExtractor.Extract(new RelationInput(overlay, walked, archInfo, rules,
            Path.GetFileName(source), hashes, ExtraAnnotations: extraAnn, LabelHints: labelHints));
        if (visionAmb is { Count: > 0 }) facts = facts with { Ambiguities = facts.Ambiguities.Concat(visionAmb).ToList() };
        facts = facts with { Warnings = warnings.Concat(facts.Warnings).ToList() };
```
（把原来的 `var facts = RelationExtractor.Extract(...); facts = facts with { Warnings = ... };` 两行替换掉。）

- [ ] **Step 4: 跑测试确认通过**

Run: `dotnet test tests/CadAgent.Cli.Tests/CadAgent.Cli.Tests.csproj --filter "FullyQualifiedName~RelateVisionCliTests"`
Expected: PASS（2/2）；并复跑 `RelateExtractCliTests`/`RelateQueryCliTests`/`RelateAskCliTests` 不回归。

- [ ] **Step 5: 提交**

```bash
git add src/CadAgent.View/VisionGraphicMode.cs src/CadAgent.View/Program.cs src/CadAgent.Cli/CommandRouter.Relate.cs \
        tests/CadAgent.Cli.Tests/RelateVisionCliTests.cs
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "feat(relate): relate extract --vision接线（View --vision-graphic headless + CLI relay + 过信入边）"
```

---

### Task 9: 验收协议 `relations-protocol.md` + 三张电气平面图真数据跑批

**Files:**
- Create: `docs/verification/relations-protocol.md`
- Throwaway（不入 git，gitignored）：`outputs/relations-acceptance/`

**Interfaces:**
- Consumes: T4–T8 全部 CLI（`relate extract/list/room/system/show/ask`）、既有 `semantic scan/rooms/storeys`、`archinfo extract`、`clause`。
- Produces: 验收协议（实测计数/抽样人工核定/ask 抽检/成本/门禁回填）。

- [ ] **Step 1: 写验收协议骨架**

`docs/verification/relations-protocol.md`（数据列跑批后回填；未执行写「未执行：<原因>」；脱敏无绝对路径/机名/用户名）：

```markdown
# 构件关系面验收协议

> 状态：待回填。样本：三张电气平面图（低碳中心 / 公交停车楼 / 电气总平面，只读，不入 git）；产物目录 gitignored：outputs/relations-acceptance/。
> 实测日期：<回填>。分支：<回填>。

## 1. 前置与全量提取计数（relate extract）

前置命令（每张图）：`semantic scan --drawing <图> --skill examples/skills/electrical --project <proj>` → `semantic rooms` / `semantic storeys`（按既有 CLI）→ `archinfo extract <图> --project <proj> --no-explode` → `relate extract <图> --project <proj>`。

| 图 | components | systemEdges | roomEdges | floorEdges | ambiguities(system-ambiguous/room-overlap) | residuals(NoSystem/NoRoom/NoFloor) | warnings |
|---|---|---|---|---|---|---|---|
| 低碳中心 | <回填> | <回填> | <回填> | <回填> | <回填> | <回填> | <回填> |
| 公交停车楼 | <回填> | <回填> | <回填> | <回填> | <回填> | <回填> | <回填> |
| 电气总平面 | <回填> | <回填> | <回填> | <回填> | <回填> | <回填> | <回填> |

系统词表命中分布（三图合并）：<回填：每系统命中数，空系统如实列 0>。

## 2. 人工抽样核对（每图 N 条边，待用户填）

抽样口径：每图随机抽 5 条（构件→系统/房间/楼层）对照图面人工核定；机器输出列可由 `relate show <factId>` 取。

| 图 | FactId | 关系 | 机器结论 | 图面实况（人工） | 一致？ |
|---|---|---|---|---|---|
| <回填 15 行> | | | | | |

## 3. relate ask 抽检（5~10 问，带引率）

问题集（示例）：1 照明系统有哪些设备？2 配电箱在哪些房间？3 变配电室有哪些构件？4 本层照明构件有哪些？5 消防系统有哪些构件？

| # | 问题 | 是否带引 | 引用 ID | 引用是否对题 | 是否支撑答案 |
|---|---|---|---|---|---|
| <回填> | | | | 待用户填 | 待用户填 |

带引率：<回填>/N。

## 4. --vision 视觉补盲真机（可选）

命令：`relate extract <图> --vision --confirm-egress --vision-max-blocks 20 --project <proj>`；记瓦片数/过信数/歧义数/成本；不可用则写「未执行：<原因>」。

| 图 | 候选块数 | 读图瓦片 | 过信注解 | vision-rejected | 备注 |
|---|---|---|---|---|---|
| <回填> | | | | | |

## 5. 门禁数字

回填（`dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad"`，退出码取真值不接管道）：

```
DOTNET-TEST-RC=<回填>
<回填> 通过 / <回填> 失败 / <回填> 跳过
```

不劣化判定＝0 失败 + 通过数不降 → <回填 通过/不通过>。

## 6. 已知边界与披露（如实，不调和）

- 关系证据来源＝文字/符号规则优先；系统图/回路拓扑未读（spec §1 不做）。
- 系统词表默认是 project-local 种子（非规范条文），命中率取决于编号/名称与词表是否对得上——空系统如实列为 0，不造数。
- <其余跑批发现如实回填；无则写「无」>。

## 7. 脱敏两查（提交前执行）

```
grep -rlE '[A-Za-z]:[\\/]' docs/verification/relations-protocol.md   # 预期无命中（产品固定常量除外，需要时如实注记）
grep -rl "$(hostname)" docs/verification/relations-protocol.md       # 无命中
```
结果：<回填>。
```

- [ ] **Step 2: 真跑批并回填（控制器/执行者持样本执行）**

对三张电气平面图按 §1 前置命令顺序跑，产物落 `outputs/relations-acceptance/<图>/`（`--project` 指向 `<该目录>/proj`；样本只读、不入 git）；把 `relate extract` stdout JSON 的计数逐项回填 §1；`relate list --json` 抽样回填 §2 的机器列；`relate ask` 5 问回填 §3（两列人工核定留「待用户填」）；可用 `--vision` 时按 §4 回填，不可用写未执行+原因；缺样本/环境时同样如实写「未执行：<原因>」不造数。

- [ ] **Step 3: 门禁 + 脱敏两查 + 提交**

```bash
dotnet test CadAgent.sln --filter "FullyQualifiedName!~Zwcad" > outputs/relations-acceptance/gate.log 2>&1; echo DOTNET-TEST-RC=$?
```
回填 §5；执行 §7 两查；提交（仅协议文档）：
```bash
git add docs/verification/relations-protocol.md
GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com \
GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com \
git commit -m "docs(verification): 构件关系面验收协议与三张电气平面图跑批回填"
```

---

## Self-Review 记录

- **Spec 覆盖**：§3 架构/CLI→T4/T5/T6/T8；§4 数据模型/存储/stale/YAML 词表→T1/T3；§5 提取规则（构件种子/系统/房间/楼层/视觉补盲/缺数据指引）→T2/T4/T7/T8；§6 查询与带引问答→T5/T6；§7 错误处理/审计→T4/T5/T6（缺 semantic/Room/Storey exit1；stale exit1；无命中 exit2；ask 0/3/1）；§8 测试与验收→各任务测试+T9。不变量 1–9 逐条落 T2（不猜不吞/回指）/T3（stale）/T4（原件只读+脱敏+审计）/T6（派生层不写回）/T7/T8（视觉过信+出境闸）/T1（词表诚实署名）。
- **占位符扫描**：T1–T8 均为完整代码与测试；T9 的 `<回填>` 仅存在于验收协议文档的实测数据格子（执行时由真跑填写，未执行写「未执行：原因」，禁止编造）。
- **类型一致性**：`RelationInput` 的 `ExtraAnnotations`/`LabelHints` 在 T2 定义、T8 传参一致；`RelationLabelHint` 由 T2 定义、T7 产出、T8 传入；`RelationVisionGate.*` T7 定义、T8 消费；`RelationStore.ComputeSourceHashes/CheckStale/PathFor/ReportPathFor/Save` T3 定义、T4/T5 消费；`RelationSystemMatcher.Match` T1 定义、T2 消费；`SemanticJsonOpts`/`BuildVisionScanArgs`/`DeleteStaleWorkingSidecar` 沿用既有 internal/private 助手（同一 partial 类）。

