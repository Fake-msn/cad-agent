// 切片#6 T1：楼层归属与逐层文字描述的 Core 契约记录（无行为，仅类型声明）。
// 类型名/字段名/顺序与 spec §6（docs/superpowers/specs/2026-12-13-building-storey-description-design.md）逐字一致。
namespace CadAgent.Core;

/// <summary>楼层类别。无解析结果 → Unknown。</summary>
public enum FloorKind { Ground, Basement, Upper, Roof, Equipment, Mezzanine, Refuge, Unknown }

/// <summary>幅面→楼层归属。Floors 为空=未解析；多值=共享图纸（覆盖多个楼层）。
/// Confidence 0.95=规则命中单一层号；0.5=区间/列表或低置信证据；Confirmed=人工确认。</summary>
public sealed record StoreyRecord(
    string SheetId, string? FloorLabel, IReadOnlyList<int> Floors, FloorKind Kind,
    string Evidence, double Confidence, Provenance Provenance,
    bool RequiresConfirmation, bool Confirmed, string? ConfirmedBy, DateTimeOffset? ConfirmedTs);

/// <summary>设计说明中的层数证据（Above/Below 任一可 null）。</summary>
public sealed record FloorEvidence(int? Above, int? Below, string Text, string Handle, double Confidence);

/// <summary>人工权威层数（building.json）。Above/Below 为 null=未录入。</summary>
public sealed record BuildingRecord(int? Above, int? Below, string? ConfirmedBy, DateTimeOffset? ConfirmedTs);

/// <summary>逐层描述模式：Facts=事实模板；Llm=LLM 改写（校验不过退回模板）。</summary>
public enum DescriptionMode { Facts, Llm }

/// <summary>结构化事实模型：每条事实带稳定 FactId 与 source 引用。</summary>
public sealed record BuildingFacts(
    IReadOnlyList<FloorFact> Floors,
    IReadOnlyList<SheetFact> UnassignedSheets,      // 无楼层归属或待确认（含 PendingFloors）
    IReadOnlyList<RoomFact> UnassignedRooms,
    Reconciliation Reconciliation,
    IReadOnlyList<FloorEvidence> DesignNoteEvidence,
    bool RoomsStale);

public sealed record FloorFact(string FactId, int? Number, string Label, FloorKind Kind,
    IReadOnlyList<SheetFact> OwnSheets, IReadOnlyList<SheetFact> SharedSheets,
    IReadOnlyList<RoomFact> Rooms, IReadOnlyList<string> Evidence);

public sealed record SheetFact(string FactId, string SheetId, string Name, string? Number,
    string? Scale, string? Discipline, IReadOnlyList<int> PendingFloors);

public sealed record RoomFact(string FactId, string CandidateId, string Name, double AreaM2,
    string State, IReadOnlyList<int> SharedAcross);

public sealed record Reconciliation(int? AuthoritativeAbove, int? AuthoritativeBelow,
    IReadOnlyList<int> IndependentFloors, IReadOnlyList<int> SharedFloors,
    IReadOnlyList<int> Missing, IReadOnlyList<int> Extra);
// 对账只比较**有编号楼层**；无编号楼层桶（屋面/设备层等）不进 Missing/Extra。

/// <summary>跨 DWG 聚合 schema 预留（本切片只定义 + 读写器 + 往返测试，无跑批）。</summary>
public sealed record ProjectAggregate(
    IReadOnlyList<ProjectAggregateEntry> Drawings, DateTimeOffset BuiltAt);

public sealed record ProjectAggregateEntry(
    string DrawingPath, string SourceHash, IReadOnlyList<StoreyRecord> Storeys,
    IReadOnlyList<string> RoomCandidateIds, int ObstacleCount, string? StoreySourceHash);
