using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

public class ClearanceCheckerTests
{
    private static ObstacleItem Box(string handle, SemanticClass cls, string kind,
        double minX, double minY, double maxX, double maxY, bool geometry = true) =>
        new(handle, cls, kind, new[] { minX, minY, 0, maxX, maxY, 0 }, null,
            ObstacleSource.Native, "S0", geometry);

    private static ClearanceRule Rule(SemanticClass cls, double minMm, string kind = "*") =>
        new(cls, kind, minMm, "project-local", "slice-1-default", RuleForce.Recommended,
            "clr-" + cls, "测试", "pending-original");

    private static ClearanceRule Rule(SemanticClass cls, double minMm, string id, RuleForce force) =>
        new(cls, "*", minMm, "project-local", "slice-1-default", force, id, "测试", "pending-original");

    [Fact]
    public void Check_PointNearWall_ReportsGapMinusHalfSize()
    {
        var p = new LuminairePoint(1000, 1000, "LAMP", "0", false, true);
        var walls = new[] { Box("w1", SemanticClass.Wall, "wall", 1100, 0, 1200, 2000) };
        var v = ClearanceChecker.Check(p, 50, walls, Array.Empty<LuminairePoint>(),
            new[] { Rule(SemanticClass.Wall, 300) });
        Assert.Single(v);
        Assert.Equal("clr-Wall", v[0].RuleId);
        Assert.Equal(SemanticClass.Wall, v[0].TargetKind);
        Assert.Equal(50, v[0].Actual);       // 点到 bbox 边 100 − halfSize 50 = 50（brief原写 100，与其自带注释及 gap 公式矛盾，按钉死语义修正）
        Assert.Equal(300, v[0].Required);
    }

    [Fact]
    public void Check_GapMeetsRequirement_NoViolation()
    {
        var p = new LuminairePoint(1000, 1000, "LAMP", "0", false, true);
        var walls = new[] { Box("w1", SemanticClass.Wall, "wall", 1400, 0, 1500, 2000) };
        Assert.Empty(ClearanceChecker.Check(p, 50, walls, Array.Empty<LuminairePoint>(),
            new[] { Rule(SemanticClass.Wall, 300) }));
    }

    [Fact]
    public void Check_PointInsideObstacleBbox_ReportsZeroGap()
    {
        var p = new LuminairePoint(1000, 1000, "LAMP", "0", false, true);
        var cols = new[] { Box("c1", SemanticClass.Column, "column", 900, 900, 1100, 1100) };
        var v = ClearanceChecker.Check(p, 0, cols, Array.Empty<LuminairePoint>(),
            new[] { Rule(SemanticClass.Column, 300) });
        Assert.Single(v);
        Assert.Equal(0, v[0].Actual);
    }

    [Fact]
    public void Check_NeighborLuminaire_UsesCenterDistanceMinusBothHalfSizes()
    {
        var p = new LuminairePoint(0, 0, "LAMP", "0", false, true);
        var others = new[] { new LuminairePoint(700, 0, "LAMP", "0", false, true) };
        var v = ClearanceChecker.Check(p, 50, Array.Empty<ObstacleItem>(), others,
            new[] { Rule(SemanticClass.Lighting, 650) }); // 650：gap 600 < 650 才违规（严格 <；原写 600 时 gap 恰好达标，与 T5 StepIndex==1 语义矛盾）
        Assert.Single(v);
        Assert.Equal(600, v[0].Actual);      // 700 − 2×50
        Assert.Equal(SemanticClass.Lighting, v[0].TargetKind);
    }

    [Fact]
    public void Check_MultipleRulesSameTarget_ReportsStrictestOnly()
    {
        var p = new LuminairePoint(1000, 1000, "LAMP", "0", false, true);
        var walls = new[] { Box("w1", SemanticClass.Wall, "wall", 1100, 0, 1200, 2000) };
        var v = ClearanceChecker.Check(p, 0, walls, Array.Empty<LuminairePoint>(),
            new[] { Rule(SemanticClass.Wall, 100), Rule(SemanticClass.Wall, 300) });
        Assert.Single(v);
        Assert.Equal(300, v[0].Required);
    }

    // Ruling R25：被违反的 Mandatory 规则不得被更严的 Recommended 掩盖。
    [Fact]
    public void Check_MandatoryViolated_WinsOverStricterRecommended()
    {
        var p = new LuminairePoint(1000, 1000, "LAMP", "0", false, true);
        var walls = new[] { Box("w1", SemanticClass.Wall, "wall", 1100, 0, 1200, 2000) };
        var v = ClearanceChecker.Check(p, 0, walls, Array.Empty<LuminairePoint>(),
            new[]
            {
                Rule(SemanticClass.Wall, 600, "rec-600", RuleForce.Recommended),
                Rule(SemanticClass.Wall, 300, "mand-300", RuleForce.Mandatory),
            });
        Assert.Single(v);
        Assert.Equal("mand-300", v[0].RuleId);   // 不得落到更严的 Recommended 600
        Assert.Equal(300, v[0].Required);
    }

    // Ruling R25：同 MinMm 时 Mandatory 也必须胜出——Id 字面断言，防顺序巧合。
    [Fact]
    public void Check_SameMinMm_MandatoryWinsByIdLiteral()
    {
        var p = new LuminairePoint(1000, 1000, "LAMP", "0", false, true);
        var walls = new[] { Box("w1", SemanticClass.Wall, "wall", 1200, 0, 1300, 2000) }; // gap=200
        var v = ClearanceChecker.Check(p, 0, walls, Array.Empty<LuminairePoint>(),
            new[]
            {
                Rule(SemanticClass.Wall, 300, "rule-a", RuleForce.Recommended),
                Rule(SemanticClass.Wall, 300, "rule-b", RuleForce.Mandatory),
            });
        Assert.Single(v);
        Assert.Equal(200, v[0].Actual);
        Assert.Equal("rule-b", v[0].RuleId);
    }

    [Fact]
    public void Check_KindMismatch_RuleNotApplied()
    {
        var p = new LuminairePoint(1000, 1000, "LAMP", "0", false, true);
        var walls = new[] { Box("w1", SemanticClass.Wall, "wall", 1100, 0, 1200, 2000) };
        Assert.Empty(ClearanceChecker.Check(p, 0, walls, Array.Empty<LuminairePoint>(),
            new[] { Rule(SemanticClass.Wall, 300, "partition") }));
    }

    [Fact]
    public void Check_GeometryUnavailableObstacle_IsSkippedNotTreatedAsClear()
    {
        var p = new LuminairePoint(1000, 1000, "LAMP", "0", false, true);
        var obs = new[] { new ObstacleItem("u1", SemanticClass.Wall, "wall", null, null,
            ObstacleSource.Native, "S0", false) };
        Assert.Empty(ClearanceChecker.Check(p, 0, obs, Array.Empty<LuminairePoint>(),
            new[] { Rule(SemanticClass.Wall, 300) }));
    }

    [Fact]
    public void Check_NoMatchingRule_ReturnsEmpty()
    {
        var p = new LuminairePoint(1000, 1000, "LAMP", "0", false, true);
        var walls = new[] { Box("w1", SemanticClass.Wall, "wall", 1100, 0, 1200, 2000) };
        Assert.Empty(ClearanceChecker.Check(p, 0, walls, Array.Empty<LuminairePoint>(),
            new[] { Rule(SemanticClass.Column, 300) }));
    }
}
