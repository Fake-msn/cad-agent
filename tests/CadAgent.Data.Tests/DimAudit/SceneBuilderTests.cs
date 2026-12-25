using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Core.Cad.Scene;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.DimAudit;
using CSMath;

namespace CadAgent.Data.Tests.DimAudit;

public class SceneBuilderTests
{
    private const double Tol = 1e-9;

    private static (NormalizedScene Scene, IReadOnlyList<string> Warnings) Build(
        Action<CadDocument> populate, ArchRuleSet? rules = null, IReadOnlyList<TchGeomRecord>? tchGeometry = null)
    {
        string path = DxfFixture.CreateTempDxf(populate);
        try
        {
            var session = DrawingSession.Load(path);
            return SceneBuilder.Build(session, rules ?? ArchRuleSet.Empty, tchGeometry);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void AssertAabbNear(Aabb expected, Aabb actual)
    {
        Assert.Equal(expected.MinX, actual.MinX, 9);
        Assert.Equal(expected.MinY, actual.MinY, 9);
        Assert.Equal(expected.MaxX, actual.MaxX, 9);
        Assert.Equal(expected.MaxY, actual.MaxY, 9);
    }

    [Fact]
    public void Build_LineRectCircleArc_MapsTypesAndBbox()
    {
        var (scene, warnings) = Build(doc =>
        {
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 50, 0) });
            var rect = new LwPolyline { IsClosed = true };
            rect.Vertices.Add(new LwPolyline.Vertex { Location = new XY(200, 0) });
            rect.Vertices.Add(new LwPolyline.Vertex { Location = new XY(300, 0) });
            rect.Vertices.Add(new LwPolyline.Vertex { Location = new XY(300, 80) });
            rect.Vertices.Add(new LwPolyline.Vertex { Location = new XY(200, 80) });
            doc.Entities.Add(rect);
            doc.Entities.Add(new Circle { Center = new XYZ(500, 400, 0), Radius = 50 });
            doc.Entities.Add(new Arc { Center = new XYZ(700, 400, 0), Radius = 100, StartAngle = 0, EndAngle = Math.PI / 2 });
        });

        Assert.Empty(warnings);
        Assert.Equal(4, scene.Entities.Count);
        Assert.All(scene.Entities, e =>
        {
            Assert.Equal(SceneBuilder.ModelSpace, e.Space);
            Assert.Equal("0", e.Layer);
            Assert.False(string.IsNullOrEmpty(e.HandleHex));
            Assert.False(e.NonplotInSource);
            Assert.False(e.OccludedByWipeout);
        });
        Assert.Equal(4, scene.Entities.Select(e => e.HandleHex).Distinct().Count());

        var line = Assert.Single(scene.Entities, e => e.EType == "LINE");
        Assert.False(line.Closed);
        Assert.Equal(2, line.Points.Count);
        Assert.Equal(new Vec2(0, 0), line.Points[0]);
        Assert.Equal(new Vec2(100, 50), line.Points[1]);
        Assert.Null(line.ProjectedArc);
        AssertAabbNear(new Aabb(0, 0, 100, 50), line.Bbox);

        var poly = Assert.Single(scene.Entities, e => e.EType == "LWPOLYLINE");
        Assert.True(poly.Closed);
        Assert.Equal(4, poly.Points.Count);
        Assert.Null(poly.CurveSegments);
        AssertAabbNear(new Aabb(200, 0, 300, 80), poly.Bbox);

        var circle = Assert.Single(scene.Entities, e => e.EType == "CIRCLE");
        Assert.NotNull(circle.ProjectedArc);
        var ca = circle.ProjectedArc!.Value;
        Assert.Equal(500, ca.Center.X, 9);
        Assert.Equal(400, ca.Center.Y, 9);
        Assert.Equal(50, ca.U.X, 9);
        Assert.Equal(50, ca.V.Y, 9);
        Assert.Equal(0, ca.Start, 9);
        Assert.True(ca.Full);
        Assert.Equal(2 * Math.PI, ca.Sweep, 9);
        AssertAabbNear(new Aabb(450, 350, 550, 450), circle.Bbox);

        var arc = Assert.Single(scene.Entities, e => e.EType == "ARC");
        Assert.NotNull(arc.ProjectedArc);
        var aa = arc.ProjectedArc!.Value;
        Assert.Equal(700, aa.Center.X, 9);
        Assert.Equal(100, aa.U.X, 9);
        Assert.Equal(100, aa.V.Y, 9);
        Assert.Equal(0, aa.Start, 9);
        Assert.Equal(Math.PI / 2, aa.Sweep, 9);
        Assert.False(aa.Full);
        // 保守超集：弧取整圆外接框
        AssertAabbNear(new Aabb(600, 300, 800, 500), arc.Bbox);
    }

    [Fact]
    public void Build_BulgedPolyline_ProducesTwoHalfArcSegments()
    {
        var (scene, warnings) = Build(doc =>
        {
            var poly = new LwPolyline { IsClosed = true };
            poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(3500, 500), Bulge = 1.0 });
            poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(3900, 500), Bulge = 1.0 });
            doc.Entities.Add(poly);
        });

        Assert.Empty(warnings);
        var ent = Assert.Single(scene.Entities);
        Assert.Equal("LWPOLYLINE", ent.EType);
        Assert.True(ent.Closed);
        Assert.Equal(2, ent.Points.Count);
        Assert.NotNull(ent.CurveSegments);
        Assert.Equal(2, ent.CurveSegments!.Count);

        var arcs = ent.CurveSegments.Select(s => Assert.IsType<PolyCurveSeg.Arc>(s).ProjectedArc).ToList();
        Assert.All(arcs, a =>
        {
            Assert.Equal(3700, a.Center.X, 9);
            Assert.Equal(500, a.Center.Y, 9);
            Assert.Equal(200, GeometryCore.Hyp(a.U.X, a.U.Y), 9);
            Assert.Equal(200, GeometryCore.Hyp(a.V.X, a.V.Y), 9);
            Assert.Equal(Math.PI, a.Sweep, 9);
        });
        // 第一段 start：atan2(-0.0, -200) = -π（IEEE 与上游 Rust 同值；角等价于 π，故断言 |start|≈π）
        Assert.Equal(Math.PI, Math.Abs(arcs[0].Start), 9);
        Assert.Equal(0.0, arcs[1].Start, 9);
        // 弧参数化端点守恒：Point(start)≈p0、Point(start+sweep)≈p1
        var p0 = new Vec2(3500, 500);
        var p1 = new Vec2(3900, 500);
        Assert.Equal(p0.X, arcs[0].Point(arcs[0].Start).X, 6);
        Assert.Equal(p0.Y, arcs[0].Point(arcs[0].Start).Y, 6);
        Assert.Equal(p1.X, arcs[0].Point(arcs[0].Start + arcs[0].Sweep).X, 6);
        Assert.Equal(p1.Y, arcs[0].Point(arcs[0].Start + arcs[0].Sweep).Y, 6);
        Assert.Equal(p1.X, arcs[1].Point(arcs[1].Start).X, 6);
        Assert.Equal(p1.Y, arcs[1].Point(arcs[1].Start).Y, 6);
        Assert.Equal(p0.X, arcs[1].Point(arcs[1].Start + arcs[1].Sweep).X, 6);
        Assert.Equal(p0.Y, arcs[1].Point(arcs[1].Start + arcs[1].Sweep).Y, 6);
        // 顶点 bbox ∪ 弧整圆外接框
        AssertAabbNear(new Aabb(3500, 300, 3900, 700), ent.Bbox);
    }

    [Fact]
    public void Build_WallLayerRoute_NamedByCanonicalLayer()
    {
        ArchRuleSet rules = ArchRuleLoader.LoadYaml("""
routes:
  - { pattern: "WALL", target: Wall }
  - { pattern: "DOOR", target: Door }
""");
        string path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Layers.Add(new Layer("$0$WALL"));
            doc.Layers.Add(new Layer("$0$DOOR"));
            doc.Layers.Add(new Layer("PLAIN"));
            var wall = doc.Layers.First(l => l.Name == "$0$WALL");
            var door = doc.Layers.First(l => l.Name == "$0$DOOR");
            var plain = doc.Layers.First(l => l.Name == "PLAIN");
            doc.Entities.Add(new Line { Layer = wall, StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
            doc.Entities.Add(new Line { Layer = door, StartPoint = new XYZ(0, 10, 0), EndPoint = new XYZ(1, 10, 0) });
            doc.Entities.Add(new Line { Layer = plain, StartPoint = new XYZ(0, 20, 0), EndPoint = new XYZ(1, 20, 0) });
        });
        try
        {
            var session = DrawingSession.Load(path);
            var (scene, warnings) = SceneBuilder.Build(session, rules);
            Assert.Empty(warnings);
            Assert.Equal(3, scene.Entities.Count);
            string LayerAtY(double y) => scene.Entities.Single(e => Math.Abs(e.Points[0].Y - y) < Tol).Layer;
            Assert.Equal("WALL", LayerAtY(0));          // 规范化名命中 Wall 路由 → 用规范化层名
            Assert.Equal("$0$DOOR", LayerAtY(10));      // Door 非墙线路由 → 保留原始层名
            Assert.Equal("PLAIN", LayerAtY(20));        // 无路由 → 原始层名

            // 空规则集（ArchRuleSet.Empty）→ 全部保留原始层名
            var (sceneEmpty, _) = SceneBuilder.Build(session, ArchRuleSet.Empty);
            string RawLayerAtY(double y) => sceneEmpty.Entities.Single(e => Math.Abs(e.Points[0].Y - y) < Tol).Layer;
            Assert.Equal("$0$WALL", RawLayerAtY(0));
            Assert.Equal("$0$DOOR", RawLayerAtY(10));
            Assert.Equal("PLAIN", RawLayerAtY(20));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Build_UnsupportedGeometryType_SkippedAndWarned()
    {
        var (scene, warnings) = Build(doc =>
        {
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
            doc.Entities.Add(new XLine { FirstPoint = new XYZ(0, 0, 0), Direction = new XYZ(1, 1, 0) });
            doc.Entities.Add(new XLine { FirstPoint = new XYZ(0, 5, 0), Direction = new XYZ(1, 0, 0) });
            var spline = new Spline { Degree = 3 };
            spline.ControlPoints.Add(new XYZ(0, 0, 0));
            spline.ControlPoints.Add(new XYZ(1, 1, 0));
            spline.ControlPoints.Add(new XYZ(2, 0, 0));
            spline.ControlPoints.Add(new XYZ(3, 1, 0));
            spline.Knots.AddRange(new[] { 0.0, 0.0, 0.0, 0.0, 1.0, 1.0, 1.0, 1.0 });
            doc.Entities.Add(spline);
        });

        var ent = Assert.Single(scene.Entities);
        Assert.Equal("LINE", ent.EType);
        var w = Assert.Single(warnings);
        Assert.Equal("场景构建跳过不支持的实体类型: SPLINE×1, XLINE×2", w);
    }

    [Fact]
    public void Build_Ellipse_MapsToProjectedArcNonOrthogonalAxes()
    {
        var (scene, warnings) = Build(doc =>
        {
            doc.Entities.Add(new Ellipse
            {
                Center = new XYZ(0, 0, 0),
                MajorAxisEndPoint = new XYZ(10, 0, 0),
                RadiusRatio = 0.5,
                StartParameter = 0,
                EndParameter = 2 * Math.PI,
            });
        });

        Assert.Empty(warnings);
        var ent = Assert.Single(scene.Entities);
        Assert.Equal("ELLIPSE", ent.EType);
        Assert.NotNull(ent.ProjectedArc);
        var pa = ent.ProjectedArc!.Value;
        Assert.Equal(0, pa.Center.X, 9);
        Assert.Equal(0, pa.Center.Y, 9);
        Assert.Equal(10, pa.U.X, 9);
        Assert.Equal(0, pa.U.Y, 9);
        Assert.Equal(0, pa.V.X, 9);
        Assert.Equal(5, pa.V.Y, 9);
        Assert.Equal(0, pa.Start, 9);
        Assert.Equal(2 * Math.PI, pa.Sweep, 9);
        Assert.True(pa.Full);
        // 保守超集：覆盖 ±(10, 5)
        Assert.True(ent.Bbox.MinX <= -10 + Tol);
        Assert.True(ent.Bbox.MaxX >= 10 - Tol);
        Assert.True(ent.Bbox.MinY <= -5 + Tol);
        Assert.True(ent.Bbox.MaxY >= 5 - Tol);
        AssertAabbNear(new Aabb(-10, -5, 10, 5), ent.Bbox);
    }

    [Fact]
    public void Build_NonplotLayer_SetsNonplotInSource()
    {
        var (scene, warnings) = Build(doc =>
        {
            doc.Layers.Add(new Layer("NPLOT") { PlotFlag = false });
            var nplot = doc.Layers.First(l => l.Name == "NPLOT");
            doc.Entities.Add(new Line { Layer = nplot, StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 10, 0), EndPoint = new XYZ(1, 10, 0) });
        });

        Assert.Empty(warnings);
        Assert.Equal(2, scene.Entities.Count);
        Assert.True(scene.Entities.Single(e => Math.Abs(e.Bbox.MinY) < Tol).NonplotInSource);
        Assert.False(scene.Entities.Single(e => Math.Abs(e.Bbox.MinY - 10) < Tol).NonplotInSource);
    }

    [Fact]
    public void Build_NonFiniteCoordinate_SkippedAndWarned()
    {
        var (scene, warnings) = Build(doc =>
        {
            doc.Entities.Add(new Line { StartPoint = new XYZ(double.NaN, 0, 0), EndPoint = new XYZ(1, 1, 0) });
            doc.Entities.Add(new Circle { Center = new XYZ(0, 0, 0), Radius = double.PositiveInfinity });
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 10, 0) });
        });

        var ent = Assert.Single(scene.Entities);
        Assert.Equal("LINE", ent.EType);
        AssertAabbNear(new Aabb(0, 0, 10, 10), ent.Bbox);
        var w = Assert.Single(warnings);
        Assert.Equal("场景构建跳过非有限坐标实体: 2 个", w);
    }

    [Fact]
    public void Build_AnnotationEntities_SilentlySkipped()
    {
        var (scene, warnings) = Build(doc =>
        {
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
            doc.Entities.Add(new TextEntity { InsertPoint = new XYZ(0, 5, 0), Value = "A", Height = 250 });
            doc.Entities.Add(new MText { InsertPoint = new XYZ(0, 10, 0), Value = "B", Height = 250 });
        });

        Assert.Empty(warnings);
        Assert.Equal("LINE", Assert.Single(scene.Entities).EType);
    }

    [Fact]
    public void Build_InsertBlock_TranslatesRotatesScalesGeometry()
    {
        var (scene, _) = Build(doc =>
        {
            var br = new BlockRecord("B1");
            doc.BlockRecords.Add(br);
            br.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
            doc.Entities.Add(new Insert(br) { InsertPoint = new XYZ(100, 200, 0), Rotation = Math.PI / 2, XScale = 2, YScale = 2 });
        });
        var line = Assert.Single(scene.Entities, e => e.EType == "LINE");
        Assert.Equal(new Vec2(100, 200), line.Points[0]);
        Assert.Equal(100, line.Points[1].X, 9);
        Assert.Equal(220, line.Points[1].Y, 9);
        Assert.Contains(":", line.HandleHex);
    }

    [Fact]
    public void Build_InsertBlock_NonUniformScale_TurnsCircleToEllipseBasis()
    {
        var (scene, _) = Build(doc =>
        {
            var br = new BlockRecord("B2");
            doc.BlockRecords.Add(br);
            br.Entities.Add(new Circle { Center = new XYZ(0, 0, 0), Radius = 10 });
            doc.Entities.Add(new Insert(br) { InsertPoint = new XYZ(50, 60, 0), XScale = 2, YScale = 1 });
        });
        var c = Assert.Single(scene.Entities, e => e.EType == "CIRCLE");
        var pa = c.ProjectedArc!.Value;
        Assert.Equal(50, pa.Center.X, 9);
        Assert.Equal(20, pa.U.X, 9);
        Assert.Equal(10, pa.V.Y, 9);
    }

    [Fact]
    public void Build_InsertBlock_CycleGuard_DoesNotHang()
    {
        // 注：顶层 Insert 必须在 br 出现自引用前构造——ACadSharp `new Insert(br)` 在
        // br.Document != null 时会深克隆 br，克隆自指块图（BlockRecord↔Insert）会
        // 栈溢出（brief 原序实测崩溃）；断言与环语义不变。
        var (scene, _) = Build(doc =>
        {
            var br = new BlockRecord("BC");
            doc.BlockRecords.Add(br);
            br.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
            var top = new Insert(br) { InsertPoint = new XYZ(0, 0, 0) };
            br.Entities.Add(new Insert(br) { InsertPoint = new XYZ(1, 0, 0) }); // 自指（入块即成环）
            doc.Entities.Add(top);
        });
        // 环守卫短路：自引用子 INSERT 不再展开 → 仅一条 LINE（来自块内 0 号实体）。
        var line = Assert.Single(scene.Entities);
        Assert.Equal("LINE", line.EType);
        Assert.Matches(@"^[0-9A-Fa-f]+:0$", line.HandleHex);
    }

    [Fact]
    public void Build_InsertBlock_Nested_ComposesTransforms()
    {
        var (scene, _) = Build(doc =>
        {
            // B2: line (0,0)-(10,0)（块内坐标）
            var br2 = new BlockRecord("B2");
            br2.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
            // B1: 含 B2 的 INSERT——平移 (100,0) + 缩放 2 → (100,0)-(120,0)
            var br1 = new BlockRecord("B1");
            br1.Entities.Add(new Insert(br2) { InsertPoint = new XYZ(100, 0, 0), XScale = 2, YScale = 2 });
            // 顶层: B1 的 INSERT——旋转 90°(CCW) 后平移 (0,50) → (0,150)-(0,170)
            var top = new Insert(br1) { InsertPoint = new XYZ(0, 50, 0), Rotation = Math.PI / 2 };
            doc.BlockRecords.Add(br2);
            doc.BlockRecords.Add(br1);
            doc.Entities.Add(top);
        });
        var line = Assert.Single(scene.Entities, e => e.EType == "LINE");
        Assert.Equal(0, line.Points[0].X, 6);
        Assert.Equal(150, line.Points[0].Y, 6);
        Assert.Equal(0, line.Points[1].X, 6);
        Assert.Equal(170, line.Points[1].Y, 6);
        // Handle 路径：顶层 insert 句柄 : B1 内 insert 序号 : B2 内 line 序号（3 级）
        Assert.Matches(@"^[0-9A-Fa-f]+:\d+:\d+$", line.HandleHex);
    }

    [Fact]
    public void Build_InsertBlock_RotatedScaledArc_TransformsCenterAndBasis()
    {
        var (scene, _) = Build(doc =>
        {
            var br = new BlockRecord("BA");
            doc.BlockRecords.Add(br);
            br.Entities.Add(new Arc
            {
                Center = new XYZ(10, 0, 0), Radius = 5, StartAngle = 0, EndAngle = Math.PI / 2,
            });
            doc.Entities.Add(new Insert(br)
            {
                InsertPoint = new XYZ(100, 0, 0), Rotation = Math.PI / 2, XScale = 2, YScale = 2,
            });
        });
        var arc = Assert.Single(scene.Entities, e => e.EType == "ARC");
        var pa = arc.ProjectedArc!.Value;
        // 块内中心 (10,0) → 缩放 2 (20,0) → 旋转 90° (0,20) → 平移 (100,0) = (100,20)
        Assert.Equal(100, pa.Center.X, 9);
        Assert.Equal(20, pa.Center.Y, 9);
        // U=(R,0) 缩放→(10,0) 旋转→(0,10)；V=(0,R) 缩放→(0,10) 旋转→(-10,0)
        Assert.Equal(0, pa.U.X, 9);
        Assert.Equal(10, pa.U.Y, 9);
        Assert.Equal(-10, pa.V.X, 9);
        Assert.Equal(0, pa.V.Y, 9);
        Assert.Equal(0, pa.Start, 9);
        Assert.Equal(Math.PI / 2, pa.Sweep, 9);
    }

    [Fact]
    public void Build_InsertBlock_DepthLimit_StopsAt32Levels()
    {
        // 33 块链：blocks[31] 内 LINE 在深度 32 展开；blocks[31] 内 INSERT(blocks[32]) 位于深度 32 不再展开
        // → blocks[32] 内 LINE 不得入场景（上界边界钉）。
        var (scene, _) = Build(doc =>
        {
            const int Count = 33;
            var blocks = new BlockRecord[Count];
            for (int i = 0; i < Count; i++)
            {
                blocks[i] = new BlockRecord($"DP{i}");
            }
            for (int i = 0; i < Count - 1; i++)
            {
                blocks[i].Entities.Add(new Insert(blocks[i + 1]) { InsertPoint = new XYZ(0, 0, 0) });
            }
            blocks[31].Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
            blocks[32].Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(2, 0, 0) });
            var top = new Insert(blocks[0]) { InsertPoint = new XYZ(0, 0, 0) };
            // ACadSharp Insert.AssignDocument 会沿块引用链把后续块自动登记进 doc.BlockRecords，
            // 故只加 blocks[0]（逐个 Add 会报 DP1 重复）。
            doc.BlockRecords.Add(blocks[0]);
            doc.Entities.Add(top);
        });

        var line = Assert.Single(scene.Entities, e => e.EType == "LINE");
        Assert.Equal(1.0, line.Points[1].X, 9);
    }

    [Fact]
    public void Build_TchGeometry_InjectedAsSceneEntities_BlockScopedSkipped()
    {
        var (scene, warnings) = Build(
            doc => doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) }),
            tchGeometry: new[]
            {
                new TchGeomRecord("A1", "TCH_WALL", "WALL", null,
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (100.0, 0.0), (100.0, 50.0) }, false) }),
                new TchGeomRecord("B2", "TCH_WALL", "WALL", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0) }, false) }),
            });
        var wall = Assert.Single(scene.Entities, e => e.EType == "TCH_WALL");
        Assert.Equal("WALL", wall.Layer);
        Assert.StartsWith("tch:", wall.HandleHex);
        Assert.Equal(3, wall.Points.Count);
        AssertAabbNear(new Aabb(0, 0, 100, 50), wall.Bbox);
        Assert.Contains(warnings, w => w.Contains("TCH 几何注入") && w.Contains("1"));
    }

    [Fact]
    public void Build_TchGeometry_SkipsPaperScopedDegenerateAndNonFinite()
    {
        var (scene, warnings) = Build(
            doc => doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) }),
            tchGeometry: new[]
            {
                new TchGeomRecord("P1", "TCH_WALL", "WALL", "paper",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 0.0) }, false) }),
                new TchGeomRecord("D1", "TCH_WALL", "WALL", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (0.0, 0.0) }, false), // 点数 < 2 → 跳过
                        new TchGeomPolyline(new[] { (double.NaN, 0.0), (1.0, 0.0) }, false), // 非有限 → 跳过
                        new TchGeomPolyline(new[] { (0.0, 0.0), (1.0, 0.0) }, true), // 保留
                    }),
            });

        var wall = Assert.Single(scene.Entities, e => e.EType == "TCH_WALL");
        Assert.Equal("tch:D1:0", wall.HandleHex);
        Assert.True(wall.Closed);
        Assert.Equal(2, wall.Points.Count);
        Assert.Contains(warnings, w => w.Contains("TCH 几何注入") && w.Contains("1"));
    }
}
