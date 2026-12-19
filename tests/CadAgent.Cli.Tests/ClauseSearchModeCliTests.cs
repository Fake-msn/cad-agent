using System.Text;
using System.Text.Json;
using CadAgent.Cli;
using CadAgent.Core;
using CadAgent.Core.Llm;
using CadAgent.Data.Clauses;
using CadAgent.Llm;

namespace CadAgent.Cli.Tests;

public class ClauseSearchModeCliTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "clause-mode-" + Guid.NewGuid().ToString("N"));
    private readonly string _proj, _agent, _std;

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

    private const string ClauseId = "MinerU_建筑电气制图标准#3.1.1";

    public ClauseSearchModeCliTests()
    {
        _proj = Path.Combine(_root, "proj");
        _agent = Path.Combine(_proj, ".cadagent");
        _std = Path.Combine(_root, "standards-src");
        Directory.CreateDirectory(_agent);
        Directory.CreateDirectory(_std);
        File.WriteAllText(Path.Combine(_std, "extraction-electrical.md"), ExtractionMd);
        File.WriteAllText(Path.Combine(_std, "MinerU_建筑电气制图标准__20261120133023.json"), MinerUJson);
    }

    public void Dispose()
    {
        CommandRouter.EmbeddingClientFactoryForTests = null;
        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", null);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_root, true); } catch { }
    }

    private (int Code, string Out, string Err) Run(params string[] args)
    {
        var so = new StringWriter(); var se = new StringWriter();
        int code = CommandRouter.Run(args.Append("--project").Append(_proj).Append("--standards").Append(_std).ToArray(), so, se);
        return (code, so.ToString(), se.ToString());
    }

    private void SeedEmbedding()
    {
        var store = LlmConfigStore.Load(Path.Combine(_agent, "llm-profiles.json"));
        store.UpsertEmbedding(new EmbeddingProfile("emb", "https://example.test/emb", "emb-model", 4, 20, 30));
        store.SetActiveEmbedding("emb");
        store.Save();
        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", "sk-test");
        CommandRouter.EmbeddingClientFactoryForTests = (p, k) => new EmbeddingClient(p, k, _embedHandler);
    }

    private void SeedVectors(string? indexHashOverride = null)
    {
        string indexHash = indexHashOverride ?? ClauseVectorStore.HashIndexFile(ClauseIndexStore.PathFor(_agent));
        ClauseVectorStore.Save(ClauseVectorStore.PathFor(_agent), new ClauseVectors(
            ClauseVectorStore.Version, "emb-model", 4, 800, indexHash,
            new[] { new ClauseVector(ClauseId, 0, "th", new[] { 1f, 0f, 0f, 0f }) }));
    }

    private sealed class QueryEmbedHandler : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            string json = JsonSerializer.Serialize(new
            { output = new { embeddings = new[] { new { index = 0, embedding = new[] { 1f, 0f, 0f, 0f } } } } });
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    private readonly QueryEmbedHandler _embedHandler = new();

    [Fact]
    public void Search_ModeInvalid_ExitsOne()
    {
        var (code, _, err) = Run("clause", "search", "线宽", "--mode", "fuzzy");
        Assert.Equal(1, code);
        Assert.Contains("--mode", err);
    }

    [Fact]
    public void Search_Semantic_NoVectors_ExitsOneWithGuidance()
    {
        Assert.Equal(0, Run("clause", "index").Code);
        SeedEmbedding();
        var (code, _, err) = Run("clause", "search", "线宽", "--mode", "semantic");
        Assert.Equal(1, code);
        Assert.Contains("clause embed", err);
    }

    [Fact]
    public void Search_Hybrid_StaleVectors_Refused()
    {
        Assert.Equal(0, Run("clause", "index").Code);
        SeedEmbedding();
        SeedVectors(indexHashOverride: "deadbeef");
        var (code, _, err) = Run("clause", "search", "线宽", "--mode", "hybrid");
        Assert.Equal(1, code);
        Assert.Contains("过期", err);
    }

    [Fact]
    public void Search_SemanticAndHybrid_WithVectors_ReturnHit_JsonCarriesScore()
    {
        Assert.Equal(0, Run("clause", "index").Code);
        SeedEmbedding();
        SeedVectors();
        var (code, stdout, _) = Run("clause", "search", "线宽", "--mode", "hybrid", "--json");
        Assert.Equal(0, code);
        Assert.Contains(ClauseId, stdout);
        Assert.Contains("\"score\"", stdout);
        var (code2, stdout2, _) = Run("clause", "search", "线宽", "--mode", "semantic", "--json");
        Assert.Equal(0, code2);
        Assert.Contains(ClauseId, stdout2);
    }

    /// <summary>终审 I2：search --mode semantic|hybrid 起手 local-only 硬闸——查询嵌入需出境，
    /// local-only.txt 存在时 exit 1、零请求（handler 零调用）、stderr 含指引、ClauseLog stage=search/code=local-only。</summary>
    [Fact]
    public void Search_Semantic_LocalOnly_RefusedBeforeQueryEmbed()
    {
        Assert.Equal(0, Run("clause", "index").Code);
        SeedEmbedding();
        SeedVectors();
        File.WriteAllText(Path.Combine(_agent, "local-only.txt"), "本项目禁止数据出境\n");
        var (code, _, err) = Run("clause", "search", "线宽", "--mode", "semantic");
        Assert.Equal(1, code);
        Assert.Contains("local-only 约束：嵌入需出境，已拒绝", err);
        Assert.Equal(0, _embedHandler.Calls);   // 不发任何请求（含查询嵌入）
        string log = File.ReadAllText(ClauseLog.PathFor(_agent));
        Assert.Contains("\"stage\":\"search\"", log);
        Assert.Contains("\"code\":\"local-only\"", log);
    }
}
