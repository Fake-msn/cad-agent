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
    private static readonly Regex DeclaredRx = new(@"(?<![\dxX×.])(?<n>\d+)\s*(?<unit>个|樘|扇)?\s*$", RegexOptions.Compiled);
    /// <summary>
    /// I-3（不变量 3/5，R-M 残洞）：尾部「数字 空格 数字」= W H 尺寸对歧义——前数须独立
    /// （非 ×/x 尺寸尾巴、非小数续段），否则 "900x2100 6" 会被误判成歧义丢掉真声明数。
    /// </summary>
    private static readonly Regex DimPairTailRx = new(@"(?<![\dxX×.])\d+(?:\.\d+)?\s+\d+\s*$", RegexOptions.Compiled);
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
                if (dm.Groups["unit"].Success || !DimPairTailRx.IsMatch(rest))
                {
                    declared = n;
                    rest = rest[..dm.Index].Trim();
                }
                else
                {
                    // I-3：无量词纯数字且尾部是 W H 空格尺寸对 → 声明数歧义不取（不造），如实披露。
                    warnings.Add($"定义行尺寸/计数歧义未取声明数: '{text}'");
                }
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
