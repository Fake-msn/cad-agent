using System.Text.Json;
using System.Text.Json.Serialization;
using CadAgent.Core;

namespace CadAgent.Core.Tests;

public class ArchInfoModelTests
{
    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    [Fact]
    public void ArchFacts_JsonRoundTrip_PreservesFactsEnumsAndResiduals()
    {
        var facts = new ArchFacts(
            Storeys: Array.Empty<StoreyRecord>(),
            DesignNoteEvidence: Array.Empty<FloorEvidence>(),
            Elevations: new[] { new ElevationFact("elevation:-:12", null, "±0.000", 0.0, "12", ArchConfidence.Rule, Provenance.LayerInference) },
            StoreyHeights: new[] { new StoreyHeightFact("height:-:1", 1, 0.0, 3.3, null, "相邻标高差", ArchConfidence.Inferred, Provenance.GeometryInference) },
            Rooms: new[] { new RoomDetailFact("room:-:5", "变配电室", 61.64, RoomFunction.ElectricalRoom, true, null, "5",
                new ArchPoint(501300, 1100), new ArchBbox(0, 0, 4000, 8400), "房名+面积紧邻配对", ArchConfidence.Rule, Provenance.LayerInference) },
            Axes: Array.Empty<AxisFact>(),
            Envelope: Array.Empty<EnvelopeFact>(),
            LegendDefs: Array.Empty<LegendDefFact>(),
            LegendInstances: Array.Empty<LegendInstanceFact>(),
            UnassignedRoomTexts: new[] { "卫生间预留点位" },
            AmbiguousAxisLabels: Array.Empty<string>(),
            Residuals: new ArchResiduals(2177, 110, new[] { new ArchResidualClass("TCH_DIMENSION2", 32) }),
            Coverage: ArchCoverage.Partial,
            Warnings: new[] { "未路由图层 3 个" });

        var json = JsonSerializer.Serialize(facts, Opts);
        var back = JsonSerializer.Deserialize<ArchFacts>(json, Opts)!;

        Assert.Equal(ArchCoverage.Partial, back.Coverage);
        Assert.Equal(RoomFunction.ElectricalRoom, back.Rooms[0].Function);
        Assert.True(back.Rooms[0].ElectricalRelevant);
        Assert.Equal(61.64, back.Rooms[0].AreaM2);
        Assert.Equal(110, back.Residuals.ResidualTchCount);
        Assert.Equal("TCH_DIMENSION2", back.Residuals.ResidualClasses[0].ClassName);
        Assert.Equal("卫生间预留点位", back.UnassignedRoomTexts[0]);
    }

    [Fact]
    public void ArchFactId_For_IsStableAndKindScoped()
    {
        Assert.Equal("room:S1:5", ArchFactId.For("room", "S1", "5", 0));
        Assert.Equal("room:S1:5", ArchFactId.For("room", "S1", "5", 0));
        Assert.Equal("room:-:0", ArchFactId.For("room", null, null, 0));
        Assert.NotEqual(ArchFactId.For("room", "S1", "5", 0), ArchFactId.For("axis", "S1", "5", 0));
    }

    [Fact]
    public void ArchBbox_JsonRoundTrip_KeepsCoordinates()
    {
        // 回归钉：几何字段必须用记录类型——System.Text.Json 默认不序列化 ValueTuple 字段
        var json = JsonSerializer.Serialize(new ArchBbox(1, 2, 3, 4), Opts);
        var back = JsonSerializer.Deserialize<ArchBbox>(json, Opts)!;
        Assert.Equal(1, back.MinX);
        Assert.Equal(4, back.MaxY);
    }
}
