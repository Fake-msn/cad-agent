// 移植自 maiyulao-cad v11.7.0（MIT）
// rust/cadpeek_rs/src/scene_ir/mat2d.rs（build_poly_curve_segments）
// rust/crates/cad-kernel/src/curves/bulge.rs（bulge_arc / placed_bulge_arc）
// rust/crates/cad-kernel/src/curves/shallow.rs（use_chord） @ e0c34b0
// ②墙线层名规范化（R-9）与支持实体集合（R-10）为本仓库切片口径。
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Core.Cad;
using CadAgent.Core.Cad.Scene;
using CadAgent.Core.Cad.Tarch;
using CSMath;

namespace CadAgent.Data.DimAudit;

/// <summary>
/// 场景构建器：把炸开件的模型空间 ACadSharp 实体映射为审计用 <see cref="NormalizedScene"/>。
/// <list type="bullet">
/// <item>R-9：层名先经 <see cref="CanonicalLayer.Normalize"/>，命中 <see cref="ArchRouteTarget.Wall"/> /
/// <see cref="ArchRouteTarget.CurtainWall"/> 路由时采用规范化层名，否则保留原始层名。</item>
/// <item>R-10：支持 LINE / LWPOLYLINE / POLYLINE2D / ARC / CIRCLE / ELLIPSE / POINT / SOLID / 3DFACE；
/// 其余几何类型跳过并按类型名计数告警；标注/非几何实体不入场景且静默跳过。</item>
/// <item>INSERT 块展开：块内几何经仿射变换入场景，Handle 路径 <c>insertHandle:序号</c> 嵌套连接；
/// 块名栈 + 深度上限防自指环与深嵌套（T3）。</item>
/// <item>Bbox 取保守超集：含投影弧（或 CurveSegments 弧）时并入该弧的整圆/椭圆半轴外包框。</item>
/// <item>非有限坐标（NaN/∞）实体跳过并计数告警——防 NaN bbox 使 Aabb.Intersects 恒真。</item>
/// </list>
/// </summary>
public static class SceneBuilder
{
    public const string ModelSpace = "Model";

    private const double TwoPi = 2.0 * Math.PI;
    // 作用：bulge 圆弧的弦长平方退化地板；量纲：CAD 长度²；来源：移植自上游 curves/bulge.rs:51/53（`d.hypot2() < 1e-18`、placed 同值）。
    private const double BulgeMinDeltaSq = 1e-18;
    // 作用：浅弧走弦/泰勒近似的扫角阈值；量纲：弧度（|sweep| < 此值）；来源：移植自上游 curves/shallow.rs:11-12 `use_chord`（避免三角函数相消，见其 :8 注释）。
    private const double ShallowChordSweepAbs = 1e-3;

    private enum MapKind
    {
        Supported,
        Annotation,
        UnsupportedGeometry,
    }

    /// <summary>实体映射的中间几何（尚未校验有限性、尚未算 bbox）。</summary>
    private sealed record RawGeometry(
        string EType,
        IReadOnlyList<Vec2> Points,
        bool Closed,
        IReadOnlyList<PolyCurveSeg>? CurveSegments,
        ProjectedArc? ProjectedArc);

    public static (NormalizedScene Scene, IReadOnlyList<string> Warnings) Build(
        DrawingSession exploded, ArchRuleSet rules, IReadOnlyList<TchGeomRecord>? tchGeometry = null)
    {
        ArgumentNullException.ThrowIfNull(exploded);
        ArgumentNullException.ThrowIfNull(rules);

        var entities = new List<SceneEntity>();
        var skippedGeometry = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int nonFiniteCount = 0;

        foreach (Entity top in exploded.Doc.Entities)
        {
            foreach (var (e, handlePath, t) in Expand(top, top.Handle.ToString("X"), Affine.Identity, 0,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
            {
                var (kind, geo) = Map(e);
                if (kind == MapKind.Annotation) continue;
                if (kind == MapKind.UnsupportedGeometry)
                {
                    string typeName = e.GetType().Name.ToUpperInvariant();
                    skippedGeometry[typeName] = skippedGeometry.TryGetValue(typeName, out int n) ? n + 1 : 1;
                    continue;
                }

                geo = t == Affine.Identity ? geo : Transform(geo!, t);
                Aabb? bbox = ComputeBbox(geo!);
                if (bbox is null) continue; // 无任何几何点/弧（退化空实体）→ 不入场景
                if (!IsFinite(geo!, bbox.Value))
                {
                    nonFiniteCount++;
                    continue;
                }

                entities.Add(new SceneEntity
                {
                    HandleHex = handlePath,
                    EType = geo!.EType,
                    Layer = ResolveLayer(e, rules),
                    Space = ModelSpace,
                    Bbox = bbox.Value,
                    Points = geo.Points,
                    Closed = geo.Closed,
                    CurveSegments = geo.CurveSegments,
                    ProjectedArc = geo.ProjectedArc,
                    NonplotInSource = !(e.Layer?.PlotFlag ?? true),
                    OccludedByWipeout = false,
                });
            }
        }

        var warnings = new List<string>();

        // TCH 几何注入（T4-0）：解码器产物按类入场景；Space 非 null（块/图纸空间）不注入模型场景。
        int tchInjected = 0;
        if (tchGeometry is { Count: > 0 })
        {
            foreach (TchGeomRecord rec in tchGeometry)
            {
                if (rec.Space is not null) continue; // 非模型空间不注入
                int pi = 0;
                foreach (TchGeomPolyline poly in rec.Polylines)
                {
                    if (poly.Points.Count < 2) continue;
                    var pts = poly.Points.Select(p => new Vec2(p.X, p.Y)).ToArray();
                    var geo = new RawGeometry(rec.DxfClass, pts, poly.Closed, null, null);
                    Aabb? bbox = ComputeBbox(geo);
                    if (bbox is null || !IsFinite(geo, bbox.Value)) continue;
                    entities.Add(new SceneEntity
                    {
                        HandleHex = $"tch:{rec.Handle}:{pi++}",
                        EType = rec.DxfClass,
                        Layer = rec.Layer ?? "0",
                        Space = ModelSpace,
                        Bbox = bbox.Value,
                        Points = geo.Points,
                        Closed = geo.Closed,
                        CurveSegments = null,
                        ProjectedArc = null,
                        NonplotInSource = false,
                        OccludedByWipeout = false,
                    });
                    tchInjected++;
                }
            }
            if (tchInjected > 0) warnings.Add($"TCH 几何注入: {tchInjected} 条");
        }

        if (skippedGeometry.Count > 0)
        {
            warnings.Add("场景构建跳过不支持的实体类型: "
                + string.Join(", ", skippedGeometry.Select(kv => $"{kv.Key}×{kv.Value}")));
        }
        if (nonFiniteCount > 0)
            warnings.Add($"场景构建跳过非有限坐标实体: {nonFiniteCount} 个");

        return (new NormalizedScene(entities), warnings);
    }

    private const int MaxBlockDepth = 32;

    /// <summary>
    /// INSERT 块展开：先产自身，再递归产块内实体（Handle 路径 `父:序号` 嵌套连接，
    /// 仿射 t 由外向内 Compose）。块名入栈防自指/互指环，depth 上限防深嵌套。
    /// </summary>
    private static IEnumerable<(Entity Entity, string HandlePath, Affine T)> Expand(
        Entity e, string path, Affine t, int depth, HashSet<string> stack)
    {
        yield return (e, path, t);
        if (e is Insert ins && ins.Block is { } br && depth < MaxBlockDepth && stack.Add(br.Name))
        {
            Affine childT = t.Compose(Affine.InsertAffine(ins));
            int i = 0;
            foreach (Entity child in br.Entities)
            {
                foreach (var w in Expand(child, path + ":" + i, childT, depth + 1, stack))
                    yield return w;
                i++;
            }
            stack.Remove(br.Name);
        }
    }

    private static RawGeometry Transform(RawGeometry geo, Affine t)
    {
        List<PolyCurveSeg>? segs = null;
        if (geo.CurveSegments is { } cs)
        {
            segs = new List<PolyCurveSeg>(cs.Count);
            foreach (PolyCurveSeg s in cs)
            {
                switch (s)
                {
                    case PolyCurveSeg.Line l:
                        segs.Add(new PolyCurveSeg.Line(Tp(t, l.A), Tp(t, l.B))); break;
                    case PolyCurveSeg.Arc a:
                        segs.Add(new PolyCurveSeg.Arc(TransformArc(a.ProjectedArc, t))); break;
                    case PolyCurveSeg.Shallow sh:
                        segs.Add(new PolyCurveSeg.Shallow(TransformArc(sh.Arc, t), Tp(t, sh.A), Tp(t, sh.B))); break;
                }
            }
        }
        return geo with
        {
            Points = geo.Points.Select(p => Tp(t, p)).ToArray(),
            CurveSegments = segs,
            ProjectedArc = geo.ProjectedArc is { } pa ? TransformArc(pa, t) : null,
        };
    }

    private static Vec2 Tp(Affine t, Vec2 p)
    {
        var (x, y) = t.Apply(p.X, p.Y);
        return new Vec2(x, y);
    }

    /// <summary>投影弧参数化（中心+U/V 基）经仿射映射：U/V 走线性部、中心走全变换，Start/Sweep 保持。</summary>
    private static ProjectedArc TransformArc(ProjectedArc a, Affine t)
    {
        var (cx, cy) = t.Apply(a.Center.X, a.Center.Y);
        var u = new Vec2(t.A * a.U.X + t.B * a.U.Y, t.C * a.U.X + t.D * a.U.Y);
        var v = new Vec2(t.A * a.V.X + t.B * a.V.Y, t.C * a.V.X + t.D * a.V.Y);
        return new ProjectedArc(new Vec2(cx, cy), u, v, a.Start, a.Sweep);
    }

    /// <summary>R-9：规范化层名命中 Wall/CurtainWall 路由时用规范化名，否则原始名。</summary>
    private static string ResolveLayer(Entity e, ArchRuleSet rules)
    {
        string raw = e.Layer?.Name ?? "0";
        string canon = CanonicalLayer.Normalize(raw);
        var route = ArchRuleMatcher.Match(rules, canon);
        return route is not null && route.Target is ArchRouteTarget.Wall or ArchRouteTarget.CurtainWall
            ? canon
            : raw;
    }

    private static (MapKind Kind, RawGeometry? Geo) Map(Entity e)
    {
        switch (e)
        {
            case Line line:
                return (MapKind.Supported, new RawGeometry(
                    "LINE", new[] { ToVec(line.StartPoint), ToVec(line.EndPoint) }, false, null, null));

            case LwPolyline lw:
                return (MapKind.Supported, PolyGeometry(
                    "LWPOLYLINE",
                    lw.Vertices.Select(v => (new Vec2(v.Location.X, v.Location.Y), v.Bulge)).ToList(),
                    lw.IsClosed));

            case Polyline2D p2:
                return (MapKind.Supported, PolyGeometry(
                    "POLYLINE2D",
                    p2.Vertices.Select(v => (new Vec2(v.Location.X, v.Location.Y), v.Bulge)).ToList(),
                    p2.IsClosed));

            // ACadSharp: Arc : Circle —— Arc 分支必须先于 Circle。
            case Arc arc:
            {
                // ACadSharp Arc.Sweep 为 start−end（负值），按上游口径取 EndAngle−StartAngle
                // 归一到 (0, 2π] 正向扫角（start==end 视为整圆）。
                double sweep = GeometryCore.RemEuclid(arc.EndAngle - arc.StartAngle, TwoPi);
                if (sweep <= 0.0) sweep = TwoPi;
                var pa = new ProjectedArc(
                    ToVec(arc.Center), new Vec2(arc.Radius, 0), new Vec2(0, arc.Radius), arc.StartAngle, sweep);
                return (MapKind.Supported, new RawGeometry("ARC", Array.Empty<Vec2>(), false, null, pa));
            }

            case Circle circle:
            {
                var pa = new ProjectedArc(
                    ToVec(circle.Center), new Vec2(circle.Radius, 0), new Vec2(0, circle.Radius), 0, TwoPi);
                return (MapKind.Supported, new RawGeometry("CIRCLE", Array.Empty<Vec2>(), false, null, pa));
            }

            case Ellipse ellipse:
            {
                // 非均匀块缩放炸开后的弧/圆走这里作约束（u=长半轴端点相对中心，v=短半轴端点相对中心）。
                XYZ minor = ellipse.MinorAxisEndPoint;
                var u = new Vec2(ellipse.MajorAxisEndPoint.X, ellipse.MajorAxisEndPoint.Y);
                var v = new Vec2(minor.X, minor.Y);
                double sweep;
                if (ellipse.IsFullEllipse)
                {
                    sweep = TwoPi;
                }
                else
                {
                    double d = ellipse.EndParameter - ellipse.StartParameter;
                    sweep = d <= 0.0 ? d + TwoPi : d;
                }
                var pa = new ProjectedArc(ToVec(ellipse.Center), u, v, ellipse.StartParameter, sweep);
                return (MapKind.Supported, new RawGeometry("ELLIPSE", Array.Empty<Vec2>(), false, null, pa));
            }

            case Point point:
                return (MapKind.Supported, new RawGeometry(
                    "POINT", new[] { ToVec(point.Location) }, false, null, null));

            case Solid solid:
                return (MapKind.Supported, new RawGeometry(
                    "SOLID",
                    new[] { ToVec(solid.FirstCorner), ToVec(solid.SecondCorner), ToVec(solid.ThirdCorner), ToVec(solid.FourthCorner) },
                    false, null, null));

            case Face3D face:
                return (MapKind.Supported, new RawGeometry(
                    "3DFACE",
                    new[] { ToVec(face.FirstCorner), ToVec(face.SecondCorner), ToVec(face.ThirdCorner), ToVec(face.FourthCorner) },
                    false, null, null));

            default:
                return (IsAnnotationOrNonGeometric(e) ? MapKind.Annotation : MapKind.UnsupportedGeometry, null);
        }
    }

    /// <summary>标注/非几何实体：不入场景、静默跳过（不计入不支持类型告警）。</summary>
    private static bool IsAnnotationOrNonGeometric(Entity e) => e is
        TextEntity        // 含 TEXT 及 AttributeBase 子类（AttributeDefinition / AttributeEntity）
        or MText
        or Hatch
        or Dimension
        or Insert
        or Leader
        or MultiLeader
        or Tolerance
        or TableEntity
        or Viewport
        or CadWipeoutBase // 含 Wipeout / RasterImage
        or PdfUnderlay
        or Ole2Frame;

    private static RawGeometry PolyGeometry(
        string etype, IReadOnlyList<(Vec2 P, double Bulge)> verts, bool closed)
        => new(etype, verts.Select(v => v.P).ToArray(), closed, BulgeSegments(verts, closed), null);

    /// <summary>
    /// 闭合/开放 bulge 多段线的精确线段（照 mat2d.rs build_poly_curve_segments）：
    /// 仅当存在 bulge≠0 段时生成；三态 Line / Arc / Shallow。
    /// </summary>
    private static List<PolyCurveSeg>? BulgeSegments(IReadOnlyList<(Vec2 P, double Bulge)> verts, bool closed)
    {
        int n = verts.Count;
        int segCount = closed ? n : Math.Max(0, n - 1);
        if (segCount == 0) return null;

        bool anyBulge = false;
        for (int i = 0; i < segCount; i++)
        {
            if (verts[i].Bulge != 0.0) { anyBulge = true; break; }
        }
        if (!anyBulge) return null;

        var segs = new List<PolyCurveSeg>(segCount);
        for (int i = 0; i < segCount; i++)
        {
            (Vec2 p0, double b0) = verts[i];
            Vec2 p1 = verts[(i + 1) % n].P;
            if (b0 == 0.0)
            {
                // 闭合边的零长段跳过；开放边即使退化也占位（上游同口径）。
                if (!closed
                    || GeometryCore.Hyp(p1.X - p0.X, p1.Y - p0.Y)
                        > ScaleContext.SegmentZeroEps((p0.X, p0.Y), (p1.X, p1.Y)))
                {
                    segs.Add(new PolyCurveSeg.Line(p0, p1));
                }
                continue;
            }

            ProjectedArc? arc = BulgeArc(p0, p1, b0);
            if (arc is null)
            {
                if (!closed) segs.Add(new PolyCurveSeg.Line(p0, p1));
                continue;
            }

            ProjectedArc pa = arc.Value;
            segs.Add(UseChord(pa.Sweep)
                ? new PolyCurveSeg.Shallow(pa, p0, p1)
                : new PolyCurveSeg.Arc(pa));
        }
        return segs.Count == 0 ? null : segs;
    }

    /// <summary>浅弧判定（curves/shallow.rs use_chord）：仅切换数值坐标，不改变弧是否存在。</summary>
    private static bool UseChord(double sweep) => sweep != 0.0 && Math.Abs(sweep) < ShallowChordSweepAbs;

    /// <summary>bulge → 圆弧参数（curves/bulge.rs bulge_arc + placed_bulge_arc 退化判定）。</summary>
    private static ProjectedArc? BulgeArc(Vec2 p0, Vec2 p1, double bulge)
    {
        if (bulge == 0.0 || !double.IsFinite(bulge)) return null;
        double dx = p1.X - p0.X;
        double dy = p1.Y - p0.Y;
        if (dx * dx + dy * dy < BulgeMinDeltaSq) return null; // placed_bulge_arc：恒等矩阵下 placed == d
        double offset = 0.25 * (1.0 / bulge - bulge);
        var center = new Vec2(
            0.5 * (p0.X + p1.X) + (-dy) * offset,
            0.5 * (p0.Y + p1.Y) + dx * offset);
        double radius = GeometryCore.Hyp(dx, dy) * 0.25 * (Math.Abs(bulge) + 1.0 / Math.Abs(bulge));
        if (!double.IsFinite(center.X) || !double.IsFinite(center.Y) || !double.IsFinite(radius) || radius <= 0.0)
            return null;
        // 由 delta/offset 直接求 (p0 − center)，大坐标 + 浅 bulge 下保持平移不变。
        double relAx = -0.5 * dx + dy * offset;
        double relAy = -0.5 * dy - dx * offset;
        double start = Math.Atan2(relAy, relAx);
        double sweep = 4.0 * Math.Atan(bulge);
        return new ProjectedArc(center, new Vec2(radius, 0), new Vec2(0, radius), start, sweep);
    }

    /// <summary>实体保守超集 bbox；无任何几何点/弧 → null。</summary>
    private static Aabb? ComputeBbox(RawGeometry geo)
    {
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        bool any = false;

        void AddPoint(Vec2 p)
        {
            any = true;
            minX = Math.Min(minX, p.X);
            minY = Math.Min(minY, p.Y);
            maxX = Math.Max(maxX, p.X);
            maxY = Math.Max(maxY, p.Y);
        }

        void AddBox(Aabb b)
        {
            any = true;
            minX = Math.Min(minX, b.MinX);
            minY = Math.Min(minY, b.MinY);
            maxX = Math.Max(maxX, b.MaxX);
            maxY = Math.Max(maxY, b.MaxY);
        }

        foreach (Vec2 p in geo.Points) AddPoint(p);
        if (geo.ProjectedArc is { } pa) AddBox(ArcEnclosure(pa));
        if (geo.CurveSegments is { } segs)
        {
            foreach (PolyCurveSeg seg in segs)
            {
                switch (seg)
                {
                    case PolyCurveSeg.Line l:
                        AddPoint(l.A);
                        AddPoint(l.B);
                        break;
                    case PolyCurveSeg.Arc a:
                        AddBox(ArcEnclosure(a.ProjectedArc));
                        break;
                    case PolyCurveSeg.Shallow s:
                        AddBox(ArcEnclosure(s.Arc));
                        AddPoint(s.A);
                        AddPoint(s.B);
                        break;
                }
            }
        }
        return any ? new Aabb(minX, minY, maxX, maxY) : null;
    }

    /// <summary>
    /// 投影弧的保守外接框：半宽/半高取 (|u|,|v|) 轴的欧氏合（对任意旋转/剪切轴均为安全超集），
    /// 圆（u=(r,0), v=(0,r)）退化为 center±r 整圆外接框。
    /// </summary>
    private static Aabb ArcEnclosure(ProjectedArc a)
    {
        double hx = GeometryCore.Hyp(a.U.X, a.V.X);
        double hy = GeometryCore.Hyp(a.U.Y, a.V.Y);
        return new Aabb(a.Center.X - hx, a.Center.Y - hy, a.Center.X + hx, a.Center.Y + hy);
    }

    /// <summary>坐标有限性守卫（T3 审查）：NaN/∞ 实体的 bbox 会使 Aabb.Intersects 恒真，必须整条跳过。</summary>
    private static bool IsFinite(RawGeometry geo, Aabb bbox)
    {
        if (!double.IsFinite(bbox.MinX) || !double.IsFinite(bbox.MinY)
            || !double.IsFinite(bbox.MaxX) || !double.IsFinite(bbox.MaxY))
            return false;
        foreach (Vec2 p in geo.Points)
        {
            if (!IsFinite(p)) return false;
        }
        if (geo.ProjectedArc is { } pa && !IsFinite(pa)) return false;
        if (geo.CurveSegments is { } segs)
        {
            foreach (PolyCurveSeg seg in segs)
            {
                switch (seg)
                {
                    case PolyCurveSeg.Line l:
                        if (!IsFinite(l.A) || !IsFinite(l.B)) return false;
                        break;
                    case PolyCurveSeg.Arc a:
                        if (!IsFinite(a.ProjectedArc)) return false;
                        break;
                    case PolyCurveSeg.Shallow s:
                        if (!IsFinite(s.Arc) || !IsFinite(s.A) || !IsFinite(s.B)) return false;
                        break;
                }
            }
        }
        return true;
    }

    private static bool IsFinite(Vec2 v) => double.IsFinite(v.X) && double.IsFinite(v.Y);

    private static bool IsFinite(ProjectedArc a) =>
        IsFinite(a.Center) && IsFinite(a.U) && IsFinite(a.V)
        && double.IsFinite(a.Start) && double.IsFinite(a.Sweep);

    private static Vec2 ToVec(XYZ p) => new(p.X, p.Y);
}
