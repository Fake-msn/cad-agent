# 底图化（面向其它专业清理 + 灰显）实施计划

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** 一步把建筑图变成底图：宿主 DWG + 未解析 XREF + 按规则预建灰/冻结/关/不打印的参照图层覆盖（引用式），并可用 `--bind` 走 AutoCAD 真机另存自包含底图；规则由样本反推并可配置；产物可机器对拍、差异如实报告。

**Architecture:** 规则（`CadAgent.Core/Base`：YAML 加载 + 精确/glob 匹配 + 三层合并）→ 反推工具与引用式引擎（`CadAgent.Data/Base`：ACadSharp 读建筑图 LAYER 表、建宿主 `CadDocument`、AC1027+DwgWriter 落盘、回读校验）→ 真机绑定（`CadAgent.Adapters.Acad` + `ICadRuntime` 默认实现扩展：Open→改层→SaveAs→Close(false)，失败降级引用式）→ CLI `base prepare/derive-rules/verify`。

**Tech Stack:** C# / .NET 8、ACadSharp 3.8.35、YamlDotNet 16.2.1（Core 既有）、xunit 2.5.3（Xunit.SkippableFact）、AutoCAD 2014 COM（既有 `CadAgent.Adapters.Acad`）。

**Spec:** `docs/superpowers/specs/2026-12-16-base-drawing-design.md`（权威；§0.2 内联了侦察与真机验证事实）。

## Global Constraints

- **宿主必须 AC1024/AC1027（本计划统一 `ACadVersion.AC1027`）**；**禁止 DXF 输出**（丢 `|` 命名图层）；写出后回读校验 XREF 路径**逐字相等**（含中文路径）。先例见 `CommandRouter.Export.cs:82-94`（AC1015/AC1018 写中文有损，AC1027 保真、2014 可读）。
- **引用式不绑定**：天正对象留在建筑原图；只写 LAYER 表与 XREF 块记录（`new BlockRecord(name, xrefFile, isOverlay: false)`）。
- 动作语义：`gray`（覆盖层 color=8）/ `hide`（color=8 + `IsOn=false` + `Flags|=Frozen` + `PlotFlag=false`）/ `drop`——**引用式下降级为 `hide`** 并在报告逐层标注，仅 `--bind` 真删。
- 匹配：**精确 > glob；同级按规则表顺序取首条；未列出默认 `gray`**；坏规则 fail-safe 到「全灰保留」+ 逐条报警（含行号），绝不静默按错规则删层。
- **不写回建筑原图**（真机：Open→改层→SaveAs 产物→Close(false)）；验收核原图 SHA-256 前后一致。
- **真机纪律**：只操作本次打开的文档；不 quit 不 kill 他方会话；看门狗 + 授权门禁；失败降级引用式并如实记录。
- 对拍**不设硬门禁、不改产物迁就样本**；样本 `$0$` 绑定前缀剥离后比对；未验项标「未验证」。
- 报告脱敏：不含绝对路径/机名/用户名（XREF 绝对路径只在产物文件内）。
- 测试不依赖 `D:\...` 样本（用合成夹具）；真实样本走 `SkippableFact` + 环境变量 `CADAGENT_BASE_SAMPLES` 门控（缺样本如实 Skip）。
- 提交署名用环境变量（`GIT_AUTHOR_NAME=Fake-msn GIT_AUTHOR_EMAIL=Fake-msn@users.noreply.github.com GIT_COMMITTER_NAME=Fake-msn GIT_COMMITTER_EMAIL=Fake-msn@users.noreply.github.com`），不改 git config。
- worktree 跑全量门禁前先从主检出复制 `standards-src/` 与 `outputs/perf-baseline/corpus/`；门禁基线 **3451 通过 / 0 失败 / 17 跳过**（`--filter "FullyQualifiedName!~Zwcad"`，主检出）。
- 语料/图纸/报告不入 git、不上传。

---

### Task 1: 规则模型 + YAML 加载 + 匹配（CadAgent.Core/Base）

**Files:**
- Create: `src/CadAgent.Core/Base/BaseRules.cs`（模型 + 加载 + 合并 + 匹配，单文件）
- Test: `tests/CadAgent.Core.Tests/BaseRulesTests.cs`（新建）

**Interfaces:**
- Consumes: YamlDotNet 16.2.1（Core 已引用；用法仿 `src/CadAgent.Core/Rules/RuleLoader.cs:15-38`）、`InvalidRuleException`（Core 既有）
- Produces: `enum BaseAction { Gray, Hide, Drop }`；`record BaseLayerRule(string Pattern, BaseAction Action, bool IsGlob)`；`record BaseRuleSet(IReadOnlyList<BaseLayerRule> Rules)`；`record BaseActionDecision(BaseAction Action, string? RulePattern, bool Exact)`；`BaseRuleLoader.LoadYaml/LoadFile/LoadDefault`；`BaseRuleLoader.TryLoadOrFallback(paths, out BaseRuleSet, out warnings)`；`BaseRuleMatcher.Decide(BaseRuleSet, string layerName)` / `Matches(...)`；`BaseRuleSources.Load(agentDir, rulesPath)`（三层合并）

- [ ] **Step 1: 写失败测试**

```csharp
using CadAgent.Core;
using Xunit;

namespace CadAgent.Core.Tests;

/// <summary>底图化规则：精确>glob、同级顺序、未列出默认 gray、坏规则 fail-safe、三层优先级。</summary>
public class BaseRulesTests
{
    private static BaseRuleSet Set(params (string Pattern, string Action)[] rules) =>
        BaseRuleLoader.LoadYaml("version: 1\ndefaultAction: gray\nrules:\n" + string.Concat(rules.Select(r =>
            $"  - pattern: \"{r.Pattern}\"\n    action: {r.Action}\n")));

    [Fact]
    public void Decide_ExactBeatsGlob_AndFirstSameLevelWins()
    {
        var set = Set(("A-*", "hide"), ("A-WALL", "gray"), ("A-*", "drop"), ("A-ANNO-*", "drop"));
        Assert.Equal("A-WALL", BaseRuleMatcher.Decide(set, "A-WALL").RulePattern);      // 精确胜 glob
        Assert.Equal(BaseAction.Gray, BaseRuleMatcher.Decide(set, "A-WALL").Action);
        Assert.Equal(BaseAction.Hide, BaseRuleMatcher.Decide(set, "A-CURTWALL").Action); // glob 同级首条
        Assert.Equal(BaseAction.Drop, BaseRuleMatcher.Decide(set, "A-ANNO-TEXT").Action); // 精确 A-ANNO-* 不进精确层→glob 顺序首条 A-* 应命中！
    }
}
```

> 最后一行按口径应为 `BaseAction.Hide`（glob 同级首条是 `A-*`）——测试先按正确口径写死：`Assert.Equal(BaseAction.Hide, BaseRuleMatcher.Decide(set, "A-ANNO-TEXT").Action);`（实现若给出 Drop 即失败）。完整用例列表：

```csharp
    [Fact]
    public void Decide_UnlistedLayer_DefaultsToGray_WithNoPattern()
    {
        var d = BaseRuleMatcher.Decide(Set(("A-WALL", "hide")), "Z-UNKNOWN");
        Assert.Equal(BaseAction.Gray, d.Action);
        Assert.Null(d.RulePattern);
        Assert.False(d.Exact);
    }

    [Fact]
    public void Decide_GlobStarAndQuestion_CaseInsensitive()
    {
        var set = Set(("a-w*", "drop"), ("?t-*", "hide"));
        Assert.Equal(BaseAction.Drop, BaseRuleMatcher.Decide(set, "A-WALL").Action);
        Assert.Equal(BaseAction.Hide, BaseRuleMatcher.Decide(set, "ST-FOO").Action);
    }

    [Theory]
    [InlineData("bad yaml: [unclosed")]
    [InlineData("version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"\"\n    action: gray\n")]
    [InlineData("version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-*\"\n    action: vanish\n")]
    public void LoadYaml_Invalid_ThrowsInvalidRuleException_WithLineWhenAvailable(string yaml)
    {
        Assert.Throws<InvalidRuleException>(() => BaseRuleLoader.LoadYaml(yaml));
    }

    [Fact]
    public void Matches_ReportsAllHitsInOrder_ForConflictReport()
    {
        var set = Set(("A-*", "hide"), ("A-WALL", "gray"));
        var hits = BaseRuleMatcher.Matches(set, "A-WALL");
        Assert.Equal(new[] { "A-WALL", "A-*" }, hits.Select(h => h.Pattern).ToArray()); // 精确在前，但 Decide 只看首条
    }

    [Fact]
    public void TryLoadOrFallback_BadYaml_YieldsAllGrayWithWarningContainingLine()
    {
        string bad = "version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"\"\n    action: gray\n";
        bool ok = BaseRuleLoader.TryLoadYamlOrFallback(bad, out var set, out var warnings);
        Assert.False(ok);
        Assert.Empty(set.Rules);
        Assert.NotEmpty(warnings);
    }

    [Fact]
    public void ThreeLayerPriority_ExplicitOverProjectOverBuiltin()
    {
        // 高优先级集合在前；Decide 取首个命中
        var builtin = Set(("A-*", "hide"));
        var project = Set(("A-*", "gray"));
        var explicitRules = Set(("A-*", "drop"));
        var merged = BaseRuleSet.Merge(new[] { explicitRules, project, builtin });
        Assert.Equal(BaseAction.Drop, BaseRuleMatcher.Decide(merged, "A-WALL").Action);
        var noExplicit = BaseRuleSet.Merge(new[] { project, builtin });
        Assert.Equal(BaseAction.Gray, BaseRuleMatcher.Decide(noExplicit, "A-WALL").Action);
    }
```

- [ ] **Step 2: 运行确认红**

Run: `dotnet test tests/CadAgent.Core.Tests --filter "FullyQualifiedName~BaseRulesTests" -v q`
Expected: 编译失败（`BaseRuleLoader`/`BaseRuleMatcher` 不存在）。

- [ ] **Step 3: 实现 `src/CadAgent.Core/Base/BaseRules.cs`**

```csharp
using System.Text.RegularExpressions;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace CadAgent.Core;

/// <summary>底图化图层动作（切片：底图化 spec D5-3）。</summary>
public enum BaseAction { Gray, Hide, Drop }

/// <summary>单条规则：Pattern 为层名（精确）或 glob（含 * / ?）；IsGlob 在加载期按是否含通配符判定。</summary>
public sealed record BaseLayerRule(string Pattern, BaseAction Action, bool IsGlob);

/// <summary>规则集（有序：高优先级在前；Decide 取首个命中，精确层先于 glob 层）。</summary>
public sealed record BaseRuleSet(IReadOnlyList<BaseLayerRule> Rules)
{
    public static BaseRuleSet Empty { get; } = new(Array.Empty<BaseLayerRule>());

    /// <summary>按优先级合并（前=高）：精确与 glob 各保持原有相对顺序（Decide 分两趟筛）。</summary>
    public static BaseRuleSet Merge(IEnumerable<BaseRuleSet> sets) =>
        new(sets.SelectMany(s => s.Rules).ToList());
}

public sealed record BaseActionDecision(BaseAction Action, string? RulePattern, bool Exact);

public static class BaseRuleLoader
{
    private static readonly IDeserializer Deserializer = new DeserializerBuilder()
        .WithNamingConvention(CamelCaseNamingConvention.Instance).Build();

    private sealed class RuleSetDto
    {
        public int Version { get; set; }
        public string? DefaultAction { get; set; }
        public List<RuleDto>? Rules { get; set; }
    }

    private sealed class RuleDto
    {
        public string? Pattern { get; set; }
        public string? Action { get; set; }
    }

    public static BaseRuleSet LoadYaml(string yaml)
    {
        RuleSetDto? dto;
        try { dto = Deserializer.Deserialize<RuleSetDto>(yaml); }
        catch (YamlException ex) { throw new InvalidRuleException($"invalid base-rules YAML (line {ex.Start.Line}): {ex.Message}", ex); }
        if (dto is null) throw new InvalidRuleException("invalid base-rules YAML: empty document");
        if (dto.DefaultAction is not null && !string.Equals(dto.DefaultAction, "gray", StringComparison.OrdinalIgnoreCase))
            throw new InvalidRuleException($"defaultAction 只支持 gray（实际 '{dto.DefaultAction}'）");
        var rules = new List<BaseLayerRule>();
        foreach (var r in dto.Rules ?? new List<RuleDto>())
        {
            if (string.IsNullOrWhiteSpace(r.Pattern))
                throw new InvalidRuleException("rules[].pattern 不能为空");
            if (!Enum.TryParse<BaseAction>(r.Action, ignoreCase: true, out var act))
                throw new InvalidRuleException($"rules[].action 非法 '{r.Action}'（只支持 gray/hide/drop）");
            bool isGlob = r.Pattern.Contains('*') || r.Pattern.Contains('?');
            rules.Add(new BaseLayerRule(r.Pattern!, act, isGlob));
        }
        return new BaseRuleSet(rules);
    }

    public static BaseRuleSet LoadFile(string path) => LoadYaml(File.ReadAllText(path));

    /// <summary>内置默认：嵌入资源 cadagent.base.default.yaml（缺失即 InvalidRuleException，不静默空）。</summary>
    public static BaseRuleSet LoadDefault()
    {
        var asm = typeof(BaseRuleLoader).Assembly;
        const string name = "cadagent.base.default.yaml";
        using var s = asm.GetManifestResourceStream(name)
            ?? throw new InvalidRuleException($"内置底图规则缺失（未嵌入 {name}）");
        using var reader = new StreamReader(s);
        return LoadYaml(reader.ReadToEnd());
    }

    /// <summary>fail-safe：坏规则 → 空规则集（=全灰保留）+ 警告；不抛。</summary>
    public static bool TryLoadYamlOrFallback(string yaml, out BaseRuleSet set, out IReadOnlyList<string> warnings)
    {
        try { set = LoadYaml(yaml); warnings = Array.Empty<string>(); return true; }
        catch (InvalidRuleException ex) { set = BaseRuleSet.Empty; warnings = new[] { ex.Message }; return false; }
    }
}

public static class BaseRuleSources
{
    /// <summary>三层合并（高→低）：--rules 文件 → 项目 .cadagent/base-rules.yaml → 内置默认。
    /// 显式 --rules 缺失/坏 → InvalidRuleException；项目覆盖缺失跳过、坏 → 警告 + 跳过（不波及内置）；
    /// 内置坏 → 警告 + 空集（全灰）——逐条 warning 由调用方打印。</summary>
    public static BaseRuleSet Load(string agentDir, string? rulesPath, List<string> warnings)
    {
        var layers = new List<BaseRuleSet>();
        if (!string.IsNullOrWhiteSpace(rulesPath))
        {
            if (!File.Exists(rulesPath)) throw new InvalidRuleException($"--rules 文件不存在: {rulesPath}");
            layers.Add(BaseRuleLoader.LoadFile(rulesPath));
        }
        string projectPath = Path.Combine(agentDir, "base-rules.yaml");
        if (File.Exists(projectPath))
        {
            try { layers.Add(BaseRuleLoader.LoadFile(projectPath)); }
            catch (InvalidRuleException ex) { warnings.Add($"project base-rules ignored: {ex.Message}"); }
        }
        try { layers.Add(BaseRuleLoader.LoadDefault()); }
        catch (InvalidRuleException ex) { warnings.Add($"builtin base-rules ignored (all-gray fallback): {ex.Message}"); }
        return BaseRuleSet.Merge(layers);
    }
}

public static class BaseRuleMatcher
{
    /// <summary>精确 > glob；同级按 Rules 顺序取首条；未列出默认 gray（RulePattern=null）。</summary>
    public static BaseActionDecision Decide(BaseRuleSet set, string layerName)
    {
        foreach (var r in set.Rules)
            if (!r.IsGlob && string.Equals(r.Pattern, layerName, StringComparison.OrdinalIgnoreCase))
                return new BaseActionDecision(r.Action, r.Pattern, true);
        foreach (var r in set.Rules)
            if (r.IsGlob && GlobMatch(r.Pattern, layerName))
                return new BaseActionDecision(r.Action, r.Pattern, false);
        return new BaseActionDecision(BaseAction.Gray, null, false);
    }

    /// <summary>全部命中（精确在前 + glob 按序）——供冲突报告；Decide 等价于取首条。</summary>
    public static IReadOnlyList<BaseLayerRule> Matches(BaseRuleSet set, string layerName)
    {
        var hits = new List<BaseLayerRule>();
        foreach (var r in set.Rules)
            if (!r.IsGlob && string.Equals(r.Pattern, layerName, StringComparison.OrdinalIgnoreCase)) hits.Add(r);
        foreach (var r in set.Rules)
            if (r.IsGlob && GlobMatch(r.Pattern, layerName)) hits.Add(r);
        return hits;
    }

    private static bool GlobMatch(string glob, string name) =>
        Regex.IsMatch(name, "^" + Regex.Escape(glob).Replace("\\*", ".*").Replace("\\?", ".") + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
}
```

注：`InvalidRuleException` 在 `CadAgent.Core` 命名空间（`src/CadAgent.Core/Rules/RuleLoader.cs` 同命名空间直接使用）。修正测试第一段为显式断言（`A-ANNO-TEXT` → `Hide`，因 glob 同级首条是 `A-*`）。

- [ ] **Step 4: 运行确认绿**

Run: `dotnet test tests/CadAgent.Core.Tests --filter "FullyQualifiedName~BaseRulesTests" -v q`
Expected: 全绿。

- [ ] **Step 5: Commit**

```bash
git add src/CadAgent.Core/Base/BaseRules.cs tests/CadAgent.Core.Tests/BaseRulesTests.cs
git commit -m "feat(core): 底图化规则模型（YAML 加载/精确+glob 匹配/三层合并/fail-safe）"
```

---

### Task 2: 样本反推工具 + 内置默认规则表 + `base derive-rules` CLI

**Files:**
- Create: `src/CadAgent.Data/Base/BaseRulesDeriver.cs`（反推 + YAML 写出 + 样本层分类助手）
- Create: `rules/base-default.yaml`（由 Step 3 在真实样本上跑出并提交）
- Modify: `src/CadAgent.Core/CadAgent.Core.csproj`（加 `<EmbeddedResource Include="..\..\rules\base-default.yaml" LogicalName="cadagent.base.default.yaml" />`，仿 :26-28）
- Modify: `src/CadAgent.Cli/CommandRouter.cs`（Usage 加 `base`；`case "base": return Base(args, positional, agentDir, session, stdout, stderr);`）
- Create: `src/CadAgent.Cli/CommandRouter.Base.cs`（`Base` 分发 + `BaseDeriveRules`）
- Test: `tests/CadAgent.Data.Tests/BaseRulesDeriverTests.cs`（合成夹具；真实样本用例见 Step 4 门控）

**Interfaces:**
- Consumes: `BaseRuleLoader`/`BaseRuleSet`/`BaseRuleMatcher`/`BaseAction`（Task 1）；ACadSharp `DwgReader`、`Layer.Color.Index`/`IsOn`/`Flags`（`LayerFlags.Frozen`）/`PlotFlag`；CLI 既有 `GetOption`/`RequireOption`/`StripOptionValues`/`SemanticJsonOpts`（`CommandRouter.cs:30-160`）
- Produces: `BaseRulesDeriver.Derive(archPath, elecPath) → (BaseRuleSet Rules, BaseDeriveReport Report)`；`BaseRulesDeriver.ClassifySampleLayers(IReadOnlyList<SampleLayer> elecLayers, string archLayer) → BaseAction?`（Task 4 verify 复用）；`BaseRuleYamlWriter.Write(set, header)`；CLI `cadagent base derive-rules <arch.dwg> <elec.dwg> --out <yaml> [--report <json>]`

- [ ] **Step 1: 写失败测试**

```csharp
using ACadSharp;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data.Base;
using Xunit;

namespace CadAgent.Data.Tests;

/// <summary>底图化规则反推（合成夹具）：匹配前缀、drop/hide/gray 判定、YAML 往返。</summary>
public class BaseRulesDeriverTests
{
    private static string WriteDwg(Action<CadDocument> populate)
    {
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        populate(doc);
        string path = Path.Combine(Path.GetTempPath(), $"base-derive-{Guid.NewGuid():N}.dwg");
        using (var fs = File.Create(path)) new DwgWriter(fs, doc).Write();
        return path;
    }

    [Fact]
    public void Derive_ClassifiesGrayHiddenDropped_WithBindPrefix()
    {
        string arch = WriteDwg(d =>
        {
            d.Layers.Add(new Layer("A-WALL") { Color = new Color(2) });
            d.Layers.Add(new Layer("A-ANNO-TEXT") { Color = new Color(3) });
            d.Layers.Add(new Layer("A-FURN") { Color = new Color(4) });
            d.Layers.Add(new Layer("A-DETAIL") { Color = new Color(5) });
        });
        string elec = WriteDwg(d =>
        {
            d.Layers.Add(new Layer("BASE$0$A-WALL") { Color = new Color(8) });
            var off = new Layer("BASE$0$A-ANNO-TEXT") { Color = new Color(8) };
            off.IsOn = false;
            d.Layers.Add(off);
            var frozen = new Layer("BASE$0$A-FURN") { Color = new Color(8) };
            frozen.Flags = LayerFlags.Frozen;
            d.Layers.Add(frozen);
        });
        try
        {
            var (rules, report) = BaseRulesDeriver.Derive(arch, elec);
            Assert.Equal(BaseAction.Gray, BaseRuleMatcher.Decide(rules, "A-WALL").Action);
            Assert.Equal(BaseAction.Hide, BaseRuleMatcher.Decide(rules, "A-ANNO-TEXT").Action);
            Assert.Equal(BaseAction.Hide, BaseRuleMatcher.Decide(rules, "A-FURN").Action);
            Assert.Equal(BaseAction.Drop, BaseRuleMatcher.Decide(rules, "A-DETAIL").Action);
            Assert.True(report.Matched >= 3);
            Assert.True(report.Dropped >= 1);
        }
        finally { File.Delete(arch); File.Delete(elec); }
    }

    [Fact]
    public void YamlWriter_RoundTripsThroughLoader()
    {
        var set = new BaseRuleSet(new[]
        {
            new BaseLayerRule("A-ANNO-*", BaseAction.Drop, true),
            new BaseLayerRule("A-WALL", BaseAction.Gray, false),
            new BaseLayerRule("含\"引号\\层", BaseAction.Hide, false),
        });
        string yaml = BaseRuleYamlWriter.Write(set, "generated");
        var back = BaseRuleLoader.LoadYaml(yaml);
        Assert.Equal(BaseAction.Drop, BaseRuleMatcher.Decide(back, "A-ANNO-X").Action);
        Assert.Equal(BaseAction.Gray, BaseRuleMatcher.Decide(back, "A-WALL").Action);
        Assert.Equal(BaseAction.Hide, BaseRuleMatcher.Decide(back, "含\"引号\\层").Action);
    }
}
```

- [ ] **Step 2: 运行确认红**

Run: `dotnet test tests/CadAgent.Data.Tests --filter "FullyQualifiedName~BaseRulesDeriverTests" -v q`
Expected: 编译失败（`BaseRulesDeriver`/`BaseRuleYamlWriter` 不存在）。

- [ ] **Step 3: 实现反推器 + YAML 写出 + CLI**

`src/CadAgent.Data/Base/BaseRulesDeriver.cs`：

```csharp
using System.Text;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Core;

namespace CadAgent.Data.Base;

public sealed record SampleLayer(string Name, int Color, bool On, bool Frozen, bool Plot);

public sealed record BaseDeriveLayerRow(string ArchLayer, string? ElecLayer, BaseAction Action, int? Color, bool On, bool Frozen, bool Plot);

public sealed record BaseDeriveReport(string ArchPath, string ElecPath, int ArchLayers, int Matched, int Dropped, int Hidden, int Gray,
    IReadOnlyList<BaseDeriveLayerRow> Layers, IReadOnlyList<string> Warnings);

/// <summary>样本反推（spec D5-2）：逐建筑层在电气图中找对应层推断动作。
/// 配对：同名 / 以 "$0$"+名 / 以 "|"+名 结尾（绑定前缀，大小写不敏感）。
/// 动作：未找到→drop；找到且 (关 || 冻结 || 不打印)→hide；否则→gray（样本保留但非灰的层也归 gray，Warnings 注明）。</summary>
public static class BaseRulesDeriver
{
    public static IReadOnlyList<SampleLayer> ReadLayers(string dwgPath)
    {
        var doc = new DwgReader(dwgPath).Read();
        return doc.Layers.Select(l => new SampleLayer(l.Name, l.Color.Index, l.IsOn, (l.Flags & LayerFlags.Frozen) != 0, l.PlotFlag)).ToList();
    }

    /// <summary>按样本层表给单个建筑层定性（null=样本里不存在→drop）。</summary>
    public static (SampleLayer? Layer, BaseAction Action) ClassifySampleLayers(IReadOnlyList<SampleLayer> elecLayers, string archLayer)
    {
        var hit = elecLayers.FirstOrDefault(e => e.Name.Equals(archLayer, StringComparison.OrdinalIgnoreCase)
            || e.Name.EndsWith("$0$" + archLayer, StringComparison.OrdinalIgnoreCase)
            || e.Name.EndsWith("|" + archLayer, StringComparison.OrdinalIgnoreCase));
        if (hit is null) return (null, BaseAction.Drop);
        return (hit, !hit.On || hit.Frozen || !hit.Plot ? BaseAction.Hide : BaseAction.Gray);
    }

    public static (BaseRuleSet Rules, BaseDeriveReport Report) Derive(string archPath, string elecPath)
    {
        var archLayers = ReadLayers(archPath).Select(l => l.Name).Where(n => !string.IsNullOrEmpty(n)).ToList();
        var elecLayers = ReadLayers(elecPath);
        var rows = new List<BaseDeriveLayerRow>();
        var rules = new List<BaseLayerRule>();
        var warnings = new List<string>();
        int matched = 0, dropped = 0, hidden = 0, gray = 0;
        foreach (string a in archLayers)
        {
            var (layer, action) = ClassifySampleLayers(elecLayers, a);
            if (layer is null) { dropped++; rules.Add(new BaseLayerRule(a, BaseAction.Drop, false)); }
            else
            {
                matched++;
                if (action == BaseAction.Hide) hidden++; else gray++;
                if (action == BaseAction.Gray && !IsGray(layer.Color))
                    warnings.Add($"kept-not-gray in sample: {a} (color={layer.Color}) -> mapped to gray");
                rules.Add(new BaseLayerRule(a, action, false));
            }
            rows.Add(new BaseDeriveLayerRow(a, layer?.Name, action, layer?.Color, layer?.On ?? false, layer?.Frozen ?? false, layer?.Plot ?? false));
        }
        return (new BaseRuleSet(rules), new BaseDeriveReport(archPath, elecPath, archLayers.Count, matched, dropped, hidden, gray, rows, warnings));
    }

    public static bool IsGray(int index) => index == 8 || (index >= 251 && index <= 255);
}

public static class BaseRuleYamlWriter
{
    public static string Write(BaseRuleSet set, string headerComment)
    {
        var sb = new StringBuilder();
        foreach (string line in headerComment.Replace("\r", "").Split('\n'))
            sb.Append("# ").AppendLine(line);
        sb.AppendLine("version: 1");
        sb.AppendLine("defaultAction: gray");
        sb.AppendLine("rules:");
        foreach (var r in set.Rules.OrderBy(r => r.Pattern, StringComparer.Ordinal))
        {
            sb.AppendLine($"  - pattern: {Quote(r.Pattern)}");
            sb.AppendLine($"    action: {r.Action.ToString().ToLowerInvariant()}");
        }
        return sb.ToString();
    }

    private static string Quote(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
}
```

`src/CadAgent.Cli/CommandRouter.Base.cs`（新，T3/T4 会在同一 switch 里加分支）：

```csharp
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data.Base;

namespace CadAgent.Cli;

public static partial class CommandRouter
{
    private static int Base(string[] args, string[] positional, string agentDir, string session, TextWriter stdout, TextWriter stderr)
    {
        string? sub = positional.Length > 1 ? positional[1] : null;
        switch (sub)
        {
            case "derive-rules": return BaseDeriveRules(args, positional, stdout, stderr);
            default:
                stderr.WriteLine("用法: base <derive-rules|prepare|verify> ...");
                return 1;
        }
    }

    private static int BaseDeriveRules(string[] args, string[] positional, TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 4)
        {
            stderr.WriteLine("用法: base derive-rules <建筑图.dwg> <电气图.dwg> --out <yaml> [--report <json>]");
            return 1;
        }
        string arch = positional[2];
        string elec = positional[3];
        string outYaml = RequireOption(args, "--out");
        string? reportPath = GetOption(args, "--report");
        try
        {
            var (rules, report) = BaseRulesDeriver.Derive(arch, elec);
            string yaml = BaseRuleYamlWriter.Write(rules, "切片：底图化内置默认规则（由 base derive-rules 从样本反推生成）");
            string? dir = Path.GetDirectoryName(Path.GetFullPath(outYaml));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(outYaml, yaml);
            if (reportPath is not null) File.WriteAllText(reportPath, JsonSerializer.Serialize(report, SemanticJsonOpts));
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                outYaml, archLayers = report.ArchLayers, report.Matched, report.Dropped, report.Hidden, report.Gray, warnings = report.Warnings,
            }, SemanticJsonOpts));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or ACadSharp.IO.DwgException or InvalidRuleException or InvalidOperationException)
        {
            stderr.WriteLine(ex.Message);
            return 1;
        }
    }
}
```

`CommandRouter.cs` 改两处：`case "base": return Base(args, positional, agentDir, session, stdout, stderr);`（switch 内，:78 `clause` 附近）；Usage 行首加 `base`。

`CadAgent.Core.csproj` 加嵌入资源行（与 :26-28 的 clearance 行同格式）。

- [ ] **Step 4: 跑真实样本生成默认表（一次性，产物提交）**

Run: `dotnet run --project src/CadAgent.Cli -- base derive-rules "<样本>/建筑图纸/20241031-建筑-公交停车楼-平面图_t8.dwg" "<样本>/电气图纸/公交停车楼电气平面图20241216.dwg" --out rules/base-default.yaml --report outputs/base-rules-derive/parking.md`（样本根 = `D:\work files\斯拉克文件\测试图纸\@新都高堆公交场站-用于agent实验20261211`；`rules/base-default.yaml` 由本次产出提交；`--out` 后若还要合并另外两对样本的层名，则再跑另两对并手工合并去重进同一 YAML——**以三对样本并集为准**，同层冲突以公交停车楼对优先并在提交信息列明）。
Run: `dotnet test tests/CadAgent.Data.Tests --filter "FullyQualifiedName~BaseRulesDeriverTests" -v q`（绿）+ `dotnet test tests/CadAgent.Core.Tests --filter "FullyQualifiedName~BaseRules" -v q`（Task 1 仍绿）。

- [ ] **Step 5: Commit**

```bash
git add src/CadAgent.Data/Base/BaseRulesDeriver.cs src/CadAgent.Core/CadAgent.Core.csproj src/CadAgent.Cli/CommandRouter.Base.cs src/CadAgent.Cli/CommandRouter.cs rules/base-default.yaml tests/CadAgent.Data.Tests/BaseRulesDeriverTests.cs
git commit -m "feat(data,cli): 底图规则样本反推（base derive-rules）+ 内置默认规则表"
```

---

### Task 3: 引用式引擎 `base prepare`（AC1027 宿主 + 未解析 XREF + 预建覆盖层 + 回读校验）

**Files:**
- Create: `src/CadAgent.Data/Base/BaseDrawingBuilder.cs`（规划 + 构建）
- Create: `src/CadAgent.Data/Base/BaseDrawingValidator.cs`（回读校验）
- Modify: `src/CadAgent.Cli/CommandRouter.Base.cs`（加 `prepare` 分支 + `BasePrepare` + 报告写出）
- Test: `tests/CadAgent.Data.Tests/BaseDrawingBuilderTests.cs`

**Interfaces:**
- Consumes: `BaseRuleMatcher`/`BaseRuleSources`（T1/T2）；ACadSharp `DwgReader`/`DwgWriter`、`BlockRecord(name, xrefFile, isOverlay)`、`Insert(BlockRecord)`、`Layer{Color, IsOn, PlotFlag, Flags=LayerFlags.Frozen}`、`doc.Header.Version = ACadVersion.AC1027`（先例 `CommandRouter.Export.cs:90-111`）；CLI `OpenAudit`/`Identity`/`IdentityOverride`/`AuditEntry`（`CommandRouter.cs:150-180`、`Core/Audit.cs:7-19`）
- Produces: `BasePlanItem(ArchLayer, Action, RequestedAction, RulePattern, Exact)`；`BasePrepareResult(OutPath, XrefName, XrefPath, Plan, Warnings)`；`BaseDrawingBuilder.DefaultXrefName="BASEARCH"`/`GrayIndex=8`/`PlanLayers`/`Build`；`BaseDrawingValidator.Validate(hostPath, expectedArchAbsPath, xrefName, plan) → IReadOnlyList<string> errors`；CLI `base prepare <arch.dwg> --out <host.dwg> [--rules] [--report] [--xref-name]`（`--bind` 在 Task 5 接入）

- [ ] **Step 1: 写失败测试**

```csharp
using ACadSharp;
using ACadSharp.Blocks;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data.Base;
using CSMath;
using Xunit;

namespace CadAgent.Data.Tests;

/// <summary>引用式底图化引擎：宿主结构、覆盖层属性、drop 降级、中文路径、禁止写回原图、回读校验判别力。</summary>
public class BaseDrawingBuilderTests
{
    private static string WriteArchDwg(string? customPath = null)
    {
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        doc.Layers.Add(new Layer("A-WALL") { Color = new Color(2) });
        doc.Layers.Add(new Layer("A-ANNO-TEXT") { Color = new Color(3) });
        doc.Layers.Add(new Layer("A-DETAIL") { Color = new Color(5) });
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0) });
        string path = customPath ?? Path.Combine(Path.GetTempPath(), $"base-arch-{Guid.NewGuid():N}.dwg");
        using (var fs = File.Create(path)) new DwgWriter(fs, doc).Write();
        return path;
    }

    private static BaseRuleSet Rules() => BaseRuleLoader.LoadYaml(
        "version: 1\ndefaultAction: gray\nrules:\n" +
        "  - pattern: \"A-ANNO-*\"\n    action: hide\n" +
        "  - pattern: \"A-DETAIL\"\n    action: drop\n");

    [Fact]
    public void Build_CreatesHost_WithXrefAndOverrideLayers_DropDegradesToHide()
    {
        string arch = WriteArchDwg();
        string host = Path.Combine(Path.GetTempPath(), $"base-host-{Guid.NewGuid():N}.dwg");
        try
        {
            var result = BaseDrawingBuilder.Build(arch, host, Rules());
            var back = new DwgReader(host).Read();
            Assert.Equal(ACadVersion.AC1027, back.Header.Version);
            var xr = back.BlockRecords.Single(b => b.Name == "BASEARCH");
            Assert.True((xr.Flags & BlockTypeFlags.XRef) != 0);
            Assert.Empty(xr.Entities);                                        // 未解析引用
            Assert.Equal(Path.GetFullPath(arch), xr.BlockEntity?.XRefPath); // 逐字相等
            Assert.Single(back.Entities.OfType<Insert>(), i => i.Block?.Name == "BASEARCH");

            var wall = back.Layers.Single(l => l.Name == "BASEARCH|A-WALL");
            Assert.Equal(8, wall.Color.Index); Assert.True(wall.IsOn); Assert.True(wall.PlotFlag);
            Assert.Equal(0, (int)(wall.Flags & LayerFlags.Frozen));
            var anno = back.Layers.Single(l => l.Name == "BASEARCH|A-ANNO-TEXT");
            Assert.Equal(8, anno.Color.Index); Assert.False(anno.IsOn); Assert.False(anno.PlotFlag);
            Assert.True((anno.Flags & LayerFlags.Frozen) != 0);
            var dropped = back.Layers.Single(l => l.Name == "BASEARCH|A-DETAIL");
            Assert.False(dropped.IsOn);                                        // 引用式降级为 hide
            Assert.True((dropped.Flags & LayerFlags.Frozen) != 0);
            var item = result.Plan.Single(p => p.ArchLayer == "A-DETAIL");
            Assert.Equal(BaseAction.Drop, item.RequestedAction);
            Assert.Equal(BaseAction.Hide, item.Action);
        }
        finally { File.Delete(arch); File.Delete(host); }
    }

    [Fact]
    public void Build_UnicodeArchPath_SurvivesReadbackValidation()
    {
        string arch = WriteArchDwg(Path.Combine(Path.GetTempPath(), $"建筑底图测试-{Guid.NewGuid():N}.dwg"));
        string host = Path.Combine(Path.GetTempPath(), $"底图宿主-{Guid.NewGuid():N}.dwg");
        try
        {
            var result = BaseDrawingBuilder.Build(arch, host, Rules());   // 内部含回读校验，失败即抛
            Assert.True(File.Exists(host));
            Assert.Equal(Path.GetFullPath(arch), new DwgReader(host).Read().BlockRecords.Single(b => b.Name == "BASEARCH").BlockEntity?.XRefPath);
        }
        finally { File.Delete(arch); File.Delete(host); }
    }

    [Fact]
    public void Build_OutPathEqualsArch_Throws_NoWriteBack()
    {
        string arch = WriteArchDwg();
        try { Assert.Throws<InvalidOperationException>(() => BaseDrawingBuilder.Build(arch, arch, Rules())); }
        finally { File.Delete(arch); }
    }

    [Fact]
    public void Validator_Ac1018HostWithUnicodePath_ReportsPathMismatch()
    {
        string arch = WriteArchDwg(Path.Combine(Path.GetTempPath(), $"建筑测试-{Guid.NewGuid():N}.dwg"));
        string bad = Path.Combine(Path.GetTempPath(), $"base-bad-{Guid.NewGuid():N}.dwg");
        try
        {
            var doc = new CadDocument();
            doc.Header.Version = ACadVersion.AC1018;                    // 故意 R2004：中文路径会变 ?
            var xref = new BlockRecord("BASEARCH", Path.GetFullPath(arch), isOverlay: false);
            doc.BlockRecords.Add(xref);
            doc.Entities.Add(new Insert(xref) { InsertPoint = new XYZ(0, 0, 0) });
            var l = new Layer("BASEARCH|A-WALL") { Color = new Color(8) };
            doc.Layers.Add(l);
            using (var fs = File.Create(bad)) new DwgWriter(fs, doc).Write();
            var plan = new[] { new BasePlanItem("A-WALL", BaseAction.Gray, BaseAction.Gray, null, false) };
            var errors = BaseDrawingValidator.Validate(bad, Path.GetFullPath(arch), "BASEARCH", plan);
            Assert.Contains(errors, e => e.Contains("version", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(errors, e => e.Contains("path mismatch", StringComparison.OrdinalIgnoreCase));
        }
        finally { File.Delete(arch); File.Delete(bad); }
    }

    [Fact]
    public void Validator_OnDxfFile_FailsReadback()
    {
        string arch = WriteArchDwg();
        string dxf = Path.Combine(Path.GetTempPath(), $"base-dxf-{Guid.NewGuid():N}.dxf");
        try
        {
            var doc = new CadDocument();
            doc.Header.Version = ACadVersion.AC1027;
            using (var fs = File.Create(dxf)) new DxfWriter(fs, doc, false).Write();
            var errors = BaseDrawingValidator.Validate(dxf, Path.GetFullPath(arch), "BASEARCH", Array.Empty<BasePlanItem>());
            Assert.NotEmpty(errors);
        }
        finally { File.Delete(arch); File.Delete(dxf); }
    }
}
```

- [ ] **Step 2: 运行确认红**

Run: `dotnet test tests/CadAgent.Data.Tests --filter "FullyQualifiedName~BaseDrawingBuilderTests" -v q`
Expected: 编译失败（`BaseDrawingBuilder`/`BaseDrawingValidator` 不存在）。

- [ ] **Step 3: 实现构建器 + 校验器 + CLI**

`src/CadAgent.Data/Base/BaseDrawingBuilder.cs`：

```csharp
using ACadSharp;
using ACadSharp.Blocks;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;
using CadAgent.Core;

namespace CadAgent.Data.Base;

public sealed record BasePlanItem(string ArchLayer, BaseAction Action, BaseAction RequestedAction, string? RulePattern, bool Exact);

public sealed record BasePrepareResult(string OutPath, string XrefName, string XrefPath, IReadOnlyList<BasePlanItem> Plan, IReadOnlyList<string> Warnings);

public static class BaseDrawingBuilder
{
    public const string DefaultXrefName = "BASEARCH";
    public const short GrayIndex = 8;

    /// <summary>逐层决策；drop 降级为 hide（引用式）；冲突入 warnings。</summary>
    public static IReadOnlyList<BasePlanItem> PlanLayers(IReadOnlyList<string> archLayers, BaseRuleSet rules, List<string> warnings)
    {
        var plan = new List<BasePlanItem>();
        foreach (string layer in archLayers)
        {
            var hits = BaseRuleMatcher.Matches(rules, layer);
            var dec = BaseRuleMatcher.Decide(rules, layer);
            if (hits.Count > 1)
                warnings.Add($"conflict: layer '{layer}' matched [{string.Join(", ", hits.Select(h => $"{h.Pattern}->{h.Action}"))}] -> took '{dec.RulePattern}'");
            var effective = dec.Action == BaseAction.Drop ? BaseAction.Hide : dec.Action;
            plan.Add(new BasePlanItem(layer, effective, dec.Action, dec.RulePattern, dec.Exact));
        }
        return plan;
    }

    public static BasePrepareResult Build(string archPath, string outPath, BaseRuleSet rules, string xrefName = DefaultXrefName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outPath);
        string absArch = Path.GetFullPath(archPath);
        if (string.Equals(absArch, Path.GetFullPath(outPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("产物路径不得与建筑图相同（禁止写回原图）");
        if (!File.Exists(absArch)) throw new FileNotFoundException("建筑图不存在", absArch);
        var archDoc = new DwgReader(absArch).Read();
        var archLayers = archDoc.Layers.Select(l => l.Name).Where(n => !string.IsNullOrEmpty(n)).ToList();
        var warnings = new List<string>();
        var plan = PlanLayers(archLayers, rules, warnings);

        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;   // CJK 路径钉 AC1027（AC1015/AC1018 写中文有损）
        var xref = new BlockRecord(xrefName, absArch, isOverlay: false);
        doc.BlockRecords.Add(xref);
        doc.Entities.Add(new Insert(xref) { InsertPoint = new XYZ(0, 0, 0) });
        foreach (var item in plan)
        {
            var l = new Layer($"{xrefName}|{item.ArchLayer}") { Color = new Color(GrayIndex) };
            if (item.Action == BaseAction.Hide)
            {
                l.IsOn = false;
                l.PlotFlag = false;
                l.Flags = LayerFlags.Frozen;
            }
            doc.Layers.Add(l);
        }
        string? dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = outPath + ".tmp";
        using (var fs = File.Create(tmp)) new DwgWriter(fs, doc).Write();
        File.Move(tmp, outPath, overwrite: true);

        var errors = BaseDrawingValidator.Validate(outPath, absArch, xrefName, plan);
        if (errors.Count > 0)
        {
            try { File.Delete(outPath); } catch { /* 清理失败不掩盖原错 */ }
            throw new InvalidOperationException("底图回读校验失败（产物已删除）: " + string.Join("; ", errors));
        }
        return new BasePrepareResult(outPath, xrefName, absArch, plan, warnings);
    }
}
```

`src/CadAgent.Data/Base/BaseDrawingValidator.cs`：

```csharp
using System.Globalization;
using ACadSharp;
using ACadSharp.Blocks;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Core;

namespace CadAgent.Data.Base;

public static class BaseDrawingValidator
{
    /// <summary>回读校验（写盘后强制）：版本 AC1027、XREF 记录（flags/path 逐字/未解析）、1 个 INSERT、
    /// 覆盖层存在且颜色/开/冻结/不打印与动作一致。返回错误清单（空=通过）。</summary>
    public static IReadOnlyList<string> Validate(string hostPath, string expectedArchAbsPath, string xrefName, IReadOnlyList<BasePlanItem> plan)
    {
        var errors = new List<string>();
        CadDocument back;
        try { back = new DwgReader(hostPath).Read(); }
        catch (Exception ex) { return new[] { $"readback failed: {ex.Message}" }; }   // DXF 误用路径也落此

        if (back.Header.Version != ACadVersion.AC1027)
            errors.Add($"version={back.Header.Version} (expected AC1027)");
        var xr = back.BlockRecords.FirstOrDefault(b => b.Name == xrefName);
        if (xr is null) errors.Add($"xref block '{xrefName}' missing");
        else
        {
            if ((xr.Flags & BlockTypeFlags.XRef) == 0) errors.Add("xref flags lack XRef");
            if (xr.Entities.Count != 0) errors.Add($"xref must be unresolved (entities={xr.Entities.Count})");
            string path = xr.BlockEntity?.XRefPath ?? "";
            if (!string.Equals(path, expectedArchAbsPath, StringComparison.Ordinal))
                errors.Add($"xref path mismatch: readback length={path.Length} expected length={expectedArchAbsPath.Length}");
        }
        int inserts = back.Entities.OfType<Insert>().Count(i => i.Block?.Name == xrefName);
        if (inserts != 1) errors.Add($"model-space inserts of {xrefName}={inserts.ToString(CultureInfo.InvariantCulture)} (expected 1)");

        foreach (var item in plan)
        {
            string name = $"{xrefName}|{item.ArchLayer}";
            var l = back.Layers.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (l is null) { errors.Add($"override layer missing: {name}"); continue; }
            if (l.Color.Index != BaseDrawingBuilder.GrayIndex) errors.Add($"{name} color={l.Color.Index} (expected 8)");
            bool hide = item.Action == BaseAction.Hide;
            if (l.IsOn == hide) errors.Add($"{name} IsOn={l.IsOn} (expected {!hide})");
            if (((l.Flags & LayerFlags.Frozen) != 0) != hide) errors.Add($"{name} frozen mismatch");
            if (l.PlotFlag == hide) errors.Add($"{name} PlotFlag={l.PlotFlag} (expected {!hide})");
        }
        return errors;
    }
}
```

`CommandRouter.Base.cs` 追加（放 `Base` switch 的 `derive-rules` 后）：

```csharp
            case "prepare": return BasePrepare(args, positional, agentDir, session, stdout, stderr);

    private static int BasePrepare(string[] args, string[] positional, string agentDir, string session, TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3)
        {
            stderr.WriteLine("用法: base prepare <建筑图.dwg> --out <宿主.dwg> [--rules <yaml>] [--report <json>] [--xref-name <名>] [--bind]");
            return 1;
        }
        string arch = positional[2];
        string outPath = RequireOption(args, "--out");
        string? rulesPath = GetOption(args, "--rules");
        string? reportPath = GetOption(args, "--report");
        string xrefName = GetOption(args, "--xref-name") ?? BaseDrawingBuilder.DefaultXrefName;
        if (args.Contains("--bind")) { stderr.WriteLine("--bind 由 Task 5 接入"); return 1; }   // Task 5 替换此行
        var warnings = new List<string>();
        BaseRuleSet rules;
        try { rules = BaseRuleSources.Load(agentDir, rulesPath, warnings); }
        catch (InvalidRuleException ex) { stderr.WriteLine(ex.Message); return 1; }
        foreach (string w in warnings) stderr.WriteLine("base warning: " + w);
        try
        {
            var result = BaseDrawingBuilder.Build(arch, outPath, rules, xrefName);
            var allWarnings = warnings.Concat(result.Warnings).ToList();
            using (var audit = OpenAudit(agentDir))
            {
                var op = (IdentityOverride ?? Identity(agentDir)).Current;
                audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session, "base", "base-prepared", Path.GetFileName(outPath),
                    JsonSerializer.Serialize(new { xref = xrefName, layers = result.Plan.Count, degraded = result.Plan.Count(p => p.RequestedAction == BaseAction.Drop), mode = "ref" }),
                    "", "", "", ""));
            }
            var report = new
            {
                mode = "ref", outputFile = Path.GetFileName(outPath), xrefName = result.XrefName, xrefFile = Path.GetFileName(result.XrefPath),
                layers = result.Plan.Select(p => new { p.ArchLayer, action = p.Action.ToString(), requested = p.RequestedAction.ToString(), p.RulePattern, p.Exact, degraded = p.RequestedAction == BaseAction.Drop }),
                warnings = allWarnings,
            };
            if (reportPath is not null) WriteJsonReport(reportPath, report);
            stdout.WriteLine(JsonSerializer.Serialize(new { outFile = Path.GetFileName(outPath), xref = xrefName, mode = "ref", layers = result.Plan.Count, warnings = allWarnings }, SemanticJsonOpts));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ACadSharp.IO.DwgException or ArgumentException)
        { stderr.WriteLine(ex.Message); return 1; }
    }

    private static void WriteJsonReport(string path, object report)
    {
        string? dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(path, JsonSerializer.Serialize(report, SemanticJsonOpts));
    }
```

注意：报告与 stdout 一律只给**文件名**（不含绝对路径，脱敏约束）。

- [ ] **Step 4: 运行确认绿**

Run: `dotnet test tests/CadAgent.Data.Tests --filter "FullyQualifiedName~BaseDrawingBuilderTests" -v q`
Expected: 5/5 绿。

- [ ] **Step 5: Commit**

```bash
git add src/CadAgent.Data/Base/BaseDrawingBuilder.cs src/CadAgent.Data/Base/BaseDrawingValidator.cs src/CadAgent.Cli/CommandRouter.Base.cs tests/CadAgent.Data.Tests/BaseDrawingBuilderTests.cs
git commit -m "feat(data,cli): 底图化引用式引擎（AC1027 宿主+未解析 XREF+覆盖层+回读校验）"
```

---

### Task 4: 对拍验收 `base verify`（5 判据 + 逐层差异，不设硬门禁）

**Files:**
- Create: `src/CadAgent.Data/Base/BaseDrawingVerifier.cs`
- Modify: `src/CadAgent.Cli/CommandRouter.Base.cs`（加 `verify` 分支 + `BaseVerify`）
- Test: `tests/CadAgent.Data.Tests/BaseDrawingVerifierTests.cs`

**Interfaces:**
- Consumes: `BaseDrawingBuilder.PlanLayers`/`DefaultXrefName`/`GrayIndex`（T3）；`BaseRulesDeriver.ReadLayers`/`ClassifySampleLayers`（T2）
- Produces: `BaseVerifyCriterion(Name, Passed, Summary)`；`BaseVerifyReport(HostFile, ArchFile, ElecFile, Criteria, Diffs)`；`BaseDrawingVerifier.Verify(hostPath, archPath, elecPath?, rules, xrefName)`；CLI `base verify <宿主.dwg> --arch <建筑图.dwg> [--against <电气图.dwg>] [--rules] [--report] [--xref-name]`（差异只报告不影响退出码；参数/IO 错 exit 1）

- [ ] **Step 1: 写失败测试**

```csharp
using ACadSharp;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data.Base;
using CSMath;
using Xunit;

namespace CadAgent.Data.Tests;

/// <summary>对拍验收：5 判据通过/失败判别力（含 C3 对样本差异）。</summary>
public class BaseDrawingVerifierTests
{
    private static string WriteDwg(Action<CadDocument> populate)
    {
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        populate(doc);
        string p = Path.Combine(Path.GetTempPath(), $"base-verify-{Guid.NewGuid():N}.dwg");
        using (var fs = File.Create(p)) new DwgWriter(fs, doc).Write();
        return p;
    }

    private static BaseRuleSet Rules() => BaseRuleLoader.LoadYaml(
        "version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-ANNO-*\"\n    action: hide\n  - pattern: \"A-DETAIL\"\n    action: drop\n");

    [Fact]
    public void Verify_BuiltHost_AllCriteriaPass()
    {
        string arch = WriteDwg(d => { d.Layers.Add(new Layer("A-WALL") { Color = new Color(2) }); d.Layers.Add(new Layer("A-ANNO-TEXT") { Color = new Color(3) }); d.Layers.Add(new Layer("A-DETAIL") { Color = new Color(5) }); });
        string host = Path.Combine(Path.GetTempPath(), $"base-vhost-{Guid.NewGuid():N}.dwg");
        try
        {
            BaseDrawingBuilder.Build(arch, host, Rules());
            var report = BaseDrawingVerifier.Verify(host, arch, null, Rules());
            Assert.All(report.Criteria, c => Assert.True(c.Passed, c.Name + " " + c.Summary));
            Assert.Empty(report.Diffs);
        }
        finally { File.Delete(arch); File.Delete(host); }
    }

    [Fact]
    public void Verify_WithDifferentRules_DetectsMissingOverride_And_NonGray()
    {
        string arch = WriteDwg(d => { d.Layers.Add(new Layer("A-WALL") { Color = new Color(2) }); d.Layers.Add(new Layer("A-ANNO-TEXT") { Color = new Color(3) }); });
        string host = Path.Combine(Path.GetTempPath(), $"base-vhost2-{Guid.NewGuid():N}.dwg");
        try
        {
            BaseDrawingBuilder.Build(arch, host, Rules());
            // 校验时用更宽的规则（A-*→hide）：宿主缺这些覆盖层
            var wider = BaseRuleLoader.LoadYaml("version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-*\"\n    action: hide\n");
            var report = BaseDrawingVerifier.Verify(host, arch, null, wider);
            Assert.False(report.Criteria.Single(c => c.Name == "C1-overrides-complete").Passed);
            Assert.NotEmpty(report.Diffs);
        }
        finally { File.Delete(arch); File.Delete(host); }
    }

    [Fact]
    public void Verify_C3_AgainstSample_ReportsHiddenSetDiff()
    {
        string arch = WriteDwg(d => { d.Layers.Add(new Layer("A-WALL") { Color = new Color(2) }); d.Layers.Add(new Layer("A-ANNO-TEXT") { Color = new Color(3) }); });
        string host = Path.Combine(Path.GetTempPath(), $"base-vhost3-{Guid.NewGuid():N}.dwg");
        string sample = WriteDwg(d =>
        {
            var w = new Layer("X$0$A-WALL") { Color = new Color(8) }; d.Layers.Add(w);
            var h = new Layer("X$0$A-ANNO-TEXT") { Color = new Color(8) }; h.IsOn = false; d.Layers.Add(h);
        });
        try
        {
            BaseDrawingBuilder.Build(arch, host, Rules());
            var report = BaseDrawingVerifier.Verify(host, arch, sample, Rules());
            // 规则与样本一致（A-WALL gray / A-ANNO-TEXT hide）→ C3 过
            Assert.True(report.Criteria.Single(c => c.Name == "C3-hidden-set-vs-sample").Passed);
            // 用不同规则（全灰）对拍 → C3 必红并列出差异层
            var allGray = BaseRuleLoader.LoadYaml("version: 1\ndefaultAction: gray\nrules: []\n");
            string host2 = Path.Combine(Path.GetTempPath(), $"base-vhost4-{Guid.NewGuid():N}.dwg");
            try
            {
                BaseDrawingBuilder.Build(arch, host2, allGray);
                var r2 = BaseDrawingVerifier.Verify(host2, arch, sample, allGray);
                Assert.False(r2.Criteria.Single(c => c.Name == "C3-hidden-set-vs-sample").Passed);
                Assert.Contains(r2.Diffs, d => d.Contains("A-ANNO-TEXT", StringComparison.Ordinal));
            }
            finally { File.Delete(host2); }
        }
        finally { File.Delete(arch); File.Delete(host); File.Delete(sample); }
    }
}
```

- [ ] **Step 2: 运行确认红**

Run: `dotnet test tests/CadAgent.Data.Tests --filter "FullyQualifiedName~BaseDrawingVerifierTests" -v q`
Expected: 编译失败（`BaseDrawingVerifier` 不存在）。

- [ ] **Step 3: 实现校验器 + CLI**

`src/CadAgent.Data/Base/BaseDrawingVerifier.cs`：

```csharp
using System.Globalization;
using ACadSharp;
using ACadSharp.Blocks;
using ACadSharp.Entities;
using ACadSharp.IO;
using CadAgent.Core;

namespace CadAgent.Data.Base;

public sealed record BaseVerifyCriterion(string Name, bool Passed, string Summary);

public sealed record BaseVerifyReport(string HostFile, string ArchFile, string? ElecFile,
    IReadOnlyList<BaseVerifyCriterion> Criteria, IReadOnlyList<string> Diffs);

public static class BaseDrawingVerifier
{
    public static BaseVerifyReport Verify(string hostPath, string archPath, string? elecPath, BaseRuleSet rules,
        string xrefName = BaseDrawingBuilder.DefaultXrefName)
    {
        var host = new DwgReader(hostPath).Read();
        var arch = new DwgReader(archPath).Read();
        var archLayers = arch.Layers.Select(l => l.Name).Where(n => !string.IsNullOrEmpty(n)).ToList();
        var plan = BaseDrawingBuilder.PlanLayers(archLayers, rules, new List<string>());
        var diffs = new List<string>();
        var criteria = new List<BaseVerifyCriterion>();

        // C1 覆盖条目齐
        int covered = 0;
        foreach (var item in plan)
        {
            string name = $"{xrefName}|{item.ArchLayer}";
            if (host.Layers.Any(l => string.Equals(l.Name, name, StringComparison.OrdinalIgnoreCase))) covered++;
            else diffs.Add($"C1 missing override: {name}");
        }
        criteria.Add(new("C1-overrides-complete", covered == plan.Count, $"{covered}/{plan.Count}"));

        // C2 保留层（gray 动作）颜色为灰
        int grayTotal = 0, grayOk = 0;
        foreach (var item in plan.Where(p => p.Action == BaseAction.Gray))
        {
            grayTotal++;
            var l = host.Layers.FirstOrDefault(x => string.Equals(x.Name, $"{xrefName}|{item.ArchLayer}", StringComparison.OrdinalIgnoreCase));
            if (l is not null && l.Color.Index == BaseDrawingBuilder.GrayIndex) grayOk++;
            else diffs.Add($"C2 not gray: {xrefName}|{item.ArchLayer}");
        }
        criteria.Add(new("C2-kept-layers-gray", grayOk == grayTotal, $"{grayOk}/{grayTotal}"));

        // C3 隐藏集合与样本一致（有样本才判）
        if (elecPath is not null)
        {
            var elecLayers = BaseRulesDeriver.ReadLayers(elecPath);
            int cmp = 0, same = 0;
            foreach (var item in plan)
            {
                var (_, sampleAction) = BaseRulesDeriver.ClassifySampleLayers(elecLayers, item.ArchLayer);
                bool sampleHidden = sampleAction is BaseAction.Hide or BaseAction.Drop;
                bool oursHidden = item.Action == BaseAction.Hide;
                cmp++;
                if (sampleHidden == oursHidden) same++;
                else diffs.Add($"C3 hidden-set diff: {item.ArchLayer} sample={(sampleHidden ? "hidden" : "gray")} ours={(oursHidden ? "hidden" : "gray")}");
            }
            criteria.Add(new("C3-hidden-set-vs-sample", same == cmp, $"{same}/{cmp}"));
        }

        // C4 模型空间恰 1 个 xref INSERT
        int inserts = host.Entities.OfType<Insert>().Count(i => i.Block?.Name == xrefName);
        if (inserts != 1) diffs.Add($"C4 inserts of {xrefName}={inserts.ToString(CultureInfo.InvariantCulture)}");
        criteria.Add(new("C4-single-insert", inserts == 1, inserts.ToString(CultureInfo.InvariantCulture)));

        // C5 XREF 记录有效：flags XRef + 未解析 + path 逐字 == arch 绝对路径且文件存在 + 版本 AC1024/AC1027
        var xr = host.BlockRecords.FirstOrDefault(b => b.Name == xrefName);
        string xrefPath = xr?.BlockEntity?.XRefPath ?? "";
        bool ok5 = xr is not null && (xr.Flags & BlockTypeFlags.XRef) != 0 && xr.Entities.Count == 0
                   && string.Equals(xrefPath, Path.GetFullPath(archPath), StringComparison.Ordinal)
                   && File.Exists(xrefPath)
                   && host.Header.Version is ACadVersion.AC1024 or ACadVersion.AC1027;
        if (!ok5) diffs.Add("C5 xref record invalid (flags/unresolved/path/version)");
        criteria.Add(new("C5-xref-record-valid", ok5, ok5 ? "ok" : "invalid"));

        return new BaseVerifyReport(Path.GetFileName(hostPath), Path.GetFileName(archPath),
            elecPath is null ? null : Path.GetFileName(elecPath), criteria, diffs);
    }
}
```

`CommandRouter.Base.cs` 追加：

```csharp
            case "verify": return BaseVerify(args, positional, agentDir, stdout, stderr);

    private static int BaseVerify(string[] args, string[] positional, string agentDir, TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3)
        {
            stderr.WriteLine("用法: base verify <宿主.dwg> --arch <建筑图.dwg> [--against <电气图.dwg>] [--rules <yaml>] [--report <json>] [--xref-name <名>]");
            return 1;
        }
        string host = positional[2];
        string arch = RequireOption(args, "--arch");
        string? against = GetOption(args, "--against");
        string? rulesPath = GetOption(args, "--rules");
        string? reportPath = GetOption(args, "--report");
        string xrefName = GetOption(args, "--xref-name") ?? BaseDrawingBuilder.DefaultXrefName;
        var warnings = new List<string>();
        BaseRuleSet rules;
        try { rules = BaseRuleSources.Load(agentDir, rulesPath, warnings); }
        catch (InvalidRuleException ex) { stderr.WriteLine(ex.Message); return 1; }
        try
        {
            var report = BaseDrawingVerifier.Verify(host, arch, against, rules, xrefName);
            var obj = new
            {
                hostFile = report.HostFile, archFile = report.ArchFile, elecFile = report.ElecFile,
                criteria = report.Criteria.Select(c => new { name = c.Name, passed = c.Passed, summary = c.Summary }),
                diffs = report.Diffs, warnings,
            };
            if (reportPath is not null) WriteJsonReport(reportPath, obj);
            stdout.WriteLine(JsonSerializer.Serialize(obj, SemanticJsonOpts));
            return 0;   // 不设硬门禁：差异只进报告
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or ACadSharp.IO.DwgException or ArgumentException)
        { stderr.WriteLine(ex.Message); return 1; }
    }
```

- [ ] **Step 4: 运行确认绿**

Run: `dotnet test tests/CadAgent.Data.Tests --filter "FullyQualifiedName~BaseDrawingVerifierTests" -v q`
Expected: 3/3 绿。

- [ ] **Step 5: Commit**

```bash
git add src/CadAgent.Data/Base/BaseDrawingVerifier.cs src/CadAgent.Cli/CommandRouter.Base.cs tests/CadAgent.Data.Tests/BaseDrawingVerifierTests.cs
git commit -m "feat(data,cli): 底图对拍验收 base verify（5 判据+差异表，不设硬门禁）"
```

---

### Task 5: 真机自包含 `--bind`（复用 Adapters.Acad + 失败降级引用式）

**Files:**
- Create: `src/CadAgent.Core/Base/BaseBind.cs`（记录 + `BaseBindRunner`）
- Modify: `src/CadAgent.Core/Cad/ICadRuntime.cs`（加两个默认实现方法）
- Modify: `src/CadAgent.Adapters.Acad/AcadRuntime.cs`（实现 `ReadBaseLayers`/`ApplyBaseLayerEdits`）
- Modify: `src/CadAgent.Cli/CommandRouter.Base.cs`（`--bind` 分支：成功 → 审计 `base-bound`；失败 → 审计 `base-bind-failed` + 降级引用式）
- Test: `tests/CadAgent.Core.Tests/BaseBindRunnerTests.cs`（fake runtime）、`tests/CadAgent.Adapters.Acad.Tests/BaseBindLiveTests.cs`（`RequiresAutoCAD` 门控）

**Interfaces:**
- Consumes: `ICadRuntime`（`CadAgent.Core.Cad`；既有 `Open/SaveAs/Close(bool)`、`CreateRuntimeInstance("acad")` 见 `CommandRouter.Export.cs:124-129`）、`AcadRuntime.Run<T>`/`RetryBusy`（`AcadRuntime.cs:295` 等）、`AcadProbe` 四道守卫（`tests/CadAgent.Adapters.Acad.Tests/AcadBridgeLiveTests.cs:9-28`）
- Produces: `BaseLayerState(Name, Color, On, Frozen, Plot)`；`BaseLayerEdit(Name, Action)`；`BaseBindResult(Bound, OutPath, Warnings, DegradedReason)`；`BaseBindRunner.TryBind(Func<ICadRuntime>, archPath, outPath, rules)`；`ICadRuntime.ReadBaseLayers()`/`ApplyBaseLayerEdits(edits)`（默认实现响亮拒绝）

- [ ] **Step 1: 现场探测 COM Layer 成员名（一次性，ASCII 脚本 + 参数传路径）**

在真机（AutoCAD 已开或按既有 live 授权门禁启动）对任一已打开的文档执行：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -Command "param(...) ..."   # 见下（写成 ascii .ps1，路径走参数）
```

脚本内容（已验证可用的 `Get-Member` 形态，注意函数定义必须在调用之前）：

```powershell
param([string]$DocDir, [string]$Out)   # 用任意无中文路径的现有 dwg 打开
$app = [Runtime.InteropServices.Marshal]::GetActiveObject('AutoCAD.Application')
$doc = $app.Documents.Open($DocDir)
$ly = $doc.Layers.Item(0)
($ly | Get-Member -MemberType Property | ForEach-Object { $_.Name }) -join ', ' | Set-Content -LiteralPath $Out -Encoding UTF8
$doc.Close($false)
```

把属性名清单记录进 task-5-report；`AcadRuntime` 实现里以下代码块中 `LayerOn`/`Freeze`/`Plot` 按探测结果为准替换（**语义不可动**：灰=color 8；隐藏=8+关+冻结+不打印；删=`Delete()`）。

- [ ] **Step 2: 写失败测试（Core：fake runtime）**

```csharp
using CadAgent.Core;
using CadAgent.Core.Cad;
using Xunit;

namespace CadAgent.Core.Tests;

/// <summary>BaseBindRunner：绑定编排（Open→读层→改层→SaveAs→Close(false)→Dispose）、Drop 真删、失败降级信号。</summary>
public class BaseBindRunnerTests
{
    private sealed class FakeRuntime : ICadRuntime
    {
        public readonly List<string> Calls = new();
        public List<BaseLayerEdit>? Applied;
        public Exception? ApplyThrows;
        public IReadOnlyList<BaseLayerState> Layers = new[]
        {
            new BaseLayerState("A-WALL", 2, true, false, true),
            new BaseLayerState("A-ANNO-TEXT", 3, true, false, true),
            new BaseLayerState("A-DETAIL", 5, true, false, true),
        };
        public IReadOnlyList<BaseLayerState> ReadBaseLayers() { Calls.Add("Read"); return Layers; }
        public void ApplyBaseLayerEdits(IReadOnlyList<BaseLayerEdit> edits)
        { Calls.Add("Apply"); Applied = edits.ToList(); if (ApplyThrows is not null) throw ApplyThrows; }
        public void Open(string drawingPath) => Calls.Add("Open");
        public void SaveAs(string outputPath) => Calls.Add("SaveAs");
        public void Close(bool save) => Calls.Add("Close:" + save);
        public void Dispose() => Calls.Add("Dispose");
        // 其余 ICadRuntime 抽象成员照 tests/CadAgent.Cli.Tests/ExportCommandTests.cs 既有 fake 补 throw NotImplementedException
        public RuntimeInfo GetInfo() => throw new NotImplementedException();
        public void Restart() => throw new NotImplementedException();
        public void AddLine(double x1, double y1, double x2, double y2, string? layer = null) => throw new NotImplementedException();
        public void AddText(double x, double y, string text, double height, string? layer = null) => throw new NotImplementedException();
        public void AddCircle(double x, double y, double radius, string? layer = null) => throw new NotImplementedException();
        public void AddInsert(string blockName, double x, double y, double scale = 1, double rotation = 0, string? layer = null) => throw new NotImplementedException();
        public void EnsureBlock(string blockName, IReadOnlyList<BlockPrimitive> primitives) => throw new NotImplementedException();
        public int EntityCount() => throw new NotImplementedException();
    }

    private static BaseRuleSet Rules() => BaseRuleLoader.LoadYaml(
        "version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-ANNO-*\"\n    action: hide\n  - pattern: \"A-DETAIL\"\n    action: drop\n");

    [Fact]
    public void TryBind_Success_AppliesGrayHideAndRealDrop_AndCloseWithoutSave()
    {
        string arch = Path.Combine(Path.GetTempPath(), $"base-bind-arch-{Guid.NewGuid():N}.dwg");
        File.WriteAllBytes(arch, new byte[] { 1 });   // 存在性即可（fake runtime 不读文件）
        try
        {
            var fake = new FakeRuntime();
            var r = BaseBindRunner.TryBind(() => fake, arch, Path.Combine(Path.GetTempPath(), "out-host.dwg"), Rules());
            Assert.True(r.Bound);
            Assert.Null(r.DegradedReason);
            Assert.Equal(new[] { "Open", "Read", "Apply", "SaveAs", "Close:False", "Dispose" }, fake.Calls.ToArray());
            Assert.Equal(BaseAction.Gray, fake.Applied!.Single(e => e.Name == "A-WALL").Action);
            Assert.Equal(BaseAction.Hide, fake.Applied!.Single(e => e.Name == "A-ANNO-TEXT").Action);
            Assert.Equal(BaseAction.Drop, fake.Applied!.Single(e => e.Name == "A-DETAIL").Action);   // bind 下真删
        }
        finally { File.Delete(arch); }
    }

    [Fact]
    public void TryBind_RuntimeFailure_ReturnsDegraded_AndCloses()
    {
        string arch = Path.Combine(Path.GetTempPath(), $"base-bind-arch-{Guid.NewGuid():N}.dwg");
        File.WriteAllBytes(arch, new byte[] { 1 });
        try
        {
            var fake = new FakeRuntime { ApplyThrows = new CadRuntimeException("COM busy") };
            var r = BaseBindRunner.TryBind(() => fake, arch, Path.Combine(Path.GetTempPath(), "out-host.dwg"), Rules());
            Assert.False(r.Bound);
            Assert.Contains("COM busy", r.DegradedReason);
            Assert.Contains(fake.Calls, c => c == "Close:False");
            Assert.Contains("Dispose", fake.Calls);
        }
        finally { File.Delete(arch); }
    }

    [Fact]
    public void TryBind_OutEqualsArch_Throws_BeforeRuntimeCreated()
    {
        string arch = Path.Combine(Path.GetTempPath(), $"base-bind-arch-{Guid.NewGuid():N}.dwg");
        File.WriteAllBytes(arch, new byte[] { 1 });
        bool created = false;
        try
        {
            Assert.Throws<InvalidOperationException>(() =>
                BaseBindRunner.TryBind(() => { created = true; return new FakeRuntime(); }, arch, arch, Rules()));
            Assert.False(created);
        }
        finally { File.Delete(arch); }
    }
}
```

- [ ] **Step 3: 运行确认红**

Run: `dotnet test tests/CadAgent.Core.Tests --filter "FullyQualifiedName~BaseBindRunnerTests" -v q`
Expected: 编译失败（`BaseBindRunner` 不存在）。

- [ ] **Step 4: 实现 Core（BaseBind + ICadRuntime 默认实现）**

`src/CadAgent.Core/Base/BaseBind.cs`：

```csharp
using CadAgent.Core.Cad;

namespace CadAgent.Core;

public sealed record BaseLayerState(string Name, int Color, bool On, bool Frozen, bool Plot);
public sealed record BaseLayerEdit(string Name, BaseAction Action);
public sealed record BaseBindResult(bool Bound, string OutPath, IReadOnlyList<string> Warnings, string? DegradedReason);

/// <summary>--bind 编排（spec §1 D5-1/D5-5）：Open→读层→按规则改层→SaveAs→Close(false)。
/// 运行期失败不抛（返回 Bound=false + DegradedReason 供调用方降级引用式）；参数/路径错直接抛（不降级）。</summary>
public static class BaseBindRunner
{
    public static BaseBindResult TryBind(Func<ICadRuntime> runtimeFactory, string archPath, string outPath, BaseRuleSet rules)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outPath);
        string absArch = Path.GetFullPath(archPath);
        string absOut = Path.GetFullPath(outPath);
        if (string.Equals(absArch, absOut, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("产物路径不得与建筑图相同（禁止写回原图）");
        if (!File.Exists(absArch)) throw new FileNotFoundException("建筑图不存在", absArch);
        var runtime = runtimeFactory();
        try
        {
            runtime.Open(absArch);
            var layers = runtime.ReadBaseLayers();
            var edits = layers.Select(l => new BaseLayerEdit(l.Name, BaseRuleMatcher.Decide(rules, l.Name).Action)).ToList();
            runtime.ApplyBaseLayerEdits(edits);
            runtime.SaveAs(absOut);
            runtime.Close(false);   // SaveAs 已落产物；Close(false) 保证原图不保存
            return new BaseBindResult(true, outPath, Array.Empty<string>(), null);
        }
        catch (Exception ex) when (ex is not InvalidOperationException and not FileNotFoundException)
        {
            try { runtime.Close(false); } catch { /* 降级路径 best-effort 关文档；不 quit 他方实例 */ }
            return new BaseBindResult(false, outPath, Array.Empty<string>(), $"{ex.GetType().Name}: {ex.Message}");
        }
        finally { runtime.Dispose(); }
    }
}
```

`ICadRuntime.cs` 末尾（类内，方法组）追加：

```csharp
    /// <summary>底图化（--bind）：读当前已打开文档的全部图层状态。不支持→响亮拒绝（默认实现）。</summary>
    IReadOnlyList<BaseLayerState> ReadBaseLayers() =>
        throw new CadRuntimeException("运行时不支持底图化图层读取（base read-layers）");

    /// <summary>底图化（--bind）：按动作改图层（Gray=color 8；Hide=8+关+冻结+不打印；Drop=真删）。不支持→响亮拒绝（默认实现）。</summary>
    void ApplyBaseLayerEdits(IReadOnlyList<BaseLayerEdit> edits) =>
        throw new CadRuntimeException("运行时不支持底图化图层修改（base apply-layer-edits）");
```

（`ICadRuntime.cs` 顶部加 `using CadAgent.Core;` 以见 `BaseLayerState`/`BaseLayerEdit`/`BaseAction`。）

`AcadRuntime.cs` 实现（属性名以 Step 1 探测为准；语义不动）：

```csharp
    public IReadOnlyList<BaseLayerState> ReadBaseLayers() => Run(() =>
    {
        if (_doc == null) throw new CadRuntimeException("无打开的图纸");
        int n = RetryBusy(() => (int)_doc.Layers.Count);
        var list = new List<BaseLayerState>(n);
        for (int i = 0; i < n; i++)
        {
            dynamic l = RetryBusy<object?>(() => _doc.Layers.Item(i))!;
            list.Add(new BaseLayerState((string)l.Name, (int)l.Color,
                (bool)l.LayerOn, (bool)l.Freeze, (bool)l.Plot));   // Plot 属性名以探测为准
        }
        return list;
    });

    public void ApplyBaseLayerEdits(IReadOnlyList<BaseLayerEdit> edits) => Run(() =>
    {
        if (_doc == null) throw new CadRuntimeException("无打开的图纸");
        foreach (var e in edits)
        {
            dynamic l = RetryBusy<object?>(() => _doc.Layers.Item(e.Name))!;
            switch (e.Action)
            {
                case BaseAction.Gray:
                    RetryBusy(() => { l.Color = 8; });
                    break;
                case BaseAction.Hide:
                    RetryBusy(() => { l.Color = 8; });
                    RetryBusy(() => { l.LayerOn = false; });
                    RetryBusy(() => { l.Freeze = true; });
                    RetryBusy(() => { l.Plot = false; });   // 属性名以探测为准
                    break;
                case BaseAction.Drop:
                    RetryBusy(() => { l.Delete(); });
                    break;
            }
        }
    });
```

- [ ] **Step 5: CLI `--bind` 接入（`BasePrepare` 顶部）**

在 `BasePrepare` 的规则加载之后、引用式构建之前插入（替换 Task 3 的 `--bind 由 Task 5 接入` 占位）：

```csharp
        string mode = "ref";
        string? degradedFromBind = null;
        if (args.Contains("--bind"))
        {
            var bound = BaseBindRunner.TryBind(() => CreateRuntimeInstance("acad"), arch, outPath, rules);
            if (bound.Bound)
            {
                using (var audit = OpenAudit(agentDir))
                {
                    var op = (IdentityOverride ?? Identity(agentDir)).Current;
                    audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session, "base", "base-bound", Path.GetFileName(outPath),
                        JsonSerializer.Serialize(new { xref = xrefName, mode = "bind" }), "", "", "", ""));
                }
                var bindReport = new { mode = "bind", outputFile = Path.GetFileName(outPath), warnings };
                if (reportPath is not null) WriteJsonReport(reportPath, bindReport);
                stdout.WriteLine(JsonSerializer.Serialize(new { outFile = Path.GetFileName(outPath), mode = "bind", warnings }, SemanticJsonOpts));
                return 0;
            }
            degradedFromBind = bound.DegradedReason;
            warnings.Add("bind degraded to ref: " + degradedFromBind);
            try
            {
                using var audit = OpenAudit(agentDir);
                var op = (IdentityOverride ?? Identity(agentDir)).Current;
                audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session, "base", "base-bind-failed", Path.GetFileName(outPath),
                    JsonSerializer.Serialize(new { reason = degradedFromBind }), "", "", "", ""));
            }
            catch { /* 审计失败不阻断降级 */ }
        }
```

并在引用式报告对象里加 `degradedFromBind` 字段（`mode` 仍为 `"ref"`，报告注明降级原因）。

- [ ] **Step 6: 真机 live 用例（`tests/CadAgent.Adapters.Acad.Tests/BaseBindLiveTests.cs`）**

```csharp
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Adapters.Acad;   // namespace 见 AcadRuntime.cs:10
using CSMath;
using Xunit;
using Xunit.SkippableFact;      // 既有 AssemblInfo/using 以同目录 live 测试为准

/// <summary>--bind 真机：合成建筑图 → TryBind → 原图不变、产物自包含且图层按动作改。四道守卫照 AcadBridgeLiveTests.cs:9-28。</summary>
[Trait("Category", "RequiresAutoCAD")]
public class BaseBindLiveTests
{
    [SkippableFact]
    public void Bind_RealAutoCad_EditsLayers_SavesCopy_LeavesArchUntouched()
    {
        Skip.IfNot(AcadProbe.Probe().Available, AcadProbe.Probe().Reason ?? "AutoCAD 不可用");
        string dir = Path.Combine(Path.GetTempPath(), $"base-bind-live-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string arch = Path.Combine(dir, "建筑合成.dwg");
        string host = Path.Combine(dir, "底图绑定.dwg");
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        doc.Layers.Add(new Layer("A-WALL") { Color = new Color(2) });
        doc.Layers.Add(new Layer("A-ANNO-TEXT") { Color = new Color(3) });
        doc.Layers.Add(new Layer("A-DETAIL") { Color = new Color(5) });
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0) });
        using (var fs = File.Create(arch)) new DwgWriter(fs, doc).Write();
        string shaBefore = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch)));
        var rules = BaseRuleLoader.LoadYaml("version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-ANNO-*\"\n    action: hide\n  - pattern: \"A-DETAIL\"\n    action: drop\n");
        try
        {
            var r = BaseBindRunner.TryBind(() => new AcadRuntime(), arch, host, rules);
            Assert.True(r.Bound, r.DegradedReason);
            string shaAfter = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch)));
            Assert.Equal(shaBefore, shaAfter);                              // 原图未变
            var back = new DwgReader(host).Read();
            var wall = back.Layers.Single(l => l.Name == "A-WALL");
            Assert.Equal(8, wall.Color.Index);
            var anno = back.Layers.Single(l => l.Name == "A-ANNO-TEXT");
            Assert.False(anno.IsOn); Assert.False(anno.PlotFlag); Assert.True((anno.Flags & LayerFlags.Frozen) != 0);
            Assert.DoesNotContain(back.Layers, l => l.Name == "A-DETAIL");  // 真删
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
```

（`AcadProbe` 的具体守卫入口名以 `AcadBridgeLiveTests.cs:9-28` 实际写法为准适配；若 `AcadRuntime` 由本测试自启，其 Dispose 只释放自启实例、不碰他方会话——以 `AcadRuntime.cs` 既有 ownership 纪律为准。）

- [ ] **Step 7: 运行确认绿**

Run: `dotnet test tests/CadAgent.Core.Tests --filter "FullyQualifiedName~BaseBindRunnerTests" -v q`（3/3）
Run: `dotnet test tests/CadAgent.Adapters.Acad.Tests --filter "FullyQualifiedName~BaseBindLiveTests" -v q`（真机：Passed 或显式 Skip 如实）
Run: `dotnet test tests/CadAgent.Cli.Tests --filter "FullyQualifiedName~Base" -v q`（既有用例不回归）

- [ ] **Step 8: Commit**

```bash
git add src/CadAgent.Core/Base/BaseBind.cs src/CadAgent.Core/Cad/ICadRuntime.cs src/CadAgent.Adapters.Acad/AcadRuntime.cs src/CadAgent.Cli/CommandRouter.Base.cs tests/CadAgent.Core.Tests/BaseBindRunnerTests.cs tests/CadAgent.Adapters.Acad.Tests/BaseBindLiveTests.cs
git commit -m "feat(base): 真机自包含 --bind（Adapters.Acad 图层读改+失败降级引用式+live 门控用例）"
```

---

### Task 6: 三对样本实跑 + 协议/回填 + 全量门禁

**Files:**
- Create: `docs/verification/base-drawing-protocol.md`
- Modify: `docs/superpowers/specs/2026-12-16-base-drawing-design.md`（§7 回填实测）

**Interfaces:**
- Consumes: CLI `base prepare/verify`（T3/T4）、`--bind`（T5）、内置默认规则表（T2）、样本（`D:\...\测试图纸\@新都高堆公交场站-用于agent实验20261211`，不入 git）

- [ ] **Step 1: 三对样本 prepare + verify 实跑**

```bash
S="D:\work files\斯拉克文件\测试图纸\@新都高堆公交场站-用于agent实验20261211"
O="outputs/base-acceptance"
dotnet run --project src/CadAgent.Cli -- base prepare "$S\建筑图纸\20241031-建筑-公交停车楼-平面图_t8.dwg" --out "$O\host-parking.dwg" --report "$O\host-parking.prepare.json"
dotnet run --project src/CadAgent.Cli -- base verify "$O\host-parking.dwg" --arch "$S\建筑图纸\20241031-建筑-公交停车楼-平面图_t8.dwg" --against "$S\电气图纸\公交停车楼电气平面图20241216.dwg" --report "$O\host-parking.verify.json"
# 同法跑 低碳中心 与 总平面 两对（host-lowcarbon / host-siteplan）
```

预期：每对 prepare exit 0；verify 五项判据读数入报告（C3 差异如实记录——样本是绑定式真删，我们是引用式，差异属预期，不设门禁）。

- [ ] **Step 2: `--bind` 真机一次（需授权会话）**

```bash
dotnet run --project src/CadAgent.Cli -- base prepare "$S\建筑图纸\20241031-建筑-公交停车楼-平面图_t8.dwg" --out "$O\host-parking-bound.dwg" --bind --report "$O\host-parking-bound.prepare.json"
```

预期：`mode: bind`；原图 SHA-256 前后一致（记录进协议）；无 AutoCAD 环境时降级引用式并在报告标 `bind degraded`（如实记录）。

- [ ] **Step 3: 写协议 `docs/verification/base-drawing-protocol.md`**

逐格回填（数字取自 Step 1/2 的实测 JSON，禁止编造）：

```markdown
# 底图化协议（对拍验收 + 披露）

## 1. 样本对拍（引用式，3 对）
| 对 | 建筑图层 | 覆盖条目 C1 | 保留层灰 C2 | 隐藏集合一致 C3 | 单 INSERT C4 | XREF 有效 C5 | 差异摘要 |
|---|---|---|---|---|---|---|---|
（逐对填入实测读数；C3 差异逐层列类型：sample=hidden ours=gray / sample=gray ours=hidden）

## 2. 真机 --bind（一次）
- 结果：<Bound / 降级+原因>；原图 SHA-256：<before == after ?>;
- 不打印（PlotFlag）验证状态：<已验证 / 未验证（COM 属性名探测结果）>。

## 3. 规则表
- 内置默认来源：base derive-rules 由 3 对样本反推（层数、drop/hide/gray 计数）；
- 已知偏差：样本保留但非灰的层归 gray（Warnings 已列）；样本绑定式真删 vs 引用式 hide 的语义差异已披露。

## 4. 未执行/未验证项
- 不打印（若未验证）；
- ②建筑信息读出（天正几何不进实体流，未开始）；③规范入库（CHM 工具缺口，未开始）；
- 跨项目泛化未验证（样本仅 3 对）。
```

- [ ] **Step 4: spec §7 回填 + 脱敏两查 + 全量门禁**

改 spec §7 各条为实测结论。Run（前台）：

```bash
grep -rnE '[A-Za-z]:[\\/]' docs/verification/base-drawing-protocol.md docs/superpowers/specs/2026-12-16-base-drawing-design.md   # 应无命中（样本路径用文件名表述）
grep -rn "$(hostname)" docs/verification/base-drawing-protocol.md docs/superpowers/specs/2026-12-16-base-drawing-design.md      # 应无命中
dotnet build CadAgent.sln --nologo -v q
dotnet test CadAgent.sln --no-build --nologo -v q --filter "FullyQualifiedName!~Zwcad"
```

预期：0 失败，通过数 ≥ 3451（新用例只增不减）；两查干净。

- [ ] **Step 5: Commit**

```bash
git add docs/verification/base-drawing-protocol.md docs/superpowers/specs/2026-12-16-base-drawing-design.md
git commit -m "docs(base): 底图化对拍协议与 spec 回填（三对样本+真机 bind）"
```

---

## 自审记录（计划完成时）

- **Spec 覆盖**：D5-1→T3（引用式）+ T5（`--bind`）；D5-2→T2（derive+内置表）+ T1（三层合并）；D5-3→T1（匹配/默认 gray）+ T3（drop 降级 hide）；D5-4→T4（5 判据+差异）；D5-5→T5（Adapters.Acad + 降级）；D5-6→T6 范围只做①。不变量 1→T3/T4（AC1027/禁 DXF/回读校验）；2→T3（未解析 XREF）；3→T3/T5；4→T3/T5（禁止写回原图 + live 原图 SHA）；5→T5；6→T1（fail-safe）；7→T3/T4（报告只给文件名）；8→T4/T6。
- **类型一致性**：`BaseAction/BaseLayerRule/BaseRuleSet/BaseActionDecision`（T1）在 T2/T3/T4/T5 同名引用；`BasePlanItem/BasePrepareResult`（T3）在 T4/T5 复用；`BaseLayerState/BaseLayerEdit/BaseBindResult`（T5）在 ICadRuntime 扩展与 CLI 同名。
- **已知实施期变数（规则已给，非占位）**：COM Layer 属性名（Step 5-1 探测后适配，语义不动）；`AcadProbe` 守卫入口名（照既有 live 测试适配）；`ICadRuntime` fake 的其余抽象成员（照既有 fake 补 stub）；`rules/base-default.yaml` 的逐层清单由 derive 工具在真实样本上产出（数据产物，非手写）。
