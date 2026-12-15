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
        public List<RuleDto?>? Rules { get; set; }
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
        foreach (var r in dto.Rules ?? new List<RuleDto?>())
        {
            if (r is null)
                throw new InvalidRuleException("rules[] 项不可为 null");
            if (string.IsNullOrWhiteSpace(r.Pattern))
                throw new InvalidRuleException("rules[].pattern 不能为空");
            // TryParse 会把数字/逗号列表解析为数值（"3"→3 越界；"gray, hide"→0|1=1 恰好是 Hide）——
            // IsDefined 否决越界值，名字回环再否决非字面名（逗号列表/数字串），只接受 gray/hide/drop。
            if (!Enum.TryParse<BaseAction>(r.Action, ignoreCase: true, out var act) || !Enum.IsDefined(act)
                || !string.Equals(act.ToString(), r.Action, StringComparison.OrdinalIgnoreCase))
                throw new InvalidRuleException($"rules[].action 非法 '{r.Action}'（只支持 gray/hide/drop）");
            bool isGlob = r.Pattern.Contains('*') || r.Pattern.Contains('?');
            rules.Add(new BaseLayerRule(r.Pattern!, act, isGlob));
        }
        return new BaseRuleSet(rules);
    }

    public static BaseRuleSet LoadFile(string path) => LoadYaml(File.ReadAllText(path));

    /// <summary>测试缝（Task 2）：非 null 时 LoadDefault() 用其返回的 YAML 文本替代嵌入资源。
    /// 仅供 Core.Tests 注入坏内置以覆盖 fail-safe 分支；生产代码不设置，行为不变。</summary>
    internal static Func<string>? DefaultYamlSourceForTests;

    /// <summary>内置默认：嵌入资源 cadagent.base.default.yaml（缺失即 InvalidRuleException，不静默空）。</summary>
    public static BaseRuleSet LoadDefault()
    {
        var testSource = DefaultYamlSourceForTests;
        if (testSource is not null) return LoadYaml(testSource());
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
