using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ChmHtmlSegmenterTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cst-seg-" + Guid.NewGuid().ToString("N"));
    public ChmHtmlSegmenterTests()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        Directory.CreateDirectory(_root);
    }
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void HtmlToText_StripsTagsDecodesEntitiesCollapsesWhitespace()
    {
        string t = ChmHtmlSegmenter.HtmlToText("<p>3.6.1&nbsp;&nbsp;甲乙<br>丙丁&quot;戊&quot;</p><script>x</script><div>&lt;a&gt;</div>");
        Assert.Contains("3.6.1 甲乙", t);
        Assert.Contains("丙丁\"戊\"", t);
        Assert.Contains("<a>", t);
        Assert.DoesNotContain("script", t);
        Assert.DoesNotContain("&nbsp;", t);
    }

    [Fact]
    public void Segment_FamilyA_StandaloneAnchor()
    {
        string html = "<p>3.6</p><p>3.6.1</p><p>箔式变电站的选用应符合现行国家标准</p><p>3.6.2</p><p>高压进线宜采用电缆。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s1", "GB/T 1234-2020", "dir/a.htm");
        Assert.Equal(2, r.Entries.Count);
        var c = r.Entries[0];
        Assert.Equal("s1#3.6.1", c.Id);
        Assert.Equal("3.6.1", c.Clause);
        Assert.Equal("箔式变电站的选用应符合现行国家标准", c.Text);
        Assert.Equal(ClauseLayer.Verified, c.Layer);
        Assert.Equal("pending-original", c.StandardVerification);
        Assert.Null(c.Title);
    }

    [Fact]
    public void Segment_FamilyB_FullWidthDotInlineTitle_AndChapterBoundary()
    {
        string html = "<p>4  频率以上的交流电流效应</p><p>4．1  概 述</p><p>本章论述频率效应。</p><p>9．2．1  概述</p><p>脉冲效应正文。</p><p>5  特殊波形</p><p>章外文本不进上一条。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s2", null, "dir/b.htm");
        Assert.Equal(2, r.Entries.Count);
        Assert.Equal("4.1", r.Entries[0].Clause);      // 全角点归一
        Assert.Equal("概 述", r.Entries[0].Title);
        Assert.Contains("本章论述频率效应。", r.Entries[0].Text);
        Assert.Equal("9.2.1", r.Entries[1].Clause);
        Assert.Equal("概述", r.Entries[1].Title);
        Assert.DoesNotContain("章外文本", r.Entries[1].Text); // 章标题边界截断
    }

    [Fact]
    public void Segment_TableInFile_SetsTablePresentFlag()
    {
        string html = "<p>5.0.1</p><table><tr><td>1</td></tr></table><p>5.0.2</p><p>纯文本。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s3", null, "x/c.htm");
        Assert.All(r.Entries, e => Assert.True(e.Flags.HasFlag(ClauseFlags.TablePresent)));
    }

    [Fact]
    public void ExtractStandardNo_NormalizesFullWidthAndSpacing()
    {
        Assert.Equal("GB/T 13870.2-2016", ChmHtmlSegmenter.ExtractStandardNo("中华人民共和国国家标准 GB/T  13870．2－2016 (IEC…)"));
        Assert.Equal("DL/T 5222-2021", ChmHtmlSegmenter.ExtractStandardNo("DL/T 5222-2021 导体和电器选择设计规程"));
        Assert.Null(ChmHtmlSegmenter.ExtractStandardNo("没有标准号的普通封面"));
    }

    [Fact]
    public void SegmentStandard_SkipsImageOnly_AndTiaowen()
    {
        string std1 = Path.Combine(_root, "unp", "规范", "纯图标");
        Directory.CreateDirectory(std1);
        File.WriteAllText(Path.Combine(std1, "01.htm"), "<p>封面</p>", System.Text.Encoding.GetEncoding("gb18030"));
        string std2 = Path.Combine(_root, "unp", "规范", "正常标");
        Directory.CreateDirectory(Path.Combine(std2, "条文说明"));
        File.WriteAllText(Path.Combine(std2, "条文说明", "x.htm"), "<p>说明</p>", System.Text.Encoding.GetEncoding("gb18030"));
        File.WriteAllText(Path.Combine(std2, "01.htm"),
            "<p>GB/T 1234-2020</p><p>3.1.1</p><p>这是正文条文足够长的内容用来通过阈值判定，并且再补充若干中文字符确保总数超过五十个汉字，否则该标准会被当作纯图标为跳过处理，验收用例必须覆盖到阈值边界以上的正常切分路径。</p>",
            System.Text.Encoding.GetEncoding("gb18030"));

        var r1 = ChmHtmlSegmenter.SegmentStandard(std1, "纯图标", Path.Combine(_root, "unp"));
        Assert.Empty(r1.Entries);
        Assert.Contains(r1.Skipped, s => s.Contains("纯图") || s.Contains("文字极少"));

        var r2 = ChmHtmlSegmenter.SegmentStandard(std2, "正常标", Path.Combine(_root, "unp"));
        Assert.Single(r2.Entries);
        Assert.Equal("GB/T 1234-2020", r2.Entries[0].Standard);
        Assert.Contains(r2.Skipped, s => s.Contains("条文说明"));
        Assert.EndsWith("01.htm", r2.Entries[0].SourceFile.Replace('\\', '/'));
    }

    [Fact]
    public void Segment_FamilyB_ListItemWithTerminalPunct_NotChapterBoundary()
    {
        string html = "<p>7．3  等电位联结</p><p>建筑物内的接地导体应实施保护等电位联结：<br>1 进出建筑物外墙处的金属管线；<br>2 钢筋混凝土结构中的钢筋。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s1", null, "dir/a.htm");
        var c = Assert.Single(r.Entries);
        Assert.Equal("7.3", c.Clause);
        Assert.Contains("1 进出建筑物外墙处的金属管线；", c.Text);
        Assert.Contains("2 钢筋混凝土结构中的钢筋。", c.Text);
    }

    [Fact]
    public void Segment_FamilyB_ChapterHeadingStillFlushes_LongListItemStays()
    {
        string html = "<p>9．2．1  概述</p><p>脉冲效应正文。</p><p>5  特殊波形</p><p>章外文本不进上一条。</p>" +
                      "<p>6．1  小节标题</p><p>1 我国各工厂对采用树干式配电已有相当长时间，绝大部分车间的运行电工没有对此配电方式提出否定的意见</p><p>列举后文。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s2", null, "dir/b.htm");
        Assert.Equal(2, r.Entries.Count);
        Assert.DoesNotContain("章外文本", r.Entries[0].Text);
        Assert.Contains("1 我国各工厂", r.Entries[1].Text);
        Assert.Contains("列举后文。", r.Entries[1].Text);
    }

    [Fact]
    public void Segment_FamilyB_SpacedClauseNumber_Anchor_RestSentenceGoesToBody()
    {
        string html = "<p>7．3  等电位联结</p><p>7. 3. 1  建筑物内的接地导体、总接地端子和下列可导电部分应实施保护等电位联结：<br>1 进出建筑物外墙处的金属管线；<br>2 钢筋。</p><p>7. 3. 2  保护联结导体的截面面积应符合表7.3.2的规定。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s1", null, "dir/a.htm");
        Assert.Equal(2, r.Entries.Count);
        Assert.Equal("7.3.1", r.Entries[0].Clause);
        Assert.Null(r.Entries[0].Title);
        Assert.StartsWith("建筑物内的接地导体、总接地端子和下列可导电部分应实施保护等电位联结：", r.Entries[0].Text);
        Assert.Contains("2 钢筋。", r.Entries[0].Text);
        Assert.Equal("7.3.2", r.Entries[1].Clause);
        Assert.Equal("保护联结导体的截面面积应符合表7.3.2的规定。", r.Entries[1].Text);
    }

    [Fact]
    public void Segment_FamilyB_ShortTitleLikeRest_StaysTitle()
    {
        string html = "<p>9．2．1  概述</p><p>脉冲效应正文。</p><p>2.0.10  TN系统 TN system</p><p>定义正文。</p>";
        var r = ChmHtmlSegmenter.SegmentHtml(html, "s2", null, "dir/b.htm");
        Assert.Equal(2, r.Entries.Count);
        Assert.Equal("概述", r.Entries[0].Title);
        Assert.Equal("TN系统 TN system", r.Entries[1].Title);
        Assert.Equal("定义正文。", r.Entries[1].Text);
    }

    [Fact]
    public void SegmentHtml_CommentaryFileName_GetsSuffixId()
    {
        string html = "<p>7. 3. 1  应实施保护等电位联结：<br>1 金属管线；</p>";
        var com = ChmHtmlSegmenter.SegmentHtml(html, "GB55024-2022", null, "规范33/GB55024-2022/t073.htm");
        Assert.Equal("GB55024-2022#7.3.1-说明", com.Entries[0].Id);
        var com2 = ChmHtmlSegmenter.SegmentHtml(html, "GB50052-2009", null, "规范/GB50052-2009/条文说明7.htm");
        Assert.Equal("GB50052-2009#7.3.1-说明", com2.Entries[0].Id);
    }

    [Fact]
    public void SegmentHtml_OriginalAndCommentary_SameClause_DistinctIds()
    {
        string html = "<p>7. 3. 1  应实施保护等电位联结：<br>1 金属管线；</p>";
        var raw = ChmHtmlSegmenter.SegmentHtml(html, "GB55024-2022", null, "规范33/GB55024-2022/073.htm");
        var com = ChmHtmlSegmenter.SegmentHtml(html, "GB55024-2022", null, "规范33/GB55024-2022/t073.htm");
        Assert.Equal("GB55024-2022#7.3.1", raw.Entries[0].Id);
        Assert.Equal("GB55024-2022#7.3.1-说明", com.Entries[0].Id);
    }
}
