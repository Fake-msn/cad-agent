// 注：计划稿写 `using CadAgent.Core.Rules;`，但仓库中 Rules 目录下的 RuleModel.cs 等
// 均声明 `namespace CadAgent.Core`（不存在 CadAgent.Core.Rules 命名空间），
// 该 using 会 CS0234 编译失败——按要求去除；RuleForce 直接取自本命名空间。
namespace CadAgent.Core;

/// <summary>墙几何来源（切片#2 spec §7 优先级：ExplodeCenterline &gt; NativeParams &gt; LayerConvention）。</summary>
public enum WallSource { ExplodeCenterline, NativeParams, LayerConvention }

/// <summary>收敛后的墙段：中心线两点 + 总厚 + 高度（不可得为 null）+ 直弧 + 来源 + 幅面 + 是否多源冲突。</summary>
public sealed record WallSegment(
    string Handle, double X1, double Y1, double X2, double Y2,
    double TotalWidth, double? Height, bool IsArc,
    WallSource Source, string? SheetId, bool SourceConflict);

/// <summary>房间内最大内接轴对齐矩形（null = 旋转/退化，禁止自动布灯）。</summary>
public sealed record InscribeRect(double X, double Y, double Width, double Depth);

[Flags]
public enum RoomCandidateFlags
{
    None = 0,
    Assumed = 1,          // 有房名无闭合墙环：禁止自动布灯
    Rotated = 2,          // 非轴对齐：InscribeRect = null
    Unassigned = 4,       // 房名落点不在任何环内：只列证据不归属
    SourceConflict = 8,   // 墙几何多源冲突，已按优先级取一并披露
    AreaMismatch = 16     // 与图面标注面积偏差 > 20%（只披露，不修正几何）
}

/// <summary>
/// 房间候选（overlay-only，不写图纸、不进 DrawingHash）。置信度上限 0.75 &lt; 闸口 0.8 →
/// 必须人工确认（Confirmed=true + ConfirmedBy）才能被写入型 handler 消费。
/// Polygon 为归一后的世界坐标 [x1,y1,…]（首尾不重复）。
/// </summary>
public sealed record RoomCandidate(
    string Id, string? Name, string? SheetId,
    IReadOnlyList<double> Polygon, InscribeRect? InscribeRect,
    double AreaM2, double Confidence, Provenance Provenance,
    IReadOnlyList<string> EvidenceHandles, RoomCandidateFlags Flags, string PolygonHash,
    bool Confirmed, string? ConfirmedBy, DateTimeOffset? ConfirmedTs,
    // 切片#2 T8：人工驳回（末位可选参数——既有构造点逐字兼容）。Rejected=true 的候选
    // 不得被 confirm 复活（RoomConfirmationService 第二闸），且跨重扫存活（ApplyRoomArtifacts）。
    bool Rejected = false);

/// <summary>障碍集来源（深读优先，图层约定与块指纹兜底）。</summary>
public enum ObstacleSource { Native, Explode, LayerConvention, BlockFingerprint }

/// <summary>
/// 障碍项。GeometryAvailable=false 表示“存在但不可测”（bbox null/退化）——
/// 消费方必须按障碍处理，不得当作无障碍（反假绿关键口径，spec §11）。
/// </summary>
public sealed record ObstacleItem(
    string Handle, SemanticClass Class, string Kind,
    double[]? Bbox, IReadOnlyList<double>? Outline,
    ObstacleSource Source, string? SheetId, bool GeometryAvailable);

/// <summary>净距规则（院标 skill 提供；#1 消费。无配置 → 内置默认并标 rule-source=builtin-default）。
/// 切片#1 加性尾参：Id/Excerpt/Verification/Severity/Scope（Rule YAML 映射，旧 6 参构造逐字兼容）。</summary>
public sealed record ClearanceRule(
    SemanticClass Class, string Kind, double MinDistanceMm,
    string Standard, string Clause, RuleForce Force,
    string? Id = null, string? Excerpt = null, string? Verification = null,
    RuleSeverity Severity = RuleSeverity.Medium, RuleScope? Scope = null);
