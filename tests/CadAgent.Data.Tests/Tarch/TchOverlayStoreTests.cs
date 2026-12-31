using System.Text.Json.Nodes;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

public class TchOverlayStoreTests
{
    private static TchOverlay SampleOverlay() => new(
        new[]
        {
            new TchGeomRecord("29E", "TCH_WALL", "WALL", null,
                new[]
                {
                    new TchGeomPolyline(new[] { (99573.857, 291257.94), (99573.857, 290057.94) }, false),
                }),
        },
        new[]
        {
            new TarchDecodedRecord("318D", "TCH_DIMENSION2", TarchEntityKind.Dimension, "PUB_DIM", null,
                Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(),
                "none", 10, Array.Empty<string>(),
                new TchDimensionRunView(10.0, 20.0, 0.0, 5.0, 50.0, null,
                    new[] { 100.0, 200.0 }, new[] { "100", "200" }, null)),
        })
    {
        Texts = new[]
        {
            new TchTextRecord("1551C", "TCH_TEXT", "TEL_TEXT", null,
                "液位显示仪", 181201.52, 226204.89, 175.0, 0.0),
            new TchTextRecord("11931", "TCH_MULTILEADER", "TEL_LEAD", null,
                "第一行\n第二行", 1287.76, 220971.92, 350.0, 0.0),
            new TchTextRecord("118F1", "TCH_DRAWINGNAME", "TEL_SYMB", null,
                "地下室A区防火分区一火灾报警及消防联动系统图", 10115.24, 202420.34, 700.0, 0.5),
            new TchTextRecord("10D1", "TCH_ELEVATION", "A-ANN0-ELEV", null,
                "12.000", 53870.91, 575290.62, 700.0, 0.0),
            new TchTextRecord("1020B34", "TCH_MTEXT", "A-Text", null,
                "说明：\n1.多行说明", -309410.43, 242797.95, 646.66, 0.0),
            new TchTextRecord("A1", "TCH_ARROW", "DIM_SYMB", null,
                "0.38%", 1000.0, 2000.0, 350.0, 0.0),
            new TchTextRecord("A1#2", "TCH_ARROW", "DIM_SYMB", null,
                "185.21", 990.0, 1990.0, 350.0, 0.25),
            new TchTextRecord("4D24", "TCH_SYMB_SECTION", "DIM_SYMB", null,
                "1", -5762.09, 33524.69, 525.0, 0.0),
            new TchTextRecord("4D24#2", "TCH_SYMB_SECTION", "DIM_SYMB", null,
                "1", 92158.16, 33517.22, 525.0, 0.0),
            new TchTextRecord("1651", "TCH_RADIUSDIM", "A-ANNO-DIMS", null,
                "R9000", 79962.41, 4010.59, 450.0, 5.4369),
            new TchTextRecord("D1", "TCH_DRAWINGINDEX", "DIM_SYMB", null,
                "1", 10.0, 20.0, 560.0, 0.0),
            new TchTextRecord("D1#2", "TCH_DRAWINGINDEX", "DIM_SYMB", null,
                "A20", 10.0, 20.0, 560.0, 0.0),
            new TchTextRecord("D1#3", "TCH_DRAWINGINDEX", "DIM_SYMB", null,
                "1:50", 1450.0, 20.0, 560.0, 0.0),
            new TchTextRecord("I1", "TCH_INDEXPOINTER", "DIM_SYMB", null,
                "UpText", 100.0, 200.0, 350.0, 0.0),
            new TchTextRecord("I1#2", "TCH_INDEXPOINTER", "DIM_SYMB", null,
                "DownText", 100.0, -200.0, 350.0, 0.0),
            new TchTextRecord("X1", "TCH_AXIS_LABEL", "AXIS", null,
                "1-A", 0.0, 10.0, 350.0, 0.0),
            new TchTextRecord("X1#2", "TCH_AXIS_LABEL", "AXIS", null,
                "1-B", 100.0, 10.0, 350.0, 0.0),
            new TchTextRecord("C1", "TCH_COORD", "COORD", null,
                "X=1.000", 10.0, 20.0, 1050.0, 0.0),
            new TchTextRecord("C1#2", "TCH_COORD", "COORD", null,
                "Y=2.000", 10.0, -20.0, 1050.0, 0.0),
            new TchTextRecord("E1", "TCH_ERRORMSG", "ERR", "block:B1",
                "重合的墙体", 15799.69, 41199.69, 525.0, 0.0),
            new TchTextRecord("N1", "TCH_NORTHTHUMB", "SYMB", null,
                "", 58773.5, -24332.6, 700.0, 0.0),
        },
    };

    private static (string ProjectDir, string Source) MakeSource(string content = "dummy")
    {
        string projectDir = Directory.CreateTempSubdirectory("tch-overlay-store").FullName;
        string source = Path.Combine(projectDir, "src.dxf");
        File.WriteAllText(source, content);
        return (projectDir, source);
    }

    [Fact]
    public void SaveThenLoad_RoundTripsWallsAndDims()
    {
        var (projectDir, source) = MakeSource();
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, SampleOverlay()));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            TchGeomRecord wall = Assert.Single(loaded.Walls);
            Assert.Equal("29E", wall.Handle);
            Assert.Equal("TCH_WALL", wall.DxfClass);
            Assert.Equal("WALL", wall.Layer);
            Assert.Null(wall.Space);
            TchGeomPolyline poly = Assert.Single(wall.Polylines);
            Assert.False(poly.Closed);
            Assert.Equal(2, poly.Points.Count);
            Assert.Equal(99573.857, poly.Points[0].X, 9);
            Assert.Equal(291257.94, poly.Points[0].Y, 9);

            TarchDecodedRecord dim = Assert.Single(loaded.DimRecords);
            Assert.Equal("318D", dim.Handle);
            Assert.Equal("TCH_DIMENSION2", dim.DxfClass);
            Assert.Equal("PUB_DIM", dim.Layer);
            TchDimensionRunView run = dim.DimensionRun!;
            Assert.Equal(10.0, run.AnchorX);
            Assert.Equal(20.0, run.AnchorY);
            Assert.Equal(new[] { 100.0, 200.0 }, run.Measurements);
            Assert.Equal(new[] { "100", "200" }, run.MeasurementLabels);
            Assert.Equal(50.0, run.ObjectScale);

            Assert.Equal(21, loaded.Texts.Count);
            TchTextRecord text = loaded.Texts.Single(t => t.DxfClass == "TCH_TEXT");
            Assert.Equal("1551C", text.Handle);
            Assert.Equal("TEL_TEXT", text.Layer);
            Assert.Null(text.Space);
            Assert.Equal("液位显示仪", text.Text);
            Assert.Equal(181201.52, text.X, 2);
            Assert.Equal(226204.89, text.Y, 2);
            Assert.Equal(175.0, text.Height, 3);
            TchTextRecord ml = loaded.Texts.Single(t => t.DxfClass == "TCH_MULTILEADER");
            Assert.Equal("11931", ml.Handle);
            Assert.Equal("第一行\n第二行", ml.Text);
            Assert.Equal(350.0, ml.Height, 3);
            TchTextRecord dn = loaded.Texts.Single(t => t.DxfClass == "TCH_DRAWINGNAME");
            Assert.Equal("118F1", dn.Handle);
            Assert.Equal("地下室A区防火分区一火灾报警及消防联动系统图", dn.Text);
            Assert.Equal(700.0, dn.Height, 3);
            Assert.Equal(0.5, dn.RotationRad, 6);
            TchTextRecord elev = loaded.Texts.Single(t => t.DxfClass == "TCH_ELEVATION");
            Assert.Equal("10D1", elev.Handle);
            Assert.Equal("A-ANN0-ELEV", elev.Layer);
            Assert.Null(elev.Space);
            Assert.Equal("12.000", elev.Text);
            Assert.Equal(53870.91, elev.X, 2);
            Assert.Equal(575290.62, elev.Y, 2);
            Assert.Equal(700.0, elev.Height, 3);
            Assert.Equal(0.0, elev.RotationRad, 6);
            TchTextRecord mtext = loaded.Texts.Single(t => t.DxfClass == "TCH_MTEXT");
            Assert.Equal("1020B34", mtext.Handle);
            Assert.Equal("A-Text", mtext.Layer);
            Assert.Equal("说明：\n1.多行说明", mtext.Text);
            Assert.Equal(-309410.43, mtext.X, 2);
            Assert.Equal(242797.95, mtext.Y, 2);
            Assert.Equal(646.66, mtext.Height, 2);
            TchTextRecord arrow1 = loaded.Texts.Single(t => t.Handle == "A1");
            Assert.Equal("TCH_ARROW", arrow1.DxfClass);
            Assert.Equal("0.38%", arrow1.Text);
            Assert.Equal(350.0, arrow1.Height, 3);
            TchTextRecord arrow2 = loaded.Texts.Single(t => t.Handle == "A1#2");
            Assert.Equal("185.21", arrow2.Text);
            Assert.Equal(0.25, arrow2.RotationRad, 6);
            TchTextRecord sec = loaded.Texts.Single(t => t.Handle == "4D24");
            Assert.Equal("TCH_SYMB_SECTION", sec.DxfClass);
            Assert.Equal("1", sec.Text);
            Assert.Equal(525.0, sec.Height, 3);
            TchTextRecord sec2 = loaded.Texts.Single(t => t.Handle == "4D24#2");
            Assert.Equal("TCH_SYMB_SECTION", sec2.DxfClass);
            Assert.Equal("1", sec2.Text);
            Assert.Equal(92158.16, sec2.X, 2);
            Assert.Equal(33517.22, sec2.Y, 2);
            Assert.Equal(525.0, sec2.Height, 3);
            TchTextRecord rd = loaded.Texts.Single(t => t.DxfClass == "TCH_RADIUSDIM");
            Assert.Equal("R9000", rd.Text);
            Assert.Equal(450.0, rd.Height, 3);
            Assert.Equal(5.4369, rd.RotationRad, 4);
            TchTextRecord di = loaded.Texts.Single(t => t.Handle == "D1");
            Assert.Equal("TCH_DRAWINGINDEX", di.DxfClass);
            Assert.Equal("1", di.Text);
            Assert.Equal(560.0, di.Height, 3);
            TchTextRecord di2 = loaded.Texts.Single(t => t.Handle == "D1#2");
            Assert.Equal("A20", di2.Text);
            TchTextRecord di3 = loaded.Texts.Single(t => t.Handle == "D1#3");
            Assert.Equal("1:50", di3.Text);
            Assert.Equal(1450.0, di3.X, 2);
            TchTextRecord ip = loaded.Texts.Single(t => t.Handle == "I1");
            Assert.Equal("TCH_INDEXPOINTER", ip.DxfClass);
            Assert.Equal("UpText", ip.Text);
            Assert.Equal(350.0, ip.Height, 3);
            TchTextRecord ip2 = loaded.Texts.Single(t => t.Handle == "I1#2");
            Assert.Equal("DownText", ip2.Text);
            TchTextRecord ax = loaded.Texts.Single(t => t.Handle == "X1");
            Assert.Equal("TCH_AXIS_LABEL", ax.DxfClass);
            Assert.Equal("AXIS", ax.Layer);
            Assert.Equal("1-A", ax.Text);
            Assert.Equal(350.0, ax.Height, 3);
            TchTextRecord ax2 = loaded.Texts.Single(t => t.Handle == "X1#2");
            Assert.Equal("1-B", ax2.Text);
            TchTextRecord co = loaded.Texts.Single(t => t.Handle == "C1");
            Assert.Equal("TCH_COORD", co.DxfClass);
            Assert.Equal("COORD", co.Layer);
            Assert.Equal("X=1.000", co.Text);
            Assert.Equal(1050.0, co.Height, 3);
            TchTextRecord co2 = loaded.Texts.Single(t => t.Handle == "C1#2");
            Assert.Equal("Y=2.000", co2.Text);
            TchTextRecord em = loaded.Texts.Single(t => t.Handle == "E1");
            Assert.Equal("TCH_ERRORMSG", em.DxfClass);
            Assert.Equal("重合的墙体", em.Text);
            Assert.Equal("block:B1", em.Space);
            Assert.Equal(525.0, em.Height, 2);
            TchTextRecord nt = loaded.Texts.Single(t => t.Handle == "N1");
            Assert.Equal("TCH_NORTHTHUMB", nt.DxfClass);
            Assert.Equal("", nt.Text); // 空文本记录可往返（渲染跳过）
            Assert.Equal(700.0, nt.Height, 2);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_SourceChanged_ReturnsEmpty()
    {
        var (projectDir, source) = MakeSource();
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, SampleOverlay()));
            File.WriteAllText(source, "changed");
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_MissingOrCorrupt_ReturnsEmpty()
    {
        var (projectDir, source) = MakeSource();
        try
        {
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty); // 侧车缺失
            Directory.CreateDirectory(Path.Combine(projectDir, ".cadagent"));
            File.WriteAllText(Path.Combine(projectDir, ".cadagent", "tch-overlay.json"), "{not-json");
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty); // 损坏 fail-closed
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_MatchingEnvelopeButInvalidElements_ReturnsEmpty()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            // (a) 墙条目缺 Handle → 元素非法 → fail-closed Empty
            Assert.True(TchOverlayStore.Save(projectDir, source, SampleOverlay()));
            var wallBad = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            wallBad["walls"]![0]!["handle"] = "";
            File.WriteAllText(sidecarPath, wallBad.ToJsonString());
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);

            // (b) 墙 Polylines 为 null → 元素非法 → Empty
            Assert.True(TchOverlayStore.Save(projectDir, source, SampleOverlay()));
            var polyBad = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            polyBad["walls"]![0]!["polylines"] = null;
            File.WriteAllText(sidecarPath, polyBad.ToJsonString());
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);

            // (c) dim 记录缺 Handle → 元素非法 → Empty
            Assert.True(TchOverlayStore.Save(projectDir, source, SampleOverlay()));
            var dimBad = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            dimBad["dimRecords"]![0]!["handle"] = "";
            File.WriteAllText(sidecarPath, dimBad.ToJsonString());
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);

            // (d) text 元素字高非法（<=0）→ 整份 Empty（fail-closed）
            Assert.True(TchOverlayStore.Save(projectDir, source, SampleOverlay()));
            var textBad = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            textBad["texts"]![0]!["height"] = 0.0;
            File.WriteAllText(sidecarPath, textBad.ToJsonString());
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);

            // (e) 坏文本元素逐项：null 元素 / 空白 handle / 空白 DxfClass / Text=null / 负字高
            var corruptions = new (string Name, Action<JsonNode> Mutate)[]
            {
                ("null-element", root => root["texts"] = new JsonArray { null }),
                ("blank-handle", root => root["texts"]![0]!["handle"] = "   "),
                ("blank-class", root => root["texts"]![0]!["dxfClass"] = " "),
                ("null-text", root => root["texts"]![0]!["text"] = null),
                ("negative-height", root => root["texts"]![0]!["height"] = -1.0),
            };
            foreach (var (name, mutate) in corruptions)
            {
                Assert.True(TchOverlayStore.Save(projectDir, source, SampleOverlay()), name);
                var root = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
                mutate(root);
                File.WriteAllText(sidecarPath, root.ToJsonString());
                Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty, name);
            }
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutTexts_LoadsWallsAndDimsWithEmptyTexts()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, SampleOverlay()));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("texts"); // 模拟 PR #67 旧侧车
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Single(loaded.Walls);
            Assert.Single(loaded.DimRecords);
            Assert.Empty(loaded.Texts);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    private static TchOverlay OverlayWithOpening() => new(
        Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
    {
        Openings = new[]
        {
            new TchGeomRecord("286", "TCH_OPENING", "WINDOW", null,
                new[]
                {
                    new TchGeomPolyline(new[]
                    {
                        (102323.86, 290007.94), (102323.86, 290107.94),
                        (99623.86, 290107.94), (99623.86, 290007.94),
                    }, true),
                    new TchGeomPolyline(new[] { (0.0, 0.0), (1.0, 1.0) }, false),
                }),
        },
    };

    [Fact]
    public void SaveThenLoad_RoundTripsOpenings()
    {
        var (projectDir, source) = MakeSource();
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, OverlayWithOpening()));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.Walls);
            Assert.Empty(loaded.DimRecords);
            Assert.Empty(loaded.Texts);
            TchGeomRecord opening = Assert.Single(loaded.Openings);
            Assert.Equal("286", opening.Handle);
            Assert.Equal("TCH_OPENING", opening.DxfClass);
            Assert.Equal("WINDOW", opening.Layer);
            Assert.Null(opening.Space);
            Assert.Equal(2, opening.Polylines.Count);
            Assert.True(opening.Polylines[0].Closed);
            Assert.Equal(4, opening.Polylines[0].Points.Count);
            Assert.Equal(99623.86, opening.Polylines[0].Points[2].X, 2);
            Assert.Equal(290107.94, opening.Polylines[0].Points[2].Y, 2);
            Assert.False(opening.Polylines[1].Closed);
            Assert.Equal(2, opening.Polylines[1].Points.Count);
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutOpenings_LoadsEmptyOpenings()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, SampleOverlay()));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("openings"); // 模拟 Batch 13 旧侧车
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Single(loaded.Walls);
            Assert.Single(loaded.DimRecords);
            Assert.Equal(21, loaded.Texts.Count);
            Assert.Empty(loaded.Openings);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_ExplicitNullOpenings_TreatedAsEmptyOpenings()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, OverlayWithOpening()));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["openings"] = null;
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.Openings);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_InvalidOpeningEntries_ReturnsEmpty()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var corruptions = new (string Name, Action<JsonNode> Mutate)[]
            {
                ("null-element", root => root["openings"] = new JsonArray { null }),
                ("blank-handle", root => root["openings"]![0]!["handle"] = "  "),
                ("blank-class", root => root["openings"]![0]!["dxfClass"] = " "),
                ("null-polylines", root => root["openings"]![0]!["polylines"] = null),
                ("null-polyline", root => root["openings"]![0]!["polylines"] = new JsonArray { null }),
            };
            foreach (var (name, mutate) in corruptions)
            {
                Assert.True(TchOverlayStore.Save(projectDir, source, OverlayWithOpening()), name);
                var root = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
                mutate(root);
                File.WriteAllText(sidecarPath, root.ToJsonString());
                Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty, name);
            }
        }
        finally { Directory.Delete(projectDir, true); }
    }

    private static TchOverlay OverlayWithColumn() => new(
        Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
    {
        Columns = new[]
        {
            new TchGeomRecord("1169", "TCH_COLUMN", "COLUMN", null,
                new[]
                {
                    new TchGeomPolyline(new[]
                    {
                        (-43131.69, 71307.94), (-42431.69, 71307.94),
                        (-42431.69, 72007.94), (-43131.69, 72007.94),
                    }, true),
                    new TchGeomPolyline(new[] { (0.0, 0.0), (1.0, 1.0), (2.0, 2.0) }, false),
                }),
        },
    };

    [Fact]
    public void SaveThenLoad_RoundTripsColumns()
    {
        var (projectDir, source) = MakeSource();
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, OverlayWithColumn()));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.Walls);
            Assert.Empty(loaded.DimRecords);
            Assert.Empty(loaded.Texts);
            Assert.Empty(loaded.Openings);
            TchGeomRecord column = Assert.Single(loaded.Columns);
            Assert.Equal("1169", column.Handle);
            Assert.Equal("TCH_COLUMN", column.DxfClass);
            Assert.Equal("COLUMN", column.Layer);
            Assert.Null(column.Space);
            Assert.Equal(2, column.Polylines.Count);
            Assert.True(column.Polylines[0].Closed);
            Assert.Equal(4, column.Polylines[0].Points.Count);
            Assert.Equal(-43131.69, column.Polylines[0].Points[0].X, 2);
            Assert.Equal(72007.94, column.Polylines[0].Points[3].Y, 2);
            Assert.False(column.Polylines[1].Closed);
            Assert.Equal(3, column.Polylines[1].Points.Count);
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutColumns_LoadsEmptyColumns()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, OverlayWithColumn()));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("columns"); // 模拟 Batch 14 旧侧车
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.Columns);
            Assert.Empty(loaded.Walls);
            Assert.True(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_ExplicitNullColumns_TreatedAsEmptyColumns()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, OverlayWithColumn()));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["columns"] = null;
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.Columns);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_InvalidColumnEntries_ReturnsEmpty()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var corruptions = new (string Name, Action<JsonNode> Mutate)[]
            {
                ("null-element", root => root["columns"] = new JsonArray { null }),
                ("blank-handle", root => root["columns"]![0]!["handle"] = "  "),
                ("blank-class", root => root["columns"]![0]!["dxfClass"] = " "),
                ("null-polylines", root => root["columns"]![0]!["polylines"] = null),
                ("null-polyline", root => root["columns"]![0]!["polylines"] = new JsonArray { null }),
            };
            foreach (var (name, mutate) in corruptions)
            {
                Assert.True(TchOverlayStore.Save(projectDir, source, OverlayWithColumn()), name);
                var root = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
                mutate(root);
                File.WriteAllText(sidecarPath, root.ToJsonString());
                Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty, name);
            }
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_ExplicitNullTexts_TreatedAsEmptyTexts()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, SampleOverlay()));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["texts"] = null;
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Single(loaded.Walls);
            Assert.Empty(loaded.Texts);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    private static TchOverlay OverlayWithCurtainWall() => new(
        Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
    {
        CurtainWalls = new[]
        {
            new TchGeomRecord("1299", "TCH_CURTAIN_WALL", "WALL", null,
                new[]
                {
                    new TchGeomPolyline(new[]
                    {
                        (-49431.69, 62314.85), (-49400.0, 62280.0), (-49231.69, 62307.94),
                    }, false),
                    new TchGeomPolyline(new[] { (0.0, 0.0), (1.0, 1.0) }, false),
                }),
        },
    };

    [Fact]
    public void SaveThenLoad_RoundTripsCurtainWalls()
    {
        var (projectDir, source) = MakeSource();
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, OverlayWithCurtainWall()));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.Walls);
            Assert.Empty(loaded.DimRecords);
            Assert.Empty(loaded.Texts);
            Assert.Empty(loaded.Openings);
            Assert.Empty(loaded.Columns);
            TchGeomRecord curtain = Assert.Single(loaded.CurtainWalls);
            Assert.Equal("1299", curtain.Handle);
            Assert.Equal("TCH_CURTAIN_WALL", curtain.DxfClass);
            Assert.Equal("WALL", curtain.Layer);
            Assert.Null(curtain.Space);
            Assert.Equal(2, curtain.Polylines.Count);
            Assert.False(curtain.Polylines[0].Closed);
            Assert.Equal(3, curtain.Polylines[0].Points.Count);
            Assert.Equal(-49431.69, curtain.Polylines[0].Points[0].X, 2);
            Assert.Equal(62307.94, curtain.Polylines[0].Points[2].Y, 2);
            Assert.Equal(2, curtain.Polylines[1].Points.Count);
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutCurtainWalls_LoadsEmptyCurtainWalls()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, OverlayWithCurtainWall()));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("curtainWalls"); // 模拟 Batch 15 旧侧车
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.CurtainWalls);
            Assert.True(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_ExplicitNullCurtainWalls_TreatedAsEmptyCurtainWalls()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, OverlayWithCurtainWall()));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["curtainWalls"] = null;
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.CurtainWalls);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_InvalidCurtainWallEntries_ReturnsEmpty()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var corruptions = new (string Name, Action<JsonNode> Mutate)[]
            {
                ("null-element", root => root["curtainWalls"] = new JsonArray { null }),
                ("blank-handle", root => root["curtainWalls"]![0]!["handle"] = "  "),
                ("blank-class", root => root["curtainWalls"]![0]!["dxfClass"] = " "),
                ("null-polylines", root => root["curtainWalls"]![0]!["polylines"] = null),
                ("null-polyline", root => root["curtainWalls"]![0]!["polylines"] = new JsonArray { null }),
            };
            foreach (var (name, mutate) in corruptions)
            {
                Assert.True(TchOverlayStore.Save(projectDir, source, OverlayWithCurtainWall()), name);
                var root = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
                mutate(root);
                File.WriteAllText(sidecarPath, root.ToJsonString());
                Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty, name);
            }
        }
        finally { Directory.Delete(projectDir, true); }
    }

    private static TchOverlay OverlayWithSpace() => new(
        Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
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
                    new TchGeomPolyline(new[] { (10.0, 10.0), (20.0, 10.0), (20.0, 20.0) }, true),
                }),
        },
    };

    [Fact]
    public void SaveThenLoad_RoundTripsSpaces()
    {
        var (projectDir, source) = MakeSource();
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, OverlayWithSpace()));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.Walls);
            Assert.Empty(loaded.DimRecords);
            Assert.Empty(loaded.Texts);
            Assert.Empty(loaded.Openings);
            Assert.Empty(loaded.Columns);
            Assert.Empty(loaded.CurtainWalls);
            TchGeomRecord space = Assert.Single(loaded.Spaces);
            Assert.Equal("51B", space.Handle);
            Assert.Equal("TCH_SPACE", space.DxfClass);
            Assert.Equal("SPACE", space.Layer);
            Assert.Null(space.Space);
            Assert.Equal(2, space.Polylines.Count);
            Assert.True(space.Polylines[0].Closed);
            Assert.Equal(4, space.Polylines[0].Points.Count);
            Assert.Equal(107073.86, space.Polylines[0].Points[0].X, 2);
            Assert.Equal(171507.94, space.Polylines[0].Points[0].Y, 2);
            Assert.Equal(3, space.Polylines[1].Points.Count);
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutSpaces_LoadsEmptySpaces()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, OverlayWithSpace()));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("spaces"); // 模拟 Batch 16 旧侧车
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.Spaces);
            Assert.True(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_ExplicitNullSpaces_TreatedAsEmptySpaces()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            Assert.True(TchOverlayStore.Save(projectDir, source, OverlayWithSpace()));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["spaces"] = null;
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.Spaces);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_InvalidSpaceEntries_ReturnsEmpty()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var corruptions = new (string Name, Action<JsonNode> Mutate)[]
            {
                ("null-element", root => root["spaces"] = new JsonArray { null }),
                ("blank-handle", root => root["spaces"]![0]!["handle"] = "  "),
                ("blank-class", root => root["spaces"]![0]!["dxfClass"] = " "),
                ("null-polylines", root => root["spaces"]![0]!["polylines"] = null),
                ("null-polyline", root => root["spaces"]![0]!["polylines"] = new JsonArray { null }),
            };
            foreach (var (name, mutate) in corruptions)
            {
                Assert.True(TchOverlayStore.Save(projectDir, source, OverlayWithSpace()), name);
                var root = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
                mutate(root);
                File.WriteAllText(sidecarPath, root.ToJsonString());
                Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty, name);
            }
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsLineStairs()
    {
        var (projectDir, source) = MakeSource();
        try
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
                        }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            TchGeomRecord stair = Assert.Single(loaded.LineStairs);
            Assert.Equal("2D08", stair.Handle);
            Assert.Equal("TCH_LINESTAIR", stair.DxfClass);
            Assert.Equal("STAIR", stair.Layer);
            Assert.Equal(2, stair.Polylines.Count);
            Assert.False(stair.Polylines[0].Closed);
            Assert.Equal(2340.0, stair.Polylines[0].Points[1].Y, 6);
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutLineStairs_LoadsEmptyLineStairs()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                LineStairs = new[]
                {
                    new TchGeomRecord("2D08", "TCH_LINESTAIR", "STAIR", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("lineStairs");
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.LineStairs);
            Assert.True(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsSlabs()
    {
        var (projectDir, source) = MakeSource();
        try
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
                                (0.0, 0.0), (100.0, 0.0), (100.0, 100.0), (0.0, 100.0),
                            }, true),
                            new TchGeomPolyline(new[] { (10.0, 10.0), (20.0, 10.0), (20.0, 20.0) }, true),
                        }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            TchGeomRecord slab = Assert.Single(loaded.Slabs);
            Assert.Equal("52BA", slab.Handle);
            Assert.Equal("TCH_SLAB", slab.DxfClass);
            Assert.Equal("SLAB", slab.Layer);
            Assert.Equal(2, slab.Polylines.Count);
            Assert.True(slab.Polylines[0].Closed);
            Assert.Equal(4, slab.Polylines[0].Points.Count);
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutSlabs_LoadsEmptySlabs()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                Slabs = new[]
                {
                    new TchGeomRecord("52BA", "TCH_SLAB", "SLAB", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 10.0) }, true) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("slabs");
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.Slabs);
            Assert.True(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsRuptures()
    {
        var (projectDir, source) = MakeSource();
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                Ruptures = new[]
                {
                    new TchGeomRecord("1106", "TCH_RUPTURE", "RUPTURE", null,
                        new[]
                        {
                            new TchGeomPolyline(new[] { (0.0, 0.0), (37.5, 0.0), (463.93, 210.0) }, false),
                            new TchGeomPolyline(new[] { (10.0, 10.0), (20.0, 20.0) }, false),
                        }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            TchGeomRecord rupture = Assert.Single(loaded.Ruptures);
            Assert.Equal("1106", rupture.Handle);
            Assert.Equal("TCH_RUPTURE", rupture.DxfClass);
            Assert.Equal("RUPTURE", rupture.Layer);
            Assert.Equal(2, rupture.Polylines.Count);
            Assert.False(rupture.Polylines[0].Closed);
            Assert.Equal(3, rupture.Polylines[0].Points.Count);
            Assert.Equal(463.93, rupture.Polylines[0].Points[2].X, 2);
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutRuptures_LoadsEmptyRuptures()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                Ruptures = new[]
                {
                    new TchGeomRecord("1106", "TCH_RUPTURE", "RUPTURE", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("ruptures");
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.Ruptures);
            Assert.True(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    // —— Slabs / Ruptures / LineStairs 的「显式 null」与「非法元素整份降级」两档（镜像 Openings）——

    private static TchOverlay SampleOverlayWithSlab() => SampleOverlay() with
    {
        Slabs = new[]
        {
            new TchGeomRecord("52BA", "TCH_SLAB", "SLAB", null,
                new[]
                {
                    new TchGeomPolyline(new[]
                    {
                        (0.0, 0.0), (100.0, 0.0), (100.0, 100.0), (0.0, 100.0),
                    }, true),
                }),
        },
    };

    private static TchOverlay SampleOverlayWithRupture() => SampleOverlay() with
    {
        Ruptures = new[]
        {
            new TchGeomRecord("1106", "TCH_RUPTURE", "RUPTURE", null,
                new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (37.5, 0.0), (463.93, 210.0) }, false) }),
        },
    };

    private static TchOverlay SampleOverlayWithLineStair() => SampleOverlay() with
    {
        LineStairs = new[]
        {
            new TchGeomRecord("2D08", "TCH_LINESTAIR", "STAIR", null,
                new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (0.0, 2340.0) }, false) }),
        },
    };

    [Theory]
    [InlineData("slabs")]
    [InlineData("ruptures")]
    [InlineData("lineStairs")]
    public void Load_ExplicitNullSlabsRupturesLineStairs_TreatedAsEmptyList(string key)
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            TchOverlay sample = key switch
            {
                "slabs" => SampleOverlayWithSlab(),
                "ruptures" => SampleOverlayWithRupture(),
                _ => SampleOverlayWithLineStair(),
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, sample));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node[key] = null;
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            // 显式 null → 该 key 对应列表为空，但其它列表与 overlay 本身仍载入。
            switch (key)
            {
                case "slabs":
                    Assert.Empty(loaded.Slabs);
                    break;
                case "ruptures":
                    Assert.Empty(loaded.Ruptures);
                    break;
                default:
                    Assert.Empty(loaded.LineStairs);
                    break;
            }
            Assert.False(loaded.IsEmpty);
            Assert.Single(loaded.Walls);
            Assert.Single(loaded.DimRecords);
            Assert.Equal(21, loaded.Texts.Count);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Theory]
    [InlineData("slabs")]
    [InlineData("ruptures")]
    [InlineData("lineStairs")]
    public void Load_InvalidSlabRuptureLineStairEntries_ReturnsEmpty(string key)
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var corruptions = new (string Name, Action<JsonNode> Mutate)[]
            {
                ("null-element", root => root[key] = new JsonArray { null }),
                ("blank-handle", root => root[key]![0]!["handle"] = "  "),
                ("blank-class", root => root[key]![0]!["dxfClass"] = " "),
                ("null-polylines", root => root[key]![0]!["polylines"] = null),
                ("null-polyline", root => root[key]![0]!["polylines"] = new JsonArray { null }),
                ("null-point", root => root[key]![0]!["polylines"]![0]!["points"] = new JsonArray { null }),
            };
            foreach (var (name, mutate) in corruptions)
            {
                TchOverlay sample = key switch
                {
                    "slabs" => SampleOverlayWithSlab(),
                    "ruptures" => SampleOverlayWithRupture(),
                    _ => SampleOverlayWithLineStair(),
                };
                Assert.True(TchOverlayStore.Save(projectDir, source, sample), name);
                var root = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
                mutate(root);
                File.WriteAllText(sidecarPath, root.ToJsonString());
                // 任一坏元素 → ToGeomRecord 抛 → Load 的 catch 兜住 → 整份降级为 Empty。
                Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty, $"{key}/{name}");
            }
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsSpaceHatchMetadata()
    {
        var (projectDir, source) = MakeSource();
        try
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

            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));
            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            TchGeomRecord space = Assert.Single(loaded.Spaces);
            Assert.True(space.Hatch);
            Assert.True(space.HatchFill);
            Assert.Equal(25.0, space.HatchScale);
            Assert.Equal(0.5, space.HatchAngleRad);
            Assert.Equal(0xC0112233u, space.HatchTrueColor);
            Assert.Equal("HATCH", space.HatchLayer);
            Assert.Equal(2, space.Polylines.Count);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsRectStairs()
    {
        var (projectDir, source) = MakeSource();
        try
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
                        }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            TchGeomRecord stair = Assert.Single(loaded.RectStairs);
            Assert.Equal("5887", stair.Handle);
            Assert.Equal("TCH_RECTSTAIR", stair.DxfClass);
            Assert.Equal(2, stair.Polylines.Count);
            Assert.False(stair.Polylines[0].Closed);
            Assert.True(stair.Polylines[1].Closed);
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutRectStairs_KeepsWalls()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(
                new[] { new TchGeomRecord("29E", "TCH_WALL", "WALL", null,
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, false) }) },
                Array.Empty<TarchDecodedRecord>())
            {
                RectStairs = new[] { new TchGeomRecord("5887", "TCH_RECTSTAIR", "STAIR", null,
                    new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (0.0, 100.0) }, false) }) },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("rectStairs");
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Equal("29E", Assert.Single(loaded.Walls).Handle);
            Assert.Empty(loaded.RectStairs);
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_SidecarWithBadRectStairsElement_FailClosed()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                RectStairs = new[]
                {
                    new TchGeomRecord("5887", "TCH_RECTSTAIR", "STAIR", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (0.0, 100.0) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["rectStairs"]![0]!["dxfClass"] = "";
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.True(loaded.IsEmpty);
            Assert.Empty(loaded.RectStairs);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsHandrails()
    {
        var (projectDir, source) = MakeSource();
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                Handrails = new[]
                {
                    new TchGeomRecord("5215", "TCH_HANDRAIL", "HANDRAIL", null,
                        new[]
                        {
                            new TchGeomPolyline(new[] { (0.0, 0.0), (0.0, 100.0) }, false),
                            new TchGeomPolyline(new[] { (50.0, 0.0), (50.0, 100.0) }, false),
                            new TchGeomPolyline(new[] { (0.0, 0.0), (50.0, 0.0) }, false),
                        }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            TchGeomRecord rail = Assert.Single(loaded.Handrails);
            Assert.Equal("5215", rail.Handle);
            Assert.Equal("TCH_HANDRAIL", rail.DxfClass);
            Assert.Equal("HANDRAIL", rail.Layer);
            Assert.Equal(3, rail.Polylines.Count);
            Assert.All(rail.Polylines, pl => Assert.False(pl.Closed));
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutHandrails_LoadsEmptyHandrails()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                Handrails = new[]
                {
                    new TchGeomRecord("5215", "TCH_HANDRAIL", "HANDRAIL", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (0.0, 100.0) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("handrails");
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.Handrails);
            Assert.True(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsCableTrays()
    {
        var (projectDir, source) = MakeSource();
        try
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
                            new TchGeomPolyline(new[] { (-100.0, 0.0), (-100.0, 1000.0) }, false),
                        }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            TchGeomRecord tray = Assert.Single(loaded.CableTrays);
            Assert.Equal("101B804", tray.Handle);
            Assert.Equal("TCH_CABLETRY", tray.DxfClass);
            Assert.Equal("CABLETRAY_WEAK", tray.Layer);
            Assert.Equal(4, tray.Polylines.Count);
            Assert.All(tray.Polylines, pl => Assert.False(pl.Closed));
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutCableTrays_LoadsEmptyCableTrays()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                CableTrays = new[]
                {
                    new TchGeomRecord("101B804", "TCH_CABLETRY", "CABLETRAY_WEAK", null,
                        new[] { new TchGeomPolyline(new[] { (-100.0, 0.0), (-100.0, 1000.0) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("cableTrays");
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.CableTrays);
            Assert.True(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsEFittings()
    {
        var (projectDir, source) = MakeSource();
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                EFittings = new[]
                {
                    new TchGeomRecord("101BBA2", "TCH_EFITTING", "CABLETRAY_WEAK", null,
                        new[]
                        {
                            new TchGeomPolyline(new[] { (-120023.0, 253966.0), (-119323.0, 253966.0) }, false),
                            new TchGeomPolyline(new[] { (-119323.0, 253966.0), (-119323.0, 253266.0) }, false),
                        }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            TchGeomRecord fit = Assert.Single(loaded.EFittings);
            Assert.Equal("101BBA2", fit.Handle);
            Assert.Equal("TCH_EFITTING", fit.DxfClass);
            Assert.Equal("CABLETRAY_WEAK", fit.Layer);
            Assert.Equal(2, fit.Polylines.Count);
            Assert.All(fit.Polylines, pl => Assert.False(pl.Closed));
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutEFittings_LoadsEmptyEFittings()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                EFittings = new[]
                {
                    new TchGeomRecord("101BBA2", "TCH_EFITTING", "CABLETRAY_WEAK", null,
                        new[] { new TchGeomPolyline(new[] { (-120023.0, 253966.0), (-119323.0, 253966.0) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("eFittings");
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.EFittings);
            Assert.True(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_SidecarWithBadEFittingElement_FailClosed()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                EFittings = new[]
                {
                    new TchGeomRecord("101BBA2", "TCH_EFITTING", "CABLETRAY_WEAK", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["eFittings"]![0]!["dxfClass"] = "";
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.True(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsPipesAndPipeFittings()
    {
        var (projectDir, source) = MakeSource();
        try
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
                },
                PipeFittings = new[]
                {
                    new TchGeomRecord("17D2", "TCH_PIPEFITTING", "PIPE", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            TchGeomRecord pipe = Assert.Single(loaded.Pipes);
            Assert.Equal("1826", pipe.Handle);
            Assert.Equal("TCH_PIPE", pipe.DxfClass);
            Assert.Equal("PIPE", pipe.Layer);
            Assert.Single(pipe.Polylines);
            Assert.False(pipe.Polylines[0].Closed);
            Assert.Equal(2, pipe.Polylines[0].Points.Count);
            TchGeomRecord fitting = Assert.Single(loaded.PipeFittings);
            Assert.Equal("17D2", fitting.Handle);
            Assert.Equal("TCH_PIPEFITTING", fitting.DxfClass);
            Assert.Single(fitting.Polylines);
            Assert.Single(fitting.Polylines[0].Points);
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutPipesAndPipeFittings_LoadsEmpty()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                Pipes = new[]
                {
                    new TchGeomRecord("1826", "TCH_PIPE", "PIPE", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, false) }),
                },
                PipeFittings = new[]
                {
                    new TchGeomRecord("17D2", "TCH_PIPEFITTING", "PIPE", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("pipes");
            node.Remove("pipeFittings");
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.Pipes);
            Assert.Empty(loaded.PipeFittings);
            Assert.True(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_SidecarWithBadPipeElement_FailClosed()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                Pipes = new[]
                {
                    new TchGeomRecord("1826", "TCH_PIPE", "PIPE", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, false) }),
                },
                PipeFittings = new[]
                {
                    new TchGeomRecord("17D2", "TCH_PIPEFITTING", "PIPE", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["pipes"]![0]!["dxfClass"] = "";
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.True(loaded.IsEmpty);

            node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["pipes"]![0]!["dxfClass"] = "TCH_PIPE";
            node["pipeFittings"]![0]!["polylines"]![0]!["points"] = null;
            File.WriteAllText(sidecarPath, node.ToJsonString());

            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsPipeValvesFlangesAndDoubleLinePipes()
    {
        var (projectDir, source) = MakeSource();
        try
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
                            new TchGeomPolyline(new[] { (-50.0, 0.0), (-50.0, 100.0) }, false),
                            new TchGeomPolyline(new[] { (50.0, 0.0), (50.0, 100.0) }, false),
                        }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            TchGeomRecord valve = Assert.Single(loaded.PipeValves);
            Assert.Equal("24B3", valve.Handle);
            Assert.Equal("TCH_PIPEVALVE", valve.DxfClass);
            Assert.Single(valve.Polylines);
            Assert.Single(valve.Polylines[0].Points);
            TchGeomRecord flange = Assert.Single(loaded.Flanges);
            Assert.Equal("5D39", flange.Handle);
            Assert.Equal("TCH_FLANGE", flange.DxfClass);
            Assert.Single(flange.Polylines[0].Points);
            TchGeomRecord dlp = Assert.Single(loaded.DoubleLinePipes);
            Assert.Equal("5D36", dlp.Handle);
            Assert.Equal("TCH_DOUBLELINEPIPE", dlp.DxfClass);
            Assert.Equal(3, dlp.Polylines.Count);
            Assert.Equal(2, dlp.Polylines[0].Points.Count);
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutPipeValvesFlangesAndDoubleLinePipes_LoadsEmpty()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                PipeValves = new[]
                {
                    new TchGeomRecord("24B3", "TCH_PIPEVALVE", "PIPE", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0) }, false) }),
                },
                Flanges = new[]
                {
                    new TchGeomRecord("5D39", "TCH_FLANGE", "PIPE", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0) }, false) }),
                },
                DoubleLinePipes = new[]
                {
                    new TchGeomRecord("5D36", "TCH_DOUBLELINEPIPE", "PIPE", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (0.0, 10.0) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("pipeValves");
            node.Remove("flanges");
            node.Remove("doubleLinePipes");
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.PipeValves);
            Assert.Empty(loaded.Flanges);
            Assert.Empty(loaded.DoubleLinePipes);
            Assert.True(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_SidecarWithBadPipeValveFlangeAndDoubleLinePipeElement_FailClosed()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                PipeValves = new[]
                {
                    new TchGeomRecord("24B3", "TCH_PIPEVALVE", "PIPE", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0) }, false) }),
                },
                Flanges = new[]
                {
                    new TchGeomRecord("5D39", "TCH_FLANGE", "PIPE", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0) }, false) }),
                },
                DoubleLinePipes = new[]
                {
                    new TchGeomRecord("5D36", "TCH_DOUBLELINEPIPE", "PIPE", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (0.0, 10.0) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));

            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["pipeValves"]![0]!["dxfClass"] = "";
            File.WriteAllText(sidecarPath, node.ToJsonString());
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);

            node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["pipeValves"]![0]!["dxfClass"] = "TCH_PIPEVALVE";
            node["flanges"]![0]!["polylines"]![0]!["points"] = null;
            File.WriteAllText(sidecarPath, node.ToJsonString());
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);

            node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["flanges"]![0]!["polylines"]![0]!["points"] = new System.Text.Json.Nodes.JsonArray(
                new System.Text.Json.Nodes.JsonObject { ["x"] = 0.0, ["y"] = 0.0 });
            node["doubleLinePipes"]![0]!["polylines"] = null;
            File.WriteAllText(sidecarPath, node.ToJsonString());
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsEquipments()
    {
        var (projectDir, source) = MakeSource();
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                Equipments = new[]
                {
                    new TchGeomRecord("2C", "TCH_EQUIPMENT", "EQUIP", null,
                        new[] { new TchGeomPolyline(new[] { (106252.19, 69157.94) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            TchGeomRecord eq = Assert.Single(loaded.Equipments);
            Assert.Equal("2C", eq.Handle);
            Assert.Equal("TCH_EQUIPMENT", eq.DxfClass);
            Assert.Equal("EQUIP", eq.Layer);
            Assert.Single(eq.Polylines);
            Assert.False(eq.Polylines[0].Closed);
            Assert.Single(eq.Polylines[0].Points);
            Assert.Equal(106252.19, eq.Polylines[0].Points[0].X, 2);
            Assert.Equal(69157.94, eq.Polylines[0].Points[0].Y, 2);
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutEquipments_LoadsEmpty()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                Equipments = new[]
                {
                    new TchGeomRecord("2C", "TCH_EQUIPMENT", "EQUIP", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("equipments");
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.Equipments);
            Assert.True(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_SidecarWithBadEquipmentElement_FailClosed()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                Equipments = new[]
                {
                    new TchGeomRecord("2C", "TCH_EQUIPMENT", "EQUIP", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));

            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["equipments"]![0]!["dxfClass"] = "";
            File.WriteAllText(sidecarPath, node.ToJsonString());
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);

            node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["equipments"]![0]!["dxfClass"] = "TCH_EQUIPMENT";
            node["equipments"]![0]!["polylines"] = null;
            File.WriteAllText(sidecarPath, node.ToJsonString());
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsPathArraysAndBlockInserts()
    {
        var (projectDir, source) = MakeSource();
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                PathArrays = new[]
                {
                    new TchGeomRecord("3507", "TCH_PATH_ARRAY", "ARRAY", null,
                        new[]
                        {
                            new TchGeomPolyline(new[] { (405526.15, 41827.71), (409926.15, 41827.71) }, false),
                        }),
                },
                BlockInserts = new[]
                {
                    new TchGeomRecord("1173", "TCH_BLOCK_INSERT", "INSERT", null,
                        new[] { new TchGeomPolyline(new[] { (-43036.55, 68651.23) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            TchGeomRecord pa = Assert.Single(loaded.PathArrays);
            Assert.Equal("3507", pa.Handle);
            Assert.Equal("TCH_PATH_ARRAY", pa.DxfClass);
            Assert.Equal("ARRAY", pa.Layer);
            Assert.Single(pa.Polylines);
            Assert.False(pa.Polylines[0].Closed);
            Assert.Equal(2, pa.Polylines[0].Points.Count);
            Assert.Equal(405526.15, pa.Polylines[0].Points[0].X, 2);
            Assert.Equal(41827.71, pa.Polylines[0].Points[0].Y, 2);
            TchGeomRecord bi = Assert.Single(loaded.BlockInserts);
            Assert.Equal("1173", bi.Handle);
            Assert.Equal("TCH_BLOCK_INSERT", bi.DxfClass);
            Assert.Single(bi.Polylines);
            Assert.Single(bi.Polylines[0].Points);
            Assert.Equal(-43036.55, bi.Polylines[0].Points[0].X, 2);
            Assert.Equal(68651.23, bi.Polylines[0].Points[0].Y, 2);
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutPathArraysOrBlockInserts_LoadsEmpty()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                PathArrays = new[]
                {
                    new TchGeomRecord("3507", "TCH_PATH_ARRAY", "ARRAY", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, false) }),
                },
                BlockInserts = new[]
                {
                    new TchGeomRecord("1173", "TCH_BLOCK_INSERT", "INSERT", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("pathArrays");
            node.Remove("blockInserts");
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.PathArrays);
            Assert.Empty(loaded.BlockInserts);
            Assert.True(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_SidecarWithBadPathArrayOrBlockInsertElement_FailClosed()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                PathArrays = new[]
                {
                    new TchGeomRecord("3507", "TCH_PATH_ARRAY", "ARRAY", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, false) }),
                },
                BlockInserts = new[]
                {
                    new TchGeomRecord("1173", "TCH_BLOCK_INSERT", "INSERT", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0) }, false) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));

            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["pathArrays"]![0]!["dxfClass"] = "";
            File.WriteAllText(sidecarPath, node.ToJsonString());
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);

            node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["pathArrays"]![0]!["dxfClass"] = "TCH_PATH_ARRAY";
            node["pathArrays"]![0]!["polylines"] = null;
            File.WriteAllText(sidecarPath, node.ToJsonString());
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);

            node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["pathArrays"]![0]!["polylines"] = new JsonArray();
            node["blockInserts"]![0]!["dxfClass"] = "";
            File.WriteAllText(sidecarPath, node.ToJsonString());
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);

            node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["blockInserts"]![0]!["dxfClass"] = "TCH_BLOCK_INSERT";
            node["blockInserts"]![0]!["polylines"] = null;
            File.WriteAllText(sidecarPath, node.ToJsonString());
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsWaterTanksAndRects()
    {
        var (projectDir, source) = MakeSource();
        try
        {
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
                },
                Rects = new[]
                {
                    new TchGeomRecord("101C934", "TCH_RECT", "RECT", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 5.0), (0.0, 5.0) }, true) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            TchGeomRecord wt = Assert.Single(loaded.WaterTanks);
            Assert.Equal("5C43", wt.Handle);
            Assert.Equal("TCH_WATERTANK", wt.DxfClass);
            Assert.Equal("TANK", wt.Layer);
            Assert.Equal(2, wt.Polylines.Count);
            Assert.True(wt.Polylines[0].Closed);
            Assert.Equal(4, wt.Polylines[0].Points.Count);
            Assert.True(wt.Polylines[1].Closed);
            TchGeomRecord rc = Assert.Single(loaded.Rects);
            Assert.Equal("101C934", rc.Handle);
            Assert.Equal("TCH_RECT", rc.DxfClass);
            Assert.Equal("RECT", rc.Layer);
            Assert.Single(rc.Polylines);
            Assert.True(rc.Polylines[0].Closed);
            Assert.False(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_OldSidecarWithoutWaterTanksOrRects_LoadsEmpty()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                WaterTanks = new[]
                {
                    new TchGeomRecord("5C43", "TCH_WATERTANK", "TANK", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, true) }),
                },
                Rects = new[]
                {
                    new TchGeomRecord("101C934", "TCH_RECT", "RECT", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, true) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));
            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node.Remove("waterTanks");
            node.Remove("rects");
            File.WriteAllText(sidecarPath, node.ToJsonString());

            TchOverlay loaded = TchOverlayStore.Load(projectDir, source);

            Assert.Empty(loaded.WaterTanks);
            Assert.Empty(loaded.Rects);
            Assert.True(loaded.IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }

    [Fact]
    public void Load_SidecarWithBadWaterTankOrRectElement_FailClosed()
    {
        var (projectDir, source) = MakeSource();
        string sidecarPath = Path.Combine(projectDir, ".cadagent", "tch-overlay.json");
        try
        {
            var overlay = new TchOverlay(Array.Empty<TchGeomRecord>(), Array.Empty<TarchDecodedRecord>())
            {
                WaterTanks = new[]
                {
                    new TchGeomRecord("5C43", "TCH_WATERTANK", "TANK", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, true) }),
                },
                Rects = new[]
                {
                    new TchGeomRecord("101C934", "TCH_RECT", "RECT", null,
                        new[] { new TchGeomPolyline(new[] { (0.0, 0.0), (10.0, 0.0) }, true) }),
                },
            };
            Assert.True(TchOverlayStore.Save(projectDir, source, overlay));

            var node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["waterTanks"]![0]!["dxfClass"] = "";
            File.WriteAllText(sidecarPath, node.ToJsonString());
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);

            node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["waterTanks"]![0]!["dxfClass"] = "TCH_WATERTANK";
            node["waterTanks"]![0]!["polylines"] = null;
            File.WriteAllText(sidecarPath, node.ToJsonString());
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);

            node = JsonNode.Parse(File.ReadAllText(sidecarPath))!.AsObject();
            node["waterTanks"]![0]!["polylines"] = new JsonArray(
                new JsonObject
                {
                    ["points"] = new JsonArray(new JsonObject { ["x"] = 0.0, ["y"] = 0.0 }),
                    ["closed"] = true,
                });
            node["rects"]![0]!["dxfClass"] = "";
            File.WriteAllText(sidecarPath, node.ToJsonString());
            Assert.True(TchOverlayStore.Load(projectDir, source).IsEmpty);
        }
        finally { Directory.Delete(projectDir, true); }
    }
}
