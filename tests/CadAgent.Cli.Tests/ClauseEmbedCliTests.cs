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

    /// <summary>F1：--resume 读到坏 clause-vectors.json 不裸栈退出，按「无既有向量」全量重嵌 + resume-base-discard Warn 日志。</summary>
    [Fact]
    public void Resume_CorruptVectorsFile_FallsBackToFullEmbed_LogsDiscard()
    {
        string agentDir = Path.Combine(_dir, ".cadagent");
        string idxJson = JsonSerializer.Serialize(new ClauseIndex(
            new[]
            {
                new ClauseRecord("s#1.1", "s", null, "pending-original", "1.1", null, "条文甲", null, null,
                    ClauseLayer.Verified, "source-text", null, null, "x.htm", ClauseFlags.None),
                new ClauseRecord("s#1.2", "s", null, "pending-original", "1.2", null, "条文乙", null, null,
                    ClauseLayer.Verified, "source-text", null, null, "x.htm", ClauseFlags.None),
            },
            new Dictionary<string, string> { ["a"] = "b" }, Array.Empty<string>()));
        Directory.CreateDirectory(agentDir);
        File.WriteAllText(ClauseIndexStore.PathFor(agentDir), idxJson);
        File.WriteAllText(ClauseVectorStore.PathFor(agentDir), "{ 坏 JSON"); // 既有向量文件损坏

        var store = LlmConfigStore.Load(Path.Combine(agentDir, "llm-profiles.json"));
        store.UpsertEmbedding(new EmbeddingProfile("emb", "https://example.test/e", "m", 4, 20, 30));
        store.SetActiveEmbedding("emb");
        store.Save();

        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", "sk-test");
        var h = new FakeHandler();
        CommandRouter.EmbeddingClientFactoryForTests = (p, k) => new EmbeddingClient(p, k, h);

        var sw = new StringWriter(); var ew = new StringWriter();
        Assert.Equal(0, CommandRouter.Run(new[] { "clause", "embed", "--project", _dir, "--resume" }, sw, ew));

        var v = ClauseVectorStore.Load(ClauseVectorStore.PathFor(agentDir))!;
        Assert.Equal(2, v.Vectors.Count);                       // 全量向量写齐（无既有可续）
        Assert.Contains(v.Vectors, x => x.ClauseId == "s#1.1");
        Assert.Contains(v.Vectors, x => x.ClauseId == "s#1.2");
        Assert.Contains("vectors", sw.ToString());              // stdout 摘要 JSON 照旧

        string log = File.ReadAllText(ClauseLog.PathFor(agentDir));
        Assert.Contains("\"code\":\"resume-base-discard\"", log);
        Assert.Contains("\"level\":\"Warn\"", log);
        Assert.Contains("JsonException", log);                  // data 带 ex.GetType().Name
    }

    /// <summary>F1：--resume 读到无法解析的 clause-vectors.json（JSON null → InvalidDataException）同样按「无既有向量」全量重嵌。</summary>
    [Fact]
    public void Resume_UnparseableVectorsFile_AlsoFallsBackToFullEmbed()
    {
        string agentDir = Path.Combine(_dir, ".cadagent");
        string idxJson = JsonSerializer.Serialize(new ClauseIndex(
            new[] { new ClauseRecord("s#1.1", "s", null, "pending-original", "1.1", null, "条文甲", null, null,
                ClauseLayer.Verified, "source-text", null, null, "x.htm", ClauseFlags.None) },
            new Dictionary<string, string> { ["a"] = "b" }, Array.Empty<string>()));
        Directory.CreateDirectory(agentDir);
        File.WriteAllText(ClauseIndexStore.PathFor(agentDir), idxJson);
        File.WriteAllText(ClauseVectorStore.PathFor(agentDir), "null"); // 合法 JSON 但解析不出向量（Load 抛 InvalidDataException）

        var store = LlmConfigStore.Load(Path.Combine(agentDir, "llm-profiles.json"));
        store.UpsertEmbedding(new EmbeddingProfile("emb", "https://example.test/e", "m", 4, 20, 30));
        store.SetActiveEmbedding("emb");
        store.Save();

        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", "sk-test");
        var h = new FakeHandler();
        CommandRouter.EmbeddingClientFactoryForTests = (p, k) => new EmbeddingClient(p, k, h);

        var sw = new StringWriter(); var ew = new StringWriter();
        Assert.Equal(0, CommandRouter.Run(new[] { "clause", "embed", "--project", _dir, "--resume" }, sw, ew));

        var v = ClauseVectorStore.Load(ClauseVectorStore.PathFor(agentDir))!;
        Assert.Single(v.Vectors);                               // 全量重嵌写齐
        string log = File.ReadAllText(ClauseLog.PathFor(agentDir));
        Assert.Contains("\"code\":\"resume-base-discard\"", log);
        Assert.Contains("InvalidDataException", log);
    }

    /// <summary>终审 I2：clause embed 起手 local-only 硬闸——嵌入需出境，local-only.txt 存在时 exit 1、
    /// 零请求（handler 零调用）、stderr 含指引、ClauseLog stage=embed/code=local-only。</summary>
    [Fact]
    public void Embed_LocalOnly_RefusedWithoutAnyRequest()
    {
        string agentDir = Path.Combine(_dir, ".cadagent");
        string idxJson = JsonSerializer.Serialize(new ClauseIndex(
            new[] { new ClauseRecord("s#1.1", "s", null, "pending-original", "1.1", null, "条文甲", null, null,
                ClauseLayer.Verified, "source-text", null, null, "x.htm", ClauseFlags.None) },
            new Dictionary<string, string> { ["a"] = "b" }, Array.Empty<string>()));
        Directory.CreateDirectory(agentDir);
        File.WriteAllText(ClauseIndexStore.PathFor(agentDir), idxJson);
        var store = LlmConfigStore.Load(Path.Combine(agentDir, "llm-profiles.json"));
        store.UpsertEmbedding(new EmbeddingProfile("emb", "https://example.test/e", "m", 4, 20, 30));
        store.SetActiveEmbedding("emb");
        store.Save();
        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", "sk-test");
        File.WriteAllText(Path.Combine(agentDir, "local-only.txt"), "本项目禁止数据出境\n");

        var h = new FakeHandler();
        CommandRouter.EmbeddingClientFactoryForTests = (p, k) => new EmbeddingClient(p, k, h);
        var sw = new StringWriter(); var ew = new StringWriter();
        Assert.Equal(1, CommandRouter.Run(new[] { "clause", "embed", "--project", _dir }, sw, ew));
        Assert.Equal(0, h.Calls);                                        // 不发任何请求
        Assert.Contains("local-only 约束：嵌入需出境，已拒绝", ew.ToString());
        string log = File.ReadAllText(ClauseLog.PathFor(agentDir));
        Assert.Contains("\"stage\":\"embed\"", log);
        Assert.Contains("\"code\":\"local-only\"", log);
        Assert.Contains("\"level\":\"Error\"", log);
        Assert.False(File.Exists(ClauseVectorStore.PathFor(agentDir)));  // 不落任何向量
    }
}
