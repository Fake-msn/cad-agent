using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.ArchInfo;

public sealed record EnvelopeResult(IReadOnlyList<EnvelopeFact> Items, IReadOnlyList<string> Warnings);

/// <summary>
/// 围护与垂直交通（spec §5.4）：层名路由→ArchElementKind；bbox 取世界坐标点集；
/// 共线墙段之间的缺口（GapMin..GapMax）=洞口（门洞缺口先例）。
/// </summary>
public static class EnvelopeExtractor
{
    public const double GapMin = 300.0;
    public const double GapMax = 4000.0;
    private const double CollinearTolerance = 1.0;

    private static readonly IReadOnlyDictionary<ArchRouteTarget, ArchElementKind> KindMap =
        new Dictionary<ArchRouteTarget, ArchElementKind>
        {
            [ArchRouteTarget.Wall] = ArchElementKind.Wall,
            [ArchRouteTarget.CurtainWall] = ArchElementKind.CurtainWall,
            [ArchRouteTarget.Door] = ArchElementKind.Door,
            [ArchRouteTarget.Window] = ArchElementKind.Window,
            [ArchRouteTarget.Opening] = ArchElementKind.Opening,
            [ArchRouteTarget.Column] = ArchElementKind.Column,
            [ArchRouteTarget.Stair] = ArchElementKind.Stair,
            [ArchRouteTarget.Elevator] = ArchElementKind.Elevator,
            [ArchRouteTarget.PipeWell] = ArchElementKind.PipeWell,
        };

    public static EnvelopeResult Extract(ArchInfoContext ctx)
    {
        var items = new List<EnvelopeFact>();
        var ordinal = 0;

        foreach (var w in ctx.Walked)
        {
            var route = ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer);
            if (route is null || !KindMap.TryGetValue(route.Target, out var kind)) continue;
            if (w.WorldPoints.Count == 0) continue;

            items.Add(new EnvelopeFact(
                ArchFactId.For("envelope", w.SheetId, w.HandlePath, ordinal++),
                kind, w.CanonicalLayer, w.SheetId, w.HandlePath, BboxOf(w.WorldPoints),
                $"层名路由 '{w.CanonicalLayer}' → {kind}", ArchConfidence.Rule, Provenance.LayerInference));
        }

        // T8（R-6）：天正解码记录属性级——Kind∈{Wall,Opening,Column} 进围护；Opening 记录按
        // DxfClass 分流（合类后 DOOR/WINDOW 之分保留在 DxfClass：含 DOOR→Door / 含 WINDOW→Window
        // / 否则 Opening，大小写不敏感）。无几何定位依据：SheetId/Bbox 一律 null（不造精度），
        // Layer 取 rec.Layer ?? ""。序号接续 walked 循环——置于 DetectOpenings 之前，
        // 其 ordinalStart 取当前 ordinal 且无需回写（R-L 不变量保持），单计数器无碰撞。
        foreach (var rec in ctx.TarchDecoded)
        {
            var kind = rec.Kind switch
            {
                TarchEntityKind.Wall => (ArchElementKind?)ArchElementKind.Wall,
                TarchEntityKind.Column => ArchElementKind.Column,
                TarchEntityKind.Opening => rec.DxfClass.Contains("DOOR", StringComparison.OrdinalIgnoreCase)
                    ? ArchElementKind.Door
                    : rec.DxfClass.Contains("WINDOW", StringComparison.OrdinalIgnoreCase)
                        ? ArchElementKind.Window
                        : ArchElementKind.Opening,
                _ => null,
            };
            if (kind is null) continue;

            items.Add(new EnvelopeFact(
                ArchFactId.For("envelope", null, rec.Handle, ordinal++),
                kind.Value, rec.Layer ?? "", null, rec.Handle, null,
                $"tarch 解码 {rec.DxfClass}:{rec.Label}",
                ArchConfidence.Rule, Provenance.NativeObject));
        }

        items.AddRange(DetectOpenings(ctx, ordinal));
        return new EnvelopeResult(items, Array.Empty<string>());
    }

    // R-L（控制器裁定）：迭代器不得带 ref 参数（CS1623）→ 非迭代器 List 构建、序号局部计数；
    // 调用处为 Extract 末行，无需回写序号。其余逻辑与 brief 逐字一致。
    private static List<EnvelopeFact> DetectOpenings(ArchInfoContext ctx, int ordinalStart)
    {
        var list = new List<EnvelopeFact>();
        var ordinal = ordinalStart;

        var walls = ctx.Walked
            .Where(w => ArchRuleMatcher.Match(ctx.Rules, w.CanonicalLayer)?.Target == ArchRouteTarget.Wall
                        && w.Entity is Line && w.WorldPoints.Count >= 2)
            .Select(w => (W: w, Horizontal: IsHorizontal(w), Pos: IsHorizontal(w) ? w.WorldPoints[0].Y : w.WorldPoints[0].X,
                          Start: IsHorizontal(w) ? Math.Min(w.WorldPoints[0].X, w.WorldPoints[^1].X) : Math.Min(w.WorldPoints[0].Y, w.WorldPoints[^1].Y),
                          End: IsHorizontal(w) ? Math.Max(w.WorldPoints[0].X, w.WorldPoints[^1].X) : Math.Max(w.WorldPoints[0].Y, w.WorldPoints[^1].Y)))
            .ToList();

        // I-2（不变量 3）：共线分组键含幅面——跨幅面同坐标墙段不得跨幅造缺口。
        foreach (var group in walls.GroupBy(x => (x.Horizontal, x.W.SheetId, Key: Math.Round(x.Pos / CollinearTolerance))))
        {
            var ordered = group.OrderBy(x => x.Start).ToList();
            for (var i = 0; i + 1 < ordered.Count; i++)
            {
                var gap = ordered[i + 1].Start - ordered[i].End;
                if (gap < GapMin || gap > GapMax) continue;

                var sheetId = ordered[i].W.SheetId;
                var bbox = ordered[i].Horizontal
                    ? new ArchBbox(ordered[i].End, ordered[i].Pos, ordered[i + 1].Start, ordered[i].Pos)
                    : new ArchBbox(ordered[i].Pos, ordered[i].End, ordered[i].Pos, ordered[i + 1].Start);

                list.Add(new EnvelopeFact(
                    ArchFactId.For("opening", sheetId, ordered[i].W.HandlePath, ordinal++),
                    ArchElementKind.Opening, ordered[i].W.CanonicalLayer, sheetId, ordered[i].W.HandlePath, bbox,
                    $"共线墙段缺口 {gap:F0}（{GapMin:F0}..{GapMax:F0}）",
                    ArchConfidence.Inferred, Provenance.GeometryInference));
            }
        }

        return list;
    }

    private static bool IsHorizontal(WalkedEntity w)
    {
        var first = w.WorldPoints[0];
        var last = w.WorldPoints[^1];
        return Math.Abs(last.X - first.X) >= Math.Abs(last.Y - first.Y);
    }

    private static ArchBbox BboxOf(IReadOnlyList<(double X, double Y)> pts) => new(
        pts.Min(p => p.X), pts.Min(p => p.Y), pts.Max(p => p.X), pts.Max(p => p.Y));
}
