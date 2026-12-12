using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli;

/// <summary>
/// 切片#6：楼层归属编排（spec §8/§9）。解析是确定性规则，零 IO/COM；
/// 人工确认在 StoreySourceHash 未变时跨重扫保留，变化即失效（storey-stale 记账在 Save 成功后，D）。
/// </summary>
public static partial class CommandRouter
{
    /// <summary>SHA-256 over 排序后的 `SheetId|Name|Number|TitleAttributes(k=v)` 串（口径逐字照 brief）。</summary>
    internal static string ComputeStoreySourceHash(IReadOnlyList<SheetRecord> sheets)
    {
        var sb = new StringBuilder();
        foreach (var s in sheets.OrderBy(s => s.SheetId, StringComparer.Ordinal))
        {
            sb.Append(s.SheetId).Append('|').Append(s.Name).Append('|').Append(s.Number ?? "").Append('|');
            if (s.TitleAttributes is { Count: > 0 })
                foreach (var kv in s.TitleAttributes.OrderBy(k => k.Key, StringComparer.Ordinal))
                    sb.Append(kv.Key).Append('=').Append(kv.Value).Append(';');
            sb.Append('\n');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }

    /// <summary>解析结果→记录：Provenance=GeometryInference（人工确认=HumanConfirmed，不新增枚举成员）。</summary>
    internal static StoreyRecord ToRecord(string sheetId, StoreyParseResult r) =>
        new(sheetId, r.FloorLabel, r.Floors, r.Kind, r.Evidence, r.Confidence,
            Provenance.GeometryInference, r.RequiresConfirmation, false, null, null);

    /// <summary>
    /// ApplyStoreys 解析汇总 = storey-parsed / storey-stale 审计载荷（键序 count/parsed/pending/stale/unresolved）。
    /// R1 save-before-audit：storey-parsed 与 storey-stale（D）都由调用方在 overlay Save 成功后记账
    /// （Save 失败不记账——失效不留痕，不做 HumanConfirmed 固化的假账）。StaleSheetIds/PreviousHash/NewHash
    /// 即 <see cref="AppendStaleAudits"/> 的输入。
    /// </summary>
    internal sealed record StoreyParseSummary(int Count, int Parsed, int Pending, int Stale, int Unresolved,
        IReadOnlyList<string> StaleSheetIds, string? PreviousHash, string NewHash);

    /// <summary>
    /// 逐幅面解析楼层并落 overlay：StoreySourceHash 未变时保留人工确认；变化即失效并列入
    /// <see cref="StoreyParseSummary.StaleSheetIds"/>。永不自动归属未确认解析（RequiresConfirmation
    /// 的行只是记录，不产生 Confirmed）。纯函数无 IO：返回 <see cref="StoreyParseSummary"/>，
    /// storey-parsed 与 storey-stale 记账都不在本方法内——由 scan 在 overlay Save 成功后写
    /// （R1 先落盘后审计，#2 save-before-audit 口径；D：stale 同理，Save 失败不记账并如实报错）。
    /// 记账 payload 含 spec §9 的 {count,parsed,unresolved,pending} 与 brief 的 stale（加性，
    /// 见报告：spec/brief 键名冲突取并集）。
    /// </summary>
    internal static StoreyParseSummary ApplyStoreys(SemanticOverlay overlay, IReadOnlyList<SheetRecord> sheets, string hash)
    {
        string? previousHash = overlay.StoreySourceHash;
        bool hashSame = string.Equals(previousHash ?? "", hash, StringComparison.Ordinal);
        int parsed = 0, pending = 0, stale = 0;
        var staleSheetIds = new List<string>();
        foreach (var sheet in sheets.OrderBy(s => s.SheetId, StringComparer.Ordinal))
        {
            var existing = overlay.Storeys.FirstOrDefault(s => s.SheetId == sheet.SheetId);
            if (existing is { Confirmed: true } && hashSame) { parsed++; continue; }   // 保留人工确认
            if (existing is { Confirmed: true } && !hashSame)
            {
                stale++;
                staleSheetIds.Add(sheet.SheetId);   // 记账延至 Save 成功后（D：镜像 R9）
            }
            var rec = ToRecord(sheet.SheetId, StoreyParser.Parse(sheet));
            overlay.UpsertStorey(rec);
            if (rec.RequiresConfirmation) pending++; else parsed++;
        }
        overlay.StoreySourceHash = hash;
        // unresolved=未解析出层号的行（Floors 空，含类型桶/冲突/未知）；stale=本轮被哈希变化作废的人工确认。
        int unresolved = overlay.Storeys.Count(s => s.Floors.Count == 0);
        return new StoreyParseSummary(overlay.Storeys.Count, parsed, pending, stale, unresolved,
            staleSheetIds, previousHash, hash);
    }

    /// <summary>
    /// storey-stale 记账（D）：镜像 R9 save-before-audit——由 scan 在 overlay Save 成功后调用；
    /// Save 失败不调用（失效不留痕）。逐幅面记账并提示重新 confirm-storey。
    /// </summary>
    internal static void AppendStaleAudits(StoreyParseSummary summary, SqliteAuditStore audit,
        OperatorIdentity op, string session, TextWriter stderr)
    {
        foreach (var sheetId in summary.StaleSheetIds)
        {
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "semantic", "storey-stale", sheetId,
                JsonSerializer.Serialize(new { reason = "图名/标题栏属性变化", oldHash = summary.PreviousHash, newHash = summary.NewHash }),
                "", "", "", ""));
            stderr.WriteLine($"楼层归属已失效（图名/标题栏变化）：{sheetId}，请重新 confirm-storey");
        }
    }

    /// <summary>
    /// semantic storeys：只读列表（--json 结构化）。overlay 损坏→intake-rejected 留痕 + exit 1
    /// （镜像 <see cref="LoadOrReject"/>；成功路径不入审计）。
    /// </summary>
    private static int SemanticStoreys(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string overlayPath = SemanticOverlayPath(agentDir);
        SemanticOverlay? overlay;
        try { overlay = SemanticOverlay.Load(overlayPath); }
        catch (Exception ex)
        {
            using (var audit = OpenAudit(agentDir))
            {
                var op = Identity(agentDir).Current;
                audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                    "semantic", "intake-rejected", overlayPath,
                    JsonSerializer.Serialize(new { Error = ex.Message, File = overlayPath }), "", "", "", ""));
            }
            stderr.WriteLine(ex.Message);
            return 1;
        }

        var rows = overlay.Storeys.OrderBy(s => s.SheetId, StringComparer.Ordinal).ToList();
        if (args.Contains("--json"))
        {
            // SemanticJsonOpts：与 semantic 族 stdout 契约一致（camelCase + 中文证据字面输出）。
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                storeys = rows.Select(s => new
                {
                    sheetId = s.SheetId, floorLabel = s.FloorLabel, floors = s.Floors, kind = s.Kind.ToString(),
                    confidence = s.Confidence, evidence = s.Evidence,
                    requiresConfirmation = s.RequiresConfirmation, confirmed = s.Confirmed,
                    confirmedBy = s.ConfirmedBy,
                }),
                storeySourceHash = overlay.StoreySourceHash ?? "",
            }, SemanticJsonOpts));
            return 0;
        }
        if (rows.Count == 0) { stdout.WriteLine("无楼层归属（需先 semantic scan）"); return 0; }
        foreach (var s in rows)
            stdout.WriteLine($"{s.SheetId}\tfloors=[{string.Join(",", s.Floors)}]\t{s.Kind}\tconf={s.Confidence:F2}\t"
                + $"{(s.Confirmed ? "已确认" : s.RequiresConfirmation ? "待确认" : "自动")}\t{s.Evidence}");
        return 0;
    }

    /// <summary>
    /// semantic confirm-storey：人工指派楼层（单值/区间/列表；多值=共享图纸，输出显式披露共享）。
    /// 必须 --drawing（R2 显式前置检查：缺省时 stderr 明文含 --drawing 并说明必填，exit 1）。
    /// StoreySourceHash 不匹配 → 拒绝 + storey-stale；未知 sheetId → exit 1。
    /// 先落盘后审计（#2 save-before-audit 口径）。
    /// </summary>
    private static int SemanticConfirmStorey(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        // R2：--drawing 显式 precheck（不依赖 RequireOption 泛化文案；用法错误不留审计）。
        string? drawingPath = GetOption(args, "--drawing");
        if (drawingPath is null)
        {
            stderr.WriteLine("用法: confirm-storey 需 --drawing <绝对路径>（必填）");
            return 1;
        }
        string sheetId = RequireOption(args, "--sheet");
        string? floor = GetOption(args, "--floor");
        string? floorsOpt = GetOption(args, "--floors");
        // R1 nit：--floor 与 --floors 并给是用法错误（静默取前者=诚实缺口）；二选一，exit 1。
        if (floor is not null && floorsOpt is not null)
        { stderr.WriteLine("用法: --floor 与 --floors 二选一，不能同时给出"); return 1; }
        if (floor is null && floorsOpt is null)
        { stderr.WriteLine("用法: confirm-storey 需 --floor <label> 或 --floors <1-3|1~3|1,2,3>"); return 1; }

        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        string overlayPath = SemanticOverlayPath(agentDir);
        var overlay = LoadOrReject(() => SemanticOverlay.Load(overlayPath), overlayPath, session, audit, op, stderr);
        if (overlay is null) return 1;

        var drawing = LoadOrReject(() => DrawingSession.Load(drawingPath), drawingPath, session, audit, op, stderr);
        if (drawing is null) return 1;
        string hash = ComputeStoreySourceHash(drawing.Sheets);

        if (!string.Equals(overlay.StoreySourceHash ?? "", hash, StringComparison.Ordinal))
        {
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "semantic", "storey-stale", sheetId,
                JsonSerializer.Serialize(new { reason = "StoreySourceHash 不匹配", overlayHash = overlay.StoreySourceHash, currentHash = hash }),
                "", "", "", ""));
            stderr.WriteLine($"楼层归属已过期（图名/标题栏已变化）：{sheetId}，请先 semantic scan 后重新确认");
            return 1;
        }

        int idx = overlay.Storeys.FindIndex(s => string.Equals(s.SheetId, sheetId, StringComparison.Ordinal));
        if (idx < 0) { stderr.WriteLine($"幅面不存在: {sheetId}"); return 1; }

        IReadOnlyList<int> floors;
        if (floor is not null)
        {
            // R1 nit：InvariantCulture——数量解析不随区域设置漂移。
            if (!int.TryParse(floor, NumberStyles.Integer, CultureInfo.InvariantCulture, out int one))
            { stderr.WriteLine($"无法解析楼层: {floor}"); return 1; }
            floors = new[] { one };
        }
        else
        {
            floors = StoreyParser.ParseFloorList(floorsOpt!);
            if (floors.Count == 0) { stderr.WriteLine($"无法解析楼层列表: {floorsOpt}"); return 1; }
        }

        var cur = overlay.Storeys[idx];
        var updated = cur with
        {
            Floors = floors, FloorLabel = floors.Count == 1 ? floors[0].ToString() : null,
            Kind = floors.Count == 1 ? (floors[0] < 0 ? FloorKind.Basement : floors[0] == 1 ? FloorKind.Ground : FloorKind.Upper) : cur.Kind,
            // spec D6-2/§9：人工确认 = HumanConfirmed **1.0**（brief 草图漏置信度，以 spec 为准）。
            RequiresConfirmation = false, Confirmed = true, ConfirmedBy = op.Account,
            ConfirmedTs = DateTimeOffset.UtcNow, Provenance = Provenance.HumanConfirmed, Confidence = 1.0,
        };
        overlay.Storeys[idx] = updated;
        overlay.Save(overlayPath);                                   // 先落盘后审计（#2 R22 口径）
        audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
            "semantic", "storey-confirmed", sheetId,
            JsonSerializer.Serialize(new { floors, sheetId }), "", "", "", ""));
        bool shared = floors.Count > 1;
        stdout.WriteLine(JsonSerializer.Serialize(new { sheetId, floors, confirmed = true, shared }, SemanticJsonOpts));
        return 0;
    }
}
