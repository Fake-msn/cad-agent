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
    // 与 RoomCandidateFlags.AreaMismatch「偏差>20% 只披露」同口径。
    private const double AreaMismatchTolerance = 0.2;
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
        // NoFloor 幅面聚合披露（spec §5.4）：SheetId + StoreyRecord 存在但 Floors 空（=楼层未解析）。
        var noFloorSheets = new List<(string? SheetId, bool StoreyUnparsed)>();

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
                // Rejected=true 是人工裁定「非房间」（RoomCandidate 注释）：事实断言层不得把已驳回候选硬塞为 RoomEdge。
                var hitRooms = input.Overlay.RoomCandidates
                    .Where(r => !r.Rejected && string.Equals(r.SheetId, a.SheetId, StringComparison.Ordinal) && PointInPolygon(r.Polygon, x, y))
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
            if (storey is null || storey.Floors.Count == 0)
            {
                noFloor.Add(compId);
                noFloorSheets.Add((a.SheetId, storey is not null));
            }
            else
                // Distinct：防重复楼号产生重复 FloorEdge FactId。
                foreach (int f in storey.Floors.Distinct())
                    floorEdges.Add(new FloorEdge(
                        storey.Floors.Count == 1 ? $"rel-floor:{sheet}:{a.TargetHandle}" : $"rel-floor:{sheet}:{a.TargetHandle}:{f}",
                        compId, a.SheetId ?? "-", $"floor:{f}", f, storey.Kind, storey.Confidence, storey.Evidence));
        }

        // spec §5.4 披露：NoFloor 按幅面聚合一条 warning（指引先 semantic storeys）；
        // 同幅面 StoreyRecord 存在但 Floors 空=楼层未解析。幅面按 Ordinal 排序保证同输入同输出。
        foreach (var g in noFloorSheets.GroupBy(t => t.SheetId, StringComparer.Ordinal)
                     .OrderBy(g => g.Key ?? "", StringComparer.Ordinal))
        {
            string disp = g.Key ?? "-";
            int n = g.Count();
            warnings.Add(g.First().StoreyUnparsed
                ? $"幅面 {disp} 楼层未解析（NoFloor {n} 个构件），指引先 semantic storeys"
                : $"幅面 {disp} 无楼层归属（NoFloor {n} 个构件），指引先 semantic storeys");
        }

        if (input.ArchInfo is not null)
        {
            foreach (var re in roomEdges)
            {
                if (string.IsNullOrEmpty(re.RoomName)) continue;
                var rc = input.Overlay.RoomCandidates.FirstOrDefault(c => string.Equals(c.Id, re.RoomId, StringComparison.Ordinal));
                // 对账首配 Name + SheetId（SheetId 取该 RoomEdge 对应 RoomCandidate）：防跨层同名误报；
                // rc 缺失（找不到候选）时退回仅按名匹配（MatchArchRoom，行为与原内联三元一致）。
                var arch = MatchArchRoom(input.ArchInfo.Rooms, re.RoomName, rc);
                if (arch is null)
                    warnings.Add($"arch-info 对账：房间 '{re.RoomName}' 未在 ArchFacts.Rooms 找到（不调和）");
                else if (rc is not null && arch.AreaM2 is { } aa && Math.Max(aa, rc.AreaM2) > 0
                    && Math.Abs(aa - rc.AreaM2) / Math.Max(aa, rc.AreaM2) > AreaMismatchTolerance)
                    warnings.Add(FormattableString.Invariant(
                        $"arch-info 对账：房间 '{re.RoomName}' 面积不一致 candidate={rc.AreaM2:0.##} arch={aa:0.##}（不调和）"));
            }
        }

        return new RelationFacts(Version, input.DrawingName, input.SourceHashes, comps, sysEdges, roomEdges, floorEdges,
            amb, new RelationResiduals(noSystem, noRoom, noFloor), warnings);
    }

    /// <summary>arch-info 房间对账首配：Name + SheetId（SheetId 取 RoomEdge 对应 RoomCandidate，防跨层同名误报）；
    /// rc 缺失（找不到候选）回退仅按名匹配。internal 测试缝（RelateExtractProbeForTests 先例）：
    /// rc 缺失分支经 Extract 公开面不可达（RoomEdge 必派生自 overlay 候选），供 Data.Tests 直测——
    /// 与原内联三元逐字同义，无行为改动。</summary>
    internal static RoomDetailFact? MatchArchRoom(IEnumerable<RoomDetailFact> archRooms, string roomName, RoomCandidate? rc) =>
        rc is not null
            ? archRooms.FirstOrDefault(r => string.Equals(r.Name, roomName, StringComparison.Ordinal)
                && string.Equals(r.SheetId, rc.SheetId, StringComparison.Ordinal))
            : archRooms.FirstOrDefault(r => string.Equals(r.Name, roomName, StringComparison.Ordinal));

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
        // 作用：点在多边形边上判定容差（cross 绝对比较 + 端点包围盒外扩）；量纲混合（cross 为坐标单位²、包围盒为 CAD 长度单位），仅在毫米级图纸≈近零判别；来源：工程估计（本仓局部约定，无上游地址/实测校准，未走 ScaleContext 派生量）。
        const double eps = 1e-9;
        double cross = (x2 - x1) * (py - y1) - (y2 - y1) * (px - x1);
        if (Math.Abs(cross) > eps) return false;
        return px >= Math.Min(x1, x2) - eps && px <= Math.Max(x1, x2) + eps
            && py >= Math.Min(y1, y2) - eps && py <= Math.Max(y1, y2) + eps;
    }
}
