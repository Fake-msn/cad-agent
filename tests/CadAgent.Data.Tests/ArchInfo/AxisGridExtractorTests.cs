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

    [Fact]
    public void Extract_AxesOnDifferentSheets_SamePosition_NotMerged_LabelNotSnappedAcrossSheets()
    {
        // I-2（不变量 3）：两幅面同坐标（y=500）轴线不得并簇（聚簇键含幅面）；
        // 轴号吸附限同幅面——sheet2 的 "A1" 距 sheet1 轴线 1154 < MaxSnapDistance 也不得跨幅吸附。
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            DxfFixture.AddSideBySideFrames(doc);
            doc.Layers.Add(new Layer("AXIS"));
            doc.Layers.Add(new Layer("A-AXIS_TEXT"));
            var axis = doc.Layers.First(l => l.Name == "AXIS");
            var text = doc.Layers.First(l => l.Name == "A-AXIS_TEXT");
            doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(100, 500), EndPoint = (XYZ)new XY(900, 500), Layer = axis });
            doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(2100, 500), EndPoint = (XYZ)new XY(2900, 500), Layer = axis });
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(2050, 600), Value = "A1", Height = 200, Layer = text });
        });
        try
        {
            var ctx = ArchInfoContext.Build(DrawingSession.Load(path), null, Rules());
            var r = AxisGridExtractor.Extract(ctx);
            Assert.Equal(2, r.Axes.Count);                                    // 不并簇：两幅面各一条
            Assert.Equal(2, r.Axes.Select(a => a.SheetId).Distinct().Count());
            var axis1 = r.Axes.Single(a => a.SheetId == ctx.Sheets[0].SheetId);
            var axis2 = r.Axes.Single(a => a.SheetId == ctx.Sheets[1].SheetId);
            Assert.Null(axis1.Label);                                         // 不跨幅吸附
            Assert.Equal("A1", axis2.Label);                                  // 同幅面正常吸附
            Assert.All(r.Axes, a => Assert.Empty(a.Spans));                   // 各簇单线，无轴距
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(2999.0, true)]   // MaxSnapDistance-1：吸附成功
    [InlineData(3000.0, true)]   // 恰 MaxSnapDistance：吸附成功（边界含端点）
    [InlineData(3001.0, false)]  // MaxSnapDistance+1：不吸附
    public void Extract_LabelAtSnapDistanceBoundary_SnapsOnlyWithinInclusiveRange(double dist, bool expectSnapped)
    {
        // 吸附边界 ±1：轴号距轴端 2999/3000/3001——恰 3000 必须吸附（Label 非 null），
        // 3001 不得吸附（Label=null 且不进 AmbiguousLabels）。
        // 变异自检：`Dist <= MaxSnapDistance` 改 `<` → 3000 点红。
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Layers.Add(new Layer("AXIS"));
            doc.Layers.Add(new Layer("A-AXIS_TEXT"));
            var axis = doc.Layers.First(l => l.Name == "AXIS");
            var text = doc.Layers.First(l => l.Name == "A-AXIS_TEXT");
            doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(0, 8000), Layer = axis });
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(dist, 0), Value = "A1", Height = 300, Layer = text });
        });
        try
        {
            var r = AxisGridExtractor.Extract(ArchInfoContext.Build(DrawingSession.Load(path), null, Rules()));
            Assert.Equal(expectSnapped ? "A1" : null, r.Axes.Single().Label);
            Assert.Empty(r.AmbiguousLabels);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("A12", true)]    // 3 位：合法轴号，吸附成功
    [InlineData("A123", false)]  // 4 位：不作轴号（Label=null 且不进 AmbiguousLabels）
    public void Extract_LabelLengthEquivalence_ThreeCharSnapsFourCharIgnored(string label, bool expectSnapped)
    {
        // 轴号长度等价类：LabelRx 只收 1-3 位——"A123" 不作轴号也不算歧义，不猜语义（不变量 3）。
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Layers.Add(new Layer("AXIS"));
            doc.Layers.Add(new Layer("A-AXIS_TEXT"));
            var axis = doc.Layers.First(l => l.Name == "AXIS");
            var text = doc.Layers.First(l => l.Name == "A-AXIS_TEXT");
            doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(0, 8000), Layer = axis });
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(100, 8300), Value = label, Height = 300, Layer = text });
        });
        try
        {
            var r = AxisGridExtractor.Extract(ArchInfoContext.Build(DrawingSession.Load(path), null, Rules()));
            Assert.Equal(expectSnapped ? label : null, r.Axes.Single().Label);
            Assert.Empty(r.AmbiguousLabels);
        }
        finally { File.Delete(path); }
    }
}
