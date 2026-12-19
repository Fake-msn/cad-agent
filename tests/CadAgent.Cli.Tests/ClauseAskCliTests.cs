using System.Text;
using System.Text.Json;
using CadAgent.Cli;
using CadAgent.Core;
using CadAgent.Core.Audit;
using CadAgent.Core.Llm;
using CadAgent.Data.Clauses;
using CadAgent.Llm;

namespace CadAgent.Cli.Tests;

public class ClauseAskCliTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "clause-ask-" + Guid.NewGuid().ToString("N"));
    private readonly string _proj, _agent, _std;
    private readonly FakeChatLlm _llm = new();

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

    private sealed class FakeChatLlm : ILlmClient
    {
        public string Reply = "";
        public int Calls;
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        { Calls++; return Task.FromResult(new ChatResponse(Reply, new TokenUsage(1, 1), "chat-model")); }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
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

    public ClauseAskCliTests()
    {
        _proj = Path.Combine(_root, "proj");
        _agent = Path.Combine(_proj, ".cadagent");
        _std = Path.Combine(_root, "standards-src");
        Directory.CreateDirectory(_agent);
        Directory.CreateDirectory(_std);
        File.WriteAllText(Path.Combine(_std, "extraction-electrical.md"), ExtractionMd);
        File.WriteAllText(Path.Combine(_std, "MinerU_建筑电气制图标准__20261120133023.json"), MinerUJson);
        CommandRouter.LlmClientFactory = (p, k) => _llm;
        var store = LlmConfigStore.Load(Path.Combine(_agent, "llm-profiles.json"));
        store.Upsert(new ProviderProfile("chat", "https://example.test/v1", "chat-model", false, DataPolicy.CloudAllowed, new ProfileLimits()));
        store.SetActive("chat");
        store.UpsertEmbedding(new EmbeddingProfile("emb", "https://example.test/emb", "emb-model", 4, 20, 30));
        store.SetActiveEmbedding("emb");
        store.Save();
        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", "sk-test");
        CommandRouter.EmbeddingClientFactoryForTests = (p, k) => new EmbeddingClient(p, k, _embedHandler);
    }

    public void Dispose()
    {
        CommandRouter.LlmClientFactory = null;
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

    private void SeedIndexAndVectors()
    {
        Assert.Equal(0, Run("clause", "index").Code);
        ClauseVectorStore.Save(ClauseVectorStore.PathFor(_agent), new ClauseVectors(
            ClauseVectorStore.Version, "emb-model", 4, 800,
            ClauseVectorStore.HashIndexFile(ClauseIndexStore.PathFor(_agent)),
            new[] { new ClauseVector(ClauseId, 0, "th", new[] { 1f, 0f, 0f, 0f }) }));
    }

    [Fact]
    public void Ask_WithoutEgressConfirm_ExitsOneAndDoesNotCallLlm()
    {
        SeedIndexAndVectors();
        _llm.Reply = $"应 [clause:{ClauseId}]。";
        var (code, _, err) = Run("clause", "ask", "线宽怎么选");
        Assert.Equal(1, code);
        Assert.Contains("--confirm-egress", err);
        Assert.Equal(0, _llm.Calls);
    }

    [Fact]
    public void Ask_WithConfirm_ReturnsCitedAnswer_Audits_AndDoesNotRewriteIndex()
    {
        SeedIndexAndVectors();
        string idxBefore = ClauseVectorStore.HashIndexFile(ClauseIndexStore.PathFor(_agent));
        _llm.Reply = $"图线宽度应根据图纸类型选用 [clause:{ClauseId}]。";
        var (code, stdout, _) = Run("clause", "ask", "线宽怎么选", "--confirm-egress");
        Assert.Equal(0, code);
        Assert.Contains("派生回答，非原文", stdout);
        Assert.Contains(ClauseId, stdout);
        Assert.Equal(1, _llm.Calls);
        Assert.Equal(idxBefore, ClauseVectorStore.HashIndexFile(ClauseIndexStore.PathFor(_agent)));   // 不回写 index
        var ask = new SqliteAuditStore(Path.Combine(_agent, "audit.db")).ReadAll()
            .Select(r => r.Entry).Single(e => e.Kind == "clause-ask");
        using var pd = JsonDocument.Parse(ask.ParamsJson);
        Assert.False(pd.RootElement.GetProperty("refused").GetBoolean());
        Assert.Contains(ClauseId, pd.RootElement.GetProperty("recalled").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains(ClauseId, pd.RootElement.GetProperty("cited").EnumerateArray().Select(x => x.GetString()));
        Assert.False(string.IsNullOrEmpty(pd.RootElement.GetProperty("questionHash").GetString()));
    }

    [Fact]
    public void Ask_CitationOutsideRecall_ExitsThree_AuditsRefused()
    {
        SeedIndexAndVectors();
        _llm.Reply = "见 [clause:other#9.9.9]。";
        var (code, _, err) = Run("clause", "ask", "线宽怎么选", "--confirm-egress");
        Assert.Equal(3, code);
        Assert.Contains("拒答", err);
        var ask = new SqliteAuditStore(Path.Combine(_agent, "audit.db")).ReadAll()
            .Select(r => r.Entry).Single(e => e.Kind == "clause-ask");
        using var pd = JsonDocument.Parse(ask.ParamsJson);
        Assert.True(pd.RootElement.GetProperty("refused").GetBoolean());
    }

    /// <summary>终审 I2：出境闸时序——<agentDir>/local-only.txt 存在时 clause ask 在查询嵌入（任何网络调用）之前
    /// 即被拒：exit 1 且查询嵌入 handler 零调用（旧时序先发 DashScope 嵌入才过闸 = 禁前已出境）。</summary>
    [Fact]
    public void Ask_LocalOnly_BlockedBeforeQueryEmbed_HandlerZeroCalls()
    {
        SeedIndexAndVectors();
        File.WriteAllText(Path.Combine(_agent, "local-only.txt"), "本项目禁止数据出境\n");
        _llm.Reply = $"应 [clause:{ClauseId}]。";
        var (code, _, err) = Run("clause", "ask", "线宽怎么选", "--confirm-egress");
        Assert.Equal(1, code);
        Assert.Contains("出境", err);
        Assert.Equal(0, _embedHandler.Calls);   // 查询嵌入零调用（闸在任何网络调用之前）
        Assert.Equal(0, _llm.Calls);
    }
}
