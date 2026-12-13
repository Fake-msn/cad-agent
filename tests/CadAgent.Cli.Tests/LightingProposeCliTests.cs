using System.Text.Json;
using CadAgent.Core;
using CadAgent.Cli;
using CadAgent.Core.Audit;

namespace CadAgent.Cli.Tests;

/// <summary>切片#1 T7：lighting propose/proposals。夹具直接预置 semantic.json（已确认房间+障碍）
/// 与 agentDir/rules/grid.yaml；审计经 SqliteAuditStore.ReadAll 读回。</summary>
public class LightingProposeCliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lighting-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string _agentDir;

    public LightingProposeCliTests()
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

    private static RoomCandidate Room(string id, bool confirmed) =>
        new(id, "商铺", "S0", new[] { 0d, 0, 6000, 0, 6000, 6000, 0, 6000 },
            new InscribeRect(0, 0, 6000, 6000), 36, 0.75, Provenance.GeometryInference,
            Array.Empty<string>(), RoomCandidateFlags.None, "poly-" + id, confirmed,
            confirmed ? "Fake-msn" : null, confirmed ? DateTimeOffset.UtcNow : null);

    private void SeedOverlay()
    {
        var overlay = new SemanticOverlay();
        overlay.UpsertRoomCandidate(Room("room-1", confirmed: true));
        overlay.UpsertObstacle(new ObstacleItem("w1", SemanticClass.Wall, "any",
            new[] { 0d, 0, 0, 1300, 6000, 0 }, null, ObstacleSource.Native, "S0", true));
        overlay.Save(Path.Combine(_agentDir, "semantic.json"));
    }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.Append("--project").Append(_dir).ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    private List<string> Kinds() =>
        new SqliteAuditStore(Path.Combine(_agentDir, "audit.db")).ReadAll().Select(r => r.Entry.Kind).ToList();

    [Fact]
    public void Propose_ConfirmedRoom_WritesProposalThenAudit()
    {
        var (code, stdout, _) = Run("lighting", "propose");
        Assert.Equal(0, code);
        string path = Path.Combine(_agentDir, "lighting-proposals.json");
        Assert.True(File.Exists(path));
        var rows = JsonSerializer.Deserialize<List<LightingProposal>>(File.ReadAllText(path))!;
        Assert.Single(rows);
        Assert.Equal("room-1", rows[0].RoomId);
        Assert.Equal(ProposalStatus.Proposed, rows[0].Status);
        Assert.Equal(4, rows[0].Points.Count);
        Assert.Contains("净距按灯具中心计算", rows[0].RuleRef);
        Assert.Contains("\"proposed\":1", stdout.Replace(" ", ""));
        Assert.Contains("lighting-proposed", Kinds());
    }

    [Fact]
    public void Propose_ConflictingPoint_RecordsNudge()
    {
        Run("lighting", "propose");
        var rows = JsonSerializer.Deserialize<List<LightingProposal>>(
            File.ReadAllText(Path.Combine(_agentDir, "lighting-proposals.json")))!;
        Assert.NotEmpty(rows[0].Nudges);
        Assert.Contains(rows[0].Nudges, n => n.Direction == "+X" && n.StepIndex == 1);
    }

    [Fact]
    public void Propose_NoConfirmedRooms_ExitsTwoWithSkipDisclosure()
    {
        var overlay = new SemanticOverlay();
        overlay.UpsertRoomCandidate(Room("room-x", confirmed: false));
        overlay.Save(Path.Combine(_agentDir, "semantic.json"));
        var (code, stdout, _) = Run("lighting", "propose");
        Assert.Equal(2, code);
        Assert.Contains("skip", stdout);
        Assert.Contains("room-x", stdout);
        Assert.Contains("未确认", stdout);
    }

    [Fact]
    public void Propose_NoGridRule_ExitsTwoWithSkipDisclosure()
    {
        File.Delete(Path.Combine(_agentDir, "rules", "grid.yaml"));
        var (code, stdout, _) = Run("lighting", "propose");
        Assert.Equal(2, code);
        Assert.Contains("无匹配排布规则", stdout);
    }

    [Fact]
    public void Propose_RoomFilter_KeepsOtherRoomProposals()
    {
        var overlay = SemanticOverlay.Load(Path.Combine(_agentDir, "semantic.json"));
        overlay.UpsertRoomCandidate(Room("room-2", confirmed: true));
        overlay.Save(Path.Combine(_agentDir, "semantic.json"));
        Run("lighting", "propose");
        Run("lighting", "propose", "--room", "room-2");
        var rows = JsonSerializer.Deserialize<List<LightingProposal>>(
            File.ReadAllText(Path.Combine(_agentDir, "lighting-proposals.json")))!;
        Assert.Equal(2, rows.Count);
        Assert.Contains(rows, r => r.RoomId == "room-1");
        Assert.Contains(rows, r => r.RoomId == "room-2");
    }

    [Fact]
    public void Propose_UnknownRoomFilter_ExitsOne()
    {
        var (code, _, err) = Run("lighting", "propose", "--room", "nope");
        Assert.Equal(1, code);
        Assert.Contains("nope", err);
    }

    [Fact]
    public void Propose_NegativeHalfSize_ExitsOne()
    {
        var (code, _, err) = Run("lighting", "propose", "--half-size", "-5");
        Assert.Equal(1, code);
        Assert.Contains("--half-size", err);
    }

    [Fact]
    public void Propose_CorruptOverlay_ExitsOneWithIntakeRejected()
    {
        File.WriteAllText(Path.Combine(_agentDir, "semantic.json"), "{ not json");
        var (code, _, _) = Run("lighting", "propose");
        Assert.Equal(1, code);
        Assert.Contains("intake-rejected", Kinds());
    }

    [Fact]
    public void Proposals_Json_ListsProposal()
    {
        Run("lighting", "propose");
        var (code, stdout, _) = Run("lighting", "proposals", "--json");
        Assert.Equal(0, code);
        Assert.Contains("room-1", stdout);
        Assert.Contains("\"status\":\"Proposed\"", stdout.Replace(" ", ""));
    }

    [Fact]
    public void Proposals_CorruptFile_ExitsOneWithIntakeRejected()
    {
        File.WriteAllText(Path.Combine(_agentDir, "lighting-proposals.json"), "{ not json");
        var (code, _, _) = Run("lighting", "proposals");
        Assert.Equal(1, code);
        Assert.Contains("intake-rejected", Kinds());
    }

    [Fact]
    public void Proposals_NoProposalsYet_ExitsZeroWithGuidance()
    {
        var (code, stdout, _) = Run("lighting", "proposals");
        Assert.Equal(0, code);
        Assert.Contains("lighting propose", stdout);
    }

    [Fact]
    public void Propose_ProposalSaveFails_ExitsOneWithoutLightingProposedAudit()
    {
        // 先落盘后审计的次序判别：把提案路径占成目录 → Save 必失败 → 不得留下 lighting-proposed 账。
        Directory.CreateDirectory(Path.Combine(_agentDir, "lighting-proposals.json"));
        var (code, _, err) = Run("lighting", "propose");
        Assert.Equal(1, code);
        Assert.Contains("落盘失败", err);
        Assert.DoesNotContain("lighting-proposed", Kinds());
    }

    // Ruling R28⑤：--room 合并对损坏提案文件不静默——intake-rejected + stderr 披露，按未录入继续。
    [Fact]
    public void Propose_RoomFilter_CorruptProposalFile_ReportsIntakeRejectedAndContinues()
    {
        string path = Path.Combine(_agentDir, "lighting-proposals.json");
        File.WriteAllText(path, "{ not json");
        var (code, _, err) = Run("lighting", "propose", "--room", "room-1");
        Assert.Equal(0, code);
        Assert.Contains("损坏", err);
        Assert.Contains("intake-rejected", Kinds());
        var rows = JsonSerializer.Deserialize<List<LightingProposal>>(File.ReadAllText(path))!;
        Assert.Single(rows);                        // 新提案已落盘（损坏文件被正常覆盖）
        Assert.Equal("room-1", rows[0].RoomId);
        Assert.Equal(ProposalStatus.Proposed, rows[0].Status);
    }

    // Ruling R28⑥：全量零提案不清空既有——不 Save、不记 lighting-proposed，只披露。
    [Fact]
    public void Propose_ZeroFresh_KeepsExistingProposalFileAndSkipsAudit()
    {
        Assert.Equal(0, Run("lighting", "propose").Code);
        string path = Path.Combine(_agentDir, "lighting-proposals.json");
        string before = File.ReadAllText(path);
        Assert.NotEmpty(before);
        int proposedBefore = Kinds().Count(k => k == "lighting-proposed");

        File.Delete(Path.Combine(_agentDir, "rules", "grid.yaml"));           // 缺排布规则 → 零提案
        var (code, stdout, _) = Run("lighting", "propose");
        Assert.Equal(2, code);
        Assert.Equal(before, File.ReadAllText(path));                         // 既有提案原样保留
        Assert.Contains("保留既有提案", stdout);
        Assert.Equal(proposedBefore, Kinds().Count(k => k == "lighting-proposed"));   // 无新增账
    }

    // Ruling R29（major）：--half-size>0 链路——落盘提案 SizeKnown=true 且无中心距披露串。
    [Fact]
    public void Propose_HalfSizePositive_WritesSizeKnownWithoutCenterDisclosure()
    {
        var (code, _, _) = Run("lighting", "propose", "--half-size", "50");
        Assert.Equal(0, code);
        string path = Path.Combine(_agentDir, "lighting-proposals.json");
        Assert.True(File.Exists(path));
        var rows = JsonSerializer.Deserialize<List<LightingProposal>>(File.ReadAllText(path))!;
        Assert.Single(rows);
        Assert.NotEmpty(rows[0].Points);
        Assert.All(rows[0].Points, pt => Assert.True(pt.SizeKnown));
        Assert.DoesNotContain("净距按灯具中心计算", rows[0].RuleRef);
    }

    // Ruling R31④（spec 明列 minor）：非法规则 YAML → exit 1 + stderr「规则加载失败」（实现已有分支，纯补测）。
    [Fact]
    public void Propose_InvalidRuleYaml_ExitsOneWithRuleLoadFailure()
    {
        File.WriteAllText(Path.Combine(_agentDir, "rules", "grid.yaml"), @"
id:
source:
  standard: project-local
  clause: slice-1-default
  excerpt: 非法规则夹具（id 空）
  verification: pending-original
force: recommended
severity: low
check:
  type: lighting-grid
  params:
    spacingMm: 3000
    block: LAMP
");
        var (code, _, err) = Run("lighting", "propose");
        Assert.Equal(1, code);
        Assert.Contains("规则加载失败", err);
    }
}
