// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/scene_ir/types.rs（子集） @ e0c34b0
namespace CadAgent.Core.Cad.Scene;

/// <summary>
/// 场景切片中的单个实体（上游 <c>scene_ir/types.rs</c> 的 <c>SceneEntity</c> 的子集：
/// 只保留假尺寸审计引擎 / 场景构建器触达的字段）。
/// 注：<see cref="Bbox"/> 取保守超集（弧/圆取整圆外接框，R-2）；
/// <see cref="ProjectedArc"/> 承接非均匀块缩放炸开后的椭圆投影（R-10，防缺约束误报 orphaned）；
/// <see cref="NonplotInSource"/> / <see cref="OccludedByWipeout"/> 对应上游同名来源标记（R-10）。
/// </summary>
public sealed class SceneEntity
{
    /// <summary>大写十六进制句柄（上游 <c>handle_hex</c>）。</summary>
    public required string HandleHex { get; init; }

    /// <summary>DXF 实体类型名（上游 <c>etype</c>，如 <c>LINE</c> / <c>LWPOLYLINE</c> / <c>ELLIPSE</c>）。</summary>
    public required string EType { get; init; }

    /// <summary>有效图层名（R-9：②墙线并入时用规范化层名，其余原始层名）。</summary>
    public required string Layer { get; init; }

    /// <summary>空间名（上游 <c>space</c>，如 <c>Model</c>）。</summary>
    public required string Space { get; init; }

    /// <summary>场景坐标包围盒（R-2 保守超集）。</summary>
    public required Aabb Bbox { get; init; }

    /// <summary>离散化点列（上游 <c>points: Vec&lt;[f64; 2]&gt;</c>）。</summary>
    public IReadOnlyList<Vec2> Points { get; init; } = Array.Empty<Vec2>();

    /// <summary>是否闭合（上游 <c>closed</c>）。</summary>
    public bool Closed { get; init; }

    /// <summary>闭合 bulge 多段线的精确线段（上游 <c>curve_segments</c>）。</summary>
    public IReadOnlyList<PolyCurveSeg>? CurveSegments { get; init; }

    /// <summary>源几何的场景投影（上游 <c>projected_arc</c>，仅圆锥曲线保留）。</summary>
    public ProjectedArc? ProjectedArc { get; init; }

    /// <summary>是否源自不可打印图层（上游 <c>nonplot_in_source</c>，R-10：<c>!(Layer.PlotFlag ?? true)</c>）。</summary>
    public bool NonplotInSource { get; init; }

    /// <summary>是否被更高绘制序的 WIPEOUT 严格遮挡（上游 <c>occluded_by_wipeout</c>；R-10：场景构建恒 false，风险披露）。</summary>
    public bool OccludedByWipeout { get; init; }
}
