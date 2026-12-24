// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/scene_ir/mat2d.rs @ e0c34b0
namespace CadAgent.Core.Cad.Scene;

/// <summary>
/// 闭合 bulge 多段线的精确几何段（对应上游 <c>mat2d.rs:19-23</c> 的
/// <c>enum PolyCurveSeg { Line([f64;2],[f64;2]), Arc(ProjectedArc), Shallow(ProjectedArc,[[f64;2];2]) }</c>）。
/// </summary>
public abstract record PolyCurveSeg
{
    /// <summary>直线段（上游 <c>Line(a, b)</c>）。</summary>
    public sealed record Line(Vec2 A, Vec2 B) : PolyCurveSeg;

    /// <summary>
    /// 完整椭圆弧段（上游 <c>Arc(ProjectedArc)</c>）。
    /// 注：C# 禁止成员与封闭类型同名（CS0542），故位置属性不能命名为 <c>Arc</c>，改名为
    /// <see cref="ProjectedArc"/>（构造形状仍为 <c>new PolyCurveSeg.Arc(projectedArc)</c>）。
    /// </summary>
    public sealed record Arc(ProjectedArc ProjectedArc) : PolyCurveSeg;

    /// <summary>
    /// 浅弧（端点间弦段，上游 <c>Shallow(ProjectedArc, [a, b])</c>）。
    /// 显式声明 <see cref="Arc"/> 属性以消解与同级嵌套类型 <see cref="Arc"/> 的同名歧义（CS8866），
    /// 构造形状与成员名保持不变：<c>new PolyCurveSeg.Shallow(arc, a, b)</c>、<c>shallow.Arc</c>。
    /// </summary>
    public sealed record Shallow(ProjectedArc Arc, Vec2 A, Vec2 B) : PolyCurveSeg
    {
        public new ProjectedArc Arc { get; init; } = Arc;
    }
}
