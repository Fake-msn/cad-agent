// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/dim_audit.rs @ e0c34b0（结构体区 29-115）
namespace CadAgent.Core.Cad.DimAudit;

using CadAgent.Core.Cad.Scene;

public enum DimAnchorKind { AnchorSnapDrift, AnchorOrphaned }
public enum DimChainKind { ChainGap, ChainOverlap, ChainSumMismatch }
public enum DimChainIntervalKind { StartGap, InternalGap, EndGap, Overlap }
public enum DimSeverity { High, Medium, Low }

public static class DimAuditLimits
{
    public const int MaxDimAnchorAnomalies = 200;
    public const int MaxDimChainAnomalies = 100;
}

/// <summary>线性/对齐尺寸几何（对应上游 DimGeomRecord，dim_audit.rs:99-114）。</summary>
public sealed record DimGeomRecord(
    string Handle, string Layer, Vec2 TextXy, Vec2 DefPoint1, Vec2 DefPoint2,
    Vec2 DimLinePoint, Vec2 AxisU, string Shown, double MeasuredCad, double? ParsedShown);

/// <summary>锚点异常（对应上游 DimAnchorAnomaly，dim_audit.rs:34-56）。</summary>
public sealed record DimAnchorAnomaly(
    string Handle, string Layer, double X, double Y, string Shown, double MeasuredCad,
    string AnchorWhich, Vec2 AnchorPoint, double? AxisDriftCad, double? AxisDriftMm,
    string? NearestHandle, string? NearestLayer, DimAnchorKind Kind, DimSeverity Severity);

/// <summary>断链区间（对应上游 DimChainInterval，dim_audit.rs:59-68）。</summary>
public sealed record DimChainInterval(DimChainIntervalKind Kind, Vec2 StartXy, Vec2 EndXy, double SpanCad);

/// <summary>链式异常（对应上游 DimChainAnomaly，dim_audit.rs:71-97）。</summary>
public sealed record DimChainAnomaly(
    string TotalHandle, string TotalLayer, double X, double Y, string TotalShown,
    double TotalMeasuredCad, double? TotalParsed, IReadOnlyList<string> SubHandles,
    IReadOnlyList<string> SubShown, double SubSumMeasuredCad, double? SubSumParsed,
    double GeometricDiffCad, double? DisplayedDiff, double AxisDeg,
    IReadOnlyList<DimChainInterval> Intervals, DimChainKind Kind, DimSeverity Severity);

/// <summary>审计结果（对应上游 DimGeomAuditResult，dim_audit.rs:117-124）。</summary>
public sealed record DimGeomAuditResult(
    IReadOnlyList<DimAnchorAnomaly> AnchorAnomalies, int AnchorTotal, bool AnchorTruncated,
    IReadOnlyList<DimChainAnomaly> ChainAnomalies, int ChainTotal, bool ChainTruncated)
{
    public static DimGeomAuditResult Empty { get; } = new(
        Array.Empty<DimAnchorAnomaly>(), 0, false, Array.Empty<DimChainAnomaly>(), 0, false);
}
