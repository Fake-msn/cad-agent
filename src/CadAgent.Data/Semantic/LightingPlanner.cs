using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>规划结果：提案或跳过原因（不猜——缺规则/不合格房间只披露原因，不造提案）。</summary>
public sealed record PlanResult(LightingProposal? Proposal, string? SkipReason);

/// <summary>
/// 切片#1：房间→布灯提案装配（纯函数）。房间必须已确认且有内接矩形；排布规则必须唯一匹配；
/// 行列公式与 layout-lighting 逐字一致；点位行主序逐点净距校核+确定性微调；
/// GeometryAvailable=false 的障碍记入 UnmeasurableObstacles 披露（不得当无障碍）。
/// </summary>
public static class LightingPlanner
{
    public static PlanResult Plan(RoomCandidate room, IReadOnlyList<ObstacleItem> obstacles,
        IReadOnlyList<GridRule> gridRules, IReadOnlyList<ClearanceRule> clearanceRules,
        string sourceHash, double blockHalfSize)
    {
        if (room.Rejected) return Skip("房间已驳回");
        if (!room.Confirmed) return Skip("房间未确认");
        if ((room.Flags & RoomCandidateFlags.Assumed) != 0) return Skip("房间标记 Assumed（无闭合墙环，禁止自动布灯）");
        if ((room.Flags & RoomCandidateFlags.Rotated) != 0 || room.InscribeRect is null)
            return Skip("房间无内接矩形（旋转/退化，禁止自动布灯）");
        var rect = room.InscribeRect;
        if (rect.Width <= 0 || rect.Depth <= 0) return Skip("内接矩形退化（宽或深 ≤ 0）");
        if (blockHalfSize < 0) return Skip("halfSize 不能为负（blockHalfSize<0，不猜）");

        var matched = gridRules.Where(g => Matches(g, room)).ToList();
        if (matched.Count == 0) return Skip("无匹配排布规则（scopeRooms 不含该房间名）");
        var narrow = matched.Where(g => g.ScopeRooms.Count > 0).ToList();
        if (narrow.Count == 1) matched = narrow;
        else if (narrow.Count > 1) return Skip("排布规则并列（多条 scopeRooms 规则同时命中）");
        else if (matched.Count > 1) return Skip("排布规则并列（多条通配规则同时命中）");
        var grid = matched[0];

        int cols = 0, rows = 0;
        for (double px = rect.X + grid.EdgeOffsetMm; px < rect.X + rect.Width; px += grid.SpacingMm) cols++;
        for (double py = rect.Y + grid.EdgeOffsetMm; py < rect.Y + rect.Depth; py += grid.SpacingMm) rows++;
        if (cols == 0 || rows == 0) return Skip("区域小于间距，无可用点位");

        bool sizeKnown = blockHalfSize > 0;
        var unmeasurable = obstacles.Where(o => !o.GeometryAvailable || o.Bbox is null || o.Bbox.Length < 6)
            .Select(o => o.Handle).Distinct().OrderBy(h => h, StringComparer.Ordinal).ToList();

        var points = new List<LuminairePoint>();
        var nudges = new List<NudgeAudit>();
        var remaining = new List<ClearanceViolation>();
        for (int r = 0; r < rows; r++)
        {
            for (int c = 0; c < cols; c++)
            {
                double x = rect.X + grid.EdgeOffsetMm + c * grid.SpacingMm;
                double y = rect.Y + grid.EdgeOffsetMm + r * grid.SpacingMm;
                var p = new LuminairePoint(x, y, grid.Block, grid.Layer, false, sizeKnown);
                var solved = NudgeSolver.TrySolve(p, blockHalfSize, grid.SpacingMm,
                    obstacles, points, clearanceRules);
                points.Add(solved.Point);
                if (solved.Audit is not null) nudges.Add(solved.Audit);
                remaining.AddRange(solved.Remaining);
            }
        }

        string ruleRef = grid.Base.Id;
        if (!sizeKnown) ruleRef += "；净距按灯具中心计算（块几何不可得）";
        // Ruling R30：间距超上限仅校核披露——不改点位、不跳过（spec「仅校核披露」）。
        if (grid.MaxSpacingMm is double mx && grid.SpacingMm > mx)
            ruleRef += $"；间距 {grid.SpacingMm:F0} 超上限 {mx:F0}（仅披露，不改点位）";
        var proposal = new LightingProposal(room.Id, room.SheetId ?? "",
            new GridSpec(rows, cols, grid.SpacingMm, rect.X + grid.EdgeOffsetMm, rect.Y + grid.EdgeOffsetMm),
            points, ruleRef, remaining, nudges, ProposalStatus.Proposed, sourceHash,
            null, null, null, unmeasurable);
        return new PlanResult(proposal, null);
    }

    private static bool Matches(GridRule g, RoomCandidate room)
    {
        if (g.ScopeRooms.Count == 0) return true;
        return room.Name is not null &&
               g.ScopeRooms.Any(n => string.Equals(n, room.Name, StringComparison.OrdinalIgnoreCase));
    }

    private static PlanResult Skip(string reason) => new(null, reason);
}
