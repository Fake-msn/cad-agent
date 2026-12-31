using ACadSharp;
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

public class TchOverlayDecoderTests
{
    [Fact]
    public void Decode_SyntheticWallAndDim_ReturnsOverlay_IgnoresOtherClasses()
    {
        var doc = new CadDocument();
        var payloads = new[]
        {
            TchSyntheticPayloads.WallV5(0xA1, null, 0, 0, 10, 0),
            TchSyntheticPayloads.Dim2V5(0xB2, null, 1, 2, new[] { 10.0 }),
            TchSyntheticPayloads.Dim2EncV10(0xC3, null, 3, 4, new[] { 5.0 }),
            new TchRawPayload(0xD4, "TCH_SPACE", new byte[] { 1 }, null),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, doc);

        TchGeomRecord wall = Assert.Single(overlay.Walls);
        Assert.Equal("A1", wall.Handle);
        Assert.Equal(2, wall.Polylines.Single().Points.Count);
        Assert.Equal(new[] { "B2", "C3" }, overlay.DimRecords.Select(r => r.Handle));
        Assert.All(overlay.DimRecords, r => Assert.NotEmpty(r.DimensionRun!.Measurements));
    }

    [Fact]
    public void Decode_TextV5_ReturnsTextRecordWithScaledHeight()
    {
        var doc = new CadDocument();
        var payloads = new[]
        {
            TchSyntheticPayloads.TextV5(0xE1, null, "TXT-1", 81827.9, 20947.25, 3.5, 0.5, 100.0),
            TchSyntheticPayloads.WallV5(0xA1, null, 0, 0, 10, 0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, doc);

        TchTextRecord text = Assert.Single(overlay.Texts);
        Assert.Equal("E1", text.Handle);
        Assert.Equal("TCH_TEXT", text.DxfClass);
        Assert.Equal("TXT-1", text.Text);
        Assert.Equal(81827.9, text.X, 3);
        Assert.Equal(20947.25, text.Y, 3);
        Assert.Equal(350.0, text.Height, 3);
        Assert.Equal(0.5, text.RotationRad, 6);
        Assert.False(overlay.IsEmpty);
    }

    [Fact]
    public void Decode_OpeningV5_ReturnsClosedOutlineInOpeningsOnly()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.OpeningV5(0x286, null, 1000.0, 2000.0,
                width: 1200.0, thickness: 100.0, height: 2100.0, rotation: 0.0, label: "M1023"),
            TchSyntheticPayloads.WallV5(0xA1, null, 0, 0, 10, 0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchGeomRecord opening = Assert.Single(overlay.Openings);
        Assert.Equal("286", opening.Handle);
        Assert.Equal("TCH_OPENING", opening.DxfClass);
        Assert.Null(opening.Space);
        TchGeomPolyline poly = Assert.Single(opening.Polylines);
        Assert.True(poly.Closed);
        Assert.Equal(4, poly.Points.Count);
        Assert.Equal((1600.0, 1950.0), poly.Points[0]);
        Assert.Equal((1600.0, 2050.0), poly.Points[1]);
        Assert.Equal((400.0, 2050.0), poly.Points[2]);
        Assert.Equal((400.0, 1950.0), poly.Points[3]);
        Assert.Single(overlay.Walls);
        Assert.Equal("A1", overlay.Walls[0].Handle); // 门窗不混入 Walls
        Assert.Empty(overlay.Texts);
        Assert.False(overlay.IsEmpty);
    }

    [Fact]
    public void Decode_OpeningV5_BlockAndPaperSpaces_Labeled()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.OpeningV5(0xA1, null, 0, 0, entityMode: 0, ownerBlockHandle: 0x99),
            TchSyntheticPayloads.OpeningV5(0xA2, null, 0, 0, entityMode: 1),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Equal(2, overlay.Openings.Count);
        Assert.Equal("block:99", overlay.Openings.Single(o => o.Handle == "A1").Space);
        Assert.Equal("paper", overlay.Openings.Single(o => o.Handle == "A2").Space);
    }

    [Fact]
    public void Decode_OpeningV5_Kind4OrInvalidGeometry_SkippedWithValidNeighborKept()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.OpeningV5(0xB1, null, 0, 0, kind: 4),
            TchSyntheticPayloads.OpeningV5(0xB2, null, 0, 0, width: 0.0),
            TchSyntheticPayloads.OpeningV5(0xB3, null, 0, 0, segCount: 1),
            TchSyntheticPayloads.OpeningV5(0xB4, null, 10, 20),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchGeomRecord only = Assert.Single(overlay.Openings);
        Assert.Equal("B4", only.Handle);
        Assert.Empty(overlay.Walls);
    }

    [Fact]
    public void Decode_OpeningV5_Kinds6And7And10_ConditionalExtrasStayAligned()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.OpeningV5(0xC6, null, 0, 0, kind: 6, d258: 4.5, d210: 111.0),
            TchSyntheticPayloads.OpeningV5(0xC7, null, 0, 0, kind: 7, d258: 5.5, d210: 222.0),
            TchSyntheticPayloads.OpeningV5(0xCA, null, 0, 0, kind: 10, d258: 6.5, d210: 333.0),
            TchSyntheticPayloads.OpeningV5(0xCF, null, 0, 0, flag: 1, d258: 7.5, d210: 444.0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Equal(new[] { "C6", "C7", "CA", "CF" }, overlay.Openings.Select(o => o.Handle));
        Assert.All(overlay.Openings, o => Assert.Single(o.Polylines));
    }

    [Fact]
    public void Decode_ColumnV5_ReturnsClosedSectionOutlineInColumnsOnly()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.ColumnV5(0x1169, null, 1000.0, 2000.0,
                elevation: 3000.0, shape: 1, material: 60, insulate: 80.0),
            TchSyntheticPayloads.WallV5(0xA1, null, 0, 0, 10, 0),
            TchSyntheticPayloads.OpeningV5(0x286, null, 1000.0, 2000.0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchGeomRecord column = Assert.Single(overlay.Columns);
        Assert.Equal("1169", column.Handle);
        Assert.Equal("TCH_COLUMN", column.DxfClass);
        Assert.Null(column.Space);
        TchGeomPolyline poly = Assert.Single(column.Polylines);
        Assert.True(poly.Closed);
        Assert.Equal(4, poly.Points.Count);
        Assert.Equal((800.0, 1800.0), poly.Points[0]);
        Assert.Equal((1200.0, 1800.0), poly.Points[1]);
        Assert.Equal((1200.0, 2200.0), poly.Points[2]);
        Assert.Equal((800.0, 2200.0), poly.Points[3]);
        Assert.Single(overlay.Walls);
        Assert.Single(overlay.Openings);
        Assert.Equal("A1", overlay.Walls[0].Handle); // 柱截面不混入 Walls
        Assert.Equal("286", overlay.Openings[0].Handle);
    }

    [Fact]
    public void Decode_ColumnV5_BlockAndPaperSpaces_Labeled()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.ColumnV5(0xA1, null, 0, 0, entityMode: 0, ownerBlockHandle: 0x99),
            TchSyntheticPayloads.ColumnV5(0xA2, null, 0, 0, entityMode: 1),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Equal(2, overlay.Columns.Count);
        Assert.Equal("block:99", overlay.Columns.Single(o => o.Handle == "A1").Space);
        Assert.Equal("paper", overlay.Columns.Single(o => o.Handle == "A2").Space);
    }

    [Fact]
    public void Decode_ColumnV5_InvalidShapeOrGeometry_SkippedWithValidNeighborKept()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.ColumnV5(0xB1, null, 0, 0, shape: 9),
            TchSyntheticPayloads.ColumnV5(0xB2, null, 0, 0, xy: new[] { 0.0, 0.0, 1.0, 0.0 }),
            TchSyntheticPayloads.ColumnV5(0xB3, null, 0, 0, flags: 0, xy: new[] { 0.0, 0.0, 1.0, 0.0, 2.0, 1.0 }, bulges: new[] { 0.0, 0.0, 0.5 }),
            TchSyntheticPayloads.ColumnV5(0xB4, null, 10, 20),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchGeomRecord only = Assert.Single(overlay.Columns);
        Assert.Equal("B4", only.Handle);
        Assert.Empty(overlay.Walls);
        Assert.Empty(overlay.Openings);
    }

    [Fact]
    public void Decode_MultiLeaderV5_ReturnsMultilineTextRecord()
    {
        var doc = new CadDocument();
        var payloads = new[]
        {
            TchSyntheticPayloads.MultiLeaderV5(0xF1, null, "Line1", "Line2", 1287.5, 220971.5, 3.5, 100.0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, doc);

        TchTextRecord rec = Assert.Single(overlay.Texts);
        Assert.Equal("F1", rec.Handle);
        Assert.Equal("TCH_MULTILEADER", rec.DxfClass);
        Assert.Equal("Line1\nLine2", rec.Text);
        Assert.Equal(1287.5, rec.X, 3);
        Assert.Equal(220971.5, rec.Y, 3);
        Assert.Equal(350.0, rec.Height, 3);
    }

    [Fact]
    public void Decode_DrawingNameV5_ReturnsTextRecordWithCenterAndRotation()
    {
        var doc = new CadDocument();
        var payloads = new[]
        {
            TchSyntheticPayloads.DrawingNameV5(0xD1, null, "Plan", 10115.25, 202420.5, 7.0, 100.0, 0.5),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, doc);

        TchTextRecord rec = Assert.Single(overlay.Texts);
        Assert.Equal("D1", rec.Handle);
        Assert.Equal("TCH_DRAWINGNAME", rec.DxfClass);
        Assert.Equal("Plan", rec.Text);
        Assert.Equal(10115.25, rec.X, 3);
        Assert.Equal(202420.5, rec.Y, 3);
        Assert.Equal(700.0, rec.Height, 3);
        Assert.Equal(0.5, rec.RotationRad, 6);
    }

    [Fact]
    public void Decode_ElevationV5_ReturnsTextRecordWithScaledHeightAndRotation()
    {
        var doc = new CadDocument();
        var payloads = new[]
        {
            TchSyntheticPayloads.ElevationV5(0xE2, null, "12.000", 53870.9, 575290.6, 3.5, 200.0, 0.25),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, doc);

        TchTextRecord rec = Assert.Single(overlay.Texts);
        Assert.Equal("E2", rec.Handle);
        Assert.Equal("TCH_ELEVATION", rec.DxfClass);
        Assert.Equal("12.000", rec.Text);
        Assert.Equal(53870.9, rec.X, 3);
        Assert.Equal(575290.6, rec.Y, 3);
        Assert.Equal(700.0, rec.Height, 3);
        Assert.Equal(0.25, rec.RotationRad, 6);
    }

    [Fact]
    public void Decode_MTextV5_ReturnsMultilineTextRecord()
    {
        var doc = new CadDocument();
        var payloads = new[]
        {
            TchSyntheticPayloads.MTextV5(0xE3, null, "Line1\nLine2", 14594.8, 36467.2, 3.5, 0.25, 200.0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, doc);

        TchTextRecord rec = Assert.Single(overlay.Texts);
        Assert.Equal("E3", rec.Handle);
        Assert.Equal("TCH_MTEXT", rec.DxfClass);
        Assert.Equal("Line1\nLine2", rec.Text);
        Assert.Equal(14594.8, rec.X, 3);
        Assert.Equal(36467.2, rec.Y, 3);
        Assert.Equal(700.0, rec.Height, 3);
        Assert.Equal(0.25, rec.RotationRad, 6);
    }

    [Fact]
    public void Decode_MTextV5_CrlfPreservedAndRotationUsesTextFieldOnly()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.MTextV5(0xE3, null, "Line1\r\nLine2", 14594.8, 36467.2,
                height: 3.5, rotation: 0.25, scale: 200.0, layoutRotation: 0.5),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchTextRecord rec = Assert.Single(overlay.Texts);
        Assert.Equal("TCH_MTEXT", rec.DxfClass);
        Assert.Equal("Line1\r\nLine2", rec.Text);
        Assert.Equal(0.25, rec.RotationRad, 6); // 与 TCH_TEXT 口径一致：只用 TDbText 自带旋转角
    }

    [Fact]
    public void Decode_ArrowV5_ReturnsPrimaryAndSecondaryTextRecords()
    {
        var doc = new CadDocument();
        var payloads = new[]
        {
            TchSyntheticPayloads.ArrowV5(0xA2, null, "0.38%", 1100.0, 2030.0,
                "185.21", show2: true, x2: 1000.0, y2: 1970.0, scale: 300.0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, doc);

        Assert.Equal(2, overlay.Texts.Count);
        TchTextRecord t1 = overlay.Texts.Single(r => r.Handle == "A2");
        Assert.Equal("TCH_ARROW", t1.DxfClass);
        Assert.Equal("0.38%", t1.Text);
        Assert.Equal(1100.0, t1.X, 3);
        Assert.Equal(2030.0, t1.Y, 3);
        Assert.Equal(1050.0, t1.Height, 3);
        Assert.Equal(0.0, t1.RotationRad, 6);
        TchTextRecord t2 = overlay.Texts.Single(r => r.Handle == "A2#2");
        Assert.Equal("TCH_ARROW", t2.DxfClass);
        Assert.Equal("185.21", t2.Text);
        Assert.Equal(1000.0, t2.X, 3);
        Assert.Equal(1970.0, t2.Y, 3);
        Assert.Equal(1050.0, t2.Height, 3);
    }

    [Fact]
    public void Decode_ArrowV5_Show2FalseOnlyPrimaryRecord()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.ArrowV5(0xA3, null, "1:20", 500.0, 600.0, "unused", show2: false),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchTextRecord rec = Assert.Single(overlay.Texts);
        Assert.Equal("A3", rec.Handle);
        Assert.Equal("1:20", rec.Text);
    }

    [Fact]
    public void Decode_SectionV5_ReturnsTwoEndTextRecords()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.SectionV5(0xE4, null, "2", 10.0, 20.0, 110.0, 20.0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Equal(2, overlay.Texts.Count);
        TchTextRecord a = overlay.Texts.Single(r => r.Handle == "E4");
        Assert.Equal("TCH_SYMB_SECTION", a.DxfClass);
        Assert.Equal("2", a.Text);
        Assert.Equal(10.0, a.X, 3);
        Assert.Equal(20.0, a.Y, 3);
        Assert.Equal(525.0, a.Height, 3);
        TchTextRecord b = overlay.Texts.Single(r => r.Handle == "E4#2");
        Assert.Equal("2", b.Text);
        Assert.Equal(110.0, b.X, 3);
    }

    [Fact]
    public void Decode_RadiusDimV5_ReturnsGeneratedRadiusTextRecord()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.RadiusDimV5(0xE5, null, 0.0, 0.0, 100.0, 0.0, 150.0, 10.0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchTextRecord rec = Assert.Single(overlay.Texts);
        Assert.Equal("E5", rec.Handle);
        Assert.Equal("TCH_RADIUSDIM", rec.DxfClass);
        Assert.Equal("R100", rec.Text);
        Assert.Equal(-1400.0, rec.X, 3);
        Assert.Equal(225.0, rec.Y, 3);
        Assert.Equal(450.0, rec.Height, 3);
        Assert.Equal(0.0, rec.RotationRad, 6);
    }

    [Fact]
    public void Decode_RadiusDimV5_CustomTextAndPosition_RespectsFlags()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.RadiusDimV5(0xE6, null, 0.0, 0.0, 100.0, 0.0,
                scale: 150.0, d188: 10.0, flags: 4 | 2,
                customText: "R50", layoutRotation: 0.25, customX: 7.0, customY: 8.0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchTextRecord rec = Assert.Single(overlay.Texts);
        Assert.Equal("E6", rec.Handle);
        Assert.Equal("TCH_RADIUSDIM", rec.DxfClass);
        Assert.Equal("R50", rec.Text);
        Assert.Equal(7.0, rec.X, 3);
        Assert.Equal(8.0, rec.Y, 3);
        Assert.Equal(450.0, rec.Height, 3);
        Assert.Equal(2.0 * Math.PI - 0.25, rec.RotationRad, 6);
    }

    [Fact]
    public void Decode_DrawingIndexV5_ReturnsIndexDrawingAndScaleRecords()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.DrawingIndexV5(0xD5, null, "1", "A20", "1:50",
                10.0, 20.0, scale: 160.0, paperHeight: 3.5,
                isDrawScale: true, d190: 3.75, d1d0: 3.5, d1d8: 9.0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Equal(3, overlay.Texts.Count);
        TchTextRecord idx = overlay.Texts.Single(r => r.Handle == "D5");
        Assert.Equal("TCH_DRAWINGINDEX", idx.DxfClass);
        Assert.Equal("1", idx.Text);
        Assert.Equal(10.0, idx.X, 3);
        Assert.Equal(300.0, idx.Y, 3); // 中心 + 0.5*字高(560)
        Assert.Equal(560.0, idx.Height, 3);
        TchTextRecord drw = overlay.Texts.Single(r => r.Handle == "D5#2");
        Assert.Equal("A20", drw.Text);
        Assert.Equal(-260.0, drw.Y, 3); // 中心 - 0.5*字高
        Assert.Equal(560.0, drw.Height, 3);
        TchTextRecord scale = overlay.Texts.Single(r => r.Handle == "D5#3");
        Assert.Equal("1:50", scale.Text);
        Assert.Equal(1450.0, scale.X, 3); // 10 + 9*160
        Assert.Equal(20.0, scale.Y, 3);
        Assert.Equal(560.0, scale.Height, 3);
    }

    [Fact]
    public void Decode_IndexPointerV5_ReturnsSequentialUpDownIndexDrawingAndSubRecords()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.IndexPointerV5(0xE7, null, "1", "DT01", "UpText", "DownText",
                p1x: 0.0, p1y: 0.0, p2x: 10.0, p2y: 20.0, scale: 100.0,
                v1b0: 5.0, v1b8: 2.0, list1: new[] { "4" }, list2: new[] { "5a" }),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Equal(6, overlay.Texts.Count);
        Assert.All(overlay.Texts, r => Assert.Equal("TCH_INDEXPOINTER", r.DxfClass));
        Assert.All(overlay.Texts, r => Assert.Equal(350.0, r.Height, 3));
        TchTextRecord up = overlay.Texts.Single(r => r.Handle == "E7");
        Assert.Equal("UpText", up.Text);
        Assert.Equal(210.0, up.X, 3);
        Assert.Equal(370.0, up.Y, 3);
        TchTextRecord down = overlay.Texts.Single(r => r.Handle == "E7#2");
        Assert.Equal("DownText", down.Text);
        Assert.Equal(-330.0, down.Y, 3);
        TchTextRecord idx = overlay.Texts.Single(r => r.Handle == "E7#3");
        Assert.Equal("1", idx.Text);
        Assert.Equal(195.0, idx.Y, 3);
        TchTextRecord drw = overlay.Texts.Single(r => r.Handle == "E7#4");
        Assert.Equal("DT01", drw.Text);
        Assert.Equal(-155.0, drw.Y, 3);
        TchTextRecord subIdx = overlay.Texts.Single(r => r.Handle == "E7#5");
        Assert.Equal("5a", subIdx.Text);
        Assert.Equal(1210.0, subIdx.X, 3);
        TchTextRecord subDrw = overlay.Texts.Single(r => r.Handle == "E7#6");
        Assert.Equal("4", subDrw.Text);
        Assert.Equal(1210.0, subDrw.X, 3);
    }

    [Fact]
    public void Decode_AxisLabelV5_ReturnsSequentialLabelRecords()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.AxisLabelV5(0xE8, null, new[] { "1-A", "1-B" },
                x1: 0.0, y1: 10.0, x2: 100.0, y2: 10.0, scale: 100.0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Equal(2, overlay.Texts.Count);
        TchTextRecord a = overlay.Texts.Single(r => r.Handle == "E8");
        Assert.Equal("TCH_AXIS_LABEL", a.DxfClass);
        Assert.Equal("1-A", a.Text);
        Assert.Equal(0.0, a.X, 3);
        Assert.Equal(10.0, a.Y, 3);
        Assert.Equal(350.0, a.Height, 3);
        TchTextRecord b = overlay.Texts.Single(r => r.Handle == "E8#2");
        Assert.Equal("1-B", b.Text);
        Assert.Equal(100.0, b.X, 3);
        Assert.Equal(10.0, b.Y, 3);
    }

    [Fact]
    public void Decode_AxisLabelV5_EmptyLabelsSkippedWithCompactHandles()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.AxisLabelV5(0xEB, null, new[] { "A", "", "C" },
                x1: 0.0, y1: 10.0, x2: 100.0, y2: 10.0, scale: 100.0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Equal(2, overlay.Texts.Count);
        TchTextRecord a = overlay.Texts.Single(r => r.Handle == "EB");
        Assert.Equal("A", a.Text);
        Assert.Equal(0.0, a.X, 3);
        TchTextRecord c = overlay.Texts.Single(r => r.Handle == "EB#2");
        Assert.Equal("C", c.Text);
        Assert.Equal(100.0, c.X, 3);
    }

    [Fact]
    public void Decode_CoordV5_ReturnsXAndYTextRecords()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.CoordV5(0xE9, null, 17065.628988, 30280.211448, bx: 100.0, by: 200.0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Equal(2, overlay.Texts.Count);
        TchTextRecord x = overlay.Texts.Single(r => r.Handle == "E9");
        Assert.Equal("TCH_COORD", x.DxfClass);
        Assert.Equal("X=17065.629", x.Text);
        Assert.Equal(100.0, x.X, 3);
        Assert.Equal(725.0, x.Y, 3);
        Assert.Equal(1050.0, x.Height, 3);
        TchTextRecord y = overlay.Texts.Single(r => r.Handle == "E9#2");
        Assert.Equal("Y=30280.211", y.Text);
        Assert.Equal(-325.0, y.Y, 3);
    }

    [Fact]
    public void Decode_PromptMarkV5_ReturnsErrorTextRecord()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.PromptMarkV5(0xEA, null, "DuplicateWall", 15799.69, 41199.69, scale: 150.0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchTextRecord rec = Assert.Single(overlay.Texts);
        Assert.Equal("EA", rec.Handle);
        Assert.Equal("TCH_ERRORMSG", rec.DxfClass);
        Assert.Equal("DuplicateWall", rec.Text);
        Assert.Equal(15799.69, rec.X, 2);
        Assert.Equal(41199.69, rec.Y, 2);
        Assert.Equal(525.0, rec.Height, 2);
    }

    [Fact]
    public void Decode_NorthThumbV5_ReturnsEmptyTextMetadataRecord()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.NorthThumbV5(0xEB, null, 58773.5, -24332.6, scale: 200.0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchTextRecord rec = Assert.Single(overlay.Texts);
        Assert.Equal("EB", rec.Handle);
        Assert.Equal("TCH_NORTHTHUMB", rec.DxfClass);
        Assert.Equal("", rec.Text);
        Assert.Equal(58773.5, rec.X, 2);
        Assert.Equal(-24332.6, rec.Y, 2);
        Assert.Equal(700.0, rec.Height, 2);
    }

    [Fact]
    public void Decode_NoPayloads_ReturnsEmpty()
    {
        Assert.True(TchOverlayDecoder.Decode(Array.Empty<TchRawPayload>(), new CadDocument()).IsEmpty);
    }

    [Fact]
    public void Decode_DimWithEmptyMeasurements_ExcludedFromOverlay()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.WallV5(0xA1, null, 0, 0, 10, 0),
            TchSyntheticPayloads.Dim2V5(0xB2, null, 1, 2, Array.Empty<double>()),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Single(overlay.Walls);
        Assert.Empty(overlay.DimRecords); // 无段量测的 dim 记录不进 overlay（R-3 过滤）
    }

    [Fact]
    public void DrawingSession_InternalCtor_CarriesOverlay_AndDefaultIsEmpty()
    {
        var doc = new CadDocument();
        var overlay = new TchOverlay(
            new[] { new TchGeomRecord("A1", "TCH_WALL", null, null, new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (1.0, 0.0) }, false) }) },
            Array.Empty<TarchDecodedRecord>());

        var withOverlay = new DrawingSession("x.dwg", doc, null, overlay);
        var without = new DrawingSession("x.dwg", doc);

        Assert.Same(overlay, withOverlay.TchOverlay);
        Assert.True(without.TchOverlay.IsEmpty);
    }

    [Fact]
    public void Load_DxfSource_WithPersistedTch_CarriesOverlay()
    {
        string dxf = DxfFixture.CreateTempDxf(DxfFixture.AddSampleLine);
        try
        {
            var overlay = new TchOverlay(
                new[] { new TchGeomRecord("A1", "TCH_WALL", "WALL", null, new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (1.0, 0.0) }, false) }) },
                Array.Empty<TarchDecodedRecord>());
            DrawingSession session = DrawingSession.Load(dxf, null, false, overlay);
            Assert.Same(overlay, session.TchOverlay);
        }
        finally { File.Delete(dxf); }
    }

    [Fact]
    public void Decode_CurtainWallV5_ReturnsCenterlineInCurtainWallsOnly()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.CurtainWallV5(0x1299, null, 10.0, 20.0, 110.0, 20.0),
            TchSyntheticPayloads.WallV5(0xA1, null, 0, 0, 10, 0),
            TchSyntheticPayloads.OpeningV5(0x286, null, 1000.0, 2000.0),
            TchSyntheticPayloads.ColumnV5(0x1169, null, 1000.0, 2000.0),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchGeomRecord curtain = Assert.Single(overlay.CurtainWalls);
        Assert.Equal("1299", curtain.Handle);
        Assert.Equal("TCH_CURTAIN_WALL", curtain.DxfClass);
        Assert.Null(curtain.Space);
        TchGeomPolyline poly = Assert.Single(curtain.Polylines);
        Assert.False(poly.Closed);
        Assert.Equal(2, poly.Points.Count);
        Assert.Equal((10.0, 20.0), poly.Points[0]);
        Assert.Equal((110.0, 20.0), poly.Points[1]);
        Assert.Equal("A1", Assert.Single(overlay.Walls).Handle);
        Assert.Equal("286", Assert.Single(overlay.Openings).Handle);
        Assert.Equal("1169", Assert.Single(overlay.Columns).Handle);
        Assert.False(overlay.IsEmpty);
    }

    [Fact]
    public void Decode_CurtainWallV5_BulgeArc_SamplesNinePoints()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.CurtainWallV5(0x1299, null, 0.0, 0.0, 100.0, 0.0, bulge: 0.5),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchGeomPolyline poly = Assert.Single(Assert.Single(overlay.CurtainWalls).Polylines);
        Assert.Equal(9, poly.Points.Count);
        Assert.Equal((0.0, 0.0), poly.Points[0]);
        Assert.Equal((100.0, 0.0), poly.Points[^1]);
        Assert.True(Math.Abs(poly.Points[4].Y) > 1.0);
    }

    [Fact]
    public void Decode_CurtainWallV5_BlockAndPaperSpaces_Labeled()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.CurtainWallV5(0xA1, null, 0, 0, 10, 0, entityMode: 0, ownerBlockHandle: 0x99),
            TchSyntheticPayloads.CurtainWallV5(0xA2, null, 0, 0, 10, 0, entityMode: 1),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Equal(2, overlay.CurtainWalls.Count);
        Assert.Equal("block:99", overlay.CurtainWalls.Single(o => o.Handle == "A1").Space);
        Assert.Equal("paper", overlay.CurtainWalls.Single(o => o.Handle == "A2").Space);
    }

    [Fact]
    public void Decode_CurtainWallV5_InvalidGeometry_SkippedWithValidNeighborKept()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.CurtainWallV5(0xB1, null, double.NaN, 0, 10, 0),
            new TchRawPayload(0xB2, "TCH_CURTAIN_WALL", new byte[] { 5, 0, 0 }, null),
            TchSyntheticPayloads.CurtainWallV5(0xB3, null, 10, 20, 30, 40),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchGeomRecord only = Assert.Single(overlay.CurtainWalls);
        Assert.Equal("B3", only.Handle);
        Assert.Empty(overlay.Walls);
        Assert.Empty(overlay.Openings);
        Assert.Empty(overlay.Columns);
    }

    [Fact]
    public void Decode_SpaceV5_ReturnsClosedBoundaryInSpacesOnly()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.SpaceV5(0x51B, null),
            TchSyntheticPayloads.WallV5(0xA1, null, 0, 0, 10, 0),
            TchSyntheticPayloads.OpeningV5(0x286, null, 1000.0, 2000.0),
            TchSyntheticPayloads.ColumnV5(0x1169, null, 1000.0, 2000.0),
            TchSyntheticPayloads.CurtainWallV5(0x1299, null, 10, 20, 110, 20),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchGeomRecord space = Assert.Single(overlay.Spaces);
        Assert.Equal("51B", space.Handle);
        Assert.Equal("TCH_SPACE", space.DxfClass);
        Assert.Null(space.Space);
        TchGeomPolyline poly = Assert.Single(space.Polylines);
        Assert.True(poly.Closed);
        Assert.Equal(4, poly.Points.Count);
        Assert.Equal((0.0, 0.0), poly.Points[0]);
        Assert.Equal((200.0, 100.0), poly.Points[2]);
        Assert.Single(overlay.Walls);
        Assert.Single(overlay.Openings);
        Assert.Single(overlay.Columns);
        Assert.Single(overlay.CurtainWalls);
        Assert.False(overlay.IsEmpty);
    }

    [Fact]
    public void Decode_SpaceV5_BlockAndPaperSpaces_Labeled()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.SpaceV5(0xA1, null, entityMode: 0, ownerBlockHandle: 0x99),
            TchSyntheticPayloads.SpaceV5(0xA2, null, entityMode: 1),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Equal(2, overlay.Spaces.Count);
        Assert.Equal("block:99", overlay.Spaces.Single(o => o.Handle == "A1").Space);
        Assert.Equal("paper", overlay.Spaces.Single(o => o.Handle == "A2").Space);
    }

    [Fact]
    public void Decode_SpaceV5_InvalidGeometry_SkippedWithValidNeighborKept()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.SpaceV5(0xB1, null, outerXy: new[] { 0.0, 0.0, double.NaN, 0.0, 10.0, 10.0 }),
            new TchRawPayload(0xB2, "TCH_SPACE", new byte[] { 5, 0, 0 }, null),
            TchSyntheticPayloads.SpaceV5(0xB3, null),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchGeomRecord only = Assert.Single(overlay.Spaces);
        Assert.Equal("B3", only.Handle);
        Assert.Empty(overlay.Walls);
    }

    [Fact]
    public void Decode_SpaceV5_ReturnsRoomTextsAndHatchMetadata()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.SpaceV5(0x51C, null, displayFlags: 0x80,
                s360: "SOLID", hatchScale: 25.0, hatchAngle: 0.5),
            TchSyntheticPayloads.SpaceV5(0x51D, null, displayFlags: 0x00),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Equal(2, overlay.Spaces.Count);
        TchGeomRecord hatch = overlay.Spaces.Single(s => s.Handle == "51C");
        Assert.True(hatch.Hatch);
        Assert.True(hatch.HatchFill);
        Assert.Equal(25.0, hatch.HatchScale);
        Assert.Equal(0.5, hatch.HatchAngleRad);
        Assert.Equal(256u, hatch.HatchTrueColor);
        TchGeomRecord plain = overlay.Spaces.Single(s => s.Handle == "51D");
        Assert.False(plain.Hatch);
        Assert.False(plain.HatchFill);

        var texts = overlay.Texts.Where(t => t.DxfClass == "TCH_SPACE_TEXT").ToList();
        Assert.Equal(4, texts.Count);
        TchTextRecord name = texts.Single(t => t.Handle == "51C#T1");
        Assert.Equal("ROOM", name.Text);
        Assert.Equal(350.0, name.Height, 6);
        Assert.Equal(445.0, name.Y, 6); // ly 200 + 0.7*350
        TchTextRecord area = texts.Single(t => t.Handle == "51C#T2");
        Assert.Equal("0.00", area.Text);
        Assert.Equal(245.0, area.Height, 6);
        Assert.Equal(25.0, area.Y, 6); // ly 200 - 0.5*350
        Assert.All(texts, t => Assert.Null(t.Space));
    }

    [Fact]
    public void Decode_LineStairV5_ReturnsSegmentsInLineStairsOnly()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.LineStairV5(0x2D08, null, steps: 10, flags170: 1),
            TchSyntheticPayloads.LineStairV5(0x2D09, null, steps: 9, flags170: 19,
                breakStart: 0.3427090612784673, breakEnd: 0.6572909387215327,
                entityMode: 0, ownerBlockHandle: 0x147C),
            new TchRawPayload(0xBAD, "TCH_LINESTAIR", new byte[] { 5, 0 }, null),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Equal(2, overlay.LineStairs.Count);
        Assert.Empty(overlay.Walls);
        Assert.Empty(overlay.Slabs);
        Assert.Empty(overlay.Texts);
        TchGeomRecord model = overlay.LineStairs.Single(s => s.Handle == "2D08");
        Assert.Equal("TCH_LINESTAIR", model.DxfClass);
        Assert.Null(model.Space);
        Assert.Equal(12, model.Polylines.Count);
        TchGeomPolyline side0 = model.Polylines[0];
        Assert.False(side0.Closed);
        Assert.Equal(2, side0.Points.Count);
        Assert.Equal(0.0, side0.Points[0].X, 6);
        Assert.Equal(2340.0, side0.Points[1].Y, 6);
        TchGeomRecord block = overlay.LineStairs.Single(s => s.Handle == "2D09");
        Assert.NotNull(block.Space);
        Assert.StartsWith("block:", block.Space, StringComparison.Ordinal);
        Assert.True(block.Polylines.Count > 7);
    }

    [Fact]
    public void Decode_LineStairV5_SideBeamFlag_AppendsSideBeamSegmentsInLineStairsOnly()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.LineStairV5(0x2D0A, null, steps: 10, flags170: 0x21),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchGeomRecord model = Assert.Single(overlay.LineStairs);
        Assert.Empty(overlay.Walls);
        Assert.Equal(15, model.Polylines.Count); // 2 侧边 + 3 侧梁段 + 10 踏步
        Assert.Equal(2, model.Polylines[2].Points.Count);
        Assert.Equal(0.0, model.Polylines[2].Points[0].X, 6);
        Assert.Equal(0.0, model.Polylines[2].Points[0].Y, 6);
        Assert.Equal(120.0, model.Polylines[2].Points[1].X, 6);
        Assert.Equal(0.0, model.Polylines[2].Points[1].Y, 6);
        Assert.Equal(120.0, model.Polylines[4].Points[0].X, 6);
        Assert.Equal(2340.0, model.Polylines[4].Points[1].Y, 6);
        Assert.Equal(120.0, model.Polylines[5].Points[0].X, 6);
        Assert.Equal(1300.0, model.Polylines[5].Points[1].X, 6);
    }

    [Fact]
    public void Decode_SlabV5_ReturnsBoundaryInSlabsOnly()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.SlabV5(0x52BA, null,
                outerXy: new[] { 0.0, 0.0, 100.0, 0.0, 100.0, 50.0, 0.0, 50.0 }, elevations: 1578.9),
            TchSyntheticPayloads.SlabV5(0x52D0, null, entityMode: 0, ownerBlockHandle: 0x147C),
            new TchRawPayload(0xBAD, "TCH_SLAB", new byte[] { 5, 0 }, null),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Equal(2, overlay.Slabs.Count);
        Assert.Empty(overlay.Walls);
        Assert.Empty(overlay.Ruptures);
        Assert.Empty(overlay.Texts);
        TchGeomRecord model = overlay.Slabs.Single(s => s.Handle == "52BA");
        Assert.Equal("TCH_SLAB", model.DxfClass);
        Assert.Null(model.Space);
        TchGeomPolyline poly = Assert.Single(model.Polylines);
        Assert.True(poly.Closed);
        Assert.Equal(4, poly.Points.Count);
        Assert.Equal((0.0, 0.0), poly.Points[0]);
        Assert.Equal((100.0, 50.0), poly.Points[2]);
        TchGeomRecord block = overlay.Slabs.Single(s => s.Handle == "52D0");
        Assert.NotNull(block.Space);
        Assert.StartsWith("block:", block.Space, StringComparison.Ordinal);
    }

    [Fact]
    public void Decode_RuptureV5_ReturnsSegmentsInRupturesOnly()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.RuptureV5(0x1106, null, 0.0, 0.0, 1000.0, 0.0, count: 1, scale: 100.0),
            TchSyntheticPayloads.RuptureV5(0x148C, null, 0.0, 0.0, 100.0, 0.0, count: 2, scale: 100.0,
                entityMode: 0, ownerBlockHandle: 0x147C),
            new TchRawPayload(0xBAD, "TCH_RUPTURE", new byte[] { 5, 0 }, null),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.Equal(2, overlay.Ruptures.Count);
        Assert.Empty(overlay.Walls);
        Assert.Empty(overlay.Spaces);
        Assert.Empty(overlay.Texts);
        TchGeomRecord model = overlay.Ruptures.Single(r => r.Handle == "1106");
        Assert.Equal("TCH_RUPTURE", model.DxfClass);
        Assert.Null(model.Space);
        TchGeomPolyline poly = Assert.Single(model.Polylines);
        Assert.False(poly.Closed);
        Assert.Equal(6, poly.Points.Count);
        Assert.Equal((0.0, 0.0), poly.Points[0]);
        Assert.Equal(387.5, poly.Points[1].X, 6);
        Assert.Equal(1000.0, poly.Points[5].X, 6);
        TchGeomRecord block = overlay.Ruptures.Single(r => r.Handle == "148C");
        Assert.NotNull(block.Space);
        Assert.StartsWith("block:", block.Space, StringComparison.Ordinal);
        Assert.Equal(2, block.Polylines.Count);
        Assert.All(block.Polylines, pl => Assert.Equal(2, pl.Points.Count)); // 短段直线
    }

    [Fact]
    public void Decode_SpaceV5_GlobalConfigAreaOnlyFlag_ProducesAreaTextWithUnit()
    {
        var payloads = new[]
        {
            TchSyntheticPayloads.SpaceV5(0x51E, null, displayFlags: 0x00),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(
            payloads, new CadDocument(), new TchGlobalConfig(11, 19, 2));

        Assert.False(overlay.ConfigMissing);
        TchGeomRecord space = Assert.Single(overlay.Spaces);
        Assert.Equal("51E", space.Handle);
        TchTextRecord area = Assert.Single(
            overlay.Texts.Where(t => t.DxfClass == "TCH_SPACE_TEXT"));
        Assert.Equal("51E#T1", area.Handle);
        Assert.Equal("0.00m²", area.Text);
        Assert.Equal(245.0, area.Height, 6);
        Assert.Equal(322.5, area.Y, 6); // ly 200 + 0.5*245
    }

    [Fact]
    public void Decode_SpaceV5_WithoutConfig_ProducesNameAndUnitlessArea()
    {
        // config=null → RoomDisplayFlag 默认 1、AreaPrecision 默认 2：
        // IsDimArea(1)=true、IsDimUnit(1)=false、IsDimName(1)=true、IsDimCode(1)=false
        // → 「1 条面积 + m²」静默变成「1 条房间名 + 1 条无单位面积」。
        // 与 Decode_SpaceV5_GlobalConfigAreaOnlyFlag_ProducesAreaTextWithUnit（1 条 "0.00m²"）形成对照。
        var payloads = new[]
        {
            TchSyntheticPayloads.SpaceV5(0x51E, null, displayFlags: 0x00),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        Assert.True(overlay.ConfigMissing);
        Assert.Single(overlay.Spaces);
        var texts = overlay.Texts.Where(t => t.DxfClass == "TCH_SPACE_TEXT").ToList();
        Assert.Equal(2, texts.Count);
        Assert.Equal("51E#T1", texts[0].Handle);
        Assert.Equal("ROOM", texts[0].Text);
        Assert.Equal("51E#T2", texts[1].Handle);
        Assert.Equal("0.00", texts[1].Text);
        Assert.DoesNotContain("m²", texts[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Decode_StreamV10_PaddedSolidHatchStyle_StillSetsHatchFill()
    {
        // stream 路径的 HatchStyle 经 ReadUtf16String 原样返回（legacy 走已修剪的 ReadInlineAnsi），
        // 故必须钉住：尾部 NUL 填充被修剪后 HatchFill 仍为 true（否则 SOLID 实填静默退化为仅描边）。
        var payloads = new[]
        {
            TchSyntheticPayloads.SpaceV10(0x51F, null, displayFlags: 0x80, s360: "SOLID\0\0"),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchGeomRecord space = Assert.Single(overlay.Spaces);
        Assert.True(space.Hatch);
        Assert.True(space.HatchFill);
    }

    [Fact]
    public void Decode_StreamV10_HatchStyleWithSolidPrefixOnly_DoesNotSetHatchFill()
    {
        // 反向钉住「精确等值」口径：把 TchOverlayDecoder 的 string.Equals(..., "SOLID", OrdinalIgnoreCase)
        // 改成 StartsWith("SOLID", ...) 必须让本用例变红。
        var payloads = new[]
        {
            TchSyntheticPayloads.SpaceV10(0x520, null, displayFlags: 0x80, s360: "SOLIDX"),
        };

        TchOverlay overlay = TchOverlayDecoder.Decode(payloads, new CadDocument());

        TchGeomRecord space = Assert.Single(overlay.Spaces);
        Assert.True(space.Hatch);
        Assert.False(space.HatchFill);
    }
}
