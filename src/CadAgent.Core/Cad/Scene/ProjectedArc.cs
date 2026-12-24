// 移植自 maiyulao-cad v11.7.0（MIT）rust/crates/cad-kernel/src/transform.rs @ e0c34b0
namespace CadAgent.Core.Cad.Scene;

/// <summary>
/// 场景坐标下的参数化椭圆弧（对应上游 <c>transform.rs</c> 的 <c>ProjectedArc { center, u, v, start, sweep }</c>，
/// 含剪切后的非正交轴）。<c>point(t) = center + u*cos(t) + v*sin(t)</c>。
/// </summary>
public readonly record struct ProjectedArc(Vec2 Center, Vec2 U, Vec2 V, double Start, double Sweep)
{
    /// <summary>上游 <c>full() =&gt; sweep.abs() &gt;= TAU</c>。</summary>
    public bool Full => Math.Abs(Sweep) >= 2.0 * Math.PI;

    /// <summary>上游 <c>point(t) = (center.0 + u.0*c + v.0*s, center.1 + u.1*c + v.1*s)</c>，其中 <c>(s, c) = t.sin_cos()</c>。</summary>
    public Vec2 Point(double t) => new(
        Center.X + U.X * Math.Cos(t) + V.X * Math.Sin(t),
        Center.Y + U.Y * Math.Cos(t) + V.Y * Math.Sin(t));
}
