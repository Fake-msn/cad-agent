using System.Text.Json;
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Cli;
using CadAgent.Core.Audit;

namespace CadAgent.Cli.Tests;

/// <summary>切片#1 T9：lighting write——计划生成、块预检、引擎复用、Written 状态与审计。</summary>
public class LightingWriteCliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lighting-write-" + Guid.NewGuid().ToString("N"));
    private readonly string _agentDir;
    private readonly string _dwg;

    public LightingWriteCliTests()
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
        _dwg = Path.Combine(_dir, "plan.dxf");
        File.WriteAllText(_dwg,
            "0\nSECTION\n2\nBLOCKS\n0\nBLOCK\n8\n0\n2\nLAMP\n70\n0\n10\n0\n20\n0\n30\n0\n3\nLAMP\n1\n\n0\nENDBLK\n0\nENDSEC\n"
            + "0\nSECTION\n2\nENTITIES\n0\nENDSEC\n0\nEOF\n");
        var overlay = new SemanticOverlay();
        overlay.UpsertRoomCandidate(new RoomCandidate("room-1", "商铺", "S0",
            new[] { 0d, 0, 6000, 0, 6000, 6000, 0, 6000 }, new InscribeRect(0, 0, 6000, 6000),
            36, 0.75, Provenance.GeometryInference, Array.Empty<string>(), RoomCandidateFlags.None,
            "poly-1", true, "Fake-msn", DateTimeOffset.UtcNow));
        overlay.Save(Path.Combine(_agentDir, "semantic.json"));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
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

    private void ProposeAndConfirm()
    {
        Run("lighting", "propose");
        Run("lighting", "confirm", "--room", "room-1");
    }

    [Fact]
    public void Write_MissingDrawingOption_ExitsOneWithOptionName()
    {
        ProposeAndConfirm();
        var (code, _, err) = Run("lighting", "write");
        Assert.Equal(1, code);
        Assert.Contains("--drawing", err);
    }

    [Fact]
    public void Write_NoConfirmedProposals_ExitsTwo()
    {
        Run("lighting", "propose");
        var (code, _, _) = Run("lighting", "write", "--drawing", _dwg);
        Assert.Equal(2, code);
    }

    [Fact]
    public void Write_MissingBlock_ExitsOneAndKeepsProposalConfirmed()
    {
        File.WriteAllText(Path.Combine(_agentDir, "rules", "grid.yaml"),
            File.ReadAllText(Path.Combine(_agentDir, "rules", "grid.yaml")).Replace("block: LAMP", "block: NOPE"));
        ProposeAndConfirm();
        var (code, _, err) = Run("lighting", "write", "--drawing", _dwg);
        Assert.Equal(1, code);
        Assert.Contains("NOPE", err);
        Assert.Equal(ProposalStatus.Confirmed, Rows().Single().Status);
        Assert.DoesNotContain("lighting-written", Kinds());
    }

    [Fact]
    public void Write_ConfirmedProposal_InsertsBlocksMarksWrittenAndAudits()
    {
        ProposeAndConfirm();
        var (code, _, _) = Run("lighting", "write", "--drawing", _dwg);
        Assert.Equal(0, code);
        Assert.Equal(ProposalStatus.Written, Rows().Single().Status);
        Assert.Contains("lighting-written", Kinds());
        var session = CadAgent.Data.DrawingSession.Load(_dwg);
        Assert.Equal(4, session.Doc.Entities.OfType<Insert>().Count());
    }

    [Fact]
    public void Write_StaleProposal_RefusesAndAuditsStale()
    {
        ProposeAndConfirm();
        var overlay = SemanticOverlay.Load(Path.Combine(_agentDir, "semantic.json"));
        overlay.UpsertRoomCandidate(overlay.RoomCandidates[0] with { PolygonHash = "poly-changed" });
        overlay.Save(Path.Combine(_agentDir, "semantic.json"));
        var (code, _, err) = Run("lighting", "write", "--drawing", _dwg);
        Assert.Equal(1, code);
        Assert.Contains("lighting-stale", Kinds());
        Assert.Contains("propose", err);
        Assert.Equal(ProposalStatus.Stale, Rows().Single().Status);
    }

    [Fact]
    public void Write_Twice_DoesNotDuplicateInserts()
    {
        ProposeAndConfirm();
        Run("lighting", "write", "--drawing", _dwg);
        var (code, _, _) = Run("lighting", "write", "--drawing", _dwg);
        Assert.Equal(2, code);                 // 首次写后提案转 Written，二次写无已确认提案 → exit 2
        var session = CadAgent.Data.DrawingSession.Load(_dwg);
        Assert.Equal(4, session.Doc.Entities.OfType<Insert>().Count());
    }

    // Ruling R26：Written 终态不可被 confirm 降级重写。
    [Fact]
    public void Confirm_AfterWritten_RefusesDowngradeWithoutReaudit()
    {
        ProposeAndConfirm();
        Assert.Equal(0, Run("lighting", "write", "--drawing", _dwg).Code);
        int confirmedBefore = Kinds().Count(k => k == "lighting-confirmed");
        Assert.Equal(1, confirmedBefore);

        var (code, _, err) = Run("lighting", "confirm", "--room", "room-1");
        Assert.Equal(1, code);
        Assert.Contains("Written", err);
        Assert.Equal(ProposalStatus.Written, Rows().Single().Status);          // 状态不变
        Assert.Equal(confirmedBefore, Kinds().Count(k => k == "lighting-confirmed"));  // 不记账
        var session = CadAgent.Data.DrawingSession.Load(_dwg);
        Assert.Equal(4, session.Doc.Entities.OfType<Insert>().Count());        // 图未再动
    }

    // Ruling R27：overlay 房间确认被清（PolygonHash 未变、非 Stale）→ write 拒写。
    [Fact]
    public void Write_RoomConfirmationCleared_RefusesWithoutWriting()
    {
        ProposeAndConfirm();
        var overlay = SemanticOverlay.Load(Path.Combine(_agentDir, "semantic.json"));
        overlay.UpsertRoomCandidate(overlay.RoomCandidates[0] with { Confirmed = false });
        overlay.Save(Path.Combine(_agentDir, "semantic.json"));

        var (code, _, err) = Run("lighting", "write", "--drawing", _dwg);
        Assert.Equal(1, code);
        Assert.Contains("未确认", err);
        Assert.DoesNotContain("lighting-written", Kinds());                     // 不记 lighting-written
        Assert.Equal(ProposalStatus.Confirmed, Rows().Single().Status);         // 提案仍 Confirmed
        var session = CadAgent.Data.DrawingSession.Load(_dwg);
        Assert.Empty(session.Doc.Entities.OfType<Insert>());                   // 图中 Insert=0
    }
}
