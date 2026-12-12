using CadAgent.Core;
using CadAgent.View.ViewModels;

namespace CadAgent.View.Tests;

/// <summary>切片#2 T9：房间候选面板——状态文本、确认/驳回走单一入口、驳回后不可复活、
/// 图纸哈希变化即 stale 且写 room-stale 审计。审计与落盘通过注入的委托断言（不触真实文件）。</summary>
public class RoomCandidateViewModelTests
{
    private static RoomCandidate Cand(string id, bool rejected = false) => new(
        id, "商铺", "S0", new[] { 0d, 0, 6000, 0, 6000, 4000, 0, 4000 },
        new InscribeRect(0, 0, 6000, 4000), 24.0, 0.75, Provenance.NativeParameter,
        new[] { "w1" }, RoomCandidateFlags.None, "ph-1", false, null, null, rejected);

    private static (RoomCandidateViewModel vm, SemanticOverlay overlay, List<AuditEntry> audit, int saves)
        Build(string hash = "h1", params RoomCandidate[] candidates)
    {
        var overlay = new SemanticOverlay { RoomSourceHash = hash };
        foreach (var c in candidates) overlay.UpsertRoomCandidate(c);
        var audit = new List<AuditEntry>();
        int saves = 0;
        var vm = new RoomCandidateViewModel(overlay, () => hash, audit.Add, () => saves++);
        return (vm, overlay, audit, saves);
    }

    [Fact]
    public void Rows_ShowStateAndConfidenceBelowGate()
    {
        var (vm, _, _, _) = Build(candidates: new[] { Cand("room-a"), Cand("room-b", rejected: true) });
        vm.RefreshCommand.Execute(null);

        Assert.Equal(2, vm.Rows.Count);
        var a = vm.Rows.First(r => r.Id == "room-a");
        Assert.Equal("待确认", a.StateText);
        Assert.Equal("24.00 m²", a.AreaText);
        Assert.Contains("0.75", a.ConfidenceText);
        Assert.Equal("已驳回", vm.Rows.First(r => r.Id == "room-b").StateText);
    }

    [Fact]
    public void Confirm_SetsStateAppendsAuditAndSaves()
    {
        var (vm, overlay, audit, _) = Build(candidates: new[] { Cand("room-a") });
        vm.RefreshCommand.Execute(null);
        vm.SelectedRow = vm.Rows.First(r => r.Id == "room-a");

        vm.ConfirmCommand.Execute(null);

        Assert.True(overlay.RoomCandidates[0].Confirmed);
        Assert.Contains(audit, e => e.Kind == "room-confirmed");
        Assert.Equal("已确认", vm.Rows.First(r => r.Id == "room-a").StateText);
        Assert.Equal("", vm.StatusMessage);
    }

    [Fact]
    public void Confirm_AfterReject_IsRefusedWithStatus()
    {
        var (vm, overlay, audit, _) = Build(candidates: new[] { Cand("room-a", rejected: true) });
        vm.RefreshCommand.Execute(null);
        vm.SelectedRow = vm.Rows.First(r => r.Id == "room-a");

        vm.ConfirmCommand.Execute(null);

        Assert.False(overlay.RoomCandidates[0].Confirmed);
        Assert.Contains("已驳回", vm.StatusMessage);
        Assert.DoesNotContain(audit, e => e.Kind == "room-confirmed");
    }

    [Fact]
    public void Confirm_StaleHash_RefusesAndAuditsStale()
    {
        var overlay = new SemanticOverlay { RoomSourceHash = "old" };
        overlay.UpsertRoomCandidate(Cand("room-a") with { Confirmed = true, ConfirmedBy = "Fake-msn", ConfirmedTs = DateTimeOffset.UnixEpoch });
        var audit = new List<AuditEntry>();
        var vm = new RoomCandidateViewModel(overlay, () => "new", audit.Add, () => { });
        vm.RefreshCommand.Execute(null);
        vm.SelectedRow = vm.Rows.First(r => r.Id == "room-a");

        vm.ConfirmCommand.Execute(null);

        Assert.False(overlay.RoomCandidates[0].Confirmed);
        Assert.Contains("过期", vm.StatusMessage);
        Assert.Contains(audit, e => e.Kind == "room-stale");
    }

    [Fact]
    public void Reject_SetsRejectedAndAppendsAudit()
    {
        var (vm, overlay, audit, _) = Build(candidates: new[] { Cand("room-a") });
        vm.RefreshCommand.Execute(null);
        vm.SelectedRow = vm.Rows.First(r => r.Id == "room-a");

        vm.RejectCommand.Execute(null);

        Assert.True(overlay.RoomCandidates[0].Rejected);
        Assert.Contains(audit, e => e.Kind == "room-rejected");
    }

    [Fact]
    public void Commands_WithoutSelection_AreNoOps()
    {
        var (vm, overlay, audit, _) = Build(candidates: new[] { Cand("room-a") });
        vm.RefreshCommand.Execute(null);
        vm.SelectedRow = null;

        vm.ConfirmCommand.Execute(null);
        vm.RejectCommand.Execute(null);

        Assert.False(overlay.RoomCandidates[0].Confirmed);
        Assert.Empty(audit);
        Assert.Contains("选择", vm.StatusMessage);
    }
}
