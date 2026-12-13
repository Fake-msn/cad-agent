using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

public class LightingPlannerTests
{
    private static RoomCandidate Room(
        string id = "room-1", string? name = "商铺", bool confirmed = true, bool rejected = false,
        RoomCandidateFlags flags = RoomCandidateFlags.None, InscribeRect? rect = null) =>
        new(id, name, "S0", new[] { 0d, 0, 6000, 0, 6000, 6000, 0, 6000 },
            rect ?? new InscribeRect(0, 0, 6000, 6000), 36, 0.75, Provenance.GeometryInference,
            Array.Empty<string>(), flags, "poly-hash", confirmed, confirmed ? "Fake-msn" : null,
            confirmed ? DateTimeOffset.Parse("2026-12-13T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture) : null,
            rejected);

    private static GridRule Grid(double spacing = 3000, string block = "LAMP",
        IReadOnlyList<string>? rooms = null, double? maxSpacing = null) =>
        new(new Rule("grid-default",
                new RuleSource("project-local", "slice-1-default", "测试网格", "pending-original"),
                "", RuleForce.Recommended, RuleSeverity.Low, new RuleScope(), new CheckSpec("lighting-grid", new()),
                ""),
            spacing, block, "0", spacing / 2, maxSpacing, rooms ?? Array.Empty<string>());

    private static readonly ClearanceRule Wall300 =
        new(SemanticClass.Wall, "*", 300, "project-local", "slice-1-default", RuleForce.Recommended,
            "clr-Wall", "测试", "pending-original");

    [Fact]
    public void Plan_ConfirmedRectRoom_ProducesGridMatchingLayoutLightingFormula()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid() }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.NotNull(r.Proposal);
        var p = r.Proposal!;
        Assert.Equal("room-1", p.RoomId);
        Assert.Equal("S0", p.SheetId);
        Assert.Equal(2, p.Grid.Cols);          // 0+1500, 4500 < 6000
        Assert.Equal(2, p.Grid.Rows);
        Assert.Equal(4, p.Points.Count);
        Assert.Equal(1500, p.Points[0].X);
        Assert.Equal(1500, p.Points[0].Y);
        Assert.Equal(4500, p.Points[1].X);      // 行主序：x 内层
        Assert.Equal("LAMP", p.Points[0].Block);
        Assert.False(p.Points[0].SizeKnown);    // blockHalfSize=0 → 未知
        Assert.Equal(ProposalStatus.Proposed, p.Status);
        Assert.Equal("hash-1", p.SourceHash);
        Assert.Contains("净距按灯具中心计算", p.RuleRef);
    }

    [Fact]
    public void Plan_UnconfirmedRoom_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(confirmed: false), Array.Empty<ObstacleItem>(),
            new[] { Grid() }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.Null(r.Proposal);
        Assert.Contains("未确认", r.SkipReason!);
    }

    [Fact]
    public void Plan_RejectedRoom_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(rejected: true), Array.Empty<ObstacleItem>(),
            new[] { Grid() }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.Null(r.Proposal);
        Assert.Contains("已驳回", r.SkipReason!);
    }

    [Fact]
    public void Plan_AssumedRoom_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(flags: RoomCandidateFlags.Assumed), Array.Empty<ObstacleItem>(),
            new[] { Grid() }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.Null(r.Proposal);
        Assert.Contains("Assumed", r.SkipReason!);
    }

    [Fact]
    public void Plan_RotatedRoomWithoutInscribeRect_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(flags: RoomCandidateFlags.Rotated, rect: null),
            Array.Empty<ObstacleItem>(), new[] { Grid() }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.Null(r.Proposal);
        Assert.Contains("内接矩形", r.SkipReason!);
    }

    [Fact]
    public void Plan_NoMatchingGridRule_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid(rooms: new[] { "办公室" }) }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.Null(r.Proposal);
        Assert.Contains("无匹配排布规则", r.SkipReason!);
    }

    [Fact]
    public void Plan_TiedGridRules_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid(), Grid(spacing: 2500) }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.Null(r.Proposal);
        Assert.Contains("并列", r.SkipReason!);
    }

    [Fact]
    public void Plan_MultipleNarrowRules_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[]
            {
                Grid(spacing: 2500, rooms: new[] { "商铺" }),
                Grid(spacing: 4000, rooms: new[] { "商铺" }),
            }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.Null(r.Proposal);
        Assert.Contains("并列", r.SkipReason!);
    }

    [Fact]
    public void Plan_ScopeRoomsRuleBeatsWildcard()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid(spacing: 4000), Grid(spacing: 2500, rooms: new[] { "商铺" }) },
            Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.NotNull(r.Proposal);
        Assert.Equal(2500, r.Proposal!.Grid.Spacing);
    }

    [Fact]
    public void Plan_SpacingLargerThanRoom_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid(spacing: 12000) }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.Null(r.Proposal);
        Assert.Contains("区域小于间距", r.SkipReason!);
    }

    [Fact]
    public void Plan_ConflictingPoint_IsNudgedAndAudited()
    {
        var wall = new ObstacleItem("w1", SemanticClass.Wall, "any",
            new[] { 0d, 0, 0, 1300, 6000, 0 }, null, ObstacleSource.Native, "S0", true);
        var r = LightingPlanner.Plan(Room(), new[] { wall },
            new[] { Grid() }, new[] { Wall300 }, "hash-1", 0);
        Assert.NotNull(r.Proposal);
        var p = r.Proposal!;
        Assert.NotEmpty(p.Nudges);
        Assert.Contains(p.Nudges, n => n.Direction == "+X" && n.StepIndex == 1);
        Assert.Contains(p.Points, pt => pt.Nudged);
    }

    [Fact]
    public void Plan_UnmeasurableObstacle_IsDisclosedNotIgnored()
    {
        var u = new ObstacleItem("u1", SemanticClass.Wall, "any", null, null,
            ObstacleSource.Native, "S0", false);
        var r = LightingPlanner.Plan(Room(), new[] { u },
            new[] { Grid() }, new[] { Wall300 }, "hash-1", 0);
        Assert.NotNull(r.Proposal);
        Assert.Equal(new[] { "u1" }, r.Proposal!.UnmeasurableObstacles);
    }

    [Fact]
    public void Plan_NegativeHalfSize_SkipsWithReason()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid() }, Array.Empty<ClearanceRule>(), "hash-1", -1);
        Assert.Null(r.Proposal);
        Assert.Contains("halfSize", r.SkipReason!);
    }

    // Ruling R29（major）：halfSize>0 链路——SizeKnown=true 且无中心距披露（与 halfSize=0 例双向齐）。
    [Fact]
    public void Plan_HalfSizePositive_MarksSizeKnownWithoutCenterDisclosure()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid() }, new[] { Wall300 }, "hash-1", 50);
        Assert.NotNull(r.Proposal);
        var p = r.Proposal!;
        Assert.NotEmpty(p.Points);
        Assert.All(p.Points, pt => Assert.True(pt.SizeKnown));
        Assert.DoesNotContain("净距按灯具中心计算", p.RuleRef);
    }

    // Ruling R30：间距超上限仅校核披露——RuleRef 含「超上限 3600」且点位与不带上限时完全相同（不改点位）。
    [Fact]
    public void Plan_SpacingOverMaxSpacing_DisclosesWithoutChangingPoints()
    {
        var withMax = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid(spacing: 4000, maxSpacing: 3600) }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        var withoutMax = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid(spacing: 4000) }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.NotNull(withMax.Proposal);
        Assert.NotNull(withoutMax.Proposal);
        // 钉整串与顺序（sizeKnown 披露串在前、超上限串在后），防后缀互换/数字漂移仍绿。
        Assert.Equal("grid-default；净距按灯具中心计算（块几何不可得）；间距 4000 超上限 3600（仅披露，不改点位）",
            withMax.Proposal!.RuleRef);
        Assert.Equal("grid-default；净距按灯具中心计算（块几何不可得）", withoutMax.Proposal!.RuleRef);
        Assert.Equal(withoutMax.Proposal.Points.Count, withMax.Proposal.Points.Count);
        Assert.Equal(withoutMax.Proposal.Points, withMax.Proposal.Points);   // 点位逐点相同（不改点位、不跳过）
        Assert.Equal(withoutMax.Proposal.Grid, withMax.Proposal.Grid);
    }

    // R30 边界：实际间距恰等于上限（3600==3600）→ 严格 > 不触发披露。
    [Fact]
    public void Plan_SpacingEqualToMaxSpacing_NoOverMaxDisclosure()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid(spacing: 3600, maxSpacing: 3600) }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.NotNull(r.Proposal);
        Assert.DoesNotContain("超上限", r.Proposal!.RuleRef);
    }

    // Ruling R30（下界）：SpacingMm ≤ MaxSpacingMm → 无「超上限」披露。
    [Fact]
    public void Plan_SpacingWithinMaxSpacing_NoOverMaxDisclosure()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid(spacing: 3000, maxSpacing: 3600) }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.NotNull(r.Proposal);
        Assert.DoesNotContain("超上限", r.Proposal!.RuleRef);
    }

    // Ruling R31①（spec §7）：单点——spacing=6000（edge=3000，px=3000<6000 → 1 列）。
    [Fact]
    public void Plan_SpacingEqualsRoomWidth_ProducesSinglePointAtCenter()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid(spacing: 6000) }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.NotNull(r.Proposal);
        var p = r.Proposal!;
        Assert.Equal(1, p.Grid.Cols);
        Assert.Equal(1, p.Grid.Rows);
        Assert.Single(p.Points);
        Assert.Equal(3000, p.Points[0].X);
        Assert.Equal(3000, p.Points[0].Y);
    }

    // Ruling R31①（spec §7）：整除——spacing=2000（edge=1000，px=1000/3000/5000<6000 → 3 列）。
    [Fact]
    public void Plan_SpacingDividesRoomExactly_ProducesThreeByThreeGrid()
    {
        var r = LightingPlanner.Plan(Room(), Array.Empty<ObstacleItem>(),
            new[] { Grid(spacing: 2000) }, Array.Empty<ClearanceRule>(), "hash-1", 0);
        Assert.NotNull(r.Proposal);
        var p = r.Proposal!;
        Assert.Equal(3, p.Grid.Cols);
        Assert.Equal(3, p.Grid.Rows);
        Assert.Equal(9, p.Points.Count);
    }
}
