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
