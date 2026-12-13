using System.Globalization;
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli;

/// <summary>
/// 切片#1：布灯提案编排（spec §5）。propose 确定性生成提案（先落盘后审计）；
/// proposals 只读；confirm 确认/驳回/幂等/Mandatory 拒确认/Stale（Ruling R20）；
/// write 写图（Ruling R20）：计划生成→复用 run 引擎→返回 0 才转 Written+审计。
/// 规则来源：agentDir/rules（--rules 覆盖）+ 内置净距种子
/// （诚实标注 project-local）。
/// </summary>
public static partial class CommandRouter
{
    internal static string LightingProposalPath(string agentDir) =>
        Path.Combine(agentDir, "lighting-proposals.json");

    private static int Lighting(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 2)
        {
            stderr.WriteLine("lighting 需要子命令: propose|proposals|confirm|write");
            return 1;
        }
        return positional[1] switch
        {
            "propose" => LightingPropose(args, agentDir, session, stdout, stderr),
            "proposals" => LightingProposals(args, agentDir, session, stdout, stderr),
            "confirm" => LightingConfirm(args, agentDir, session, stdout, stderr),
            "write" => LightingWrite(args, agentDir, session, stdout, stderr),
            _ => UnknownLightingSubcommand(positional[1], stderr),
        };
    }

    private static int UnknownLightingSubcommand(string sub, TextWriter stderr)
    {
        stderr.WriteLine($"未知 lighting 子命令: {sub}（可用: propose|proposals|confirm|write）");
        return 1;
    }

    private static int LightingPropose(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string? roomFilter = GetOption(args, "--room");
        double halfSize = 0;
        if (GetOption(args, "--half-size") is string hs &&
            (!double.TryParse(hs, NumberStyles.Float, CultureInfo.InvariantCulture, out halfSize) || halfSize < 0))
        {
            stderr.WriteLine($"无法解析 --half-size: {hs}（须为非负数）");
            return 1;
        }
        string rulesDir = GetOption(args, "--rules") ?? Path.Combine(agentDir, "rules");

        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        string overlayPath = SemanticOverlayPath(agentDir);
        var overlay = LoadOrReject(() => SemanticOverlay.Load(overlayPath), overlayPath, session, audit, op, stderr);
        if (overlay is null) return 1;

        IReadOnlyList<GridRule> gridRules;
        IReadOnlyList<ClearanceRule> clearance;
        try
        {
            gridRules = LightingRuleLoader.LoadGridRules(rulesDir);
            var extra = Directory.Exists(rulesDir)
                ? ClearanceRuleLoader.LoadDirectory(rulesDir)
                : Array.Empty<ClearanceRule>();
            clearance = ClearanceRuleLoader.LoadBuiltin().Concat(extra).ToList();
        }
        catch (InvalidRuleException ex)
        {
            stderr.WriteLine($"规则加载失败: {ex.Message}");
            return 1;
        }

        // 不做 Confirmed/Rejected 预过滤：候选（含未确认/已驳回）一律交 LightingPlanner，
        // 由它逐房间披露跳过原因（skip\t<id>\t<reason>，如“房间未确认”）——缺输入只披露不猜。
        var rooms = overlay.RoomCandidates
            .Where(r => roomFilter is null || string.Equals(r.Id, roomFilter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.Id, StringComparer.Ordinal)
            .ToList();
        if (roomFilter is not null && rooms.Count == 0)
        {
            stderr.WriteLine($"房间不存在: {roomFilter}（--room 未在 overlay 中找到该 Id）");
            return 1;
        }

        var fresh = new List<LightingProposal>();
        var skips = new List<string>();
        foreach (var room in rooms)
        {
            var obstacles = overlay.Obstacles
                .Where(o => room.SheetId is null || o.SheetId is null ||
                            string.Equals(o.SheetId, room.SheetId, StringComparison.Ordinal))
                .ToList();
            string hash = LightingProposalStore.ComputeSourceHash(room, obstacles);
            var result = LightingPlanner.Plan(room, obstacles, gridRules, clearance, hash, halfSize);
            if (result.Proposal is null) { skips.Add($"{room.Id}\t{result.SkipReason}"); continue; }
            fresh.Add(result.Proposal);
        }

        string proposalPath = LightingProposalPath(agentDir);
        if (fresh.Count > 0)
        {
            var merged = new List<LightingProposal>();
            if (roomFilter is not null)
            {
                try { merged.AddRange(LightingProposalStore.Load(proposalPath)); }
                catch (Exception ex)
                {
                    // Ruling R28⑤：--room 合并对损坏提案文件不静默——记 intake-rejected +
                    // stderr 披露，按未录入继续合并（既有损坏由 proposals 子命令暴露）。
                    audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                        "lighting", "intake-rejected", proposalPath,
                        JsonSerializer.Serialize(new { Error = ex.Message, File = proposalPath }), "", "", "", ""));
                    stderr.WriteLine($"既有提案文件损坏，按未录入合并: {ex.Message}");
                }
                merged.RemoveAll(p => fresh.Any(f => string.Equals(f.RoomId, p.RoomId, StringComparison.OrdinalIgnoreCase)));
            }
            merged.AddRange(fresh);
            merged = merged.OrderBy(p => p.RoomId, StringComparer.Ordinal).ToList();

            try
            {
                LightingProposalStore.Save(proposalPath, merged);        // 先落盘后审计：失败不记账
            }
            catch (Exception ex)
            {
                stderr.WriteLine($"提案落盘失败: {ex.Message}");
                return 1;
            }
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "lighting", "lighting-proposed", proposalPath,
                JsonSerializer.Serialize(new { count = rooms.Count, proposed = fresh.Count, skipped = skips.Count }),
                "", "", "", ""));
        }
        foreach (var s in skips) stdout.WriteLine($"skip\t{s}");
        if (fresh.Count == 0)
        {
            // Ruling R28⑥：全量零提案不清空既有——不 Save、不记 lighting-proposed，只披露。
            stdout.WriteLine("无新提案，保留既有提案文件");
        }
        stdout.WriteLine(JsonSerializer.Serialize(new
        {
            proposed = fresh.Count,
            skipped = skips.Count,
            rooms = fresh.Select(p => new
            {
                roomId = p.RoomId, points = p.Points.Count,
                nudges = p.Nudges.Count, violations = p.Violations.Count,
            }),
        }, SemanticJsonOpts));
        return fresh.Count == 0 ? 2 : 0;
    }

    private static int LightingProposals(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string path = LightingProposalPath(agentDir);
        List<LightingProposal> rows;
        try
        {
            rows = LightingProposalStore.Load(path);
        }
        catch (Exception ex)
        {
            using (var audit = OpenAudit(agentDir))
            {
                var op = Identity(agentDir).Current;
                audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                    "lighting", "intake-rejected", path,
                    JsonSerializer.Serialize(new { Error = ex.Message, File = path }), "", "", "", ""));
            }
            stderr.WriteLine(ex.Message);
            return 1;
        }

        if (args.Contains("--json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                proposals = rows.Select(p => new
                {
                    roomId = p.RoomId, sheetId = p.SheetId, status = p.Status.ToString(),
                    points = p.Points.Count, nudges = p.Nudges.Count, violations = p.Violations.Count,
                    ruleRef = p.RuleRef, sourceHash = p.SourceHash, confirmedBy = p.ConfirmedBy,
                    unmeasurableObstacles = p.UnmeasurableObstacles ?? Array.Empty<string>(),
                }),
            }, SemanticJsonOpts));
            return 0;
        }
        if (rows.Count == 0) { stdout.WriteLine("无布灯提案（需先 lighting propose）"); return 0; }
        foreach (var p in rows.OrderBy(p => p.RoomId, StringComparer.Ordinal))
            stdout.WriteLine($"{p.RoomId}\t{p.Status}\tpoints={p.Points.Count}\tnudges={p.Nudges.Count}\t"
                + $"violations={p.Violations.Count}\t{p.RuleRef}");
        return 0;
    }

    /// <summary>
    /// 房间级确认/驳回（spec §7 D1-4/D1-6）：--room 必填；幂等（同结果 exit 0 不重复记账）；
    /// 守卫链（按代码序）：Written 终态拒确认/驳回（Ruling R26，状态不变不记账）→
    /// 防御（overlay 房间已非 Confirmed/已 Rejected→拒绝）→ 提案已 Rejected 不可复活
    /// （Ruling R31②，须重新 propose）→ Stale（源哈希不符→标 Stale+审计+exit 1 提示重新 propose）→
    /// Mandatory 未解冲突拒确认（exit 1 列规则 Id+实际/要求）。
    /// 一切状态变更先落盘后审计（save-before-audit）。
    /// </summary>
    private static int LightingConfirm(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string? roomId = GetOption(args, "--room");
        if (roomId is null)
        {
            stderr.WriteLine("用法: lighting confirm 需 --room <房间Id>（必填）");
            return 1;
        }
        bool reject = args.Contains("--reject");
        string? reason = GetOption(args, "--reason");

        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        string overlayPath = SemanticOverlayPath(agentDir);
        var overlay = LoadOrReject(() => SemanticOverlay.Load(overlayPath), overlayPath, session, audit, op, stderr);
        if (overlay is null) return 1;

        string proposalPath = LightingProposalPath(agentDir);
        List<LightingProposal> rows;
        try { rows = LightingProposalStore.Load(proposalPath); }
        catch (Exception ex)
        {
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "lighting", "intake-rejected", proposalPath,
                JsonSerializer.Serialize(new { Error = ex.Message, File = proposalPath }), "", "", "", ""));
            stderr.WriteLine(ex.Message);
            return 1;
        }
        if (rows.Count == 0) { stderr.WriteLine("无布灯提案（需先 lighting propose）"); return 2; }

        int idx = rows.FindIndex(p => string.Equals(p.RoomId, roomId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) { stderr.WriteLine($"提案不存在: {roomId}"); return 1; }
        var cur = rows[idx];

        // Ruling R26：Written 是终态——不得被 confirm/reject 降级重写（状态不变、不记账）。
        if (cur.Status == ProposalStatus.Written)
        {
            stderr.WriteLine("提案已写图（Written），不可再确认/驳回");
            return 1;
        }

        // Ruling R31②：Rejected 不可复活（对齐 #2 confirm-room 第二闸先例）——非 --reject 路径
        // 在 Stale/Mandatory 判定之前直接拒绝：exit 1、状态不变、不记账。
        if (!reject && cur.Status == ProposalStatus.Rejected)
        {
            stderr.WriteLine("提案已驳回，不可确认；请重新 lighting propose");
            return 1;
        }

        var room = overlay.RoomCandidates.FirstOrDefault(
            r => string.Equals(r.Id, cur.RoomId, StringComparison.OrdinalIgnoreCase));
        if (room is null) { stderr.WriteLine($"房间不存在于 overlay: {cur.RoomId}"); return 1; }
        var obstacles = overlay.Obstacles
            .Where(o => room.SheetId is null || o.SheetId is null ||
                        string.Equals(o.SheetId, room.SheetId, StringComparison.Ordinal))
            .ToList();
        string currentHash = LightingProposalStore.ComputeSourceHash(room, obstacles);
        if (!string.Equals(currentHash, cur.SourceHash, StringComparison.Ordinal))
        {
            rows[idx] = cur with { Status = ProposalStatus.Stale };
            LightingProposalStore.Save(proposalPath, rows);
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "lighting", "lighting-stale", cur.RoomId,
                JsonSerializer.Serialize(new { reason = "房间/障碍源哈希变化", proposalHash = cur.SourceHash, currentHash }),
                "", "", "", ""));
            stderr.WriteLine($"提案已过期（房间或障碍已变化）：{cur.RoomId}，请重新 lighting propose");
            return 1;
        }

        if (reject)
        {
            if (cur.Status == ProposalStatus.Rejected && string.Equals(cur.RejectReason, reason ?? "", StringComparison.Ordinal))
            {
                stdout.WriteLine(JsonSerializer.Serialize(new { roomId = cur.RoomId, status = "Rejected", idempotent = true }, SemanticJsonOpts));
                return 0;                                   // 幂等：不重复记账
            }
            rows[idx] = cur with { Status = ProposalStatus.Rejected, RejectReason = reason ?? "" };
            LightingProposalStore.Save(proposalPath, rows);
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "lighting", "lighting-rejected", cur.RoomId,
                JsonSerializer.Serialize(new { reason = reason ?? "" }), "", "", "", ""));
            stdout.WriteLine(JsonSerializer.Serialize(new { roomId = cur.RoomId, status = "Rejected" }, SemanticJsonOpts));
            return 0;
        }

        // 追加防御（主控指针，关闭 Task 7 审查 low；Stale 之后、Mandatory 之前）：
        // overlay 房间确认被清/已驳回（如重扫后确认被清）→ 拒绝确认，状态不变、不记账。
        if (!room.Confirmed || room.Rejected)
        {
            stderr.WriteLine($"房间当前未确认/已驳回，不可确认: {cur.RoomId}");
            return 1;
        }

        if (cur.Status == ProposalStatus.Confirmed)
        {
            stdout.WriteLine(JsonSerializer.Serialize(new { roomId = cur.RoomId, status = "Confirmed", idempotent = true }, SemanticJsonOpts));
            return 0;                                       // 幂等：不重复记账
        }

        string rulesDir = GetOption(args, "--rules") ?? Path.Combine(agentDir, "rules");
        var mandatory = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var r in ClearanceRuleLoader.LoadBuiltin())
                if (r.Force == RuleForce.Mandatory && r.Id is not null) mandatory.Add(r.Id);
            if (Directory.Exists(rulesDir))
                foreach (var r in ClearanceRuleLoader.LoadDirectory(rulesDir))
                    if (r.Force == RuleForce.Mandatory && r.Id is not null) mandatory.Add(r.Id);
        }
        catch (InvalidRuleException ex)
        {
            stderr.WriteLine($"规则加载失败: {ex.Message}");   // 与 propose 侧同文案（nit：配置错误不留审计）
            return 1;
        }

        var blocking = cur.Violations.Where(v => mandatory.Contains(v.RuleId)).ToList();
        if (blocking.Count > 0)
        {
            foreach (var v in blocking)
                stderr.WriteLine($"存在未解强制净距冲突（规则 {v.RuleId}，实际 {v.Actual:F0} < 要求 {v.Required:F0}），不可确认");
            return 1;
        }

        rows[idx] = cur with
        {
            Status = ProposalStatus.Confirmed,
            ConfirmedBy = op.Account,
            ConfirmedTs = DateTimeOffset.UtcNow,
        };
        LightingProposalStore.Save(proposalPath, rows);      // 先落盘后审计
        audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
            "lighting", "lighting-confirmed", cur.RoomId,
            JsonSerializer.Serialize(new { points = cur.Points.Count, nudges = cur.Nudges.Count, violations = cur.Violations.Count }),
            "", "", "", ""));
        stdout.WriteLine(JsonSerializer.Serialize(new { roomId = cur.RoomId, status = "Confirmed" }, SemanticJsonOpts));
        return 0;
    }

    /// <summary>
    /// 写图（spec §7 D1-5，切片#1 T9）：--drawing 必填（缺→exit 1）；无 Confirmed 提案→exit 2；
    /// Stale（overlay 源哈希不符）→标 Stale+Save+lighting-stale+exit 1 不写图；overlay 房间
    /// 已非 Confirmed/已 Rejected → exit 1 拒写（不写图不记 lighting-written、状态不变，
    /// Ruling R27）；块预检（块不存在→
    /// stderr 含块名+exit 1，提案保持 Confirmed、不写图不记账）；通过后生成计划 JSON（每点一条
    /// insert-block，params {block,x,y,layer}，点按 Y 再 X 排序）写 agentDir/lighting-write.plan.json
    /// →复用 RunPlan（闸口/快照/审计/回滚全链路）→ 返回 0 才把 Confirmed 转 Written+Save+
    /// lighting-written（先落盘后审计）；非 0 原样返回、状态不变（二次 write 无 Confirmed→exit 2）。
    /// </summary>
    private static int LightingWrite(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string? drawingPath = GetOption(args, "--drawing");
        if (drawingPath is null)
        {
            stderr.WriteLine("用法: lighting write 需 --drawing <绝对路径>（必填）");
            return 1;
        }

        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        string overlayPath = SemanticOverlayPath(agentDir);
        var overlay = LoadOrReject(() => SemanticOverlay.Load(overlayPath), overlayPath, session, audit, op, stderr);
        if (overlay is null) return 1;

        string proposalPath = LightingProposalPath(agentDir);
        List<LightingProposal> rows;
        try { rows = LightingProposalStore.Load(proposalPath); }
        catch (Exception ex)
        {
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "lighting", "intake-rejected", proposalPath,
                JsonSerializer.Serialize(new { Error = ex.Message, File = proposalPath }), "", "", "", ""));
            stderr.WriteLine(ex.Message);
            return 1;
        }

        var targets = rows.Where(p => p.Status == ProposalStatus.Confirmed)
            .OrderBy(p => p.RoomId, StringComparer.Ordinal).ToList();
        if (targets.Count == 0) { stderr.WriteLine("无已确认提案（需先 lighting confirm）"); return 2; }

        // stale 判据：房间/障碍源哈希变化即拒写（不猜、不写过期提案）
        foreach (var p in targets)
        {
            var room = overlay.RoomCandidates.FirstOrDefault(
                r => string.Equals(r.Id, p.RoomId, StringComparison.OrdinalIgnoreCase));
            if (room is null) { stderr.WriteLine($"房间不存在于 overlay: {p.RoomId}"); return 1; }
            // Ruling R27：写图复用 confirm 的房间确认判据——重扫后确认被清/已驳回 → 拒写
            // （不写图、不记 lighting-written、提案状态不变）。
            if (!room.Confirmed || room.Rejected)
            {
                stderr.WriteLine($"房间当前未确认/已驳回，不可写图: {p.RoomId}");
                return 1;
            }
            var obstacles = overlay.Obstacles
                .Where(o => room.SheetId is null || o.SheetId is null ||
                            string.Equals(o.SheetId, room.SheetId, StringComparison.Ordinal)).ToList();
            string current = LightingProposalStore.ComputeSourceHash(room, obstacles);
            if (!string.Equals(current, p.SourceHash, StringComparison.Ordinal))
            {
                int si = rows.FindIndex(x => string.Equals(x.RoomId, p.RoomId, StringComparison.OrdinalIgnoreCase));
                rows[si] = p with { Status = ProposalStatus.Stale };
                LightingProposalStore.Save(proposalPath, rows);
                audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                    "lighting", "lighting-stale", p.RoomId,
                    JsonSerializer.Serialize(new { reason = "房间/障碍源哈希变化", proposalHash = p.SourceHash, currentHash = current }),
                    "", "", "", ""));
                stderr.WriteLine($"提案已过期：{p.RoomId}，请重新 lighting propose 后确认");
                return 1;
            }
        }

        // 块预检：块不存在即拒（不写图、不记账、提案保持 Confirmed）
        DrawingSession drawing;
        try { drawing = DrawingSession.Load(drawingPath); }
        catch (Exception ex) { stderr.WriteLine($"图纸加载失败: {ex.Message}"); return 1; }
        foreach (string block in targets.SelectMany(t => t.Points.Select(pt => pt.Block)).Distinct(StringComparer.Ordinal))
        {
            if (!drawing.Doc.BlockRecords.TryGetValue(block, out _))
            {
                stderr.WriteLine($"块不存在: {block}（不造块；请先在图纸中定义灯具块）");
                return 1;
            }
        }

        var steps = new List<object>();
        foreach (var p in targets)
            foreach (var pt in p.Points.OrderBy(pt => pt.Y).ThenBy(pt => pt.X))
                steps.Add(new { kind = "insert-block", @params = new { block = pt.Block, x = pt.X, y = pt.Y, layer = pt.Layer } });
        string planJson = JsonSerializer.Serialize(new { planId = "lighting-write", steps });
        string planPath = Path.Combine(agentDir, "lighting-write.plan.json");
        File.WriteAllText(planPath, planJson);

        int rc = RunPlan(args, planPath, drawingPath, agentDir, session, stdout, stderr);
        if (rc != 0) return rc;                       // 引擎拒绝/失败：提案状态不变、不记成功账

        for (int i = 0; i < rows.Count; i++)
            if (rows[i].Status == ProposalStatus.Confirmed) rows[i] = rows[i] with { Status = ProposalStatus.Written };
        LightingProposalStore.Save(proposalPath, rows);     // 先落盘后审计
        audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
            "lighting", "lighting-written", proposalPath,
            JsonSerializer.Serialize(new { rooms = targets.Select(t => t.RoomId), points = targets.Sum(t => t.Points.Count) }),
            "", "", "", ""));
        stdout.WriteLine(JsonSerializer.Serialize(new
        {
            written = targets.Count,
            points = targets.Sum(t => t.Points.Count),
            rooms = targets.Select(t => t.RoomId),
        }, SemanticJsonOpts));
        return 0;
    }
}
