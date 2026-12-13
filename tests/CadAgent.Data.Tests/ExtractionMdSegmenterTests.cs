using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ExtractionMdSegmenterTests
{
    private const string Source = "standards-src/extraction-electrical.md";

    private const string Md = @"
# 《建筑电气制图标准》制图规则清单

## 1. 标准身份

| 项 | 值 | 依据 |
|---|---|---|
| 标题 | 建筑电气制图标准 | 源文件名 |
| 源文件 | `E:\x\standards-src\MinerU_建筑电气制图标准__20261120133023.json`（MinerU 转换，76 页） | 源文件名 |
| 标准号/年份 | **转换件内不存在** ⚠（全文检索 0 命中） | checks.txt |
| 外部核对（非源内证据） | GB/T 50786-2012，2012-05-28 发布 | 公开书目 |

## 2. 章节骨架

| 项 | 值 |
|---|---|
| 3.1 图线 | 正文p4 |

## 3. 规则条文清单

### A. 图线 / 线宽（3.1）

| # | 条文 | 情态 | 逐字摘录（节选） | 机器可检解释 | 状态 |
|---|---|---|---|---|---|
| A1 | 3.1.1（JSON页7/正文p4） | 应+宜 | ""图线宽度（b）应根据图纸的类型"" | 基准线宽 b ∈ {0.5, 0.7, 1.0} mm | TEXT |
| D1 | 3.4.1 款1（JSON页9） | 宜 | ""宜在用电设备的图形符号附近标注其额定功率"" | 邻域存在性 | TEXT |
| A5 | 3.1.5（JSON页7–8，表3.1.5+续表） | 宜 | ""建筑电气专业常用的制图图线…规定""（⚠ 句号缺失、条文被拆为两块） | 线宽比例组 {b, 0.7b} | SEMI+VISUAL |
| A5b | 3.1.5（JSON页8） | 宜 | ""续表内容"" | 解释 | VISUAL |
| X | 无条款号 | 宜 | ""x"" | y | TEXT |
| Y | 3.9.9 | 宜 |
";

    private static ExtractionSegmentResult Seg() => ExtractionMdSegmenter.Segment(Md, Source);

    [Fact]
    public void Segment_ParsesClauseKuanAndPageAnchors()
    {
        var r = Seg();
        var a1 = r.Entries.Single(e => e.Clause == "3.1.1");
        Assert.Equal("MinerU_建筑电气制图标准#3.1.1", a1.Id);
        Assert.Equal("MinerU_建筑电气制图标准", a1.StandardKey);
        Assert.Equal(7, a1.PageJson);
        Assert.Equal(4, a1.PageText);
        Assert.Equal("应+宜", a1.Modal);
        Assert.Equal(ClauseLayer.Verified, a1.Layer);
        Assert.Equal("source-text", a1.Verification);
        Assert.Equal(Source, a1.SourceFile);

        var d1 = r.Entries.Single(e => e.Clause == "3.4.1-1");     // 款归一
        Assert.Equal(9, d1.PageJson);
        Assert.Null(d1.PageText);
    }

    [Fact]
    public void Segment_TextIsVerbatimQuoteAndNeverContainsInterpretation()
    {
        var a1 = Seg().Entries.Single(e => e.Clause == "3.1.1");
        Assert.Equal("图线宽度（b）应根据图纸的类型", a1.Text);          // 逐字、剥外层引号
        Assert.Equal("基准线宽 b ∈ {0.5, 0.7, 1.0} mm", a1.Interpretation);
        Assert.DoesNotContain("基准线宽", a1.Text);
        Assert.DoesNotContain("b ∈", a1.Text);
    }

    [Fact]
    public void Segment_FlagsOcrTruncatedVisualAndIdentityPending()
    {
        var r = Seg();
        var a5 = r.Entries.First(e => e.Clause == "3.1.5");
        Assert.True(a5.Flags.HasFlag(ClauseFlags.OcrSuspect));
        Assert.True(a5.Flags.HasFlag(ClauseFlags.Truncated));
        Assert.True(a5.Flags.HasFlag(ClauseFlags.TablePresent));
        Assert.True(a5.Flags.HasFlag(ClauseFlags.IdentityPending));
        Assert.All(r.Entries, e => Assert.True(e.Flags.HasFlag(ClauseFlags.IdentityPending)));   // 源内无标准号
    }

    [Fact]
    public void Segment_Identity_StandardOnlyExternallyCorroborated()
    {
        var a1 = Seg().Entries.Single(e => e.Clause == "3.1.1");
        Assert.Equal("GB/T 50786-2012", a1.Standard);
        Assert.Equal("external-corroborated", a1.StandardVerification);
    }

    [Fact]
    public void Segment_DuplicateClause_MarksBothEntries()
    {
        var r = Seg();
        var dup = r.Entries.Where(e => e.Clause == "3.1.5").ToList();
        Assert.Equal(2, dup.Count);
        Assert.All(dup, e => Assert.True(e.Flags.HasFlag(ClauseFlags.Duplicate)));
    }

    [Fact]
    public void Segment_MalformedRows_GoToSkippedWithReasons()
    {
        var r = Seg();
        Assert.Equal(2, r.Skipped.Count);
        Assert.Contains(r.Skipped, s => s.Contains("条文列无条款号"));
        Assert.Contains(r.Skipped, s => s.Contains("列数"));
        Assert.DoesNotContain(r.Entries, e => e.Clause == "3.9.9");
    }

    [Fact]
    public void Segment_RowsOutsideRulesSection_NotCollected()
    {
        var r = Seg();
        Assert.DoesNotContain(r.Entries, e => e.Text.Contains("正文p4") && e.Clause == "3.1");
        Assert.All(r.Entries, e => Assert.NotEqual("3.1", e.Clause));   // §2 骨架行不进条目
    }

    // 真实语料「源文件」多在前言 bullet（非表格行）：表格行缺失时全文首个 MinerU_*.json 兜底，
    // 保证已核验层与原始层同一 StandardKey 空间。
    [Fact]
    public void Segment_SourceFileInBullet_FallsBackToFirstMinerUStem()
    {
        const string bulletMd = @"
# 《建筑电气制图标准》制图规则清单

- 源文件：`standards-src/MinerU_建筑电气制图标准__20261120133023.json`（MinerU 转换，76 页）

## 3. 规则条文清单

| # | 条文 | 情态 | 逐字摘录（节选） | 机器可检解释 | 状态 |
|---|---|---|---|---|---|
| A1 | 3.1.1（JSON页7） | 应 | ""图线宽度应根据图纸类型选用"" | 基准线宽 | TEXT |
";
        var r = ExtractionMdSegmenter.Segment(bulletMd, "standards-src/extraction-electrical.md");
        var e = r.Entries.Single(x => x.Clause == "3.1.1");
        Assert.Equal("MinerU_建筑电气制图标准", e.StandardKey);
        Assert.Equal("MinerU_建筑电气制图标准#3.1.1", e.Id);
    }
}
