using ACadSharp.Entities;
using CadAgent.Core.Cad;
using CadAgent.Data.DimAudit;
using CSMath;

namespace CadAgent.Data.Tests.DimAudit;

public class DimGeomAdapterOrdinaryTests
{
    private static ScaleContext Ctx() => new(10000, 10000, Array.Empty<double>(), 4, 1.0);

    private static ACadSharp.CadDocument DocWith(Dimension dim, params Entity[] others)
    {
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            foreach (var layerName in new[] { dim.Layer?.Name ?? "0" }.Concat(others.Select(e => e.Layer?.Name ?? "0")).Distinct())
                doc.Layers.Add(new ACadSharp.Tables.Layer(layerName));
            doc.Entities.Add(dim);
            foreach (var e in others) doc.Entities.Add(e);
        });
        return DrawingSession.Load(path).Doc;
    }

    private static DimensionLinear VDim(string layer = "DIM", string? text = null)
        => new()
        {
            Layer = new ACadSharp.Tables.Layer(layer),
            FirstPoint = new XYZ(0, 0, 0),
            SecondPoint = new XYZ(0, 3000, 0),
            DefinitionPoint = new XYZ(-400, 3000, 0),
            Rotation = Math.PI / 2,
            TextMiddlePoint = new XYZ(-400, 1500, 0),
            Text = text ?? "",
        };

    [Fact]
    public void AdaptOrdinary_Linear_MapsGeometryAndParsesShown()
    {
        var doc = DocWith(VDim());
        var (dims, nonLinear, ann, _) = DimGeomAdapter.AdaptOrdinary(doc, Ctx());
        var r = Assert.Single(dims);
        Assert.Equal("DIM", r.Layer);
        Assert.Equal(3000.0, r.MeasuredCad, 6);
        Assert.Equal("3000", r.Shown);
        Assert.Equal(3000.0, r.ParsedShown!.Value, 6);
        Assert.Equal(0.0, r.AxisU.X, 9); Assert.Equal(1.0, r.AxisU.Y, 9);
        Assert.Equal(0.0, r.DefPoint1.X, 9); Assert.Equal(3000.0, r.DefPoint2.Y, 9);
        Assert.Equal(-400.0, r.DimLinePoint.X, 9);
        Assert.Equal(0, nonLinear); Assert.Equal(0, ann);
    }

    [Fact]
    public void AdaptOrdinary_OverrideText_BecomesShownAndParsed()
    {
        var (dims, _, _, _) = DimGeomAdapter.AdaptOrdinary(DocWith(VDim(text: "10500")), Ctx());
        var r = Assert.Single(dims);
        Assert.Equal("10500", r.Shown);
        Assert.Equal(10500.0, r.ParsedShown!.Value, 6);
        Assert.Equal(3000.0, r.MeasuredCad, 6);   // 几何实测不变
    }

    [Fact]
    public void AdaptOrdinary_StandardAnnotation_SkippedAndCounted()
    {
        var (dims, _, ann, _) = DimGeomAdapter.AdaptOrdinary(DocWith(VDim(text: "TYP")), Ctx());
        Assert.Empty(dims);
        Assert.Equal(1, ann);
    }

    [Fact]
    public void AdaptOrdinary_NonLinearDimension_SkippedAndCounted()
    {
        var radius = new DimensionRadius { Layer = new ACadSharp.Tables.Layer("DIM") };
        var (dims, nonLinear, _, _) = DimGeomAdapter.AdaptOrdinary(DocWith(radius), Ctx());
        Assert.Empty(dims);
        Assert.Equal(1, nonLinear);
    }

    [Fact]
    public void AdaptOrdinary_DynamicConstraintLayer_Excluded()
    {
        var (dims, nonLinear, ann, _) = DimGeomAdapter.AdaptOrdinary(DocWith(VDim(layer: "*LayerNameForDynamicConstraint")), Ctx());
        Assert.Empty(dims); Assert.Equal(0, nonLinear); Assert.Equal(0, ann);
    }
}
