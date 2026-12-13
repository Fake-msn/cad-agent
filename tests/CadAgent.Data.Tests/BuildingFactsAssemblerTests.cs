using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Data.Semantic;
using CSMath;

namespace CadAgent.Data.Tests;

/// <summary>切片#6 T3：事实组装——自动归属/共享复制/待确认未归属/驳回排除/stale 标注/对账差额。</summary>
public class BuildingFactsAssemblerTests
{
    private static SheetRecord Sheet(string id, string name) =>
        new(id, name, "E-01", "1:100", "电气", null, (0, 0, 100, 100), null, new Dictionary<string, string>());

    private static StoreyRecord Storey(string sheet, int[] floors, bool requires = false,
        bool confirmed = false, FloorKind kind = FloorKind.Upper, double conf = 0.95) =>
        new(sheet, floors.Length == 1 ? floors[0].ToString() : null, floors, kind,
            "图名", conf, confirmed ? Provenance.HumanConfirmed : Provenance.GeometryInference,
            requires, confirmed, confirmed ? "Fake-msn" : null, confirmed ? DateTimeOffset.UnixEpoch : null);

    private static RoomCandidate Room(string id, string sheet, string name, double area,
        RoomCandidateFlags flags = RoomCandidateFlags.None, bool rejected = false, bool confirmed = false) =>
        new(id, name, sheet, new[] { 0d, 0, 6000, 0, 6000, 4000, 0, 4000 },
            new InscribeRect(0, 0, 6000, 4000), area, 0.75, Provenance.NativeParameter,
            new[] { "w1" }, flags, "ph-" + id, confirmed, confirmed ? "Fake-msn" : null,
            confirmed ? DateTimeOffset.UnixEpoch : null, rejected);

    private static SemanticOverlay Overlay(string? roomHash = "rh-1", params object[] items)
    {
        var o = new SemanticOverlay { RoomSourceHash = roomHash };
        foreach (var it in items)
        {
            if (it is StoreyRecord s) o.UpsertStorey(s);
            else if (it is RoomCandidate c) o.UpsertRoomCandidate(c);
        }
        return o;
    }

    [Fact]
    public void Assemble_SingleFloorAuto_GroupsRoomsUnderFloor()
    {
        var o = Overlay(items: new object[]
        {
            Storey("S0", new[] { 3 }),
            Room("room-a", "S0", "商铺", 24),
        });
        var f = BuildingFactsAssembler.Assemble(o, new[] { Sheet("S0", "三层平面图") }, null, "rh-1");

        var floor = Assert.Single(f.Floors);
        Assert.Equal("floor:3", floor.FactId);
        Assert.Equal(3, floor.Number);
        Assert.Single(floor.OwnSheets);
        Assert.Single(floor.Rooms);
        Assert.Equal("room:room-a", floor.Rooms[0].FactId);
        Assert.Empty(floor.SharedSheets);
        Assert.False(f.RoomsStale);
    }

    [Fact]
    public void Assemble_ConfirmedSharedSheet_ReplicatesRoomsWithSharedAcross()
    {
        var o = Overlay(items: new object[]
        {
            Storey("S1", new[] { 1, 2, 3 }, requires: false, confirmed: true, conf: 1.0),
            Room("room-b", "S1", "商铺", 30),
        });
        var f = BuildingFactsAssembler.Assemble(o, new[] { Sheet("S1", "1~3层平面图") }, null, "rh-1");

        Assert.Equal(3, f.Floors.Count);
        Assert.All(f.Floors, fl =>
        {
            Assert.Single(fl.SharedSheets);
            Assert.Empty(fl.OwnSheets);
            Assert.Equal(new[] { 1, 2, 3 }, fl.Rooms[0].SharedAcross);   // 共享披露
        });
    }

    [Fact]
    public void Assemble_UnconfirmedRange_GoesToUnassignedWithPendingFloors()
    {
        var o = Overlay(items: new object[]
        {
            Storey("S2", new[] { 1, 2, 3 }, requires: true, conf: 0.5),
            Room("room-c", "S2", "商铺", 20),
        });
        var f = BuildingFactsAssembler.Assemble(o, new[] { Sheet("S2", "1~3层平面图") }, null, "rh-1");

        Assert.Empty(f.Floors);
        var s = Assert.Single(f.UnassignedSheets);
        Assert.Equal(new[] { 1, 2, 3 }, s.PendingFloors);
        Assert.Single(f.UnassignedRooms);           // 房间不进任何楼层
    }

    [Fact]
    public void Assemble_RejectedCandidate_ExcludedFromLists()
    {
        var o = Overlay(items: new object[]
        {
            Storey("S0", new[] { 1 }),
            Room("room-d", "S0", "杂物间", 5, rejected: true),
        });
        var f = BuildingFactsAssembler.Assemble(o, new[] { Sheet("S0", "一层平面图") }, null, "rh-1");
        Assert.Empty(Assert.Single(f.Floors).Rooms);
    }

    [Fact]
    public void Assemble_RoomsStale_WhenHashMismatch()
    {
        var o = Overlay(roomHash: "old", items: new object[] { Storey("S0", new[] { 1 }) });
        var f = BuildingFactsAssembler.Assemble(o, new[] { Sheet("S0", "一层平面图") }, null, "new");
        Assert.True(f.RoomsStale);
    }

    [Fact]
    public void Assemble_Reconciliation_ReportsMissingAndExtra()
    {
        var o = Overlay(items: new object[]
        {
            Storey("S0", new[] { 1 }),
            Storey("S3", new[] { 4 }),
        });
        var building = new BuildingRecord(3, 1, "Fake-msn", DateTimeOffset.UnixEpoch);  // 地上3层 地下1层
        var f = BuildingFactsAssembler.Assemble(o,
            new[] { Sheet("S0", "一层平面图"), Sheet("S3", "四层平面图") }, building, "rh-1");

        Assert.Equal(3, f.Reconciliation.AuthoritativeAbove);
        Assert.Equal(new[] { 1, 4 }, f.Reconciliation.IndependentFloors);
        Assert.Contains(2, f.Reconciliation.Missing);      // 2 层平面缺失
        Assert.Contains(-1, f.Reconciliation.Missing);     // 地下 1 层缺失
        Assert.Contains(4, f.Reconciliation.Extra);        // 4 层超出权威地上 3 层
    }

    [Fact]
    public void Assemble_NoAuthoritativeFloors_ReconciliationOnlyDisclosesFound()
    {
        var o = Overlay(items: new object[] { Storey("S0", new[] { 2 }) });
        var f = BuildingFactsAssembler.Assemble(o, new[] { Sheet("S0", "二层平面图") }, null, "rh-1");
        Assert.Null(f.Reconciliation.AuthoritativeAbove);
        Assert.Empty(f.Reconciliation.Missing);
        Assert.Equal(new[] { 2 }, f.Reconciliation.IndependentFloors);
    }

    [Fact]
    public void Assemble_TypedBucketFloor_UsesKindFactId()
    {
        var o = Overlay(items: new object[]
        {
            Storey("S9", Array.Empty<int>(), kind: FloorKind.Roof),
            Room("room-e", "S9", "屋面机房", 8),
        });
        var f = BuildingFactsAssembler.Assemble(o, new[] { Sheet("S9", "屋面平面图") }, null, "rh-1");
        var floor = Assert.Single(f.Floors);
        Assert.Equal("floor:roof", floor.FactId);
        Assert.Null(floor.Number);
        Assert.Single(floor.Rooms);
    }

    [Fact]
    public void DesignNoteScan_OverflowNumberString_SkipsEvidenceWithoutThrowing()
    {
        var r = DesignNoteFloorScanner.Scan(new[]
        {
            new WalkedEntity(new TextEntity { Value = "地上99999999999999999999层", Height = 250, InsertPoint = (XYZ)new XY(0, 0) },
                "t-overflow", "0dt", 0, 0, "S0", new[] { (0d, 0d) }),
        });
        Assert.Empty(r);   // 解析失败→跳过该条证据（不猜、不崩）
    }

    /// <summary>major②（不变量：共享图纸每层显式披露）：共享 SheetFact（PendingFloors=覆盖集合）与
    /// RoomFact.SharedAcross 的披露行逐字钉住；一屏多层共享时逐层各披露一次。
    /// 变异心算：删/改 RenderFacts 的「共享平面」行、「共享自…层图纸」行或逐层披露——本例必红。</summary>
    [Fact]
    public void RenderFacts_SharedSheetAndSharedRooms_DisclosesEachFloorExplicitly()
    {
        var sharedSheet = new SheetFact("sheet:S1", "S1", "1~3层平面图", null, "1:100", "电气", new[] { 1, 2, 3 });
        var sharedRoom = new RoomFact("room:room-b", "room-b", "商铺", 30.0, "已确认", new[] { 1, 2, 3 });
        var floors = new[] { 1, 2, 3 }
            .Select(n => new FloorFact($"floor:{n}", n, n.ToString(),
                n == 1 ? FloorKind.Ground : FloorKind.Upper,
                Array.Empty<SheetFact>(), new[] { sharedSheet }, new[] { sharedRoom }, Array.Empty<string>()))
            .ToList();
        var facts = new BuildingFacts(floors, Array.Empty<SheetFact>(), Array.Empty<RoomFact>(),
            new Reconciliation(null, null, Array.Empty<int>(), new[] { 1, 2, 3 }, Array.Empty<int>(), Array.Empty<int>()),
            Array.Empty<FloorEvidence>(), false);

        string md = BuildingDescriptionService.RenderFacts(facts, "d.dwg");

        // 披露行逐字对照 BuildingDescriptionService.RenderFacts 实际渲染措辞（措辞漂移即红）。
        string sheetLine = "- 共享平面：1~3层平面图（覆盖 1/2/3 层）[fact:sheet:S1]";
        string roomLine = $"- 房间：商铺 {30.0:F2} m²（已确认，共享自 1/2/3 层图纸）[fact:room:room-b]";
        Assert.Equal(3, Occurrences(md, sheetLine));                  // 逐层披露，每层各一次
        Assert.Equal(3, Occurrences(md, roomLine));                   // SharedAcross 披露同理
        Assert.Contains("### 1 层 [fact:floor:1]", md);               // 三层各自立目（逐层语境）
        Assert.Contains("### 2 层 [fact:floor:2]", md);
        Assert.Contains("### 3 层 [fact:floor:3]", md);
        Assert.Contains("- 共享平面覆盖：1,2,3 [fact:building:floors]", md);   // 对账行同披露共享覆盖
    }

    private static int Occurrences(string md, string line) =>
        md.Split(new[] { line }, StringSplitOptions.None).Length - 1;
}
