using System.Net;
using System.Text;
using System.Text.Json;
using CadAgent.Core;
using CadAgent.Llm;

namespace CadAgent.Llm.Tests;

public class EmbeddingClientTests
{
    private static EmbeddingProfile Profile() => new("emb", "https://example.test/emb", "tongyi-embedding-vision-plus-2026-03-06", Dimension: 4, BatchSize: 20, TimeoutSeconds: 30);

    private sealed class FakeHandler : HttpMessageHandler
    {
        public Func<HttpRequestMessage, string, HttpResponseMessage>? Respond;
        public List<string> Bodies = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Bodies.Add(body);
            return Respond!(request, body);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode code, string json) =>
        new(code) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static string OkBody(params float[][] vecs)
    {
        var embs = vecs.Select((v, i) => new { index = i, embedding = v }).ToArray();
        return JsonSerializer.Serialize(new { output = new { embeddings = embs }, usage = new { input_tokens = 10 } });
    }

    [Fact]
    public async Task EmbedTexts_PostsModelContentsDimension_AndParsesVectors()
    {
        var h = new FakeHandler { Respond = (_, __) => Json(HttpStatusCode.OK, OkBody(new[] { 0.1f, 0.2f, 0.3f, 0.4f })) };
        using var c = new EmbeddingClient(Profile(), "sk-test", h);
        var vs = await c.EmbedTextsAsync(new[] { "供电线路截面" });
        Assert.Single(vs);
        Assert.Equal(4, vs[0].Length);
        using var doc = JsonDocument.Parse(h.Bodies[0]);
        Assert.Equal("tongyi-embedding-vision-plus-2026-03-06", doc.RootElement.GetProperty("model").GetString());
        Assert.Equal(4, doc.RootElement.GetProperty("parameters").GetProperty("dimension").GetInt32());
        Assert.Equal("供电线路截面", doc.RootElement.GetProperty("input").GetProperty("contents")[0].GetProperty("text").GetString());
    }

    [Fact]
    public async Task EmbedTexts_Retries429ThenSucceeds()
    {
        int n = 0;
        EmbeddingClient.DelayForTests = _ => Task.CompletedTask;
        try
        {
            var h = new FakeHandler { Respond = (_, __) => ++n == 1
                ? Json((HttpStatusCode)429, "{\"code\":\"Throttling\"}")
                : Json(HttpStatusCode.OK, OkBody(new[] { 1f, 0f, 0f, 0f })) };
            using var c = new EmbeddingClient(Profile(), "sk-test", h);
            var vs = await c.EmbedTextsAsync(new[] { "x" });
            Assert.Single(vs);
            Assert.Equal(2, h.Bodies.Count);
        }
        finally { EmbeddingClient.DelayForTests = ms => Task.Delay(ms); }
    }

    [Fact]
    public async Task EmbedTexts_FinalFailure_ThrowsWithStatusAndRequestId()
    {
        EmbeddingClient.DelayForTests = _ => Task.CompletedTask;
        try
        {
            var h = new FakeHandler { Respond = (_, __) => Json(HttpStatusCode.BadRequest,
                "{\"code\":\"InvalidParameter\",\"message\":\"Required body invalid\",\"request_id\":\"req-9\"}") };
            using var c = new EmbeddingClient(Profile(), "sk-test", h);
            var ex = await Assert.ThrowsAsync<EmbeddingException>(() => c.EmbedTextsAsync(new[] { "x" }));
            Assert.Equal(400, ex.Status);
            Assert.Equal("req-9", ex.RequestId);
            Assert.Contains("InvalidParameter", ex.Message);
        }
        finally { EmbeddingClient.DelayForTests = ms => Task.Delay(ms); }
    }

    [Fact]
    public async Task EmbedTexts_DimensionMismatch_Throws()
    {
        var h = new FakeHandler { Respond = (_, __) => Json(HttpStatusCode.OK, OkBody(new[] { 1f, 2f })) };
        using var c = new EmbeddingClient(Profile(), "sk-test", h);
        await Assert.ThrowsAsync<EmbeddingException>(() => c.EmbedTextsAsync(new[] { "x" }));
    }

    [Fact]
    public async Task EmbedTexts_BatchOverLimit_ThrowsWithLimitInMessage_AndSendsNoRequest()
    {
        var h = new FakeHandler { Respond = (_, __) => Json(HttpStatusCode.OK, OkBody()) };
        using var c = new EmbeddingClient(Profile(), "sk-test", h);
        var texts = Enumerable.Repeat("x", 21).ToArray();   // BatchSize 20
        var ex = await Assert.ThrowsAsync<EmbeddingException>(() => c.EmbedTextsAsync(texts));
        Assert.Contains("批量超限", ex.Message);
        Assert.Contains("20", ex.Message);                   // 含批量上限
        Assert.Empty(h.Bodies);                              // handler 零调用
    }

    [Fact]
    public async Task EmbedTexts_RetryExhausted_ThrowsWithStatus500_AndFourRequests()
    {
        EmbeddingClient.DelayForTests = _ => Task.CompletedTask;
        try
        {
            var h = new FakeHandler { Respond = (_, __) => Json(HttpStatusCode.InternalServerError, "{\"code\":\"InternalError\"}") };
            using var c = new EmbeddingClient(Profile(), "sk-test", h);
            var ex = await Assert.ThrowsAsync<EmbeddingException>(() => c.EmbedTextsAsync(new[] { "x" }));
            Assert.Equal(500, ex.Status);
            Assert.Equal(4, h.Bodies.Count);                 // 1 正常 + 3 重试
        }
        finally { EmbeddingClient.DelayForTests = ms => Task.Delay(ms); }
    }

    [Fact]
    public async Task EmbedTexts_CancelledBeforeFirstRequest_ThrowsOperationCanceled_AndSendsNoRequest()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var h = new FakeHandler { Respond = (_, __) => Json(HttpStatusCode.OK, OkBody(new[] { 1f, 0f, 0f, 0f })) };
        using var c = new EmbeddingClient(Profile(), "sk-test", h);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => c.EmbedTextsAsync(new[] { "x" }, cts.Token));
        Assert.Empty(h.Bodies);                              // 未发出请求（不重试）
    }
}
