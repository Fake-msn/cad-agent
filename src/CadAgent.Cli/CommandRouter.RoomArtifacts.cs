using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Cli;

/// <summary>
/// semantic 深读末段：房间候选与障碍集落 overlay（切片#2 spec §6；overlay-only，不写图纸、
/// 不进 DrawingHash）。
/// <para>
/// <b>确认保留</b>：重扫会整表重算候选，人工确认不能因此白丢——同一房间（Id 相同）
/// 且几何没变（PolygonHash 相同）且旧行已确认 → 继承 Confirmed/ConfirmedBy/ConfirmedTs；
/// 其余一律重置为未确认（几何变了，旧确认不再成立）。Id 比较 OrdinalIgnoreCase、
/// PolygonHash 比较 Ordinal（与 <see cref="SemanticOverlay.UpsertRoomCandidate"/> 同口径）；
/// 旧 overlay 若含重复 Id（手工编辑/旧版本），只认首行，不抛异常。
/// </para>
/// <para>
/// <b>障碍集整表替换</b>：障碍只对本轮图纸成立，旧行不得残留（否则上一版图的柱子会一直
/// “存在着但不可测”地污染净距判定）。
/// </para>
/// <para>
/// <b>来源哈希</b>：末了写 <see cref="SemanticOverlay.RoomSourceHash"/> = 本轮图纸哈希，
/// 供 <see cref="MarkStaleRooms"/> 判定候选是否过期。
/// </para>
/// </summary>
public static partial class CommandRouter
{
    /// <summary>房名文本的名字可信长度上限（字符）：更长的文本多为说明/图名整行，不是房间名。</summary>
    private const int MaxRoomNameLength = 20;

    /// <summary>
    /// 由墙段+遍历实体+词表算出房间候选与障碍集并落 overlay。
    /// 确认保留：同 Id 且 PolygonHash 未变且 old.Confirmed → 继承 Confirmed/By/Ts；
    /// 其余重置未确认。障碍集整表替换。最后写 overlay.RoomSourceHash = drawingHash。
    /// </summary>
    internal static void ApplyRoomArtifacts(SemanticOverlay overlay, IReadOnlyList<WallSegment> walls,
        IReadOnlyList<WalkedEntity> walked, IReadOnlyList<SkillPackage>? packages, string? drawingHash)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        walls ??= Array.Empty<WallSegment>();
        walked ??= Array.Empty<WalkedEntity>();

        // 锚点：文字实体的 trim 值 → 词表/名字可信判据。Reconstruct 内部按 Handle Ordinal 排序，结果确定。
        var lexicon = RoomNameLexicon.Resolve(packages);
        var anchors = new List<RoomAnchor>();
        foreach (var w in walked)
        {
            if (w.Entity is not TextEntity t) continue;
            string name = (t.Value ?? "").Trim();
            if (!IsRoomName(name, lexicon)) continue;
            anchors.Add(RoomReconstructor.AnchorFromWalked(w, name));
        }

        // 旧行以 Id 建索引（重复 Id 只认首行：Upsert 保证唯一，但手工编辑的 overlay 可能不唯一）。
        var previous = new Dictionary<string, RoomCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var old in overlay.RoomCandidates) previous.TryAdd(old.Id, old);

        var candidates = RoomReconstructor.Reconstruct(walls, anchors);
        overlay.RoomCandidates.Clear();
        foreach (var c in candidates)
        {
            // 继承条件：同 Id + 同 PolygonHash + 旧行已确认（形状没变，确认仍然成立）。
            if (previous.TryGetValue(c.Id, out var old)
                && string.Equals(old.PolygonHash, c.PolygonHash, StringComparison.Ordinal)
                && old.Confirmed)
            {
                overlay.UpsertRoomCandidate(c with
                {
                    Confirmed = true,
                    ConfirmedBy = old.ConfirmedBy,
                    ConfirmedTs = old.ConfirmedTs,
                });
            }
            else overlay.UpsertRoomCandidate(c);
        }

        // 障碍集整表替换：先收集再落表（Collect 会读 overlay.Annotations/NativeEntities/ExplodeEvidence，
        // 与候选表无关，故顺序不影响结果）。
        var obstacles = ObstacleCollector.Collect(
            walked, overlay, overlay.NativeEntities, overlay.ExplodeEvidence, walls);
        overlay.Obstacles.Clear();
        foreach (var o in obstacles) overlay.UpsertObstacle(o);

        overlay.RoomSourceHash = drawingHash;
    }

    /// <summary>
    /// 图纸哈希变化 → 清除全部确认并按新哈希更新 RoomSourceHash；返回是否有失效。
    /// 哈希未变 → 原样返回 false（幂等：调用方可能每次命令都调一次）。
    /// </summary>
    internal static bool MarkStaleRooms(SemanticOverlay overlay, string drawingHash)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        if (string.Equals(overlay.RoomSourceHash, drawingHash, StringComparison.Ordinal)) return false;

        bool any = false;
        for (int i = 0; i < overlay.RoomCandidates.Count; i++)
        {
            var c = overlay.RoomCandidates[i];
            if (!c.Confirmed) continue;
            overlay.RoomCandidates[i] = c with { Confirmed = false, ConfirmedBy = null, ConfirmedTs = null };
            any = true;
        }
        overlay.RoomSourceHash = drawingHash;
        return any;
    }

    /// <summary>
    /// 文本是否可当房名：<b>词表命中</b>即收（内置 13 词 + 院标 rooms.yaml）；
    /// 未命中但“像房名”也收——真实图纸的房名（商铺/楼梯间…）不一定在词表里，且调用方可能
    /// 没传 skill 包；把疑似房名收成候选是 fail-closed 的（候选恒需人工确认才可被消费），
    /// 漏收才是静默丢房间。
    /// <para>
    /// “像房名”＝非空、含至少一个文字字符（纯数字/符号的尺寸·标高·轴号剔除）、
    /// 长度 ≤ <see cref="MaxRoomNameLength"/>（整行说明/图名剔除）。
    /// </para>
    /// </summary>
    private static bool IsRoomName(string name, IReadOnlyCollection<string> lexicon)
    {
        if (name.Length == 0) return false;
        if (lexicon.Contains(name)) return true;
        if (name.Length > MaxRoomNameLength) return false;
        foreach (char ch in name)
            if (char.IsLetter(ch)) return true;   // CJK 亦为 Letter
        return false;
    }
}
