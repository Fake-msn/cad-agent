using System.Globalization;
using System.Text.RegularExpressions;
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.ArchInfo;

public sealed record RoomDetailResult(
    IReadOnlyList<RoomDetailFact> Rooms,
    IReadOnlyList<string> UnassignedTexts,
    IReadOnlyList<string> Warnings);

/// <summary>
/// 房间深化（spec §5.2）：房名+面积文字紧邻配对优先（面积文字一对一消费，不造面积）；
/// 闭合多段线几何面积兜底；功能分类走规则关键词表；
/// 配不上对的房名与 RoomLabel 层纯数字文本进 UnassignedTexts（不猜语义，不变量 3）。
/// </summary>
public static class RoomDetailExtractor
{
    public const double MaxPairDistance = 5000.0;
    private static readonly Regex AreaRx = new(@"^(?<v>\d+(?:\.\d+)?)\s*(?<u>m2|㎡|m²)?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// 终审 Fix 2（tarch 路径专用）：面积候选必须带显式单位（m2/㎡/m²）或含小数点；
    /// 裸整数（房号嫌疑，语料 1001–1046）不算面积——防 RoomDetailFact(AreaM2=房号) 伪造精度。
    /// </summary>
    private static bool IsTarchArea(string t)
    {
        var m = AreaRx.Match(t);
        return m.Success && (m.Groups["v"].Value.Contains('.') || m.Groups["u"].Success);
    }

    /// <summary>裸整数数值（合 AreaRx 但无单位无小数点）：房号/面积未分，不参与配对。</summary>
    private static bool IsTarchBareNumeric(string t) => AreaRx.IsMatch(t) && !IsTarchArea(t);

    public static RoomDetailResult Extract(ArchInfoContext ctx)
    {
        var warnings = new List<string>();
        var unassigned = new List<string>();
        var rooms = new List<RoomDetailFact>();

        var roomLabelTexts = ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target == ArchRouteTarget.RoomLabel)
            .Select(w => (Walked: w, Text: ArchText.TryGet(w.Entity)))
            .Where(x => !string.IsNullOrWhiteSpace(x.Text))
            .ToList();

        var names = roomLabelTexts
            .Where(x => !AreaRx.IsMatch(x.Text!))
            .ToList();

        // 不变量 3「不吞」：RoomLabel 层被 AreaRx 过滤掉的纯数字文本（如房间编号「101」）
        // 不猜语义，原文进 UnassignedTexts。
        var numericLabels = roomLabelTexts
            .Where(x => AreaRx.IsMatch(x.Text!))
            .Select(x => x.Text!)
            .ToList();

        var areaTexts = ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target == ArchRouteTarget.RoomArea)
            .Select(w => (Walked: w, Text: ArchText.TryGet(w.Entity)))
            .Where(x => x.Text is not null && AreaRx.IsMatch(x.Text))
            .ToList();

        var polys = ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target == ArchRouteTarget.RoomArea
                        && w.Entity is LwPolyline { IsClosed: true })
            .Select(w => (Walked: w, Points: w.WorldPoints.ToList()))
            .Where(p => p.Points.Count >= 3)
            .ToList();

        var ordinal = 0;
        var used = new HashSet<string>();   // 已消费的面积文字句柄（一对一，不造面积）
        foreach (var (nameWalked, nameText) in names)
        {
            var (fn, electrical) = Classify(ctx.Rules, nameText!);
            // I-2（不变量 3）：面积文字配对限同幅面——跨幅面同坐标不得配对造面积。
            var nearest = areaTexts
                .Where(a => !used.Contains(a.Walked.HandlePath) && a.Walked.SheetId == nameWalked.SheetId)
                .Select(a => (a, Dist: Distance(nameWalked.WorldX, nameWalked.WorldY, a.Walked.WorldX, a.Walked.WorldY)))
                .Where(x => x.Dist <= MaxPairDistance)
                .OrderBy(x => x.Dist)
                .Select(x => x.a)
                .FirstOrDefault();

            if (nearest.Text is not null
                && double.TryParse(AreaRx.Match(nearest.Text).Groups["v"].Value,
                    NumberStyles.Float, CultureInfo.InvariantCulture, out var areaM2))
            {
                used.Add(nearest.Walked.HandlePath);
                rooms.Add(new RoomDetailFact(
                    ArchFactId.For("room", nameWalked.SheetId, nameWalked.HandlePath, ordinal++),
                    nameText, areaM2, fn, electrical, nameWalked.SheetId, nameWalked.HandlePath,
                    new ArchPoint(nameWalked.WorldX, nameWalked.WorldY), null,
                    $"房名+面积紧邻配对（距离≤{MaxPairDistance}）",
                    ArchConfidence.Rule, Provenance.LayerInference));
                continue;
            }

            // I-2（不变量 3）：多边形兜底同限同幅面——跨幅面多段线不得吞房名。
            var poly = polys.FirstOrDefault(p => p.Walked.SheetId == nameWalked.SheetId
                                                 && Contains(p.Points, nameWalked.WorldX, nameWalked.WorldY));
            if (poly.Points is not null)
            {
                rooms.Add(new RoomDetailFact(
                    ArchFactId.For("room", nameWalked.SheetId, nameWalked.HandlePath, ordinal++),
                    nameText, PolygonAreaM2(poly.Points), fn, electrical, nameWalked.SheetId, nameWalked.HandlePath,
                    new ArchPoint(nameWalked.WorldX, nameWalked.WorldY), BboxOf(poly.Points),
                    "闭合多段线几何面积兜底", ArchConfidence.Inferred, Provenance.GeometryInference));
                continue;
            }

            unassigned.Add(nameText!);
        }

        foreach (var numeric in numericLabels)
            unassigned.Add(numeric);

        // T7（R-6）：天正解码记录属性级——Kind==Space 记录内配对房名（非纯数字/非面积）与
        // 面积（IsTarchArea）。无几何定位依据：SheetId/Centroid/Bbox 一律 null（不造精度）。
        // 配对仅在无歧义（恰一房名候选+恰一面积候选）时成立；歧义/缺边不发明配对规则
        // （spec §9），条目原文进 UnassignedTexts（不吞，不变量 3）。
        // 终审 Fix 2：面积候选仅收显式单位或小数点；裸整数（房号/面积未分）不参与配对，
        // 原文进 UnassignedTexts + 警示行——不得被当面积伪造 AreaM2（语料房号 1001–1046）。
        foreach (var rec in ctx.TarchDecoded.Where(r => r.Kind == TarchEntityKind.Space))
        {
            var items = rec.TextItems.Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
            var nameItems = items.Where(t => !AreaRx.IsMatch(t)).ToList();
            var areaItems = items.Where(IsTarchArea).ToList();

            if (nameItems.Count == 1 && areaItems.Count == 1
                && double.TryParse(AreaRx.Match(areaItems[0]).Groups["v"].Value,
                    NumberStyles.Float, CultureInfo.InvariantCulture, out var areaM2))
            {
                var (fn, electrical) = Classify(ctx.Rules, nameItems[0]);
                rooms.Add(new RoomDetailFact(
                    ArchFactId.For("room", null, rec.Handle, ordinal++),
                    nameItems[0], areaM2, fn, electrical, null, rec.Handle,
                    null, null, $"tarch 解码 {rec.DxfClass}",
                    ArchConfidence.Rule, Provenance.NativeObject));
            }
            else
            {
                unassigned.AddRange(items.Where(t => !IsTarchBareNumeric(t)));
            }

            foreach (var item in items.Where(IsTarchBareNumeric))
            {
                unassigned.Add(item);
                warnings.Add($"tarch 房间数值存疑（房号/面积未分）: '{item}'（{rec.Handle}）");
            }
        }

        return new RoomDetailResult(rooms, unassigned, warnings);
    }

    private static (RoomFunction Fn, bool Electrical) Classify(ArchRuleSet rules, string name)
    {
        foreach (var k in rules.RoomKeywords)
            if (name.Contains(k.Keyword, StringComparison.OrdinalIgnoreCase))
                return (k.Function, k.ElectricalRelevant);
        return (RoomFunction.Unknown, false);
    }

    private static double Distance(double x1, double y1, double x2, double y2) =>
        Math.Sqrt((x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2));

    private static bool Contains(IReadOnlyList<(double X, double Y)> poly, double x, double y)
    {
        var inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var (xi, yi) = poly[i];
            var (xj, yj) = poly[j];
            if (yi > y != yj > y && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
        }
        return inside;
    }

    private static double PolygonAreaM2(IReadOnlyList<(double X, double Y)> poly)
    {
        double sum = 0;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            sum += (poly[j].X + poly[i].X) * (poly[j].Y - poly[i].Y);
        return Math.Abs(sum) / 2.0 / 1_000_000.0;   // mm² → m²
    }

    private static ArchBbox BboxOf(IReadOnlyList<(double X, double Y)> poly) => new(
        poly.Min(p => p.X), poly.Min(p => p.Y), poly.Max(p => p.X), poly.Max(p => p.Y));
}
