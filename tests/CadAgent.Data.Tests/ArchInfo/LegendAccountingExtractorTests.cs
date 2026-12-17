using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;
using CSMath;

namespace CadAgent.Data.Tests;

public class LegendAccountingExtractorTests : IDisposable
{
    private readonly string _path = DxfFixture.CreateTempDxf(doc =>
    {
        foreach (var n in new[] { "0-0-BORD", "A-WINDOW-TEXT" }) doc.Layers.Add(new Layer(n));
        var bord = doc.Layers.First(l => l.Name == "0-0-BORD");
        var mark = doc.Layers.First(l => l.Name == "A-WINDOW-TEXT");
        // 图框区（y<2000 为图框区）：定义行
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(10000, 0), Layer = bord });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 2000), EndPoint = (XYZ)new XY(10000, 2000), Layer = bord });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(100, 1000), Value = "M1 900x2100 6", Height = 200, Layer = bord });
        // 图中实例（y>2000）：M1×3、C2×1（C2 无定义）
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(1000, 5000), Value = "M1", Height = 200, Layer = mark });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(2000, 5000), Value = "M1", Height = 200, Layer = mark });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(3000, 5000), Value = "M1", Height = 200, Layer = mark });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(4000, 5000), Value = "C2", Height = 200, Layer = mark });
    });

    public void Dispose() => File.Delete(_path);

    private ArchInfoContext Ctx() => ArchInfoContext.Build(DrawingSession.Load(_path), null,
        ArchRuleLoader.LoadYaml("""
routes:
  - { pattern: "0-0-BORD", target: titleBlock }
  - { pattern: "A-WINDOW-TEXT", target: window }
"""));

    [Fact]
    public void Extract_ParsesDefFromTitleBlock_WithDeclaredCount()
    {
        var def = LegendAccountingExtractor.Extract(Ctx()).Defs.Single(d => d.Code == "M1");
        Assert.Equal(6, def.DeclaredCount);
        Assert.Contains("900x2100", def.Description);
    }

    [Fact]
    public void Extract_CountsInstancesOutsideTitleBlock_AndDisclosesDelta()
    {
        var inst = LegendAccountingExtractor.Extract(Ctx()).Instances.Single(i => i.Code == "M1");
        Assert.Equal(3, inst.Count);
        Assert.Equal(6, inst.DeclaredCount);
        Assert.Equal(-3, inst.Delta);
        Assert.NotEmpty(inst.SampleHandles);
    }

    [Fact]
    public void Extract_UndefinedCodeInDrawing_GoesToWarnings()
    {
        var r = LegendAccountingExtractor.Extract(Ctx());
        Assert.Contains(r.Warnings, w => w.Contains("C2"));
        Assert.DoesNotContain(r.Instances, i => i.Code == "C2");
    }

    [Fact]
    public void Extract_SizeOnlyDefLine_DoesNotFabricateDeclaredCount()
    {
        // 夹具：图框区定义行 "C2 1500x1200"（无显式计数）+ 框外一个 "C2" 实例
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Layers.Add(new Layer("0-0-BORD"));
            doc.Layers.Add(new Layer("A-WINDOW-TEXT"));
            var bord = doc.Layers.First(l => l.Name == "0-0-BORD");
            var mark = doc.Layers.First(l => l.Name == "A-WINDOW-TEXT");
            doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(10000, 0), Layer = bord });
            doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 2000), EndPoint = (XYZ)new XY(10000, 2000), Layer = bord });
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(100, 1000), Value = "C2 1500x1200", Height = 200, Layer = bord });
            doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(1000, 5000), Value = "C2", Height = 200, Layer = mark });
        });
        try
        {
            var r = LegendAccountingExtractor.Extract(ArchInfoContext.Build(DrawingSession.Load(path), null,
                ArchRuleLoader.LoadYaml("""
routes:
  - { pattern: "0-0-BORD", target: titleBlock }
  - { pattern: "A-WINDOW-TEXT", target: window }
""")));
            var def = r.Defs.Single(d => d.Code == "C2");
            Assert.Null(def.DeclaredCount);                                    // 不得把 1200 当声明数
            Assert.Contains("1500x1200", def.Description);                      // 尺寸留在 Description
            var inst = r.Instances.Single(i => i.Code == "C2");
            Assert.Null(inst.Delta);
        }
        finally { File.Delete(path); }
    }
}
