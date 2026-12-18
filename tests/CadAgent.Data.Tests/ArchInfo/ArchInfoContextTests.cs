using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;
using CSMath;

namespace CadAgent.Data.Tests;

public class ArchInfoContextTests : IDisposable
{
    private readonly string _path = DxfFixture.CreateTempDxf(doc =>
    {
        doc.Layers.Add(new Layer("A-WALL"));
        doc.Layers.Add(new Layer("RANDOM_LAYER"));
        var wall = doc.Layers.First(l => l.Name == "A-WALL");
        var rnd = doc.Layers.First(l => l.Name == "RANDOM_LAYER");
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 0), EndPoint = (XYZ)new XY(6000, 0), Layer = wall });
        doc.Entities.Add(new TextEntity { InsertPoint = (XYZ)new XY(0, 100), Value = "±0.000", Height = 300, Layer = wall });
        doc.Entities.Add(new MText { InsertPoint = (XYZ)new XY(0, 200), Value = "商铺", Height = 300, Layer = rnd });
        doc.Entities.Add(new Line { StartPoint = (XYZ)new XY(0, 300), EndPoint = (XYZ)new XY(100, 300), Layer = rnd });
    });

    public void Dispose() => File.Delete(_path);

    private static ArchRuleSet Rules() => ArchRuleLoader.LoadYaml(
        "routes:\n  - { pattern: \"A-WALL\", target: wall }");

    [Fact]
    public void Build_OriginalNull_IsDegraded_AndWalksEntities()
    {
        var ctx = ArchInfoContext.Build(DrawingSession.Load(_path), original: null, Rules());
        Assert.Equal(ArchCoverage.Degraded, ctx.Coverage);
        Assert.Equal(4, ctx.Walked.Count);
        Assert.Equal(0, ctx.Residuals.OriginalTchCount);
    }

    [Fact]
    public void Build_UnroutedLayers_GoToWarnings_NotSilentlyDropped()
    {
        var ctx = ArchInfoContext.Build(DrawingSession.Load(_path), original: null, Rules());
        Assert.Contains(ctx.Warnings, w => w.Contains("RANDOM_LAYER"));
        Assert.DoesNotContain(ctx.Warnings, w => w.Contains("未列出"));   // 未截断时无尾账
    }

    [Fact]
    public void Build_UnroutedLayersBeyondTop10_TailAccountingLine_NotSilentlyDropped()
    {
        // I-5：12 个未路由层（实体数 1..12）→ Top10 列 10 层 + 尾账「另有 2 层（3 实体）未列出」。
        var path = DxfFixture.CreateTempDxf(doc =>
        {
            for (var n = 1; n <= 12; n++)
            {
                var layer = new Layer($"L{n:D2}");
                doc.Layers.Add(layer);
                for (var i = 0; i < n; i++)
                    doc.Entities.Add(new Line
                    {
                        StartPoint = (XYZ)new XY(i * 10, n * 100),
                        EndPoint = (XYZ)new XY(i * 10 + 5, n * 100),
                        Layer = layer,
                    });
            }
        });
        try
        {
            var ctx = ArchInfoContext.Build(DrawingSession.Load(path), original: null, Rules());
            Assert.Contains(ctx.Warnings, w => w == "另有 2 层（3 实体）未列出");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Build_ResidualRatio_Above10Percent_IsPartial_AtOrBelow_IsExploded()
    {
        var orig = DrawingSession.Load(_path);
        var exploded = DrawingSession.Load(_path);
        // 注入 census：Build 只读 Unparsed.Classes/TotalCount，这里用测试缝覆盖计数
        var ctxPartial = ArchInfoContext.Build(exploded, orig, Rules(),
            censusOverride: new ArchResiduals(2177, 300, Array.Empty<ArchResidualClass>()));
        Assert.Equal(ArchCoverage.Partial, ctxPartial.Coverage);

        var ctxExploded = ArchInfoContext.Build(exploded, orig, Rules(),
            censusOverride: new ArchResiduals(2177, 110, Array.Empty<ArchResidualClass>()));
        Assert.Equal(ArchCoverage.Exploded, ctxExploded.Coverage);

        // 恰好 10%：R2「严格大于」边界钉（> → >= 变异必须在此红）
        var ctxBoundary = ArchInfoContext.Build(exploded, orig, Rules(),
            censusOverride: new ArchResiduals(2000, 200, Array.Empty<ArchResidualClass>()));
        Assert.Equal(ArchCoverage.Exploded, ctxBoundary.Coverage);
    }

    [Fact]
    public void ArchText_TryGet_ReadsTextMTextAndAttribute()
    {
        Assert.Equal("±0.000", ArchText.TryGet(new TextEntity { Value = "±0.000" }));
        Assert.Equal("商铺", ArchText.TryGet(new MText { Value = "商铺" }));
        Assert.Equal("M1", ArchText.TryGet(new AttributeEntity { Value = "M1" }));
        Assert.Null(ArchText.TryGet(new Line()));
    }
}
