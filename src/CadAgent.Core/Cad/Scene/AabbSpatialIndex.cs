// 项目自实现（对应上游 rstar query 语义 @ e0c34b0）
namespace CadAgent.Core.Cad.Scene;

/// <summary>
/// AABB 空间索引（等价替代上游 rstar RTree 的 <c>locate_in_envelope_intersecting</c> 查询）。
/// R-3：线性扫描 + 闭区间相交（<see cref="Aabb.Intersects"/>），<c>BulkLoad</c> 保持插入序；
/// 查询为纯函数式迭代（不缓存、可重复枚举），产出与上游 rtree 查询的集合语义等价。
/// </summary>
public sealed class AabbSpatialIndex
{
    private readonly (Aabb Box, int Data)[] _items;

    private AabbSpatialIndex((Aabb Box, int Data)[] items) => _items = items;

    /// <summary>按插入序装载条目（保持 <c>(Box, Data)</c> 顺序，不重排）。</summary>
    public static AabbSpatialIndex BulkLoad(IEnumerable<(Aabb Box, int Data)> items)
    {
        ArgumentNullException.ThrowIfNull(items);
        return new AabbSpatialIndex(items.ToArray());
    }

    /// <summary>
    /// 产出所有与 <paramref name="env"/> 闭区间相交条目的 <c>Data</c>，按插入序；
    /// 每次枚举都重新遍历（确定性、可重复）。
    /// </summary>
    public IEnumerable<int> LocateInEnvelopeIntersecting(Aabb env)
    {
        foreach (var (box, data) in _items)
        {
            if (box.Intersects(env))
                yield return data;
        }
    }
}
