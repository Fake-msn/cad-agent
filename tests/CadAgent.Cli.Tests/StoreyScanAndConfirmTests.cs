using System.Text.Json;
using CadAgent.Core;
using CadAgent.Cli;
using CadAgent.Data;

namespace CadAgent.Cli.Tests;

/// <summary>切片#6 T5：scan 自动解析楼层（零 COM）、人工确认跨重扫保留、图名变化即失效、
/// storeys 列表与 confirm-storey（单值/区间/列表）语义。
/// R3 夹具口径：纯 DXF 无标题栏 → Sheets.Count=1（S0 "(单幅面)"，实测值），实体 TEXT 不进
/// SheetRecord.Name——故判别语义直接测 <see cref="CommandRouter.ApplyStoreys"/>（合成 SheetRecord），
/// CLI E2E 用预置 overlay（Storeys+正确 StoreySourceHash）；scan E2E 只断言 storey-parsed 审计存在。</summary>
public class StoreyScanAndConfirmTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "storey-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string _dwg;

    public StoreyScanAndConfirmTests()
    {
        Directory.CreateDirectory(_dir);
        _dwg = Path.Combine(_dir, "plan.dxf");
        // 两个幅面：S0=三层平面图，S1=1~3层平面图（区间→待确认）
        File.WriteAllText(_dwg, """
0
SECTION
2
ENTITIES
0
TEXT
8
0
10
0
20
0
40
250
1
三层平面图
0
ENDSEC
0
EOF
""");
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

    private SemanticOverlay Overlay() =>
        SemanticOverlay.Load(Path.Combine(_dir, ".cadagent", "semantic.json"));

    private string AuditPath => Path.Combine(_dir, ".cadagent", "audit.db");

    private string CurrentHash() => CommandRouter.ComputeStoreySourceHash(DrawingSession.Load(_dwg).Sheets);

    /// <summary>预置 overlay（R3b）：Storeys + 正确 StoreySourceHash，模拟 scan 后状态。</summary>
    private void PresetOverlay(params StoreyRecord[] storeys)
    {
        var overlay = new SemanticOverlay { StoreySourceHash = CurrentHash() };
        foreach (var s in storeys) overlay.UpsertStorey(s);
        Directory.CreateDirectory(Path.Combine(_dir, ".cadagent"));
        overlay.Save(Path.Combine(_dir, ".cadagent", "semantic.json"));
    }

    private static StoreyRecord Rec(string sheetId, string? label, int[] floors, bool confirmed = false) => new(
        sheetId, label, floors, FloorKind.Upper, "[Name] 三层平面图", confirmed ? 1.0 : 0.95,
        confirmed ? Provenance.HumanConfirmed : Provenance.GeometryInference,
        false, confirmed, confirmed ? "alice" : null, confirmed ? DateTimeOffset.UtcNow : null);

    private static SheetRecord Sheet(string id, string name) => new(
        id, name, null, null, null, null, (0, 0, 1, 1), null, new Dictionary<string, string>());

    private static OperatorIdentity Op => new("tester", Role.Draw);

    private static List<string> Kinds(string auditPath) =>
        new SqliteAuditStore(auditPath).ReadAll().Select(r => r.Entry.Kind).ToList();

    // ---------- (a) ApplyStoreys 判别语义（R3a：Parse→ToRecord→Upsert/审计） ----------

    [Fact]
    public void ApplyStoreys_SingleFloor_AutoConfident95()
    {
        var sheets = new[] { Sheet("S0", "三层平面图") };
        string hash = CommandRouter.ComputeStoreySourceHash(sheets);
        var overlay = new SemanticOverlay();

        var summary = CommandRouter.ApplyStoreys(overlay, sheets, hash);

        var st = Assert.Single(overlay.Storeys);
        Assert.Equal(new[] { 3 }, st.Floors);
        Assert.Equal(0.95, st.Confidence, 2);
        Assert.False(st.RequiresConfirmation);
        Assert.Equal(Provenance.GeometryInference, st.Provenance);
        Assert.False(st.Confirmed);
        Assert.Equal(hash, overlay.StoreySourceHash);
        // R1 save-before-audit：storey-parsed 记账移出 ApplyStoreys（scan 在 Save 成功后写），
        // 解析层不得记账；汇总返回值即记账载荷。
        //（原 DoesNotContain(storey-parsed) 断言打在从未写入的 a1.db 上恒真，属假判别已删；
        //  真正承担「先落盘后审计」次序判别的是 Scan_OverlaySaveFails_NoStoreyParsedAudit。）
        Assert.Equal(1, summary.Count);
        Assert.Equal(1, summary.Parsed);
        Assert.Equal(0, summary.Pending);
        Assert.Equal(0, summary.Stale);
        Assert.Equal(0, summary.Unresolved);
    }

    [Fact]
    public void ApplyStoreys_Range_Pending05AndRequiresConfirmation()
    {
        var sheets = new[] { Sheet("S0", "1~3层平面图") };
        string hash = CommandRouter.ComputeStoreySourceHash(sheets);
        var overlay = new SemanticOverlay();

        CommandRouter.ApplyStoreys(overlay, sheets, hash);

        var st = Assert.Single(overlay.Storeys);
        Assert.Equal(new[] { 1, 2, 3 }, st.Floors);
        Assert.Equal(0.5, st.Confidence, 2);
        Assert.True(st.RequiresConfirmation);   // 永不自动归属
    }

    [Fact]
    public void ApplyStoreys_SameHash_KeepsHumanConfirmation()
    {
        var sheets = new[] { Sheet("S0", "三层平面图") };
        string hash = CommandRouter.ComputeStoreySourceHash(sheets);
        var ts = DateTimeOffset.UtcNow;
        var overlay = new SemanticOverlay { StoreySourceHash = hash };
        overlay.UpsertStorey(new StoreyRecord("S0", "3", new[] { 3 }, FloorKind.Upper,
            "e", 1.0, Provenance.HumanConfirmed, false, true, "alice", ts));

        CommandRouter.ApplyStoreys(overlay, sheets, hash);

        var st = Assert.Single(overlay.Storeys);
        Assert.True(st.Confirmed);
        Assert.Equal("alice", st.ConfirmedBy);
        Assert.Equal(ts, st.ConfirmedTs);
    }

    [Fact]
    public void ApplyStoreys_HashChanged_InvalidatesConfirmation_StaleAuditOnlyAfterSave()
    {
        var sheets = new[] { Sheet("S0", "三层平面图") };
        var overlay = new SemanticOverlay { StoreySourceHash = "old-hash" };
        overlay.UpsertStorey(new StoreyRecord("S0", "3", new[] { 3 }, FloorKind.Upper,
            "e", 1.0, Provenance.HumanConfirmed, false, true, "alice", DateTimeOffset.UtcNow));
        string auditPath = Path.Combine(_dir, "a4.db");
        var err = new StringWriter();

        var summary = CommandRouter.ApplyStoreys(overlay, sheets, CommandRouter.ComputeStoreySourceHash(sheets));

        var st = Assert.Single(overlay.Storeys);
        Assert.False(st.Confirmed);                      // 失效 → 回到解析态
        // D 次序断言：stale 记账与 storey-parsed 同为 Save 成功后写（镜像 R9）——
        // ApplyStoreys 阶段不得留痕；Save 失败则失效不留痕（不做 HumanConfirmed 固化的假账）。
        //（原 DoesNotContain(storey-stale) 断言打在 AppendStaleAudits 之前的空 a4.db 上恒真，
        //  属假判别已删；次序判别由 Scan_OverlaySaveFails_NoStoreyParsedAudit 承担，
        //  本例只承担 Save 成功后镜像记账的正判别（下方 Contains）。）
        Assert.Equal(1, summary.Stale);
        Assert.Equal(new[] { "S0" }, summary.StaleSheetIds);

        CommandRouter.AppendStaleAudits(summary, new SqliteAuditStore(auditPath), Op, "sess", err);   // Save 成功后镜像记账

        Assert.Contains(Kinds(auditPath), k => k == "storey-stale");
        Assert.Contains("S0", err.ToString());
    }

    // ---------- (b) CLI E2E（R3b：预置 overlay 跑 confirm-storey / storeys / scan） ----------

    [Fact]
    public void ConfirmStorey_SingleFloor_WritesHumanConfirmedAndAudit()
    {
        PresetOverlay(Rec("S0", "3", new[] { 3 }));

        var (code, _, _) = Run("semantic", "confirm-storey", "--drawing", _dwg, "--sheet", "S0", "--floor", "3");

        Assert.Equal(0, code);
        var st = Overlay().Storeys.First(s => s.SheetId == "S0");
        Assert.True(st.Confirmed);
        Assert.Equal(Provenance.HumanConfirmed, st.Provenance);
        Assert.Equal(new[] { 3 }, st.Floors);
        Assert.Equal(1.0, st.Confidence, 2);             // spec D6-2：HumanConfirmed 1.0
        Assert.Contains(Kinds(AuditPath), k => k == "storey-confirmed");
    }

    [Fact]
    public void ConfirmStorey_RangeFloors_AcceptsListSyntax()
    {
        PresetOverlay(Rec("S0", null, new[] { 1, 2, 3 }));

        foreach (var (opt, syntax) in new[] { ("1-3", "range"), ("1~3", "tilde"), ("1,2,3", "list") })
        {
            var (code, _, _) = Run("semantic", "confirm-storey", "--drawing", _dwg, "--sheet", "S0", "--floors", opt);
            // R1 nit：syntax 参与断言消息（原 `_ = syntax` 死写法）——失败时指明哪种写法不被接受。
            Assert.True(code == 0, $"{syntax} 写法（--floors {opt}）应被接受");
            Assert.Equal(new[] { 1, 2, 3 }, Overlay().Storeys.First(s => s.SheetId == "S0").Floors);
        }
    }

    [Fact]
    public void ConfirmStorey_MultiFloor_DisclosesSharedSheet()
    {
        PresetOverlay(Rec("S0", null, new[] { 1, 2, 3 }));

        var (code, stdout, _) = Run("semantic", "confirm-storey", "--drawing", _dwg, "--sheet", "S0", "--floors", "1-3");

        Assert.Equal(0, code);
        using var doc = JsonDocument.Parse(stdout);
        Assert.Equal(new[] { 1, 2, 3 }, doc.RootElement.GetProperty("floors").EnumerateArray().Select(e => e.GetInt32()).ToArray());
        Assert.True(doc.RootElement.GetProperty("shared").GetBoolean());   // 显式披露共享
    }

    [Fact]
    public void ConfirmStorey_StaleHash_RejectsWithStoreyStaleAudit()
    {
        var overlay = new SemanticOverlay { StoreySourceHash = "deadbeef" };
        overlay.UpsertStorey(Rec("S0", "3", new[] { 3 }, confirmed: true));
        Directory.CreateDirectory(Path.Combine(_dir, ".cadagent"));
        overlay.Save(Path.Combine(_dir, ".cadagent", "semantic.json"));

        var (code, _, err) = Run("semantic", "confirm-storey", "--drawing", _dwg, "--sheet", "S0", "--floor", "3");

        Assert.Equal(1, code);
        Assert.Contains("S0", err);
        Assert.Contains(Kinds(AuditPath), k => k == "storey-stale");
    }

    [Fact]
    public void ConfirmStorey_UnknownSheet_ExitsOne()
    {
        PresetOverlay(Rec("S0", "3", new[] { 3 }));
        var (code, _, err) = Run("semantic", "confirm-storey", "--drawing", _dwg, "--sheet", "S99", "--floor", "1");
        Assert.Equal(1, code);
        Assert.Contains("S99", err);
    }

    [Fact]
    public void Storeys_Json_ListsPendingAndConfirmed()
    {
        PresetOverlay(Rec("S0", "3", new[] { 3 }, confirmed: true), Rec("S1", null, new[] { 1, 2, 3 }));
        var (code, stdout, _) = Run("semantic", "storeys", "--json");
        Assert.Equal(0, code);
        using var doc = JsonDocument.Parse(stdout);
        var arr = doc.RootElement.GetProperty("storeys");
        Assert.Equal(2, arr.GetArrayLength());                       // 两幅面逐条列出（不再只验 >=1）
        // 具体值与夹具逐字一致（顺序按 SheetId 序：S0 已确认，S1 未确认）——键存在性不再冒充判别。
        var s0 = arr[0];
        Assert.Equal("S0", s0.GetProperty("sheetId").GetString());
        Assert.Equal("3", s0.GetProperty("floorLabel").GetString());
        Assert.Equal(new[] { 3 }, s0.GetProperty("floors").EnumerateArray().Select(e => e.GetInt32()).ToArray());
        Assert.Equal("Upper", s0.GetProperty("kind").GetString());
        Assert.Equal(1.0, s0.GetProperty("confidence").GetDouble(), 2);   // HumanConfirmed 1.0
        Assert.True(s0.GetProperty("confirmed").GetBoolean());
        Assert.False(s0.GetProperty("requiresConfirmation").GetBoolean()); // Rec 夹具口径：requires=false
        Assert.Equal("alice", s0.GetProperty("confirmedBy").GetString());
        var s1 = arr[1];
        Assert.Equal("S1", s1.GetProperty("sheetId").GetString());
        Assert.Null(s1.GetProperty("floorLabel").GetString());            // 多值共享无单一 label
        Assert.Equal(new[] { 1, 2, 3 }, s1.GetProperty("floors").EnumerateArray().Select(e => e.GetInt32()).ToArray());
        Assert.False(s1.GetProperty("confirmed").GetBoolean());
        Assert.False(s1.GetProperty("requiresConfirmation").GetBoolean()); // Rec 夹具口径：requires=false
        Assert.Null(s1.GetProperty("confirmedBy").GetString());
        Assert.Equal(CurrentHash(), doc.RootElement.GetProperty("storeySourceHash").GetString());
    }

    [Fact]
    public void ConfirmStorey_MissingDrawing_ExitsOne()
    {
        var (code, _, err) = Run("semantic", "confirm-storey", "--sheet", "S0", "--floor", "1");
        Assert.Equal(1, code);
        Assert.Contains("--drawing", err);
    }

    [Fact]
    public void Scan_WritesStoreyParsedAuditOnly()
    {
        var (code, stdout, _) = Run("semantic", "scan", "--drawing", _dwg);
        Assert.Equal(0, code);
        Assert.Contains(Kinds(AuditPath), k => k == "storey-parsed");
        // 加性：旧键仍在
        using var doc = JsonDocument.Parse(stdout);
        Assert.True(doc.RootElement.TryGetProperty("version", out _));
        // R3c（Sheets.Count=1 实测）：唯一幅面无层号 → 空归属/待确认，不硬造层数
        var o = Overlay();
        Assert.Single(o.Storeys);
        Assert.Empty(o.Storeys[0].Floors);
        Assert.True(o.Storeys[0].RequiresConfirmation);
        Assert.False(string.IsNullOrEmpty(o.StoreySourceHash));
    }

    [Fact]
    public void ConfirmStorey_FloorAndFloorsTogether_UsageError()
    {
        // R1 nit：--floor 与 --floors 并给 → 用法错误（二选一）+ exit 1，不静默取前者。
        var (code, _, err) = Run("semantic", "confirm-storey", "--drawing", _dwg, "--sheet", "S0",
            "--floor", "3", "--floors", "1-3");

        Assert.Equal(1, code);
        Assert.Contains("二选一", err);
    }

    [Fact]
    public void Scan_OverlaySaveFails_NoStoreyParsedAudit()
    {
        // R1 save-before-audit 次序判别（可观察行为，无 mock）：把 semantic.json 顶成同名目录，
        // overlay Save 的 File.Move 必失败——记账先于落盘的次序会先写下 storey-parsed 再崩；
        // 先落盘后审计则 Save 失败 → 不记账 + 如实报错 exit 1（能判别 Save 未发生即够）。
        Directory.CreateDirectory(Path.Combine(_dir, ".cadagent", "semantic.json"));

        var (code, _, err) = Run("semantic", "scan", "--drawing", _dwg);

        Assert.Equal(1, code);
        Assert.NotEmpty(err);                                    // 如实报错
        Assert.DoesNotContain(Kinds(AuditPath), k => k == "storey-parsed");
    }

    [Fact]
    public void Rescan_SameSheets_KeepsHumanConfirmation()
    {
        PresetOverlay(Rec("S0", "3", new[] { 3 }, confirmed: true));

        Run("semantic", "scan", "--drawing", _dwg);   // 同图重扫

        Assert.True(Overlay().Storeys.First(s => s.SheetId == "S0").Confirmed);
    }
}
