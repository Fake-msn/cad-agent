using ACadSharp;
using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.Tests;
using CadAgent.Data.Tarch;
using CadAgent.View.Editing;
using CadAgent.View.Rendering;

namespace CadAgent.View.Tests;

public class TchRenderItemsTests
{
    [Fact]
    public void Build_WallInjectedAsLockedPolyline_BlockScopedSkipped()
    {
        var overlay = new TchOverlay(
            new[]
            {
                new TchGeomRecord("29E", "TCH_WALL", "WALL", null,
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 5.0) }, false) }),
                new TchGeomRecord("B2", "TCH_WALL", "WALL", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0) }, false) }),
            },
            Array.Empty<TarchDecodedRecord>());

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        RenderItem wall = Assert.Single(items);
        Assert.Equal(RenderKind.Polyline, wall.Kind);
        Assert.Equal("tch:29E:0", wall.Handle);
        Assert.Equal("WALL", wall.Layer);
        Assert.True(wall.Locked);
        Assert.False(wall.Closed);
        Assert.Equal(3, wall.Points.Count);
    }

    [Fact]
    public void Build_OpeningInjectedAsLockedClosedPolyline_BlockScopedSkipped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Openings = new[]
            {
                new TchGeomRecord("286", "TCH_OPENING", "WINDOW", null,
                    new[]
                    {
                        new TchGeomPolyline(new[]
                        {
                            (102323.857, 290007.94), (102323.857, 290107.94),
                            (99623.857, 290107.94), (99623.857, 290007.94),
                        }, true),
                        new TchGeomPolyline(new[] { (0.0, 0.0) }, true), // <2 点跳过
                    }),
                new TchGeomRecord("288", "TCH_OPENING", "WINDOW", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0), (10.0, 0.0), (5.0, -5.0) }, true) }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        RenderItem opening = Assert.Single(items);
        Assert.Equal(RenderKind.Polyline, opening.Kind);
        Assert.Equal("tch:286:0", opening.Handle);
        Assert.Equal("WINDOW", opening.Layer);
        Assert.True(opening.Locked);
        Assert.True(opening.Closed);
        Assert.Equal(4, opening.Points.Count);
        Assert.Equal((102323.857, 290007.94), opening.Points[0]);
        Assert.Equal((99623.857, 290007.94), opening.Points[3]);
    }

    [Fact]
    public void Build_ColumnInjectedAsLockedClosedPolyline_BlockScopedAndShortSkipped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Columns = new[]
            {
                new TchGeomRecord("1169", "TCH_COLUMN", "COLUMN", null,
                    new[]
                    {
                        new TchGeomPolyline(new[]
                        {
                            (-43131.688, 71307.94), (-42431.688, 71307.94),
                            (-42431.688, 72007.94), (-43131.688, 72007.94),
                        }, true),
                        new TchGeomPolyline(new[] { (0.0, 0.0) }, true), // <2 点跳过
                    }),
                new TchGeomRecord("160D", "TCH_COLUMN", "COLUMN", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0), (10.0, 0.0), (5.0, -5.0) }, true) }),
                new TchGeomRecord("A1", "TCH_COLUMN", "COLUMN", "paper",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0) }, true) }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        RenderItem column = Assert.Single(items);
        Assert.Equal(RenderKind.Polyline, column.Kind);
        Assert.Equal("tch:1169:0", column.Handle);
        Assert.Equal("COLUMN", column.Layer);
        Assert.True(column.Locked);
        Assert.True(column.Closed);
        Assert.Equal(4, column.Points.Count);
        Assert.Equal((-43131.688, 71307.94), column.Points[0]);
        Assert.Equal((-43131.688, 72007.94), column.Points[3]);
    }

    [Fact]
    public void Build_CurtainWallInjectedAsLockedOpenPolyline_BlockScopedAndShortSkipped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            CurtainWalls = new[]
            {
                new TchGeomRecord("1299", "TCH_CURTAIN_WALL", "WALL", null,
                    new[]
                    {
                        new TchGeomPolyline(new[]
                        {
                            (-49431.688, 62314.845), (-49400.0, 62280.0), (-49231.688, 62307.94),
                        }, false),
                        new TchGeomPolyline(new[] { (0.0, 0.0) }, false), // <2 点跳过
                    }),
                new TchGeomRecord("23B", "TCH_CURTAIN_WALL", "WALL", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0) }, false) }),
                new TchGeomRecord("284", "TCH_CURTAIN_WALL", "WALL", "paper",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0) }, false) }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        RenderItem curtain = Assert.Single(items);
        Assert.Equal(RenderKind.Polyline, curtain.Kind);
        Assert.Equal("tch:1299:0", curtain.Handle);
        Assert.Equal("WALL", curtain.Layer);
        Assert.True(curtain.Locked);
        Assert.False(curtain.Closed);
        Assert.Equal(3, curtain.Points.Count);
        Assert.Equal((-49431.688, 62314.845), curtain.Points[0]);
        Assert.Equal((-49231.688, 62307.94), curtain.Points[2]);
    }

    [Fact]
    public void Build_LineStairInjectedAsLockedOpenPolylines_BlockScopedAndShortSkipped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            LineStairs = new[]
            {
                new TchGeomRecord("2D08", "TCH_LINESTAIR", "STAIR", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (0.0, 0.0), (0.0, 2340.0) }, false),
                        new TchGeomPolyline(new[] { (0.0, 0.0), (1300.0, 0.0) }, false),
                        new TchGeomPolyline(new[] { (0.0, 0.0) }, false), // <2 点跳过
                    }),
                new TchGeomRecord("2D09", "TCH_LINESTAIR", "STAIR", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0) }, false) }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(2, items.Count);
        Assert.Equal("tch:2D08:0", items[0].Handle);
        Assert.Equal("tch:2D08:1", items[1].Handle);
        Assert.All(items, i =>
        {
            Assert.Equal(RenderKind.Polyline, i.Kind);
            Assert.Equal("STAIR", i.Layer);
            Assert.False(i.Closed);
            Assert.True(i.Locked);
        });
        Assert.Equal((0.0, 2340.0), items[0].Points[1]);
        Assert.Equal((1300.0, 0.0), items[1].Points[1]);
    }

    [Fact]
    public void Build_SlabInjectedAsLockedClosedPolylines_BlockScopedAndShortSkipped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Slabs = new[]
            {
                new TchGeomRecord("52BA", "TCH_SLAB", "SLAB", null,
                    new[]
                    {
                        new TchGeomPolyline(new[]
                        {
                            (17405.42, 602900.0), (15905.42, 602900.0), (15905.42, 600000.0), (17405.42, 600000.0),
                        }, true),
                        new TchGeomPolyline(new[] { (17000.0, 601000.0), (16500.0, 601000.0), (16500.0, 601500.0) }, true),
                        new TchGeomPolyline(new[] { (0.0, 0.0) }, true), // <2 点跳过
                    }),
                new TchGeomRecord("52D0", "TCH_SLAB", "SLAB", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 0.0), (5.0, 5.0) }, true) }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(2, items.Count);
        Assert.Equal("tch:52BA:0", items[0].Handle);
        Assert.Equal("tch:52BA:1", items[1].Handle);
        Assert.All(items, i =>
        {
            Assert.Equal(RenderKind.Polyline, i.Kind);
            Assert.Equal("SLAB", i.Layer);
            Assert.True(i.Closed);
            Assert.True(i.Locked);
        });
        Assert.Equal(4, items[0].Points.Count);
        Assert.Equal((17405.42, 602900.0), items[0].Points[0]);
        Assert.Equal(3, items[1].Points.Count);
    }

    [Fact]
    public void Build_RuptureInjectedAsLockedOpenPolylines_BlockScopedAndShortSkipped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Ruptures = new[]
            {
                new TchGeomRecord("1106", "TCH_RUPTURE", "RUPTURE", null,
                    new[]
                    {
                        new TchGeomPolyline(new[]
                        {
                            (131323.17, 19988.67), (137897.74, 19988.67), (137935.96, 20093.67),
                        }, false),
                        new TchGeomPolyline(new[] { (144584.81, 19988.67), (145000.0, 19988.67) }, false),
                        new TchGeomPolyline(new[] { (145000.0, 19988.67) }, false), // <2 点跳过
                    }),
                new TchGeomRecord("148C", "TCH_RUPTURE", "RUPTURE", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0) }, false) }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(2, items.Count);
        Assert.Equal("tch:1106:0", items[0].Handle);
        Assert.Equal("tch:1106:1", items[1].Handle);
        Assert.All(items, i =>
        {
            Assert.Equal(RenderKind.Polyline, i.Kind);
            Assert.Equal("RUPTURE", i.Layer);
            Assert.False(i.Closed);
            Assert.True(i.Locked);
        });
        Assert.Equal(3, items[0].Points.Count);
        Assert.Equal((131323.17, 19988.67), items[0].Points[0]);
        Assert.Equal((137935.96, 20093.67), items[0].Points[2]);
    }

    [Fact]
    public void Build_DimSegmentsAndLabels_InjectedLocked()
    {
        var run = new TchDimensionRunView(0, 0, 0, 0, 50.0, null,
            new[] { 100.0, 200.0 }, new[] { "100", "200" }, null);
        var rec = new TarchDecodedRecord("318D", "TCH_DIMENSION2", TarchEntityKind.Dimension, "PUB_DIM", null,
            Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(),
            "none", 10, Array.Empty<string>(), run);
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), new[] { rec });

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        List<RenderItem> lines = items.Where(i => i.Kind == RenderKind.Line).ToList();
        List<RenderItem> texts = items.Where(i => i.Kind == RenderKind.Text).ToList();
        Assert.Equal(2, lines.Count);
        Assert.Equal(2, texts.Count);
        Assert.All(lines, l => Assert.True(l.Locked));
        Assert.Contains(lines, l => l.Handle == "tch:318D:0");
        Assert.All(texts, t => Assert.True(t.Locked));
        Assert.Contains(texts, t => t.Text == "100" && t.TextHeight == 150.0 && t.Handle == "tch:318D:0:t");
        Assert.Contains(texts, t => t.Text == "200" && t.Handle == "tch:318D:1:t");
    }

    [Fact]
    public void Build_TextRecords_InjectedLocked_EmptyAndBlockScopedSkipped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("E1", "TCH_TEXT", "TEL_TEXT", null, "液位显示仪", 100.0, 200.0, 175.0, Math.PI),
                new TchTextRecord("E2", "TCH_TEXT", "TEL_TEXT", null, "", 1.0, 2.0, 175.0, 0.0),
                new TchTextRecord("E3", "TCH_TEXT", "TEL_TEXT", "block:B1", "块内", 1.0, 2.0, 175.0, 0.0),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        RenderItem item = Assert.Single(items);
        Assert.Equal(RenderKind.Text, item.Kind);
        Assert.Equal("tch:E1:t", item.Handle);
        Assert.Equal("液位显示仪", item.Text);
        Assert.Equal(175.0, item.TextHeight, 3);
        Assert.Equal(180.0, item.RotationDeg, 6);
        Assert.Equal("TEL_TEXT", item.Layer);
        Assert.True(item.Locked);
        Assert.Equal((100.0, 200.0), item.Points[0]);
    }

    [Fact]
    public void Build_TextInvalidValuesSkipped_NullLayerFallsBackToZero()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("N1", "TCH_TEXT", "L", null, "NaN-x", double.NaN, 0.0, 175.0, 0.0),
                new TchTextRecord("N2", "TCH_TEXT", "L", null, "zero-h", 1.0, 2.0, 0.0, 0.0),
                new TchTextRecord("N3", "TCH_TEXT", "L", null, "NaN-rot", 1.0, 2.0, 175.0, double.NaN),
                new TchTextRecord("P1", "TCH_TEXT", "L", "paper:P1", "paper", 1.0, 2.0, 175.0, 0.0),
                new TchTextRecord("OK", "TCH_TEXT", null, null, "有效", 10.0, 20.0, 175.0, 0.0),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        RenderItem item = Assert.Single(items);
        Assert.Equal("tch:OK:t", item.Handle);
        Assert.Equal("有效", item.Text);
        Assert.Equal("0", item.Layer); // null 层回落 "0"
        Assert.True(item.Locked);
    }

    [Fact]
    public void Build_MultiLeaderTextRecord_InjectedLocked_MultilinePreserved()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("11931", "TCH_MULTILEADER", "TEL_LEAD", null,
                    "第一行\n第二行", 1287.76, 220971.92, 350.0, 5.766721769),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        RenderItem item = Assert.Single(items);
        Assert.Equal(RenderKind.Text, item.Kind);
        Assert.Equal("tch:11931:t", item.Handle);
        Assert.Equal("第一行\n第二行", item.Text);
        Assert.Equal(350.0, item.TextHeight, 3);
        Assert.Equal(330.43, item.RotationDeg, 1); // 5.7667 rad ≈ 330.4°
        Assert.Equal("TEL_LEAD", item.Layer);
        Assert.True(item.Locked);
    }

    [Fact]
    public void Build_MultiLeaderRotation270_MapsToDegrees()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("R1", "TCH_MULTILEADER", "L", null, "竖排", 1, 2, 350.0, 3.0 * Math.PI / 2.0),
            },
        };

        RenderItem item = Assert.Single(TchRenderItems.Build(overlay, new CadDocument()));

        Assert.Equal(270.0, item.RotationDeg, 3);
    }

    [Fact]
    public void Build_DrawingNameTextRecord_InjectedLocked()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("118F1", "TCH_DRAWINGNAME", "TEL_SYMB", null,
                    "地下室A区防火分区一火灾报警及消防联动系统图", 10115.24, 202420.34, 700.0, 0.0),
            },
        };

        RenderItem item = Assert.Single(TchRenderItems.Build(overlay, new CadDocument()));

        Assert.Equal(RenderKind.Text, item.Kind);
        Assert.Equal("tch:118F1:t", item.Handle);
        Assert.Equal("地下室A区防火分区一火灾报警及消防联动系统图", item.Text);
        Assert.Equal(700.0, item.TextHeight, 1);
        Assert.Equal("TEL_SYMB", item.Layer);
        Assert.True(item.Locked);
    }

    [Fact]
    public void Build_ElevationTextRecord_InjectedLocked_RotationMapped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("C5C", "TCH_ELEVATION", "HT-A-Anno-Elev", null,
                    "513.50", 17018198.64, 30190613.71, 1050.0, 5.766721769),
            },
        };

        RenderItem item = Assert.Single(TchRenderItems.Build(overlay, new CadDocument()));

        Assert.Equal(RenderKind.Text, item.Kind);
        Assert.Equal("tch:C5C:t", item.Handle);
        Assert.Equal("513.50", item.Text);
        Assert.Equal(1050.0, item.TextHeight, 1);
        Assert.Equal(330.4, item.RotationDeg, 1);
        Assert.Equal("HT-A-Anno-Elev", item.Layer);
        Assert.True(item.Locked);
    }

    [Fact]
    public void Build_MTextRecord_InjectedLocked_MultilinePreserved()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("1020B34", "TCH_MTEXT", "A-Text", null,
                    "说明：\n第一行\n第二行", -309410.43, 242797.95, 646.66, 0.0),
            },
        };

        RenderItem item = Assert.Single(TchRenderItems.Build(overlay, new CadDocument()));

        Assert.Equal(RenderKind.Text, item.Kind);
        Assert.Equal("tch:1020B34:t", item.Handle);
        Assert.Equal("说明：\n第一行\n第二行", item.Text);
        Assert.Equal(646.66, item.TextHeight, 2);
        Assert.Equal("A-Text", item.Layer);
        Assert.True(item.Locked);
    }

    [Fact]
    public void Build_ArrowTextRecords_InjectedLocked_PrimaryAndSecondary()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("C62", "TCH_ARROW", "HT-A-Anno-Mark", null,
                    "0.38%", 17113975.03, 30288442.33, 1050.0, 6.254152787),
                new TchTextRecord("C62#2", "TCH_ARROW", "HT-A-Anno-Mark", null,
                    "185.21", 17113648.16, 30287903.76, 1050.0, 6.254152787),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(2, items.Count);
        Assert.All(items, i => { Assert.Equal(RenderKind.Text, i.Kind); Assert.True(i.Locked); Assert.Equal("HT-A-Anno-Mark", i.Layer); });
        RenderItem a1 = items.Single(i => i.Handle == "tch:C62:t");
        Assert.Equal("0.38%", a1.Text);
        Assert.Equal(1050.0, a1.TextHeight, 1);
        Assert.Equal(358.34, a1.RotationDeg, 2);
        RenderItem a2 = items.Single(i => i.Handle == "tch:C62#2:t");
        Assert.Equal("185.21", a2.Text);
    }

    [Fact]
    public void Build_SectionTextRecords_InjectedLocked_TwoEnds()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("2085", "TCH_SYMB_SECTION", "DIM_SYMB", null,
                    "2", -145411.81, 213302.92, 250.0, 0.0),
                new TchTextRecord("2085#2", "TCH_SYMB_SECTION", "DIM_SYMB", null,
                    "2", -132533.91, 213302.92, 250.0, 0.0),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(2, items.Count);
        Assert.All(items, i => { Assert.Equal(RenderKind.Text, i.Kind); Assert.Equal("DIM_SYMB", i.Layer); Assert.True(i.Locked); Assert.Equal("2", i.Text); });
        Assert.Contains(items, i => i.Handle == "tch:2085:t");
        Assert.Contains(items, i => i.Handle == "tch:2085#2:t");
    }

    [Fact]
    public void Build_RadiusDimTextRecord_InjectedLocked_RotationMapped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("1651", "TCH_RADIUSDIM", "A-ANNO-DIMS", null,
                    "R9000", 79962.41, 4010.59, 450.0, 5.4369),
            },
        };

        RenderItem item = Assert.Single(TchRenderItems.Build(overlay, new CadDocument()));

        Assert.Equal(RenderKind.Text, item.Kind);
        Assert.Equal("tch:1651:t", item.Handle);
        Assert.Equal("R9000", item.Text);
        Assert.Equal(450.0, item.TextHeight, 1);
        Assert.Equal("A-ANNO-DIMS", item.Layer);
        Assert.True(item.Locked);
    }

    [Fact]
    public void Build_DrawingIndexTextRecords_InjectedLocked_IndexDrawingAndScale()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("D1", "TCH_DRAWINGINDEX", "DIM_SYMB", null,
                    "1", 10.0, 300.0, 560.0, 0.0),
                new TchTextRecord("D1#2", "TCH_DRAWINGINDEX", "DIM_SYMB", null,
                    "A20", 10.0, -260.0, 560.0, 0.0),
                new TchTextRecord("D1#3", "TCH_DRAWINGINDEX", "DIM_SYMB", null,
                    "1:50", 1450.0, 20.0, 560.0, 0.0),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(3, items.Count);
        Assert.All(items, i => { Assert.Equal(RenderKind.Text, i.Kind); Assert.Equal("DIM_SYMB", i.Layer); Assert.True(i.Locked); });
        RenderItem idx = items.Single(i => i.Handle == "tch:D1:t");
        Assert.Equal("1", idx.Text);
        Assert.Equal(560.0, idx.TextHeight, 1);
        RenderItem drw = items.Single(i => i.Handle == "tch:D1#2:t");
        Assert.Equal("A20", drw.Text);
        RenderItem scale = items.Single(i => i.Handle == "tch:D1#3:t");
        Assert.Equal("1:50", scale.Text);
        Assert.Equal(1450.0, scale.Points[0].X, 2);
    }

    [Fact]
    public void Build_IndexPointerTextRecords_InjectedLocked_PrimaryAndSecondary()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("I1", "TCH_INDEXPOINTER", "DIM_SYMB", null,
                    "UpText", 100.0, 200.0, 350.0, 0.0),
                new TchTextRecord("I1#2", "TCH_INDEXPOINTER", "DIM_SYMB", null,
                    "DownText", 100.0, -200.0, 350.0, 0.5),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(2, items.Count);
        Assert.All(items, i => { Assert.Equal(RenderKind.Text, i.Kind); Assert.Equal("DIM_SYMB", i.Layer); Assert.True(i.Locked); });
        RenderItem up = items.Single(i => i.Handle == "tch:I1:t");
        Assert.Equal("UpText", up.Text);
        Assert.Equal(350.0, up.TextHeight, 1);
        RenderItem down = items.Single(i => i.Handle == "tch:I1#2:t");
        Assert.Equal("DownText", down.Text);
        Assert.Equal(28.65, down.RotationDeg, 2);
    }

    [Fact]
    public void Build_AxisLabelTextRecords_InjectedLocked_PrimaryAndSecondary()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("A1", "TCH_AXIS_LABEL", "AXIS", null,
                    "1-A", 0.0, 10.0, 350.0, 0.0),
                new TchTextRecord("A1#2", "TCH_AXIS_LABEL", "AXIS", null,
                    "1-B", 100.0, 10.0, 350.0, 0.25),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(2, items.Count);
        Assert.All(items, i => { Assert.Equal(RenderKind.Text, i.Kind); Assert.Equal("AXIS", i.Layer); Assert.True(i.Locked); });
        RenderItem a = items.Single(i => i.Handle == "tch:A1:t");
        Assert.Equal("1-A", a.Text);
        Assert.Equal(350.0, a.TextHeight, 1);
        RenderItem b = items.Single(i => i.Handle == "tch:A1#2:t");
        Assert.Equal("1-B", b.Text);
        Assert.Equal(14.32, b.RotationDeg, 2);
    }

    [Fact]
    public void Build_CoordTextRecords_InjectedLocked_PrimaryAndSecondary()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("C1", "TCH_COORD", "COORD", null,
                    "X=1.000", 10.0, 20.0, 1050.0, 0.0),
                new TchTextRecord("C1#2", "TCH_COORD", "COORD", null,
                    "Y=2.000", 10.0, -20.0, 1050.0, 0.0),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(2, items.Count);
        Assert.All(items, i => { Assert.Equal(RenderKind.Text, i.Kind); Assert.Equal("COORD", i.Layer); Assert.True(i.Locked); });
        RenderItem x = items.Single(i => i.Handle == "tch:C1:t");
        Assert.Equal("X=1.000", x.Text);
        Assert.Equal(1050.0, x.TextHeight, 1);
        RenderItem y = items.Single(i => i.Handle == "tch:C1#2:t");
        Assert.Equal("Y=2.000", y.Text);
    }

    [Fact]
    public void Build_ErrorMsgAndNorthThumbRecords_ErrorRendered_NorthEmptySkipped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Texts = new[]
            {
                new TchTextRecord("E1", "TCH_ERRORMSG", "ERR", null,
                    "重合的墙体", 15799.69, 41199.69, 525.0, 0.0),
                new TchTextRecord("N1", "TCH_NORTHTHUMB", "SYMB", null,
                    "", 58773.5, -24332.6, 700.0, 0.0),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        RenderItem item = Assert.Single(items);
        Assert.Equal(RenderKind.Text, item.Kind);
        Assert.Equal("tch:E1:t", item.Handle);
        Assert.Equal("重合的墙体", item.Text);
        Assert.Equal(525.0, item.TextHeight, 1);
        Assert.Equal("ERR", item.Layer);
        Assert.True(item.Locked);
    }

    [Fact]
    public void EditRouting_LockedTchTextHandle_ReasonIsTchReadOnly()
    {
        var vp = new LayoutViewportContext("Q1", (0, 0), 100, 100, 100, (0, 0), 0);
        var item = new RenderItem(RenderKind.Text, new[] { (0.0, 0.0) }, "TEL_TEXT", 0xFFFFFF,
            "液位显示仪", 175.0, 0.0, "tch:E1:t", Locked: true);

        EditRoute route = EditRouting.Route(vp, item, (0, 0));

        Assert.Equal(EditSpaceIntent.Locked, route.Intent);
        Assert.Equal("天正对象只读（已解析显示，不参与编辑）", route.Reason);
    }

    [Fact]
    public void Build_SessionOverlay_AppendedByRenderModelBuilder()
    {
        string dxf = DxfFixture.CreateTempDxf(DxfFixture.AddSampleLine);
        try
        {
            var overlay = new TchOverlay(
                new[]
                {
                    new TchGeomRecord("A1", "TCH_WALL", "WALL", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 0.0) }, false) }),
                },
                Array.Empty<TarchDecodedRecord>());
            DrawingSession session = DrawingSession.Load(dxf, null, false, overlay);

            IReadOnlyList<RenderItem> items = RenderModelBuilder.Build(session);

            Assert.Contains(items, i => i.Handle == "tch:A1:0" && i.Kind == RenderKind.Polyline && i.Locked);
            Assert.Contains(items, i => i.Kind == RenderKind.Line); // 原生 Line 照常
        }
        finally { File.Delete(dxf); }
    }

    [Fact]
    public void Build_WallMultiplePolylines_HandleIndexPerPolyline_ClosedPropagates()
    {
        var overlay = new TchOverlay(
            new[]
            {
                new TchGeomRecord("29E", "TCH_WALL", "WALL", null, new[]
                {
                    new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 5.0) }, true),
                    new TchGeomPolyline(new[] { (10.0, 5.0), (20.0, 5.0) }, false),
                }),
            },
            Array.Empty<TarchDecodedRecord>());

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(2, items.Count);
        Assert.Equal("tch:29E:0", items[0].Handle);
        Assert.True(items[0].Closed);
        Assert.Equal("tch:29E:1", items[1].Handle);
        Assert.False(items[1].Closed);
        Assert.All(items, i => Assert.True(i.Locked));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0.0)]
    [InlineData(-1.0)]
    [InlineData(double.NaN)]
    public void Build_DimMissingOrInvalidObjectScale_NoText_OnlyLines(double? objectScale)
    {
        var run = new TchDimensionRunView(0, 0, 0, 0, objectScale, null,
            new[] { 100.0, 200.0 }, new[] { "100", "200" }, null);
        var rec = new TarchDecodedRecord("318D", "TCH_DIMENSION2", TarchEntityKind.Dimension, "PUB_DIM", null,
            Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(),
            "none", 10, Array.Empty<string>(), run);
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), new[] { rec });

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(2, items.Count(i => i.Kind == RenderKind.Line));
        Assert.Empty(items.Where(i => i.Kind == RenderKind.Text));
    }

    [Fact]
    public void EditRouting_LockedNonTchHandle_ReasonIsViewportReadOnly()
    {
        var vp = new LayoutViewportContext("Q1", (0, 0), 100, 100, 100, (0, 0), 0);
        var item = new RenderItem(RenderKind.Polyline, new[] { (0.0, 0.0), (1.0, 0.0) }, "0", 0xFFFFFF,
            null, 0, 0, "Q1", Locked: true);

        EditRoute route = EditRouting.Route(vp, item, (0, 0));

        Assert.Equal(EditSpaceIntent.Locked, route.Intent);
        Assert.Equal("视口边框只读", route.Reason);
    }

    [Fact]
    public void EditRouting_LockedTchHandle_ReasonIsTchReadOnly()
    {
        var vp = new LayoutViewportContext("Q1", (0, 0), 100, 100, 100, (0, 0), 0);
        var item = new RenderItem(RenderKind.Polyline, new[] { (0.0, 0.0), (1.0, 0.0) }, "WALL", 0xFFFFFF,
            null, 0, 0, "tch:29E:0", Locked: true);

        EditRoute route = EditRouting.Route(vp, item, (0, 0));

        Assert.Equal(EditSpaceIntent.Locked, route.Intent);
        Assert.Equal("天正对象只读（已解析显示，不参与编辑）", route.Reason);
    }

    [Fact]
    public void MainViewModel_LoadsPersistedTchOverlay_AndPassesToSession()
    {
        string dxf = DxfFixture.CreateTempDxf(DxfFixture.AddSampleLine);
        string projectDir = Directory.CreateTempSubdirectory("view-tch-overlay").FullName;
        try
        {
            var overlay = new TchOverlay(
                new[]
                {
                    new TchGeomRecord("A1", "TCH_WALL", "WALL", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 0.0) }, false) }),
                },
                Array.Empty<TarchDecodedRecord>());
            Assert.True(TchOverlayStore.Save(projectDir, dxf, overlay));

            var vm = new CadAgent.View.ViewModels.MainViewModel(dxf, projectDir);

            Assert.Null(vm.ErrorMessage);
            Assert.False(vm.Session.TchOverlay.IsEmpty);
            Assert.Contains(vm.Items, i => i.Handle == "tch:A1:0" && i.Kind == RenderKind.Polyline && i.Locked);
        }
        finally
        {
            File.Delete(dxf);
            try { Directory.Delete(projectDir, true); } catch { }
        }
    }

    [Fact]
    public void Build_SpaceInjectedAsLockedClosedBoundary_BlockScopedAndShortSkipped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Spaces = new[]
            {
                new TchGeomRecord("51B", "TCH_SPACE", "SPACE", null,
                    new[]
                    {
                        new TchGeomPolyline(new[]
                        {
                            (107073.86, 171507.94), (107073.86, 106425.13),
                            (170848.18, 106425.13), (170848.18, 171507.94),
                        }, true),
                        new TchGeomPolyline(new[] { (0.0, 0.0) }, true), // <2 点跳过
                    }),
                new TchGeomRecord("17C0", "TCH_SPACE", "SPACE", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0), (10.0, 0.0) }, true) }),
                new TchGeomRecord("1812", "TCH_SPACE", "SPACE", "paper",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0), (10.0, 0.0) }, true) }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        RenderItem space = Assert.Single(items);
        Assert.Equal(RenderKind.Polyline, space.Kind);
        Assert.Equal("tch:51B:0", space.Handle);
        Assert.Equal("SPACE", space.Layer);
        Assert.True(space.Locked);
        Assert.True(space.Closed);
        Assert.Equal(4, space.Points.Count);
        Assert.Equal((107073.86, 171507.94), space.Points[0]);
        Assert.Equal((170848.18, 171507.94), space.Points[3]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Build_SpaceHatchInjectedAsHatchItem_WithHoleSeparatorAndBlockSkipped(bool fill)
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Spaces = new[]
            {
                new TchGeomRecord("51C", "TCH_SPACE", "SPACE", null,
                    new[]
                    {
                        new TchGeomPolyline(new[]
                        {
                            (0.0, 0.0), (100.0, 0.0), (100.0, 100.0), (0.0, 100.0),
                        }, true),
                        new TchGeomPolyline(new[]
                        {
                            (20.0, 20.0), (30.0, 20.0), (30.0, 30.0),
                        }, true),
                        new TchGeomPolyline(new[] { (0.0, 0.0) }, true), // <3 点跳过
                    })
                {
                    Hatch = true,
                    HatchFill = fill,
                    HatchScale = 25.0,
                    HatchAngleRad = 0.5,
                    HatchTrueColor = 0xC0112233u,
                    HatchLayer = "HATCH",
                },
                new TchGeomRecord("51D", "TCH_SPACE", "SPACE", "block:B1",
                    new[]
                    {
                        new TchGeomPolyline(new[]
                        {
                            (0.0, 0.0), (10.0, 0.0), (10.0, 10.0),
                        }, true),
                    })
                {
                    Hatch = true,
                    HatchFill = true,
                },
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        RenderItem hatch = Assert.Single(items);
        Assert.Equal(RenderKind.Hatch, hatch.Kind);
        Assert.Equal("tch:51C:0", hatch.Handle);
        Assert.Equal("HATCH", hatch.Layer);
        Assert.True(hatch.Locked);
        Assert.Equal(fill, hatch.Fill);
        Assert.Equal(8, hatch.Points.Count);
        Assert.Equal((0.0, 0.0), hatch.Points[0]);
        Assert.True(double.IsNaN(hatch.Points[4].X) && double.IsNaN(hatch.Points[4].Y));
        Assert.Equal((20.0, 20.0), hatch.Points[5]);
        Assert.Equal((30.0, 30.0), hatch.Points[7]);
    }

    [Fact]
    public void Build_SpaceHatch_ColorIsHatchLayerColor_NotHatchTrueColor()
    {
        // 决策钉死（选项 b）：HatchScale / HatchAngleRad / HatchTrueColor 是**披露字段**，
        // 本切片不消费；渲染只用 HatchLayer + 该图层色。把 TchRenderItems 的
        // `LayerColor(doc, hatchLayer)` 改成 `rec.HatchTrueColor` 必须让本用例变红。
        // 判别力边界：期望值 LayerColorRgb(hatchLayer) 与生产共用同一 helper，故 LayerColor 自身被改坏时
        // 本用例不会红；R12 目标变异（→ rec.HatchTrueColor）由 Assert.NotEqual(0xC0112233u, …) 独立钉住。
        var doc = new CadDocument();
        var hatchLayer = new ACadSharp.Tables.Layer("HATCH");
        doc.Layers.Add(hatchLayer);

        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Spaces = new[]
            {
                new TchGeomRecord("51C", "TCH_SPACE", "SPACE", null,
                    new[]
                    {
                        new TchGeomPolyline(new[]
                        {
                            (0.0, 0.0), (100.0, 0.0), (100.0, 100.0), (0.0, 100.0),
                        }, true),
                    })
                {
                    Hatch = true,
                    HatchFill = true,
                    HatchScale = 25.0,
                    HatchAngleRad = 0.5,
                    HatchTrueColor = 0xC0112233u,
                    HatchLayer = "HATCH",
                },
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, doc);

        RenderItem hatch = Assert.Single(items);
        Assert.Equal(RenderKind.Hatch, hatch.Kind);
        Assert.Equal("HATCH", hatch.Layer);
        Assert.Equal(RenderModelBuilder.LayerColorRgb(hatchLayer), hatch.ColorRgb);
        Assert.NotEqual(0xC0112233u, hatch.ColorRgb);
    }

    [Fact]
    public void Build_RectStairInjectedAsLockedOpenAndClosedPolylines_BlockScopedAndShortSkipped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            RectStairs = new[]
            {
                new TchGeomRecord("5887", "TCH_RECTSTAIR", "STAIR", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (0.0, 0.0), (0.0, 2340.0) }, false),
                        new TchGeomPolyline(new[] { (0.0, 0.0), (2650.0, 0.0), (2650.0, 1610.0), (0.0, 1610.0) }, true),
                        new TchGeomPolyline(new[] { (0.0, 0.0) }, false),
                    }),
                new TchGeomRecord("5891", "TCH_RECTSTAIR", "STAIR", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0) }, false) }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(2, items.Count);
        Assert.Equal("tch:5887:0", items[0].Handle);
        Assert.Equal("tch:5887:1", items[1].Handle);
        Assert.All(items, i =>
        {
            Assert.Equal(RenderKind.Polyline, i.Kind);
            Assert.Equal("STAIR", i.Layer);
            Assert.True(i.Locked);
        });
        Assert.False(items[0].Closed);
        Assert.True(items[1].Closed);
        Assert.Equal(4, items[1].Points.Count);
    }

    [Fact]
    public void Build_HandRailInjectedAsLockedOpenPolylines_BlockScopedAndShortSkipped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Handrails = new[]
            {
                new TchGeomRecord("2D07", "TCH_HANDRAIL", "HANDRAIL", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (0.0, 0.0), (0.0, 100.0), (100.0, 100.0) }, false),
                        new TchGeomPolyline(new[] { (30.0, 0.0), (30.0, 100.0) }, false),
                        new TchGeomPolyline(new[] { (0.0, 0.0), (30.0, 0.0) }, false),
                        new TchGeomPolyline(new[] { (0.0, 0.0) }, false),
                    }),
                new TchGeomRecord("2D61", "TCH_HANDRAIL", "HANDRAIL", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0) }, false) }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(3, items.Count);
        Assert.Equal("tch:2D07:0", items[0].Handle);
        Assert.Equal("tch:2D07:1", items[1].Handle);
        Assert.Equal("tch:2D07:2", items[2].Handle);
        Assert.All(items, i =>
        {
            Assert.Equal(RenderKind.Polyline, i.Kind);
            Assert.Equal("HANDRAIL", i.Layer);
            Assert.True(i.Locked);
            Assert.False(i.Closed);
        });
        Assert.Equal(3, items[0].Points.Count);
    }

    [Fact]
    public void Build_CableTrayInjectedAsLockedOpenPolylines_BlockScopedAndShortSkipped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            CableTrays = new[]
            {
                new TchGeomRecord("101B804", "TCH_CABLETRY", "CABLETRAY_WEAK", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (-100.0, 1000.0), (100.0, 1000.0) }, false),
                        new TchGeomPolyline(new[] { (100.0, 1000.0), (100.0, 0.0) }, false),
                        new TchGeomPolyline(new[] { (100.0, 0.0), (-100.0, 0.0) }, false),
                        new TchGeomPolyline(new[] { (0.0, 0.0) }, false),
                    }),
                new TchGeomRecord("59C2F", "TCH_CABLETRY", "CABLETRAY", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0) }, false) }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(3, items.Count);
        Assert.Equal("tch:101B804:0", items[0].Handle);
        Assert.Equal("tch:101B804:1", items[1].Handle);
        Assert.Equal("tch:101B804:2", items[2].Handle);
        Assert.All(items, i =>
        {
            Assert.Equal(RenderKind.Polyline, i.Kind);
            Assert.Equal("CABLETRAY_WEAK", i.Layer);
            Assert.True(i.Locked);
            Assert.False(i.Closed);
        });
        Assert.Equal(2, items[0].Points.Count);
    }

    [Fact]
    public void Build_EFittingInjectedAsLockedOpenPolylines_BlockScopedAndShortSkipped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            EFittings = new[]
            {
                new TchGeomRecord("101BBA2", "TCH_EFITTING", "CABLETRAY_WEAK", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (-100.0, 1000.0), (100.0, 1000.0) }, false),
                        new TchGeomPolyline(new[] { (100.0, 1000.0), (100.0, 0.0) }, false),
                        new TchGeomPolyline(new[] { (0.0, 0.0) }, false),
                    }),
                new TchGeomRecord("59C3F", "TCH_EFITTING", "CABLETRAY", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0) }, false) }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(2, items.Count);
        Assert.Equal("tch:101BBA2:0", items[0].Handle);
        Assert.Equal("tch:101BBA2:1", items[1].Handle);
        Assert.All(items, i =>
        {
            Assert.Equal(RenderKind.Polyline, i.Kind);
            Assert.Equal("CABLETRAY_WEAK", i.Layer);
            Assert.True(i.Locked);
            Assert.False(i.Closed);
        });
        Assert.Equal(2, items[0].Points.Count);
    }

    [Fact]
    public void Build_PipeInjectedAsLockedOpenPolyline_PipeFittingRenderAnchorCrossMarkers_BlockScopedSkipped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Pipes = new[]
            {
                new TchGeomRecord("1826", "TCH_PIPE", "PIPE", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (-400.024, -499.984), (-270.024, -499.989) }, false),
                    }),
                new TchGeomRecord("5D6D", "TCH_PIPE", "PIPE", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0) }, false) }),
            },
            PipeFittings = new[]
            {
                // 1 点锚点类：模型空间记录渲染 × 定位标记（2 条 Line 斜线），非真实符号几何。
                new TchGeomRecord("17D2", "TCH_PIPEFITTING", "PIPE", null,
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0) }, false) }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(3, items.Count);
        RenderItem pipe = items[0];
        Assert.Equal("tch:1826:0", pipe.Handle);
        Assert.Equal(RenderKind.Polyline, pipe.Kind);
        Assert.Equal("PIPE", pipe.Layer);
        Assert.False(pipe.Closed);
        Assert.True(pipe.Locked);
        Assert.Equal(2, pipe.Points.Count);
        Assert.Equal((-400.024, -499.984), pipe.Points[0]);
        Assert.Equal((-270.024, -499.989), pipe.Points[1]);
        Assert.Equal("tch:17D2:0", items[1].Handle);
        Assert.Equal(RenderKind.Line, items[1].Kind);
        Assert.Equal(new[] { (-100.0, -100.0), (100.0, 100.0) }, items[1].Points.ToArray());
        Assert.Equal("tch:17D2:1", items[2].Handle);
        Assert.Equal(RenderKind.Line, items[2].Kind);
        Assert.Equal(new[] { (-100.0, 100.0), (100.0, -100.0) }, items[2].Points.ToArray());
        Assert.All(items.Skip(1), i =>
        {
            Assert.Equal("PIPE", i.Layer);
            Assert.True(i.Locked);
            Assert.False(i.Closed);
        });
    }

    [Fact]
    public void Build_PipeValveAndFlangeRenderAnchorCrossMarkers_DoubleLinePipeThreePolylinesInjected_BlockScopedSkipped()
    {
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            PipeValves = new[]
            {
                new TchGeomRecord("24B3", "TCH_PIPEVALVE", "PIPE", null,
                    new[] { new TchGeomPolyline(new[] { (26199.99, 543.78) }, false) }),
            },
            Flanges = new[]
            {
                new TchGeomRecord("5D39", "TCH_FLANGE", "PIPE", null,
                    new[] { new TchGeomPolyline(new[] { (26199.69, -308526.97) }, false) }),
            },
            DoubleLinePipes = new[]
            {
                new TchGeomRecord("5D36", "TCH_DOUBLELINEPIPE", "PIPE", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (0.0, 0.0), (0.0, 100.0) }, false),
                        new TchGeomPolyline(new[] { (-150.0, 0.0), (-150.0, 100.0) }, false),
                        new TchGeomPolyline(new[] { (150.0, 0.0), (150.0, 100.0) }, false),
                    }),
                new TchGeomRecord("5D6D", "TCH_DOUBLELINEPIPE", "PIPE", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (5.0, 5.0) }, false) }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        // 顺序：valve×2 标记线、flange×2 标记线、3 条双线管折线。
        Assert.Equal(7, items.Count);
        Assert.Equal(new[]
        {
            "tch:24B3:0", "tch:24B3:1", "tch:5D39:0", "tch:5D39:1",
            "tch:5D36:0", "tch:5D36:1", "tch:5D36:2",
        }, items.Select(i => i.Handle).ToArray());
        Assert.Equal(new[] { RenderKind.Line, RenderKind.Line, RenderKind.Line, RenderKind.Line, RenderKind.Polyline, RenderKind.Polyline, RenderKind.Polyline },
            items.Select(i => i.Kind).ToArray());
        Assert.All(items, i =>
        {
            Assert.Equal("PIPE", i.Layer);
            Assert.False(i.Closed);
            Assert.True(i.Locked);
            Assert.Equal(2, i.Points.Count);
        });
        Assert.Equal(new[] { (26099.99, 443.78), (26299.99, 643.78) }, items[0].Points.ToArray());
        Assert.Equal(new[] { (26099.99, 643.78), (26299.99, 443.78) }, items[1].Points.ToArray());
        Assert.Equal(new[] { (26099.69, -308626.97), (26299.69, -308426.97) }, items[2].Points.ToArray());
        Assert.Equal(new[] { (26099.69, -308426.97), (26299.69, -308626.97) }, items[3].Points.ToArray());
        Assert.Equal((0.0, 0.0), items[4].Points[0]);
        Assert.Equal((-150.0, 100.0), items[5].Points[1]);
        Assert.Equal((150.0, 100.0), items[6].Points[1]);
    }

    [Fact]
    public void Build_EquipmentInsertPoints_RenderAnchorCrossMarkers_BlockScopedSkipped()
    {
        // TCH_EQUIPMENT 仅 1 点插入定位点（块引用未重建）：模型空间渲染 × 定位标记（2 条 Line 斜线，
        // 非真实符号几何）；块内/纸面记录同样跳过。
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            Equipments = new[]
            {
                new TchGeomRecord("2C", "TCH_EQUIPMENT", "EQUIP", null,
                    new[] { new TchGeomPolyline(new[] { (106252.19, 69157.94) }, false) }),
                new TchGeomRecord("42950", "TCH_EQUIPMENT", "EQUIP", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (834.26, 73150.0) }, false) }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(2, items.Count);
        Assert.Equal(new[] { "tch:2C:0", "tch:2C:1" }, items.Select(i => i.Handle).ToArray());
        Assert.All(items, i =>
        {
            Assert.Equal(RenderKind.Line, i.Kind);
            Assert.Equal("EQUIP", i.Layer);
            Assert.False(i.Closed);
            Assert.True(i.Locked);
            Assert.Equal(2, i.Points.Count);
        });
        Assert.Equal(new[] { (106152.19, 69057.94), (106352.19, 69257.94) }, items[0].Points.ToArray());
        Assert.Equal(new[] { (106152.19, 69257.94), (106352.19, 69057.94) }, items[1].Points.ToArray());
    }

    [Fact]
    public void Build_PathArrayRenderedAsLockedOpenPolyline_BlockInsertRenderAnchorCrossMarkers_BlockScopedSkipped()
    {
        // TCH_PATH_ARRAY 输出路径折线（载荷顶点，≥2 点）→ 模型空间开放折线图元；
        // TCH_BLOCK_INSERT 仅 1 点插入定位点（块引用未重建）→ 模型空间渲染 × 定位标记（2 条 Line）；
        // 块内/纸面记录同样跳过。
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            PathArrays = new[]
            {
                new TchGeomRecord("3507", "TCH_PATH_ARRAY", "ARRAY", null,
                    new[] { new TchGeomPolyline(new[] { (405526.15, 41827.71), (409926.15, 41827.71) }, false) }),
                new TchGeomRecord("1B47", "TCH_PATH_ARRAY", "ARRAY", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (3.05, -0.25), (9.92, -4.14) }, false) }),
            },
            BlockInserts = new[]
            {
                new TchGeomRecord("1173", "TCH_BLOCK_INSERT", "INSERT", null,
                    new[] { new TchGeomPolyline(new[] { (-43036.55, 68651.23) }, false) }),
                new TchGeomRecord("1174", "TCH_BLOCK_INSERT", "INSERT", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (1.0, 2.0) }, false) }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(3, items.Count);
        RenderItem item = items[0];
        Assert.Equal(RenderKind.Polyline, item.Kind);
        Assert.Equal("tch:3507:0", item.Handle);
        Assert.Equal("ARRAY", item.Layer);
        Assert.False(item.Closed);
        Assert.True(item.Locked);
        Assert.Equal(2, item.Points.Count);
        Assert.Equal((405526.15, 41827.71), item.Points[0]);
        Assert.Equal((409926.15, 41827.71), item.Points[1]);
        Assert.Equal("tch:1173:0", items[1].Handle);
        Assert.Equal(RenderKind.Line, items[1].Kind);
        Assert.Equal(new[] { (-43136.55, 68551.23), (-42936.55, 68751.23) }, items[1].Points.ToArray());
        Assert.Equal("tch:1173:1", items[2].Handle);
        Assert.Equal(RenderKind.Line, items[2].Kind);
        Assert.Equal(new[] { (-43136.55, 68751.23), (-42936.55, 68551.23) }, items[2].Points.ToArray());
        Assert.All(items.Skip(1), i =>
        {
            Assert.Equal("INSERT", i.Layer);
            Assert.True(i.Locked);
        });
    }

    [Fact]
    public void Build_AnchorMarkers_AllFiveLists_RenderCrossMarkersByLayerColor_BlockScopedSkipped()
    {
        // 5 个 1 点锚点列表（PIPEFITTING/PIPEVALVE/FLANGE/EQUIPMENT/BLOCK_INSERT）各 1 条模型空间
        // 1 点记录 + 1 条块内记录 → 只出 5×2 条 Line 定位标记（×）；块内记录不产出。
        var doc = new CadDocument();
        var pipeLayer = new ACadSharp.Tables.Layer("PIPE") { Color = new Color(2) };
        doc.Layers.Add(pipeLayer);

        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            PipeFittings = new[]
            {
                new TchGeomRecord("A1", "TCH_PIPEFITTING", "PIPE", null,
                    new[] { new TchGeomPolyline(new[] { (10.0, 20.0) }, false) }),
                new TchGeomRecord("B1", "TCH_PIPEFITTING", "PIPE", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (1.0, 1.0) }, false) }),
            },
            PipeValves = new[]
            {
                new TchGeomRecord("A2", "TCH_PIPEVALVE", "PIPE", null,
                    new[] { new TchGeomPolyline(new[] { (30.0, 40.0) }, false) }),
                new TchGeomRecord("B2", "TCH_PIPEVALVE", "PIPE", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (2.0, 2.0) }, false) }),
            },
            Flanges = new[]
            {
                new TchGeomRecord("A3", "TCH_FLANGE", "PIPE", null,
                    new[] { new TchGeomPolyline(new[] { (-5.5, 7.25) }, false) }),
                new TchGeomRecord("B3", "TCH_FLANGE", "PIPE", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (3.0, 3.0) }, false) }),
            },
            Equipments = new[]
            {
                new TchGeomRecord("A4", "TCH_EQUIPMENT", "PIPE", null,
                    new[] { new TchGeomPolyline(new[] { (100000.5, 200000.25) }, false) }),
                new TchGeomRecord("B4", "TCH_EQUIPMENT", "PIPE", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (4.0, 4.0) }, false) }),
            },
            BlockInserts = new[]
            {
                new TchGeomRecord("A5", "TCH_BLOCK_INSERT", "PIPE", null,
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0) }, false) }),
                new TchGeomRecord("B5", "TCH_BLOCK_INSERT", "PIPE", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (5.0, 5.0) }, false) }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, doc);

        Assert.Equal(10, items.Count);
        Assert.Equal(new[]
        {
            "tch:A1:0", "tch:A1:1", "tch:A2:0", "tch:A2:1", "tch:A3:0",
            "tch:A3:1", "tch:A4:0", "tch:A4:1", "tch:A5:0", "tch:A5:1",
        }, items.Select(i => i.Handle).ToArray());
        Assert.All(items, i =>
        {
            Assert.Equal(RenderKind.Line, i.Kind);
            Assert.Equal("PIPE", i.Layer);
            Assert.Equal(RenderModelBuilder.LayerColorRgb(pipeLayer), i.ColorRgb);
            Assert.False(i.Closed);
            Assert.True(i.Locked);
            Assert.Equal(2, i.Points.Count);
        });
        // A1 中心 (10,20)、半幅 100：两条斜线对角。
        Assert.Equal(new[] { (-90.0, -80.0), (110.0, 120.0) }, items[0].Points.ToArray());
        Assert.Equal(new[] { (-90.0, 120.0), (110.0, -80.0) }, items[1].Points.ToArray());
        // A4 中心 (100000.5, 200000.25)。
        Assert.Equal(new[] { (99900.5, 199900.25), (100100.5, 200100.25) }, items[6].Points.ToArray());
        Assert.Equal(new[] { (99900.5, 200100.25), (100100.5, 199900.25) }, items[7].Points.ToArray());
        // A5 中心 (0,0)。
        Assert.Equal(new[] { (-100.0, -100.0), (100.0, 100.0) }, items[8].Points.ToArray());
        Assert.Equal(new[] { (-100.0, 100.0), (100.0, -100.0) }, items[9].Points.ToArray());
    }

    [Fact]
    public void Build_AnchorMarkers_NonSinglePointRecordsFallBackToAddGeometry()
    {
        // 判定写死为「首条折线恰 1 点且仅 1 条折线」：其余记录整条走 AddGeometry（含 Hatch 分支，不绕过）。
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            PipeFittings = new[]
            {
                // 2 点折线 → 正常 Polyline。
                new TchGeomRecord("C1", "TCH_PIPEFITTING", "PIPE", null,
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (50.0, 0.0) }, false) }),
                // 两条 1 点折线（Count != 1）→ 退回 AddGeometry，<2 点全跳过。
                new TchGeomRecord("C2", "TCH_PIPEFITTING", "PIPE", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (1.0, 1.0) }, false),
                        new TchGeomPolyline(new[] { (2.0, 2.0) }, false),
                    }),
                // 首条 1 点 + 次条 2 点（Count != 1）→ 退回 AddGeometry，仅第 2 条产出（索引 1）。
                new TchGeomRecord("C3", "TCH_PIPEFITTING", "PIPE", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (3.0, 3.0) }, false),
                        new TchGeomPolyline(new[] { (10.0, 10.0), (20.0, 20.0) }, false),
                    }),
                // Hatch 记录（3 点闭合，不满足 1 点判定）→ 走 Hatch 分支。
                new TchGeomRecord("C4", "TCH_PIPEFITTING", "PIPE", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 10.0) }, true),
                    })
                {
                    Hatch = true,
                    HatchFill = true,
                    HatchLayer = "HATCH",
                },
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(3, items.Count);
        Assert.Equal("tch:C1:0", items[0].Handle);
        Assert.Equal(RenderKind.Polyline, items[0].Kind);
        Assert.Equal("tch:C3:1", items[1].Handle);
        Assert.Equal(RenderKind.Polyline, items[1].Kind);
        Assert.Equal(new[] { (10.0, 10.0), (20.0, 20.0) }, items[1].Points.ToArray());
        Assert.Equal("tch:C4:0", items[2].Handle);
        Assert.Equal(RenderKind.Hatch, items[2].Kind);
        Assert.Equal("HATCH", items[2].Layer);
        Assert.True(items[2].Fill);
    }

    [Fact]
    public void Build_WaterTankAndRect_RenderedAsLockedClosedPolylines_BlockScopedSkipped()
    {
        // TCH_WATERTANK 输出主矩形+孔矩形闭合折线；TCH_RECT 输出闭合轮廓（RectFlag 对角线为开放折线）；
        // 块内/纸面记录跳过。
        var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
        {
            WaterTanks = new[]
            {
                new TchGeomRecord("5C43", "TCH_WATERTANK", "TANK", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 5.0), (0.0, 5.0) }, true),
                        new TchGeomPolyline(new[] { (2.0, 2.0), (4.0, 2.0), (4.0, 4.0), (2.0, 4.0) }, true),
                    }),
                new TchGeomRecord("5C44", "TCH_WATERTANK", "TANK", "block:B1",
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (1.0, 0.0) }, true) }),
            },
            Rects = new[]
            {
                new TchGeomRecord("101C934", "TCH_RECT", "RECT", null,
                    new[]
                    {
                        new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 5.0), (0.0, 5.0) }, true),
                        new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 5.0) }, false),
                    }),
            },
        };

        IReadOnlyList<RenderItem> items = TchRenderItems.Build(overlay, new CadDocument());

        Assert.Equal(4, items.Count);
        Assert.Equal("tch:5C43:0", items[0].Handle);
        Assert.True(items[0].Closed);
        Assert.Equal(4, items[0].Points.Count);
        Assert.Equal("TANK", items[0].Layer);
        Assert.Equal("tch:5C43:1", items[1].Handle);
        Assert.True(items[1].Closed);
        Assert.Equal("tch:101C934:0", items[2].Handle);
        Assert.True(items[2].Closed);
        Assert.Equal("RECT", items[2].Layer);
        Assert.Equal("tch:101C934:1", items[3].Handle);
        Assert.False(items[3].Closed);
        Assert.All(items, i => Assert.True(i.Locked));
    }
}
