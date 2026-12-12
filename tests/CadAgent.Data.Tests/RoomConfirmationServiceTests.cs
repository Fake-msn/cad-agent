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
        Assert.Equal(RoomConfirmFailure.NotFound, r.Failure);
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
        Assert.Equal(RoomConfirmFailure.Stale, r.Failure);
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
        Assert.Equal(RoomConfirmFailure.Rejected, r.Failure);   // 确认侧永不幂等放行
        Assert.NotNull(r.Candidate);                            // 行已定位 → 审计可用规范 Id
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
    public void Reject_Twice_IsIdempotent()
    {
        var o = new SemanticOverlay { RoomSourceHash = "h1" };
        o.UpsertRoomCandidate(Cand("room-t1", confirmed: true));
        Assert.True(RoomConfirmationService.Reject(o, "room-t1", "Fake-msn", "h1").Ok);
        var snapshot = o.RoomCandidates[0];
        Assert.True(snapshot.Rejected);
        Assert.Null(snapshot.ConfirmedTs);

        var second = RoomConfirmationService.Reject(o, "room-t1", "Fake-msn", "h1");

        Assert.True(second.Ok);                                // 重复驳回=幂等成功，不报错（spec §9）
        Assert.Same(snapshot, o.RoomCandidates[0]);             // 行原样返回，不改任何字段
        Assert.Equal(RoomConfirmFailure.None, second.Failure);
        Assert.True(second.Candidate!.Rejected);
        Assert.Null(o.RoomCandidates[0].ConfirmedTs);           // 时间戳不动
        Assert.Single(o.RoomCandidates);
    }

    [Fact]
    public void Reject_OnStaleDrawing_FailsClosedWithStaleReason()
    {
        var o = new SemanticOverlay { RoomSourceHash = "h1" };
        o.UpsertRoomCandidate(Cand("room-t1"));

        var r = RoomConfirmationService.Reject(o, "room-t1", "Fake-msn", "h2");

        Assert.False(r.Ok);
        Assert.Contains("过期", r.Error);
        Assert.Equal(RoomConfirmFailure.Stale, r.Failure);
        Assert.False(o.RoomCandidates[0].Rejected);
    }

    [Fact]
    public void Reject_UnknownId_FailsClosedWithNotFoundReason()
    {
        var o = new SemanticOverlay { RoomSourceHash = "h1" };

        var r = RoomConfirmationService.Reject(o, "room-nope", "Fake-msn", "h1");

        Assert.False(r.Ok);
        Assert.Contains("room-nope", r.Error);
        Assert.Equal(RoomConfirmFailure.NotFound, r.Failure);
        Assert.Null(r.Candidate);
    }

    [Fact]
    public void IsStale_ComparesHashAndTreatsNullAsStale()
    {
        var o = new SemanticOverlay();
        Assert.True(RoomConfirmationService.IsStale(o, "h1"));      // 旧 overlay 无来源哈希 → 过期
        o.RoomSourceHash = "h1";
        Assert.False(RoomConfirmationService.IsStale(o, "h1"));
        Assert.True(RoomConfirmationService.IsStale(o, "h2"));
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
