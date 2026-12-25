using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data.Semantic;
using Xunit;

namespace CadAgent.Data.Tests;

public class ManualRoomServiceTests : IDisposable
{
    private readonly string _path;
    private readonly DrawingSession _session;

    public ManualRoomServiceTests()
    {
        _path = DxfFixture.CreateTempDxf(doc =>
        {
            var layer = new Layer("ROOM-A");
            doc.Layers.Add(layer);
            var pts = new List<LwPolyline.Vertex>
            {
                new() { Location = new CSMath.XY(100, 100) },
                new() { Location = new CSMath.XY(5100, 100) },
                new() { Location = new CSMath.XY(5100, 4100) },
                new() { Location = new CSMath.XY(100, 4100) },
            };
            doc.Entities.Add(new LwPolyline(pts) { IsClosed = true, Layer = layer });
            // 旋转 45° 的菱形（非轴对齐）：全部边 dx、dy 均 > 0 → Flags=Rotated 且 InscribeRect=null。
            var rotated = new List<LwPolyline.Vertex>
            {
                new() { Location = new CSMath.XY(6000, 5000) },
                new() { Location = new CSMath.XY(7000, 6000) },
                new() { Location = new CSMath.XY(6000, 7000) },
                new() { Location = new CSMath.XY(5000, 6000) },
            };
            doc.Entities.Add(new LwPolyline(rotated) { IsClosed = true, Layer = layer });
        });
        _session = DrawingSession.Load(_path);
    }

    public void Dispose() => File.Delete(_path);

    private string AxisPolylineHandle() => ClosedPolylineHandleAt(100, 100);
    private string RotatedPolylineHandle() => ClosedPolylineHandleAt(6000, 5000);

    private string ClosedPolylineHandleAt(double x, double y) => _session.Doc.Entities
        .OfType<LwPolyline>()
        .Single(p => p.Vertices.Any(v => Math.Abs(v.Location.X - x) < 1e-3 && Math.Abs(v.Location.Y - y) < 1e-3))
        .Handle.ToString();

    [Fact]
    public void Create_ClosedPolyline_CandidateFieldsPerSpec()
    {
        var o = new SemanticOverlay();
        var r = ManualRoomService.Create(o, _session, new[] { AxisPolylineHandle() }, "商铺", sheetId: "S0");
        Assert.True(r.Ok);
        var c = r.Candidate!;
        Assert.StartsWith("room-manual-", c.Id);
        Assert.Equal("商铺", c.Name);
        Assert.Equal(Provenance.HumanConfirmed, c.Provenance);
        Assert.Equal(1.0, c.Confidence);
        Assert.False(c.Confirmed);
        Assert.False(c.Rejected);
        Assert.Equal(20.0, c.AreaM2, 1);                       // 5m×4m
        Assert.Equal(RoomCandidateFlags.None, c.Flags);        // 轴对齐
        Assert.NotNull(c.InscribeRect);
        Assert.Equal(64, c.PolygonHash.Length);
        Assert.Single(o.RoomCandidates);
    }

    [Fact]
    public void Create_NullName_StoredAsNull() // 显示层回退 (未命名)
    {
        var o = new SemanticOverlay();
        var r = ManualRoomService.Create(o, _session, new[] { AxisPolylineHandle() }, null);
        Assert.True(r.Ok);
        Assert.Null(r.Candidate!.Name);
    }

    [Fact]
    public void Create_Idempotent_SameGeometry_SameId_NoTwin()
    {
        var o = new SemanticOverlay();
        string h = AxisPolylineHandle();
        var r1 = ManualRoomService.Create(o, _session, new[] { h }, "A");
        var r2 = ManualRoomService.Create(o, _session, new[] { h }, "B");
        Assert.Equal(r1.Candidate!.Id, r2.Candidate!.Id);
        Assert.Single(o.RoomCandidates);
        Assert.Equal("B", o.RoomCandidates[0].Name);
    }

    [Fact]
    public void Create_SameGeometryAsScanCandidate_UpdatesInPlace_KeepsScanId_ResetsConfirm()
    {
        var o = new SemanticOverlay();
        var manual = ManualRoomService.Create(o, _session, new[] { AxisPolylineHandle() }, null).Candidate!;
        var scanTwin = manual with
        {
            Id = "room-9F1", Provenance = Provenance.NativeParameter, Confidence = 0.75,
            Confirmed = true, ConfirmedBy = "x", ConfirmedTs = DateTimeOffset.UnixEpoch, Rejected = true,
        };
        o = new SemanticOverlay();
        o.UpsertRoomCandidate(scanTwin);
        var r = ManualRoomService.Create(o, _session, new[] { AxisPolylineHandle() }, "新名");
        Assert.True(r.Ok);
        Assert.Single(o.RoomCandidates);
        Assert.Equal("room-9F1", o.RoomCandidates[0].Id);      // 沿用扫描 Id
        Assert.Equal("新名", o.RoomCandidates[0].Name);
        Assert.Equal(Provenance.HumanConfirmed, o.RoomCandidates[0].Provenance);
        Assert.False(o.RoomCandidates[0].Confirmed);            // 强复位待确认
        Assert.False(o.RoomCandidates[0].Rejected);
    }

    [Fact]
    public void Create_UnknownHandle_Refuses_NoOverlayMutation()
    {
        var o = new SemanticOverlay();
        var r = ManualRoomService.Create(o, _session, new[] { "FFFFF" }, "x");
        Assert.False(r.Ok);
        Assert.Contains("不支持的图元类型", r.Error);
        Assert.Empty(o.RoomCandidates);
    }

    [Fact]
    public void Create_ThreeHandles_Refuses_WithDispatchMessage_NoOverlayMutation()
    {
        var o = new SemanticOverlay();
        // 真实且可解析的句柄（同一实体重复三次）→ 通过句柄解析循环，进入 entities.Count==3 的 else 分派分支。
        string h = AxisPolylineHandle();
        var r = ManualRoomService.Create(o, _session, new[] { h, h, h }, "x");
        Assert.False(r.Ok);
        Assert.Contains("需 1 个", r.Error);
        Assert.Contains("或 4 条线", r.Error);
        Assert.Empty(o.RoomCandidates);
    }

    [Fact]
    public void Create_RebaselinesRoomSourceHash_ConfirmPassesStaleGate()
    {
        var o = new SemanticOverlay { RoomSourceHash = "old-hash" };
        var r = ManualRoomService.Create(o, _session, new[] { AxisPolylineHandle() }, "人工房");
        Assert.True(r.Ok);
        // Ruling：人工设房以当前几何为新基准 → 重锚 RoomSourceHash 到当前图纸哈希。
        Assert.Equal(_session.ComputeHash(), o.RoomSourceHash);
        // 端到端：紧随其后的确认必须过 stale 闸①。
        var confirm = RoomConfirmationService.Confirm(o, r.Candidate!.Id, "Fake-msn", _session.ComputeHash());
        Assert.True(confirm.Ok, confirm.Error);
        Assert.True(confirm.Candidate!.Confirmed);
    }

    [Fact]
    public void Create_RotatedPolyline_FlagsRotated_InscribeRectNull()
    {
        var o = new SemanticOverlay();
        var r = ManualRoomService.Create(o, _session, new[] { RotatedPolylineHandle() }, "斜房间");
        Assert.True(r.Ok);
        var c = r.Candidate!;
        Assert.Equal(RoomCandidateFlags.Rotated, c.Flags);
        Assert.Null(c.InscribeRect);
        Assert.Equal(2.0, c.AreaM2, 1);                        // 对角线 2000×2000 的菱形 = 2 m²
        Assert.Equal(64, c.PolygonHash.Length);
        Assert.StartsWith("room-manual-", c.Id);
        Assert.Single(o.RoomCandidates);
    }
}
