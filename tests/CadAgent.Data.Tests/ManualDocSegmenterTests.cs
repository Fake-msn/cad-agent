using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ManualDocSegmenterTests
{
    private const string Source = ".cadagent/clauses-src/设计说明.md";

    private const string Md = @"
# 某项目设计说明

## 1 总则

本说明适用于本项目施工图设计。

## 3.2 灯具布置

<!-- page: 12 -->

灯具宜按房间均匀布置，间距不大于 3.0m。

## 附则

无编号章节不入索引。
";

    private static ExtractionSegmentResult Seg() => ManualDocSegmenter.Segment(Md, Source);

    [Fact]
    public void Segment_ParsesClauseTitleAndVerbatimBody()
    {
        var r = Seg();
        var e = r.Entries.Single(x => x.Clause == "3.2");
        Assert.Equal("灯具布置", e.Title);
        Assert.Equal("灯具宜按房间均匀布置，间距不大于 3.0m。", e.Text);
        Assert.Equal(12, e.PageText);
        Assert.Null(e.PageJson);
        Assert.Equal(ClauseLayer.Verified, e.Layer);
        Assert.Equal("source-text", e.Verification);
        Assert.Equal("source-text", e.StandardVerification);
        Assert.Null(e.Standard);
        Assert.Equal("设计说明", e.StandardKey);
        Assert.Equal("设计说明#3.2", e.Id);
        Assert.Equal(Source, e.SourceFile);
        Assert.Equal(ClauseFlags.None, e.Flags);
    }

    [Fact]
    public void Segment_HeadingWithoutNumber_IsSkippedWithReason()
    {
        var r = Seg();
        Assert.DoesNotContain(r.Entries, x => x.Title == "附则");
        Assert.Contains(r.Skipped, s => s.Contains("无章节号"));
    }

    [Fact]
    public void Segment_NoPageComment_PageTextNull()
    {
        var e = Seg().Entries.Single(x => x.Clause == "1");
        Assert.Null(e.PageText);
        Assert.Equal("本说明适用于本项目施工图设计。", e.Text);
    }

    // 门控补测：正文已出现后的 page 注释不再解析（不改页码）且逐字留在 Text。
    [Fact]
    public void Segment_PageCommentAfterBody_NotParsedAndStaysInText()
    {
        const string md = @"
## 3.2 灯具布置

<!-- page: 12 -->

灯具宜按房间均匀布置。

<!-- page: 99 -->

补充一句。
";
        var e = ManualDocSegmenter.Segment(md, "clauses-src/设计说明.md").Entries.Single();
        Assert.Equal(12, e.PageText);                       // 99 不生效
        Assert.Contains("<!-- page: 99 -->", e.Text);        // 注释逐字留在正文
        Assert.Contains("补充一句。", e.Text);
    }

    /// <summary>
    /// 防御门控补测（163df94 声称未配）：page 号超 long（20 位 9）不抛（int.TryParse 门控）——
    /// 页码留空（null），指令行逐字留正文（与 page-99 同口径），正文照常入 Text。
    /// </summary>
    [Fact]
    public void Segment_PageCommentOverflowLong_DoesNotThrow_BodyIntact()
    {
        const string md = @"
## 3.2 灯具布置

<!-- page: 99999999999999999999 -->

灯具宜按房间均匀布置。
";
        var e = ManualDocSegmenter.Segment(md, Source).Entries.Single();
        Assert.Null(e.PageText);
        Assert.Contains("<!-- page: 99999999999999999999 -->", e.Text);
        Assert.Contains("灯具宜按房间均匀布置。", e.Text);
    }
}
