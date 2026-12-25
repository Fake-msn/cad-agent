// T7：dimaudit 服务编排（纯计算零 I/O）+ 输出契约（DimAuditView / DimAuditJson）。
using System.Text.Json;
using System.Text.Json.Serialization;
using CadAgent.Core;
using CadAgent.Core.Cad.DimAudit;
using CadAgent.Core.Cad.Scene;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.DimAudit;

/// <summary>
/// dimaudit 输出视图（顺序即 JSON 键序：status / dimensionCount / dimensionSources /
/// anchorTotal / anchorTruncated / anchorAnomalies / chainTotal / chainTruncated /
/// chainAnomalies / warnings / tarchDecode）。<see cref="DimensionCount"/> 与
/// <see cref="DimensionSources"/> 是 bbox 过滤前（两源去重后）的计数。
/// </summary>
public sealed record DimAuditView(
    string Status,
    int DimensionCount,
    DimSourceCounters DimensionSources,
    int AnchorTotal,
    bool AnchorTruncated,
    IReadOnlyList<DimAnchorAnomaly> AnchorAnomalies,
    int ChainTotal,
    bool ChainTruncated,
    IReadOnlyList<DimChainAnomaly> ChainAnomalies,
    IReadOnlyList<string> Warnings,
    string? TarchDecode);

/// <summary>dimaudit JSON 契约（camelCase + 枚举字符串 + WhenWritingNull；与 TarchJson.Opts 同参但独立实例）。</summary>
public static class DimAuditJson
{
    public static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static string Serialize(DimAuditView view) => JsonSerializer.Serialize(view, Opts);
}

/// <summary>
/// dimaudit 编排（T7）：场景构建 → 尺度上下文 → 普通/TArch 尺寸适配 → 去重合并 →
/// 锚点吸附 + 链式闭合审计。纯计算无 I/O、确定性。
/// status=="degraded"（炸开不可用）→ 场景几何不完整，锚点审计跳过（防缺失约束误报 orphaned），
/// 链式闭合只依赖尺寸集照常。normBbox（PF-2，上游 topology.rs:590-596）先按尺寸几何包围盒
/// 过滤审计集合；DimensionCount/DimensionSources 保持过滤前（去重后）计数。
/// </summary>
public static class DimAuditService
{
    public static DimAuditView Run(
        DrawingSession exploded,
        IReadOnlyList<TarchDecodedRecord> tarchRecords,
        ArchRuleSet rules,
        Aabb? normBbox,
        string status,
        bool tarchDecodeUnavailable,
        IReadOnlyList<string> preWarnings,
        IReadOnlyList<TchGeomRecord>? tchGeometry = null)
    {
        var warnings = new List<string>(preWarnings);
        var (scene, sceneWarnings) = SceneBuilder.Build(exploded, rules, tchGeometry);
        warnings.AddRange(sceneWarnings);
        var scale = ScaleContextBuilder.Build(exploded, scene);
        var ordinary = DimGeomAdapter.AdaptOrdinary(exploded.Doc, scale);
        warnings.AddRange(ordinary.Warnings);
        var tarch = DimGeomAdapter.AdaptTarch(tarchRecords);
        var merge = DimGeomAdapter.Merge(ordinary.Dims, tarch.Dims, ordinary.SkippedNonLinear, ordinary.SkippedAnnotationText);
        warnings.AddRange(tarch.Warnings);
        warnings.AddRange(merge.Warnings);

        // PF-2：--bbox 语义（上游 topology.rs:590-596）——尺寸几何包围盒与规范 bbox 相交者入审计集。
        var auditDims = normBbox is Aabb nb
            ? merge.Dims.Where(d => DimGeomBbox(d).Intersects(nb)).ToList()
            : merge.Dims;

        DimGeomAuditResult audit;
        if (status == "degraded")
        {
            // 炸开不可用→场景几何不完整：锚点审计跳过（防缺失约束误报 orphaned），链式闭合只依赖尺寸集照常。
            var chains = DimAuditEngine.AuditDimChains(auditDims, scale);
            warnings.Add("炸开不可用，场景几何不完整，锚点审计已跳过（链式闭合仍有效）");
            audit = new DimGeomAuditResult(Array.Empty<DimAnchorAnomaly>(), 0, false,
                chains.Anomalies, chains.Total, chains.Truncated);
        }
        else
        {
            audit = DimAuditEngine.RunDimGeomAudit(auditDims, scene, SceneBuilder.ModelSpace, normBbox, scale);
        }
        if (merge.Dims.Count == 0) warnings.Add("未提取到可审计尺寸（普通 DIMENSION 0、TCH_DIMENSION2 0）");

        return new DimAuditView(
            Status: status,
            DimensionCount: merge.Dims.Count,
            DimensionSources: merge.Counters,
            AnchorTotal: audit.AnchorTotal,
            AnchorTruncated: audit.AnchorTruncated,
            AnchorAnomalies: audit.AnchorAnomalies,
            ChainTotal: audit.ChainTotal,
            ChainTruncated: audit.ChainTruncated,
            ChainAnomalies: audit.ChainAnomalies,
            Warnings: warnings,
            TarchDecode: tarchDecodeUnavailable ? "unavailable" : null);
    }

    /// <summary>尺寸几何轴对齐包围盒：DefPoint1/DefPoint2/DimLinePoint/TextXy 四点 min/max。</summary>
    private static Aabb DimGeomBbox(DimGeomRecord d)
    {
        double minX = Math.Min(Math.Min(d.DefPoint1.X, d.DefPoint2.X), Math.Min(d.DimLinePoint.X, d.TextXy.X));
        double minY = Math.Min(Math.Min(d.DefPoint1.Y, d.DefPoint2.Y), Math.Min(d.DimLinePoint.Y, d.TextXy.Y));
        double maxX = Math.Max(Math.Max(d.DefPoint1.X, d.DefPoint2.X), Math.Max(d.DimLinePoint.X, d.TextXy.X));
        double maxY = Math.Max(Math.Max(d.DefPoint1.Y, d.DefPoint2.Y), Math.Max(d.DimLinePoint.Y, d.TextXy.Y));
        return new Aabb(minX, minY, maxX, maxY);
    }
}
