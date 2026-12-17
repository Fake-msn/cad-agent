using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;
using CSMath;

namespace CadAgent.Data.Tests;

public class AxisGridExtractorTests : IDisposable
{
    private static string Make() => DxfFixture.CreateTempDxf(doc =>
    {
        doc.Layers.Add(new Layer("AXIS"));
        doc.Layers.Add(new Layer("A-AXIS_TEXT"));
        doc.Layers.Add(new Layer("PUB_DIM"));
        var axis = doc.Layers.First(l => l.Name == "AXIS");
        var text = doc.Layers.First(l => l.Name == "A-AXIS_TEXT");
        var dim = doc.Layers.First(l => l.Name == "PUB_DIM");
        foreach (var x in new[] { 0.0, 6000.0, 12000.0 })
            doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(x, 0), EndPoint = (XYZ)new XY(x, 8000), Layer = axis });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(100, 8300), Value = "1", Height = 300, Layer = text });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(6100, 8300), Value = "2", Height = 300, Layer = text });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(12100, 8300), Value = "3", Height = 300, Layer = text });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(3000, 8500), Value = "6000", Height = 300, Layer = dim });
    });

    private readonly string _path = Make();

    public void Dispose() => File.Delete(_path);

    private static ArchRuleSet Rules() => ArchRuleLoader.LoadYaml("""
routes:
  - { pattern: "AXIS", target: axisLine }
  - { pattern: "A-AXIS_TEXT", target: axisLabel }
  - { pattern: "PUB_DIM", target: dimensionText }
""");

    [Fact]
    public void Extract_ClustersVerticalAxes_WithLabelsAndSpans()
    {
        var r = AxisGridExtractor.Extract(ArchInfoContext.Build(DrawingSession.Load(_path), null, Rules()));
        Assert.Equal(3, r.Axes.Count);
        Assert.All(r.Axes, a => Assert.False(a.IsHorizontal));
        Assert.Equal(new[] { "1", "2", "3" }, r.Axes.OrderBy(a => a.Position).Select(a => a.Label).ToArray());
        Assert.Equal(new[] { 6000.0, 6000.0 }, r.Axes.OrderBy(a => a.Position).First().Spans.ToArray());
    }

    [Fact]
    public void Extract_MatchingDimensionText_BecomesEvidenceAndRuleConfidence()
    {
        var r = AxisGridExtractor.Extract(ArchInfoContext.Build(DrawingSession.Load(_path), null, Rules()));
        var first = r.Axes.OrderBy(a => a.Position).First();
        Assert.Contains("6000", first.DimensionEvidence);
        Assert.Equal(ArchConfidence.Rule, first.Confidence);
    }

    [Fact]
    public void Extract_TwoDifferentLabelsOnSameAxis_GoesToAmbiguous_NotGuessed()
    {
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Layers.Add(new Layer("AXIS"));
            doc.Layers.Add(new Layer("A-AXIS_TEXT"));
            var axis = doc.Layers.First(l => l.Name == "AXIS");
            var text = doc.Layers.First(l => l.Name == "A-AXIS_TEXT");
            doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(0, 8000), Layer = axis });
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(100, 8300), Value = "1", Height = 300, Layer = text });
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(-100, 8300), Value = "1a", Height = 300, Layer = text });
        });
        try
        {
            var r = AxisGridExtractor.Extract(ArchInfoContext.Build(DrawingSession.Load(path), null, Rules()));
            Assert.Contains("1", r.AmbiguousLabels);
            Assert.Contains("1a", r.AmbiguousLabels);
            Assert.Null(r.Axes.Single().Label);
        }
        finally { File.Delete(path); }
    }
}
