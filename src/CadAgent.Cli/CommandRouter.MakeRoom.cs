using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli;

/// <summary>
/// manual-room 切片 T4：semantic make-room——选中封闭图形（闭合 LWPOLYLINE / CIRCLE /
/// 4×LINE 四边形）→ 人工房间候选（待确认，spec §2.1/§5）。逻辑全在
/// <see cref="ManualRoomService"/>（CLI 与 GUI 同一服务，无第二套判定）；本文件只做
/// 参数解析、审计与输出格式。
/// <para>
/// 成功 stdout JSON {id,name,areaM2,polygonHash} exit 0；拒收 stderr「设为房间失败: 原因」
/// exit 1（失败路径不 Save overlay——服务层保证不触碰）；容差非法先于任何副作用明文 exit 1。
/// 审计 source="semantic"、kind="manual-room-created" / "manual-room-rejected"。
/// </para>
/// </summary>
public static partial class CommandRouter
{
    /// <summary>semantic make-room：选中封闭图形 → 人工房间候选（待确认，spec §2.1/§5）。</summary>
    private static int SemanticMakeRoom(string[] args, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        string drawingPath = RequireOption(args, "--drawing");
        string handlesRaw = RequireOption(args, "--handles");
        string? name = GetOption(args, "--name");
        double tolerance = 10;
        if (GetOption(args, "--tolerance") is string ts
            && (!double.TryParse(ts, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out tolerance)
                || !(tolerance > 0) || !double.IsFinite(tolerance)))
        {
            stderr.WriteLine($"容差非法: {ts}（需 > 0 的数值）");
            return 1;
        }
        var handles = handlesRaw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // 审计先行（overlay/drawing Load 失败也必须留痕，SemanticConfirmRoom/SemanticMap 先例）。
        using var audit = OpenAudit(agentDir);
        var op = Identity(agentDir).Current;
        string overlayPath = SemanticOverlayPath(agentDir);
        var overlay = LoadOrReject(() => SemanticOverlay.Load(overlayPath), overlayPath, session, audit, op, stderr);
        if (overlay is null) return 1;
        var drawing = LoadOrReject(() => DrawingSession.Load(drawingPath), drawingPath, session, audit, op, stderr);
        if (drawing is null) return 1;
        string hash = drawing.ComputeHash();
        string? sheetId = drawing.Sheets.FirstOrDefault()?.SheetId;

        var r = ManualRoomService.Create(overlay, drawing, handles, name, tolerance, sheetId);

        void Audit(string kind, object payload) =>
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "semantic", kind, r.Candidate?.Id ?? handlesRaw, JsonSerializer.Serialize(payload), hash, hash, "", ""));

        if (!r.Ok)
        {
            // 失败路径不 Save（服务层不触碰 overlay）：只留拒绝审计。
            Audit("manual-room-rejected", new { handles, reason = r.Error });
            stderr.WriteLine("设为房间失败: " + r.Error);
            return 1;
        }

        // Save 先于 Audit：落盘失败不得留下声称成功的审计行。
        overlay.Save(overlayPath);
        Audit("manual-room-created", new
        {
            id = r.Candidate!.Id, name = r.Candidate.Name, polygonHash = r.Candidate.PolygonHash,
            areaM2 = r.Candidate.AreaM2, handles,
        });
        stdout.WriteLine(JsonSerializer.Serialize(new
        {
            id = r.Candidate.Id, name = r.Candidate.Name, areaM2 = r.Candidate.AreaM2,
            polygonHash = r.Candidate.PolygonHash,
        }, SemanticJsonOpts));
        return 0;
    }
}
