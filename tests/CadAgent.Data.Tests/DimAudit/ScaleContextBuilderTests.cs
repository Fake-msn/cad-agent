using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Types.Units;
using CadAgent.Core;
using CadAgent.Core.Cad.Scene;
using CadAgent.Data.DimAudit;
using CSMath;

namespace CadAgent.Data.Tests.DimAudit;

public class ScaleContextBuilderTests
{
    [Fact]
    public void Build_UsesHeaderInsunitsAndTextHeights()
    {
        string path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Header.InsUnits = UnitsType.Millimeters;
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(300, 400, 0) });
            doc.Entities.Add(new TextEntity { InsertPoint = new XYZ(0, 0, 0), Value = "A", Height = 250 });
        });
        try
        {
            var session = DrawingSession.Load(path);
            var (scene, warnings) = SceneBuilder.Build(session, ArchRuleSet.Empty);
            Assert.Empty(warnings);
            Assert.Single(scene.Entities); // TEXT 不入场景

            var ctx = ScaleContextBuilder.Build(session, scene);
            Assert.Equal((short)4, ctx.InsunitsCode);
            Assert.Equal(1.0, ctx.InsunitsToMm!.Value, 12);
            Assert.Equal(250.0, ctx.MedianTextH, 9);
            Assert.Equal(300.0, ctx.SheetW, 9);
            Assert.Equal(400.0, ctx.SheetH, 9);
            Assert.Equal(500.0, ctx.SheetDiag, 9);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Build_EmptyScene_FallsBackTo100x100()
    {
        var session = new DrawingSession("memory.dxf", new CadDocument());
        var ctx = ScaleContextBuilder.Build(session, new NormalizedScene(Array.Empty<SceneEntity>()));
        Assert.Equal(100.0, ctx.SheetW, 9);
        Assert.Equal(100.0, ctx.SheetH, 9);
        Assert.Equal(Math.Sqrt(100.0 * 100.0 + 100.0 * 100.0), ctx.SheetDiag, 9);
        Assert.Equal((short)0, ctx.InsunitsCode);
        Assert.Null(ctx.InsunitsToMm);
    }

    [Theory]
    [InlineData((short)0, null)]
    [InlineData((short)1, 25.4)]
    [InlineData((short)2, 304.8)]
    [InlineData((short)3, 1609344.0)]
    [InlineData((short)4, 1.0)]
    [InlineData((short)5, 10.0)]
    [InlineData((short)6, 1000.0)]
    [InlineData((short)7, 1e6)]
    [InlineData((short)8, 2.54e-5)]
    [InlineData((short)9, 2.54e-2)]
    [InlineData((short)10, 914.4)]
    [InlineData((short)11, 1e-7)]
    [InlineData((short)12, 1e-6)]
    [InlineData((short)13, 1e-3)]
    [InlineData((short)14, 100.0)]
    [InlineData((short)15, 10000.0)]
    [InlineData((short)16, 100000.0)]
    [InlineData((short)17, 1e12)]
    [InlineData((short)18, 1.495978707e14)]
    [InlineData((short)19, 9.4607304725808e18)]
    [InlineData((short)20, 3.085677581491367e19)]
    [InlineData((short)21, 304.8006096012192)]
    [InlineData((short)22, 25.400050800101603)]
    [InlineData((short)23, 914.4018288036576)]
    [InlineData((short)24, 1609347.2186944373)]
    [InlineData((short)25, null)]
    [InlineData((short)-1, null)]
    public void InsunitsToMm_MatchesUpstreamTable(short code, double? expected)
    {
        Assert.Equal(expected, ScaleContextBuilder.InsunitsToMm(code));
    }

    [Fact]
    public void InsunitsToMm_KnownCodes()
    {
        Assert.Equal(1000.0, ScaleContextBuilder.InsunitsToMm(6));
        Assert.Null(ScaleContextBuilder.InsunitsToMm(0));
    }
}
