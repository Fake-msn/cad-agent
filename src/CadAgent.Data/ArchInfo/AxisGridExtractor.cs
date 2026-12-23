using System.Globalization;
using System.Text.RegularExpressions;
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.ArchInfo;

public sealed record AxisGridResult(
    IReadOnlyList<AxisFact> Axes,
    IReadOnlyList<string> AmbiguousLabels,
    IReadOnlyList<string> Warnings);

/// <summary>
/// 轴网（spec §5.3）：轴线按方向+位置聚类；轴号吸附最近轴线端；轴距=相邻轴间距；
/// PUB_DIM 标注文字互核（有证据=0.95，无=0.5）；同轴多号进 AmbiguousLabels 绝不猜（不变量 3）。
/// </summary>
public static class AxisGridExtractor
{
    public const double MaxSnapDistance = 3000.0;
    public const double PositionTolerance = 1.0;
    private static readonly Regex LabelRx = new(@"^[A-Za-z0-9]{1,3}$", RegexOptions.Compiled);

    public static AxisGridResult Extract(ArchInfoContext ctx)
    {
        var ambiguous = new List<string>();
        var warnings = new List<string>();

        var labels = ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target == ArchRouteTarget.AxisLabel)
            .Select(w => (W: w, Text: ArchText.TryGet(w.Entity)))
            .Where(x => x.Text is not null && LabelRx.IsMatch(x.Text))
            .ToList();

        var dims = ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target == ArchRouteTarget.DimensionText)
            .Select(w => ArchText.TryGet(w.Entity))
            .Where(t => t is not null && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            .Select(t => (Text: t!, Value: double.Parse(t!, NumberStyles.Float, CultureInfo.InvariantCulture)))
            .ToList();

        var lines = ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target == ArchRouteTarget.AxisLine)
            .Where(w => w.Entity is Line or LwPolyline && w.WorldPoints.Count >= 2)
            .Select(w => (W: w, IsHorizontal: IsHorizontal(w), Pos: Position(w)))
            .ToList();

        var axes = new List<AxisFact>();
        var ordinal = 0;
        // I-2（不变量 3）：聚簇键=（方向, 幅面, 量化位置）——跨幅面同坐标线段不得并簇造轴距。
        foreach (var dir in lines.GroupBy(l => (l.IsHorizontal, l.W.SheetId)))
        {
            // 位置聚类：同向 + 量化位置键相同的线段归并为一条轴线（簇内取最左段为代表），
            // 轴距=聚类后相邻轴线的位置差序列（自本轴向后逐档，见测试 Spans=[6000, 6000]）。
            var ordered = dir
                .GroupBy(l => Math.Round(l.Pos / PositionTolerance))
                .Select(g => g.OrderBy(l => l.Pos).First())
                .OrderBy(l => l.Pos)
                .ToList();
            for (var i = 0; i < ordered.Count; i++)
            {
                var cur = ordered[i];
                var spans = new List<double>();
                for (var j = i + 1; j < ordered.Count; j++)
                    spans.Add(Math.Abs(ordered[j].Pos - ordered[j - 1].Pos));

                var label = SnapLabel(labels, cur.W, ambiguous);
                var evidence = spans
                    .SelectMany(s => dims.Where(d => Math.Abs(d.Value - s) <= PositionTolerance).Select(d => d.Text))
                    .Distinct(StringComparer.Ordinal)
                    .ToList();

                axes.Add(new AxisFact(
                    ArchFactId.For("axis", cur.W.SheetId, cur.W.HandlePath, ordinal++),
                    label, cur.IsHorizontal, cur.Pos, spans, cur.W.SheetId, cur.W.HandlePath, evidence,
                    evidence.Count > 0 ? ArchConfidence.Rule : ArchConfidence.Inferred,
                    Provenance.LayerInference));
            }
        }

        // T8（R-6）：天正轴号记录无坐标定位依据（TCH_DECODED 不载轴线坐标）——TextItems/Label
        // 候选逐条进 AmbiguousLabels，绝不造 AxisFact 位置（不变量 3：无几何定位依据不造位置）。
        // 候选去重沿用 SnapLabel 的 Distinct 纪律；候选先 Trim 再匹配（" A " 按 "A" 走）。
        // 终审 Fix 1：合 LabelRx 的保留 plan 逐字形状；不合的（连字符轴号 "1-A"/"1-1" 等）
        // 不得静默蒸发——走「格式未识别」兄弟句同披露（真实语料 26 条此类文本曾整体消失）。
        foreach (var rec in ctx.TarchDecoded.Where(r => r.Kind == TarchEntityKind.Axis))
        {
            var candidates = rec.TextItems
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .Select(t => t.Trim())
                .ToList();
            if (!string.IsNullOrWhiteSpace(rec.Label))
            {
                var trimmedLabel = rec.Label.Trim();
                if (!candidates.Contains(trimmedLabel))
                    candidates.Add(trimmedLabel);
            }

            foreach (var label in candidates.Distinct(StringComparer.Ordinal))
            {
                if (LabelRx.IsMatch(label))
                    ambiguous.Add($"tarch 轴号 {label}（{rec.Handle}）无法定位");
                else
                    ambiguous.Add($"tarch 轴号 {label}（{rec.Handle}）格式未识别，无法定位");
            }
        }

        return new AxisGridResult(axes, ambiguous, warnings);
    }

    private static bool IsHorizontal(WalkedEntity w)
    {
        var first = w.WorldPoints[0];
        var last = w.WorldPoints[^1];
        return Math.Abs(last.X - first.X) >= Math.Abs(last.Y - first.Y);
    }

    private static double Position(WalkedEntity w) =>
        IsHorizontal(w) ? w.WorldPoints[0].Y : w.WorldPoints[0].X;

    private static string? SnapLabel(
        IReadOnlyList<(WalkedEntity W, string? Text)> labels,
        WalkedEntity axis,
        List<string> ambiguous)
    {
        // I-2（不变量 3）：轴号吸附限同幅面——跨幅面同坐标标签不得吸附。
        var candidates = labels
            .Where(l => l.W.SheetId == axis.SheetId)
            .Select(l => (l.Text, Dist: MinDistanceToAxis(axis, l.W)))
            .Where(x => x.Dist <= MaxSnapDistance)
            .OrderBy(x => x.Dist)
            .Select(x => x.Text!)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (candidates.Count == 0) return null;
        if (candidates.Count > 1) { ambiguous.AddRange(candidates); return null; }
        return candidates[0];
    }

    private static double MinDistanceToAxis(WalkedEntity axis, WalkedEntity label)
    {
        var min = double.MaxValue;
        foreach (var p in axis.WorldPoints)
        {
            var d = Math.Sqrt((p.X - label.WorldX) * (p.X - label.WorldX) + (p.Y - label.WorldY) * (p.Y - label.WorldY));
            if (d < min) min = d;
        }
        return min;
    }
}
