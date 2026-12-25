using CadAgent.Core;
using Xunit;

namespace CadAgent.Core.Tests;

public class ManualRoomGeometryTests
{
    private static readonly double[] Rect = { 100, 100, 5100, 100, 5100, 4100, 100, 4100 };
    private static readonly LineSeg[] RectLines =
    {
        new(100, 100, 5100, 100), new(5100, 100, 5100, 4100),
        new(5100, 4100, 100, 4100), new(100, 4100, 100, 100),
    };

    [Fact]
    public void ClosedPolyline_FourVertices_Ok()
    {
        var r = ManualRoomGeometry.FromClosedPolyline(Rect);
        Assert.True(r.Ok);
        Assert.Equal(8, r.Polygon!.Count);
    }

    [Fact]
    public void ClosedPolyline_TwoVertices_Refuses_VertexCount()
    {
        var r = ManualRoomGeometry.FromClosedPolyline(new double[] { 0, 0, 1, 1 });
        Assert.False(r.Ok);
        Assert.Contains("顶点不足", r.Reason);
    }

    [Fact]
    public void ClosedPolyline_ZeroArea_Refuses()
    {
        var r = ManualRoomGeometry.FromClosedPolyline(new double[] { 0, 0, 100, 0, 200, 0 });
        Assert.False(r.Ok);
        Assert.Contains("零面积", r.Reason);
    }

    [Fact]
    public void ClosedPolyline_SelfIntersectingBowtie_Refuses()
    {
        var r = ManualRoomGeometry.FromClosedPolyline(new double[] { 0, 0, 100, 100, 100, 0, 0, 100 });
        Assert.False(r.Ok);
        Assert.Contains("自交", r.Reason);
    }

    [Fact]
    public void Circle_InscribedSquare_AreaMatches()
    {
        var r = ManualRoomGeometry.FromCircle(0, 0, 1000);
        Assert.True(r.Ok);
        // 内接方形面积 = 2r²
        Assert.Equal(2_000_000, Math.Abs(ManualRoomGeometry.SignedArea(r.Polygon!)), 3);
    }

    [Fact]
    public void Circle_NonPositiveRadius_Refuses()
    {
        Assert.Contains("半径非法", ManualRoomGeometry.FromCircle(0, 0, 0).Reason);
    }

    [Fact]
    public void Quad_FourLines_Ok_AreaMatches()
    {
        var r = ManualRoomGeometry.FromQuad(RectLines, 10);
        Assert.True(r.Ok);
        Assert.Equal(5000.0 * 4000.0, Math.Abs(ManualRoomGeometry.SignedArea(r.Polygon!)), 3);
    }

    [Fact]
    public void Quad_CornerGapWithinTolerance_Ok_BeyondTolerance_Refuses()
    {
        var gapped = new[]
        {
            new LineSeg(100, 100, 5110, 100), new LineSeg(5100, 100, 5100, 4100),
            new LineSeg(5100, 4100, 100, 4100), new LineSeg(100, 4100, 100, 100),
        };
        Assert.True(ManualRoomGeometry.FromQuad(gapped, tolerance: 10).Ok);
        var r = ManualRoomGeometry.FromQuad(gapped, tolerance: 5);
        Assert.False(r.Ok);
        Assert.Contains("不成闭环", r.Reason);
    }

    [Fact]
    public void ChainQuad_SeedLine_FindsRectangle_FromPool()
    {
        var pool = RectLines.Concat(new[] { new LineSeg(9000, 9000, 9100, 9000) }).ToList();
        var r = ManualRoomGeometry.ChainQuad(RectLines[0], pool, 10);
        Assert.True(r.Ok);
        Assert.Equal(8, r.Polygon!.Count);
    }

    [Fact]
    public void ChainQuad_BranchingCorner_Refuses_DuanDianFenQi()
    {
        var pool = RectLines.Concat(new[] { new LineSeg(5100, 100, 6000, 100) }).ToList(); // 角点再挂一条
        var r = ManualRoomGeometry.ChainQuad(RectLines[0], pool, 10);
        Assert.False(r.Ok);
        Assert.Contains("端点分歧", r.Reason);
    }

    [Fact]
    public void ChainQuad_FiveSidedLoop_Refuses_NotQuad()
    {
        var five = new[]
        {
            new LineSeg(0, 0, 100, 0), new LineSeg(100, 0, 100, 100), new LineSeg(100, 100, 50, 150),
            new LineSeg(50, 150, 0, 100), new LineSeg(0, 100, 0, 0),
        };
        var r = ManualRoomGeometry.ChainQuad(five[0], five, 10);
        Assert.False(r.Ok);
        Assert.Contains("非四边形", r.Reason);
    }

    [Fact]
    public void IsAxisAligned_RectTrue_RotatedFalse()
    {
        Assert.True(ManualRoomGeometry.IsAxisAligned(Rect));
        Assert.False(ManualRoomGeometry.IsAxisAligned(new double[] { 0, 0, 100, 50, 0, 100, -50, 50 }));
    }
}
