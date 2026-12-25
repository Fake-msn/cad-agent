using CadAgent.Core.Cad.DimAudit;
using CadAgent.Core.Cad.Scene;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.DimAudit;

namespace CadAgent.Data.Tests.DimAudit;

public class DimGeomAdapterTarchTests
{
    private static TarchDecodedRecord Rec(string handle, TchDimensionRunView? run) => new(
        handle, "TCH_DIMENSION2", TarchEntityKind.Dimension, "DIM", null,
        Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(),
        "stream", 0, Array.Empty<string>(), run);

    [Fact]
    public void AdaptTarch_SingleSegment_MapsAnchorAxisAndShown()
    {
        var run = new TchDimensionRunView(100, 200, Math.PI / 2, 50, 100, Dimension2ScaleSource.Raw,
            new[] { 3000.0 }, new[] { "3000" }, null);
        var (dims, warnings) = DimGeomAdapter.AdaptTarch(new[] { Rec("A1", run) });
        var d = Assert.Single(dims);
        Assert.Equal("A1", d.Handle);
        Assert.Equal(3000.0, d.MeasuredCad, 6);
        Assert.Equal("3000", d.Shown);
        Assert.Equal(3000.0, d.ParsedShown!.Value, 6);
        Assert.Equal(0.0, d.AxisU.X, 9); Assert.Equal(1.0, d.AxisU.Y, 9);
        Assert.Equal(100.0, d.DefPoint1.X, 9); Assert.Equal(200.0, d.DefPoint1.Y, 9);
        // 勘误（brief 原文 0.0 为笔误）：R-7 p2 = anchor + axis*(acc+seg) = (100,200)+(0,1)*3000 = (100,3200)；
        // 同测试下方 text_xy 断言 (100,1700)+(−50,0) 的段中点 (100,1700) 亦以 p2.X=100 为前提。
        Assert.Equal(100.0, d.DefPoint2.X, 9); Assert.Equal(3200.0, d.DefPoint2.Y, 9);
        // normal=(-1,0)（axis=(0,1)）→ dim_line_point = anchor + normal*50 = (50,200)
        Assert.Equal(50.0, d.DimLinePoint.X, 9); Assert.Equal(200.0, d.DimLinePoint.Y, 9);
        // text_xy = 段中点 + (dimLinePoint−anchor) = (100,1700)+(−50,0) = (50,1700)
        Assert.Equal(50.0, d.TextXy.X, 9); Assert.Equal(1700.0, d.TextXy.Y, 9);
        Assert.Empty(warnings);
    }

    [Fact]
    public void AdaptTarch_MultiSegment_ExpandsChain()
    {
        var run = new TchDimensionRunView(0, 0, 0, null, null, null,
            new[] { 1000.0, 2000.0 }, new[] { "1000", "2000" }, null);
        var (dims, _) = DimGeomAdapter.AdaptTarch(new[] { Rec("A2", run) });
        Assert.Equal(2, dims.Count);
        Assert.Equal("1000", dims[0].Shown);
        Assert.Equal("2000", dims[1].Shown);
        Assert.Equal(1000.0, dims[1].DefPoint1.X, 9);
        Assert.Equal(3000.0, dims[1].DefPoint2.X, 9);
        Assert.Equal(0.0, dims[0].DimLinePoint.X, 9);   // 偏移缺失 → dim_line_point = anchor
    }

    [Fact]
    public void AdaptTarch_LabelCountMismatch_NoGuessing_ShownEmptyAndWarned()
    {
        var run = new TchDimensionRunView(0, 0, 0, 0, null, null,
            new[] { 1000.0, 2000.0 }, new[] { "1000" }, null);
        var (dims, warnings) = DimGeomAdapter.AdaptTarch(new[] { Rec("A3", run) });
        Assert.Equal(2, dims.Count);
        Assert.All(dims, d => { Assert.Equal("", d.Shown); Assert.Null(d.ParsedShown); });
        Assert.Contains(warnings, w => w.Contains("dim2 标注文本与段数不匹配（A3）"));
    }

    [Fact]
    public void AdaptTarch_NonFiniteSegment_DroppedWithWarning()
    {
        var run = new TchDimensionRunView(0, 0, 0, 0, null, null,
            new[] { double.NaN, 2000.0 }, Array.Empty<string>(), null);
        var (dims, warnings) = DimGeomAdapter.AdaptTarch(new[] { Rec("A4", run) });
        Assert.Single(dims);
        Assert.Contains(warnings, w => w.Contains("dim2 段长非有限（A4）"));
    }

    [Fact]
    public void AdaptTarch_MissingDirection_DropsRecordWithWarning()
    {
        var run = new TchDimensionRunView(0, 0, null, 0, null, null, new[] { 1.0 }, Array.Empty<string>(), null);
        var (dims, warnings) = DimGeomAdapter.AdaptTarch(new[] { Rec("A5", run) });
        Assert.Empty(dims);
        Assert.Contains(warnings, w => w.Contains("dim2 方向缺失（A5）"));
    }

    [Fact]
    public void Merge_DedupesByHandle_TchWins_AndWarnsOnlyOnDisagreement()
    {
        DimGeomRecord D(string h, string shown) => new(h, "DIM", new Vec2(0, 0), new Vec2(0, 0), new Vec2(0, 100),
            new Vec2(0, 100), new Vec2(0, 1), shown, 100, 100);
        var (dims, c, w) = DimGeomAdapter.Merge(new[] { D("AA", "5000"), D("BB", "700") }, new[] { D("aa", "100") }, 2, 3);
        Assert.Equal(2, dims.Count);
        Assert.Contains(dims, d => d.Handle == "aa");
        Assert.DoesNotContain(dims, d => d.Handle == "AA");
        Assert.Equal(new DimSourceCounters(2, 1, 1, 2, 3), c);
        Assert.Single(w, x => x.Contains("handle 冲突 AA"));
    }

    [Fact]
    public void Merge_SameShown_ConflictSilent()
    {
        DimGeomRecord D(string h, string shown) => new(h, "DIM", new Vec2(0, 0), new Vec2(0, 0), new Vec2(0, 100),
            new Vec2(0, 100), new Vec2(0, 1), shown, 100, 100);
        var (dims, c, w) = DimGeomAdapter.Merge(new[] { D("AA", "3000") }, new[] { D("aa", "3000") }, 0, 0);
        Assert.Single(dims); Assert.Equal(1, c.Deduped); Assert.Empty(w);
    }

    // ---------- R-7/R-8 追加钉（brief 测试外的口径边界） ----------

    [Fact]
    public void AdaptTarch_MissingAnchor_DropsRecordWithWarning()
    {
        var run = new TchDimensionRunView(null, 0, 0, 0, null, null, new[] { 1.0 }, Array.Empty<string>(), null);
        var (dims, warnings) = DimGeomAdapter.AdaptTarch(new[] { Rec("A6", run) });
        Assert.Empty(dims);
        Assert.Contains(warnings, w => w.Contains("dim2 锚点缺失（A6）"));
    }

    [Fact]
    public void AdaptTarch_UnsolvedRunAndNonDimension2_SkippedSilently()
    {
        var unsolved = new TchDimensionRunView(null, null, null, null, null, null,
            Array.Empty<double>(), Array.Empty<string>(), "not_found");
        var nonDim = new TarchDecodedRecord("W1", "TCH_WALL", TarchEntityKind.Wall, "WALL", null,
            Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(),
            "none", 0, Array.Empty<string>(), null);
        var (dims, warnings) = DimGeomAdapter.AdaptTarch(new[]
        {
            Rec("A7", unsolved),
            nonDim,
            new TarchDecodedRecord("A8", "TCH_DIMENSION2", TarchEntityKind.Dimension, "DIM", null,
                Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(),
                "stream", 0, Array.Empty<string>(), null),
        });
        Assert.Empty(dims);
        Assert.Empty(warnings);
    }

    // ---------- T2c：块内/非模型空间记录排除 ----------

    [Fact]
    public void AdaptTarch_SkipsBlockScopedRecords_AggregatedWarningCountsAll()
    {
        var run = new TchDimensionRunView(0, 0, 0, 0, null, null, new[] { 100.0 }, Array.Empty<string>(), null);
        TarchDecodedRecord Rec(string h, TchDimensionRunView? r, string space) =>
            new(h, "TCH_DIMENSION2", TarchEntityKind.Dimension, "PUB_DIM", null,
                Array.Empty<string>(), new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(),
                "stream", 10, Array.Empty<string>(), r, space);
        var recs = new[]
        {
            Rec("AB", run, "block:B1"),
            Rec("AC", null, "block:B1"), // 未解出 run 的块内记录同样计入排除（先于 run 检查）
            Rec("AD", run, "paper"),
        };

        var (dims, warnings) = DimGeomAdapter.AdaptTarch(recs);

        Assert.Empty(dims);
        string w = Assert.Single(warnings);
        Assert.Contains("已排除", w);
        Assert.Contains("3 条", w);
    }

    [Fact]
    public void Merge_MultiSegmentTchHandle_AllKept_WarnsOnlyWhenNoTchShownMatches()
    {
        DimGeomRecord D(string h, string shown) => new(h, "DIM", new Vec2(0, 0), new Vec2(0, 0), new Vec2(0, 100),
            new Vec2(0, 100), new Vec2(0, 1), shown, 100, 100);
        var tch = new[] { D("AA", "100"), D("AA", "200") };

        // TCH 段全部不同 shown → 普通侧（handle 大小写不敏感命中）丢弃 + warning 列出全部 TCH shown（普通侧 handle 原文）。
        var (dims, c, w) = DimGeomAdapter.Merge(new[] { D("aA", "300") }, tch, 0, 0);
        Assert.Equal(2, dims.Count);
        Assert.All(dims, d => Assert.Equal("AA", d.Handle));
        Assert.Equal(new DimSourceCounters(1, 2, 1, 0, 0), c);
        Assert.Single(w, x => x.Contains("handle 冲突 aA") && x.Contains("tch=[100, 200]") && x.Contains("ordinary=\"300\""));

        // 普通侧 shown 与任一 TCH 段 shown 相同 → 丢弃但静默（「全部不同」才警）。
        var (dims2, c2, w2) = DimGeomAdapter.Merge(new[] { D("aA", "200") }, tch, 0, 0);
        Assert.Equal(2, dims2.Count);
        Assert.Equal(1, c2.Deduped);
        Assert.Empty(w2);
    }
}
