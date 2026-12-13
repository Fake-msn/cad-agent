using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class MinerUJsonSegmenterTests
{
    private const string Source = "standards-src/MinerU_建筑电气制图标准__20261120133023.json";

    private const string Json = @"{
      ""pdf_info"": [
        { ""page_idx"": 0, ""para_blocks"": [
            { ""type"": ""title"", ""lines"": [ { ""spans"": [ { ""content"": ""前言"" } ] } ] },
            { ""type"": ""text"",  ""lines"": [ { ""spans"": [ { ""content"": ""本标准的主要技术内容是"" } ] } ] }
        ] },
        { ""page_idx"": 6, ""para_blocks"": [
            { ""type"": ""title"", ""lines"": [ { ""spans"": [ { ""content"": ""3.1 图线"" } ] } ] },
            { ""type"": ""text"",  ""lines"": [ { ""spans"": [ { ""content"": ""图线宽度应根据图纸类型选用"" } ] } ] },
            { ""type"": ""text"",  ""lines"": [ { ""spans"": [ { ""content"": ""并宜为0.5mm、0.7mm、1.0mm"" } ] } ] },
            { ""type"": ""table"", ""lines"": [] },
            { ""type"": ""title"", ""lines"": [ { ""spans"": [ { ""content"": ""3.2 比例"" } ] } ] },
            { ""type"": ""text"",  ""lines"": [ { ""spans"": [ { ""content"": ""采用的比例宜符合表 3.2.1 的规定"" } ] } ] }
        ] },
        { ""page_idx"": 9, ""para_blocks"": [
            { ""type"": ""title"", ""lines"": [ { ""spans"": [ { ""content"": ""4.2.8 导体的颜色标识宜按表 4.2.8 执行。"" } ] } ] },
            { ""type"": ""title"", ""lines"": [ { ""spans"": [ { ""content"": ""5 图样画法"" } ] } ] }
        ] }
      ],
      ""_backend"": ""hybrid""
    }";

    private static ExtractionSegmentResult Seg() => MinerUJsonSegmenter.Segment(Json, Source);

    [Fact]
    public void Segment_ClauseTitleStartsEntry_TextBlocksAccumulateVerbatim()
    {
        var e = Seg().Entries.Single(x => x.Clause == "3.1");
        Assert.Equal("图线", e.Title);
        Assert.Equal("图线宽度应根据图纸类型选用\n并宜为0.5mm、0.7mm、1.0mm", e.Text);
        Assert.Equal(7, e.PageJson);                    // page_idx 6 + 1
    }

    [Fact]
    public void Segment_NonClauseTitleEndsAccumulation()
    {
        var r = Seg();
        Assert.DoesNotContain(r.Entries, x => x.Text.Contains("本标准的主要技术内容是"));
        Assert.Single(r.Entries, x => x.Clause == "3.2");
    }

    [Fact]
    public void Segment_AllEntriesAreRawPendingOriginalWithIdentityPending()
    {
        var r = Seg();
        Assert.All(r.Entries, e =>
        {
            Assert.Equal(ClauseLayer.Raw, e.Layer);
            Assert.Equal("pending-original", e.Verification);
            Assert.Equal("pending-original", e.StandardVerification);
            Assert.Null(e.Standard);
            Assert.Null(e.Interpretation);
            Assert.Null(e.Modal);
            Assert.True(e.Flags.HasFlag(ClauseFlags.IdentityPending));
        });
    }

    [Fact]
    public void Segment_TableBlockFlagsTablePresent()
    {
        var e = Seg().Entries.Single(x => x.Clause == "3.1");
        Assert.True(e.Flags.HasFlag(ClauseFlags.TablePresent));
        Assert.False(Seg().Entries.Single(x => x.Clause == "3.2").Flags.HasFlag(ClauseFlags.TablePresent));
    }

    [Fact]
    public void Segment_StandardKeyStripsTimestampSuffix()
    {
        var e = Seg().Entries.Single(x => x.Clause == "3.1");
        Assert.Equal("MinerU_建筑电气制图标准", e.StandardKey);
        Assert.Equal("MinerU_建筑电气制图标准#3.1", e.Id);
        Assert.Equal(Source, e.SourceFile);
    }

    [Fact]
    public void Segment_ClauseTitleWithoutBody_IsSkipped()
    {
        var r = Seg();
        Assert.DoesNotContain(r.Entries, x => x.Clause == "4.2.8");
        Assert.Contains(r.Skipped, s => s.Contains("4.2.8"));
    }

    /// <summary>
    /// 防御门控补测（163df94 声称未配）：para_blocks 的 type/content 非字符串（123/456）不抛，
    /// 异常块不参与切分也不泄漏文本，其余块照常切分。
    /// </summary>
    [Fact]
    public void Segment_NonStringTypeAndContent_DoesNotThrow_OtherBlocksStillSegmented()
    {
        const string json = @"{
          ""pdf_info"": [
            { ""page_idx"": 6, ""para_blocks"": [
                { ""type"": 123, ""lines"": [ { ""spans"": [ { ""content"": ""噪声块文本"" } ] } ] },
                { ""type"": ""title"", ""lines"": [ { ""spans"": [ { ""content"": ""3.1 图线"" } ] } ] },
                { ""type"": ""text"",  ""lines"": [ { ""spans"": [ { ""content"": 456 } ] } ] },
                { ""type"": ""text"",  ""lines"": [ { ""spans"": [ { ""content"": ""图线宽度应根据图纸类型选用"" } ] } ] }
            ] }
          ]
        }";
        var r = MinerUJsonSegmenter.Segment(json, Source);
        var e = Assert.Single(r.Entries);
        Assert.Equal("3.1", e.Clause);
        Assert.Equal("图线", e.Title);
        Assert.Equal("图线宽度应根据图纸类型选用", e.Text);   // 456 非字符串 span 不入正文
        Assert.DoesNotContain(r.Entries, x => x.Text.Contains("噪声块文本"));
    }
}
