using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

public class RoomReconstructorCandidatesTests
{
    private static WallSegment[] RectWalls(double x0, double y0, double x1, double y1,
        double thickness = 240, WallSource src = WallSource.NativeParams, string sheet = "S0")
    {
        WallSegment W(string h, double ax, double ay, double bx, double by) =>
            new(h, ax, ay, bx, by, thickness, 3000, false, src, sheet, false);
        return new[]
        {
            W("w1", x0, y0, x1, y0), W("w2", x1, y0, x1, y1),
            W("w3", x1, y1, x0, y1), W("w4", x0, y1, x0, y0),
        };
    }

    private static RoomAnchor A(string handle, string name, double x, double y, string sheet = "S0")
        => new(handle, name, x, y, sheet);

    [Fact]
    public void Reconstruct_ClosedRectWithAnchor_YieldsCandidate()
    {
        var r = Assert.Single(RoomReconstructor.Reconstruct(
            RectWalls(0, 0, 6000, 4000), new[] { A("t1", "商铺", 3000, 2000) }));
        Assert.Equal("room-t1", r.Id);
        Assert.Equal("商铺", r.Name);
        Assert.Equal("S0", r.SheetId);
        Assert.Equal(24.0, r.AreaM2, 6);
        Assert.Equal(0.75, r.Confidence, 6);
        Assert.True(r.Confidence < 0.8);
        Assert.Equal(RoomCandidateFlags.None, r.Flags);
        Assert.NotNull(r.InscribeRect);
        Assert.Equal(0, r.InscribeRect!.X, 6);
        Assert.Equal(0, r.InscribeRect.Y, 6);
        Assert.Equal(6000, r.InscribeRect.Width, 6);
        Assert.Equal(4000, r.InscribeRect.Depth, 6);
        Assert.False(r.Confirmed);
        Assert.Equal(4, r.EvidenceHandles.Count);
    }

    [Fact]
    public void Reconstruct_LayerConventionOnly_LowerConfidence()
    {
        var r = Assert.Single(RoomReconstructor.Reconstruct(
            RectWalls(0, 0, 6000, 4000, thickness: 0, src: WallSource.LayerConvention),
            new[] { A("t2", "走廊", 3000, 2000) }));
        Assert.Equal(0.6, r.Confidence, 6);
    }

    [Fact]
    public void Reconstruct_AnchorOutsideAnyRing_IsUnassigned()
    {
        var r = Assert.Single(RoomReconstructor.Reconstruct(
            RectWalls(0, 0, 6000, 4000), new[] { A("t3", "商铺", 50000, 50000) }));
        Assert.True(r.Flags.HasFlag(RoomCandidateFlags.Unassigned));
        Assert.Empty(r.Polygon);
        Assert.Equal("", r.PolygonHash);
        Assert.Null(r.InscribeRect);
        Assert.Equal(0.4, r.Confidence, 6);
    }

    [Fact]
    public void Reconstruct_NoRingAtAll_AnchorOnly_IsAssumed()
    {
        var r = Assert.Single(RoomReconstructor.Reconstruct(
            Array.Empty<WallSegment>(), new[] { A("t4", "商铺", 100, 100) }));
        Assert.True(r.Flags.HasFlag(RoomCandidateFlags.Assumed));
        Assert.Null(r.InscribeRect);
        Assert.Equal(0.4, r.Confidence, 6);
    }

    [Fact]
    public void Reconstruct_RotatedRing_FlaggedAndNoInscribeRect()
    {
        WallSegment W(string h, double ax, double ay, double bx, double by) =>
            new(h, ax, ay, bx, by, 240, 3000, false, WallSource.NativeParams, "S0", false);
        var walls = new[]
        {
            W("r1", 0, 0, 4000, 4000), W("r2", 4000, 4000, 8000, 0),
            W("r3", 8000, 0, 4000, -4000), W("r4", 4000, -4000, 0, 0),
        };
        var r = Assert.Single(RoomReconstructor.Reconstruct(walls, new[] { A("t5", "商铺", 4000, 0) }));
        Assert.True(r.Flags.HasFlag(RoomCandidateFlags.Rotated));
        Assert.Null(r.InscribeRect);
        Assert.NotEqual("", r.PolygonHash);
    }

    [Fact]
    public void Reconstruct_NestedRings_AnchorGoesToSmallest()
    {
        var outer = RectWalls(0, 0, 20000, 20000);
        var inner = new[]
        {
            new WallSegment("i1", 5000, 5000, 9000, 5000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("i2", 9000, 5000, 9000, 9000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("i3", 9000, 9000, 5000, 9000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("i4", 5000, 9000, 5000, 5000, 240, 3000, false, WallSource.NativeParams, "S0", false),
        };
        var r = Assert.Single(RoomReconstructor.Reconstruct(
            outer.Concat(inner).ToArray(), new[] { A("t6", "电井", 7000, 7000) }));
        Assert.Equal(16.0, r.AreaM2, 6);
        Assert.Equal(4, r.EvidenceHandles.Count);
        Assert.Contains("i1", r.EvidenceHandles);
    }

    [Fact]
    public void Reconstruct_DuplicateNames_KeepsSeparateCandidates()
    {
        var a = RectWalls(0, 0, 6000, 4000);
        var b = new[]
        {
            new WallSegment("b1", 20000, 0, 26000, 0, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("b2", 26000, 0, 26000, 4000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("b3", 26000, 4000, 20000, 4000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("b4", 20000, 4000, 20000, 0, 240, 3000, false, WallSource.NativeParams, "S0", false),
        };
        var rooms = RoomReconstructor.Reconstruct(a.Concat(b).ToArray(), new[]
        {
            A("t7", "商铺", 3000, 2000), A("t8", "商铺", 23000, 2000),
        });
        Assert.Equal(2, rooms.Count);
        Assert.Equal(new[] { "room-t7", "room-t8" }, rooms.Select(r => r.Id).OrderBy(x => x, StringComparer.Ordinal));
        Assert.All(rooms, r => Assert.Equal("商铺", r.Name));
    }

    [Fact]
    public void Reconstruct_GapBelowNodeTolerance_StillCloses()
    {
        var walls = new[]
        {
            new WallSegment("g1", 0, 0, 6000, 0, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("g2", 6030, 0, 6030, 4000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("g3", 6030, 4000, 0, 4000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("g4", 0, 4000, 0, 0, 240, 3000, false, WallSource.NativeParams, "S0", false),
        };
        var r = Assert.Single(RoomReconstructor.Reconstruct(walls, new[] { A("t9", "商铺", 3000, 2000) }));
        Assert.NotEqual("", r.PolygonHash);
        Assert.NotNull(r.InscribeRect);
    }

    [Fact]
    public void Reconstruct_GapAboveNodeTolerance_DoesNotFakeARoom()
    {
        var walls = new[]
        {
            new WallSegment("h1", 0, 0, 6000, 0, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("h2", 6400, 0, 6400, 4000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("h3", 6400, 4000, 0, 4000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("h4", 0, 4000, 0, 0, 240, 3000, false, WallSource.NativeParams, "S0", false),
        };
        var r = Assert.Single(RoomReconstructor.Reconstruct(walls, new[] { A("t10", "商铺", 3000, 2000) }));
        Assert.True(r.Flags.HasFlag(RoomCandidateFlags.Assumed));
        Assert.Null(r.InscribeRect);
    }

    [Fact]
    public void Reconstruct_WallSourceConflict_Flagged()
    {
        var walls = RectWalls(0, 0, 6000, 4000).Select(w => w with { SourceConflict = true }).ToArray();
        var r = Assert.Single(RoomReconstructor.Reconstruct(walls, new[] { A("t11", "商铺", 3000, 2000) }));
        Assert.True(r.Flags.HasFlag(RoomCandidateFlags.SourceConflict));
    }

    [Fact]
    public void Reconstruct_LabelAreaMismatch_DisclosesWithoutChangingGeometry()
    {
        var r = Assert.Single(RoomReconstructor.Reconstruct(
            RectWalls(0, 0, 6000, 4000),
            new[] { A("t12", "商铺", 3000, 2000) },
            new[] { new RoomLabelArea("商铺", 100.0) }));
        Assert.True(r.Flags.HasFlag(RoomCandidateFlags.AreaMismatch));
        Assert.Equal(24.0, r.AreaM2, 6);
    }

    [Fact]
    public void Reconstruct_IsDeterministic_SameInputSameIdsAndHashes()
    {
        var walls = RectWalls(0, 0, 6000, 4000);
        var anchors = new[] { A("t13", "商铺", 3000, 2000) };
        var a = RoomReconstructor.Reconstruct(walls, anchors);
        var b = RoomReconstructor.Reconstruct(walls.Reverse().ToArray(), anchors);
        Assert.Equal(a[0].Id, b[0].Id);
        Assert.Equal(a[0].PolygonHash, b[0].PolygonHash);
        Assert.Equal(a[0].Polygon, b[0].Polygon);
    }

    [Fact]
    public void Reconstruct_AxisAlignedRing_InscribeKernelGridCap_AppendsAssumed()
    {
        // R23 组装级分支：轴对齐闭合环存在（600m×600m → 内接矩形内核 nx·ny=6000×6000
        // 超过 4,000,000 单元上限 → LargestInscribedRect 诚实返回 null，网格矩阵不建），
        // 候选仍按环出（Polygon/PolygonHash/面积照常），但追加 Assumed 披露「不可自动放置」；
        // 置信度仍按环证据取值（有墙厚 0.75），不落回无环 Assumed 的 0.4。禁止自动布灯由
        // InscribeRect=null 保证（#1 消费口径）。
        var r = Assert.Single(RoomReconstructor.Reconstruct(
            RectWalls(0, 0, 600000, 600000), new[] { A("t14", "商铺", 300000, 300000) }));
        Assert.True(r.Flags.HasFlag(RoomCandidateFlags.Assumed));
        Assert.False(r.Flags.HasFlag(RoomCandidateFlags.Rotated));   // 轴对齐环：无 Rotated
        Assert.Equal(0.75, r.Confidence, 6);                          // 环级置信度（非 0.4）
        Assert.Null(r.InscribeRect);
        Assert.NotEqual("", r.PolygonHash);                           // 环确实闭合提取了
        Assert.Equal(4, r.EvidenceHandles.Count);
        Assert.Equal(360000.0, r.AreaM2, 6);                          // 600m×600m
    }
}
