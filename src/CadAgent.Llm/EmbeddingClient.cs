using System.Net;
using System.Text;
using System.Text.Json;
using CadAgent.Core;

namespace CadAgent.Llm;

public sealed class EmbeddingException : Exception
{
    public int? Status { get; }
    public string? RequestId { get; }
    public EmbeddingException(string message, int? status = null, string? requestId = null, Exception? inner = null)
        : base(message, inner) { Status = status; RequestId = requestId; }
}

/// <summary>
/// ③DashScope 多模态 embedding 客户端（spec §0.2 实测：POST 多模态端点；body UTF-8 JSON；
/// 单条 text ≤1024 token 由调用方切块保证；本客户端只做批量(≤BatchSize)打包/解析/429·5xx 有界重试）。
/// </summary>
public sealed class EmbeddingClient : IDisposable
{
    private const int MaxRetries = 3;
    internal static Func<int, Task> DelayForTests = ms => Task.Delay(ms);

    private readonly EmbeddingProfile _profile;
    private readonly string _apiKey;
    private readonly HttpClient _http;

    public EmbeddingClient(EmbeddingProfile profile, string apiKey, HttpMessageHandler? handler = null)
    {
        _profile = profile;
        _apiKey = apiKey;
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(profile.TimeoutSeconds);
    }

    public async Task<IReadOnlyList<float[]>> EmbedTextsAsync(IReadOnlyList<string> texts, CancellationToken ct = default)
    {
        if (texts.Count == 0) return Array.Empty<float[]>();
        if (texts.Count > _profile.BatchSize)
            throw new EmbeddingException($"批量超限: {texts.Count} > BatchSize {_profile.BatchSize}");
        string body = JsonSerializer.Serialize(new
        {
            model = _profile.Model,
            input = new { contents = texts.Select(t => new Dictionary<string, string> { ["text"] = t }).ToArray() },
            parameters = new { dimension = _profile.Dimension },
        });

        Exception? last = null;
        for (int attempt = 0; attempt <= MaxRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (attempt > 0) await DelayForTests(1000 * (1 << (attempt - 1)));   // 1s,2s,4s
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Post, _profile.Endpoint)
                {
                    Content = new StringContent(body, Encoding.UTF8, "application/json"),
                };
                req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _apiKey);
                using var resp = await _http.SendAsync(req, ct);
                string respBody = await resp.Content.ReadAsStringAsync(ct);

                if ((int)resp.StatusCode == 429 || (int)resp.StatusCode >= 500)
                {
                    last = new EmbeddingException($"HTTP {(int)resp.StatusCode}", (int)resp.StatusCode, TryRequestId(respBody));
                    continue;
                }
                if (!resp.IsSuccessStatusCode)
                {
                    var (code, msg, rid) = ParseError(respBody);
                    throw new EmbeddingException($"嵌入请求失败 HTTP {(int)resp.StatusCode} {code}: {msg}", (int)resp.StatusCode, rid);
                }
                return ParseVectors(respBody);
            }
            catch (HttpRequestException ex)
            {
                last = ex;
                continue;
            }
            catch (TaskCanceledException ex) when (!ct.IsCancellationRequested)   // 超时取消重试；调用方取消自然上抛
            {
                last = ex;
                continue;
            }
        }
        throw last as EmbeddingException ?? new EmbeddingException($"嵌入请求重试耗尽: {last?.Message}", inner: last);
    }

    private IReadOnlyList<float[]> ParseVectors(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var arr = doc.RootElement.GetProperty("output").GetProperty("embeddings");
        var list = new float[arr.GetArrayLength()][];
        foreach (var e in arr.EnumerateArray())
        {
            int idx = e.GetProperty("index").GetInt32();
            var vec = e.GetProperty("embedding").EnumerateArray().Select(x => x.GetSingle()).ToArray();
            if (vec.Length != _profile.Dimension)
                throw new EmbeddingException($"维度不符: 返回 {vec.Length} != {_profile.Dimension}");
            if (idx < 0 || idx >= list.Length) throw new EmbeddingException($"index 越界: {idx}");
            list[idx] = vec;
        }
        if (list.Any(v => v is null)) throw new EmbeddingException("返回向量缺失（index 不连续）");
        return list;
    }

    private static string? TryRequestId(string json)
    {
        try { using var d = JsonDocument.Parse(json); return d.RootElement.TryGetProperty("request_id", out var v) ? v.GetString() : null; }
        catch { return null; }
    }

    private static (string Code, string Msg, string? RequestId) ParseError(string json)
    {
        try
        {
            using var d = JsonDocument.Parse(json);
            string code = d.RootElement.TryGetProperty("code", out var c) ? c.GetString() ?? "" : "";
            string msg = d.RootElement.TryGetProperty("message", out var m) ? m.GetString() ?? "" : "";
            string? rid = d.RootElement.TryGetProperty("request_id", out var r) ? r.GetString() : null;
            return (code, msg, rid);
        }
        catch { return ("", json.Length > 200 ? json[..200] : json, null); }
    }

    public void Dispose() => _http.Dispose();
}
