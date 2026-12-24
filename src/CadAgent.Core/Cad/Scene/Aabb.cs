// 移植自 maiyulao-cad v11.7.0（MIT）ruststar AABB 调用点语义 @ e0c34b0（闭区间相交）
namespace CadAgent.Core.Cad.Scene;

/// <summary>轴对齐包围盒（对应上游 SceneEntity.bbox [xmin,ymin,xmax,ymax] 与 rstar::AABB）。</summary>
public readonly record struct Aabb(double MinX, double MinY, double MaxX, double MaxY)
{
    public static Aabb FromCorners(Vec2 a, Vec2 b) => new(
        Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    public static Aabb FromPointBand(Vec2 p, double band)
        => new(p.X - band, p.Y - band, p.X + band, p.Y + band);

    /// <summary>闭区间相交（对应 rstar locate_in_envelope_intersecting：边触即相交）。</summary>
    public bool Intersects(Aabb o)
        => !(MaxX < o.MinX || MinX > o.MaxX || MaxY < o.MinY || MinY > o.MaxY);
}
