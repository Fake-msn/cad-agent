using CadAgent.Core.Cad.Scene;

namespace CadAgent.Core.Tests.Scene;

public class ProjectedArcTests
{
    [Fact]
    public void Point_QuarterSweep_MatchesTrig()
    {
        var arc = new ProjectedArc(new Vec2(0, 0), new Vec2(10, 0), new Vec2(0, 10), 0, Math.PI / 2);
        var p = arc.Point(Math.PI / 2);
        Assert.Equal(0.0, p.X, 9); Assert.Equal(10.0, p.Y, 9);
        Assert.False(arc.Full);
        Assert.True(new ProjectedArc(new Vec2(0, 0), new Vec2(1, 0), new Vec2(0, 1), 0, 2 * Math.PI).Full);
    }
}
