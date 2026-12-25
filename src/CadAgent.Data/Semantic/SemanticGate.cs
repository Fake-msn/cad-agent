using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>
/// 真实语义闸口：每个所需类须在叠加层存在 Confidence≥minConfidence 的标注，
/// 否则拒绝并提示先 semantic scan/map 确认（诚实降级：低置信推断不放行）。
/// </summary>
public sealed class SemanticGate : ISemanticContextGate
{
    private readonly SemanticOverlay _overlay;
    private readonly double _minConfidence;

    public SemanticGate(SemanticOverlay overlay, double minConfidence = 0.8)
    {
        _overlay = overlay;
        _minConfidence = minConfidence;
    }

    public GateDecision Check(IReadOnlyList<SemanticClass> required)
    {
        foreach (var cls in required)
            if (!Satisfied(cls, targetHandle: null, sheetId: null))
                return new GateDecision(false,
                    $"缺少语义 {cls}（需置信度≥{_minConfidence}，请先 semantic scan/map 确认）");
        return new GateDecision(true, "");
    }

    /// <summary>
    /// 实体级（计划 3a）：目标句柄须携带每个所需类的 ≥minConfidence 标注（禁触区精确到实体）；
    /// targetHandle null → 操作级退化。两参委托三参 sheetId=null（legacy 无作用域，行为保持）。
    /// </summary>
    public GateDecision CheckContext(IReadOnlyList<SemanticClass> required, string? targetHandle)
        => CheckContext(required, targetHandle, sheetId: null);

    /// <summary>
    /// 幅面作用域（T4）：sheetId 非 null 时标注须 SheetId==sheetId（同幅确认）
    /// 或 SheetId==null（legacy 全局标注兼容放行）且置信≥min——A 幅面确认不得放行 B 幅面操作。
    /// targetHandle null → 操作级同幅过滤；sheetId null → 与两参完全一致（legacy）。
    /// </summary>
    public GateDecision CheckContext(IReadOnlyList<SemanticClass> required, string? targetHandle, string? sheetId)
    {
        // 作用域谓词：sheetId null=不限制；标注 SheetId null=旧数据全局（legacy 兼容）
        string scope = sheetId == null ? "" : $"（幅面 {sheetId} 作用域）";
        if (targetHandle == null)
        {
            foreach (var cls in required)
                if (!Satisfied(cls, targetHandle: null, sheetId))
                    return new GateDecision(false,
                        $"缺少语义 {cls}{scope}（需置信度≥{_minConfidence}，请先 semantic scan/map 确认）");
            return new GateDecision(true, "");
        }
        foreach (var cls in required)
            if (!Satisfied(cls, targetHandle, sheetId))
                return new GateDecision(false,
                    $"实体 {targetHandle} 缺少语义 {cls}{scope}（需置信度≥{_minConfidence}，请先 semantic scan/map 确认）");
        return new GateDecision(true, "");
    }

    /// <summary>
    /// 语义满足判定：标注命中（幅面作用域同口径），或——操作级（targetHandle null）且 cls==Room——
    /// 已确认的人工房间候选视为 Room 语义（manual-room spec §6/§8：确认链 → Room 标注 → SemanticGate 过
    /// → layout-lighting 放行；RoomConfirmationService.Confirm 只改候选 Confirmed 标记，不重复写标注）。
    /// 置信度与幅面作用域同标注口径；待确认 / 已驳回 / 低于闸口一律不算（fail-closed 不变）。
    /// 实体级（targetHandle 非空）仍只认实体标注（房间是区域而非图元）。
    /// </summary>
    private bool Satisfied(SemanticClass cls, string? targetHandle, string? sheetId)
    {
        bool AnnInScope(SemanticAnnotation a) => sheetId == null || a.SheetId == null || a.SheetId == sheetId;
        if (targetHandle == null)
        {
            if (_overlay.Annotations.Any(a => a.Class == cls && a.Confidence >= _minConfidence && AnnInScope(a)))
                return true;
            return cls == SemanticClass.Room && _overlay.RoomCandidates.Any(c =>
                c.Confirmed && !c.Rejected && c.Confidence >= _minConfidence
                && (sheetId == null || c.SheetId == null || c.SheetId == sheetId));
        }
        return _overlay.Annotations.Any(a => a.TargetHandle == targetHandle && a.Class == cls
            && a.Confidence >= _minConfidence && AnnInScope(a));
    }
}
