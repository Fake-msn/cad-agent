using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>
/// 确认/驳回失败原因（机器可读）：调用方按此选审计 kind，不得靠 <see cref="RoomConfirmResult.Error"/>
/// 的明文子串嗅探（明文只说给人听）。<see cref="None"/> = 成功或未分类。
/// </summary>
public enum RoomConfirmFailure { None, Stale, NotFound, Rejected }

/// <summary>确认/驳回结果：Ok=false 时 <see cref="Error"/> 为面向操作者的明文理由（stderr 直出），
/// <see cref="Failure"/> 为机器可读原因。<see cref="Candidate"/> 为命中行的当前状态（含失败时已定位到的行，
/// 如已驳回），其 <c>Id</c> 是落库的规范 Id（可大小写不同），调用方据此回显/记审计。</summary>
public sealed record RoomConfirmResult(bool Ok, string Error, RoomCandidate? Candidate,
    RoomConfirmFailure Failure = RoomConfirmFailure.None);

/// <summary>
/// 房间候选确认/驳回的**唯一入口**（CLI 与 View 共用，不变量 10）。
/// fail-closed 三闸：① 候选过期（overlay.RoomSourceHash ≠ 当前图纸哈希）
/// ② Id 不存在 ③ 已被驳回（不得自动复活）。
/// <para>
/// <b>幂等边界（spec §9）</b>：闸③ 只拦确认——重复驳回是幂等成功（Ok=true，行原样返回）；
/// 确认命中闸③ 必定拒绝。即「目标状态已达成」不报错，「反向状态」永远拒绝。
/// </para>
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
        // 闸③ 对确认生效：已驳回行不得被确认复活。
        var (ok, error, failure, index) = Locate(overlay, id, currentDrawingHash, allowRejected: false);
        if (!ok) return new RoomConfirmResult(false, error, Located(overlay, index), failure);

        var c = overlay.RoomCandidates[index];
        if (c.Confirmed && c.ConfirmedBy == confirmedBy && c.ConfirmedTs is not null)
            return new RoomConfirmResult(true, "", c);                       // 幂等：不改时间戳

        var updated = c with { Confirmed = true, ConfirmedBy = confirmedBy, ConfirmedTs = DateTimeOffset.UtcNow };
        overlay.RoomCandidates[index] = updated;
        return new RoomConfirmResult(true, "", updated);
    }

    /// <summary>驳回候选：Rejected=true 并清确认（驳回状态跨重扫存活，见 ApplyRoomArtifacts）。
    /// 幂等：重复驳回返回 Ok=true 且原样返回该行（不改任何字段，也没有可改的时间戳）。
    /// <paramref name="confirmedBy"/> 保留签名对称性——驳回同样按操作者记审计（调用方取 op.Account）。</summary>
    public static RoomConfirmResult Reject(SemanticOverlay overlay, string id, string confirmedBy, string currentDrawingHash)
    {
        // 闸③ 对驳回放行：已驳回 = 目标状态已达成，重复驳回是幂等成功而非失败
        // （spec §9：重复命令不得把稳定状态报成错误；确认侧仍严格拒绝，见 Confirm）。
        var (ok, error, failure, index) = Locate(overlay, id, currentDrawingHash, allowRejected: true);
        if (!ok) return new RoomConfirmResult(false, error, Located(overlay, index), failure);

        var c = overlay.RoomCandidates[index];
        if (c.Rejected) return new RoomConfirmResult(true, "", c);           // 幂等：原样返回

        var updated = c with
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

    /// <summary>
    /// 候选是否过期（单一判据，CLI 列表徽标 / MarkStaleRooms / 确认闸① 共用，不得各写一份比较）：
    /// overlay 记录的来源哈希 ≠ 当前图纸哈希。null 归一为空串（旧 overlay 无此字段 → 视为过期）。
    /// </summary>
    public static bool IsStale(SemanticOverlay overlay, string currentDrawingHash) =>
        !string.Equals(overlay.RoomSourceHash ?? "", currentDrawingHash, StringComparison.Ordinal);

    /// <summary>失败结果回填：闸③ 命中时行已定位（index≥0），带回归显/审计可用规范 Id；其余闸无行。</summary>
    private static RoomCandidate? Located(SemanticOverlay overlay, int index) =>
        index >= 0 && index < overlay.RoomCandidates.Count ? overlay.RoomCandidates[index] : null;

    /// <summary>定位 + 三闸；stale 时顺带清掉全部已确认（图纸变了，旧确认不再成立）。
    /// <paramref name="allowRejected"/> 决定闸③：确认 false（不得复活）、驳回 true（幂等由调用方处理）。</summary>
    private static (bool Ok, string Error, RoomConfirmFailure Failure, int Index) Locate(
        SemanticOverlay overlay, string id, string currentDrawingHash, bool allowRejected)
    {
        if (IsStale(overlay, currentDrawingHash))
        {
            for (int i = 0; i < overlay.RoomCandidates.Count; i++)
                if (overlay.RoomCandidates[i].Confirmed)
                    overlay.RoomCandidates[i] = overlay.RoomCandidates[i] with
                    { Confirmed = false, ConfirmedBy = null, ConfirmedTs = null };
            return (false, "房间候选已过期（图纸已变化），请重扫后重新确认", RoomConfirmFailure.Stale, -1);
        }

        // Id 比较 OrdinalIgnoreCase：与 SemanticOverlay.UpsertRoomCandidate 同口径
        // （句柄派生的 Id 大小写不稳定，不同大小写仍是同一房间）。
        int idx = overlay.RoomCandidates.FindIndex(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
        if (idx < 0) return (false, $"房间候选不存在: {id}", RoomConfirmFailure.NotFound, -1);
        if (!allowRejected && overlay.RoomCandidates[idx].Rejected)
            return (false, $"房间候选已驳回，不得自动复活: {id}", RoomConfirmFailure.Rejected, idx);
        return (true, "", RoomConfirmFailure.None, idx);
    }
}
