using CadAgent.Core.Cad.Scene;

namespace CadAgent.Core.Tests.Scene;

public class GeometryCoreTests
{
    [Fact]
    public void NearestSegmentPoint_ProjectsInside_AndClampsEnds()
    {
        var p = GeometryCore.NearestSegmentPoint(new Vec2(5, 5), new Vec2(0, 0), new Vec2(10, 0), 1e-18);
        Assert.Equal(5.0, p.X, 12); Assert.Equal(0.0, p.Y, 12);
        var q = GeometryCore.NearestSegmentPoint(new Vec2(-3, 2), new Vec2(0, 0), new Vec2(10, 0), 1e-18);
        Assert.Equal(0.0, q.X, 12); Assert.Equal(0.0, q.Y, 12);
    }

    [Fact]
    public void NearestSegmentPoint_DegenerateSegment_ReturnsStartBits()
    {
        var a = new Vec2(1.5, -2.5);
        var r = GeometryCore.NearestSegmentPoint(new Vec2(9, 9), a, a, 1e-18);
        Assert.Equal(a, r);
    }

    [Fact]
    public void DistPtSeg_IsPerpendicularDistance()
        => Assert.Equal(5.0, GeometryCore.DistPtSeg(new Vec2(5, 5), new Vec2(0, 0), new Vec2(10, 0)), 12);

    [Fact]
    public void TotalCmp_OrdersNaN_AndNegativesLikeIeeeTotalOrder()
    {
        // .NET 的 double.NaN 常量位模式是负号 NaN（0xFFF8000000000000），此处显式构造 +NaN
        // 以对应 Rust f64::NAN（0x7FF8000000000000）。
        double posNaN = BitConverter.Int64BitsToDouble(unchecked((long)0x7FF8000000000000));
        double[] ordered = { double.NegativeInfinity, -1.0, 0.0, 1.0, double.PositiveInfinity, posNaN };
        for (int i = 0; i < ordered.Length; i++)
            for (int j = 0; j < ordered.Length; j++)
                Assert.Equal(Math.Sign(i - j), Math.Sign(GeometryCore.TotalCmp(ordered[i], ordered[j])));
        double negNaN = BitConverter.Int64BitsToDouble(unchecked((long)0xFFF8000000000000));
        Assert.True(GeometryCore.TotalCmp(negNaN, posNaN) < 0);   // -NaN 排在 +NaN 之前
        Assert.Equal(0, GeometryCore.TotalCmp(posNaN, posNaN));
    }

    [Fact]
    public void RemEuclid_And_RoundHalfAway_MatchRust()
    {
        Assert.Equal(1.5, GeometryCore.RemEuclid(-0.5, 2.0), 12);   // Rust: (-0.5_f64).rem_euclid(2.0) == 1.5
        Assert.Equal(3.0, GeometryCore.RoundHalfAway(2.5), 12);     // Rust round() half away（C# 默认银行家舍入为 2）
        Assert.Equal(-3.0, GeometryCore.RoundHalfAway(-2.5), 12);
    }
}
