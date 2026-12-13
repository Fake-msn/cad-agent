using System.Text.Json;
using CadAgent.Core;

namespace CadAgent.Core.Tests;

public class LightingModelTests
{
    [Fact]
    public void ClearanceRule_LegacySixArgConstruction_StillCompilesAndDefaultsNewFields()
    {
        var r = new ClearanceRule(SemanticClass.Wall, "*", 300, "project-local", "slice-1-default", RuleForce.Mandatory);
        Assert.Null(r.Id);
        Assert.Null(r.Excerpt);
        Assert.Null(r.Verification);
        Assert.Equal(RuleSeverity.Medium, r.Severity);
        Assert.Null(r.Scope);
    }

    [Fact]
    public void ClearanceRule_WithSourceFields_KeepsAllValues()
    {
        var scope = new RuleScope("electrical", "plan");
        var r = new ClearanceRule(SemanticClass.Wall, "*", 300, "project-local", "slice-1-default",
            RuleForce.Mandatory, "clr-wall", "默认几何净距，非规范条文", "pending-original",
            RuleSeverity.High, scope);
        Assert.Equal("clr-wall", r.Id);
        Assert.Equal("pending-original", r.Verification);
        Assert.Equal(RuleSeverity.High, r.Severity);
        Assert.Equal(scope, r.Scope);
    }

    [Fact]
    public void LightingProposal_JsonRoundTrip_PreservesPointsViolationsNudgesAndStatus()
    {
        var p = new LightingProposal("room-1", "S0",
            new GridSpec(2, 3, 3000, 1500, 1500),
            new[]
            {
                new LuminairePoint(1500, 1500, "LAMP", "0", false, true),
                new LuminairePoint(4500, 1500, "LAMP", "0", true, true),
            },
            "grid-default",
            new[] { new ClearanceViolation("clr-wall", 4500, 1500, 4700, 1500, 200, 300, SemanticClass.Wall) },
            new[] { new NudgeAudit(4600, 1500, 4500, 1500, 1, "-X", "clr-wall") },
            ProposalStatus.Confirmed, "hash-abc", "Fake-msn",
            DateTimeOffset.Parse("2026-12-13T00:00:00Z", System.Globalization.CultureInfo.InvariantCulture),
            null, new[] { "obs-9" });

        string json = JsonSerializer.Serialize(p);
        var back = JsonSerializer.Deserialize<LightingProposal>(json)!;

        Assert.Equal(p.RoomId, back.RoomId);
        Assert.Equal(2, back.Points.Count);
        Assert.Equal(4500, back.Points[1].X);
        Assert.True(back.Points[1].Nudged);
        Assert.Equal("clr-wall", back.Violations[0].RuleId);
        Assert.Equal(SemanticClass.Wall, back.Violations[0].TargetKind);
        Assert.Equal(1, back.Nudges[0].StepIndex);
        Assert.Equal("-X", back.Nudges[0].Direction);
        Assert.Equal(ProposalStatus.Confirmed, back.Status);
        Assert.Equal("Fake-msn", back.ConfirmedBy);
        Assert.Equal(new[] { "obs-9" }, back.UnmeasurableObstacles);
    }
}
