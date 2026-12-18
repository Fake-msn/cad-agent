using System.Globalization;

namespace CadAgent.Core;

/// <summary>②建筑信息读出覆盖状态（spec §2 不变量 4）。</summary>
public enum ArchCoverage { Exploded, Partial, Degraded }

/// <summary>围护与垂直交通元素种类（spec §4 EnvelopeFact.Kind）。</summary>
public enum ArchElementKind { Wall, CurtainWall, Door, Window, Opening, Column, Stair, Elevator, PipeWell }

/// <summary>房间功能分类（spec §5.2；电气相关房间单列）。</summary>
public enum RoomFunction { Unknown, Shop, Office, Stair, Toilet, ElectricalRoom, FireControl, EquipmentRoom, Garage, Other }

/// <summary>置信度口径沿用 #6（0.95 规则命中单值 / 0.5 推断）。</summary>
public static class ArchConfidence
{
    public const double Rule = 0.95;
    public const double Inferred = 0.5;
}

/// <summary>包围盒。必须用记录而非 ValueTuple——System.Text.Json 默认不序列化 ValueTuple 字段。</summary>
public sealed record ArchBbox(double MinX, double MinY, double MaxX, double MaxY);

public sealed record ArchPoint(double X, double Y);

public sealed record ArchResidualClass(string ClassName, int Count);

/// <summary>稳定 FactId：kind:幅面:句柄（无句柄时退化为序号）。</summary>
public static class ArchFactId
{
    public static string For(string kind, string? sheetId, string? handle, int ordinal) =>
        $"{kind}:{sheetId ?? "-"}:{handle ?? ordinal.ToString(CultureInfo.InvariantCulture)}";
}

public sealed record ElevationFact(
    string FactId, string? SheetId, string Text, double ValueMeters, string? Handle,
    double Confidence, Provenance Provenance);

public sealed record StoreyHeightFact(
    string FactId, int? FloorNumber, double ElevationMeters, double? HeightMeters, string? SheetId,
    string Evidence, double Confidence, Provenance Provenance);

public sealed record RoomDetailFact(
    string FactId, string? Name, double? AreaM2, RoomFunction Function, bool ElectricalRelevant,
    string? SheetId, string? Handle, ArchPoint? Centroid, ArchBbox? Bbox,
    string Evidence, double Confidence, Provenance Provenance);

public sealed record AxisFact(
    string FactId, string? Label, bool IsHorizontal, double Position, IReadOnlyList<double> Spans,
    string? SheetId, string? Handle, IReadOnlyList<string> DimensionEvidence,
    double Confidence, Provenance Provenance);

public sealed record EnvelopeFact(
    string FactId, ArchElementKind Kind, string Layer, string? SheetId, string? Handle,
    ArchBbox? Bbox, string Evidence, double Confidence, Provenance Provenance);

public sealed record LegendDefFact(
    string FactId, string Code, string? Description, int? DeclaredCount, string? SheetId, string? Handle,
    string Evidence, double Confidence, Provenance Provenance);

public sealed record LegendInstanceFact(
    string FactId, string Code, string? SheetId, int? FloorNumber, int Count,
    IReadOnlyList<string> SampleHandles, int? DeclaredCount, int? Delta,
    string Evidence, double Confidence, Provenance Provenance);

public sealed record ArchResiduals(
    int OriginalTchCount, int ResidualTchCount, IReadOnlyList<ArchResidualClass> ResidualClasses);

public sealed record ArchFacts(
    IReadOnlyList<StoreyRecord> Storeys,
    IReadOnlyList<FloorEvidence> DesignNoteEvidence,
    IReadOnlyList<ElevationFact> Elevations,
    IReadOnlyList<StoreyHeightFact> StoreyHeights,
    IReadOnlyList<RoomDetailFact> Rooms,
    IReadOnlyList<AxisFact> Axes,
    IReadOnlyList<EnvelopeFact> Envelope,
    IReadOnlyList<LegendDefFact> LegendDefs,
    IReadOnlyList<LegendInstanceFact> LegendInstances,
    IReadOnlyList<string> UnassignedRoomTexts,
    IReadOnlyList<string> AmbiguousAxisLabels,
    ArchResiduals Residuals,
    ArchCoverage Coverage,
    IReadOnlyList<string> Warnings);
