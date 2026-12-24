// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/geometry_core.rs 与顶栏助手 @ e0c34b0
namespace CadAgent.Core.Cad.Scene;

/// <summary>点-线段几何与 Rust 浮点语义等价助手（零 I/O）。</summary>
public static class GeometryCore
{
    public const double MatchMinLenSq = 1e-18;

    /// <summary>溢出安全 hypot（对应 Rust f64::hypot）。</summary>
    public static double Hyp(double x, double y)
    {
        double ax = Math.Abs(x), ay = Math.Abs(y);
        if (double.IsNaN(ax) || double.IsNaN(ay)) return double.NaN;
        if (double.IsInfinity(ax) || double.IsInfinity(ay)) return double.PositiveInfinity;
        if (ax < ay) (ax, ay) = (ay, ax);
        if (ax == 0.0) return 0.0;
        double r = ay / ax;
        return ax * Math.Sqrt(1.0 + r * r);
    }

    /// <summary>Rust f64::rem_euclid（结果落在 [0, m)）。</summary>
    public static double RemEuclid(double x, double m)
    {
        double r = x % m;
        return r < 0.0 ? r + m : r;
    }

    /// <summary>Rust f64::round()：round half away from zero（C# Math.Round 默认是 banker's，必须显式）。</summary>
    public static double RoundHalfAway(double v) => Math.Round(v, MidpointRounding.AwayFromZero);

    /// <summary>
    /// Rust f64::total_cmp（IEEE totalOrder：-NaN &lt; -∞ &lt; … &lt; +∞ &lt; +NaN）。
    /// 注意：.NET 的 double.NaN 常量位模式是负号 NaN（0xFFF8000000000000，严格位序上排在 -∞ 之前），
    /// 而 Rust f64::NAN 是正号 NaN（0x7FF8000000000000）；需要 +NaN 时显式构造位模式。
    /// </summary>
    public static int TotalCmp(double a, double b)
    {
        long ka = BitConverter.DoubleToInt64Bits(a);
        long kb = BitConverter.DoubleToInt64Bits(b);
        if (ka < 0) ka ^= long.MaxValue;
        if (kb < 0) kb ^= long.MaxValue;
        return ka.CompareTo(kb);
    }

    /// <summary>对应上游 nearest_segment_point：退化段（len²≤minLenSq）返回原端点 a（保原始位）。</summary>
    public static Vec2 NearestSegmentPoint(Vec2 p, Vec2 a, Vec2 b, double minLenSq)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        double lenSq = dx * dx + dy * dy;
        if (lenSq <= minLenSq) return a;
        double t = ((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq;
        t = Math.Clamp(t, 0.0, 1.0);
        return new Vec2(a.X + t * dx, a.Y + t * dy);
    }

    /// <summary>对应上游 dist_pt_seg（MATCH_MIN_LEN_SQ 口径）。</summary>
    public static double DistPtSeg(Vec2 p, Vec2 a, Vec2 b)
    {
        Vec2 f = NearestSegmentPoint(p, a, b, MatchMinLenSq);
        return Hyp(p.X - f.X, p.Y - f.Y);
    }
}
