using System.Text.Json;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Cli;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;
using CadAgent.Data.Tests;

namespace CadAgent.Cli.Tests;

/// <summary>
/// Task 4（manual-room 切片）：CLI semantic make-room——封闭图形 → 人工房间候选（待确认）。
/// 契约：成功 stdout JSON {id,name,areaM2,polygonHash} exit 0 + overlay 落盘 + 审计
/// manual-room-created；失败 stderr「设为房间失败: ...」exit 1 + 审计 manual-room-rejected
/// （失败路径不 Save overlay）；容差非法明文 exit 1（先于任何副作用）。
/// </summary>
public class SemanticMakeRoomTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "make-room-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string _drawing;
    private readonly string _overlayPath;
    private readonly string _auditPath;

    public SemanticMakeRoomTests()
    {
        Directory.CreateDirectory(_dir);
        _drawing = Path.Combine(_dir, "room.dxf");
        string temp = DxfFixture.CreateTempDxf(doc =>
        {
            var layer = new Layer("ROOM-A");
            doc.Layers.Add(layer);
            // 闭合 5m×4m 矩形 → areaM2 = 20（同 T3 闭合 LwPolyline 夹具）。
            var pts = new List<LwPolyline.Vertex>
            {
                new() { Location = new CSMath.XY(100, 100) },
                new() { Location = new CSMath.XY(5100, 100) },
                new() { Location = new CSMath.XY(5100, 4100) },
                new() { Location = new CSMath.XY(100, 4100) },
            };
            doc.Entities.Add(new LwPolyline(pts) { IsClosed = true, Layer = layer });
            // 未闭合多段线（几何拒收路径夹具）。
            var open = new List<LwPolyline.Vertex>
            {
                new() { Location = new CSMath.XY(7000, 100) },
                new() { Location = new CSMath.XY(9000, 100) },
                new() { Location = new CSMath.XY(9000, 2100) },
            };
            doc.Entities.Add(new LwPolyline(open) { IsClosed = false, Layer = layer });
        });
        try { File.WriteAllBytes(_drawing, File.ReadAllBytes(temp)); }
        finally { File.Delete(temp); }
        _overlayPath = Path.Combine(_dir, ".cadagent", "semantic.json");
        _auditPath = Path.Combine(_dir, ".cadagent", "audit.db");
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string ClosedPolylineHandle() => DrawingSession.Load(_drawing).Doc.Entities
        .OfType<LwPolyline>()
        .Single(p => p.IsClosed)
        .Handle.ToString();

    private string OpenPolylineHandle() => DrawingSession.Load(_drawing).Doc.Entities
        .OfType<LwPolyline>()
        .Single(p => !p.IsClosed)
        .Handle.ToString();

    private (int Code, string Out, string Err) Run(params string[] args) => RunIn(_dir, args);

    private static (int Code, string Out, string Err) RunIn(string projectDir, params string[] args)
    {
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.Append("--project").Append(projectDir).ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    [Fact]
    public void MakeRoom_ClosedPolyline_Ok_ReceiptAndOverlayAndAudit()
    {
        string handle = ClosedPolylineHandle();
        var (code, stdout, err) = Run("semantic", "make-room", "--drawing", _drawing,
            "--handles", handle, "--name", "商铺");

        Assert.Equal(0, code);
        Assert.Equal("", err.Trim());
        using var doc = JsonDocument.Parse(stdout);
        string id = doc.RootElement.GetProperty("id").GetString()!;
        Assert.StartsWith("room-manual-", id);
        Assert.Equal("商铺", doc.RootElement.GetProperty("name").GetString());
        Assert.Equal(20.0, doc.RootElement.GetProperty("areaM2").GetDouble(), 6);
        string hash = doc.RootElement.GetProperty("polygonHash").GetString()!;
        Assert.Equal(64, hash.Length);

        // overlay 落盘：候选存在且待确认。
        var overlay = SemanticOverlay.Load(_overlayPath);
        var cand = Assert.Single(overlay.RoomCandidates);
        Assert.Equal(id, cand.Id);
        Assert.Equal(hash, cand.PolygonHash);
        Assert.False(cand.Confirmed);
        Assert.False(cand.Rejected);
        Assert.Equal(Provenance.HumanConfirmed, cand.Provenance);

        // 审计：manual-room-created，source=semantic，params 含收据字段与句柄。
        var audit = new SqliteAuditStore(_auditPath);
        var row = Assert.Single(audit.ReadAll(), r => r.Entry.Kind == "manual-room-created");
        Assert.Equal("semantic", row.Entry.Source);
        using var p = JsonDocument.Parse(row.Entry.ParamsJson);
        Assert.Equal(id, p.RootElement.GetProperty("id").GetString());
        Assert.Equal("商铺", p.RootElement.GetProperty("name").GetString());
        Assert.Equal(hash, p.RootElement.GetProperty("polygonHash").GetString());
        Assert.Equal(20.0, p.RootElement.GetProperty("areaM2").GetDouble(), 6);
        Assert.Equal(handle, p.RootElement.GetProperty("handles").EnumerateArray().Single().GetString());
    }

    [Fact]
    public void MakeRoom_UnknownHandle_Exit1_StderrAndRejectedAudit()
    {
        var (code, stdout, err) = Run("semantic", "make-room", "--drawing", _drawing,
            "--handles", "FFFFF");

        Assert.Equal(1, code);
        Assert.Equal("", stdout.Trim());
        Assert.Contains("设为房间失败", err);
        Assert.Contains("不支持的图元类型", err);

        // 失败路径不落盘 overlay、不产生候选。
        Assert.False(File.Exists(_overlayPath));

        var audit = new SqliteAuditStore(_auditPath);
        var row = Assert.Single(audit.ReadAll(), r => r.Entry.Kind == "manual-room-rejected");
        Assert.Equal("semantic", row.Entry.Source);
        using var p = JsonDocument.Parse(row.Entry.ParamsJson);
        Assert.Contains("不支持的图元类型", p.RootElement.GetProperty("reason").GetString());
        Assert.Equal("FFFFF", p.RootElement.GetProperty("handles").EnumerateArray().Single().GetString());
    }

    [Fact]
    public void MakeRoom_UnclosedPolyline_Exit1_RejectedAudit()
    {
        var (code, _, err) = Run("semantic", "make-room", "--drawing", _drawing,
            "--handles", OpenPolylineHandle());

        Assert.Equal(1, code);
        Assert.Contains("设为房间失败", err);
        Assert.Contains("未闭合", err);
        Assert.False(File.Exists(_overlayPath));
        var audit = new SqliteAuditStore(_auditPath);
        Assert.Contains(audit.ReadAll().Select(r => r.Entry.Kind), k => k == "manual-room-rejected");
    }

    [Fact]
    public void MakeRoom_Tolerance_ParseInvariant()
    {
        string handle = ClosedPolylineHandle();

        // --tolerance 5 → 成功路径仍过。
        var ok = Run("semantic", "make-room", "--drawing", _drawing, "--handles", handle, "--tolerance", "5");
        Assert.Equal(0, ok.Code);
        using (var doc = JsonDocument.Parse(ok.Out))
            Assert.StartsWith("room-manual-", doc.RootElement.GetProperty("id").GetString());

        // --tolerance abc → 明文 exit 1，且先于任何副作用（无审计、无 overlay 写入）。
        // 用全新项目目录，避免与上一成功路径的 audit.db/overlay 混淆。
        string badDir = Path.Combine(Path.GetTempPath(), "make-room-bad-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(badDir);
        try
        {
            var bad = RunIn(badDir, "semantic", "make-room", "--drawing", _drawing,
                "--handles", handle, "--tolerance", "abc");
            Assert.Equal(1, bad.Code);
            Assert.Contains("容差非法", bad.Err);
            Assert.False(File.Exists(Path.Combine(badDir, ".cadagent", "semantic.json")));
            Assert.False(File.Exists(Path.Combine(badDir, ".cadagent", "audit.db")));
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(badDir, true); } catch { }
        }
    }

    // R11 句柄双探（spec §8）：同一实体分别以 "0x"+Hex 与十进制句柄传 --handles，
    // 两次都 exit 0 / 产出候选；第二次幂等去重同 Id。
    [Fact]
    public void MakeRoom_HandleForms_0xAndDecimal_Ok()
    {
        string handle = ClosedPolylineHandle();
        ulong dec = Convert.ToUInt64(handle, 16);

        var hexRun = Run("semantic", "make-room", "--drawing", _drawing,
            "--handles", "0x" + handle, "--name", "商铺");
        Assert.Equal(0, hexRun.Code);
        Assert.Equal("", hexRun.Err.Trim());
        string hexId;
        using (var doc = JsonDocument.Parse(hexRun.Out))
            hexId = doc.RootElement.GetProperty("id").GetString()!;
        Assert.StartsWith("room-manual-", hexId);

        var decRun = Run("semantic", "make-room", "--drawing", _drawing,
            "--handles", dec.ToString(), "--name", "商铺");
        Assert.Equal(0, decRun.Code);
        Assert.Equal("", decRun.Err.Trim());
        using (var doc = JsonDocument.Parse(decRun.Out))
            Assert.Equal(hexId, doc.RootElement.GetProperty("id").GetString());

        // 幂等去重：overlay 里同几何只留一条。
        var overlay = SemanticOverlay.Load(_overlayPath);
        var cand = Assert.Single(overlay.RoomCandidates);
        Assert.Equal(hexId, cand.Id);
    }

    [Fact]
    public void MakeRoom_UnknownSubcommand_AvailableListIncludesMakeRoom()
    {
        var (code, _, err) = Run("semantic", "no-such-subcommand");

        Assert.Equal(1, code);
        Assert.Contains("make-room", err);
    }
}
