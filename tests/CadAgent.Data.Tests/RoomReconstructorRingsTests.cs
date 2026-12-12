using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

/// <summary>切片#2 T4b1：墙网 noding（50mm 焊接）+ 平面图面遍历 → 闭合环。</summary>
public class RoomReconstructorRingsTests
{
    private static WallSegment[] Rect(double x0, double y0, double x1, double y1,
        double thickness = 240, WallSource src = WallSource.NativeParams)
    {
        WallSegment W(string h, double ax, double ay, double bx, double by) =>
            new(h, ax, ay, bx, by, thickness, 3000, false, src, "S0", false);
        return new[]
        {
            W("w1", x0, y0, x1, y0), W("w2", x1, y0, x1, y1),
            W("w3", x1, y1, x0, y1), W("w4", x0, y1, x0, y0),
        };
    }

    [Fact]
    public void ExtractRings_Rect_YieldsOneInteriorRing()
    {
        var rings = RoomReconstructor.ExtractRings(Rect(0, 0, 6000, 4000));
        var r = Assert.Single(rings);
        Assert.Equal(24.0, r.AreaM2, 6);
        Assert.NotEqual("", r.PolygonHash);
        Assert.True(r.AxisAligned);
        Assert.True(r.HasWidth);
        Assert.False(r.SourceConflict);
        Assert.Equal(4, r.Evidence.Count);
    }

    [Fact]
    public void ExtractRings_ThirtyMillimetreGap_StillCloses()
    {
        var w = Rect(0, 0, 6000, 4000);
        w[1] = w[1] with { X1 = 6030, X2 = 6030 };   // 右侧墙整体右移 30mm → 两端各 30mm 缺口
        Assert.Single(RoomReconstructor.ExtractRings(w));
    }

    [Fact]
    public void ExtractRings_FourHundredMillimetreGap_DoesNotClose()
    {
        var w = Rect(0, 0, 6000, 4000);
        w[1] = w[1] with { X1 = 6400, X2 = 6400 };
        Assert.Empty(RoomReconstructor.ExtractRings(w));
    }

    [Fact]
    public void ExtractRings_Nested_ReturnsOuterAndInner()
    {
        var outer = Rect(0, 0, 20000, 20000);
        var inner = new[]
        {
            new WallSegment("i1", 5000, 5000, 9000, 5000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("i2", 9000, 5000, 9000, 9000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("i3", 9000, 9000, 5000, 9000, 240, 3000, false, WallSource.NativeParams, "S0", false),
            new WallSegment("i4", 5000, 9000, 5000, 5000, 240, 3000, false, WallSource.NativeParams, "S0", false),
        };
        var rings = RoomReconstructor.ExtractRings(outer.Concat(inner).ToArray());
        Assert.Equal(2, rings.Count);
        Assert.Contains(rings, r => Math.Abs(r.AreaM2 - 400.0) < 1e-6);
        Assert.Contains(rings, r => Math.Abs(r.AreaM2 - 16.0) < 1e-6);
    }

    [Fact]
    public void ExtractRings_DuplicateEdges_DoNotDuplicateRing()
    {
        var w = Rect(0, 0, 6000, 4000).Concat(Rect(0, 0, 6000, 4000)).ToArray();
        Assert.Single(RoomReconstructor.ExtractRings(w));
    }

    [Fact]
    public void ExtractRings_ReorderedInput_SameHashesAndOrder()
    {
        var a = RoomReconstructor.ExtractRings(Rect(0, 0, 6000, 4000));
        var b = RoomReconstructor.ExtractRings(Rect(0, 0, 6000, 4000).Reverse().ToArray());
        Assert.Equal(a.Select(r => r.PolygonHash), b.Select(r => r.PolygonHash));
    }

    [Fact]
    public void ExtractRings_ArcWall_ExcludedAndCounted()
    {
        var w = Rect(0, 0, 6000, 4000);
        w[1] = w[1] with { IsArc = true };   // 弧墙按弦参与会伪造直线边界、闭出假房间 → 必须剔除并计数
        var rings = RoomReconstructor.ExtractRings(w, out int arcWallsExcluded);
        Assert.Empty(rings);
        Assert.Equal(1, arcWallsExcluded);
    }

    [Fact]
    public void ExtractRings_LayerConventionWalls_FlagsNoWidth()
    {
        var r = Assert.Single(RoomReconstructor.ExtractRings(
            Rect(0, 0, 6000, 4000, thickness: 0, src: WallSource.LayerConvention)));
        Assert.False(r.HasWidth);
    }
}
