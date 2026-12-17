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
        // DwgReader(IDisposable) 持有内部文件流；不 dispose 会泄漏句柄（文件锁到进程退出）。
        using var reader = new DwgReader(dwgPath);
        var doc = reader.Read();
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
