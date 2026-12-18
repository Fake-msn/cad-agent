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
