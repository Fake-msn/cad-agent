using System;
using System.Collections.Generic;

namespace CadAgent.Core.Cad.Tarch;

/// <summary>写侧丢弃项的处置级别。</summary>
public enum TchLossDisposition
{
    /// <summary>不丢弃。</summary>
    None,

    /// <summary>内容级丢失：写前闸必须 fail-closed（不产出目标文件）。</summary>
    HardReject,

    /// <summary>装饰/关联性有损：放行，但必须把实际丢弃清单回传调用方（不允许静默）。</summary>
    RegisterLoss,
}

/// <summary>
/// 一条会被写侧丢弃的项（实体 / 非图形对象 / 表条目）。
/// </summary>
public sealed record TchDroppedItem(
    string Layer,
    string TypeFullName,
    ulong Handle,
    string Reason,
    TchLossDisposition Disposition)
{
    /// <summary>
    /// 归属该丢弃项的连带对象句柄（其扩展字典及字典内条目，含嵌套字典）：
    /// 写侧丢弃主体时一并丢失，门禁② 对象层对账按归属豁免，无法归属的缺失一律判失败。
    /// </summary>
    public IReadOnlyList<ulong> CollateralHandles { get; init; } = Array.Empty<ulong>();
}

/// <summary>
/// 写侧丢弃项的处置政策。
/// 分级口径：内容丢失（整实体 / 整表 / 整对象 / 表条目）必拒；
/// 装饰性与关联性有损（视觉样式、尺寸关联）登记放行并强制回传。
/// </summary>
public static class TchWritebackLossPolicy
{
    /// <summary>
    /// 登记放行的有损类型（装饰性与关联性）：视觉样式、尺寸关联。
    /// 其余任何会被写侧丢弃的类型一律按内容级丢失处理（写前闸 fail-closed）。
    /// </summary>
    private static readonly HashSet<string> RegisterLossTypes = new(StringComparer.Ordinal)
    {
        "ACadSharp.Objects.VisualStyle",
        "ACadSharp.Objects.DimensionAssociation",
    };

    /// <summary>按类型全名判定处置级别（未知类型按内容级丢失从严处理）。</summary>
    public static TchLossDisposition Classify(string typeFullName)
        => typeFullName is not null && RegisterLossTypes.Contains(typeFullName)
            ? TchLossDisposition.RegisterLoss
            : TchLossDisposition.HardReject;
}
