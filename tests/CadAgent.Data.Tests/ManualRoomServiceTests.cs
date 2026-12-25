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

            // I-6 多形态分派夹具（与上两图形坐标相距 ≥1000，互不接触）：
            // ① 圆：圆心 (24000,5000) 半径 2000 → 内接方形 2r² = 8 m²。
            doc.Entities.Add(new Circle
            {
                Center = (CSMath.XYZ)new CSMath.XY(24000, 5000),
                Radius = 2000,
                Layer = layer,
            });
            void AddLine(double x1, double y1, double x2, double y2) => doc.Entities.Add(new Line
            {
                StartPoint = (CSMath.XYZ)new CSMath.XY(x1, y1),
                EndPoint = (CSMath.XYZ)new CSMath.XY(x2, y2),
                Layer = layer,
            });
            // ② 4 条独立 LINE 成闭合矩形 4m×3m（x 10000..14000, y 100..3100）→ 面积 12 m²。
            AddLine(10000, 100, 14000, 100);
            AddLine(14000, 100, 14000, 3100);
            AddLine(14000, 3100, 10000, 3100);
            AddLine(10000, 3100, 10000, 100);
            // ③ 角点分歧夹具：同形矩形 15000..19000，角点 (15000,3100) 再挂一条竖线
            //    → 单线 seed 链走到该角点遇 2 条续接边 → 拒收「端点分歧」。
            AddLine(15000, 100, 19000, 100);
            AddLine(19000, 100, 19000, 3100);
            AddLine(19000, 3100, 15000, 3100);
            AddLine(15000, 3100, 15000, 100);
            AddLine(15000, 3100, 15000, 4100);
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

    private string CircleHandle() => _session.Doc.Entities.OfType<Circle>().Single().Handle.ToString();

    /// <summary>按端点坐标定位一条独立 LINE（方向不敏感，DXF 往返可能反向）。</summary>
    private string LineHandleBetween(double x1, double y1, double x2, double y2) => _session.Doc.Entities
        .OfType<Line>()
        .Single(l =>
            (Math.Abs(l.StartPoint.X - x1) < 1e-3 && Math.Abs(l.StartPoint.Y - y1) < 1e-3
             && Math.Abs(l.EndPoint.X - x2) < 1e-3 && Math.Abs(l.EndPoint.Y - y2) < 1e-3)
            || (Math.Abs(l.StartPoint.X - x2) < 1e-3 && Math.Abs(l.StartPoint.Y - y2) < 1e-3
                && Math.Abs(l.EndPoint.X - x1) < 1e-3 && Math.Abs(l.EndPoint.Y - y1) < 1e-3))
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

    // ---------- I-6：ManualRoomService 多形态分派（Circle / 4×LINE / 单 LINE 种子 ChainQuad） ----------

    [Fact]
    public void Create_Circle_InscribedSquare_CandidateFieldsPerSpec()
    {
        var o = new SemanticOverlay();
        string h = CircleHandle();
        var r = ManualRoomService.Create(o, _session, new[] { h }, "圆房");
        Assert.True(r.Ok, r.Error);
        var c = r.Candidate!;
        Assert.StartsWith("room-manual-", c.Id);
        Assert.Equal("圆房", c.Name);
        Assert.Equal(Provenance.HumanConfirmed, c.Provenance);
        Assert.Equal(1.0, c.Confidence);
        Assert.False(c.Confirmed);
        Assert.False(c.Rejected);
        Assert.Equal(RoomCandidateFlags.None, c.Flags);        // 内接方形轴对齐
        Assert.NotNull(c.InscribeRect);
        Assert.Equal(8.0, c.AreaM2, 3);                        // 2r² = 2×2000² mm² = 8 m²
        Assert.Equal(new[] { h }, c.EvidenceHandles);
        Assert.Equal(64, c.PolygonHash.Length);
        // 内接方形四角 = 圆心 ± r/√2（归一化后自字典序最小顶点起顺时针）。
        double half = 2000 / Math.Sqrt(2.0);
        double[] expected =
        {
            24000 - half, 5000 - half,
            24000 - half, 5000 + half,
            24000 + half, 5000 + half,
            24000 + half, 5000 - half,
        };
        Assert.Equal(expected.Length, c.Polygon.Count);
        for (int i = 0; i < expected.Length; i++)
            Assert.Equal(expected[i], c.Polygon[i], 3);
        Assert.Single(o.RoomCandidates);
    }

    [Fact]
    public void Create_FourLines_FromQuad_Ok()
    {
        var o = new SemanticOverlay();
        string[] hs =
        {
            LineHandleBetween(10000, 100, 14000, 100),
            LineHandleBetween(14000, 100, 14000, 3100),
            LineHandleBetween(14000, 3100, 10000, 3100),
            LineHandleBetween(10000, 3100, 10000, 100),
        };
        var r = ManualRoomService.Create(o, _session, hs, "四线房", sheetId: "S1");
        Assert.True(r.Ok, r.Error);
        var c = r.Candidate!;
        Assert.StartsWith("room-manual-", c.Id);
        Assert.Equal("四线房", c.Name);
        Assert.Equal("S1", c.SheetId);
        Assert.Equal(12.0, c.AreaM2, 3);                       // 4m×3m
        Assert.Equal(RoomCandidateFlags.None, c.Flags);
        Assert.NotNull(c.InscribeRect);
        Assert.Equal(Provenance.HumanConfirmed, c.Provenance);
        Assert.Equal(1.0, c.Confidence);
        Assert.False(c.Confirmed);
        Assert.Equal(hs, c.EvidenceHandles);
        Assert.Single(o.RoomCandidates);
    }

    [Fact]
    public void Create_SingleLineSeed_ChainQuad_Ok()
    {
        var o = new SemanticOverlay();
        string seed = LineHandleBetween(10000, 100, 14000, 100);   // 四线矩形的一条边
        var r = ManualRoomService.Create(o, _session, new[] { seed }, "链走房");
        Assert.True(r.Ok, r.Error);
        var c = r.Candidate!;
        Assert.Equal(12.0, c.AreaM2, 3);
        Assert.Equal(RoomCandidateFlags.None, c.Flags);
        Assert.NotNull(c.InscribeRect);
        Assert.Equal(Provenance.HumanConfirmed, c.Provenance);
        Assert.Equal(new[] { seed }, c.EvidenceHandles);        // 只记选中种子（池内续接边不入证据）
        Assert.Single(o.RoomCandidates);
    }

    [Fact]
    public void Create_SingleLineSeed_BranchingCorner_Refuses_DuanDianFenQi_NoOverlayMutation()
    {
        var o = new SemanticOverlay();
        string seed = LineHandleBetween(15000, 100, 19000, 100);  // 分歧夹具的一条边
        var r = ManualRoomService.Create(o, _session, new[] { seed }, "分歧房");
        Assert.False(r.Ok);
        Assert.Contains("端点分歧", r.Error);
        Assert.Empty(o.RoomCandidates);
    }
}
