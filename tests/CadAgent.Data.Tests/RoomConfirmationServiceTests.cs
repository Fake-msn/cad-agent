using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

/// <summary>切片#2 T8：确认/驳回单一入口——写入 Confirmed/ConfirmedBy、驳回不可复活、
/// 图纸哈希变化即 stale（fail-closed，不静默沿用旧确认）。</summary>
public class RoomConfirmationServiceTests
{
    private static RoomCandidate Cand(string id, string hash = "ph-1", bool confirmed = false, bool rejected = false)
        => new(id, "商铺", "S0", new[] { 0d, 0, 6000, 0, 6000, 4000, 0, 4000 },
            new InscribeRect(0, 0, 6000, 4000), 24.0, 0.75, Provenance.NativeParameter,
            new[] { "w1" }, RoomCandidateFlags.None, hash, confirmed,
            confirmed ? "Fake-msn" : null, confirmed ? DateTimeOffset.UnixEpoch : null, rejected);

    [Fact]
    public void Confirm_SetsConfirmedByAndTimestamp()
    {
        var o = new SemanticOverlay { RoomSourceHash = "h1" };
        o.UpsertRoomCandidate(Cand("room-t1"));

        var r = RoomConfirmationService.Confirm(o, "room-t1", "Fake-msn", "h1");

        Assert.True(r.Ok);
        Assert.True(r.Candidate!.Confirmed);
        Assert.Equal("Fake-msn", r.Candidate.ConfirmedBy);
        Assert.NotNull(r.Candidate.ConfirmedTs);
        Assert.True(o.RoomCandidates[0].Confirmed);
    }

    [Fact]
    public void Confirm_UnknownId_FailsClosed()
    {
        var o = new SemanticOverlay { RoomSourceHash = "h1" };
        var r = RoomConfirmationService.Confirm(o, "room-nope", "Fake-msn", "h1");
        Assert.False(r.Ok);
        Assert.Contains("room-nope", r.Error);
        Assert.Null(r.Candidate);
    }

    [Fact]
    public void Confirm_DrawingHashChanged_IsStaleAndRefused()
    {
        var o = new SemanticOverlay { RoomSourceHash = "h1" };
        o.UpsertRoomCandidate(Cand("room-t1", confirmed: true));

        var r = RoomConfirmationService.Confirm(o, "room-t1", "Fake-msn", "h2");

        Assert.False(r.Ok);
        Assert.Contains("过期", r.Error);
        Assert.False(o.RoomCandidates[0].Confirmed);      // 旧确认已失效
        Assert.Null(o.RoomCandidates[0].ConfirmedBy);
    }

    [Fact]
    public void Confirm_RejectedCandidate_CannotBeRevived()
    {
        var o = new SemanticOverlay { RoomSourceHash = "h1" };
        o.UpsertRoomCandidate(Cand("room-t1", rejected: true));

        var r = RoomConfirmationService.Confirm(o, "room-t1", "Fake-msn", "h1");

        Assert.False(r.Ok);
        Assert.Contains("已驳回", r.Error);
        Assert.False(o.RoomCandidates[0].Confirmed);
    }

    [Fact]
    public void Reject_SetsRejectedAndClearsConfirmation()
    {
        var o = new SemanticOverlay { RoomSourceHash = "h1" };
        o.UpsertRoomCandidate(Cand("room-t1", confirmed: true));

        var r = RoomConfirmationService.Reject(o, "room-t1", "Fake-msn", "h1");

        Assert.True(r.Ok);
        Assert.True(o.RoomCandidates[0].Rejected);
        Assert.False(o.RoomCandidates[0].Confirmed);
    }

    [Fact]
    public void Confirm_IsIdempotent()
    {
        var o = new SemanticOverlay { RoomSourceHash = "h1" };
        o.UpsertRoomCandidate(Cand("room-t1"));
        RoomConfirmationService.Confirm(o, "room-t1", "Fake-msn", "h1");
        var ts = o.RoomCandidates[0].ConfirmedTs;
        var second = RoomConfirmationService.Confirm(o, "room-t1", "Fake-msn", "h1");
        Assert.True(second.Ok);
        Assert.Single(o.RoomCandidates);
        Assert.Equal(ts, o.RoomCandidates[0].ConfirmedTs);      // 重复确认不改时间戳
    }

    [Fact]
    public void List_FiltersBySheetAndOrdersById()
    {
        var o = new SemanticOverlay();
        o.UpsertRoomCandidate(Cand("room-b") with { SheetId = "S1" });
        o.UpsertRoomCandidate(Cand("room-a") with { SheetId = "S0" });
        o.UpsertRoomCandidate(Cand("room-c") with { SheetId = "S0" });

        var s0 = RoomConfirmationService.List(o, "S0");
        Assert.Equal(new[] { "room-a", "room-c" }, s0.Select(c => c.Id));
        Assert.Equal(3, RoomConfirmationService.List(o, null).Count);
    }
}
