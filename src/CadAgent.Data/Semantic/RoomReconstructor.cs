using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>
/// 房间几何内核（切片#2 Task 4a）：点/多边形内含判定与最大内接轴对齐矩形。
/// 本类型只含几何算子，不含环提取与记录装配（后者在 Task 4b 扩展本文件）。
/// <para>
/// 内含口径：<b>边界算内含</b>（顶点、边上、边上任一点都算）——矩形房间的内接矩形才能等于自身，
/// 否则 6m×4m 房间会因四角恰在边界上而收缩一格网格。
/// </para>
/// <para>
/// 最大内接矩形算法：以 <see cref="GridStep"/> 把多边形 bbox 切成 nx×ny 单元矩阵，
/// 单元「可用」判据 = 四角 + 四边中点 + 中心<b>全部</b>内含（凹形房间只查四角会把跨凹口的长条误判为可用）；
/// 随后逐行维护直方图高度并用单调栈求「二进制矩阵最大全 1 矩形」。
/// 复杂度：建矩阵 O(nx·ny·n)（n=顶点数，每单元 9 次射线判定），求最大矩形 O(nx·ny)；
/// 40m 房间 n≈400 → 约 16 万单元 × 9 次判定，可接受。
/// 面积并列时按 X 最小、再 Y 最小取唯一解（确定性，反向顶点序结果不变）。
/// </para>
/// </summary>
public static class RoomReconstructor
{
    /// <summary>内接矩形离散化网格步长（mm）。</summary>
    public const double GridStep = 100;

    /// <summary>边界判定容差（mm）：落在该距离内的点视为在边上/顶点上（内含）。</summary>
    private const double BoundaryTolerance = 1e-9;

    /// <summary>退化判据：|有向面积| 小于该值（mm²）即视为零面积环。</summary>
    private const double DegenerateArea = 1e-6;

    /// <summary>面积并列判据（mm²）：差值在此内视为同一面积，按坐标 tie-break。</summary>
    private const double AreaTieTolerance = 1e-6;

    /// <summary>射线法；边界（含顶点、边）算内含——矩形房间的内接矩形才能等于自身。</summary>
    internal static bool PointInPolygon(double x, double y, IReadOnlyList<double> poly)
    {
        if (poly is null || poly.Count < 6 || poly.Count % 2 != 0) return false;

        int n = poly.Count / 2;
        bool inside = false;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double xi = poly[i * 2], yi = poly[i * 2 + 1];
            double xj = poly[j * 2], yj = poly[j * 2 + 1];

            if (OnSegment(x, y, xi, yi, xj, yj)) return true;   // 边界优先：顶点/边一律内含

            // 半开区间 (yj, yi] 口径，避免水平边与顶点重复计数
            if ((yi > y) != (yj > y))
            {
                double xCross = xi + (y - yi) * (xj - xi) / (yj - yi);
                if (x < xCross) inside = !inside;
            }
        }
        return inside;
    }

    /// <summary>
    /// 最大内接轴对齐矩形：GridStep 网格离散；四角/四边采样/内部采样全部内含；
    /// 面积并列取 X 最小再 Y 最小；面积 0 / 退化 / 空 → null。必须是唯一入口（后续 Reconstruct 只调它）。
    /// </summary>
    internal static InscribeRect? LargestInscribedRect(IReadOnlyList<double> poly)
    {
        if (poly is null || poly.Count < 6 || poly.Count % 2 != 0) return null;
        if (Math.Abs(SignedArea(poly)) < DegenerateArea) return null;   // 零面积环（共线三点等）

        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        for (int i = 0; i < poly.Count; i += 2)
        {
            minX = Math.Min(minX, poly[i]); maxX = Math.Max(maxX, poly[i]);
            minY = Math.Min(minY, poly[i + 1]); maxY = Math.Max(maxY, poly[i + 1]);
        }

        int nx = (int)Math.Floor((maxX - minX) / GridStep);
        int ny = (int)Math.Floor((maxY - minY) / GridStep);
        if (nx <= 0 || ny <= 0) return null;
        // 网格单元数上限：超大环（如 R≈145m 的整层轮廓）→ 诚实返回 null 由调用方披露，而非 OOM/int 溢出
        if ((long)nx * ny > 4_000_000L) return null;

        // 单元可用矩阵：行优先 [j*nx + i]，j 沿 Y 递增
        var usable = new bool[nx * ny];
        for (int j = 0; j < ny; j++)
        {
            double y0 = minY + j * GridStep, y1 = y0 + GridStep;
            double ym = y0 + GridStep / 2;
            for (int i = 0; i < nx; i++)
            {
                double x0 = minX + i * GridStep, x1 = x0 + GridStep;
                double xm = x0 + GridStep / 2;
                usable[j * nx + i] =
                    PointInPolygon(x0, y0, poly) && PointInPolygon(x1, y0, poly) &&
                    PointInPolygon(x0, y1, poly) && PointInPolygon(x1, y1, poly) &&   // 四角
                    PointInPolygon(xm, y0, poly) && PointInPolygon(xm, y1, poly) &&
                    PointInPolygon(x0, ym, poly) && PointInPolygon(x1, ym, poly) &&   // 四边中点
                    PointInPolygon(xm, ym, poly);                                    // 中心
            }
        }

        double bestArea = 0;
        double bestX = 0, bestY = 0;
        int bestW = 0, bestH = 0;

        // 逐行直方图 + 单调栈：最大全 1 矩形 O(nx*ny)
        var heights = new int[nx];
        var stack = new int[nx + 1];
        for (int j = 0; j < ny; j++)
        {
            for (int i = 0; i < nx; i++)
                heights[i] = usable[j * nx + i] ? heights[i] + 1 : 0;

            int top = 0;
            for (int i = 0; i <= nx; i++)
            {
                int cur = i < nx ? heights[i] : 0;
                while (top > 0 && heights[stack[top - 1]] > cur)
                {
                    int h = heights[stack[--top]];
                    int left = top > 0 ? stack[top - 1] + 1 : 0;
                    int w = i - left;
                    double area = (double)w * GridStep * h * GridStep;
                    double rx = minX + left * GridStep;
                    double ry = minY + (j - h + 1) * GridStep;

                    bool better = area > bestArea + AreaTieTolerance
                        || (Math.Abs(area - bestArea) <= AreaTieTolerance
                            && area > 0
                            && (rx < bestX - BoundaryTolerance
                                || (Math.Abs(rx - bestX) <= BoundaryTolerance && ry < bestY - BoundaryTolerance)));
                    if (better)
                    {
                        bestArea = area; bestX = rx; bestY = ry; bestW = w; bestH = h;
                    }
                }
                if (i < nx) stack[top++] = i;
            }
        }

        if (bestArea <= 0) return null;
        return new InscribeRect(bestX, bestY, bestW * GridStep, bestH * GridStep);
    }

    /// <summary>点是否落在闭合线段上（含端点），容差 <see cref="BoundaryTolerance"/>。</summary>
    private static bool OnSegment(double x, double y, double x1, double y1, double x2, double y2)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double len2 = dx * dx + dy * dy;
        if (len2 <= BoundaryTolerance) // 退化为点
            return Math.Abs(x - x1) <= BoundaryTolerance && Math.Abs(y - y1) <= BoundaryTolerance;

        double cross = (x - x1) * dy - (y - y1) * dx;
        // 点到直线距离 = |cross| / len；与容差同量纲比较前两边乘 len
        if (Math.Abs(cross) > BoundaryTolerance * Math.Sqrt(len2)) return false;

        double t = ((x - x1) * dx + (y - y1) * dy) / len2;
        return t >= -1e-9 && t <= 1 + 1e-9;
    }

    /// <summary>有向面积（shoelace，逆时针为正；首尾不重复）。</summary>
    private static double SignedArea(IReadOnlyList<double> poly)
    {
        int n = poly.Count / 2;
        double sum = 0;
        for (int i = 0, j = n - 1; i < n; j = i++)
            sum += poly[j * 2] * poly[i * 2 + 1] - poly[i * 2] * poly[j * 2 + 1];
        return sum / 2;
    }
}
