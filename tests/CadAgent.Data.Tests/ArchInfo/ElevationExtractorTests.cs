using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;
using CSMath;

namespace CadAgent.Data.Tests;

public class ElevationExtractorTests : IDisposable
{
    private readonly string _path = DxfFixture.CreateTempDxf(doc =>
    {
        doc.Layers.Add(new Layer("A-ANN0-ELEV"));
        doc.Layers.Add(new Layer("A-WALL"));
        var elev = doc.Layers.First(l => l.Name == "A-ANN0-ELEV");
        var wall = doc.Layers.First(l => l.Name == "A-WALL");
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 0), Value = "±0.000", Height = 300, Layer = elev });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 1000), Value = "3.300", Height = 300, Layer = elev });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 2000), Value = "6.600", Height = 300, Layer = elev });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 3000), Value = "标高见说明", Height = 300, Layer = elev });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 4000), Value = "9.900", Height = 300, Layer = wall });
    });

    public void Dispose() => File.Delete(_path);

    private ArchInfoContext Ctx() => ArchInfoContext.Build(DrawingSession.Load(_path), null,
        ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"A-ANN0-ELEV\", target: elevationText }\n  - { pattern: \"A-WALL\", target: wall }"));

    [Fact]
    public void Extract_OnlyRoutedLayers_ParsesValues()
    {
        var r = ElevationExtractor.Extract(Ctx());
        Assert.Equal(3, r.Elevations.Count);            // 9.900 在 A-WALL 上，不属标高
        Assert.Contains(r.Elevations, e => e.Text == "±0.000" && e.ValueMeters == 0.0);
        Assert.Contains(r.Elevations, e => e.Text == "6.600" && e.ValueMeters == 6.6);
    }

    [Fact]
    public void Extract_AdjacentDifferences_BecomeStoreyHeights()
    {
        var r = ElevationExtractor.Extract(Ctx());
        Assert.Equal(2, r.Heights.Count);
        Assert.All(r.Heights, h => Assert.Equal(3.3, h.HeightMeters!.Value, 3));
        Assert.All(r.Heights, h => Assert.Equal(ArchConfidence.Inferred, h.Confidence));
    }

    [Fact]
    public void Extract_UnparsableText_GoesToWarnings_NotFacts()
    {
        var r = ElevationExtractor.Extract(Ctx());
        Assert.Contains(r.Warnings, w => w.Contains("标高见说明"));
        Assert.DoesNotContain(r.Elevations, e => e.Text == "标高见说明");
    }
}
