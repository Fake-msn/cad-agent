// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/scene_ir/types.rs（子集） @ e0c34b0
namespace CadAgent.Core.Cad.Scene;

/// <summary>
/// 审计用场景切片：实体列表 + 按实体包围盒构建的空间索引
/// （对应上游 <c>SceneEntity</c> 集合与其 rstar RTree 索引，见 R-3）。
/// </summary>
public sealed class NormalizedScene
{
    public NormalizedScene(IReadOnlyList<SceneEntity> entities)
    {
        ArgumentNullException.ThrowIfNull(entities);
        Entities = entities;
        EntityIndex = AabbSpatialIndex.BulkLoad(Entities.Select((e, i) => (e.Bbox, i)));
    }

    /// <summary>场景实体列表（索引 <c>Data</c> 即本列表下标）。</summary>
    public IReadOnlyList<SceneEntity> Entities { get; }

    /// <summary>实体包围盒空间索引（<c>LocateInEnvelopeIntersecting</c> 产出 <see cref="Entities"/> 下标）。</summary>
    public AabbSpatialIndex EntityIndex { get; }
}
