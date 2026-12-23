using System.Text.RegularExpressions;
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Data.ArchInfo;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Relations;

/// <summary>视觉 label-attach 过信后的标注提示（R-8）：按块名挂到同块名构件。</summary>
public sealed record RelationLabelHint(string BlockName, string Text);

public sealed record RelationInput(
    SemanticOverlay Overlay,
    IReadOnlyList<WalkedEntity> Walked,
    ArchFacts? ArchInfo,
    RelationRuleSet Rules,
    string DrawingName,
    IReadOnlyDictionary<string, string> SourceHashes,
    IReadOnlyList<SemanticAnnotation>? ExtraAnnotations = null,
    IReadOnlyList<RelationLabelHint>? LabelHints = null);

/// <summary>
/// 构件关系面确定性提取（spec §5）：构件种子→系统→房间→楼层 三类边 + 歧义 + 残差 + arch-info 对账。
/// 纯数据（无 IO/无 LLM）；同输入同输出（排序：SheetId Ordinal → Handle Ordinal）。
/// </summary>
public static class RelationExtractor
{
    public const int Version = 1;
    public const double LabelRadius = 1000.0;
    private static readonly Regex CodeRx = new(@"^[A-Z]{1,4}-?[0-9]+[A-Za-z]?$", RegexOptions.Compiled);

    public static RelationFacts Extract(RelationInput input)
    {
        var warnings = new List<string>();
        var comps = new List<ComponentFact>();
        var sysEdges = new List<SystemEdge>();
        var roomEdges = new List<RoomEdge>();
        var floorEdges = new List<FloorEdge>();
        var amb = new List<RelationAmbiguity>();
        var noSystem = new List<string>();
        var noRoom = new List<string>();
        var noFloor = new List<string>();

        var walkedByHandle = new Dictionary<string, WalkedEntity>(StringComparer.Ordinal);
        foreach (var w in input.Walked) walkedByHandle[w.HandlePath] = w;

        var labels = new List<(string Handle, string? SheetId, double X, double Y, string Text)>();
        foreach (var w in input.Walked)
        {
            var t = ArchText.TryGet(w.Entity);
            if (!string.IsNullOrWhiteSpace(t)) labels.Add((w.HandlePath, w.SheetId, w.WorldX, w.WorldY, t!.Trim()));
        }

        var seeds = input.Overlay.Annotations.Concat(input.ExtraAnnotations ?? Array.Empty<SemanticAnnotation>())
            .Where(a => input.Rules.ComponentClasses.Contains(a.Class))
            .GroupBy(a => (a.SheetId, a.TargetHandle))
            .Select(g => g.OrderByDescending(a => a.Confidence).ThenBy(a => a.Provenance.ToString(), StringComparer.Ordinal).First())
            .OrderBy(a => a.SheetId ?? "", StringComparer.Ordinal).ThenBy(a => a.TargetHandle, StringComparer.Ordinal)
            .ToList();

        foreach (var a in seeds)
        {
            string sheet = a.SheetId ?? "-";
            string compId = $"comp:{sheet}:{a.TargetHandle}";
            bool hasAnchor = walkedByHandle.TryGetValue(a.TargetHandle, out var w);
            double x = 0, y = 0; string? blockName = null;
            if (hasAnchor)
            {
                x = w!.WorldX; y = w.WorldY;
                if (w.Entity is Insert ins) blockName = ins.Block?.Name;
            }
            else warnings.Add($"构件缺坐标: {a.TargetHandle}");

            string? code = null, name = null;
            if (hasAnchor)
            {
                var texts = labels.Where(l => string.Equals(l.SheetId, a.SheetId, StringComparison.Ordinal))
                    .Select(l => (l, d: (l.X - x) * (l.X - x) + (l.Y - y) * (l.Y - y)))
                    .Where(t => t.d <= LabelRadius * LabelRadius)
                    .OrderBy(t => t.d).ThenBy(t => t.l.Handle, StringComparer.Ordinal)
                    .Select(t => t.l.Text).ToList();
                code = texts.FirstOrDefault(t => CodeRx.IsMatch(t));
                name = texts.FirstOrDefault(t => !CodeRx.IsMatch(t));
            }
            if (input.LabelHints is { Count: > 0 } && blockName is not null)
            {
                foreach (var h in input.LabelHints.Where(h => string.Equals(h.BlockName, blockName, StringComparison.Ordinal)))
                {
                    if (CodeRx.IsMatch(h.Text)) code = h.Text; else name = h.Text;
                }
            }

            comps.Add(new ComponentFact(compId, a.TargetHandle, a.SheetId, a.Class, name, code, x, y,
                a.Provenance, a.Confidence, a.Evidence));

            var names = new List<string> { a.Evidence };
            if (!string.IsNullOrEmpty(name)) names.Add(name!);
            if (!string.IsNullOrEmpty(blockName)) names.Add(blockName!);
            var (match, ambSystems) = RelationSystemMatcher.Match(input.Rules, code, names, a.Class);
            if (match is not null)
                sysEdges.Add(new SystemEdge($"rel-sys:{sheet}:{a.TargetHandle}", compId, match.System, match.RuleId,
                    Provenance.RuleInference, match.Confidence, $"matched:{match.RuleId}"));
            else
            {
                if (ambSystems.Count > 1)
                    amb.Add(new RelationAmbiguity("system-ambiguous", a.TargetHandle, a.SheetId,
                        "多系统并列命中: " + string.Join(",", ambSystems), $"code={code ?? ""}"));
                noSystem.Add(compId);
            }

            if (!hasAnchor) noRoom.Add(compId);
            else
            {
                var hitRooms = input.Overlay.RoomCandidates
                    .Where(r => string.Equals(r.SheetId, a.SheetId, StringComparison.Ordinal) && PointInPolygon(r.Polygon, x, y))
                    .OrderBy(r => r.Id, StringComparer.Ordinal).ToList();
                if (hitRooms.Count == 1)
                {
                    var r = hitRooms[0];
                    roomEdges.Add(new RoomEdge($"rel-room:{sheet}:{a.TargetHandle}", compId, r.Id, r.Name, r.Confirmed, 1.0,
                        $"point-in-polygon(confirmed={r.Confirmed.ToString().ToLowerInvariant()})"));
                }
                else
                {
                    if (hitRooms.Count > 1)
                        amb.Add(new RelationAmbiguity("room-overlap", a.TargetHandle, a.SheetId,
                            "落在多个房间候选内: " + string.Join(",", hitRooms.Select(r => r.Id)), ""));
                    noRoom.Add(compId);
                }
            }

            var storey = input.Overlay.Storeys.FirstOrDefault(s => string.Equals(s.SheetId, a.SheetId, StringComparison.Ordinal));
            if (storey is null || storey.Floors.Count == 0) noFloor.Add(compId);
            else
                foreach (int f in storey.Floors)
                    floorEdges.Add(new FloorEdge(
                        storey.Floors.Count == 1 ? $"rel-floor:{sheet}:{a.TargetHandle}" : $"rel-floor:{sheet}:{a.TargetHandle}:{f}",
                        compId, a.SheetId ?? "-", $"floor:{f}", f, storey.Kind, storey.Confidence, storey.Evidence));
        }

        if (input.ArchInfo is not null)
        {
            foreach (var re in roomEdges)
            {
                if (string.IsNullOrEmpty(re.RoomName)) continue;
                var arch = input.ArchInfo.Rooms.FirstOrDefault(r => string.Equals(r.Name, re.RoomName, StringComparison.Ordinal));
                if (arch is null)
                    warnings.Add($"arch-info 对账：房间 '{re.RoomName}' 未在 ArchFacts.Rooms 找到（不调和）");
                else
                {
                    var rc = input.Overlay.RoomCandidates.FirstOrDefault(c => string.Equals(c.Id, re.RoomId, StringComparison.Ordinal));
                    if (rc is not null && arch.AreaM2 is { } aa && Math.Max(aa, rc.AreaM2) > 0
                        && Math.Abs(aa - rc.AreaM2) / Math.Max(aa, rc.AreaM2) > 0.2)
                        warnings.Add($"arch-info 对账：房间 '{re.RoomName}' 面积不一致 candidate={rc.AreaM2:0.##} arch={aa:0.##}（不调和）");
                }
            }
        }

        return new RelationFacts(Version, input.DrawingName, input.SourceHashes, comps, sysEdges, roomEdges, floorEdges,
            amb, new RelationResiduals(noSystem, noRoom, noFloor), warnings);
    }

    /// <summary>点在多边形内（含边界；poly 为 [x1,y1,x2,y2,…] 平铺世界坐标）。</summary>
    public static bool PointInPolygon(IReadOnlyList<double> poly, double x, double y)
    {
        int n = poly.Count / 2;
        if (n < 3) return false;
        bool inside = false;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double xi = poly[i * 2], yi = poly[i * 2 + 1], xj = poly[j * 2], yj = poly[j * 2 + 1];
            if (OnSegment(xi, yi, xj, yj, x, y)) return true;
            if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
        }
        return inside;
    }

    private static bool OnSegment(double x1, double y1, double x2, double y2, double px, double py)
    {
        const double eps = 1e-9;
        double cross = (x2 - x1) * (py - y1) - (y2 - y1) * (px - x1);
        if (Math.Abs(cross) > eps) return false;
        return px >= Math.Min(x1, x2) - eps && px <= Math.Max(x1, x2) + eps
            && py >= Math.Min(y1, y2) - eps && py <= Math.Max(y1, y2) + eps;
    }
}
