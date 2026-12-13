using System.Globalization;
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli;

/// <summary>
/// 切片#1：布灯提案编排（spec §5）。propose 确定性生成提案（先落盘后审计）；
/// proposals 只读；confirm/write 见后续任务。规则来源：agentDir/rules（--rules 覆盖）+
/// 内置净距种子（诚实标注 project-local）。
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
            stderr.WriteLine("lighting 需要子命令: propose|proposals");
            return 1;
        }
        return positional[1] switch
        {
            "propose" => LightingPropose(args, agentDir, session, stdout, stderr),
            "proposals" => LightingProposals(args, agentDir, session, stdout, stderr),
            _ => UnknownLightingSubcommand(positional[1], stderr),
        };
    }

    private static int UnknownLightingSubcommand(string sub, TextWriter stderr)
    {
        stderr.WriteLine($"未知 lighting 子命令: {sub}（可用: propose|proposals）");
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
        var merged = new List<LightingProposal>();
        if (roomFilter is not null)
        {
            try { merged.AddRange(LightingProposalStore.Load(proposalPath)); } catch { /* 损坏由 proposals 暴露；此处按空合并 */ }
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
        foreach (var s in skips) stdout.WriteLine($"skip\t{s}");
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
}
