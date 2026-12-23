namespace CadAgent.Core;

/// <summary>构件关系面（spec 2026-12-23 §4）——加性新契约，不改 #2/#6/#7/#1 记录。</summary>
public sealed record ComponentFact(
    string FactId, string Handle, string? SheetId, SemanticClass Class,
    string? Name, string? Code, double X, double Y,
    Provenance Provenance, double Confidence, string Evidence);

public sealed record SystemEdge(
    string FactId, string ComponentId, string System, string RuleId,
    Provenance Provenance, double Confidence, string Evidence);

public sealed record RoomEdge(
    string FactId, string ComponentId, string RoomId, string? RoomName, bool RoomConfirmed,
    double Confidence, string Evidence);

public sealed record FloorEdge(
    string FactId, string ComponentId, string SheetId, string? FloorFactId,
    int? FloorNumber, FloorKind? Kind, double Confidence, string Evidence);

public sealed record RelationAmbiguity(
    string Kind, string? Handle, string? SheetId, string Reason, string Evidence);

public sealed record RelationResiduals(
    IReadOnlyList<string> NoSystem, IReadOnlyList<string> NoRoom, IReadOnlyList<string> NoFloor);

public sealed record RelationFacts(
    int Version,
    string DrawingName,
    IReadOnlyDictionary<string, string> SourceHashes,
    IReadOnlyList<ComponentFact> Components,
    IReadOnlyList<SystemEdge> SystemEdges,
    IReadOnlyList<RoomEdge> RoomEdges,
    IReadOnlyList<FloorEdge> FloorEdges,
    IReadOnlyList<RelationAmbiguity> Ambiguities,
    RelationResiduals Residuals,
    IReadOnlyList<string> Warnings);
