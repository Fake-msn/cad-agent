using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ClauseIndexStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "clause-idx-" + Guid.NewGuid().ToString("N"));
    private readonly string _repo, _proj, _agent;

    private const string ExtractionMd = @"
## 1. 标准身份

| 项 | 值 | 依据 |
|---|---|---|
| 源文件 | `standards-src/MinerU_建筑电气制图标准__20261120133023.json` | 源文件名 |
| 标准号/年份 | **转换件内不存在** ⚠ | checks.txt |

## 3. 规则条文清单

| # | 条文 | 情态 | 逐字摘录（节选） | 机器可检解释 | 状态 |
|---|---|---|---|---|---|
| A1 | 3.1.1（JSON页7/正文p4） | 应 | ""图线宽度应根据图纸类型选用"" | 基准线宽 | TEXT |
";

    private const string MinerUJson = @"{ ""pdf_info"": [ { ""page_idx"": 6, ""para_blocks"": [
        { ""type"": ""title"", ""lines"": [ { ""spans"": [ { ""content"": ""3.1 图线"" } ] } ] },
        { ""type"": ""text"",  ""lines"": [ { ""spans"": [ { ""content"": ""图线宽度应根据图纸类型选用"" } ] } ] } ] } ] }";

    private const string ManualMd = @"
## 3.2 灯具布置

<!-- page: 12 -->

灯具宜按房间均匀布置。
";

    public ClauseIndexStoreTests()
    {
        _repo = Path.Combine(_root, "standards-src");
        _proj = Path.Combine(_root, "agent", "clauses-src");
        _agent = Path.Combine(_root, "agent");
        Directory.CreateDirectory(_repo);
        Directory.CreateDirectory(_proj);
        File.WriteAllText(Path.Combine(_repo, "extraction-electrical.md"), ExtractionMd);
        File.WriteAllText(Path.Combine(_repo, "MinerU_建筑电气制图标准__20261120133023.json"), MinerUJson);
        File.WriteAllText(Path.Combine(_proj, "设计说明.md"), ManualMd);
    }

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    [Fact]
    public void Build_ProducesVerifiedAndRawEntriesWithStableSourceFiles()
    {
        var idx = ClauseIndexBuilder.Build(_repo, _proj);
        Assert.Contains(idx.Entries, e => e.Layer == ClauseLayer.Verified && e.Clause == "3.1.1"
            && e.SourceFile == "standards-src/extraction-electrical.md");
        Assert.Contains(idx.Entries, e => e.Layer == ClauseLayer.Raw && e.Clause == "3.1"
            && e.SourceFile == "standards-src/MinerU_建筑电气制图标准__20261120133023.json");
        Assert.Contains(idx.Entries, e => e.SourceFile == "clauses-src/设计说明.md" && e.Clause == "3.2");
        Assert.Equal(3, idx.SourceHashes.Count);
        Assert.Contains("repo:extraction-electrical.md", idx.SourceHashes.Keys);
        Assert.Contains("project:设计说明.md", idx.SourceHashes.Keys);
    }

    [Fact]
    public void Build_EntriesSortedDeterministically()
    {
        var idx = ClauseIndexBuilder.Build(_repo, _proj);
        var keys = idx.Entries
            .Select(e => (e.StandardKey, e.Clause, Layer: e.Layer.ToString(), e.SourceFile)).ToList();
        var sorted = keys.OrderBy(k => k.StandardKey, StringComparer.Ordinal)
            .ThenBy(k => k.Clause, StringComparer.Ordinal)
            .ThenBy(k => k.Layer, StringComparer.Ordinal)
            .ThenBy(k => k.SourceFile, StringComparer.Ordinal).ToList();
        Assert.Equal(sorted, keys);
    }

    [Fact]
    public void Build_NoSources_ThrowsAndWritesNothing()
    {
        var ex = Assert.Throws<InvalidOperationException>(() =>
            ClauseIndexBuilder.Build(Path.Combine(_root, "nope1"), Path.Combine(_root, "nope2")));
        Assert.Contains("不建空索引", ex.Message);
    }

    [Fact]
    public void SaveThenLoad_RoundTrip_LeavesNoTmp()
    {
        string path = ClauseIndexStore.PathFor(_agent);
        ClauseIndexStore.Save(path, ClauseIndexBuilder.Build(_repo, _proj));
        var back = ClauseIndexStore.Load(path)!;
        Assert.NotEmpty(back.Entries);
        Assert.Equal(3, back.SourceHashes.Count);
        Assert.Empty(Directory.GetFiles(_agent, "*.tmp"));
    }

    [Fact]
    public void Save_SerializedIndex_HasNoTimestampFields()
    {
        string path = ClauseIndexStore.PathFor(_agent);
        ClauseIndexStore.Save(path, ClauseIndexBuilder.Build(_repo, _proj));
        string json = File.ReadAllText(path);
        Assert.DoesNotContain("builtAt", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("timestamp", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Load_MissingFile_ReturnsNull_CorruptThrows()
    {
        Assert.Null(ClauseIndexStore.Load(Path.Combine(_agent, "nope.json")));
        string bad = ClauseIndexStore.PathFor(_agent);
        File.WriteAllText(bad, "{ not json");
        Assert.ThrowsAny<Exception>(() => ClauseIndexStore.Load(bad));
    }

    [Fact]
    public void Current_NotBuilt_ReturnsError()
    {
        var load = ClauseIndexStore.Current(_agent, _repo, _proj);
        Assert.Null(load.Index);
        Assert.Contains("未建", load.Error!);
    }

    [Fact]
    public void Current_FreshIndex_ReturnsIndexWithoutError()
    {
        ClauseIndexStore.Save(ClauseIndexStore.PathFor(_agent), ClauseIndexBuilder.Build(_repo, _proj));
        var load = ClauseIndexStore.Current(_agent, _repo, _proj);
        Assert.NotNull(load.Index);
        Assert.Null(load.Error);
    }

    [Fact]
    public void Current_SourceChanged_ReturnsStaleError()
    {
        ClauseIndexStore.Save(ClauseIndexStore.PathFor(_agent), ClauseIndexBuilder.Build(_repo, _proj));
        File.AppendAllText(Path.Combine(_repo, "extraction-electrical.md"), "\n（源文件已变）\n");
        var load = ClauseIndexStore.Current(_agent, _repo, _proj);
        Assert.Null(load.Index);
        Assert.Contains("过期", load.Error!);
    }

    [Fact]
    public void Current_CorruptIndex_ReturnsErrorNotThrow()
    {
        File.WriteAllText(ClauseIndexStore.PathFor(_agent), "{ not json");
        var load = ClauseIndexStore.Current(_agent, _repo, _proj);
        Assert.Null(load.Index);
        Assert.Contains("损坏", load.Error!);
    }

    [Fact]
    public void Build_CrossFileDuplicateId_MarksDuplicate()
    {
        // 两个 extraction 文件指向同一 MinerU 源（同一 StandardKey）且含同一条款 → 同 Id → Duplicate
        File.WriteAllText(Path.Combine(_repo, "extraction-electrical-copy.md"), ExtractionMd);
        var idx = ClauseIndexBuilder.Build(_repo, _proj);
        var dup = idx.Entries.Where(e => e.Clause == "3.1.1" && e.Layer == ClauseLayer.Verified).ToList();
        Assert.Equal(2, dup.Count);
        Assert.All(dup, e => Assert.True(e.Flags.HasFlag(ClauseFlags.Duplicate)));
    }

    [Fact]
    public void Build_CommentaryAndOriginal_SameClause_NotMarkedDuplicate()
    {
        string unpack = Path.Combine(_root, "unp");
        string std = Path.Combine(unpack, "规范33", "GB55024-2022");
        Directory.CreateDirectory(std);
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var gb = System.Text.Encoding.GetEncoding("gb18030");
        File.WriteAllText(Path.Combine(std, "073.htm"),
            "<p>7．3  等电位联结</p><p>7. 3. 1  应实施保护等电位联结：<br>1 金属管线；<br>此外还应将建筑物内的接地导体与总接地端子可靠连接，确保故障电压不危及人身安全。</p>", gb);
        File.WriteAllText(Path.Combine(std, "t073.htm"),
            "<p>7．3  等电位联结</p><p>7. 3. 1  本条说明了等电位联结的范围。<br>1 金属管线的解释；<br>条文说明进一步解释了保护等电位联结的设置目的与工程做法，用于辅助理解正文要求。</p>", gb);
        string chm = Path.Combine(_root, "x.chm");
        File.WriteAllBytes(chm, new byte[] { 1, 2, 3 });
        var idx = ClauseIndexBuilder.Build(_repo, _proj, new ChmIngestInput(unpack, chm));
        var pair = idx.Entries.Where(e => e.Clause == "7.3.1").ToList();
        Assert.Equal(2, pair.Count);
        var raw = pair.Single(e => e.Id == "GB55024-2022#7.3.1");
        var com = pair.Single(e => e.Id == "GB55024-2022#7.3.1-说明");
        Assert.All(pair, e => Assert.False(e.Flags.HasFlag(ClauseFlags.Duplicate)));
        Assert.Contains("应实施保护等电位联结", raw.Text);   // 内容不删不失
        Assert.Contains("本条说明了等电位联结的范围", com.Text);
    }

    [Fact]
    public void Build_TwoOriginalFiles_SameClause_StillMarkedDuplicate()
    {
        // 真拆块配对回归（PR#58 审查 Minor-3）：Id 后缀逻辑只应作用于条文说明源，
        // 两个原文文件同条款仍同 Id、仍打 Duplicate（与 md 层 Build_CrossFileDuplicateId 同语义）。
        string unpack = Path.Combine(_root, "unp2");
        string std = Path.Combine(unpack, "规范22", "50742");
        Directory.CreateDirectory(std);
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        var gb = System.Text.Encoding.GetEncoding("gb18030");
        File.WriteAllText(Path.Combine(std, "01.htm"),
            "<p>3.0.8</p><p>当需要在条状突出的山嘴进行建设时，尚应估计不利地段对设计地震动参数可能产生的影响，并按现行标准修正。</p>", gb);
        File.WriteAllText(Path.Combine(std, "02.htm"),
            "<p>3.0.8</p><p>设计为露天布置的锅炉钢架安装过程中应及时完成防雷接地施工，并经检测合格后方可继续。</p>", gb);
        string chm = Path.Combine(_root, "y.chm");
        File.WriteAllBytes(chm, new byte[] { 1, 2, 3 });
        var idx = ClauseIndexBuilder.Build(_repo, _proj, new ChmIngestInput(unpack, chm));
        var pair = idx.Entries.Where(e => e.Id == "50742#3.0.8").ToList();
        Assert.Equal(2, pair.Count);
        Assert.All(pair, e => Assert.True(e.Flags.HasFlag(ClauseFlags.Duplicate)));
    }

    [Fact]
    public void Current_BothSourcesMissing_ReturnsError()
    {
        var load = ClauseIndexStore.Current(_agent,
            Path.Combine(_root, "nope-repo"), Path.Combine(_root, "nope-proj"));
        Assert.Null(load.Index);
        Assert.Contains("条文源", load.Error!);
    }

    [Fact]
    public void Current_SourceAddedAfterBuild_ReturnsStaleError()
    {
        ClauseIndexStore.Save(ClauseIndexStore.PathFor(_agent), ClauseIndexBuilder.Build(_repo, _proj));
        File.WriteAllText(Path.Combine(_proj, "补充说明.md"), "## 4.1 新增\n\n<!-- page: 3 -->\n\n新增章节正文。\n");
        var load = ClauseIndexStore.Current(_agent, _repo, _proj);
        Assert.Null(load.Index);
        Assert.Contains("过期", load.Error!);          // 源增删→哈希数量不等亦 stale
    }
}
