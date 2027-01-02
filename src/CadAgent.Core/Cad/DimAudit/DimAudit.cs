// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/dim_audit.rs @ e0c34b0
//   （DirectHit/ExtHit/DirectQuery/ExtQuery 116-158；r2/round_coord 160-168；实体类型判定 170-230；
//    arc 助手 232-342；datum/ext 遍历与 min_dist_to_entity 344-488；direct 判据 490-644；
//    ext 判据 646-817；severity_rank 819-826；run_dim_geom_audit 829-851；audit_dim_anchors 853-1124；
//    ChainDim/infer_displayed_rounding_step 1126-1155；audit_dim_chains 1157-1456）
namespace CadAgent.Core.Cad.DimAudit;

using CadAgent.Core.Cad.Scene;

/// <summary>
/// 假尺寸审计引擎（零 I/O、零 ACadSharp、确定性）：锚点吸附审计
/// （上游 <c>audit_dim_anchors</c>）、链式闭合审计（上游 <c>audit_dim_chains</c>）与总入口
/// （上游 <c>run_dim_geom_audit</c>）。
/// </summary>
public static class DimAuditEngine
{
    private const double Tau = 2.0 * Math.PI;
    private const double Pi = Math.PI;

    /// <summary>稳定排序比较器（Rust <c>f64::total_cmp</c> 语义；LINQ OrderBy 稳定）。</summary>
    private sealed class TotalOrd : IComparer<double>
    {
        public static readonly TotalOrd Instance = new();
        public int Compare(double a, double b) => GeometryCore.TotalCmp(a, b);
    }

    // dim_audit.rs:123-128
    private struct DirectHit
    {
        public double EuclidDist;
        public double DeltaU;
        public int EntIdx;
    }

    // dim_audit.rs:130-136
    private struct ExtHit
    {
        public double AbsDu;
        public double DeltaU;
        public double ExtOffset;
        public int EntIdx;
    }

    // dim_audit.rs:138-145
    private sealed class DirectQuery
    {
        public required Vec2 P;
        public required Vec2 U;
        public required Vec2 N;
        public required double SearchR;
        public required double GeomEps;
        public required double MinLenSq;
    }

    // dim_audit.rs:147-158
    private sealed class ExtQuery
    {
        public required Vec2 P;
        public required Vec2 U;
        public required Vec2 N;
        public required Vec2 ExtDir;
        public required double TMin;
        public required double TMax;
        public required double MarginUBand;
        public required double GeomEps;
        public required Vec2 EnvMin;
        public required Vec2 EnvMax;
    }

    // ---------------------------------------------------------------------
    // dim_audit.rs:160-168 — r2 / round_coord
    // ---------------------------------------------------------------------

    private static double R2(double v) => GeometryCore.RoundHalfAway(v * 100.0) / 100.0;

    private static double RoundCoord(double v) => ScaleContext.RoundSig12(v);

    // ---------------------------------------------------------------------
    // dim_audit.rs:170-230 — is_non_geom_entity_type / is_polygonal_entity_type /
    //                         is_auditable_geom_entity
    // ---------------------------------------------------------------------

    private static bool IsNonGeomEntityType(string et) => et is
        "DIMENSION" or "TEXT" or "MTEXT" or "HATCH" or "LEADER" or "MULTILEADER" or "WIPEOUT"
        or "VIEWPORT" or "IMAGE" or "ATTRIB" or "ATTDEF" or "ACAD_TABLE_CELL" or "ACAD_PROXY_TEXT";

    private static bool IsPolygonalEntityType(string et) => et is
        "LINE" or "LWPOLYLINE" or "POLYLINE2D" or "POLYLINE" or "SOLID" or "3DFACE";

    /// <summary>Rust <c>str::eq_ignore_ascii_case</c>（仅 ASCII A-Z 折叠，不做 Unicode 大小写）。</summary>
    private static bool EqIgnoreAsciiCase(string a, string b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
        {
            char x = a[i];
            char y = b[i];
            if (x == y) continue;
            if (x >= 'A' && x <= 'Z') x = (char)(x + 32);
            if (y >= 'A' && y <= 'Z') y = (char)(y + 32);
            if (x != y) return false;
        }
        return true;
    }

    private static bool IsAuditableGeomEntity(SceneEntity ent, string activeSpace, Aabb? expandedBbox)
    {
        if (!EqIgnoreAsciiCase(ent.Space, activeSpace)
            || ent.OccludedByWipeout
            || ent.NonplotInSource
            || EqIgnoreAsciiCase(ent.Layer, "Defpoints")
            || IsNonGeomEntityType(ent.EType))
        {
            return false;
        }
        if (expandedBbox is Aabb eb)
        {
            if (ent.Bbox.MaxX < eb.MinX
                || ent.Bbox.MinX > eb.MaxX
                || ent.Bbox.MaxY < eb.MinY
                || ent.Bbox.MinY > eb.MaxY)
            {
                return false;
            }
        }
        if (ent.EType == "POINT")
        {
            return double.IsFinite(ent.Bbox.MinX)
                && double.IsFinite(ent.Bbox.MinY)
                && double.IsFinite(ent.Bbox.MaxX)
                && double.IsFinite(ent.Bbox.MaxY);
        }
        return ent.ProjectedArc is not null
            || ent.CurveSegments is { Count: > 0 }
            || ent.Points.Count >= 2;
    }

    // ---------------------------------------------------------------------
    // dim_audit.rs:232-342 — arc_contains_param / arc_tangent_dir / closest_point_on_arc
    // ---------------------------------------------------------------------

    private static bool ArcContainsParam(ProjectedArc arc, double t)
    {
        if (arc.Full) return true;
        double lo = arc.Start + Math.Min(arc.Sweep, 0.0);
        double span = Math.Abs(arc.Sweep);
        double dt = GeometryCore.RemEuclid(t - lo, Tau);
        return dt <= span + 1e-9 || (Tau - dt) <= 1e-9;
    }

    private static Vec2? ArcTangentDir(ProjectedArc arc, double t, double geomEps)
    {
        double s = Math.Sin(t);
        double c = Math.Cos(t);
        double tx = -arc.U.X * s + arc.V.X * c;
        double ty = -arc.U.Y * s + arc.V.Y * c;
        double len = GeometryCore.Hyp(tx, ty);
        if (!double.IsFinite(len) || len <= geomEps) return null;
        return new Vec2(tx / len, ty / len);
    }

    /// <summary>Closest point on an analytic <see cref="ProjectedArc"/> to <paramref name="p"/>,
    /// returning (dist, foot, tangent_dir)（上游 dim_audit.rs:255-342）。</summary>
    private static (double Dist, Vec2 Foot, Vec2? Dir)? ClosestPointOnArc(ProjectedArc arc, Vec2 p, double geomEps)
    {
        if (!(double.IsFinite(arc.Center.X)
            && double.IsFinite(arc.Center.Y)
            && double.IsFinite(arc.U.X)
            && double.IsFinite(arc.U.Y)
            && double.IsFinite(arc.V.X)
            && double.IsFinite(arc.V.Y)))
        {
            return null;
        }
        double span = Math.Abs(arc.Sweep);
        if (!double.IsFinite(span) || span <= 1e-12) return null;
        bool full = arc.Full;
        double lo = arc.Start + Math.Min(arc.Sweep, 0.0);
        double hi = lo + span;
        int steps = full ? 32 : Math.Clamp((int)Math.Ceiling(span / Tau * 32.0), 8, 32);

        (double D2, Vec2 Pt) EvalD2(double t)
        {
            Vec2 pt = arc.Point(t);
            double dx = pt.X - p.X;
            double dy = pt.Y - p.Y;
            return (dx * dx + dy * dy, pt);
        }

        double bestT = lo;
        (double bestD2, Vec2 bestPt) = EvalD2(lo);
        int endI = full ? steps : steps + 1;
        for (int i = 1; i < endI; i++)
        {
            double t = lo + span * (double)i / (double)steps;
            (double d2, Vec2 pt) = EvalD2(t);
            if (d2 < bestD2)
            {
                bestD2 = d2;
                bestT = t;
                bestPt = pt;
            }
        }

        // Safeguarded Newton refinement on f(t) = 0.5 * |P(t) - p|^2
        for (int iter = 0; iter < 5; iter++)
        {
            double s = Math.Sin(bestT);
            double c = Math.Cos(bestT);
            double rx = bestPt.X - p.X;
            double ry = bestPt.Y - p.Y;
            double dpx = -arc.U.X * s + arc.V.X * c;
            double dpy = -arc.U.Y * s + arc.V.Y * c;
            double ddpx = -arc.U.X * c - arc.V.X * s;
            double ddpy = -arc.U.Y * c - arc.V.Y * s;
            double grad = rx * dpx + ry * dpy;
            double hess = dpx * dpx + dpy * dpy + rx * ddpx + ry * ddpy;
            double scaleSq = Math.Max(dpx * dpx + dpy * dpy, geomEps * geomEps);
            if (!double.IsFinite(grad) || !double.IsFinite(hess) || hess <= scaleSq * 1e-12) break;
            double step = Math.Clamp(grad / hess, -0.5, 0.5);
            if (Math.Abs(step) <= 1e-12) break;
            double candT = full ? bestT - step : Math.Clamp(bestT - step, lo, hi);
            (double candD2, Vec2 candPt) = EvalD2(candT);
            if (candD2 < bestD2)
            {
                bestD2 = candD2;
                bestT = candT;
                bestPt = candPt;
            }
            else
            {
                break;
            }
        }

        if (!double.IsFinite(bestD2)) return null;
        Vec2? dir = ArcTangentDir(arc, bestT, geomEps);
        return (Math.Sqrt(bestD2), bestPt, dir);
    }

    // ---------------------------------------------------------------------
    // dim_audit.rs:344-392 — visit_arc_datum_points
    // ---------------------------------------------------------------------

    /// <summary>Emit analytic datum points of a <see cref="ProjectedArc"/>: optional center, open
    /// endpoints, and exact tangent/quadrant extremes along <paramref name="u"/> and <paramref name="n"/>.</summary>
    private static void VisitArcDatumPoints(
        ProjectedArc arc, bool includeCenter, Vec2 u, Vec2 n, double geomEps, Action<Vec2> f)
    {
        if (!(double.IsFinite(arc.Center.X)
            && double.IsFinite(arc.Center.Y)
            && double.IsFinite(arc.U.X)
            && double.IsFinite(arc.U.Y)
            && double.IsFinite(arc.V.X)
            && double.IsFinite(arc.V.Y)))
        {
            return;
        }
        if (includeCenter)
        {
            f(new Vec2(arc.Center.X, arc.Center.Y));
        }
        if (!arc.Full)
        {
            Vec2 p0 = arc.Point(arc.Start);
            Vec2 p1 = arc.Point(arc.Start + arc.Sweep);
            if (double.IsFinite(p0.X) && double.IsFinite(p0.Y))
            {
                f(new Vec2(p0.X, p0.Y));
            }
            if (double.IsFinite(p1.X) && double.IsFinite(p1.Y))
            {
                f(new Vec2(p1.X, p1.Y));
            }
        }
        foreach (Vec2 axis in new[] { u, n })
        {
            double a = arc.U.X * axis.X + arc.U.Y * axis.Y;
            double b = arc.V.X * axis.X + arc.V.Y * axis.Y;
            if (GeometryCore.Hyp(a, b) <= geomEps)
            {
                continue;
            }
            double tExt = Math.Atan2(b, a);
            foreach (double t in new[] { tExt, tExt + Pi })
            {
                if (ArcContainsParam(arc, t))
                {
                    Vec2 pt = arc.Point(t);
                    if (double.IsFinite(pt.X) && double.IsFinite(pt.Y))
                    {
                        f(new Vec2(pt.X, pt.Y));
                    }
                }
            }
        }
    }

    // ---------------------------------------------------------------------
    // dim_audit.rs:394-428 — visit_arc_ext_crossings
    // ---------------------------------------------------------------------

    /// <summary>Solve exact analytic intersections <c>du(t) == 0</c> between an extension ray and a
    /// <see cref="ProjectedArc"/>.</summary>
    private static void VisitArcExtCrossings(ProjectedArc arc, ExtQuery q, Action<double> f)
    {
        double au = arc.U.X * q.U.X + arc.U.Y * q.U.Y;
        double av = arc.V.X * q.U.X + arc.V.Y * q.U.Y;
        double rU = GeometryCore.Hyp(au, av);
        if (!double.IsFinite(rU) || rU <= q.GeomEps)
        {
            return;
        }
        double c0 = (arc.Center.X - q.P.X) * q.U.X + (arc.Center.Y - q.P.Y) * q.U.Y;
        double ratio = -c0 / rU;
        if (!double.IsFinite(ratio) || Math.Abs(ratio) > 1.0)
        {
            return;
        }
        double phase = Math.Atan2(av, au);
        double delta = Math.Acos(Math.Clamp(ratio, -1.0, 1.0));
        foreach (double t in new[] { phase - delta, phase + delta })
        {
            if (!ArcContainsParam(arc, t))
            {
                continue;
            }
            Vec2? dirN = ArcTangentDir(arc, t, q.GeomEps);
            if (dirN is not Vec2 dir)
            {
                continue;
            }
            if (Math.Abs(dir.X * q.U.Y - dir.Y * q.U.X) < 0.25)
            {
                continue;
            }
            Vec2 pt = arc.Point(t);
            if (!(double.IsFinite(pt.X) && double.IsFinite(pt.Y)))
            {
                continue;
            }
            double tn = (pt.X - q.P.X) * q.ExtDir.X + (pt.Y - q.P.Y) * q.ExtDir.Y;
            if (tn >= q.TMin && tn <= q.TMax)
            {
                f(tn);
            }
        }
    }

    // ---------------------------------------------------------------------
    // dim_audit.rs:430-488 — min_dist_to_entity
    // ---------------------------------------------------------------------

    /// <summary>Shortest Euclidean distance from <paramref name="p"/> to any curve/segment of
    /// <paramref name="ent"/> within <paramref name="band"/>.</summary>
    private static double MinDistToEntity(SceneEntity ent, Vec2 p, double band, double geomEps)
    {
        if (ent.EType == "POINT")
        {
            return double.PositiveInfinity;
        }
        if (ent.ProjectedArc is ProjectedArc arc)
        {
            return ClosestPointOnArc(arc, p, geomEps) is { } r ? r.Dist : double.PositiveInfinity;
        }
        double best = double.PositiveInfinity;
        void CheckSeg(Vec2 a, Vec2 b)
        {
            if (!(double.IsFinite(a.X) && double.IsFinite(a.Y) && double.IsFinite(b.X) && double.IsFinite(b.Y)))
            {
                return;
            }
            if (Math.Max(a.X, b.X) < p.X - band
                || Math.Min(a.X, b.X) > p.X + band
                || Math.Max(a.Y, b.Y) < p.Y - band
                || Math.Min(a.Y, b.Y) > p.Y + band)
            {
                return;
            }
            if (GeometryCore.Hyp(b.X - a.X, b.Y - a.Y) <= geomEps)
            {
                return;
            }
            double d = GeometryCore.DistPtSeg(p, a, b);
            if (d < best)
            {
                best = d;
            }
        }
        if (ent.CurveSegments is { } segs)
        {
            foreach (PolyCurveSeg seg in segs)
            {
                switch (seg)
                {
                    case PolyCurveSeg.Line l:
                        CheckSeg(l.A, l.B);
                        break;
                    case PolyCurveSeg.Shallow s:
                        CheckSeg(s.A, s.B);
                        break;
                    case PolyCurveSeg.Arc a:
                        if (ClosestPointOnArc(a.ProjectedArc, p, geomEps) is { } r && r.Dist < best)
                        {
                            best = r.Dist;
                        }
                        break;
                }
            }
        }
        else if (ent.Points.Count >= 2)
        {
            int nSeg = ent.Closed ? ent.Points.Count : ent.Points.Count - 1;
            for (int i = 0; i < nSeg; i++)
            {
                Vec2 a = ent.Points[i];
                Vec2 b = ent.Points[(i + 1) % ent.Points.Count];
                CheckSeg(a, b);
            }
        }
        return best;
    }

    // ---------------------------------------------------------------------
    // dim_audit.rs:490-644 — consider_direct_* / eval_entity_direct
    // ---------------------------------------------------------------------

    private static void ConsiderDirectHit(double d, double du, int entIdx, double searchR, ref DirectHit? best)
    {
        if (d > searchR)
        {
            return;
        }
        bool better = best is not DirectHit prev
            || d < prev.EuclidDist - 1e-12
            || (Math.Abs(d - prev.EuclidDist) <= 1e-12 && entIdx < prev.EntIdx);
        if (better)
        {
            best = new DirectHit { EuclidDist = d, DeltaU = du, EntIdx = entIdx };
        }
    }

    private static void ConsiderDirectPt(Vec2 pt, int entIdx, DirectQuery q, ref DirectHit? best)
    {
        if (!(double.IsFinite(pt.X) && double.IsFinite(pt.Y)))
        {
            return;
        }
        double d = GeometryCore.Hyp(pt.X - q.P.X, pt.Y - q.P.Y);
        if (d <= q.SearchR)
        {
            double du = (pt.X - q.P.X) * q.U.X + (pt.Y - q.P.Y) * q.U.Y;
            ConsiderDirectHit(d, du, entIdx, q.SearchR, ref best);
        }
    }

    private static void ConsiderDirectSeg(Vec2 a, Vec2 b, int entIdx, DirectQuery q, ref DirectHit? best)
    {
        if (!(double.IsFinite(a.X) && double.IsFinite(a.Y) && double.IsFinite(b.X) && double.IsFinite(b.Y)))
        {
            return;
        }
        if (Math.Max(a.X, b.X) < q.P.X - q.SearchR
            || Math.Min(a.X, b.X) > q.P.X + q.SearchR
            || Math.Max(a.Y, b.Y) < q.P.Y - q.SearchR
            || Math.Min(a.Y, b.Y) > q.P.Y + q.SearchR)
        {
            return;
        }
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double len = GeometryCore.Hyp(dx, dy);
        if (len <= q.GeomEps)
        {
            return;
        }
        double cross = Math.Abs((dx * q.U.Y - dy * q.U.X) / len);
        if (cross < 0.25)
        {
            return;
        }
        Vec2 foot = GeometryCore.NearestSegmentPoint(q.P, a, b, q.MinLenSq);
        double d = GeometryCore.Hyp(q.P.X - foot.X, q.P.Y - foot.Y);
        if (d <= q.SearchR)
        {
            double du = (foot.X - q.P.X) * q.U.X + (foot.Y - q.P.Y) * q.U.Y;
            ConsiderDirectHit(d, du, entIdx, q.SearchR, ref best);
        }
    }

    private static void ConsiderDirectArc(
        ProjectedArc arc, bool includeCenter, int entIdx, DirectQuery q, ref DirectHit? best)
    {
        DirectHit? bestLocal = best;
        VisitArcDatumPoints(arc, includeCenter, q.U, q.N, q.GeomEps,
            pt => ConsiderDirectPt(pt, entIdx, q, ref bestLocal));
        best = bestLocal;
        if (ClosestPointOnArc(arc, q.P, q.GeomEps) is { } r && r.Dir is Vec2 dir)
        {
            if (r.Dist <= q.SearchR && Math.Abs(dir.X * q.U.Y - dir.Y * q.U.X) >= 0.25)
            {
                double du = (r.Foot.X - q.P.X) * q.U.X + (r.Foot.Y - q.P.Y) * q.U.Y;
                ConsiderDirectHit(r.Dist, du, entIdx, q.SearchR, ref best);
            }
        }
    }

    private static void EvalEntityDirect(SceneEntity ent, int entIdx, DirectQuery q, ref DirectHit? best)
    {
        string et = ent.EType;
        if (et == "POINT")
        {
            Aabb b = ent.Bbox;
            ConsiderDirectPt(new Vec2(0.5 * (b.MinX + b.MaxX), 0.5 * (b.MinY + b.MaxY)), entIdx, q, ref best);
            return;
        }
        if (ent.ProjectedArc is ProjectedArc arc)
        {
            ConsiderDirectArc(arc, true, entIdx, q, ref best);
            return;
        }
        if (ent.CurveSegments is { } segs)
        {
            foreach (PolyCurveSeg seg in segs)
            {
                switch (seg)
                {
                    case PolyCurveSeg.Line l:
                        ConsiderDirectPt(l.A, entIdx, q, ref best);
                        ConsiderDirectPt(l.B, entIdx, q, ref best);
                        ConsiderDirectSeg(l.A, l.B, entIdx, q, ref best);
                        break;
                    case PolyCurveSeg.Shallow s:
                    {
                        ConsiderDirectPt(s.A, entIdx, q, ref best);
                        ConsiderDirectPt(s.B, entIdx, q, ref best);
                        DirectHit? bestLocal = best;
                        VisitArcDatumPoints(s.Arc, false, q.U, q.N, q.GeomEps,
                            pt => ConsiderDirectPt(pt, entIdx, q, ref bestLocal));
                        best = bestLocal;
                        ConsiderDirectSeg(s.A, s.B, entIdx, q, ref best);
                        break;
                    }
                    case PolyCurveSeg.Arc a:
                        ConsiderDirectArc(a.ProjectedArc, false, entIdx, q, ref best);
                        break;
                }
            }
            return;
        }
        if (ent.Points.Count >= 2)
        {
            if (IsPolygonalEntityType(et))
            {
                foreach (Vec2 pt in ent.Points)
                {
                    ConsiderDirectPt(pt, entIdx, q, ref best);
                }
            }
            else
            {
                ConsiderDirectPt(ent.Points[0], entIdx, q, ref best);
                ConsiderDirectPt(ent.Points[^1], entIdx, q, ref best);
            }
            int nSeg = ent.Closed ? ent.Points.Count : ent.Points.Count - 1;
            for (int i = 0; i < nSeg; i++)
            {
                Vec2 a = ent.Points[i];
                Vec2 b = ent.Points[(i + 1) % ent.Points.Count];
                ConsiderDirectSeg(a, b, entIdx, q, ref best);
            }
        }
    }

    // ---------------------------------------------------------------------
    // dim_audit.rs:646-817 — consider_ext_* / eval_entity_ext
    // ---------------------------------------------------------------------

    private static void ConsiderExtHit(double du, double tn, int entIdx, ref ExtHit? best)
    {
        double absDu = Math.Abs(du);
        bool better;
        if (best is not ExtHit prev)
        {
            better = true;
        }
        else
        {
            better = absDu < prev.AbsDu - 1e-9
                || (Math.Abs(absDu - prev.AbsDu) <= 1e-9
                    && (Math.Abs(tn) < Math.Abs(prev.ExtOffset) - 1e-9
                        || (Math.Abs(Math.Abs(tn) - Math.Abs(prev.ExtOffset)) <= 1e-9
                            && entIdx < prev.EntIdx)));
        }
        if (better)
        {
            best = new ExtHit { AbsDu = absDu, DeltaU = du, ExtOffset = tn, EntIdx = entIdx };
        }
    }

    private static void ConsiderExtPt(Vec2 pt, int entIdx, ExtQuery q, ref ExtHit? best)
    {
        if (!(double.IsFinite(pt.X) && double.IsFinite(pt.Y)))
        {
            return;
        }
        double tn = (pt.X - q.P.X) * q.ExtDir.X + (pt.Y - q.P.Y) * q.ExtDir.Y;
        if (tn < q.TMin || tn > q.TMax)
        {
            return;
        }
        double du = (pt.X - q.P.X) * q.U.X + (pt.Y - q.P.Y) * q.U.Y;
        if (Math.Abs(du) <= q.MarginUBand)
        {
            ConsiderExtHit(du, tn, entIdx, ref best);
        }
    }

    private static void ConsiderExtSeg(Vec2 a, Vec2 b, int entIdx, ExtQuery q, ref ExtHit? best)
    {
        if (!(double.IsFinite(a.X) && double.IsFinite(a.Y) && double.IsFinite(b.X) && double.IsFinite(b.Y)))
        {
            return;
        }
        if (Math.Max(a.X, b.X) < q.EnvMin.X
            || Math.Min(a.X, b.X) > q.EnvMax.X
            || Math.Max(a.Y, b.Y) < q.EnvMin.Y
            || Math.Min(a.Y, b.Y) > q.EnvMax.Y)
        {
            return;
        }
        double dx = b.X - a.X;
        double dy = b.Y - a.Y;
        double len = GeometryCore.Hyp(dx, dy);
        if (len <= q.GeomEps)
        {
            return;
        }
        double cross = Math.Abs((dx * q.U.Y - dy * q.U.X) / len);
        if (cross < 0.25)
        {
            return;
        }
        double t0 = (a.X - q.P.X) * q.ExtDir.X + (a.Y - q.P.Y) * q.ExtDir.Y;
        double t1 = (b.X - q.P.X) * q.ExtDir.X + (b.Y - q.P.Y) * q.ExtDir.Y;
        if (Math.Max(t0, t1) < q.TMin || Math.Min(t0, t1) > q.TMax)
        {
            return;
        }
        double du0 = (a.X - q.P.X) * q.U.X + (a.Y - q.P.Y) * q.U.Y;
        double du1 = (b.X - q.P.X) * q.U.X + (b.Y - q.P.Y) * q.U.Y;
        if (Math.Abs(du1 - du0) <= q.GeomEps)
        {
            double duMid = 0.5 * (du0 + du1);
            if (Math.Abs(duMid) <= q.MarginUBand)
            {
                double loT = Math.Max(Math.Min(t0, t1), q.TMin);
                double hiT = Math.Min(Math.Max(t0, t1), q.TMax);
                if (loT <= hiT)
                {
                    double tBest = Math.Abs(loT) <= Math.Abs(hiT) ? loT : hiT;
                    ConsiderExtHit(duMid, tBest, entIdx, ref best);
                }
            }
        }
        else if (du0 * du1 <= 0.0)
        {
            double frac = -du0 / (du1 - du0);
            double tz = t0 + frac * (t1 - t0);
            if (tz >= q.TMin && tz <= q.TMax)
            {
                ConsiderExtHit(0.0, tz, entIdx, ref best);
            }
        }
        else
        {
            if (t0 >= q.TMin && t0 <= q.TMax && Math.Abs(du0) <= q.MarginUBand)
            {
                ConsiderExtHit(du0, t0, entIdx, ref best);
            }
            if (t1 >= q.TMin && t1 <= q.TMax && Math.Abs(du1) <= q.MarginUBand)
            {
                ConsiderExtHit(du1, t1, entIdx, ref best);
            }
        }
    }

    private static void ConsiderExtArc(
        ProjectedArc arc, bool includeCenter, int entIdx, ExtQuery q, ref ExtHit? best)
    {
        ExtHit? bestLocal = best;
        VisitArcDatumPoints(arc, includeCenter, q.U, q.N, q.GeomEps,
            pt => ConsiderExtPt(pt, entIdx, q, ref bestLocal));
        VisitArcExtCrossings(arc, q, tn => ConsiderExtHit(0.0, tn, entIdx, ref bestLocal));
        best = bestLocal;
    }

    private static void EvalEntityExt(SceneEntity ent, int entIdx, ExtQuery q, ref ExtHit? best)
    {
        string et = ent.EType;
        if (et == "POINT")
        {
            Aabb b = ent.Bbox;
            ConsiderExtPt(new Vec2(0.5 * (b.MinX + b.MaxX), 0.5 * (b.MinY + b.MaxY)), entIdx, q, ref best);
            return;
        }
        if (ent.ProjectedArc is ProjectedArc arc)
        {
            ConsiderExtArc(arc, true, entIdx, q, ref best);
            return;
        }
        if (ent.CurveSegments is { } segs)
        {
            foreach (PolyCurveSeg seg in segs)
            {
                switch (seg)
                {
                    case PolyCurveSeg.Line l:
                        ConsiderExtPt(l.A, entIdx, q, ref best);
                        ConsiderExtPt(l.B, entIdx, q, ref best);
                        ConsiderExtSeg(l.A, l.B, entIdx, q, ref best);
                        break;
                    case PolyCurveSeg.Shallow s:
                    {
                        ConsiderExtPt(s.A, entIdx, q, ref best);
                        ConsiderExtPt(s.B, entIdx, q, ref best);
                        ExtHit? bestLocal = best;
                        VisitArcDatumPoints(s.Arc, false, q.U, q.N, q.GeomEps,
                            pt => ConsiderExtPt(pt, entIdx, q, ref bestLocal));
                        best = bestLocal;
                        ConsiderExtSeg(s.A, s.B, entIdx, q, ref best);
                        break;
                    }
                    case PolyCurveSeg.Arc a:
                        ConsiderExtArc(a.ProjectedArc, false, entIdx, q, ref best);
                        break;
                }
            }
            return;
        }
        if (ent.Points.Count >= 2)
        {
            if (IsPolygonalEntityType(et))
            {
                foreach (Vec2 pt in ent.Points)
                {
                    ConsiderExtPt(pt, entIdx, q, ref best);
                }
            }
            else
            {
                ConsiderExtPt(ent.Points[0], entIdx, q, ref best);
                ConsiderExtPt(ent.Points[^1], entIdx, q, ref best);
            }
            int nSeg = ent.Closed ? ent.Points.Count : ent.Points.Count - 1;
            for (int i = 0; i < nSeg; i++)
            {
                Vec2 a = ent.Points[i];
                Vec2 b = ent.Points[(i + 1) % ent.Points.Count];
                ConsiderExtSeg(a, b, entIdx, q, ref best);
            }
        }
    }

    // ---------------------------------------------------------------------
    // dim_audit.rs:819-826 — severity_rank
    // ---------------------------------------------------------------------

    private static int SeverityRank(DimSeverity sev) => sev switch
    {
        DimSeverity.High => 0,
        DimSeverity.Medium => 1,
        _ => 2,
    };

    // ---------------------------------------------------------------------
    // dim_audit.rs:829-851 — run_dim_geom_audit
    // ---------------------------------------------------------------------

    /// <summary>
    /// 尺度自适应假尺寸审计总入口：空尺寸集直接返回空结果，否则合并锚点吸附审计
    /// 与链式闭合审计。
    /// </summary>
    public static DimGeomAuditResult RunDimGeomAudit(
        IReadOnlyList<DimGeomRecord> dims,
        NormalizedScene scene,
        string activeSpace,
        Aabb? normBbox,
        ScaleContext scaleCtx)
    {
        if (dims.Count == 0)
        {
            return DimGeomAuditResult.Empty;
        }

        var anchorOut = AuditDimAnchors(dims, scene, activeSpace, normBbox, scaleCtx);
        var chainOut = AuditDimChains(dims, scaleCtx);

        return new DimGeomAuditResult(
            anchorOut.Anomalies,
            anchorOut.Total,
            anchorOut.Truncated,
            chainOut.Anomalies,
            chainOut.Total,
            chainOut.Truncated);
    }

    // ---------------------------------------------------------------------
    // dim_audit.rs:853-1124 — audit_dim_anchors
    // ---------------------------------------------------------------------

    /// <summary>
    /// 锚点吸附审计：检测未吸附到任何约束几何基准（顶点、解析弧极值、横交曲线）的
    /// 线性/对齐尺寸定义点（沿尺寸轴线直接吸附或延长线投影走廊皆无约束）。
    /// </summary>
    public static (IReadOnlyList<DimAnchorAnomaly> Anomalies, int Total, bool Truncated) AuditDimAnchors(
        IReadOnlyList<DimGeomRecord> dims,
        NormalizedScene scene,
        string activeSpace,
        Aabb? normBbox,
        ScaleContext scaleCtx)
    {
        double geomEps = Math.Max(scaleCtx.GeomEps(), 1e-9);
        double minLenSq = Math.Max(geomEps * geomEps, GeometryCore.MatchMinLenSq);
        double snapTol = Math.Max(
            scaleCtx.MmOrRelDiag(new PhysicalMm(3.0), 1.5e-4).Value,
            geomEps * 10.0);
        double localGeomBand = Math.Max(
            scaleCtx.MmOrRelDiag(new PhysicalMm(25.0), 1.5e-3).Value,
            snapTol * 4.0);
        double localLatCorridor = Math.Max(
            scaleCtx.MmOrRelDiag(new PhysicalMm(150.0), 8e-3).Value,
            snapTol * 10.0);
        double directSearch = Math.Max(
            scaleCtx.MmOrRelDiag(new PhysicalMm(250.0), 1.5e-2).Value,
            localLatCorridor);
        double marginBackPad = Math.Max(
            scaleCtx.MmOrRelDiag(new PhysicalMm(50.0), 3e-3).Value,
            snapTol * 2.0);
        double marginExtMin = Math.Max(
            scaleCtx.MmOrRelDiag(new PhysicalMm(1500.0), 0.08).Value,
            directSearch);
        double marginExtCap = Math.Max(scaleCtx.SheetDiag * 0.35, marginExtMin);
        double marginUBand = Math.Max(
            scaleCtx.MmOrRelDiag(new PhysicalMm(250.0), 1.5e-2).Value,
            snapTol * 10.0);
        double highDriftThresh = Math.Max(
            scaleCtx.MmOrRelDiag(new PhysicalMm(15.0), 8e-4).Value,
            snapTol * 4.0);

        // Optional expanded bbox around filtered region so witness-line targets near the crop edge are kept.
        Aabb? expandedBbox = null;
        if (normBbox is Aabb nb)
        {
            double pad = Math.Max(Math.Min(marginExtCap, scaleCtx.SheetDiag * 0.25), directSearch);
            expandedBbox = new Aabb(nb.MinX - pad, nb.MinY - pad, nb.MaxX + pad, nb.MaxY + pad);
        }

        // If the layout has no geometric linework at all (e.g. dimension-only synthetic drawings),
        // do not emit spurious anchor anomalies.
        bool hasAnyGeom = scene.Entities.Any(ent => IsAuditableGeomEntity(ent, activeSpace, expandedBbox));
        if (!hasAnyGeom)
        {
            return (Array.Empty<DimAnchorAnomaly>(), 0, false);
        }

        var anomalies = new List<DimAnchorAnomaly>();
        foreach (DimGeomRecord dim in dims)
        {
            if (!double.IsFinite(dim.MeasuredCad) || dim.MeasuredCad <= geomEps)
            {
                continue;
            }
            double ux = dim.AxisU.X;
            double uy = dim.AxisU.Y;
            double uLen = GeometryCore.Hyp(ux, uy);
            if (!double.IsFinite(uLen) || uLen <= 1e-9)
            {
                continue;
            }
            Vec2 u = new(ux / uLen, uy / uLen);
            Vec2 n = new(-u.Y, u.X);

            foreach ((string anchorWhich, Vec2 p) in new[]
                     {
                         ("defpoint1", dim.DefPoint1),
                         ("defpoint2", dim.DefPoint2),
                     })
            {
                if (!(double.IsFinite(p.X) && double.IsFinite(p.Y)))
                {
                    continue;
                }
                double dlN = (p.X - dim.DimLinePoint.X) * n.X
                    + (p.Y - dim.DimLinePoint.Y) * n.Y;
                double extSign = dlN >= 0.0 ? 1.0 : -1.0;
                Vec2 extDir = new(n.X * extSign, n.Y * extSign);

                // Step A: shortest distance to ANY geometric curve/segment within `local_geom_band`
                Aabb localEnv = Aabb.FromCorners(
                    new Vec2(p.X - localGeomBand, p.Y - localGeomBand),
                    new Vec2(p.X + localGeomBand, p.Y + localGeomBand));
                double minAnySegD = double.PositiveInfinity;
                foreach (int idx in scene.EntityIndex.LocateInEnvelopeIntersecting(localEnv))
                {
                    SceneEntity ent = scene.Entities[idx];
                    if (!IsAuditableGeomEntity(ent, activeSpace, expandedBbox))
                    {
                        continue;
                    }
                    double d = MinDistToEntity(ent, p, localGeomBand, geomEps);
                    if (d < minAnySegD)
                    {
                        minAnySegD = d;
                    }
                }

                // Step B: direct datum snap (vertex, analytic arc extreme, or transverse segment/curve)
                Aabb directEnv = Aabb.FromCorners(
                    new Vec2(p.X - directSearch, p.Y - directSearch),
                    new Vec2(p.X + directSearch, p.Y + directSearch));
                var dq = new DirectQuery
                {
                    P = p,
                    U = u,
                    N = n,
                    SearchR = directSearch,
                    GeomEps = geomEps,
                    MinLenSq = minLenSq,
                };
                DirectHit? bestDirect = null;
                foreach (int entIdx in scene.EntityIndex.LocateInEnvelopeIntersecting(directEnv))
                {
                    SceneEntity ent = scene.Entities[entIdx];
                    if (!IsAuditableGeomEntity(ent, activeSpace, expandedBbox))
                    {
                        continue;
                    }
                    EvalEntityDirect(ent, entIdx, dq, ref bestDirect);
                    if (bestDirect is DirectHit bd && bd.EuclidDist <= snapTol)
                    {
                        break;
                    }
                }
                if (bestDirect is DirectHit bdStop && bdStop.EuclidDist <= snapTol)
                {
                    continue;
                }

                // Step C: extension-line projection corridor check
                double tMin;
                double tMax;
                if (minAnySegD <= localGeomBand)
                {
                    tMin = -localLatCorridor;
                    tMax = localLatCorridor;
                }
                else
                {
                    double reach = Math.Clamp(
                        Math.Max(2.5 * Math.Abs(dlN), 0.35 * dim.MeasuredCad),
                        marginExtMin, marginExtCap);
                    tMin = -marginBackPad;
                    tMax = reach;
                }

                double cXmin = double.PositiveInfinity;
                double cYmin = double.PositiveInfinity;
                double cXmax = double.NegativeInfinity;
                double cYmax = double.NegativeInfinity;
                foreach (double tVal in new[] { tMin, tMax })
                {
                    foreach (double uVal in new[] { -marginUBand, marginUBand })
                    {
                        double cx = p.X + tVal * extDir.X + uVal * u.X;
                        double cy = p.Y + tVal * extDir.Y + uVal * u.Y;
                        cXmin = Math.Min(cXmin, cx);
                        cYmin = Math.Min(cYmin, cy);
                        cXmax = Math.Max(cXmax, cx);
                        cYmax = Math.Max(cYmax, cy);
                    }
                }
                Aabb corrEnv = Aabb.FromCorners(new Vec2(cXmin, cYmin), new Vec2(cXmax, cYmax));
                var eq = new ExtQuery
                {
                    P = p,
                    U = u,
                    N = n,
                    ExtDir = extDir,
                    TMin = tMin,
                    TMax = tMax,
                    MarginUBand = marginUBand,
                    GeomEps = geomEps,
                    EnvMin = new Vec2(cXmin, cYmin),
                    EnvMax = new Vec2(cXmax, cYmax),
                };

                ExtHit? bestExt = null;
                foreach (int entIdx in scene.EntityIndex.LocateInEnvelopeIntersecting(corrEnv))
                {
                    SceneEntity ent = scene.Entities[entIdx];
                    if (!IsAuditableGeomEntity(ent, activeSpace, expandedBbox))
                    {
                        continue;
                    }
                    EvalEntityExt(ent, entIdx, eq, ref bestExt);
                    if (bestExt is ExtHit be && be.AbsDu <= snapTol)
                    {
                        break;
                    }
                }
                if (bestExt is ExtHit beStop && beStop.AbsDu <= snapTol)
                {
                    continue;
                }

                // Step D: choose the most informative nearest constraining feature to report
                bool hasChosen = false;
                double chosenDu = 0.0;
                int chosenEntIdx = -1;
                if (bestDirect is DirectHit dHit && bestExt is ExtHit eHit)
                {
                    if (Math.Abs(dHit.DeltaU) <= eHit.AbsDu
                        || (dHit.EuclidDist <= localLatCorridor
                            && Math.Abs(eHit.ExtOffset) > localLatCorridor * 3.0))
                    {
                        chosenDu = dHit.DeltaU;
                        chosenEntIdx = dHit.EntIdx;
                    }
                    else
                    {
                        chosenDu = eHit.DeltaU;
                        chosenEntIdx = eHit.EntIdx;
                    }
                    hasChosen = true;
                }
                else if (bestDirect is DirectHit dOnly)
                {
                    chosenDu = dOnly.DeltaU;
                    chosenEntIdx = dOnly.EntIdx;
                    hasChosen = true;
                }
                else if (bestExt is ExtHit eOnly)
                {
                    chosenDu = eOnly.DeltaU;
                    chosenEntIdx = eOnly.EntIdx;
                    hasChosen = true;
                }

                double? axisDriftCad = null;
                double? axisDriftMm = null;
                string? nearestHandle = null;
                string? nearestLayer = null;
                DimAnchorKind kind = DimAnchorKind.AnchorOrphaned;
                DimSeverity severity = DimSeverity.High;
                if (hasChosen)
                {
                    double du = chosenDu;
                    double absDu = Math.Abs(du);
                    SceneEntity ent = scene.Entities[chosenEntIdx];
                    bool isOrphaned = minAnySegD > localGeomBand && absDu > marginUBand * 0.8;
                    kind = isOrphaned ? DimAnchorKind.AnchorOrphaned : DimAnchorKind.AnchorSnapDrift;
                    if (isOrphaned
                        || absDu >= highDriftThresh
                        || (absDu / Math.Max(dim.MeasuredCad, geomEps)) >= 0.015)
                    {
                        severity = DimSeverity.High;
                    }
                    else if (absDu >= snapTol * 2.0)
                    {
                        severity = DimSeverity.Medium;
                    }
                    else
                    {
                        severity = DimSeverity.Low;
                    }
                    double? driftMm = scaleCtx.CadToMm(new CadUnits(du)) is PhysicalMm m ? R2(m.Value) : null;
                    axisDriftCad = RoundCoord(du);
                    axisDriftMm = driftMm;
                    nearestHandle = ent.HandleHex;
                    nearestLayer = ent.Layer;
                }

                anomalies.Add(new DimAnchorAnomaly(
                    dim.Handle,
                    dim.Layer,
                    RoundCoord(p.X),
                    RoundCoord(p.Y),
                    dim.Shown,
                    RoundCoord(dim.MeasuredCad),
                    anchorWhich,
                    new Vec2(RoundCoord(p.X), RoundCoord(p.Y)),
                    axisDriftCad,
                    axisDriftMm,
                    nearestHandle,
                    nearestLayer,
                    kind,
                    severity));
            }
        }

        var ordered = anomalies
            .OrderBy(a => SeverityRank(a.Severity))
            .ThenByDescending(
                a => a.AxisDriftCad is double d ? Math.Abs(d) : double.PositiveInfinity,
                TotalOrd.Instance)
            .ThenBy(a => a.Handle, StringComparer.Ordinal)
            .ThenBy(a => a.AnchorWhich, StringComparer.Ordinal)
            .ToList();

        int total = ordered.Count;
        bool truncated = total > DimAuditLimits.MaxDimAnchorAnomalies;
        if (ordered.Count > DimAuditLimits.MaxDimAnchorAnomalies)
        {
            ordered.RemoveRange(
                DimAuditLimits.MaxDimAnchorAnomalies,
                ordered.Count - DimAuditLimits.MaxDimAnchorAnomalies);
        }
        return (ordered, total, truncated);
    }

    // ---------------------------------------------------------------------
    // dim_audit.rs:1126-1136 — ChainDim
    // ---------------------------------------------------------------------

    private sealed class ChainDim
    {
        public required DimGeomRecord Rec;
        public required Vec2 U;
        public required Vec2 N;
        public required double S0;
        public required double S1;
        public required double Span;
        public required double NLine;
        public required double AxisDeg;
    }

    // ---------------------------------------------------------------------
    // dim_audit.rs:1138-1155 — infer_displayed_rounding_step
    // ---------------------------------------------------------------------

    private static double InferDisplayedRoundingStep(IReadOnlyList<double> vals)
    {
        if (vals.Count == 0)
        {
            return 0.5;
        }
        if (vals.All(v => Math.Abs(v / 10.0 - GeometryCore.RoundHalfAway(v / 10.0)) < 1e-6))
        {
            return 5.0;
        }
        if (vals.All(v => Math.Abs(v / 5.0 - GeometryCore.RoundHalfAway(v / 5.0)) < 1e-6))
        {
            return 2.5;
        }
        if (vals.All(v => Math.Abs(v - GeometryCore.RoundHalfAway(v)) < 1e-6))
        {
            return 0.5;
        }
        return 0.05;
    }

    // ---------------------------------------------------------------------
    // dim_audit.rs:1157-1456 — audit_dim_chains
    // ---------------------------------------------------------------------

    /// <summary>
    /// 链式闭合审计：在所有与总尺寸同向、近似共线且被总尺寸包含的子尺寸中，按尺寸线
    /// 法向坐标聚类成链，检测链内缺口/重叠（几何）与显示值之和失配（文本），并按
    /// 严重度输出异常。
    /// </summary>
    public static (IReadOnlyList<DimChainAnomaly> Anomalies, int Total, bool Truncated) AuditDimChains(
        IReadOnlyList<DimGeomRecord> dims,
        ScaleContext scaleCtx)
    {
        double geomEps = Math.Max(scaleCtx.GeomEps(), 1e-9);
        double collinearTol = Math.Max(scaleCtx.CollinearTol(), geomEps * 10.0);
        double baseGapTol = Math.Max(
            scaleCtx.MmOrRelDiag(new PhysicalMm(5.0), 5e-4).Value,
            collinearTol * 2.0);
        double chainLineTol = Math.Max(
            Math.Max(
                scaleCtx.MmOrRelDiag(new PhysicalMm(50.0), 3e-3).Value,
                scaleCtx.MedianTextH * 0.5),
            baseGapTol * 2.0);
        double baseParallelBand = Math.Max(
            scaleCtx.MmOrRelDiag(new PhysicalMm(1500.0), 0.12).Value,
            chainLineTol * 4.0);
        // 作用：链内子尺寸被总尺寸包含的基础容差；量纲：单位已知走物理 15.0 mm，否则回退为图幅对角线×1e-3（无量纲比例）；实现：再与 baseGapTol * 2.0（gap 容差的 2 倍）取大；来源：移植自上游 dim_audit.rs:1177（同字面值，15.0mm/1e-3 及含义由调用链推断，无上游文档说明）。
        double baseContainTol = Math.Max(
            scaleCtx.MmOrRelDiag(new PhysicalMm(15.0), 1e-3).Value,
            baseGapTol * 2.0);

        var cdims = new List<ChainDim>(dims.Count);
        foreach (DimGeomRecord rec in dims)
        {
            double len = GeometryCore.Hyp(rec.AxisU.X, rec.AxisU.Y);
            if (!double.IsFinite(len) || len <= 1e-9 || !double.IsFinite(rec.MeasuredCad))
            {
                continue;
            }
            double ux = rec.AxisU.X / len;
            double uy = rec.AxisU.Y / len;
            if (ux < -1e-6 || (Math.Abs(ux) <= 1e-6 && uy < 0.0))
            {
                ux = -ux;
                uy = -uy;
            }
            var u = new Vec2(ux, uy);
            var n = new Vec2(-uy, ux);
            double u1 = rec.DefPoint1.X * ux + rec.DefPoint1.Y * uy;
            double u2 = rec.DefPoint2.X * ux + rec.DefPoint2.Y * uy;
            double s0 = Math.Min(u1, u2);
            double s1 = Math.Max(u1, u2);
            double span = s1 - s0;
            if (!double.IsFinite(span) || span <= baseGapTol)
            {
                continue;
            }
            double nLine = rec.DimLinePoint.X * n.X + rec.DimLinePoint.Y * n.Y;
            if (!double.IsFinite(nLine))
            {
                continue;
            }
            double axisDeg = GeometryCore.RoundHalfAway(
                GeometryCore.RemEuclid(Math.Atan2(uy, ux) * (180.0 / Pi), 180.0) * 100.0) / 100.0;
            cdims.Add(new ChainDim
            {
                Rec = rec,
                U = u,
                N = n,
                S0 = s0,
                S1 = s1,
                Span = span,
                NLine = nLine,
                AxisDeg = axisDeg,
            });
        }

        if (cdims.Count < 3)
        {
            return (Array.Empty<DimChainAnomaly>(), 0, false);
        }

        // Sort longest first so overall dimensions are evaluated deterministically.
        var sorted = cdims
            .OrderByDescending(c => c.Span, TotalOrd.Instance)
            .ThenBy(c => c.Rec.Handle, StringComparer.Ordinal)
            .ToList();

        var anomalies = new List<DimChainAnomaly>();
        var seenChainKeys = new HashSet<(string, string)>();

        for (int ti = 0; ti < sorted.Count; ti++)
        {
            ChainDim tot = sorted[ti];
            double gapTol = Math.Max(baseGapTol, tot.Span * 0.001);
            double containTol = Math.Max(baseContainTol, Math.Min(tot.Span * 0.005, baseContainTol * 4.0));
            double parallelBand = Math.Max(baseParallelBand, tot.Span * 0.25);

            var cands = new List<ChainDim>();
            for (int si = 0; si < sorted.Count; si++)
            {
                if (si == ti)
                {
                    continue;
                }
                ChainDim sub = sorted[si];
                double dot = Math.Abs(sub.U.X * tot.U.X + sub.U.Y * tot.U.Y);
                if (dot < 0.9998)
                {
                    continue;
                }
                if (sub.Span >= tot.Span - 2.0 * gapTol)
                {
                    continue;
                }
                if (sub.S0 < tot.S0 - containTol || sub.S1 > tot.S1 + containTol)
                {
                    continue;
                }
                if (Math.Abs(sub.NLine - tot.NLine) > parallelBand)
                {
                    continue;
                }
                cands.Add(sub);
            }

            if (cands.Count < 2)
            {
                continue;
            }

            // Cluster candidate sub-dimensions by their dimension-line normal coordinate `n_line`.
            var candsSorted = cands.OrderBy(c => c.NLine, TotalOrd.Instance).ToList();
            var clusters = new List<List<ChainDim>>();
            foreach (ChainDim sub in candsSorted)
            {
                List<ChainDim>? matched = null;
                foreach (List<ChainDim> cl in clusters)
                {
                    if (Math.Abs(sub.NLine - cl[0].NLine) <= chainLineTol)
                    {
                        matched = cl;
                        break;
                    }
                }
                if (matched is not null)
                {
                    matched.Add(sub);
                }
                else
                {
                    clusters.Add(new List<ChainDim> { sub });
                }
            }

            foreach (List<ChainDim> cl in clusters)
            {
                if (cl.Count < 2)
                {
                    continue;
                }
                var clSorted = cl
                    .OrderBy(c => c.S0, TotalOrd.Instance)
                    .ThenBy(c => c.S1, TotalOrd.Instance)
                    .ThenBy(c => c.Rec.Handle, StringComparer.Ordinal)
                    .ToList();

                // Deduplicate identical superimposed sub-dimensions.
                var dedup = new List<ChainDim>(clSorted.Count);
                foreach (ChainDim sub in clSorted)
                {
                    bool dup = dedup.Count > 0
                        && Math.Abs(sub.S0 - dedup[^1].S0) <= collinearTol
                        && Math.Abs(sub.S1 - dedup[^1].S1) <= collinearTol;
                    if (!dup)
                    {
                        dedup.Add(sub);
                    }
                }
                if (dedup.Count < 2)
                {
                    continue;
                }

                double sumSpan = dedup.Sum(s => s.Span);
                if (sumSpan < tot.Span * 0.50)
                {
                    continue;
                }

                double chainN = dedup.Sum(s => s.NLine) / dedup.Count;
                Vec2 UToXy(double uVal) => new(
                    RoundCoord(uVal * tot.U.X + chainN * tot.N.X),
                    RoundCoord(uVal * tot.U.Y + chainN * tot.N.Y));

                var intervals = new List<DimChainInterval>();
                bool hasGap = false;
                bool hasOverlap = false;
                double maxIntervalSpan = 0.0;

                if (dedup[0].S0 - tot.S0 > gapTol)
                {
                    double g = dedup[0].S0 - tot.S0;
                    hasGap = true;
                    maxIntervalSpan = Math.Max(maxIntervalSpan, g);
                    intervals.Add(new DimChainInterval(
                        DimChainIntervalKind.StartGap,
                        UToXy(tot.S0),
                        UToXy(dedup[0].S0),
                        RoundCoord(g)));
                }
                for (int i = 0; i < dedup.Count - 1; i++)
                {
                    double diff = dedup[i + 1].S0 - dedup[i].S1;
                    if (diff > gapTol)
                    {
                        hasGap = true;
                        maxIntervalSpan = Math.Max(maxIntervalSpan, diff);
                        intervals.Add(new DimChainInterval(
                            DimChainIntervalKind.InternalGap,
                            UToXy(dedup[i].S1),
                            UToXy(dedup[i + 1].S0),
                            RoundCoord(diff)));
                    }
                    else if (diff < -gapTol)
                    {
                        double ov = -diff;
                        hasOverlap = true;
                        maxIntervalSpan = Math.Max(maxIntervalSpan, ov);
                        intervals.Add(new DimChainInterval(
                            DimChainIntervalKind.Overlap,
                            UToXy(dedup[i + 1].S0),
                            UToXy(dedup[i].S1),
                            RoundCoord(ov)));
                    }
                }
                if (tot.S1 - dedup[^1].S1 > gapTol)
                {
                    double g = tot.S1 - dedup[^1].S1;
                    hasGap = true;
                    maxIntervalSpan = Math.Max(maxIntervalSpan, g);
                    intervals.Add(new DimChainInterval(
                        DimChainIntervalKind.EndGap,
                        UToXy(dedup[^1].S1),
                        UToXy(tot.S1),
                        RoundCoord(g)));
                }

                double sumMeas = dedup.Sum(s => s.Rec.MeasuredCad);
                double geomDiff = tot.Rec.MeasuredCad - sumMeas;

                double? subSumParsed = null;
                double? displayedDiff = null;
                bool sumMismatch = false;
                if (tot.Rec.ParsedShown is double tp && dedup.All(s => s.Rec.ParsedShown is not null))
                {
                    var subs = dedup.Select(s => s.Rec.ParsedShown!.Value).ToList();
                    double sp = subs.Sum();
                    double d = tp - sp;
                    var allVals = new List<double>(subs) { tp };
                    double step = InferDisplayedRoundingStep(allVals);
                    double slack = Math.Max(subs.Count * step, gapTol);
                    subSumParsed = RoundCoord(sp);
                    displayedDiff = RoundCoord(d);
                    sumMismatch = Math.Abs(d) > slack;
                }

                if (!hasGap && !hasOverlap && !sumMismatch)
                {
                    continue;
                }

                var subHandles = dedup.Select(s => s.Rec.Handle).ToList();
                var key = (tot.Rec.Handle, string.Join("\u0001", subHandles));
                if (!seenChainKeys.Add(key))
                {
                    continue;
                }

                DimChainKind kind = hasGap
                    ? DimChainKind.ChainGap
                    : hasOverlap
                        ? DimChainKind.ChainOverlap
                        : DimChainKind.ChainSumMismatch;
                double dominantErr = Math.Max(
                    Math.Max(maxIntervalSpan, Math.Abs(geomDiff)),
                    displayedDiff is double dd ? Math.Abs(dd) : 0.0);
                double relErr = dominantErr / Math.Max(tot.Rec.MeasuredCad, geomEps);
                DimSeverity severity = dominantErr >= gapTol * 3.0 || relErr >= 0.01
                    ? DimSeverity.High
                    : DimSeverity.Medium;

                // Report coordinates at the primary gap/overlap midpoint when present, else total dim text.
                double reportX;
                double reportY;
                if (intervals.Count > 0)
                {
                    DimChainInterval iv = intervals[0];
                    reportX = RoundCoord(0.5 * (iv.StartXy.X + iv.EndXy.X));
                    reportY = RoundCoord(0.5 * (iv.StartXy.Y + iv.EndXy.Y));
                }
                else
                {
                    reportX = RoundCoord(tot.Rec.TextXy.X);
                    reportY = RoundCoord(tot.Rec.TextXy.Y);
                }

                anomalies.Add(new DimChainAnomaly(
                    tot.Rec.Handle,
                    tot.Rec.Layer,
                    reportX,
                    reportY,
                    tot.Rec.Shown,
                    RoundCoord(tot.Rec.MeasuredCad),
                    tot.Rec.ParsedShown is double tpv ? RoundCoord(tpv) : null,
                    subHandles,
                    dedup.Select(s => s.Rec.Shown).ToList(),
                    RoundCoord(sumMeas),
                    subSumParsed,
                    RoundCoord(geomDiff),
                    displayedDiff,
                    tot.AxisDeg,
                    intervals,
                    kind,
                    severity));
            }
        }

        var ordered = anomalies
            .OrderBy(a => SeverityRank(a.Severity))
            .ThenByDescending(a => Math.Abs(a.GeometricDiffCad), TotalOrd.Instance)
            .ThenBy(a => a.TotalHandle, StringComparer.Ordinal)
            .ToList();

        int total = ordered.Count;
        bool truncated = total > DimAuditLimits.MaxDimChainAnomalies;
        if (ordered.Count > DimAuditLimits.MaxDimChainAnomalies)
        {
            ordered.RemoveRange(
                DimAuditLimits.MaxDimChainAnomalies,
                ordered.Count - DimAuditLimits.MaxDimChainAnomalies);
        }
        return (ordered, total, truncated);
    }
}
