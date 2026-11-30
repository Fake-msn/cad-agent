using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Data;
using CadAgent.Data.Tests;
using CadAgent.View.Rendering;
using CSMath;

namespace CadAgent.View.Tests;

/// <summary>
/// Plan 4 Task 2: render model builder (DrawingSession -> flat RenderItem list).
/// Fixtures go through the real DXF write/load roundtrip (DxfFixture pattern),
/// so every asserted property is verified to survive DxfWriter/DxfReader.
/// ACadSharp 3.8.35 API verified via package XML docs + runtime reflection probe:
/// Insert.Block (BlockRecord), Insert.Rotation radians, Arc.StartAngle/EndAngle
/// radians, LwPolyline.Vertex.Location XY, Polyline2D.Vertices (Vertex2D, XYZ),
/// Color.Index short (256=ByLayer, -1=true color), BlockRecord.BlockEntity.BasePoint.
/// </summary>
public class RenderModelTests
{
    private static void WithSession(Action<CadDocument> populate, Action<DrawingSession> test)
    {
        string path = DxfFixture.CreateTempDxf(populate);
        try { test(DrawingSession.Load(path)); }
        finally { File.Delete(path); }
    }

    /// <summary>line + circle + arc + closed lwpolyline + text + insert(block SYM with one line).</summary>
    private static void Mixed(CadDocument doc)
    {
        var red = new Layer("RED") { Color = new Color(1) };
        doc.Layers.Add(red);
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 20, 0), Layer = red });
        doc.Entities.Add(new Circle { Center = new XYZ(5, 5, 0), Radius = 3 });
        doc.Entities.Add(new Arc(new XYZ(1, 2, 0), 4, Math.PI / 6, Math.PI / 3));
        var lw = new LwPolyline { IsClosed = true };
        lw.Vertices.Add(new LwPolyline.Vertex(new XY(0, 0)));
        lw.Vertices.Add(new LwPolyline.Vertex(new XY(4, 0)));
        lw.Vertices.Add(new LwPolyline.Vertex(new XY(4, 3)));
        doc.Entities.Add(lw);
        doc.Entities.Add(new TextEntity { InsertPoint = new XYZ(7, 8, 0), Value = "HELLO", Height = 2.5, Rotation = Math.PI / 4 });
        var block = new BlockRecord("SYM");
        block.Entities.Add(new Line { StartPoint = new XYZ(-1, -1, 0), EndPoint = new XYZ(1, 1, 0) });
        doc.BlockRecords.Add(block);
        doc.Entities.Add(new Insert(block)
        {
            InsertPoint = new XYZ(100, 200, 0),
            XScale = 2,
            YScale = 2,
            ZScale = 1,
            Rotation = Math.PI / 2
        });
    }

    private static void AddSymBlock(CadDocument doc)
    {
        var block = new BlockRecord("SYM");
        block.Entities.Add(new Line { StartPoint = new XYZ(-1, -1, 0), EndPoint = new XYZ(1, 1, 0) });
        doc.BlockRecords.Add(block);
    }

    [Fact]
    public void Build_MixedFixture_CountsKindsAndOrder()
    {
        WithSession(Mixed, s =>
        {
            var items = RenderModelBuilder.Build(s, out int skipped);
            Assert.Equal(6, items.Count);
            Assert.Equal(0, skipped);
            Assert.Equal(
                new[] { RenderKind.Line, RenderKind.Circle, RenderKind.Arc, RenderKind.Polyline, RenderKind.Text, RenderKind.Line },
                items.Select(i => i.Kind).ToArray());
        });
    }

    [Fact]
    public void Build_ConvenienceOverload_MatchesOutParamOverload()
    {
        WithSession(Mixed, s =>
        {
            var a = RenderModelBuilder.Build(s);
            var b = RenderModelBuilder.Build(s, out _);
            // RenderItem.Points is a list (reference equality in record Equals),
            // so compare structurally instead of Assert.Equal on the records.
            Assert.Equal(b.Count, a.Count);
            for (int i = 0; i < a.Count; i++)
            {
                Assert.Equal(b[i].Kind, a[i].Kind);
                Assert.Equal(b[i].Points, a[i].Points);
                Assert.Equal(b[i].Layer, a[i].Layer);
                Assert.Equal(b[i].ColorRgb, a[i].ColorRgb);
                Assert.Equal(b[i].Text, a[i].Text);
                Assert.Equal(b[i].TextHeight, a[i].TextHeight);
                Assert.Equal(b[i].RotationDeg, a[i].RotationDeg);
                Assert.Equal(b[i].Handle, a[i].Handle);
            }
        });
    }

    [Fact]
    public void Build_Line_TwoPointsAndLayer()
    {
        WithSession(Mixed, s =>
        {
            var line = RenderModelBuilder.Build(s)[0];
            Assert.Equal(RenderKind.Line, line.Kind);
            Assert.Equal(2, line.Points.Count);
            Assert.Equal(0, line.Points[0].X, 3);
            Assert.Equal(0, line.Points[0].Y, 3);
            Assert.Equal(10, line.Points[1].X, 3);
            Assert.Equal(20, line.Points[1].Y, 3);
            Assert.Equal("RED", line.Layer);
            Assert.Null(line.Text);
        });
    }

    [Fact]
    public void Build_Circle_CenterPlusRadiusConvention()
    {
        WithSession(Mixed, s =>
        {
            var circle = RenderModelBuilder.Build(s)[1];
            Assert.Equal(RenderKind.Circle, circle.Kind);
            Assert.Equal(2, circle.Points.Count);
            Assert.Equal(5, circle.Points[0].X, 3);
            Assert.Equal(5, circle.Points[0].Y, 3);
            Assert.Equal(3, circle.Points[1].X, 3);   // radius in Points[1].X
            Assert.Equal(0, circle.Points[1].Y, 3);
        });
    }

    [Fact]
    public void Build_Arc_CenterRadiusDegreesConvention()
    {
        WithSession(Mixed, s =>
        {
            var arc = RenderModelBuilder.Build(s)[2];
            Assert.Equal(RenderKind.Arc, arc.Kind);
            Assert.Equal(3, arc.Points.Count);
            Assert.Equal(1, arc.Points[0].X, 3);
            Assert.Equal(2, arc.Points[0].Y, 3);
            Assert.Equal(4, arc.Points[1].X, 3);      // radius
            Assert.Equal(30, arc.Points[1].Y, 3);     // start angle, degrees
            Assert.Equal(60, arc.Points[2].X, 3);     // end angle, degrees
            Assert.Equal(0, arc.Points[2].Y, 3);
        });
    }

    [Fact]
    public void Build_ClosedLwPolyline_AppendsFirstVertex()
    {
        WithSession(Mixed, s =>
        {
            var poly = RenderModelBuilder.Build(s)[3];
            Assert.Equal(RenderKind.Polyline, poly.Kind);
            Assert.Equal(4, poly.Points.Count);
            Assert.Equal((0.0, 0.0), poly.Points[0]);
            Assert.Equal((4.0, 0.0), poly.Points[1]);
            Assert.Equal((4.0, 3.0), poly.Points[2]);
            Assert.Equal(poly.Points[0], poly.Points[3]); // closed -> first appended
        });
    }

    [Fact]
    public void Build_Text_InsertPointValueHeightRotation()
    {
        WithSession(Mixed, s =>
        {
            var text = RenderModelBuilder.Build(s)[4];
            Assert.Equal(RenderKind.Text, text.Kind);
            Assert.Single(text.Points);
            Assert.Equal(7, text.Points[0].X, 3);
            Assert.Equal(8, text.Points[0].Y, 3);
            Assert.Equal("HELLO", text.Text);
            Assert.Equal(2.5, text.TextHeight, 3);
            Assert.Equal(45, text.RotationDeg, 3);
        });
    }

    [Fact]
    public void Build_Insert_ExpandsBlockLine_ScaleRotateTranslate()
    {
        // Block line (-1,-1)->(1,1); scale 2 -> (-2,-2)->(2,2);
        // rotation 90deg (R*(x,y)=(-y,x)) -> (2,-2)->(-2,2);
        // translate (100,200) -> (102,198)->(98,202). Scale BEFORE rotation.
        WithSession(Mixed, s =>
        {
            var expanded = RenderModelBuilder.Build(s)[5];
            Assert.Equal(RenderKind.Line, expanded.Kind);
            Assert.Equal(2, expanded.Points.Count);
            Assert.Equal(102, expanded.Points[0].X, 3);
            Assert.Equal(198, expanded.Points[0].Y, 3);
            Assert.Equal(98, expanded.Points[1].X, 3);
            Assert.Equal(202, expanded.Points[1].Y, 3);
            Assert.Equal("0", expanded.Layer);
        });
    }

    [Fact]
    public void Build_Insert_NonUniformScale_AxesIndependent()
    {
        WithSession(doc =>
        {
            var block = new BlockRecord("B");
            block.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 1, 0) });
            doc.BlockRecords.Add(block);
            doc.Entities.Add(new Insert(block) { InsertPoint = new XYZ(0, 0, 0), XScale = 2, YScale = 1, ZScale = 1 });
        }, s =>
        {
            var line = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(0, line.Points[0].X, 3);
            Assert.Equal(0, line.Points[0].Y, 3);
            Assert.Equal(2, line.Points[1].X, 3);
            Assert.Equal(1, line.Points[1].Y, 3);
        });
    }

    [Fact]
    public void Build_Insert_NonUniformScaleWithRotation_PinsRSOrder()
    {
        // Pins transform order R*S (scale BEFORE rotation) with a case where the
        // two orders differ: sx=2, sy=1, rotation=90deg, block line endpoint (1,1),
        // basePoint (0,0), insertPoint (0,0).
        //   R*S: S(1,1)=(2,1); R90(2,1)=(-1,2)  <- required
        //   S*R: R90(1,1)=(-1,1); S(-1,1)=(-2,1) <- must NOT happen
        // Uniform-scale rotation tests cannot distinguish the orders (commutative);
        // this non-uniform + rotation combination can.
        WithSession(doc =>
        {
            var block = new BlockRecord("RS");
            block.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 1, 0) });
            doc.BlockRecords.Add(block);
            doc.Entities.Add(new Insert(block)
            {
                InsertPoint = new XYZ(0, 0, 0),
                XScale = 2,
                YScale = 1,
                ZScale = 1,
                Rotation = Math.PI / 2
            });
        }, s =>
        {
            var line = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(RenderKind.Line, line.Kind);
            Assert.Equal(0, line.Points[0].X, 3);
            Assert.Equal(0, line.Points[0].Y, 3);
            Assert.Equal(-1, line.Points[1].X, 3);  // R*S -> (-1,2), NOT S*R -> (-2,1)
            Assert.Equal(2, line.Points[1].Y, 3);
        });
    }

    [Fact]
    public void Build_Insert_BlockBasePointSubtracted()
    {
        WithSession(doc =>
        {
            var block = new BlockRecord("BASE");
            block.BlockEntity.BasePoint = new XYZ(1, 1, 0);
            block.Entities.Add(new Line { StartPoint = new XYZ(1, 1, 0), EndPoint = new XYZ(2, 1, 0) });
            doc.BlockRecords.Add(block);
            doc.Entities.Add(new Insert(block) { InsertPoint = new XYZ(10, 10, 0), XScale = 1, YScale = 1, ZScale = 1 });
        }, s =>
        {
            var line = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(10, line.Points[0].X, 3);
            Assert.Equal(10, line.Points[0].Y, 3);
            Assert.Equal(11, line.Points[1].X, 3);
            Assert.Equal(10, line.Points[1].Y, 3);
        });
    }

    [Fact]
    public void Build_Insert_TextRotationAddedHeightScaled()
    {
        WithSession(doc =>
        {
            var block = new BlockRecord("TXT");
            block.Entities.Add(new TextEntity { InsertPoint = new XYZ(1, 0, 0), Value = "T", Height = 2 });
            doc.BlockRecords.Add(block);
            doc.Entities.Add(new Insert(block)
            {
                InsertPoint = new XYZ(10, 10, 0),
                XScale = 2,
                YScale = 2,
                ZScale = 1,
                Rotation = Math.PI / 2
            });
        }, s =>
        {
            var text = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(RenderKind.Text, text.Kind);
            // (1,0)*2=(2,0); rot90 -> (0,2); +(10,10) = (10,12)
            Assert.Equal(10, text.Points[0].X, 3);
            Assert.Equal(12, text.Points[0].Y, 3);
            Assert.Equal("T", text.Text);
            Assert.Equal(4, text.TextHeight, 3);      // height * |YScale|
            Assert.Equal(90, text.RotationDeg, 3);    // insert rotation added
        });
    }

    [Fact]
    public void Build_Insert_CircleCenterTransformedRadiusScaled()
    {
        WithSession(doc =>
        {
            var block = new BlockRecord("C");
            block.Entities.Add(new Circle { Center = new XYZ(1, 0, 0), Radius = 1 });
            doc.BlockRecords.Add(block);
            doc.Entities.Add(new Insert(block)
            {
                InsertPoint = new XYZ(100, 200, 0),
                XScale = 2,
                YScale = 2,
                ZScale = 1,
                Rotation = Math.PI / 2
            });
        }, s =>
        {
            var circle = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(RenderKind.Circle, circle.Kind);
            Assert.Equal(100, circle.Points[0].X, 3);
            Assert.Equal(202, circle.Points[0].Y, 3);
            Assert.Equal(2, circle.Points[1].X, 3);   // radius * scale
            Assert.Equal(0, circle.Points[1].Y, 3);
        });
    }

    [Fact]
    public void Build_Insert_ArcAnglesShiftedByRotation()
    {
        WithSession(doc =>
        {
            var block = new BlockRecord("A");
            block.Entities.Add(new Arc(new XYZ(0, 0, 0), 1, 0, Math.PI / 2));
            doc.BlockRecords.Add(block);
            doc.Entities.Add(new Insert(block)
            {
                InsertPoint = new XYZ(0, 0, 0),
                XScale = 1,
                YScale = 1,
                ZScale = 1,
                Rotation = Math.PI / 2
            });
        }, s =>
        {
            var arc = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(RenderKind.Arc, arc.Kind);
            Assert.Equal(1, arc.Points[1].X, 3);
            Assert.Equal(90, arc.Points[1].Y, 3);     // 0deg + 90deg insert rotation
            Assert.Equal(180, arc.Points[2].X, 3);    // 90deg + 90deg
        });
    }

    [Fact]
    public void Build_NestedInsert_ExpandsOneLevel()
    {
        // Top Insert(NEST) -> NEST contains Insert(SYM) at (5,0) -> SYM line expands.
        WithSession(doc =>
        {
            AddSymBlock(doc);
            var nest = new BlockRecord("NEST");
            nest.Entities.Add(new Insert(doc.BlockRecords["SYM"]) { InsertPoint = new XYZ(5, 0, 0), XScale = 1, YScale = 1, ZScale = 1 });
            doc.BlockRecords.Add(nest);
            doc.Entities.Add(new Insert(nest) { InsertPoint = new XYZ(0, 0, 0), XScale = 1, YScale = 1, ZScale = 1 });
        }, s =>
        {
            var line = Assert.Single(RenderModelBuilder.Build(s, out int skipped));
            Assert.Equal(0, skipped);
            Assert.Equal(RenderKind.Line, line.Kind);
            Assert.Equal(4, line.Points[0].X, 3);   // -1 + 5
            Assert.Equal(-1, line.Points[0].Y, 3);
            Assert.Equal(6, line.Points[1].X, 3);   // 1 + 5
            Assert.Equal(1, line.Points[1].Y, 3);
        });
    }

    [Fact]
    public void Build_NestedInsert_DepthGuardStopsThirdLevel()
    {
        // Insert(OUTER) -> Insert(NEST) -> Insert(SYM): third-level insert is NOT
        // expanded (depth guard); it is counted as skipped, no geometry emitted.
        WithSession(doc =>
        {
            AddSymBlock(doc);
            var nest = new BlockRecord("NEST");
            nest.Entities.Add(new Insert(doc.BlockRecords["SYM"]) { InsertPoint = new XYZ(5, 0, 0), XScale = 1, YScale = 1, ZScale = 1 });
            doc.BlockRecords.Add(nest);
            var outer = new BlockRecord("OUTER");
            outer.Entities.Add(new Insert(nest) { InsertPoint = new XYZ(0, 0, 0), XScale = 1, YScale = 1, ZScale = 1 });
            doc.BlockRecords.Add(outer);
            doc.Entities.Add(new Insert(outer) { InsertPoint = new XYZ(0, 0, 0), XScale = 1, YScale = 1, ZScale = 1 });
        }, s =>
        {
            var items = RenderModelBuilder.Build(s, out int skipped);
            Assert.Empty(items);
            Assert.Equal(1, skipped);
        });
    }

    [Fact]
    public void Build_LayerIndexColor_MappedToRgb()
    {
        WithSession(Mixed, s =>
        {
            var items = RenderModelBuilder.Build(s);
            Assert.Equal(0xFF0000u, items[0].ColorRgb);  // RED layer, ACI 1
            Assert.Equal(0xFFFFFFu, items[1].ColorRgb);  // layer "0", ACI 7 -> white (non-zero)
            Assert.NotEqual(0u, items[2].ColorRgb);
        });
    }

    [Fact]
    public void Build_LayerIndexColor30_FullAciTableOrange()
    {
        // ACI 30 is outside the old first-10 table (used to fall back to white);
        // Color.GetIndexRGB covers the full 256-entry ACI table -> orange 0xFF7F00.
        WithSession(doc =>
        {
            var orange = new Layer("ORANGE") { Color = new Color(30) };
            doc.Layers.Add(orange);
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 1, 0), Layer = orange });
        }, s =>
        {
            var line = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(0xFF7F00u, line.ColorRgb);
        });
    }

    [Fact]
    public void Build_TrueColorLayer_DirectRgb()
    {
        WithSession(doc =>
        {
            var tc = new Layer("TC") { Color = new Color(10, 20, 30) };
            doc.Layers.Add(tc);
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 1, 0), Layer = tc });
        }, s =>
        {
            var line = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(0x0A141Eu, line.ColorRgb);
        });
    }

    [Fact]
    public void Build_ExplicitEntityColor_OverridesLayer()
    {
        WithSession(doc =>
        {
            var red = new Layer("RED") { Color = new Color(1) };
            doc.Layers.Add(red);
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 1, 0), Layer = red, Color = new Color(3) });
        }, s =>
        {
            var line = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(0x00FF00u, line.ColorRgb); // ACI 3 green wins over RED layer
        });
    }

    [Fact]
    public void Build_ByBlockChild_InheritsInsertColor()
    {
        WithSession(doc =>
        {
            var block = new BlockRecord("B");
            block.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 1, 0), Color = Color.ByBlock });
            doc.BlockRecords.Add(block);
            doc.Entities.Add(new Insert(block) { InsertPoint = new XYZ(0, 0, 0), XScale = 1, YScale = 1, ZScale = 1, Color = new Color(1) });
        }, s =>
        {
            var line = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(0xFF0000u, line.ColorRgb);
        });
    }

    [Fact]
    public void Build_UnsupportedEntity_SkippedAndCounted()
    {
        WithSession(doc =>
        {
            Mixed(doc);
            doc.Entities.Add(new Point { Location = new XYZ(50, 60, 0) }); // known to ACadSharp, unsupported by builder
        }, s =>
        {
            var items = RenderModelBuilder.Build(s, out int skipped);
            Assert.Equal(6, items.Count);
            Assert.Equal(1, skipped);
        });
    }

    [Fact]
    public void Build_MText_PlainTextAsTextItem()
    {
        WithSession(doc =>
        {
            doc.Entities.Add(new MText { InsertPoint = new XYZ(9, 9, 0), Value = "MT", Height = 3 });
        }, s =>
        {
            var text = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(RenderKind.Text, text.Kind);
            Assert.Equal("MT", text.Text);
            Assert.Equal(3, text.TextHeight, 3);
            Assert.Equal(9, text.Points[0].X, 3);
            Assert.Equal(9, text.Points[0].Y, 3);
        });
    }

    [Fact]
    public void Build_Polyline2D_ClosedAndOpen()
    {
        WithSession(doc =>
        {
            var closed = new Polyline2D { IsClosed = true };
            closed.Vertices.Add(new Vertex2D { Location = new XYZ(0, 0, 0) });
            closed.Vertices.Add(new Vertex2D { Location = new XYZ(2, 0, 0) });
            closed.Vertices.Add(new Vertex2D { Location = new XYZ(2, 2, 0) });
            doc.Entities.Add(closed);
            var open = new Polyline2D();
            open.Vertices.Add(new Vertex2D { Location = new XYZ(5, 5, 0) });
            open.Vertices.Add(new Vertex2D { Location = new XYZ(6, 6, 0) });
            doc.Entities.Add(open);
        }, s =>
        {
            var items = RenderModelBuilder.Build(s);
            Assert.Equal(2, items.Count);
            Assert.Equal(RenderKind.Polyline, items[0].Kind);
            Assert.Equal(4, items[0].Points.Count);
            Assert.Equal(items[0].Points[0], items[0].Points[3]);
            Assert.Equal(RenderKind.Polyline, items[1].Kind);
            Assert.Equal(2, items[1].Points.Count);
            Assert.Equal(5, items[1].Points[0].X, 3);
            Assert.Equal(6, items[1].Points[1].X, 3);
        });
    }

    [Fact]
    public void Build_Handle_TopLevelEntities_MatchDxfEntityHandles()
    {
        // T4 contract extension: Handle is the source entity's DXF handle as the
        // repo-wide decimal string (e.Handle.ToString(), same convention as the
        // audit/semantic TargetHandle strings).
        WithSession(Mixed, s =>
        {
            var items = RenderModelBuilder.Build(s);
            var entities = s.Doc.Entities.ToList();
            // Mixed: line, circle, arc, lwpolyline, text are 1:1 with items[0..4].
            for (int i = 0; i < 5; i++)
                Assert.Equal(entities[i].Handle.ToString(), items[i].Handle);
        });
    }

    [Fact]
    public void Build_Handle_InsertChildren_ParentHandlePlusIndex_Unique()
    {
        // Two inserts of the same 2-line block -> 4 items. Children carry the
        // parent Insert's handle + ":childIndex" so handles stay unique even
        // though the block entities are shared.
        WithSession(doc =>
        {
            var block = new BlockRecord("B2");
            block.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
            block.Entities.Add(new Line { StartPoint = new XYZ(0, 1, 0), EndPoint = new XYZ(1, 1, 0) });
            doc.BlockRecords.Add(block);
            doc.Entities.Add(new Insert(block) { InsertPoint = new XYZ(0, 0, 0), XScale = 1, YScale = 1, ZScale = 1 });
            doc.Entities.Add(new Insert(block) { InsertPoint = new XYZ(10, 0, 0), XScale = 1, YScale = 1, ZScale = 1 });
        }, s =>
        {
            var items = RenderModelBuilder.Build(s);
            Assert.Equal(4, items.Count);
            var inserts = s.Doc.Entities.OfType<Insert>().ToList();
            string h0 = inserts[0].Handle.ToString(), h1 = inserts[1].Handle.ToString();
            Assert.Equal($"{h0}:0", items[0].Handle);
            Assert.Equal($"{h0}:1", items[1].Handle);
            Assert.Equal($"{h1}:0", items[2].Handle);
            Assert.Equal($"{h1}:1", items[3].Handle);
            Assert.Equal(4, items.Select(i => i.Handle).Distinct().Count());
        });
    }

    [Fact]
    public void Build_Handle_NestedInsert_ChainedIndicesUnique()
    {
        // Top Insert(NEST) -> Insert(SYM) -> line: handle chains the child
        // indices "{top}:{i}:{j}" so nested expansions stay unique.
        WithSession(doc =>
        {
            AddSymBlock(doc);
            var nest = new BlockRecord("NEST");
            nest.Entities.Add(new Insert(doc.BlockRecords["SYM"]) { InsertPoint = new XYZ(5, 0, 0), XScale = 1, YScale = 1, ZScale = 1 });
            doc.BlockRecords.Add(nest);
            doc.Entities.Add(new Insert(nest) { InsertPoint = new XYZ(0, 0, 0), XScale = 1, YScale = 1, ZScale = 1 });
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            string top = s.Doc.Entities.Single().Handle.ToString();
            Assert.Equal($"{top}:0:0", item.Handle);
        });
    }

    [Fact]
    public void Bounds_MixedFixture_IncludesCircleAndArcExtents()
    {
        WithSession(Mixed, s =>
        {
            var (minX, minY, maxX, maxY) = RenderModelBuilder.Bounds(RenderModelBuilder.Build(s));
            // arc center (1,2) r4 -> conservative box x[-3,5] y[-2,6];
            // expanded insert line reaches (102,198)/(98,202).
            Assert.Equal(-3, minX, 3);
            Assert.Equal(-2, minY, 3);
            Assert.Equal(102, maxX, 3);
            Assert.Equal(202, maxY, 3);
        });
    }

    [Fact]
    public void Bounds_Empty_UnitFallback()
    {
        Assert.Equal((0.0, 0.0, 1.0, 1.0), RenderModelBuilder.Bounds(Array.Empty<RenderItem>()));
        WithSession(_ => { }, s =>
        {
            var items = RenderModelBuilder.Build(s);
            Assert.Empty(items);
            Assert.Equal((0.0, 0.0, 1.0, 1.0), RenderModelBuilder.Bounds(items));
        });
    }

    [Fact]
    public void Bounds_CircleOnly_ExtentNotRadiusPoint()
    {
        // Circle Points[1]=(radius,0) is metadata, NOT a coordinate: bounds must
        // be center +/- radius, not the raw point list hull.
        var items = new[]
        {
            new RenderItem(RenderKind.Circle, new (double, double)[] { (10, 10), (2, 0) }, "0", 0xFFFFFF, null, 0, 0, "C1")
        };
        Assert.Equal((8.0, 8.0, 12.0, 12.0), RenderModelBuilder.Bounds(items));
    }

    // ---- 计划4 视图延迟项 Task 1：OCS 任意轴变换（镜像/倾斜法向渲染） ----
    // 夹具沿用既有 WithSession/DxfFixture 模式：经真实 DXF 写/读往返，
    // 验证 Normal/Center/顶点/插入点/旋转均能在 DxfWriter/DxfReader 下存活。

    [Fact]
    public void Circle_MirroredNormal_TessellatesMirroredPolyline()
    {
        // Normal=(0,0,-1) → OCS x 轴镜像：圆心 (5,5) 半径 3 → WCS 圆心 (-5,5)
        WithSession(doc =>
        {
            doc.Entities.Add(new Circle { Center = new XYZ(5, 5, 0), Radius = 3, Normal = new XYZ(0, 0, -1) });
        }, s =>
        {
            var items = RenderModelBuilder.Build(s);
            var item = Assert.Single(items);
            Assert.Equal(RenderKind.Polyline, item.Kind); // 非默认法向→tessellation（真椭圆投影的诚实近似）
            Assert.True(item.Points.Count >= 72);
            Assert.True(item.Closed); // 整圆经 Closed 标志闭合（画布 EndFigure 连回首点，无 5° 弦缺口）
            double cx = item.Points.Average(p => p.X);
            double cy = item.Points.Average(p => p.Y);
            Assert.Equal(-5, cx, 3);
            Assert.Equal(5, cy, 3);
            Assert.Equal(3, item.Points.Max(p => Math.Abs(p.X - cx)), 2);
        });
    }

    [Fact]
    public void Circle_DefaultNormal_StillExactCircle()
    {
        WithSession(doc =>
        {
            doc.Entities.Add(new Circle { Center = new XYZ(5, 5, 0), Radius = 3 });
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(RenderKind.Circle, item.Kind); // 行为保持
        });
    }

    [Fact]
    public void LwPolyline_MirroredNormal_VerticesMirrored()
    {
        WithSession(doc =>
        {
            var lw = new LwPolyline { Normal = new XYZ(0, 0, -1) };
            lw.Vertices.Add(new LwPolyline.Vertex(new XY(1, 2)));
            lw.Vertices.Add(new LwPolyline.Vertex(new XY(3, 4)));
            doc.Entities.Add(lw);
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal((-1.0, 2.0), item.Points[0]);
            Assert.Equal((-3.0, 4.0), item.Points[1]);
        });
    }

    [Fact]
    public void Text_MirroredNormal_InsertionMirroredRotationProjected()
    {
        WithSession(doc =>
        {
            doc.Entities.Add(new TextEntity
            {
                InsertPoint = new XYZ(2, 3, 0), Value = "镜像", Height = 5,
                Rotation = Math.PI / 2, Normal = new XYZ(0, 0, -1)
            });
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal((-2.0, 3.0), item.Points[0]);
            // OCS 内 90° 方向 (0,1) → 镜像后 (0,1) → WCS 角仍 90°
            Assert.Equal(90, item.RotationDeg, 3);
        });
    }

    [Fact]
    public void Arc_MirroredNormalInsideRotatedInsert_RotationAppliedOnce()
    {
        // 块内弧（OCS 0°→90°，镜像法向）+ Insert 旋转 90°：OCS 点 (cosθ,sinθ)
        // 镜像 → (-cosθ,sinθ)，再经 insert 仿射 R90 → (-sinθ,-cosθ)。
        // 正确 WCS 端点 (0,-1)→(-1,0)。tessellation 起始角若预加 rotationDeg
        // 会二次旋转 → (-1,0)→(0,1)，必须不发生（旋转已由 t.Apply 施加）。
        WithSession(doc =>
        {
            var block = new BlockRecord("ARCM");
            block.Entities.Add(new Arc(new XYZ(0, 0, 0), 1, 0, Math.PI / 2) { Normal = new XYZ(0, 0, -1) });
            doc.BlockRecords.Add(block);
            doc.Entities.Add(new Insert(block) { InsertPoint = new XYZ(0, 0, 0), XScale = 1, YScale = 1, ZScale = 1, Rotation = Math.PI / 2 });
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(RenderKind.Polyline, item.Kind);
            Assert.Equal(73, item.Points.Count); // 弧含末端点：72 段 + 1
            Assert.False(item.Closed); // 非整圆弧保持开放
            Assert.Equal(0, item.Points[0].X, 3);
            Assert.Equal(-1, item.Points[0].Y, 3);
            Assert.Equal(-1, item.Points[^1].X, 3);
            Assert.Equal(0, item.Points[^1].Y, 3);
        });
    }

    [Fact]
    public void Insert_MirroredNormalWithRotation_InsertionPointMirrored()
    {
        // DXF INSERT 插入点为 OCS 坐标（controller 探针核定：InsertPoint=(5,5,0)+
        // Normal=(0,0,-1) DXF 往返保持原值，ACadSharp 不转换）→ canonical 变换
        // M·T(ip)·R·S：先块内 R·S，再平移到 OCS 插入点，最后整体经 OCS 映射。
        // 块含线 (0,0)→(1,0)，Insert ip=(5,5,0)、Normal=(0,0,-1)、Rotation=π/2：
        // start = M·ip = (-5,5)；end = M·(R90·(1,0)+ip) = M·(5,6) = (-5,6)。
        // 错误序 T(ip)·R·S·M 会得 (5,5)→(5,4)：位置未镜像 + 内容转向错误。
        WithSession(doc =>
        {
            var block = new BlockRecord("MIRINS");
            block.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
            doc.BlockRecords.Add(block);
            doc.Entities.Add(new Insert(block)
            {
                InsertPoint = new XYZ(5, 5, 0),
                XScale = 1,
                YScale = 1,
                ZScale = 1,
                Rotation = Math.PI / 2,
                Normal = new XYZ(0, 0, -1)
            });
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(RenderKind.Line, item.Kind);
            Assert.Equal(-5, item.Points[0].X, 6);
            Assert.Equal(5, item.Points[0].Y, 6);
            Assert.Equal(-5, item.Points[1].X, 6);
            Assert.Equal(6, item.Points[1].Y, 6);
        });
    }

    // ---- 合并前 ISTQB I5：倾斜/退化法向代表钉住（近似口径钉住，非精确数学） ----
    // 既有测试仅覆盖镜像 (0,0,-1)+默认 (0,0,1)；此处补倾斜 (1,0,1)/√2 与退化 (0,0,0)
    // 代表，钉住当前披露口径（spec §12：倾斜法向 tessellation 投影近似）——
    // 若未来改为精确椭圆数学或提取 Core 共享实现（I1 deferred），这些数值断言须同步审读。

    [Fact]
    public void Circle_TiltedNormal_TessellatesEllipseProjectionApproximation()
    {
        // N=(1,0,1)/√2（绕 Y 轴倾斜 45°）：任意轴算法 Ax=Wz×N 归一=(0,1,0)，
        // Ay=N×Ax 归一=(-1/√2,0,1/√2) → OCS(x,y) 投影 WCS XY=(-y/√2, x)（丢弃 WCS Z）。
        // 圆心 (5,5) r=3 → 投影椭圆中心 (-5/√2,5)、X 半轴 3/√2≈2.1213、Y 半轴 3，
        // 72 段 tessellation 多边形近似（近似口径钉住，非精确椭圆数学）。
        WithSession(doc =>
        {
            doc.Entities.Add(new Circle { Center = new XYZ(5, 5, 0), Radius = 3, Normal = new XYZ(1, 0, 1) });
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(RenderKind.Polyline, item.Kind); // 非默认法向→tessellation
            Assert.Equal(72, item.Points.Count); // 整圆 72 采样、不重复首点
            Assert.True(item.Closed);
            double cx = item.Points.Average(p => p.X);
            double cy = item.Points.Average(p => p.Y);
            Assert.Equal(-5 / Math.Sqrt(2), cx, 3);
            Assert.Equal(5, cy, 3);
            // 像素探针口径（镜像既有测试）：θ=0/90/180/270 均被 5° 步长采样 → 最大偏移=半轴。
            Assert.Equal(3 / Math.Sqrt(2), item.Points.Max(p => Math.Abs(p.X - cx)), 3);
            Assert.Equal(3, item.Points.Max(p => Math.Abs(p.Y - cy)), 3);
            // 首点 θ=0：OCS(8,5) → WCS XY=(-5/√2, 8)。
            Assert.Equal(-5 / Math.Sqrt(2), item.Points[0].X, 3);
            Assert.Equal(8, item.Points[0].Y, 3);
        });
    }

    [Fact]
    public void Circle_ZeroNormal_NormalizeFallsBackToDefaultExactCircle()
    {
        // 退化法向 (0,0,0)：Normalize len<1e-12 → 回落 (0,0,1)（默认法向快路径）
        // → 精确 Circle 元数据（非 tessellation）。OcsMapper 侧回落口径钉住
        // （与 Data 侧 OcsDelta 回落双侧同款）。探针核定：ACadSharp DxfWriter 对
        // 零法向圆整体不落盘（DXF 无 CIRCLE）——故经内存实体钉住 Normalize 防御路径
        // （内存构造/编辑管线仍可达），不走 DXF 往返。
        WithSession(_ => { }, s =>
        {
            s.Doc.Entities.Add(new Circle { Center = new XYZ(5, 5, 0), Radius = 3, Normal = new XYZ(0, 0, 0) });
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(RenderKind.Circle, item.Kind);
            Assert.Equal((5.0, 5.0), item.Points[0]);
            Assert.Equal(3, item.Points[1].X, 6); // (radius,0) 元数据
        });
    }

    // ---- 计划4 视图延迟项 Task 2：Dimension 匿名块展开 + Hatch 边界/实心填充 ----
    // 夹具沿用既有 WithSession/DxfFixture 模式：经真实 DXF 写/读往返。探针核定：
    // Dimension.Block 可设且往返保留匿名块（*Dnn，AssignDocument 重命名为 *D{handle}）；
    // DxfWriter 默认配置不重生成标注几何（UpdateDimensionsInModel/InBlocks 默认 false，
    // 块内厂商绘制的图元原样保留）；Hatch.BoundaryPath.GetPoints(16) 弧段插值。

    /// <summary>
    /// 辅助：4 条 Line 边构造矩形边界路径（探针核定 new Hatch.BoundaryPath.Line(new Line{...})
    /// 边构造 + new Hatch.BoundaryPath(edges) 路径构造）。
    /// </summary>
    private static Hatch.BoundaryPath SquarePath(double x0, double y0, double x1, double y1)
    {
        return new Hatch.BoundaryPath(new Hatch.BoundaryPath.Edge[]
        {
            new Hatch.BoundaryPath.Line(new Line { StartPoint = new XYZ(x0, y0, 0), EndPoint = new XYZ(x1, y0, 0) }),
            new Hatch.BoundaryPath.Line(new Line { StartPoint = new XYZ(x1, y0, 0), EndPoint = new XYZ(x1, y1, 0) }),
            new Hatch.BoundaryPath.Line(new Line { StartPoint = new XYZ(x1, y1, 0), EndPoint = new XYZ(x0, y1, 0) }),
            new Hatch.BoundaryPath.Line(new Line { StartPoint = new XYZ(x0, y1, 0), EndPoint = new XYZ(x0, y0, 0) }),
        });
    }

    [Fact]
    public void Dimension_WithAnonymousBlock_ExpandsBlockEntities()
    {
        WithSession(doc =>
        {
            var blk = new BlockRecord("*D1");
            blk.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
            blk.Entities.Add(new TextEntity { InsertPoint = new XYZ(5, 2, 0), Value = "10", Height = 2.5 });
            doc.BlockRecords.Add(blk);
            doc.Entities.Add(new DimensionLinear { Block = blk, DefinitionPoint = new XYZ(0, 0, 0), InsertionPoint = new XYZ(5, 5, 0) });
        }, s =>
        {
            var items = RenderModelBuilder.Build(s);
            Assert.Equal(2, items.Count);
            Assert.Contains(items, i => i.Kind == RenderKind.Line);
            Assert.Contains(items, i => i.Kind == RenderKind.Text && i.Text == "10");
            // 子图元句柄后缀口径同 Insert："{dimHandle}:{childIndex}"（取加载后的真实句柄）。
            string dimHandle = s.Doc.Entities.OfType<DimensionLinear>().Single().Handle.ToString();
            Assert.All(items, i => Assert.StartsWith(dimHandle, i.Handle));
        });
    }

    [Fact]
    public void Dimension_NullBlock_SkippedAndCounted()
    {
        WithSession(doc => doc.Entities.Add(new DimensionLinear()), s =>
        {
            var items = RenderModelBuilder.Build(s, out int skipped);
            Assert.Empty(items);
            Assert.Equal(1, skipped); // 诚实计数，不假装已渲染
        });
    }

    [Fact]
    public void Dimension_NestedChain_WithinLimit_Expands()
    {
        // 顶层 Dimension(depth 0) -> 块内 Dimension(depth 1) -> Line(depth 2)：
        // 链深恰在 MaxInsertDepth=2 限内，全部展开（钉住守卫不过度拦截）。
        WithSession(doc =>
        {
            var b2 = new BlockRecord("*D2");
            b2.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
            doc.BlockRecords.Add(b2);
            var b1 = new BlockRecord("*D1");
            b1.Entities.Add(new DimensionLinear { Block = b2 });
            doc.BlockRecords.Add(b1);
            doc.Entities.Add(new DimensionLinear { Block = b1 });
        }, s =>
        {
            var line = Assert.Single(RenderModelBuilder.Build(s, out int skipped));
            Assert.Equal(0, skipped);
            Assert.Equal(RenderKind.Line, line.Kind);
        });
    }

    [Fact]
    public void Dimension_NestedChain_DepthGuardStopsBeyondLimit()
    {
        // 顶层 Dimension(depth 0) -> 块内 Dimension(depth 1) -> 块内 Dimension(depth 2)：
        // 第三层 Dimension 与 Insert 深度守卫对齐——不展开、诚实 skip+计数，
        // 最内层 Line 不可见（守卫缺失时会被展开，此断言 RED）。
        WithSession(doc =>
        {
            var b3 = new BlockRecord("*D3");
            b3.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
            doc.BlockRecords.Add(b3);
            var b2 = new BlockRecord("*D2");
            b2.Entities.Add(new DimensionLinear { Block = b3 });
            doc.BlockRecords.Add(b2);
            var b1 = new BlockRecord("*D1");
            b1.Entities.Add(new DimensionLinear { Block = b2 });
            doc.BlockRecords.Add(b1);
            doc.Entities.Add(new DimensionLinear { Block = b1 });
        }, s =>
        {
            var items = RenderModelBuilder.Build(s, out int skipped);
            Assert.Empty(items);
            Assert.Equal(1, skipped); // 超深 Dimension 诚实计数，不假装已渲染
        });
    }

    [Fact]
    public void Dimension_SelfReferentialBlock_DepthGuardPreventsInfiniteRecursion()
    {
        // 病态 DXF：块内 Dimension 回指自身所在块（自指环）。无守卫时无限递归
        // → StackOverflow（进程崩溃不可捕获）；守卫在 depth 2 截断 → skip+计数。
        WithSession(doc =>
        {
            var blk = new BlockRecord("*D1");
            blk.Entities.Add(new DimensionLinear { Block = blk });
            doc.BlockRecords.Add(blk);
            doc.Entities.Add(new DimensionLinear { Block = blk });
        }, s =>
        {
            var items = RenderModelBuilder.Build(s, out int skipped);
            Assert.Empty(items);
            Assert.Equal(1, skipped);
        });
    }

    [Fact]
    public void Hatch_SolidSquare_ProducesFilledHatchItem()
    {
        WithSession(doc =>
        {
            var h = new Hatch { IsSolid = true };
            h.Paths.Add(SquarePath(0, 0, 10, 10));
            doc.Entities.Add(h);
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(RenderKind.Hatch, item.Kind);
            Assert.True(item.Fill);
            // 方形 4 顶点；GetPoints 每边输出起点+终点（相邻顶点重复，探针实测
            // DXF 往返后方形单路径 8 点）——按实际输出钉住精确点数。
            Assert.Equal(8, item.Points.Count(p => !double.IsNaN(p.X)));
        });
    }

    [Fact]
    public void Hatch_TwoPaths_NaNSeparated()
    {
        WithSession(doc =>
        {
            var h = new Hatch { IsSolid = true };
            h.Paths.Add(SquarePath(0, 0, 10, 10));
            h.Paths.Add(SquarePath(3, 3, 7, 7)); // 岛
            doc.Entities.Add(h);
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Contains(item.Points, p => double.IsNaN(p.X)); // 路径分隔符
        });
    }

    [Fact]
    public void Hatch_MirroredNormal_PointsMirrored()
    {
        WithSession(doc =>
        {
            var h = new Hatch { IsSolid = true, Normal = new XYZ(0, 0, -1) };
            h.Paths.Add(SquarePath(1, 1, 3, 3));
            doc.Entities.Add(h);
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.All(item.Points.Where(p => !double.IsNaN(p.X)), p => Assert.True(p.X < 0));
        });
    }

    [Fact]
    public void Bounds_HatchNaNSeparators_Skipped()
    {
        // Hatch Points 的 (NaN,NaN) 路径分隔符不是坐标：Bounds 必须跳过，
        // 包围盒只由真实顶点决定（NaN 比较恒 false，守卫前后行为一致——钉住约定）。
        var items = new[]
        {
            new RenderItem(RenderKind.Hatch, new (double, double)[]
            {
                (0, 0), (10, 0), (10, 10), (0, 10),
                (double.NaN, double.NaN),
                (3, 3), (7, 3), (7, 7), (3, 7)
            }, "0", 0xFFFFFF, null, 0, 0, "H1", Fill: true)
        };
        Assert.Equal((0.0, 0.0, 10.0, 10.0), RenderModelBuilder.Bounds(items));
    }

    // ---- Task 6（Task5 移交①）：Bounds 必须忽略一切非有限坐标（NaN ±Inf），±Inf 不得进幅面 ----

    [Fact]
    public void Bounds_PlusMinusInfinityCoordinates_Ignored()
    {
        // Task5 对抗发现（移交 Task6 生产修复）：旧实现只挡 NaN，±Infinity 直通 Expand
        // → 幅面被 (±Inf,±Inf) 支配 → Fit/WorldViewport 退化（scale≈0，交互全废）。
        // 修复口径：任一分量非有限的点整体不参与幅面累加（与 Hatch 分隔符跳过同法）。
        var items = new[]
        {
            new RenderItem(RenderKind.Line, new (double, double)[] { (0, 0), (10, 10) }, "0", 0xFFFFFF, null, 0, 0, "L1"),
            new RenderItem(RenderKind.Polyline, new (double, double)[]
            {
                (double.PositiveInfinity, 0), (0, double.NegativeInfinity), (5, double.NaN), (double.NaN, 5),
            }, "0", 0xFFFFFF, null, 0, 0, "P1"),
            // Circle 元数据位（Points[1].X=半径）为 Inf：圆心±半径全非有限 → 该圆不贡献幅面。
            new RenderItem(RenderKind.Circle, new (double, double)[] { (50, 50), (double.PositiveInfinity, 0) }, "0", 0xFFFFFF, null, 0, 0, "C1"),
        };
        Assert.Equal((0.0, 0.0, 10.0, 10.0), RenderModelBuilder.Bounds(items));
    }

    [Fact]
    public void Bounds_AllNonFinite_UnitFallbackConvention()
    {
        // 无任何有限坐标时的退化约定（与空列表同）：返回单位幅面 (0,0,1,1)——
        // 这是 Bounds 全文档既有的「空内容」约定（Bounds_Empty_UnitFallback 钉住），
        // 非有限-only 输入并入该约定，消费方（Fit/快照）按空图处理，不再拿到 ±Inf 矩形。
        var items = new[]
        {
            new RenderItem(RenderKind.Line, new (double, double)[] { (double.PositiveInfinity, 1e9), (double.NaN, double.NegativeInfinity) }, "0", 0xFFFFFF, null, 0, 0, "L1"),
            new RenderItem(RenderKind.Arc, new (double, double)[] { (double.NaN, double.NaN), (double.PositiveInfinity, 0), (90, 0) }, "0", 0xFFFFFF, null, 0, 0, "A1"),
        };
        Assert.Equal((0.0, 0.0, 1.0, 1.0), RenderModelBuilder.Bounds(items));
    }

    // ---- Task 6（Task5 移交②）：MaxInsertDepth=2 语义实义钉全（非 vacuous） ----

    [Fact]
    public void Build_TwoLevelNestingWithLeafGeometry_ExpandsToExactGeometryCount()
    {
        // 2 层嵌套（顶层 Insert → MID → LEAF，叶含真实几何）+ 多实例：
        // 深度 0/1 的 Insert 全部展开、叶几何逐实例物化；skipped 必须恰等于深度 2 处被截断的
        // Insert 数（TOP3 内插：depth2 → skip）。钉 MaxInsertDepth=2 的展开语义与计数口径。
        WithSession(doc =>
        {
            var leaf = new BlockRecord("LEAF");
            leaf.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 1, 0) });
            leaf.Entities.Add(new Circle { Center = new XYZ(2, 2, 0), Radius = 0.5 });
            doc.BlockRecords.Add(leaf); // 叶：每实例 2 图元

            var mid = new BlockRecord("MID");
            mid.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(3, 0, 0) }); // depth1 直接几何
            mid.Entities.Add(new Insert(leaf) { InsertPoint = XYZ.Zero, XScale = 1, YScale = 1, ZScale = 1 }); // depth1 → 展开
            doc.BlockRecords.Add(mid);

            var top3 = new BlockRecord("TOP3");
            top3.Entities.Add(new Insert(mid) { InsertPoint = XYZ.Zero, XScale = 1, YScale = 1, ZScale = 1 }); // depth2 → 截断
            doc.BlockRecords.Add(top3);

            for (int i = 0; i < 5; i++)
                doc.Entities.Add(new Insert(mid) { InsertPoint = new XYZ(i * 10, 0, 0), XScale = 1, YScale = 1, ZScale = 1 });
            doc.Entities.Add(new Insert(top3) { InsertPoint = new XYZ(100, 0, 0), XScale = 1, YScale = 1, ZScale = 1 });
        }, s =>
        {
            var items = RenderModelBuilder.Build(s, out int skipped);
            // 5 个顶层 MID(depth0)：各 1 条自身线 + LEAF@depth1 展开 2 几何 = 3 → 15；
            // TOP3@depth0 → MID@depth1：其线成图元(+1)，其 LEAF@depth2 命中守卫被截断。
            // 合计 items=16、skipped=1（恰为被截断的那个 Insert）。
            Assert.Equal(16, items.Count);
            Assert.Equal(1, skipped);
        });
    }

    [Fact]
    public void Build_FiveLevelChain_DepthGuardZeroItemsAllSkipped()
    {
        // 与 --adversarial deep-blocks 同构（5 层纯嵌套 × 顶层 10,000 实例，无叶几何可展时）：
        // 顶层 Insert(depth0)→LEVEL4@1→LEVEL3@2→截断。链上每实例恰 1 个 depth2 Insert 被跳过。
        // items==0 && skipped==10,000 把守卫阈值钉死——将来调 MaxInsertDepth 必红（有意变更须改断言）。
        var doc = new CadDocument();
        var leaf = new BlockRecord("LEAF");
        leaf.Entities.Add(new Line(new XYZ(0, 0, 0), new XYZ(1, 1, 0)));
        doc.BlockRecords.Add(leaf);
        BlockRecord current = leaf;
        for (int i = 1; i < 5; i++)
        {
            var parent = new BlockRecord("LEVEL" + i);
            parent.Entities.Add(new Insert(current) { InsertPoint = XYZ.Zero, XScale = 1, YScale = 1, ZScale = 1 });
            doc.BlockRecords.Add(parent);
            current = parent;
        }
        for (int i = 0; i < 10_000; i++)
            doc.Entities.Add(new Insert(current) { InsertPoint = new XYZ(i % 100, i / 100, 0), XScale = 1, YScale = 1, ZScale = 1 });
        string path = DxfFixture.WriteTempDxf(doc);
        try
        {
            var items = RenderModelBuilder.Build(DrawingSession.Load(path), out int skipped);
            Assert.Empty(items); // 5 层链在 depth2 截断，链上无 depth≤1 直接几何 → 0 图元（设计内防递归）
            Assert.Equal(10_000, skipped);
        }
        finally { File.Delete(path); }
    }

    // ---- Task 3（线型虚实 dash）：LineType 段 → DashPattern ----
    // 夹具经真实 DXF 往返（WithSession 先例）。探针核定 3.8.35：往返保留
    // LineType 名/段长/Shape/Text 标志、Entity.LineTypeScale、Layer.LineType；
    // 默认实体 LineType 名为 ByLayer（回退图层线型）。HasShapes/IsComplex 只读
    // （CS0200），且 IsComplex 语义为"含任意段"（纯划空线型亦 true）——复杂线型
    // 夹具以 IsShape=true 的 Shape 段构造（IsShape 公开可设，往返保留）。

    [Fact]
    public void Line_DashedLineType_ProducesDashPattern()
    {
        WithSession(doc =>
        {
            var lt = new LineType("DASHED");
            ((ICollection<LineType.Segment>)lt.Segments).Add(new LineType.Segment { Length = 5 });
            ((ICollection<LineType.Segment>)lt.Segments).Add(new LineType.Segment { Length = -2 });
            doc.LineTypes.Add(lt);
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(20, 0, 0), LineType = lt });
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.NotNull(item.DashPattern);
            Assert.Equal(new double[] { 5, 2 }, item.DashPattern!.ToArray()); // 绝对值，on/off 交替
        });
    }

    [Fact]
    public void Line_Continuous_NoDash()
    {
        WithSession(doc =>
        {
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(20, 0, 0) });
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Null(item.DashPattern);
        });
    }

    [Fact]
    public void Line_ByLayerLineType_ResolvesLayerDash()
    {
        WithSession(doc =>
        {
            var lt = new LineType("DASH2");
            ((ICollection<LineType.Segment>)lt.Segments).Add(new LineType.Segment { Length = 3 });
            ((ICollection<LineType.Segment>)lt.Segments).Add(new LineType.Segment { Length = -1 });
            doc.LineTypes.Add(lt);
            var layer = new Layer("DASHLAYER") { LineType = lt };
            doc.Layers.Add(layer);
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(20, 0, 0), Layer = layer });
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(new double[] { 3, 1 }, item.DashPattern!.ToArray());
        });
    }

    [Fact]
    public void Line_LineTypeScale_MultipliesPattern()
    {
        WithSession(doc =>
        {
            var lt = new LineType("DASH3");
            ((ICollection<LineType.Segment>)lt.Segments).Add(new LineType.Segment { Length = 4 });
            ((ICollection<LineType.Segment>)lt.Segments).Add(new LineType.Segment { Length = -2 });
            doc.LineTypes.Add(lt);
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(20, 0, 0), LineType = lt, LineTypeScale = 2 });
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(new double[] { 8, 4 }, item.DashPattern!.ToArray());
        });
    }

    [Fact]
    public void Line_ComplexLineType_SolidFallback()
    {
        WithSession(doc =>
        {
            var lt = new LineType("FENCELINE1");
            ((ICollection<LineType.Segment>)lt.Segments).Add(new LineType.Segment { Length = 5 });
            ((ICollection<LineType.Segment>)lt.Segments).Add(new LineType.Segment { Length = -2 });
            // 复杂线型（形/文字）→实线降级（shapes deferred，spec 注记见计划 Task 11）。
            // HasShapes 只读→以 Shape 段构造（探针核定 IsShape 公开可设且往返保留）。
            ((ICollection<LineType.Segment>)lt.Segments).Add(new LineType.Segment { Length = 0, IsShape = true, ShapeNumber = 1 });
            doc.LineTypes.Add(lt);
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(20, 0, 0), LineType = lt });
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Null(item.DashPattern);
        });
    }

    [Fact]
    public void Line_TextLineType_SolidFallback()
    {
        // 文字嵌入线型（如 GAS_LINE）同样诚实降级实线——HasShapes 对纯 Text 段
        // 为 false（探针核定），须按段 IsText 判定（shapes/text deferred）。
        WithSession(doc =>
        {
            var lt = new LineType("GAS_LINE");
            ((ICollection<LineType.Segment>)lt.Segments).Add(new LineType.Segment { Length = 5 });
            ((ICollection<LineType.Segment>)lt.Segments).Add(new LineType.Segment { Length = -2, IsText = true, Text = "GAS" });
            doc.LineTypes.Add(lt);
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(20, 0, 0), LineType = lt });
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Null(item.DashPattern);
        });
    }

    [Fact]
    public void Line_DashDotLineType_PointApproximated()
    {
        // 点段（Length=0）→ 0.1×scale 短划近似（注释说明的口径）；
        // DASHDOT 4 段 [5,-1,0,-1] → [5,1,0.1,1]。
        WithSession(doc =>
        {
            var lt = new LineType("DASHDOT");
            ((ICollection<LineType.Segment>)lt.Segments).Add(new LineType.Segment { Length = 5 });
            ((ICollection<LineType.Segment>)lt.Segments).Add(new LineType.Segment { Length = -1 });
            ((ICollection<LineType.Segment>)lt.Segments).Add(new LineType.Segment { Length = 0 });
            ((ICollection<LineType.Segment>)lt.Segments).Add(new LineType.Segment { Length = -1 });
            doc.LineTypes.Add(lt);
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(20, 0, 0), LineType = lt });
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(new double[] { 5, 1, 0.1, 1 }, item.DashPattern!.ToArray());
        });
    }

    [Fact]
    public void Line_OddSegmentCount_PadsLastSegment()
    {
        // 奇数段→补末段凑偶（Avalonia DashStyle 要求 on/off 对）：[5] → [5,5]。
        WithSession(doc =>
        {
            var lt = new LineType("ODD");
            ((ICollection<LineType.Segment>)lt.Segments).Add(new LineType.Segment { Length = 5 });
            doc.LineTypes.Add(lt);
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(20, 0, 0), LineType = lt });
        }, s =>
        {
            var item = Assert.Single(RenderModelBuilder.Build(s));
            Assert.Equal(new double[] { 5, 5 }, item.DashPattern!.ToArray());
        });
    }

    // ---- 视觉接线 T3（R6）：CropToFrameIntersect 几何 bounds 相交裁剪（加性，不改锚点语义）----

    [Fact]
    public void CropToFrameIntersect_CrossingLongWire_Kept_AnchorCropDrops()
    {
        // 长导线 (-100,400)-(2000,400) 穿越瓦片 (400,300)-(600,500)：锚点 (-100,400) 在瓦片外
        // → CropToFrame 整体缺失（vision 电缆可见性缺口）；Intersect 几何相交保留。
        var wire = new RenderItem(RenderKind.Line,
            new (double, double)[] { (-100, 400), (2000, 400) }, "E-WIRE", 0xFFFFFF, null, 0, 0, "W1");
        var items = new[] { wire };
        var rect = (MinX: 400.0, MinY: 300.0, MaxX: 600.0, MaxY: 500.0);
        Assert.Empty(RenderModelBuilder.CropToFrame(items, rect)); // 锚点语义对照（保持不变）
        Assert.Single(RenderModelBuilder.CropToFrameIntersect(items, rect)); // 相交保留
    }

    [Fact]
    public void CropToFrameIntersect_DisjointDropped_CircleUsesExtentNotAnchor()
    {
        // 远端圆 → 丢弃；圆心在瓦片外但半径伸入瓦片 → 保留
        //（Points[1] 是半径元数据非坐标，与 Bounds 同口径，不得当坐标 hull）。
        var far = new RenderItem(RenderKind.Circle,
            new (double, double)[] { (5000, 5000), (10, 0) }, "0", 0xFFFFFF, null, 0, 0, "C1");
        var crossing = new RenderItem(RenderKind.Circle,
            new (double, double)[] { (390, 400), (20, 0) }, "0", 0xFFFFFF, null, 0, 0, "C2");
        var rect = (MinX: 400.0, MinY: 300.0, MaxX: 600.0, MaxY: 500.0);
        var kept = RenderModelBuilder.CropToFrameIntersect(new[] { far, crossing }, rect);
        Assert.Single(kept);
        Assert.Equal("C2", kept[0].Handle);
    }

    // ---- 项2 F 基础（Task 1）：RenderItem 空间/来源可选字段默认值（位置构造兼容）----

    [Fact]
    public void RenderItem_NewOptionalFields_DefaultToModelSpaceIdentity()
    {
        var item = new RenderItem(RenderKind.Line, new[] { (0.0, 0.0), (1.0, 0.0) }, "0", 0xFFFFFF, null, 0, 0, "1A");
        Assert.Equal(RenderSpace.ModelSpace, item.Space);
        Assert.Null(item.SourceHandle);
        Assert.Null(item.BlockName);
        Assert.Null(item.ParentInsertChain);
        Assert.Null(item.AttributeTag);
        Assert.False(item.Locked);
    }

    // ---- 项2 F（Task 2）：Insert 属性文本入图 + 图元来源戳记 ----

    [Fact]
    public void Build_InsertWithAttribute_RendersAttributeText_WithSourceHandleAndTag()
    {
        string path = DxfFixture.CreateTempDxf(doc =>
        {
            var block = new BlockRecord("图框");
            block.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0) });
            doc.BlockRecords.Add(block);
            var ins = new Insert(block) { InsertPoint = new XYZ(10, 20, 0) };
            ins.Attributes.Add(new AttributeEntity
            {
                Tag = "图号", Value = "Z-E01", InsertPoint = new XYZ(5, 5, 0), Height = 2.5
            });
            doc.Entities.Add(ins);
        });
        try
        {
            var session = DrawingSession.Load(path);
            var items = RenderModelBuilder.Build(session);
            var attr = Assert.Single(items, i => i.AttributeTag == "图号");
            Assert.Equal(RenderKind.Text, attr.Kind);
            Assert.Equal("Z-E01", attr.Text);
            Assert.EndsWith(":attr:图号", attr.Handle);
            Assert.NotNull(attr.SourceHandle);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Build_InsertAttribute_UsesPlacedCoordinates_NotBlockLocal()
    {
        // DXF ATTRIB 的 10/11 组码是"已放置"坐标（INSERT 的 OCS 最终空间），不是块局部坐标：
        // 顶层 Insert 的仿射绝不能再施加一次（旧实现全实例偏移数百至数千单位的实证缺陷）。
        string path = DxfFixture.CreateTempDxf(doc =>
        {
            var block = new BlockRecord("B");
            block.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(10, 0, 0) });
            doc.BlockRecords.Add(block);
            var ins = new Insert(block)
            {
                InsertPoint = new XYZ(100, 200, 0), Rotation = Math.PI / 2,
                XScale = 1, YScale = 1
            };
            var attr = new AttributeEntity { Tag = "T", Value = "V" };
            attr.InsertPoint = new XYZ(150, 250, 0);
            attr.AlignmentPoint = new XYZ(150, 250, 0);
            ins.Attributes.Add(attr);
            doc.Entities.Add(ins);
            doc.Entities.Add(new TextEntity { InsertPoint = new XYZ(0, 0, 0), Value = "锚点", Height = 1 });
        });
        try
        {
            var items = RenderModelBuilder.Build(DrawingSession.Load(path));
            var attrItem = Assert.Single(items, i => i.AttributeTag == "T");
            Assert.Equal(150, attrItem.Points[0].X, 6);
            Assert.Equal(250, attrItem.Points[0].Y, 6);
            Assert.NotNull(attrItem.SourceHandle);
            Assert.EndsWith(":attr:T", attrItem.Handle);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Build_AttributeNonDefaultAlignment_UsesAlignmentPoint()
    {
        // 非默认对齐（真图标题栏多为居中）的语义锚点是 AlignmentPoint（组码 11），
        // 而非组码 10 的 InsertPoint。plain TextEntity 口径不变（仍用 InsertPoint）。
        string path = DxfFixture.CreateTempDxf(doc =>
        {
            var block = new BlockRecord("B2");
            doc.BlockRecords.Add(block);
            var ins = new Insert(block) { InsertPoint = new XYZ(0, 0, 0) };
            var attr = new AttributeEntity
            {
                Tag = "C", Value = "居中",
                HorizontalAlignment = TextHorizontalAlignment.Center,
                VerticalAlignment = TextVerticalAlignmentType.Middle
            };
            attr.InsertPoint = new XYZ(0, 0, 0);
            attr.AlignmentPoint = new XYZ(5, 5, 0);
            ins.Attributes.Add(attr);
            doc.Entities.Add(ins);
        });
        try
        {
            var items = RenderModelBuilder.Build(DrawingSession.Load(path));
            var attrItem = Assert.Single(items, i => i.AttributeTag == "C");
            Assert.Equal(5, attrItem.Points[0].X, 6);
            Assert.Equal(5, attrItem.Points[0].Y, 6);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Build_InsertChildren_StampedWithBlockNameAndInsertChain()
    {
        // 块子图元来源戳记：BlockName=最内层块名，ParentInsertChain=Insert 句柄链（外→内），
        // SourceHandle=块内实体自身句柄（不带子索引后缀）；顶层实体 SourceHandle 回落自身 Handle。
        WithSession(doc =>
        {
            AddSymBlock(doc);
            var nest = new BlockRecord("NEST");
            nest.Entities.Add(new Insert(doc.BlockRecords["SYM"]) { InsertPoint = new XYZ(5, 0, 0), XScale = 1, YScale = 1, ZScale = 1 });
            doc.BlockRecords.Add(nest);
            doc.Entities.Add(new Insert(nest) { InsertPoint = new XYZ(0, 0, 0), XScale = 1, YScale = 1, ZScale = 1 });
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
        }, s =>
        {
            var items = RenderModelBuilder.Build(s);
            Assert.Equal(2, items.Count);

            RenderItem top = items[1];
            Assert.Equal(top.Handle, top.SourceHandle); // 顶层回落自身句柄
            Assert.Null(top.BlockName);
            Assert.Null(top.ParentInsertChain);

            RenderItem child = items[0];
            Assert.Equal("SYM", child.BlockName); // 最内层块名（非 NEST）
            var topIns = s.Doc.Entities.OfType<Insert>().Single();
            var nestIns = topIns.Block.Entities.OfType<Insert>().Single();
            Assert.Equal(new[] { topIns.Handle.ToString(), nestIns.Handle.ToString() },
                child.ParentInsertChain!.ToArray());
            Assert.DoesNotContain(":", child.SourceHandle); // 来源句柄不含子索引后缀
            Assert.Equal(nestIns.Block.Entities.OfType<Line>().Single().Handle.ToString(), child.SourceHandle);
        });
    }
}
