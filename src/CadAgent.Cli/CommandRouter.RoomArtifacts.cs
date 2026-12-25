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
/// 其余一律重置为未确认（几何变了，旧确认不再成立）。**驳回（Rejected）同条件继承**，
/// 重扫不得复活被驳回的候选。
/// Id 比较 OrdinalIgnoreCase、
/// PolygonHash 比较 Ordinal（与 <see cref="SemanticOverlay.UpsertRoomCandidate"/> 同口径）；
/// 旧 overlay 若含重复 Id（手工编辑/旧版本），只认首行，不抛异常。
/// </para>
/// <para>
/// <b>障碍集整表替换</b>：障碍只对本轮图纸成立，旧行不得残留（否则上一版图的柱子会一直
/// “存在着但不可测”地污染净距判定）。
/// </para>
/// <para>
/// <b>来源哈希</b>：末了写 <see cref="SemanticOverlay.RoomSourceHash"/> = 本轮图纸哈希，
/// 供 <see cref="RoomConfirmationService.IsStale"/> 判定候选是否过期（确认闸①与列表 stale 徽标
/// 共用的单一判据；R27 裁定：本切片不设独立的「哈希变化即清确认」入口——失效只拦确认闸，
/// 重扫保留逻辑见上方确认保留段）。
/// </para>
/// </summary>
public static partial class CommandRouter
{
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

        // 锚点：文字实体的 trim 值必须命中房名词表（spec §7/D2：房名只来自 skill 词表——
        // 内置默认 + rooms.yaml）；未命中一律不作锚点，说明文字/设备标注不得被当成房间名。
        // Resolve 返回 Ordinal 的 HashSet，Contains 即 Ordinal 精确匹配。
        // Reconstruct 内部按 Handle Ordinal 排序，结果确定。
        var lexicon = RoomNameLexicon.Resolve(packages);
        var anchors = new List<RoomAnchor>();
        foreach (var w in walked)
        {
            if (w.Entity is not TextEntity t) continue;
            string name = (t.Value ?? "").Trim();
            if (name.Length == 0 || !lexicon.Contains(name)) continue;
            anchors.Add(RoomReconstructor.AnchorFromWalked(w, name));
        }

        // spec §6 重扫继承（人工候选保活）：人工设房候选（Provenance=HumanConfirmed）不是扫描产物，
        // 重扫不得抹除或降格。与扫描清单按 PolygonHash 对账：
        // - 同几何扫描候选与人工候选共存 → 按 §4 去重口径收敛为一条，保留人工原行
        //   （人工资格/Id/Name/确认态不动，扫描行不得覆盖 Provenance）；
        // - 未被扫描到的既有候选：人工候选原样保留；既有扫描候选按 R27 口径由新扫描清单整表重算。
        var oldRows = overlay.RoomCandidates.ToList();
        var previous = new Dictionary<string, RoomCandidate>(StringComparer.OrdinalIgnoreCase);
        foreach (var old in oldRows) previous.TryAdd(old.Id, old);

        var candidates = RoomReconstructor.Reconstruct(walls, anchors);
        overlay.RoomCandidates.Clear();

        // 人工候选全量原样保活（Upsert 保证同 Id 单行）。
        var manualHashes = new HashSet<string>(StringComparer.Ordinal);
        foreach (var old in oldRows)
        {
            if (old.Provenance != Provenance.HumanConfirmed) continue;
            manualHashes.Add(old.PolygonHash);
            overlay.UpsertRoomCandidate(old);
        }

        foreach (var c in candidates)
        {
            // 同 PolygonHash 命中人工候选 → 收敛到人工行（已在表中），跳过扫描行（spec §6/§4）。
            if (manualHashes.Contains(c.PolygonHash)) continue;
            // 继承条件：同 Id + 同 PolygonHash（形状没变，人工判定仍然成立）。形状变了即新行——
            // 旧确认/驳回不得跨形状沿用（否则改了图还沿用旧结论）。
            // 既有行若是人工候选（Provenance=HumanConfirmed）不得被同 Id 扫描行覆盖（保人工资格）。
            if (previous.TryGetValue(c.Id, out var old)
                && old.Provenance != Provenance.HumanConfirmed
                && string.Equals(old.PolygonHash, c.PolygonHash, StringComparison.Ordinal))
            {
                // 驳回一律继承：驳回是“这个房间不该自动处理”的人工结论，重扫不得复活
                // （spec §9）。Reconstruct 产出的新行 Rejected 恒为 false，故继承源只有 old.Rejected
                // （不需要 `|| c.Rejected`）。被驳回行经 RoomConfirmationService 时 Confirmed 恒 false，
                // 但 overlay 可能被手工编辑，故确认继承仍显式排除 old.Rejected（双保险，非死代码）。
                bool keepConfirmed = old.Confirmed && !old.Rejected;
                overlay.UpsertRoomCandidate(c with
                {
                    Confirmed = keepConfirmed,
                    ConfirmedBy = keepConfirmed ? old.ConfirmedBy : null,
                    ConfirmedTs = keepConfirmed ? old.ConfirmedTs : null,
                    Rejected = old.Rejected,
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
}
