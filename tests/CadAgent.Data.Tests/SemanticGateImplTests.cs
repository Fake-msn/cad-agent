using CadAgent.Core;

namespace CadAgent.Data.Tests;

public class SemanticGateImplTests
{
    [Fact]
    public void RealGate_AllowsHumanConfirmed_RefusesMissing()
    {
        var o = new SemanticOverlay();
        var gate = new CadAgent.Data.Semantic.SemanticGate(o);
        Assert.False(gate.Check(new[] { SemanticClass.Wall }).Allowed);
        o.UpsertAnnotation(new SemanticAnnotation("h1", SemanticClass.Wall, Provenance.HumanConfirmed, 1.0, "人工"));
        Assert.True(gate.Check(new[] { SemanticClass.Wall }).Allowed);
        Assert.Contains("Door", gate.Check(new[] { SemanticClass.Door }).Reason);
    }

    // I-6 / manual-room spec §6：确认链（RoomConfirmationService.Confirm）→ Room 语义 → SemanticGate 放行。
    // 待确认 / 低于闸口置信度 / 已驳回均不算；幅面作用域与实体级口径不放松。
    [Fact]
    public void RealGate_RoomConfirmedManualCandidate_SatisfiesRoom_PendingOrRejectedDoNot()
    {
        static RoomCandidate Room(double conf, bool confirmed, bool rejected = false, string? sheet = null) =>
            new("room-manual-1", "商铺", sheet, new[] { 0d, 0, 1, 0, 1, 1, 0, 1 }, null, 1.0, conf,
                Provenance.HumanConfirmed, new[] { "A1" }, RoomCandidateFlags.None, new string('0', 64),
                confirmed, confirmed ? "tester" : null, confirmed ? DateTimeOffset.UnixEpoch : null, rejected);

        var o = new SemanticOverlay();
        var gate = new CadAgent.Data.Semantic.SemanticGate(o);
        Assert.False(gate.Check(new[] { SemanticClass.Room }).Allowed);                 // 无标注/无候选 → 拒
        o.UpsertRoomCandidate(Room(1.0, confirmed: false));
        Assert.False(gate.Check(new[] { SemanticClass.Room }).Allowed);                 // 待确认不算
        o.UpsertRoomCandidate(Room(0.75, confirmed: true));
        Assert.False(gate.Check(new[] { SemanticClass.Room }).Allowed);                 // 低于闸口置信度不算
        o.UpsertRoomCandidate(Room(1.0, confirmed: true, rejected: true));
        Assert.False(gate.Check(new[] { SemanticClass.Room }).Allowed);                 // 已驳回不算
        o.UpsertRoomCandidate(Room(1.0, confirmed: true));
        Assert.True(gate.Check(new[] { SemanticClass.Room }).Allowed);                  // 已确认人工候选 = Room 语义
        // 幅面作用域（同标注 legacy 口径）：SheetId=null 全局兼容放行；S1 候选只放行 S1。
        Assert.True(gate.CheckContext(new[] { SemanticClass.Room }, null, "S1").Allowed);
        o.UpsertRoomCandidate(Room(1.0, confirmed: true, sheet: "S1"));
        Assert.True(gate.CheckContext(new[] { SemanticClass.Room }, null, "S1").Allowed);
        Assert.False(gate.CheckContext(new[] { SemanticClass.Room }, null, "S2").Allowed);
        // 实体级（targetHandle 非空）仍只认实体标注，不拿区域候选冒充实体语义。
        Assert.False(gate.CheckContext(new[] { SemanticClass.Room }, "A1").Allowed);
    }
}
