namespace CadAgent.Core.Cad.Tarch;

/// <summary>TCH_DIMENSION2 量测串只读视图（记录层 DimensionRun 投影；字段全来自已解出的 TarchDecodedFields，不新增解码）。</summary>
public sealed record TchDimensionRunView(
    double? AnchorX, double? AnchorY, double? DirectionRad, double? DimlineOffset,
    double? ObjectScale, Dimension2ScaleSource? ObjectScaleSource,
    IReadOnlyList<double> Measurements, IReadOnlyList<string> MeasurementLabels,
    string? UnavailableReason);
