using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Objects;
using CSMath;
using Xunit;

namespace CadAgent.Data.Tests;

/// <summary>
/// 切片 #4 Task 1：ComputeHash 五类实体专属字段投影。
/// 判别力：逐字段变异 → 哈希必变；往返：Load→SaveWorking→Reload 哈希自等；
/// 不可投影（DXF 往返不保真）：Spline.Flags1 / RasterImage.ClipMode 变异 → 哈希不变。
/// </summary>
public class HashFiveTypeProjectionTests
{
    private static CadDocument PopulateFiveTypes()
    {
        var doc = new CadDocument();
        doc.Entities.Add(new Ellipse
        {
            Center = new XYZ(10, 20, 0), MajorAxisEndPoint = new XYZ(5, 0, 0), RadiusRatio = 0.5,
            StartParameter = 0.25, EndParameter = 2.75,
        });
        var spline = new Spline { Degree = 3, Flags = SplineFlags.Rational };
        spline.ControlPoints.AddRange(new[] { new XYZ(0, 0, 0), new XYZ(10, 0, 0), new XYZ(10, 10, 0), new XYZ(0, 10, 0) });
        spline.Knots.AddRange(new[] { 0.0, 0.0, 0.0, 0.0, 1.0, 1.0, 1.0, 1.0 });
        spline.Weights.AddRange(new[] { 1.0, 0.75, 1.5, 1.0 });
        doc.Entities.Add(spline);
        doc.Entities.Add(new DimensionLinear
        {
            DefinitionPoint = new XYZ(10, 2, 0), InsertionPoint = new XYZ(5, 5, 0),
            Text = "%%c10", TextRotation = 0.5, TextMiddlePoint = new XYZ(5, 6, 0),
        });
        var leader = new Leader { ArrowHeadEnabled = true, PathType = LeaderPathType.StraightLineSegments, TextHeight = 2.5, TextWidth = 10 };
        leader.Vertices.AddRange(new[] { new XYZ(0, 0, 0), new XYZ(10, 10, 0), new XYZ(20, 10, 0) });
        doc.Entities.Add(leader);
        var definition = new ImageDefinition("probe.png");
        doc.ImageDefinitions.Add(definition);
        var image = new RasterImage(definition)
        {
            InsertPoint = new XYZ(1, 2, 0), UVector = new XYZ(3, 0, 0), VVector = new XYZ(0, 2, 0),
            Size = new XY(640, 480), Flags = ImageDisplayFlags.ShowImage,
        };
        // ACadSharp 3.8.35 实测：DxfWriter 对 IsValid=false 的实体整条弃写（"Invalid entity ... RasterImage"）。
        // RasterImage.IsValid 要求 ①ClipBoundaryVertices ≥ 2 ②DefinitionReactor 非空——后者 setter 为
        // internal，公开接线入口是 CadDocument.UpdateImageReactors()（实体入文档后调用）。
        // 不满足时 IMAGE 实体静默不写出、读回为空，夹具按实况补这两项（断言口径不动）。
        image.ClipBoundaryVertices.AddRange(new[] { new XY(-0.5, -0.5), new XY(639.5, 479.5) });
        doc.Entities.Add(image);
        doc.UpdateImageReactors();
        return doc;
    }

    private static string HashNow(DrawingSession session)
    {
        session.InvalidateHash(); // 绕过引擎直改 Doc 的契约：算前显式失效
        return session.ComputeHash();
    }

    [Fact]
    public void ComputeHash_FiveTypeFields_AreProjected()
    {
        string path = DxfFixture.WriteTempDxf(PopulateFiveTypes());
        var session = DrawingSession.Load(path);
        try
        {
            string baseline = HashNow(session);
            var ellipse = Assert.Single(session.Doc.Entities.OfType<Ellipse>());
            ellipse.RadiusRatio = 0.25;
            Assert.NotEqual(baseline, HashNow(session));
            ellipse.RadiusRatio = 0.5;
            Assert.Equal(baseline, HashNow(session));

            var spline = Assert.Single(session.Doc.Entities.OfType<Spline>());
            spline.Weights[1] = 0.5;
            Assert.NotEqual(baseline, HashNow(session));
            spline.Weights[1] = 0.75;
            Assert.Equal(baseline, HashNow(session));

            var dimension = Assert.Single(session.Doc.Entities.OfType<Dimension>());
            dimension.DefinitionPoint = new XYZ(11, 2, 0);
            Assert.NotEqual(baseline, HashNow(session));
            dimension.DefinitionPoint = new XYZ(10, 2, 0);
            Assert.Equal(baseline, HashNow(session));

            var leader = Assert.Single(session.Doc.Entities.OfType<Leader>());
            leader.TextWidth = 12;
            Assert.NotEqual(baseline, HashNow(session));
            leader.TextWidth = 10;
            Assert.Equal(baseline, HashNow(session));

            var image = Assert.Single(session.Doc.Entities.OfType<RasterImage>());
            image.Brightness = 51;
            Assert.NotEqual(baseline, HashNow(session));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".working.dxf");
        }
    }

    [Fact]
    public void ComputeHash_FiveTypes_SurviveSaveWorkingReload()
    {
        string path = DxfFixture.WriteTempDxf(PopulateFiveTypes());
        var session = DrawingSession.Load(path);
        try
        {
            string before = HashNow(session);
            session.SaveWorking();
            session.Reload();
            Assert.Equal(before, HashNow(session));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".working.dxf");
        }
    }

    [Fact]
    public void ComputeHash_UnstableRoundTripFields_AreNotProjected()
    {
        string path = DxfFixture.WriteTempDxf(PopulateFiveTypes());
        var session = DrawingSession.Load(path);
        try
        {
            string baseline = HashNow(session);
            var spline = Assert.Single(session.Doc.Entities.OfType<Spline>());
            spline.Flags1 = SplineFlags1.MethodFitPoints; // 往返丢失 → 不投影
            Assert.Equal(baseline, HashNow(session));
            var image = Assert.Single(session.Doc.Entities.OfType<RasterImage>());
            image.ClipMode = ClipMode.Inside; // 往返漂移 → 不投影
            Assert.Equal(baseline, HashNow(session));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".working.dxf");
        }
    }
}
