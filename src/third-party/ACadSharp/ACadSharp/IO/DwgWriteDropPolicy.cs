using System;
using System.Collections.Generic;
using ACadSharp.Entities;
using ACadSharp.Entities.Mechanical;
using ACadSharp.Objects;
using ACadSharp.Objects.AEC;
using ACadSharp.Objects.Evaluations;
using ACadSharp.Tables;

namespace ACadSharp.IO;

/// <summary>
/// 写侧丢弃判定（CadAgent 补丁，非上游代码）：把 <c>DwgObjectWriter</c> 的三条丢弃分支
/// （实体 <c>isEntitySupported</c> / 对象 <c>skipEntry</c> / 表条目 <c>writeEntries</c>）提取为
/// 纯函数，供写侧与写前闸共用同一判定（零漂移）。判定口径与写侧完全一致：
/// 实体层 Invalid / Unsupported 会被丢弃；对象层 Invalid 照写不丢，FlagGated / Unsupported 会被跳过；
/// 表条目层 Invalid / Unsupported 会被丢弃。
/// </summary>
public static class DwgWriteDropPolicy
{
    /// <summary>实体层丢弃分类。</summary>
    public enum EntityDropKind
    {
        /// <summary>写侧保留。</summary>
        None,

        /// <summary><c>IsValid(DWG, version)</c> 为假 → 写侧丢弃（Warning）。</summary>
        Invalid,

        /// <summary>写侧不支持的类型/版本组合 → 丢弃（NotImplemented）。</summary>
        Unsupported,
    }

    /// <summary>对象层丢弃分类。</summary>
    public enum ObjectDropKind
    {
        /// <summary>写侧保留。</summary>
        None,

        /// <summary><c>IsValid(DWG, version)</c> 为假 → 写侧**照写**（不丢弃）。</summary>
        Invalid,

        /// <summary>受写侧开关门控（开关关闭则跳过）。</summary>
        FlagGated,

        /// <summary>写侧无条件跳过。</summary>
        Unsupported,
    }

    /// <summary>表条目层丢弃分类。</summary>
    public enum TableEntryDropKind
    {
        /// <summary>写侧保留。</summary>
        None,

        /// <summary><c>IsValid(DWG, version)</c> 为假 → 写侧丢弃（Warning）。</summary>
        Invalid,

        /// <summary>写侧 <c>writeEntries</c> 未实现的条目类型 → 丢弃（NotImplemented）。</summary>
        Unsupported,
    }

    /// <summary>实体是否会被写侧丢弃，以及原因（<see cref="EntityDropKind.None"/> 时为空串）。</summary>
    public static EntityDropKind GetEntityDrop(
        Entity entity, ACadVersion version, bool writeShapes, out string reason)
    {
        reason = string.Empty;
        if (entity is null)
        {
            reason = "Invalid entity <null>";
            return EntityDropKind.Invalid;
        }

        if (!entity.IsValid(CadFileFormat.DWG, version, out IList<string> errors))
        {
            reason = $"Invalid entity {entity.GetType().FullName} with handle {entity.Handle}"
                + (errors is { Count: > 0 } ? $"（{string.Join("; ", errors)}）" : string.Empty);
            return EntityDropKind.Invalid;
        }

        switch (entity)
        {
            case Shape when !writeShapes:
                reason = $"Entity type not implemented {entity.GetType().FullName} with handle {entity.Handle}（Shape 需 WriteShapes=true）";
                return EntityDropKind.Unsupported;
            case TableEntity when version < ACadVersion.AC1024:
                reason = $"Entity type not implemented {entity.GetType().FullName} with handle {entity.Handle}（{version} 不支持 TableEntity，需 AC1024+）";
                return EntityDropKind.Unsupported;
            case ACadSharp.Entities.AecEntities.Wall:
            case MechanicalEntity:
            case Surface:
                reason = $"Entity type not implemented {entity.GetType().FullName} with handle {entity.Handle}";
                return EntityDropKind.Unsupported;
            default:
                return EntityDropKind.None;
        }
    }

    /// <summary>
    /// 写侧无写出实现、须靠读侧捕获的原始字节直通写回的对象类（按 DxfName）：
    /// 目前仅 <c>VISUALSTYLE</c>。读侧为该类对象捕获原始数据区 + 句柄流位长（MC），写侧原样写回。
    /// </summary>
    public static bool IsRawPassthroughClass(string dxfName)
        => string.Equals(dxfName, "VISUALSTYLE", StringComparison.OrdinalIgnoreCase);

    /// <summary>非图形对象是否会被写侧跳过，以及原因（<see cref="ObjectDropKind.None"/> 时为空串）。</summary>
    public static ObjectDropKind GetObjectDrop(
        NonGraphicalObject entry, ACadVersion version, bool writeXRecords, bool writeDynamicParameters, out string reason,
        bool rawPassthroughAvailable = false)
    {
        reason = string.Empty;
        if (entry is null)
        {
            reason = "Invalid object <null>";
            return ObjectDropKind.Invalid;
        }

        if (!entry.IsValid(CadFileFormat.DWG, version, out IList<string> errors))
        {
            reason = $"Invalid object {entry.GetType().FullName} with handle {entry.Handle}"
                + (errors is { Count: > 0 } ? $"（{string.Join("; ", errors)}）" : string.Empty);
            return ObjectDropKind.Invalid;
        }

        switch (entry)
        {
            // DimensionAssociation 不在此列：写侧已实现 writeDimensionAssociation（与读侧 readDimensionAssociation 对称），
            // 字段级保真由门禁② 对象层指纹兜底。
            case EvaluationGraph when !writeDynamicParameters:
            case BlockRepresentationData when !writeDynamicParameters:
            case DynamicBlockPurgePreventer when !writeDynamicParameters:
                reason = $"Object skipped by write flag（WriteDynamicBlockData=false）: {entry.GetType().FullName} with handle {entry.Handle}";
                return ObjectDropKind.FlagGated;
            case XRecord when !writeXRecords:
                reason = $"Object skipped by write flag（WriteXRecords=false）: {entry.GetType().FullName} with handle {entry.Handle}";
                return ObjectDropKind.FlagGated;
            case VisualStyle when !rawPassthroughAvailable:
                reason = $"Object type not implemented {entry.GetType().FullName} with handle {entry.Handle}（无原始字节直通载荷）";
                return ObjectDropKind.Unsupported;
            case VisualStyle:
                return ObjectDropKind.None;
            case AecWallStyle:
            case AecCleanupGroup:
            case AecBinRecord:
            case UnknownNonGraphicalObject:
            case ProxyObject:
                reason = $"Object type not implemented {entry.GetType().FullName} with handle {entry.Handle}";
                return ObjectDropKind.Unsupported;
            default:
                return ObjectDropKind.None;
        }
    }

    /// <summary>表条目是否会被写侧丢弃，以及原因（<see cref="TableEntryDropKind.None"/> 时为空串）。</summary>
    public static TableEntryDropKind GetTableEntryDrop(TableEntry entry, ACadVersion version, out string reason)
    {
        reason = string.Empty;
        if (entry is null)
        {
            reason = "Table entry <null> is not valid";
            return TableEntryDropKind.Invalid;
        }

        if (!entry.IsValid(CadFileFormat.DWG, version, out IList<string> errors))
        {
            reason = $"{entry.GetType().FullName} with name {entry.Name} is not valid for version {version}."
                + (errors is { Count: > 0 } ? $"（{string.Join("; ", errors)}）" : string.Empty);
            return TableEntryDropKind.Invalid;
        }

        switch (entry)
        {
            case AppId:
            case BlockRecord:
            case Layer:
            case LineType:
            case TextStyle:
            case UCS:
            case View:
            case DimensionStyle:
            case VPort:
                return TableEntryDropKind.None;
            default:
                reason = $"Table entry not implemented : {entry.GetType().FullName}";
                return TableEntryDropKind.Unsupported;
        }
    }

    /// <summary>文档注册表中的全部对象（含实体与表条目；顺序不保证，调用方需自行排序）。</summary>
    public static IReadOnlyList<CadObject> AllObjects(CadDocument doc)
    {
        if (doc is null)
        {
            return Array.Empty<CadObject>();
        }

        var list = new List<CadObject>();
        foreach (CadObject item in doc.AllCadObjects)
        {
            list.Add(item);
        }
        return list;
    }
}
