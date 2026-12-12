using System.Text.Json;
using CadAgent.Core;
using CadAgent.Cli;
using CadAgent.Data;
using CadAgent.Data.Tests;

namespace CadAgent.Cli.Tests;

/// <summary>切片#2 T8：semantic rooms / confirm-room 命令面——列表、确认、驳回、过期拒绝、
/// 审计 kind 与 exit code。
/// 控制器裁定 R1：CLI 测试用 <c>--project &lt;dir&gt;</c>（Run 自行推导 agentDir=.cadagent）；
/// R7：夹具是真 .dxf（DrawingSession.Load 可读），不用不存在的 .dwg。</summary>
public class RoomConfirmCliTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "rooms-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string _drawing;
    private readonly string _overlayPath;
    private readonly string _auditPath;

    public RoomConfirmCliTests()
    {
        Directory.CreateDirectory(_dir);
        _drawing = Path.Combine(_dir, "plain.dxf");
        // F4（PR#44 合并前修复波）：CreateTempDxf 的临时源用后即删——复制内容留在 _dir 内
        // 随 Dispose 整目录清理，%TEMP% 不留 cadagent-test-*.dxf 孤儿。
        string temp = DxfFixture.CreateTempDxf(DxfFixture.AddSampleLine);
        try { File.WriteAllBytes(_drawing, File.ReadAllBytes(temp)); }
        finally { File.Delete(temp); }
        _overlayPath = Path.Combine(_dir, ".cadagent", "semantic.json");
        _auditPath = Path.Combine(_dir, ".cadagent", "audit.db");
        // 预置 overlay：两个候选（一个可确认、一个已驳回）+ 与当前图纸一致的 RoomSourceHash
        var overlay = new SemanticOverlay { RoomSourceHash = CurrentHash() };
        overlay.UpsertRoomCandidate(Cand("room-a"));
        overlay.UpsertRoomCandidate(Cand("room-b", rejected: true));
        Directory.CreateDirectory(Path.Combine(_dir, ".cadagent"));
        overlay.Save(_overlayPath);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string CurrentHash() => DrawingSession.Load(_drawing).ComputeHash();

    private static RoomCandidate Cand(string id, bool rejected = false) => new(
        id, "商铺", "S0", new[] { 0d, 0, 6000, 0, 6000, 4000, 0, 4000 },
        new InscribeRect(0, 0, 6000, 4000), 24.0, 0.75, Provenance.NativeParameter,
        new[] { "w1" }, RoomCandidateFlags.None, "ph-1", false, null, null, rejected);

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.Append("--project").Append(_dir).ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    [Fact]
    public void Rooms_ListsCandidatesWithStateAndGeometry()
    {
        var (code, stdout, _) = Run("semantic", "rooms", "--drawing", _drawing, "--json");
        Assert.Equal(0, code);
        using var doc = JsonDocument.Parse(stdout);
        var rooms = doc.RootElement.GetProperty("rooms");
        Assert.Equal(2, rooms.GetArrayLength());
        var a = rooms.EnumerateArray().First(r => r.GetProperty("id").GetString() == "room-a");
        Assert.Equal(24.0, a.GetProperty("areaM2").GetDouble(), 6);
        Assert.Equal(6000.0, a.GetProperty("inscribeRect").GetProperty("width").GetDouble(), 6);
        Assert.False(a.GetProperty("confirmed").GetBoolean());
        Assert.True(a.GetProperty("confidence").GetDouble() < 0.8);      // 不变量 2 可见
    }

    [Fact]
    public void ConfirmRoom_WritesConfirmationAndAudit()
    {
        var (code, _, _) = Run("semantic", "confirm-room", "--id", "room-a", "--drawing", _drawing);
        Assert.Equal(0, code);

        var overlay = SemanticOverlay.Load(_overlayPath);
        Assert.True(overlay.RoomCandidates.First(c => c.Id == "room-a").Confirmed);

        var audit = new SqliteAuditStore(_auditPath);
        Assert.Contains(audit.ReadAll().Select(r => r.Entry.Kind), k => k == "room-confirmed");
    }

    [Fact]
    public void ConfirmRoom_RejectFlag_WritesRejection()
    {
        var (code, _, _) = Run("semantic", "confirm-room", "--id", "room-a", "--reject", "--drawing", _drawing);
        Assert.Equal(0, code);
        var overlay = SemanticOverlay.Load(_overlayPath);
        Assert.True(overlay.RoomCandidates.First(c => c.Id == "room-a").Rejected);

        var audit = new SqliteAuditStore(_auditPath);
        var row = Assert.Single(audit.ReadAll(), r => r.Entry.Kind == "room-rejected");
        Assert.Equal("room-a", row.Entry.Target);                 // 审计 target 用规范 Id
        Assert.Contains("\"id\":\"room-a\"", row.Entry.ParamsJson);
    }

    [Fact]
    public void ConfirmRoom_RejectTwice_StaysExitZero()
    {
        var (first, _, _) = Run("semantic", "confirm-room", "--id", "room-a", "--reject", "--drawing", _drawing);
        var (second, _, _) = Run("semantic", "confirm-room", "--id", "room-a", "--reject", "--drawing", _drawing);

        Assert.Equal(0, first);
        Assert.Equal(0, second);                                  // 幂等：重复驳回不是错误
        Assert.Equal(2, new SqliteAuditStore(_auditPath).ReadAll().Count(r => r.Entry.Kind == "room-rejected"));
    }

    [Fact]
    public void Rooms_StaleBadge_TrueForMismatchedHash()
    {
        var overlay = SemanticOverlay.Load(_overlayPath);
        overlay.RoomSourceHash = "stale-hash";
        overlay.Save(_overlayPath);

        var (code, stdout, _) = Run("semantic", "rooms", "--drawing", _drawing, "--json");

        Assert.Equal(0, code);
        using var doc = JsonDocument.Parse(stdout);
        Assert.True(doc.RootElement.GetProperty("stale").GetBoolean());   // 单一判据 IsStale
    }

    [Fact]
    public void Rooms_CorruptOverlay_ExitsOneWithIntakeRejectedAudit()
    {
        File.WriteAllText(_overlayPath, "{ this is not json");

        var (code, _, err) = Run("semantic", "rooms", "--json");

        Assert.Equal(1, code);
        Assert.NotEqual("", err.Trim());
        var audit = new SqliteAuditStore(_auditPath);
        var row = Assert.Single(audit.ReadAll(), r => r.Entry.Kind == "intake-rejected");
        Assert.Equal("semantic", row.Entry.Source);
        Assert.Equal(_overlayPath, row.Entry.Target);
        Assert.Contains("File", row.Entry.ParamsJson);
    }

    [Fact]
    public void ConfirmRoom_AlreadyRejected_ExitsOneWithReason()
    {
        var (code, _, err) = Run("semantic", "confirm-room", "--id", "room-b", "--drawing", _drawing);
        Assert.Equal(1, code);
        Assert.Contains("已驳回", err);
    }

    [Fact]
    public void ConfirmRoom_UnknownId_ExitsOne()
    {
        var (code, _, err) = Run("semantic", "confirm-room", "--id", "room-zzz", "--drawing", _drawing);
        Assert.Equal(1, code);
        Assert.Contains("room-zzz", err);
    }

    [Fact]
    public void ConfirmRoom_StaleDrawing_RefusesAndMarksStale()
    {
        var overlay = SemanticOverlay.Load(_overlayPath);
        overlay.UpsertRoomCandidate(Cand("room-a") with { Confirmed = true, ConfirmedBy = "Fake-msn", ConfirmedTs = DateTimeOffset.UnixEpoch });
        overlay.RoomSourceHash = "stale-hash";
        overlay.Save(_overlayPath);

        var (code, _, err) = Run("semantic", "confirm-room", "--id", "room-a", "--drawing", _drawing);

        Assert.Equal(1, code);
        Assert.Contains("过期", err);
        var after = SemanticOverlay.Load(_overlayPath);
        Assert.False(after.RoomCandidates.First(c => c.Id == "room-a").Confirmed);
        var audit = new SqliteAuditStore(_auditPath);
        Assert.Contains(audit.ReadAll().Select(r => r.Entry.Kind), k => k == "room-stale");
    }
}
