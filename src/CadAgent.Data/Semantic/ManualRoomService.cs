using ACadSharp.Entities;
using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>人工设房间的结果：Ok=false 时 Error 为面向操作者的中文原因（overlay 不被修改）。</summary>
public sealed record ManualRoomMakeResult(bool Ok, RoomCandidate? Candidate, string Error)
{
    public static ManualRoomMakeResult Fail(string error) => new(false, null, error);
    public static ManualRoomMakeResult Success(RoomCandidate c) => new(true, c, "");
}

/// <summary>
/// 「画封闭图形设为房间」候选构造（manual-room spec §4）：把用户给的模型空间句柄集合
/// （1 个闭合 LWPOLYLINE / 圆 / 线，或 4 条线）经 <see cref="ManualRoomGeometry"/> 判成多边形，
/// 构 <see cref="RoomCandidate"/> 写 overlay（overlay-only，不写图纸）。
/// <para>
/// <b>去重/幂等</b>：overlay 内已有同 <see cref="RoomCandidate.PolygonHash"/> 的候选（任意来源）→
/// 原地更新：沿用既有 Id，刷新 Name/Provenance/Confidence/几何/证据，并强复位待确认
/// （Confirmed=false/ConfirmedBy=null/ConfirmedTs=null/Rejected=false）。无 → 新 Id = "room-manual-"+hash[..8]。
/// </para>
/// <para>失败路径（未知/不支持句柄、几何拒收）一律不触碰 overlay。</para>
/// </summary>
public static class ManualRoomService
{
    public static ManualRoomMakeResult Create(SemanticOverlay overlay, DrawingSession session,
        IReadOnlyList<string> handles, string? name, double tolerance = 10, string? sheetId = null)
    {
        if (handles.Count == 0) return ManualRoomMakeResult.Fail("未提供图形句柄");
        var entities = new List<Entity>();
        foreach (string raw in handles)
        {
            var hit = FindModelEntity(session, raw);
            if (hit is null) return ManualRoomMakeResult.Fail($"不支持的图元类型（句柄 {raw} 不存在或非支持类型）");
            entities.Add(hit);
        }

        ManualRoomGeometryResult geo;
        if (entities.Count == 1)
        {
            geo = entities[0] switch
            {
                LwPolyline pl when pl.IsClosed => ManualRoomGeometry.FromClosedPolyline(VerticesOf(pl)),
                LwPolyline => ManualRoomGeometryResult.Refuse("未闭合（多段线 IsClosed=false）"),
                Circle c => ManualRoomGeometry.FromCircle(c.Center.X, c.Center.Y, c.Radius),
                Line ln => ManualRoomGeometry.ChainQuad(Seg(ln),
                    session.Doc.Entities.OfType<Line>().Select(Seg).ToList(), tolerance),
                _ => ManualRoomGeometryResult.Refuse("不支持的图元类型"),
            };
        }
        else if (entities.Count == 4 && entities.All(e => e is Line))
        {
            geo = ManualRoomGeometry.FromQuad(entities.Cast<Line>().Select(Seg).ToList(), tolerance);
        }
        else
        {
            return ManualRoomMakeResult.Fail("不支持的图元类型（需 1 个闭合多段线/圆/线，或 4 条线）");
        }
        if (!geo.Ok) return ManualRoomMakeResult.Fail(geo.Reason);

        IReadOnlyList<double> norm = PolygonNormalizer.Normalize(geo.Polygon!);
        string hash = PolygonNormalizer.Hash(geo.Polygon!);
        double area = Math.Abs(ManualRoomGeometry.SignedArea(geo.Polygon!)) / 1e6;
        bool axis = ManualRoomGeometry.IsAxisAligned(norm);
        InscribeRect? rect = axis ? RoomReconstructor.LargestInscribedRect(norm) : null;
        var flags = axis ? RoomCandidateFlags.None : RoomCandidateFlags.Rotated;
        // 同哈希去重（任意来源）：沿用既有 Id（如扫描候选 room-9F1）并强复位待确认。
        var existing = overlay.RoomCandidates.FirstOrDefault(c => c.PolygonHash == hash);
        string id = existing?.Id ?? "room-manual-" + hash[..8];
        var cand = new RoomCandidate(id, string.IsNullOrWhiteSpace(name) ? null : name, sheetId,
            norm, rect, area, 1.0, Provenance.HumanConfirmed, handles.ToList(), flags, hash,
            false, null, null, false);
        overlay.UpsertRoomCandidate(cand);
        // Ruling：人工设房用的是当前几何，作为房间来源的新基准——重锚 RoomSourceHash 为当前图纸哈希，
        // 使紧随其后的确认能通过 stale 闸①（保持单一 fail-closed 新鲜度规则，不豁免 manual 候选）。
        overlay.RoomSourceHash = session.ComputeHash();
        return ManualRoomMakeResult.Success(cand);
    }

    private static Entity? FindModelEntity(DrawingSession session, string raw)
    {
        string hex = raw.Trim();
        if (hex.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) hex = hex[2..];
        hex = hex.ToUpperInvariant();
        if (hex.Length == 0) return null;
        Entity? hit = session.Doc.Entities.FirstOrDefault(e =>
            string.Equals(e.Handle.ToString(), hex, StringComparison.OrdinalIgnoreCase));
        if (hit is not null) return hit;
        // 兼容十进制句柄输入（handle 在 JSON/CLI 里常被当数字传）。
        if (ulong.TryParse(hex, System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture, out ulong dec))
        {
            string asHex = dec.ToString("X");
            hit = session.Doc.Entities.FirstOrDefault(e =>
                string.Equals(e.Handle.ToString(), asHex, StringComparison.OrdinalIgnoreCase));
        }
        return hit;
    }

    private static List<double> VerticesOf(LwPolyline pl)
    {
        var flat = new List<double>(pl.Vertices.Count * 2);
        foreach (var v in pl.Vertices) { flat.Add(v.Location.X); flat.Add(v.Location.Y); }
        return flat;
    }

    private static LineSeg Seg(Line l) => new(l.StartPoint.X, l.StartPoint.Y, l.EndPoint.X, l.EndPoint.Y);
}
