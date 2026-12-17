using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;
using CSMath;

namespace CadAgent.Data.Tests;

public class EnvelopeExtractorTests : IDisposable
{
    private readonly string _path = DxfFixture.CreateTempDxf(doc =>
    {
        foreach (var n in new[] { "A-WALL", "HT-A-Door", "A-WINDOW", "A-STAIR", "A-EVTR" })
            doc.Layers.Add(new Layer(n));
        var wall = doc.Layers.First(l => l.Name == "A-WALL");
        var door = doc.Layers.First(l => l.Name == "HT-A-Door");
        var win = doc.Layers.First(l => l.Name == "A-WINDOW");
        var stair = doc.Layers.First(l => l.Name == "A-STAIR");
        var evtr = doc.Layers.First(l => l.Name == "A-EVTR");
        // 一道墙中间留 900 门洞缺口
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(3000, 0), Layer = wall });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(3900, 0), EndPoint = (XYZ)new XY(9000, 0), Layer = wall });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(3000, 0), EndPoint = (XYZ)new XY(3900, 0), Layer = door });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(1000, 3000), EndPoint = (XYZ)new XY(2500, 3000), Layer = win });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 5000), EndPoint = (XYZ)new XY(2000, 5000), Layer = stair });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 6000), EndPoint = (XYZ)new XY(2000, 6000), Layer = evtr });
    });

    public void Dispose() => File.Delete(_path);

    private ArchInfoContext Ctx() => ArchInfoContext.Build(DrawingSession.Load(_path), null,
        ArchRuleLoader.LoadYaml("""
routes:
  - { pattern: "A-WALL", target: wall }
  - { pattern: "HT-A-Door", target: door }
  - { pattern: "A-WINDOW", target: window }
  - { pattern: "A-STAIR", target: stair }
  - { pattern: "A-EVTR", target: elevator }
"""));

    [Fact]
    public void Extract_MapsLayersToKinds_WithBbox()
    {
        var r = EnvelopeExtractor.Extract(Ctx());
        Assert.Contains(r.Items, i => i.Kind == ArchElementKind.Wall && i.Layer == "A-WALL");
        Assert.Contains(r.Items, i => i.Kind == ArchElementKind.Door);
        Assert.Contains(r.Items, i => i.Kind == ArchElementKind.Window);
        Assert.Contains(r.Items, i => i.Kind == ArchElementKind.Stair);
        Assert.Contains(r.Items, i => i.Kind == ArchElementKind.Elevator);
        Assert.All(r.Items, i => Assert.NotNull(i.Bbox));
    }

    [Fact]
    public void Extract_CollinearWallGap_BecomesOpening()
    {
        var r = EnvelopeExtractor.Extract(Ctx());
        var openings = r.Items.Where(i => i.Kind == ArchElementKind.Opening).ToList();
        Assert.Single(openings);
        Assert.Equal(900, openings[0].Bbox!.MaxX - openings[0].Bbox!.MinX, 3);
    }

    [Fact]
    public void Extract_GapOutsideRange_IsNotOpening()
    {
        // 缺口 > GapMax（4000）不算洞口（避免把房间隔断误判成门洞）
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Layers.Add(new Layer("A-WALL"));
            var wall = doc.Layers.First(l => l.Name == "A-WALL");
            doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(1000, 0), Layer = wall });
            doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(9000, 0), EndPoint = (XYZ)new XY(10000, 0), Layer = wall });
        });
        try
        {
            var ctx = ArchInfoContext.Build(DrawingSession.Load(path), null,
                ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"A-WALL\", target: wall }"));
            Assert.DoesNotContain(EnvelopeExtractor.Extract(ctx).Items, i => i.Kind == ArchElementKind.Opening);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Extract_CollinearWallGapAcrossSheets_NotAnOpening()
    {
        // I-2（不变量 3）：两幅面同坐标（y=500）墙段跨幅间隙 1300 ∈ GapMin..GapMax 也不得跨幅造洞口。
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            DxfFixture.AddSideBySideFrames(doc);
            doc.Layers.Add(new Layer("A-WALL"));
            var wall = doc.Layers.First(l => l.Name == "A-WALL");
            doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(100, 500), EndPoint = (XYZ)new XY(800, 500), Layer = wall });
            doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(2100, 500), EndPoint = (XYZ)new XY(2800, 500), Layer = wall });
        });
        try
        {
            var ctx = ArchInfoContext.Build(DrawingSession.Load(path), null,
                ArchRuleLoader.LoadYaml("routes:\n  - { pattern: \"A-WALL\", target: wall }"));
            Assert.DoesNotContain(EnvelopeExtractor.Extract(ctx).Items, i => i.Kind == ArchElementKind.Opening);
        }
        finally { File.Delete(path); }
    }
}
