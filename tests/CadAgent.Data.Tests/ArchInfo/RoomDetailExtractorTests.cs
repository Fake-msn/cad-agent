using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;
using CSMath;

namespace CadAgent.Data.Tests;

public class RoomDetailExtractorTests : IDisposable
{
    private readonly string _path = DxfFixture.CreateTempDxf(doc =>
    {
        doc.Layers.Add(new Layer("A-SPACE"));
        doc.Layers.Add(new Layer("面积计算"));
        var space = doc.Layers.First(l => l.Name == "A-SPACE");
        var area = doc.Layers.First(l => l.Name == "面积计算");
        // 房名 + 面积紧邻配对（16#1116 先例）
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 0), Value = "商铺", Height = 300, Layer = space });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(600, 0), Value = "61.64", Height = 300, Layer = area });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(50000, 0), Value = "变配电室", Height = 300, Layer = space });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(50600, 0), Value = "12.50", Height = 300, Layer = area });
        // 无面积、无闭合多段线 → 未归属
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(90000, 0), Value = "卫生间预留点位", Height = 300, Layer = space });
    });

    public void Dispose() => File.Delete(_path);

    private ArchInfoContext Ctx() => ArchInfoContext.Build(DrawingSession.Load(_path), null,
        ArchRuleLoader.LoadYaml("""
routes:
  - { pattern: "A-SPACE", target: roomLabel }
  - { pattern: "面积计算", target: roomArea }
roomKeywords:
  - { keyword: "变配电", function: electricalRoom, electricalRelevant: true }
  - { keyword: "商铺", function: shop }
"""));

    [Fact]
    public void Extract_PairsNameWithNearestArea_AndClassifies()
    {
        var r = RoomDetailExtractor.Extract(Ctx());
        var shop = r.Rooms.Single(x => x.Name == "商铺");
        Assert.Equal(61.64, shop.AreaM2!.Value, 2);
        Assert.Equal(RoomFunction.Shop, shop.Function);
        Assert.False(shop.ElectricalRelevant);

        var elec = r.Rooms.Single(x => x.Name == "变配电室");
        Assert.Equal(RoomFunction.ElectricalRoom, elec.Function);
        Assert.True(elec.ElectricalRelevant);
    }

    [Fact]
    public void Extract_NameWithoutArea_GoesToUnassigned_NotDropped()
    {
        var r = RoomDetailExtractor.Extract(Ctx());
        Assert.Contains("卫生间预留点位", r.UnassignedTexts);
        Assert.DoesNotContain(r.Rooms, x => x.Name == "卫生间预留点位");
    }

    [Fact]
    public void Extract_ClosedPolylineOnRoomAreaLayer_ProvidesGeometricAreaFallback()
    {
        // 几何兜底：房名落在闭合多段线内时，面积=多边形面积（mm²→m²）
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Layers.Add(new Layer("A-SPACE"));
            doc.Layers.Add(new Layer("面积计算"));
            var space = doc.Layers.First(l => l.Name == "A-SPACE");
            var area = doc.Layers.First(l => l.Name == "面积计算");
            var poly = new LwPolyline { Layer = area, IsClosed = true };
            poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(0, 0) });
            poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(4000, 0) });
            poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(4000, 2500) });
            poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(0, 2500) });
            doc.Entities.Add(poly);
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(1000, 1000), Value = "办公", Height = 300, Layer = space });
        });
        try
        {
            var ctx = ArchInfoContext.Build(DrawingSession.Load(path), null,
                ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"A-SPACE\", target: roomLabel }\n  - { pattern: \"面积计算\", target: roomArea }"));
            var room = RoomDetailExtractor.Extract(ctx).Rooms.Single(x => x.Name == "办公");
            Assert.Equal(10.0, room.AreaM2!.Value, 2);   // 4000×2500 mm² = 10 m²
            Assert.Equal(Provenance.GeometryInference, room.Provenance);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Extract_AreaTextConsumedOnce_TwoNamesOneArea_SecondGoesUnassigned()
    {
        // 不变量 3「不造」：两个房名落在同一面积文字 MaxPairDistance 内时，面积只消费一次，
        // 第二个房名不得复用同一面积文字（无闭合多段线 → 走 UnassignedTexts 原路径）。
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Layers.Add(new Layer("A-SPACE"));
            doc.Layers.Add(new Layer("面积计算"));
            var space = doc.Layers.First(l => l.Name == "A-SPACE");
            var area = doc.Layers.First(l => l.Name == "面积计算");
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 0), Value = "商铺", Height = 300, Layer = space });
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(500, 0), Value = "600", Height = 300, Layer = area });
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(1000, 0), Value = "办公", Height = 300, Layer = space });
        });
        try
        {
            var ctx = ArchInfoContext.Build(DrawingSession.Load(path), null,
                ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"A-SPACE\", target: roomLabel }\n  - { pattern: \"面积计算\", target: roomArea }"));
            var r = RoomDetailExtractor.Extract(ctx);
            Assert.Single(r.Rooms);                       // 恰一条 Rooms 带该面积
            var room = r.Rooms[0];
            Assert.Equal(600.0, room.AreaM2!.Value, 2);
            Assert.Equal(1, r.Rooms.Count(x => x.AreaM2 is not null && Math.Abs(x.AreaM2.Value - 600.0) < 0.01)); // 面积不重复出现于两个房间
            var otherName = room.Name == "商铺" ? "办公" : "商铺";
            Assert.Contains(otherName, r.UnassignedTexts);   // 另一房名进未归属
            Assert.DoesNotContain(r.Rooms, x => x.Name == otherName);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Extract_NumericRoomLabel_GoesToUnassigned_NotDropped()
    {
        // 不变量 3「不吞」：RoomLabel 层纯数字文本（如房间编号「101」）不猜语义，原文进 UnassignedTexts。
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Layers.Add(new Layer("A-SPACE"));
            var space = doc.Layers.First(l => l.Name == "A-SPACE");
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 0), Value = "101", Height = 300, Layer = space });
        });
        try
        {
            var ctx = ArchInfoContext.Build(DrawingSession.Load(path), null,
                ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"A-SPACE\", target: roomLabel }\n  - { pattern: \"面积计算\", target: roomArea }"));
            var r = RoomDetailExtractor.Extract(ctx);
            Assert.Contains("101", r.UnassignedTexts);
            Assert.DoesNotContain(r.Rooms, x => x.Name == "101");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Extract_AreaTextOnOtherSheet_NotPaired_NameGoesUnassigned()
    {
        // I-2（不变量 3）：跨幅面不配对——房名/面积文字分居两幅面、距离 1100 < MaxPairDistance
        // 也不得配对造面积；面积文字不被消费，房名走 UnassignedTexts 原路径。
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            DxfFixture.AddSideBySideFrames(doc);
            doc.Layers.Add(new Layer("A-SPACE"));
            doc.Layers.Add(new Layer("面积计算"));
            var space = doc.Layers.First(l => l.Name == "A-SPACE");
            var area = doc.Layers.First(l => l.Name == "面积计算");
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(950, 350), Value = "商铺", Height = 300, Layer = space });
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(2050, 350), Value = "61.64", Height = 300, Layer = area });
        });
        try
        {
            var ctx = ArchInfoContext.Build(DrawingSession.Load(path), null,
                ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"A-SPACE\", target: roomLabel }\n  - { pattern: \"面积计算\", target: roomArea }"));
            var r = RoomDetailExtractor.Extract(ctx);
            Assert.Empty(r.Rooms);
            Assert.Contains("商铺", r.UnassignedTexts);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Extract_PolylineOnOtherSheet_NotUsedAsAreaFallback()
    {
        // I-2（不变量 3）：多边形兜底同限同幅面——多段线锚点在 sheet1、几何横跨盖住 sheet2 房名，
        // 不得跨幅面兜底造面积。
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            DxfFixture.AddSideBySideFrames(doc);
            doc.Layers.Add(new Layer("A-SPACE"));
            doc.Layers.Add(new Layer("面积计算"));
            var space = doc.Layers.First(l => l.Name == "A-SPACE");
            var area = doc.Layers.First(l => l.Name == "面积计算");
            var poly = new LwPolyline { Layer = area, IsClosed = true };
            poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(100, 100) });   // 锚点 → sheet1
            poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(2500, 100) });
            poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(2500, 600) });
            poly.Vertices.Add(new LwPolyline.Vertex { Location = new XY(100, 600) });
            doc.Entities.Add(poly);
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(2050, 350), Value = "办公", Height = 300, Layer = space }); // sheet2
        });
        try
        {
            var ctx = ArchInfoContext.Build(DrawingSession.Load(path), null,
                ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"A-SPACE\", target: roomLabel }\n  - { pattern: \"面积计算\", target: roomArea }"));
            var r = RoomDetailExtractor.Extract(ctx);
            Assert.Empty(r.Rooms);
            Assert.Contains("办公", r.UnassignedTexts);
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData(4999.0, true)]   // MaxPairDistance-1：配对成功
    [InlineData(5000.0, true)]   // 恰 MaxPairDistance：配对成功（边界含端点）
    [InlineData(5001.0, false)]  // MaxPairDistance+1：不配对，房名进 UnassignedTexts
    public void Extract_AreaTextAtPairDistanceBoundary_PairsOnlyWithinInclusiveRange(double dist, bool expectPaired)
    {
        // 配对距离边界 ±1：面积文字距房名 4999/5000/5001——恰 5000 必须配对，
        // 5001 不得配对（房名进 UnassignedTexts 原路径，不变量 3 不猜）。
        // 变异自检：`Dist <= MaxPairDistance` 改 `<` → 5000 点红。
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Layers.Add(new Layer("A-SPACE"));
            doc.Layers.Add(new Layer("面积计算"));
            var space = doc.Layers.First(l => l.Name == "A-SPACE");
            var area = doc.Layers.First(l => l.Name == "面积计算");
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 0), Value = "商铺", Height = 300, Layer = space });
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(dist, 0), Value = "61.64", Height = 300, Layer = area });
        });
        try
        {
            var ctx = ArchInfoContext.Build(DrawingSession.Load(path), null,
                ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"A-SPACE\", target: roomLabel }\n  - { pattern: \"面积计算\", target: roomArea }"));
            var r = RoomDetailExtractor.Extract(ctx);
            if (expectPaired)
            {
                var room = r.Rooms.Single(x => x.Name == "商铺");
                Assert.Equal(61.64, room.AreaM2!.Value, 2);
                Assert.Empty(r.UnassignedTexts);
            }
            else
            {
                Assert.Empty(r.Rooms);
                Assert.Contains("商铺", r.UnassignedTexts);
            }
        }
        finally { File.Delete(path); }
    }

    [Theory]
    [InlineData("61.64m2")]
    [InlineData("61.64㎡")]
    [InlineData("61.64m²")]
    [InlineData("61.64M2")]   // 大小写变体
    public void Extract_AreaSuffixEquivalence_AllVariantsParseToSameAreaM2(string areaText)
    {
        // 面积后缀等价类："m2"/"㎡"/"m²"（含大小写）四形态均解析 AreaM2=61.64。
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Layers.Add(new Layer("A-SPACE"));
            doc.Layers.Add(new Layer("面积计算"));
            var space = doc.Layers.First(l => l.Name == "A-SPACE");
            var area = doc.Layers.First(l => l.Name == "面积计算");
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 0), Value = "商铺", Height = 300, Layer = space });
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(600, 0), Value = areaText, Height = 300, Layer = area });
        });
        try
        {
            var ctx = ArchInfoContext.Build(DrawingSession.Load(path), null,
                ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"A-SPACE\", target: roomLabel }\n  - { pattern: \"面积计算\", target: roomArea }"));
            var room = RoomDetailExtractor.Extract(ctx).Rooms.Single(x => x.Name == "商铺");
            Assert.Equal(61.64, room.AreaM2!.Value, 2);
        }
        finally { File.Delete(path); }
    }
}
