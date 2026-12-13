using CadAgent.Core;

namespace CadAgent.Core.Tests;

/// <summary>切片#6 T1：契约记录可构造、值语义正确；ProjectAggregate 往返（schema 预留）。</summary>
public class StoreyModelTests
{
    private static StoreyRecord Storey(string sheet, int[] floors, FloorKind kind = FloorKind.Upper,
        double conf = 0.95, bool requires = false, bool confirmed = false) =>
        new(sheet, floors.Length == 1 ? floors[0].ToString() : null, floors, kind,
            "图名: 三层平面图", conf, confirmed ? Provenance.HumanConfirmed : Provenance.GeometryInference,
            requires, confirmed, confirmed ? "Fake-msn" : null, confirmed ? DateTimeOffset.UnixEpoch : null);

    [Fact]
    public void StoreyRecord_SingleFloor_HasLabelAndNoConfirmationRequired()
    {
        var s = Storey("S0", new[] { 3 });
        Assert.Equal("3", s.FloorLabel);
        Assert.Equal(new[] { 3 }, s.Floors);
        Assert.False(s.RequiresConfirmation);
        Assert.Equal(0.95, s.Confidence);
    }

    [Fact]
    public void StoreyRecord_RangeFloors_RequiresConfirmation()
    {
        var s = Storey("S1", new[] { 1, 2, 3 }, conf: 0.5, requires: true);
        Assert.Null(s.FloorLabel);
        Assert.Equal(new[] { 1, 2, 3 }, s.Floors);
        Assert.True(s.RequiresConfirmation);
    }

    [Fact]
    public void StoreyRecord_NoFloor_EmptyFloorsAndUnknownKind()
    {
        var s = Storey("S2", Array.Empty<int>(), FloorKind.Unknown, conf: 0, requires: true);
        Assert.Empty(s.Floors);
        Assert.Equal(FloorKind.Unknown, s.Kind);
    }

    [Fact]
    public void ProjectAggregate_RoundTrip_PreservesEntries()
    {
        var agg = new ProjectAggregate(new[]
        {
            new ProjectAggregateEntry("a.dwg", "hash-a", new[] { Storey("S0", new[] { 1 }) },
                new[] { "room-1" }, 12, "sh-a"),
        }, DateTimeOffset.UnixEpoch);
        string json = System.Text.Json.JsonSerializer.Serialize(agg);
        var back = System.Text.Json.JsonSerializer.Deserialize<ProjectAggregate>(json)!;
        Assert.Single(back.Drawings);
        Assert.Equal("a.dwg", back.Drawings[0].DrawingPath);
        Assert.Equal(new[] { 1 }, back.Drawings[0].Storeys[0].Floors);
        Assert.Equal(12, back.Drawings[0].ObstacleCount);
    }
}
