using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

public class NudgeSolverTests
{
    private static ObstacleItem Box(string handle, SemanticClass cls,
        double minX, double minY, double maxX, double maxY) =>
        new(handle, cls, "any", new[] { minX, minY, 0, maxX, maxY, 0 }, null,
            ObstacleSource.Native, "S0", true);

    private static ClearanceRule Rule(SemanticClass cls, double minMm) =>
        new(cls, "*", minMm, "project-local", "slice-1-default", RuleForce.Recommended,
            "clr-" + cls, "测试", "pending-original");

    private static LuminairePoint At(double x, double y) =>
        new(x, y, "LAMP", "0", false, true);

    [Fact]
    public void TrySolve_AllDirectionsCompliant_PicksPlusXAtStepOne()
    {
        var obs = new[] { Box("c", SemanticClass.Wall, 950, 950, 1050, 1050) };
        var r = NudgeSolver.TrySolve(At(1000, 1000), 0, 3000, obs,
            Array.Empty<LuminairePoint>(), new[] { Rule(SemanticClass.Wall, 20) });
        Assert.Equal(1100, r.Point.X);
        Assert.Equal(1000, r.Point.Y);
        Assert.True(r.Point.Nudged);
        Assert.Equal(1, r.Audit!.StepIndex);
        Assert.Equal("+X", r.Audit.Direction);
        Assert.Equal(1000, r.Audit.FromX);
        Assert.Equal(1100, r.Audit.ToX);
        Assert.Empty(r.Remaining);
    }

    [Fact]
    public void TrySolve_PlusXBlocked_PicksMinusXBeforePlusY()
    {
        var obs = new[] { Box("c", SemanticClass.Wall, 950, 950, 1200, 1050) };
        var r = NudgeSolver.TrySolve(At(1000, 1000), 0, 3000, obs,
            Array.Empty<LuminairePoint>(), new[] { Rule(SemanticClass.Wall, 20) });
        Assert.Equal("-X", r.Audit!.Direction);
        Assert.Equal(900, r.Point.X);
        Assert.Equal(1, r.Audit.StepIndex);
    }

    [Fact]
    public void TrySolve_BothXBlocked_PicksPlusYBeforeMinusY()
    {
        var obs = new[] { Box("c", SemanticClass.Wall, 800, 950, 1200, 1050) };
        var r = NudgeSolver.TrySolve(At(1000, 1000), 0, 3000, obs,
            Array.Empty<LuminairePoint>(), new[] { Rule(SemanticClass.Wall, 20) });
        Assert.Equal("+Y", r.Audit!.Direction);
        Assert.Equal(1100, r.Point.Y);
        Assert.Equal(1000, r.Point.X);
    }

    [Fact]
    public void TrySolve_StepMajorOrder_StepOnePlusYBeatsStepTwoPlusX()
    {
        var obs = new[] { Box("w", SemanticClass.Wall, 0, 0, 800, 900) };
        var others = new[] { At(1050, 1000) };
        var rules = new[] { Rule(SemanticClass.Wall, 250), Rule(SemanticClass.Lighting, 100) };
        var r = NudgeSolver.TrySolve(At(1000, 1000), 0, 3000, obs, others, rules);
        Assert.Equal("+Y", r.Audit!.Direction);
        Assert.Equal(1, r.Audit.StepIndex);
        Assert.Equal(1000, r.Point.X);
        Assert.Equal(1100, r.Point.Y);
    }

    [Fact]
    public void TrySolve_NoSolutionWithinRadiusCap_ReturnsOriginalWithRemaining()
    {
        var obs = new[]
        {
            Box("l", SemanticClass.Wall, 0, 0, 800, 2000),
            Box("r", SemanticClass.Wall, 1200, 0, 2000, 2000),
            Box("t", SemanticClass.Wall, 0, 1200, 2000, 2000),
            Box("b", SemanticClass.Wall, 0, 0, 2000, 800),
        };
        var r = NudgeSolver.TrySolve(At(1000, 1000), 0, 1500, obs,
            Array.Empty<LuminairePoint>(), new[] { Rule(SemanticClass.Wall, 300) });
        Assert.Null(r.Audit);
        Assert.False(r.Point.Nudged);
        Assert.Equal(1000, r.Point.X);
        Assert.Equal(1000, r.Point.Y);
        Assert.NotEmpty(r.Remaining);
    }

    [Fact]
    public void TrySolve_AlreadyCompliant_ReturnsOriginalWithoutAudit()
    {
        var r = NudgeSolver.TrySolve(At(1000, 1000), 0, 3000,
            Array.Empty<ObstacleItem>(), Array.Empty<LuminairePoint>(),
            new[] { Rule(SemanticClass.Wall, 300) });
        Assert.Null(r.Audit);
        Assert.False(r.Point.Nudged);
        Assert.Empty(r.Remaining);
    }

    [Fact]
    public void TrySolve_SameInputTwice_ProducesIdenticalResult()
    {
        var obs = new[] { Box("c", SemanticClass.Wall, 950, 950, 1050, 1050) };
        var rules = new[] { Rule(SemanticClass.Wall, 20) };
        var a = NudgeSolver.TrySolve(At(1000, 1000), 0, 3000, obs, Array.Empty<LuminairePoint>(), rules);
        var b = NudgeSolver.TrySolve(At(1000, 1000), 0, 3000, obs, Array.Empty<LuminairePoint>(), rules);
        Assert.Equal(a.Point, b.Point);
        Assert.Equal(a.Audit, b.Audit);
        Assert.Equal(a.Remaining.Count, b.Remaining.Count);
    }
}
