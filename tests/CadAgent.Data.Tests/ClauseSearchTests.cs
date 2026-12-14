using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ClauseSearchTests
{
    private static ClauseRecord Rec(string id, string clause, string text,
        ClauseLayer layer = ClauseLayer.Verified, string? title = null, string standardKey = "STD") =>
        new(id, standardKey, "GB/T 50786-2012", "external-corroborated", clause, title, text,
            null, "应", layer, layer == ClauseLayer.Verified ? "source-text" : "pending-original",
            7, 4, "standards-src/extraction-electrical.md", ClauseFlags.None);

    private static ClauseIndex Index(params ClauseRecord[] entries) =>
        new(entries, new Dictionary<string, string>(), Array.Empty<string>());

    [Fact]
    public void Search_ByClauseNumber_FindsEntry()
    {
        var idx = Index(Rec("STD#3.1.1", "3.1.1", "图线宽度应根据图纸类型选用"),
                        Rec("STD#3.2.1", "3.2.1", "采用的比例宜符合表的规定"));
        var hits = ClauseSearch.Search(idx, "3.1.1");
        Assert.Single(hits);
        Assert.Equal("STD#3.1.1", hits[0].Clause.Id);
    }

    [Fact]
    public void Search_ByKeyword_FindsEntry()
    {
        var idx = Index(Rec("STD#3.1.1", "3.1.1", "图线宽度应根据图纸类型选用"),
                        Rec("STD#3.2.1", "3.2.1", "采用的比例宜符合表的规定"));
        var hits = ClauseSearch.Search(idx, "线宽");
        Assert.Single(hits);
        Assert.Equal("STD#3.1.1", hits[0].Clause.Id);
    }

    [Fact]
    public void Search_TieScore_OrdersByIdOrdinal()
    {
        // 文本完全相同 → 词频/长度/df 相同 → 分数相等 → 必须按 Id Ordinal
        var idx = Index(
            Rec("B#1.1", "1.1", "灯具宜均匀布置"),
            Rec("A#1.1", "1.1", "灯具宜均匀布置"));
        var hits = ClauseSearch.Search(idx, "灯具");
        Assert.Equal(2, hits.Count);
        Assert.Equal("A#1.1", hits[0].Clause.Id);
        Assert.Equal("B#1.1", hits[1].Clause.Id);
    }

    [Fact]
    public void Search_FiltersByLayer()
    {
        var idx = Index(
            Rec("STD#3.1.1", "3.1.1", "图线宽度", ClauseLayer.Verified),
            Rec("STD#3.1", "3.1", "图线宽度", ClauseLayer.Raw));
        Assert.Single(ClauseSearch.Search(idx, "图线", layer: ClauseLayer.Verified));
        Assert.Single(ClauseSearch.Search(idx, "图线", layer: ClauseLayer.Raw));
        Assert.Equal(2, ClauseSearch.Search(idx, "图线").Count);
    }

    [Fact]
    public void Search_FiltersByStandardKey()
    {
        var idx = Index(
            Rec("STD#3.1.1", "3.1.1", "图线宽度", standardKey: "STD"),
            Rec("OTHER#3.1.1", "3.1.1", "图线宽度", standardKey: "OTHER"));
        var hits = ClauseSearch.Search(idx, "图线", standardKey: "OTHER");
        Assert.Single(hits);
        Assert.Equal("OTHER#3.1.1", hits[0].Clause.Id);
    }

    [Fact]
    public void Search_NoMatch_ReturnsEmpty()
    {
        var idx = Index(Rec("STD#3.1.1", "3.1.1", "图线宽度应根据图纸类型选用"));
        Assert.Empty(ClauseSearch.Search(idx, "防雷接地"));
    }

    [Fact]
    public void Search_ReturnedTextIsVerbatim()
    {
        const string text = "图线宽度（b）应根据图纸的类型、比例和复杂程度…并宜为0.5mm";
        var idx = Index(Rec("STD#3.1.1", "3.1.1", text));
        Assert.Equal(text, ClauseSearch.Search(idx, "图线")[0].Clause.Text);
    }

    [Fact]
    public void Search_LimitApplied_NonPositiveMeansUnlimited()
    {
        var idx = Index(
            Rec("STD#1.1", "1.1", "灯具宜均匀布置"),
            Rec("STD#1.2", "1.2", "灯具宜均匀布置"),
            Rec("STD#1.3", "1.3", "灯具宜均匀布置"));
        Assert.Single(ClauseSearch.Search(idx, "灯具", limit: 1));
        Assert.Equal(3, ClauseSearch.Search(idx, "灯具", limit: 0).Count);
    }

    // 回归锁：完全相同的记录（重复内容，如拆块双收录）不得抛异常，检索照常返回全部命中。
    [Fact]
    public void Search_IdenticalDuplicateRecords_DoesNotThrowAndReturnsBoth()
    {
        var rec = Rec("STD#1.1", "1.1", "灯具宜均匀布置");
        var idx = Index(rec, rec);
        var hits = ClauseSearch.Search(idx, "灯具");
        Assert.Equal(2, hits.Count);
    }
}
