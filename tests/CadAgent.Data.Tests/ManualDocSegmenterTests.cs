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
}
