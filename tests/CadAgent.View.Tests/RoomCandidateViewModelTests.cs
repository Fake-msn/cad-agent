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
        // 修复轮 minor：断言落盘委托真的执行，且先于审计（镜像 CLI CommandRouter.Rooms
        // 与 T8 修复轮的「先落盘后审计」口径——落盘失败不得留下声称成功的审计行）。
        var (vm, overlay, audit, ops) = BuildWithOrder(candidates: new[] { Cand("room-a") });
        vm.RefreshCommand.Execute(null);
        vm.SelectedRow = vm.Rows.First(r => r.Id == "room-a");

        vm.ConfirmCommand.Execute(null);

        Assert.True(overlay.RoomCandidates[0].Confirmed);
        Assert.Contains(audit, e => e.Kind == "room-confirmed");
        Assert.Equal("已确认", vm.Rows.First(r => r.Id == "room-a").StateText);
        Assert.Equal("", vm.StatusMessage);
        Assert.Equal(new[] { "save", "audit" }, ops);
    }

    /// <summary>同 Build，但审计/落盘委托按序记入 ops（"audit"/"save"）——用于顺序断言。</summary>
    private static (RoomCandidateViewModel vm, SemanticOverlay overlay, List<AuditEntry> audit,
        List<string> ops) BuildWithOrder(string hash = "h1", params RoomCandidate[] candidates)
    {
        var overlay = new SemanticOverlay { RoomSourceHash = hash };
        foreach (var c in candidates) overlay.UpsertRoomCandidate(c);
        var audit = new List<AuditEntry>();
        var ops = new List<string>();
        var vm = new RoomCandidateViewModel(overlay, () => hash,
            e => { ops.Add("audit"); audit.Add(e); },
            () => ops.Add("save"));
        return (vm, overlay, audit, ops);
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

    /// <summary>修复轮 I1：成功路径确认与驳回都要触发 Changed（View 据此重推画布叠加/头部
    /// 计数）；Confirmed 仅确认触发（既有语义不变）。</summary>
    [Fact]
    public void Changed_FiresOnBothConfirmAndReject_ConfirmedOnlyOnConfirm()
    {
        var (vm, _, _, _) = Build(candidates: new[] { Cand("room-a") });
        int changed = 0, confirmed = 0;
        vm.Changed += () => changed++;
        vm.Confirmed += () => confirmed++;

        vm.SelectedRow = vm.Rows.First(r => r.Id == "room-a");
        vm.RejectCommand.Execute(null);
        Assert.Equal(1, changed);
        Assert.Equal(0, confirmed);

        vm.ConfirmCommand.Execute(null); // 已驳回行不得复活 → 拒绝路径不触发
        Assert.Equal(1, changed);

        var (vm2, _, _, _) = Build(candidates: new[] { Cand("room-b") });
        int changed2 = 0, confirmed2 = 0;
        vm2.Changed += () => changed2++;
        vm2.Confirmed += () => confirmed2++;
        vm2.SelectedRow = vm2.Rows.First(r => r.Id == "room-b");
        vm2.ConfirmCommand.Execute(null);
        Assert.Equal(1, changed2);
        Assert.Equal(1, confirmed2);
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
