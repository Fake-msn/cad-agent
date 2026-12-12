using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

/// <summary>切片#2 T4a：房间几何内核——边界内含口径与最大内接轴对齐矩形（矩形自身、L 形、唯一解）。</summary>
public class RoomReconstructorGeometryTests
{
    private static readonly double[] Square = { 0, 0, 6000, 0, 6000, 4000, 0, 4000 };

    [Fact]
    public void PointInPolygon_BoundaryCountsAsInside()
    {
        Assert.True(RoomReconstructor.PointInPolygon(3000, 2000, Square));
        Assert.True(RoomReconstructor.PointInPolygon(0, 0, Square));      // 顶点
        Assert.True(RoomReconstructor.PointInPolygon(3000, 0, Square));   // 边上
        Assert.False(RoomReconstructor.PointInPolygon(6001, 2000, Square));
    }

    [Fact]
    public void LargestInscribedRect_RectangularRoom_EqualsItself()
    {
        var r = RoomReconstructor.LargestInscribedRect(Square);
        Assert.NotNull(r);
        Assert.Equal(0, r!.X, 6);
        Assert.Equal(0, r.Y, 6);
        Assert.Equal(6000, r.Width, 6);
        Assert.Equal(4000, r.Depth, 6);
    }

    [Fact]
    public void LargestInscribedRect_LShape_IsTwelveSquareMeters()
    {
        // L 形：6000×4000 减去右上 3000×2000
        var l = new double[] { 0, 0, 6000, 0, 6000, 2000, 3000, 2000, 3000, 4000, 0, 4000 };
        var r = RoomReconstructor.LargestInscribedRect(l);
        Assert.NotNull(r);
        Assert.Equal(12.0, r!.Width * r.Depth / 1e6, 6);
        Assert.True(r.X >= 0 && r.Y >= 0);
    }

    [Fact]
    public void LargestInscribedRect_DegenerateOrEmpty_ReturnsNull()
    {
        Assert.Null(RoomReconstructor.LargestInscribedRect(new double[] { 0, 0, 1000, 0, 1000, 0 }));
        Assert.Null(RoomReconstructor.LargestInscribedRect(new double[] { }));
    }

    [Fact]
    public void LargestInscribedRect_IsDeterministic_UnderReversedInput()
    {
        // 反向遍历
        var rev = new double[] { 0, 4000, 6000, 4000, 6000, 0, 0, 0 };
        var a = RoomReconstructor.LargestInscribedRect(Square);
        var b = RoomReconstructor.LargestInscribedRect(rev);
        Assert.Equal(a!.X, b!.X, 6);
        Assert.Equal(a.Y, b.Y, 6);
        Assert.Equal(a.Width, b.Width, 6);
        Assert.Equal(a.Depth, b.Depth, 6);
    }

    [Fact]
    public void LargestInscribedRect_TieBreakPrefersMinXThenMinY()
    {
        // U 形：左右两臂各 3000×4000，面积并列且等高；必须取 X 更小的左臂
        var u = new double[] { 0,0, 3000,0, 3000,4000, 5000,4000, 5000,0, 8000,0, 8000,4000, 0,4000 };
        var r = RoomReconstructor.LargestInscribedRect(u);
        Assert.NotNull(r);
        Assert.Equal(0, r!.X, 6);
        Assert.Equal(0, r.Y, 6);
        Assert.Equal(3000, r.Width, 6);
        Assert.Equal(4000, r.Depth, 6);
    }
}
