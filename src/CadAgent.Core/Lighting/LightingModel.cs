namespace CadAgent.Core;

/// <summary>切片#1：布灯提案数据模型（确定性引擎产出；写图前须人工确认）。</summary>
public sealed record GridRule(Rule Base, double SpacingMm, string Block, string Layer,
    double EdgeOffsetMm, double? MaxSpacingMm, IReadOnlyList<string> ScopeRooms);

public sealed record GridSpec(int Rows, int Cols, double Spacing, double StartX, double StartY);

public sealed record LuminairePoint(double X, double Y, string Block, string Layer,
    bool Nudged, bool SizeKnown);

public sealed record NudgeAudit(double FromX, double FromY, double ToX, double ToY,
    int StepIndex, string Direction, string Reason);

public sealed record ClearanceViolation(string RuleId, double X1, double Y1, double X2, double Y2,
    double Actual, double Required, SemanticClass TargetKind);

public enum ProposalStatus { Proposed, Confirmed, Rejected, Stale, Written }

public sealed record LightingProposal(string RoomId, string SheetId, GridSpec Grid,
    IReadOnlyList<LuminairePoint> Points, string RuleRef,
    IReadOnlyList<ClearanceViolation> Violations, IReadOnlyList<NudgeAudit> Nudges,
    ProposalStatus Status, string SourceHash,
    string? ConfirmedBy = null, DateTimeOffset? ConfirmedTs = null, string? RejectReason = null,
    IReadOnlyList<string>? UnmeasurableObstacles = null);
