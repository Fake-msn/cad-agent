using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;
using CSMath;

namespace CadAgent.Data.Tests;

public class ArchInfoServiceTests : IDisposable
{
    private readonly string _path = DxfFixture.CreateTempDxf(doc =>
    {
        foreach (var n in new[] { "A-WALL", "A-SPACE", "面积计算", "A-ANN0-ELEV" }) doc.Layers.Add(new Layer(n));
        var wall = doc.Layers.First(l => l.Name == "A-WALL");
        var space = doc.Layers.First(l => l.Name == "A-SPACE");
        var area = doc.Layers.First(l => l.Name == "面积计算");
        var elev = doc.Layers.First(l => l.Name == "A-ANN0-ELEV");
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(6000, 0), Layer = wall });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(1000, 1000), Value = "变配电室", Height = 300, Layer = space });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(1600, 1000), Value = "12.50", Height = 300, Layer = area });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 2000), Value = "±0.000", Height = 300, Layer = elev });
    });

    public void Dispose() => File.Delete(_path);

    [Fact]
    public void Run_OriginalNull_YieldsDegradedFactsWithAllBoards()
    {
        var facts = ArchInfoService.Run(DrawingSession.Load(_path), original: null,
            ArchRuleLoader.LoadDefault());
        Assert.Equal(ArchCoverage.Degraded, facts.Coverage);
        Assert.Single(facts.Rooms);
        Assert.True(facts.Rooms[0].ElectricalRelevant);
        Assert.Single(facts.Elevations);
        Assert.NotEmpty(facts.Envelope);
    }

    [Fact]
    public void Render_Report_HasPerFloorSection_AndNoAbsolutePath()
    {
        var facts = ArchInfoService.Run(DrawingSession.Load(_path), null, ArchRuleLoader.LoadDefault());
        var md = ArchInfoReport.Render(facts, "sample1.dwg");
        Assert.Contains("# sample1.dwg 建筑信息", md);
        Assert.Contains("覆盖率", md);
        Assert.DoesNotMatch(@"[A-Za-z]:[\\/]", md);
    }
}
