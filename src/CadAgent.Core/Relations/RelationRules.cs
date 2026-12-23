using System.Security.Cryptography;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace CadAgent.Core;

/// <summary>系统词表条目。</summary>
/// <param name="Code">系统代码（层内唯一，合并时按 OrdinalIgnoreCase 覆盖）。</param>
/// <param name="Label">展示名；空则回退为 Code。</param>
/// <param name="Classes">类档命中（匹配档位③）。</param>
/// <param name="NameKeywords">名称关键词命中（匹配档位②）。</param>
/// <param name="CodePrefix">编号前缀命中（匹配档位①）。</param>
/// <param name="Confidence">非 null 时覆盖该系统所有匹配档位的置信（含 codePrefix）。</param>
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

/// <summary>三层来源（默认 ← <agentDir>/relations.yaml ← --rules）：同 code 覆盖、新 code 追加；返回生效哈希。
/// componentClasses 后层非空即整体替换（不并集）。</summary>
public static class RelationRuleSources
{
    public static RelationRuleSet Load(string agentDir, string? rulesPath, List<string> warnings, out string effectiveHash)
    {
        var layers = new List<string> { RelationRuleLoader.DefaultYamlText() };
        var projectPath = Path.Combine(agentDir, "relations.yaml");
        if (File.Exists(projectPath))
        {
            try { layers.Add(File.ReadAllText(projectPath)); }
            catch (Exception ex) { warnings.Add($"项目 relations.yaml 忽略: {ex.GetType().Name}"); }
        }
        if (!string.IsNullOrWhiteSpace(rulesPath))
        {
            if (File.Exists(rulesPath))
            {
                try { layers.Add(File.ReadAllText(rulesPath)); }
                catch (Exception ex) { warnings.Add($"--rules 忽略: {ex.GetType().Name}"); }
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
