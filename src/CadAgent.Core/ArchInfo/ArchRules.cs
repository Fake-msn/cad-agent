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
        if (!string.IsNullOrWhiteSpace(rulesPath))
        {
            if (File.Exists(rulesPath))
            {
                try { sets.Add(ArchRuleLoader.LoadYaml(File.ReadAllText(rulesPath))); }
                catch (InvalidRuleException ex) { warnings.Add($"--rules 忽略: {ex.Message}"); }
            }
            else
            {
                // 显式传入但不存在：不静默（脱敏只报文件名），仍回退默认表
                warnings.Add($"--rules 文件不存在，已忽略: {Path.GetFileName(rulesPath)}");
            }
        }
        return ArchRuleSet.Merge(sets.Reverse<ArchRuleSet>());
    }
}
