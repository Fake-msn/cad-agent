using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli;

/// <summary>
/// 切片#2：房间候选列表与人工确认（spec §9）。确认/驳回逻辑在
/// <see cref="RoomConfirmationService"/>（单一入口，不变量 10），本文件只做参数解析、
/// 审计与输出格式。
/// <para>
/// 失败一律 stderr 明文 + exit 1；成功 stdout JSON。审计 kind：room-confirmed /
/// room-rejected / room-stale（失败留痕 room-confirm-failed / room-rejected-failed）。
/// </para>
/// <para>
/// <b>stale 落盘</b>：图纸哈希与 overlay.RoomSourceHash 不一致时服务层已清除全部确认；
/// 该清除必须落盘（否则下次命令又读到旧确认），故失败分支也 Save 后记 room-stale。
/// </para>
/// </summary>
public static partial class CommandRouter
{
    /// <summary>
    /// semantic rooms：只读列表（成功路径不入审计——不建 audit.db）。--sheet 过滤幅面；--json 输出
    /// 结构化（含几何与置信度——不变量 2：置信度上限 0.75 必须对操作者可见）。
    /// --drawing 可选：给定则顺带算 stale（单一判据 <see cref="RoomConfirmationService.IsStale"/>），
    /// 只披露不拒绝（确认/驳回命令才 fail-closed）。
    /// overlay Load 失败必须留痕（intake-rejected，镜像 <see cref="LoadOrReject"/>）+ exit 1。
    /// </summary>
    private static int SemanticRooms(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string overlayPath = SemanticOverlayPath(agentDir);
        SemanticOverlay overlay;
        try
        {
            overlay = SemanticOverlay.Load(overlayPath);
        }
        catch (Exception ex)
        {
            // 只读命令的成功路径不写审计；失败路径仍须留痕（spec §9：错误全部入审计）。
            using var audit = OpenAudit(agentDir);
            var op = Identity(agentDir).Current;
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(),
                session, "semantic", "intake-rejected", overlayPath,
                JsonSerializer.Serialize(new { Error = ex.Message, File = overlayPath }), "", "", "", ""));
            stderr.WriteLine(ex.Message);
            return 1;
        }

        // --drawing 可选：仅用于 stale 披露；给了但读不出来 → 诚实拒绝（不静默当成最新）。
        string? drawingPath = GetOption(args, "--drawing");
        bool? stale = null;
        if (drawingPath is not null)
        {
            DrawingSession drawing;
            try { drawing = DrawingSession.Load(drawingPath); }
            catch (Exception ex)
            {
                stderr.WriteLine($"图纸加载失败: {ex.Message}");
                return 1;
            }
            stale = RoomConfirmationService.IsStale(overlay, drawing.ComputeHash());
        }

        string? sheet = GetOption(args, "--sheet");
        var rooms = RoomConfirmationService.List(overlay, sheet);

        if (args.Contains("--json"))
        {
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                rooms = rooms.Select(c => new
                {
                    id = c.Id, name = c.Name, sheetId = c.SheetId, areaM2 = c.AreaM2,
                    confidence = c.Confidence, flags = c.Flags.ToString(),
                    inscribeRect = c.InscribeRect is null ? null : new
                    { x = c.InscribeRect.X, y = c.InscribeRect.Y, width = c.InscribeRect.Width, depth = c.InscribeRect.Depth },
                    polygon = c.Polygon, polygonHash = c.PolygonHash,
                    confirmed = c.Confirmed, rejected = c.Rejected, evidence = c.EvidenceHandles,
                    provenance = c.Provenance.ToString(),
                    confirmedBy = c.ConfirmedBy, confirmedTs = c.ConfirmedTs,
                }),
                roomSourceHash = overlay.RoomSourceHash ?? "",
                stale,
            }, SemanticJsonOpts));
            return 0;
        }

        if (rooms.Count == 0)
        {
            stdout.WriteLine("无房间候选（需先 semantic scan 自动深读；无闭合墙环时不出候选）");
            return 0;
        }
        foreach (var c in rooms)
            stdout.WriteLine($"{c.Id}\t{(c.Name ?? "(无名)")}\t{c.SheetId ?? "-"}\t{c.AreaM2:F2}m²\t" +
                $"conf={c.Confidence:F2}\t{(c.Confirmed ? "已确认" : c.Rejected ? "已驳回" : "待确认")}\t{c.Flags}");
        if (stale == true)
            stdout.WriteLine("警告: 房间候选已过期（图纸已变化），需重扫后重新确认");
        return 0;
    }

    /// <summary>
    /// semantic confirm-room：确认（默认）或驳回（--reject）单个候选。
    /// 必须 --drawing——当前图纸哈希是 stale 判定依据（候选只对生成它的那版图纸成立）。
    /// </summary>
    private static int SemanticConfirmRoom(string[] args, string drawingPath, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string id = RequireOption(args, "--id");
        bool reject = args.Contains("--reject");
        string? note = GetOption(args, "--note");

        // 审计先行（overlay/drawing Load 失败也必须留痕，SemanticMap 先例）。
        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        string overlayPath = SemanticOverlayPath(agentDir);
        var overlay = LoadOrReject(() => SemanticOverlay.Load(overlayPath), overlayPath, session, audit, op, stderr);
        if (overlay is null) return 1;
        var drawing = LoadOrReject(() => DrawingSession.Load(drawingPath), drawingPath, session, audit, op, stderr);
        if (drawing is null) return 1;
        string hash = drawing.ComputeHash();

        var r = reject
            ? RoomConfirmationService.Reject(overlay, id, op.Account, hash)
            : RoomConfirmationService.Confirm(overlay, id, op.Account, hash);

        // 回显/审计一律用落库的规范 Id（Id 匹配 OrdinalIgnoreCase，请求的原样大小写可能不同）；
        // 失败时也可能已定位到行（闸③），未定位（stale/不存在）才退回请求值。
        string target = r.Candidate?.Id ?? id;

        void Audit(string kind, object payload) =>
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "semantic", kind, target, JsonSerializer.Serialize(payload), hash, hash, "", ""));

        if (!r.Ok)
        {
            // Save 先于 Audit（SemanticMap 先例）：落盘失败即无“成功/陈旧已清除”的假记录。
            // stale 时确认已被清除 → 必须落盘（否则下次命令仍读到旧确认）。
            overlay.Save(overlayPath);
            // 失败 kind 按机器可读原因分派，不嗅探明文（明文只说给人听）。
            Audit(r.Failure switch
            {
                RoomConfirmFailure.Stale => "room-stale",
                _ => reject ? "room-rejected-failed" : "room-confirm-failed",
            }, new { error = r.Error, note });
            stderr.WriteLine(r.Error);
            return 1;
        }

        // Save 先于 Audit（同上）：Save 抛异常时不得留下声称成功的审计行。
        overlay.Save(overlayPath);
        Audit(reject ? "room-rejected" : "room-confirmed", new
        {
            id = target,
            name = r.Candidate!.Name,
            sheetId = r.Candidate.SheetId,
            polygonHash = r.Candidate.PolygonHash,
            inscribeRect = r.Candidate.InscribeRect,
            note,
        });
        stdout.WriteLine(JsonSerializer.Serialize(new
        {
            id = target,
            rejected = reject,
            confirmed = r.Candidate.Confirmed,
            polygonHash = r.Candidate.PolygonHash,
            inscribeRect = r.Candidate.InscribeRect,
        }, SemanticJsonOpts));
        return 0;
    }
}
