using System.Text.Json;
using CadAgent.Core;
using CadAgent.Cli;
using CadAgent.Core.Audit;

namespace CadAgent.Cli.Tests;

/// <summary>切片#1 T8：lighting confirm——确认/驳回/幂等/Mandatory 拒确认/Stale。</summary>
public class LightingConfirmCliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lighting-confirm-" + Guid.NewGuid().ToString("N"));
    private readonly string _agentDir;

    public LightingConfirmCliTests()
    {
        _agentDir = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(Path.Combine(_agentDir, "rules"));
        File.WriteAllText(Path.Combine(_agentDir, "rules", "grid.yaml"), @"
id: grid-default
source:
  standard: project-local
  clause: slice-1-default
  excerpt: 测试网格规则
  verification: pending-original
force: recommended
severity: low
check:
  type: lighting-grid
  params:
    spacingMm: 3000
    block: LAMP
");
        SeedOverlay();
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private static RoomCandidate Room(string id, string polyHash = "poly-1") =>
        new(id, "商铺", "S0", new[] { 0d, 0, 6000, 0, 6000, 6000, 0, 6000 },
            new InscribeRect(0, 0, 6000, 6000), 36, 0.75, Provenance.GeometryInference,
            Array.Empty<string>(), RoomCandidateFlags.None, polyHash, true, "Fake-msn", DateTimeOffset.UtcNow);

    private void SeedOverlay(string polyHash = "poly-1")
    {
        var overlay = new SemanticOverlay();
        overlay.UpsertRoomCandidate(Room("room-1", polyHash));
        overlay.Save(Path.Combine(_agentDir, "semantic.json"));
    }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.Append("--project").Append(_dir).ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    private string ProposalPath => Path.Combine(_agentDir, "lighting-proposals.json");

    private List<LightingProposal> Rows() =>
        JsonSerializer.Deserialize<List<LightingProposal>>(File.ReadAllText(ProposalPath))!;

    private List<string> Kinds() =>
        new SqliteAuditStore(Path.Combine(_agentDir, "audit.db")).ReadAll().Select(r => r.Entry.Kind).ToList();

    [Fact]
    public void Confirm_MissingRoomOption_ExitsOneWithOptionName()
    {
        Run("lighting", "propose");
        var (code, _, err) = Run("lighting", "confirm");
        Assert.Equal(1, code);
        Assert.Contains("--room", err);
    }

    [Fact]
    public void Confirm_UnknownRoom_ExitsOne()
    {
        Run("lighting", "propose");
        var (code, _, err) = Run("lighting", "confirm", "--room", "nope");
        Assert.Equal(1, code);
        Assert.Contains("nope", err);
    }

    [Fact]
    public void Confirm_ProposedRoom_SetsConfirmedAndAudits()
    {
        Run("lighting", "propose");
        var (code, stdout, _) = Run("lighting", "confirm", "--room", "room-1");
        Assert.Equal(0, code);
        var p = Rows().Single();
        Assert.Equal(ProposalStatus.Confirmed, p.Status);
        Assert.False(string.IsNullOrWhiteSpace(p.ConfirmedBy));   // 操作者身份来自本机角色配置，不钉具体账号
        Assert.NotNull(p.ConfirmedTs);
        Assert.Contains("lighting-confirmed", Kinds());
        Assert.Contains("room-1", stdout);
    }

    [Fact]
    public void Confirm_Twice_IsIdempotentAndDoesNotDoubleAudit()
    {
        Run("lighting", "propose");
        Run("lighting", "confirm", "--room", "room-1");
        int before = Kinds().Count(k => k == "lighting-confirmed");
        var (code, _, _) = Run("lighting", "confirm", "--room", "room-1");
        Assert.Equal(0, code);
        Assert.Equal(before, Kinds().Count(k => k == "lighting-confirmed"));
        Assert.Equal(ProposalStatus.Confirmed, Rows().Single().Status);
    }

    [Fact]
    public void Reject_SetsRejectedWithReasonAndAudits()
    {
        Run("lighting", "propose");
        var (code, _, _) = Run("lighting", "confirm", "--room", "room-1", "--reject", "--reason", "间距过大");
        Assert.Equal(0, code);
        var p = Rows().Single();
        Assert.Equal(ProposalStatus.Rejected, p.Status);
        Assert.Equal("间距过大", p.RejectReason);
        Assert.Contains("lighting-rejected", Kinds());
    }

    [Fact]
    public void Reject_Twice_IsIdempotentAndDoesNotDoubleAudit()
    {
        Run("lighting", "propose");
        Run("lighting", "confirm", "--room", "room-1", "--reject", "--reason", "间距过大");
        int before = Kinds().Count(k => k == "lighting-rejected");
        var (code, stdout, _) = Run("lighting", "confirm", "--room", "room-1", "--reject", "--reason", "间距过大");
        Assert.Equal(0, code);
        Assert.Contains("idempotent", stdout);
        Assert.Equal(before, Kinds().Count(k => k == "lighting-rejected"));
        Assert.Equal(ProposalStatus.Rejected, Rows().Single().Status);
    }

    [Fact]
    public void Confirm_MandatoryUnresolvedViolation_RefusesWithRuleId()
    {
        File.WriteAllText(Path.Combine(_agentDir, "rules", "mandatory.yaml"), @"
id: clr-mandatory-wall
source:
  standard: project-local
  clause: slice-1-default
  excerpt: 测试强制净距
  verification: pending-original
force: mandatory
severity: high
check:
  type: clearance
  params:
    minMm: 5000
    targets:
      - Wall
");
        var overlay = SemanticOverlay.Load(Path.Combine(_agentDir, "semantic.json"));
        overlay.UpsertObstacle(new ObstacleItem("w1", SemanticClass.Wall, "any",
            new[] { 0d, 0, 0, 5000, 6000, 0 }, null, ObstacleSource.Native, "S0", true));
        overlay.Save(Path.Combine(_agentDir, "semantic.json"));
        Run("lighting", "propose");
        var (code, _, err) = Run("lighting", "confirm", "--room", "room-1");
        Assert.Equal(1, code);
        Assert.Contains("clr-mandatory-wall", err);
        Assert.Equal(ProposalStatus.Proposed, Rows().Single().Status);
        Assert.DoesNotContain("lighting-confirmed", Kinds());
    }

    [Fact]
    public void Confirm_StaleSourceHash_MarksStaleAndExitsOne()
    {
        Run("lighting", "propose");
        SeedOverlay(polyHash: "poly-changed");     // 房间多边形哈希变化 → 源哈希不符
        var (code, _, err) = Run("lighting", "confirm", "--room", "room-1");
        Assert.Equal(1, code);
        Assert.Equal(ProposalStatus.Stale, Rows().Single().Status);
        Assert.Contains("lighting-stale", Kinds());
        Assert.Contains("propose", err);
    }

    [Fact]
    public void Confirm_StaleThenRepropose_CanConfirmAgain()
    {
        Run("lighting", "propose");
        SeedOverlay(polyHash: "poly-changed");
        Run("lighting", "confirm", "--room", "room-1");
        Run("lighting", "propose");
        var (code, _, _) = Run("lighting", "confirm", "--room", "room-1");
        Assert.Equal(0, code);
        Assert.Equal(ProposalStatus.Confirmed, Rows().Single().Status);
    }

    [Fact]
    public void Confirm_NoProposals_ExitsTwo()
    {
        var (code, _, _) = Run("lighting", "confirm", "--room", "room-1");
        Assert.Equal(2, code);
    }

    // —— 追加防御（主控指针，关闭 Task 7 审查 low）：Stale 判定之后、Mandatory 判定之前 ——
    [Fact]
    public void Confirm_RoomUnconfirmedAfterRescan_RefusesAndKeepsProposal()
    {
        Run("lighting", "propose");
        // 重扫后房间确认被清（同 polygonHash → 源哈希不变，不走 Stale 路径）
        var overlay = SemanticOverlay.Load(Path.Combine(_agentDir, "semantic.json"));
        overlay.UpsertRoomCandidate(Room("room-1") with { Confirmed = false, ConfirmedBy = null, ConfirmedTs = null });
        overlay.Save(Path.Combine(_agentDir, "semantic.json"));
        var (code, _, err) = Run("lighting", "confirm", "--room", "room-1");
        Assert.Equal(1, code);
        Assert.Contains("未确认", err);
        Assert.Equal(ProposalStatus.Proposed, Rows().Single().Status);
        Assert.DoesNotContain("lighting-confirmed", Kinds());
    }

    // Ruling R31②：Rejected 不可复活（对齐 #2 confirm-room 第二闸先例）——非 --reject confirm 直接
    // exit 1，状态仍 Rejected、不记账。
    [Fact]
    public void Confirm_RejectedProposal_RefusesConfirmKeepsRejectedAndSkipsAudit()
    {
        Run("lighting", "propose");
        Run("lighting", "confirm", "--room", "room-1", "--reject", "--reason", "间距过大");
        int before = Kinds().Count(k => k == "lighting-confirmed");
        var (code, _, err) = Run("lighting", "confirm", "--room", "room-1");
        Assert.Equal(1, code);
        Assert.Contains("驳回", err);
        Assert.Contains("propose", err);   // 引导重新 propose（不可复活）
        Assert.Equal(ProposalStatus.Rejected, Rows().Single().Status);
        Assert.Equal(before, Kinds().Count(k => k == "lighting-confirmed"));   // 不记账
    }

    // Ruling R31② 的救济路径：驳回后按 stderr 指引重新 lighting propose → 状态回 Proposed、可确认。
    [Fact]
    public void Confirm_RejectedThenRepropose_CanConfirmAgain()
    {
        Run("lighting", "propose");
        Run("lighting", "confirm", "--room", "room-1", "--reject", "--reason", "间距过大");
        Assert.Equal(0, Run("lighting", "propose").Code);
        Assert.Equal(ProposalStatus.Proposed, Rows().Single().Status);
        var (code, _, _) = Run("lighting", "confirm", "--room", "room-1");
        Assert.Equal(0, code);
        Assert.Equal(ProposalStatus.Confirmed, Rows().Single().Status);
        Assert.Contains("lighting-confirmed", Kinds());
    }
}
