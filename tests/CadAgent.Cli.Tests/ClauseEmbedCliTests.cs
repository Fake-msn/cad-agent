using System.Text;
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Cli;
using CadAgent.Data.Clauses;
using CadAgent.Llm;

namespace CadAgent.Cli.Tests;

public class ClauseEmbedCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("cst-embcli-").FullName;
    public void Dispose()
    {
        CommandRouter.EmbeddingClientFactoryForTests = null;
        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", null);
        try { Directory.Delete(_dir, true); } catch { }
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls++;
            var body = request.Content!.ReadAsStringAsync(ct).Result;
            using var d = JsonDocument.Parse(body);
            int n = d.RootElement.GetProperty("input").GetProperty("contents").GetArrayLength();
            var embs = Enumerable.Range(0, n).Select(i => new { index = i, embedding = new[] { 0.1f, 0.2f, 0.3f, 0.4f } }).ToArray();
            string json = JsonSerializer.Serialize(new { output = new { embeddings = embs } });
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }
    }

    [Fact]
    public void Embed_WritesVectors_ThenResumeIsNoop()
    {
        // 索引夹具
        string idxJson = JsonSerializer.Serialize(new ClauseIndex(
            new[] { new ClauseRecord("s#1.1", "s", null, "pending-original", "1.1", null, "条文甲", null, null,
                ClauseLayer.Verified, "source-text", null, null, "x.htm", ClauseFlags.None) },
            new Dictionary<string, string> { ["a"] = "b" }, Array.Empty<string>()));
        Directory.CreateDirectory(Path.Combine(_dir, ".cadagent"));
        File.WriteAllText(ClauseIndexStore.PathFor(Path.Combine(_dir, ".cadagent")), idxJson);

        var store = LlmConfigStore.Load(Path.Combine(_dir, ".cadagent", "llm-profiles.json"));
        store.UpsertEmbedding(new EmbeddingProfile("emb", "https://example.test/e", "m", 4, 20, 30));
        store.SetActiveEmbedding("emb");
        store.Save();

        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", "sk-test");
        var h = new FakeHandler();
        CommandRouter.EmbeddingClientFactoryForTests = (p, k) => new EmbeddingClient(p, k, h);

        var sw = new StringWriter(); var ew = new StringWriter();
        Assert.Equal(0, CommandRouter.Run(new[] { "clause", "embed", "--project", _dir }, sw, ew));
        Assert.Equal(1, h.Calls);
        var v = ClauseVectorStore.Load(ClauseVectorStore.PathFor(Path.Combine(_dir, ".cadagent")))!;
        Assert.Single(v.Vectors);

        sw = new StringWriter(); ew = new StringWriter();
        Assert.Equal(0, CommandRouter.Run(new[] { "clause", "embed", "--project", _dir, "--resume" }, sw, ew));
        Assert.Equal(1, h.Calls); // 第二次没有新调用
    }
}
