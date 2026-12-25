namespace CadAgent.Core;

/// <summary>用户手绘封闭图形设为房间的图形种类（manual-room spec）。</summary>
public enum ManualRoomShape { ClosedPolyline, Circle, Quad }

/// <summary>有向线段（平面坐标，与图纸单位一致）。</summary>
public readonly record struct LineSeg(double X1, double Y1, double X2, double Y2);

/// <summary>
/// 几何判定结果：Ok=true 时 Polygon 为平面顶点表 <c>[x1,y1,x2,y2,…]</c>；拒收时 Reason 为中文原因。
/// </summary>
public sealed record ManualRoomGeometryResult(bool Ok, IReadOnlyList<double>? Polygon, string Reason)
{
    public static ManualRoomGeometryResult Success(IReadOnlyList<double> poly) => new(true, poly, "");
    public static ManualRoomGeometryResult Refuse(string reason) => new(false, null, reason);
}

/// <summary>
/// 「画封闭图形设为房间」的纯几何判定（无 IO/依赖）：闭合多段线、圆（内接方形）、
/// 4 条独立线段（含容差链走）。所有拒收原因用固定中文词：顶点不足/零面积/自交/
/// 半径非法/不成闭环/端点分歧/非四边形。
/// </summary>
public static class ManualRoomGeometry
{
    private const double Eps = 1e-6;

    /// <summary>闭合多段线：vertices 为平面 <c>[x1,y1,…]</c>，至少 3 点，须非零面积且不自交。</summary>
    public static ManualRoomGeometryResult FromClosedPolyline(IReadOnlyList<double> vertices)
    {
        if (vertices.Count < 6 || vertices.Count % 2 != 0)
            return ManualRoomGeometryResult.Refuse("顶点不足（至少 3 个点）");
        return Validate(vertices);
    }

    /// <summary>圆形：取内接方形（半边长 r/√2），面积恒 2r²。</summary>
    public static ManualRoomGeometryResult FromCircle(double cx, double cy, double radius)
    {
        if (!(radius > 0) || !double.IsFinite(radius))
            return ManualRoomGeometryResult.Refuse("半径非法（必须 > 0）");
        double h = radius / Math.Sqrt(2.0);
        return ManualRoomGeometryResult.Success(new[] { cx - h, cy - h, cx + h, cy - h, cx + h, cy + h, cx - h, cy + h });
    }

    /// <summary>恰 4 条独立线段，按容差首尾链走成闭环。</summary>
    public static ManualRoomGeometryResult FromQuad(IReadOnlyList<LineSeg> lines, double tolerance)
    {
        if (lines.Count != 4) return ManualRoomGeometryResult.Refuse("非四边形（需恰 4 条边）");
        return SolveLoop(lines, tolerance, seed: null);
    }

    /// <summary>
    /// 以 seed 为起点边，从 pool 中按容差逐角续接，链走收口 ≤4 边（≥5 边→非四边形）。
    /// 角点续接候选多于 1 条→端点分歧；无候选→不成闭环。
    /// </summary>
    public static ManualRoomGeometryResult ChainQuad(LineSeg seed, IReadOnlyList<LineSeg> pool, double tolerance)
        => SolveLoop(pool, tolerance, seed);

    /// <summary>shoelace 有向面积（逆时针为正）。</summary>
    public static double SignedArea(IReadOnlyList<double> poly)
    {
        int n = poly.Count / 2;
        double s = 0;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            s += poly[2 * i] * poly[2 * j + 1] - poly[2 * j] * poly[2 * i + 1];
        }
        return s / 2.0;
    }

    /// <summary>所有边均水平或竖直（容差 eps）→ true。</summary>
    public static bool IsAxisAligned(IReadOnlyList<double> poly, double eps = 1e-6)
    {
        int n = poly.Count / 2;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            double dx = Math.Abs(poly[2 * j] - poly[2 * i]);
            double dy = Math.Abs(poly[2 * j + 1] - poly[2 * i + 1]);
            if (dx > eps && dy > eps) return false;
        }
        return true;
    }

    private static ManualRoomGeometryResult SolveLoop(
        IReadOnlyList<LineSeg> lines, double tolerance, LineSeg? seed)
    {
        LineSeg first = seed ?? lines[0];
        var pool = (seed is null ? lines.Skip(1) : lines.Where(l => l != first)).ToList();
        double sx = first.X1, sy = first.Y1;
        double cx = first.X2, cy = first.Y2;
        var corners = new List<(double X, double Y)> { (sx, sy), (cx, cy) };
        int used = 1;
        while (true)
        {
            if (used >= 3 && Dist(cx, cy, sx, sy) <= tolerance)
                return used == 4
                    ? Validate(Flatten(corners))
                    : ManualRoomGeometryResult.Refuse("非四边形（恰需 4 条边）");
            var nexts = new List<(LineSeg Seg, double Nx, double Ny)>();
            foreach (var l in pool)
            {
                if (Dist(l.X1, l.Y1, cx, cy) <= tolerance) nexts.Add((l, l.X2, l.Y2));
                else if (Dist(l.X2, l.Y2, cx, cy) <= tolerance) nexts.Add((l, l.X1, l.Y1));
            }
            if (nexts.Count == 0) return ManualRoomGeometryResult.Refuse("不成闭环");
            if (nexts.Count > 1) return ManualRoomGeometryResult.Refuse("端点分歧（角点有多条续接边）");
            var pick = nexts[0];
            pool.Remove(pick.Seg);
            used++;
            if (used > 4) return ManualRoomGeometryResult.Refuse("非四边形（链走发现多于 4 条边）");
            cx = pick.Nx; cy = pick.Ny;
            if (!(used >= 3 && Dist(cx, cy, sx, sy) <= tolerance)) corners.Add((cx, cy));
        }
    }

    private static ManualRoomGeometryResult Validate(IReadOnlyList<double> poly)
    {
        int n = poly.Count / 2;
        if (n < 3) return ManualRoomGeometryResult.Refuse("顶点不足（至少 3 个点）");
        // 自交先于零面积：蝴蝶结（交叉四边形）shoelace 净面积恰为 0，必须先报「自交」。
        if (HasSelfIntersection(poly)) return ManualRoomGeometryResult.Refuse("自交");
        if (Math.Abs(SignedArea(poly)) < Eps) return ManualRoomGeometryResult.Refuse("零面积");
        return ManualRoomGeometryResult.Success(poly);
    }

    private static bool HasSelfIntersection(IReadOnlyList<double> poly)
    {
        int n = poly.Count / 2;
        for (int i = 0; i < n; i++)
            for (int j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1) continue; // 相邻（首尾共点不算）
                int i2 = (i + 1) % n, j2 = (j + 1) % n;
                if (ProperlyIntersect(poly[2 * i], poly[2 * i + 1], poly[2 * i2], poly[2 * i2 + 1],
                        poly[2 * j], poly[2 * j + 1], poly[2 * j2], poly[2 * j2 + 1]))
                    return true;
            }
        return false;
    }

    private static bool ProperlyIntersect(double ax, double ay, double bx, double by,
        double cx2, double cy2, double dx, double dy)
    {
        double d1 = Cross(cx2, cy2, dx, dy, ax, ay), d2 = Cross(cx2, cy2, dx, dy, bx, by);
        double d3 = Cross(ax, ay, bx, by, cx2, cy2), d4 = Cross(ax, ay, bx, by, dx, dy);
        return ((d1 > Eps && d2 < -Eps) || (d1 < -Eps && d2 > Eps))
            && ((d3 > Eps && d4 < -Eps) || (d3 < -Eps && d4 > Eps));
    }

    private static double Cross(double ax, double ay, double bx, double by, double px, double py)
        => (bx - ax) * (py - ay) - (by - ay) * (px - ax);

    private static double Dist(double ax, double ay, double bx, double by)
        => Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));

    private static IReadOnlyList<double> Flatten(List<(double X, double Y)> pts)
    {
        var flat = new List<double>(pts.Count * 2);
        foreach (var (x, y) in pts) { flat.Add(x); flat.Add(y); }
        return flat;
    }
}
