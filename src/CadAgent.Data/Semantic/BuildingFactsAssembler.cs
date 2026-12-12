using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>
/// 事实组装（切片#6 spec §7）。每条事实带稳定 FactId 与 source；共享归属必须披露。
/// 消费规则：仅 RequiresConfirmation=false 的 Storey 可归属；区间/列表（多楼层）复制房间到各层并标 SharedAcross。
/// </summary>
public static class BuildingFactsAssembler
{
    public static BuildingFacts Assemble(SemanticOverlay overlay, IReadOnlyList<SheetRecord> sheets,
        BuildingRecord? building, string? currentDrawingHash)
    {
        bool stale = !string.Equals(overlay.RoomSourceHash ?? "", currentDrawingHash ?? "", StringComparison.Ordinal);
        var storeyById = overlay.Storeys.ToDictionary(s => s.SheetId, StringComparer.Ordinal);
        var roomsBySheet = overlay.RoomCandidates
            .Where(c => !c.Rejected)
            .GroupBy(c => c.SheetId ?? "", StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.OrderBy(c => c.Id, StringComparer.Ordinal).ToList(), StringComparer.Ordinal);

        var floors = new Dictionary<string, FloorBuilder>(StringComparer.Ordinal);
        var unassignedSheets = new List<SheetFact>();
        var unassignedRooms = new List<RoomFact>();
        var independent = new SortedSet<int>();
        var shared = new SortedSet<int>();

        foreach (var sheet in sheets.OrderBy(s => s.SheetId, StringComparer.Ordinal))
        {
            var sf = new SheetFact($"sheet:{sheet.SheetId}", sheet.SheetId, sheet.Name, sheet.Number,
                sheet.Scale, sheet.Discipline, Array.Empty<int>());
            storeyById.TryGetValue(sheet.SheetId, out var st);
            var rooms = roomsBySheet.GetValueOrDefault(sheet.SheetId) ?? new List<RoomCandidate>();

            if (st is null || st.RequiresConfirmation)
            {
                // PendingFloors 双语义：UnassignedSheets 语境=待确认楼层集合，SharedSheets 语境=覆盖楼层集合。
                unassignedSheets.Add(sf with { PendingFloors = st?.Floors.ToArray() ?? Array.Empty<int>() });
                unassignedRooms.AddRange(rooms.Select(c => RoomFactOf(c, Array.Empty<int>())));
                continue;
            }

            if (st.Floors.Count == 0)                       // 类型桶
            {
                var fb = Get(floors, $"floor:{st.Kind.ToString().ToLowerInvariant()}", null, st.Kind);
                fb.OwnSheets.Add(sf);
                fb.Rooms.AddRange(rooms.Select(c => RoomFactOf(c, Array.Empty<int>())));
                fb.Evidence.Add(st.Evidence);
                continue;
            }

            if (st.Floors.Count == 1)
            {
                var fb = Get(floors, $"floor:{st.Floors[0]}", st.Floors[0], st.Kind);
                fb.OwnSheets.Add(sf);
                fb.Rooms.AddRange(rooms.Select(c => RoomFactOf(c, Array.Empty<int>())));
                fb.Evidence.Add(st.Evidence);
                independent.Add(st.Floors[0]);
                continue;
            }

            // 共享图纸：复制房间到每个楼层并披露 SharedAcross
            foreach (int n in st.Floors)
            {
                var fb = Get(floors, $"floor:{n}", n, n < 0 ? FloorKind.Basement : n == 1 ? FloorKind.Ground : FloorKind.Upper);
                fb.SharedSheets.Add(sf with { PendingFloors = st.Floors.ToArray() });
                fb.Rooms.AddRange(rooms.Select(c => RoomFactOf(c, st.Floors.ToArray())));
                fb.Evidence.Add(st.Evidence);
                if (!independent.Contains(n)) shared.Add(n);
            }
        }

        var expected = new SortedSet<int>();
        if (building?.Above is > 0) for (int i = 1; i <= building.Above; i++) expected.Add(i);
        if (building?.Below is > 0) for (int i = 1; i <= building.Below; i++) expected.Add(-i);
        var covered = new SortedSet<int>(independent); covered.UnionWith(shared);
        var missing = expected.Where(n => !covered.Contains(n)).ToList();
        var extra = covered.Where(n => expected.Count > 0 && !expected.Contains(n)).ToList();

        var recon = new Reconciliation(building?.Above, building?.Below,
            independent.ToList(), shared.Except(independent).ToList(), missing, extra);

        return new BuildingFacts(
            floors.Values.OrderBy(f => f.Number ?? int.MaxValue).ThenBy(f => f.FactId, StringComparer.Ordinal)
                .Select(f => f.Build()).ToList(),
            unassignedSheets, unassignedRooms, recon,
            DesignNoteFloorScanner.Scan(Array.Empty<WalkedEntity>()),   // 由 CLI 传入覆盖（见 Task 7）
            stale);
    }

    private static FloorBuilder Get(Dictionary<string, FloorBuilder> map, string factId, int? number, FloorKind kind)
    {
        if (!map.TryGetValue(factId, out var fb)) map[factId] = fb = new FloorBuilder(factId, number, kind);
        return fb;
    }

    private static RoomFact RoomFactOf(RoomCandidate c, IReadOnlyList<int> sharedAcross)
    {
        string state = c.Confirmed ? "已确认"
            : c.Flags.HasFlag(RoomCandidateFlags.Assumed) ? "假定区域（禁自动布灯）"
            : c.Flags.HasFlag(RoomCandidateFlags.Rotated) ? "旋转房间（禁自动布灯）"
            : c.Flags.HasFlag(RoomCandidateFlags.Unassigned) ? "未归属"
            : "待确认";
        return new RoomFact($"room:{c.Id}", c.Id, c.Name ?? "(无名)", c.AreaM2, state, sharedAcross);
    }

    private sealed class FloorBuilder
    {
        public FloorBuilder(string factId, int? number, FloorKind kind) { FactId = factId; Number = number; Kind = kind; }
        public string FactId { get; } public int? Number { get; } public FloorKind Kind { get; }
        public List<SheetFact> OwnSheets { get; } = new();
        public List<SheetFact> SharedSheets { get; } = new();
        public List<RoomFact> Rooms { get; } = new();
        public List<string> Evidence { get; } = new();
        public FloorFact Build() => new(FactId, Number, Number?.ToString() ?? Kind.ToString(), Kind,
            OwnSheets, SharedSheets, Rooms, Evidence);
    }
}
