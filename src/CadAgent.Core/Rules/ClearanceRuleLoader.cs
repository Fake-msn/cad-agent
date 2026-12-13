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
