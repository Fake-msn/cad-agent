using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>确认/驳回结果：Ok=false 时 <see cref="Error"/> 为面向操作者的明文理由（stderr 直出）。</summary>
public sealed record RoomConfirmResult(bool Ok, string Error, RoomCandidate? Candidate);

/// <summary>
/// 房间候选确认/驳回的**唯一入口**（CLI 与 View 共用，不变量 10）。
/// fail-closed 三闸：① 候选过期（overlay.RoomSourceHash ≠ 当前图纸哈希）
/// ② Id 不存在 ③ 已被驳回（不得自动复活）。
/// <para>
/// 本类不写审计、不落盘——由调用方（CLI/View）按各自 Source 记审计并 Save，
/// 避免双写口径分叉（审计 kind：room-confirmed / room-rejected / room-stale）。
/// </para>
/// <para>
/// <b>stale 语义</b>：图纸变了，旧确认不再成立——三闸①命中时顺带清掉**全部**已确认
/// （Confirmed/ConfirmedBy/ConfirmedTs 归零，Rejected 保持），再返回 Ok=false；
/// 调用方负责 Save（清除必须落盘）并记 room-stale。
/// </para>
/// </summary>
public static class RoomConfirmationService
{
    /// <summary>确认候选：写入 Confirmed/ConfirmedBy/ConfirmedTs；幂等（同人重复确认不改时间戳）。</summary>
    public static RoomConfirmResult Confirm(SemanticOverlay overlay, string id, string confirmedBy, string currentDrawingHash)
    {
        var (ok, error, index) = Locate(overlay, id, currentDrawingHash);
        if (!ok) return new RoomConfirmResult(false, error, null);

        var c = overlay.RoomCandidates[index];
        if (c.Confirmed && c.ConfirmedBy == confirmedBy && c.ConfirmedTs is not null)
            return new RoomConfirmResult(true, "", c);                       // 幂等：不改时间戳

        var updated = c with { Confirmed = true, ConfirmedBy = confirmedBy, ConfirmedTs = DateTimeOffset.UtcNow };
        overlay.RoomCandidates[index] = updated;
        return new RoomConfirmResult(true, "", updated);
    }

    /// <summary>驳回候选：Rejected=true 并清确认（驳回状态跨重扫存活，见 ApplyRoomArtifacts）。
    /// <paramref name="confirmedBy"/> 保留签名对称性——驳回同样按操作者记审计（调用方取 op.Account）。</summary>
    public static RoomConfirmResult Reject(SemanticOverlay overlay, string id, string confirmedBy, string currentDrawingHash)
    {
        var (ok, error, index) = Locate(overlay, id, currentDrawingHash);
        if (!ok) return new RoomConfirmResult(false, error, null);

        var updated = overlay.RoomCandidates[index] with
        { Rejected = true, Confirmed = false, ConfirmedBy = null, ConfirmedTs = null };
        overlay.RoomCandidates[index] = updated;
        return new RoomConfirmResult(true, "", updated);
    }

    /// <summary>列表（只读）：按幅面过滤（null=全部），按 Id Ordinal 排序保证输出稳定。</summary>
    public static IReadOnlyList<RoomCandidate> List(SemanticOverlay overlay, string? sheetId) =>
        overlay.RoomCandidates
            .Where(c => sheetId is null || string.Equals(c.SheetId, sheetId, StringComparison.Ordinal))
            .OrderBy(c => c.Id, StringComparer.Ordinal)
            .ToList();

    /// <summary>定位 + 三闸；stale 时顺带清掉全部已确认（图纸变了，旧确认不再成立）。</summary>
    private static (bool Ok, string Error, int Index) Locate(SemanticOverlay overlay, string id, string currentDrawingHash)
    {
        if (!string.Equals(overlay.RoomSourceHash ?? "", currentDrawingHash, StringComparison.Ordinal))
        {
            for (int i = 0; i < overlay.RoomCandidates.Count; i++)
                if (overlay.RoomCandidates[i].Confirmed)
                    overlay.RoomCandidates[i] = overlay.RoomCandidates[i] with
                    { Confirmed = false, ConfirmedBy = null, ConfirmedTs = null };
            return (false, "房间候选已过期（图纸已变化），请重扫后重新确认", -1);
        }

        // Id 比较 OrdinalIgnoreCase：与 SemanticOverlay.UpsertRoomCandidate 同口径
        // （句柄派生的 Id 大小写不稳定，不同大小写仍是同一房间）。
        int idx = overlay.RoomCandidates.FindIndex(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return (false, $"房间候选不存在: {id}", -1);
        if (overlay.RoomCandidates[idx].Rejected) return (false, $"房间候选已驳回，不得自动复活: {id}", idx);
        return (true, "", idx);
    }
}
