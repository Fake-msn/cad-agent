using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using CadAgent.Core;

namespace CadAgent.Data.Clauses;

/// <summary>MinerU 解析客户端契约（测试可假实现）。</summary>
public interface IMineruClient
{
    Task<string> ExtractLayoutJsonAsync(string fileName, byte[] pdfBytes, MineruOptions options, CancellationToken ct = default);
}

/// <summary>
/// MinerU v4 API：POST /file-urls/batch → PUT 上传 → GET /extract-results/batch/{id} 轮询 → 下 zip →
/// 只认 *layout.json（v4 无 middle.json，缺即抛 InvalidDataException——坑 1）。
/// 参数与 2026-12-23 回补脚本 submit_mineru.py 一致（enable_formula/enable_table/language/model_version/files）。
/// </summary>
public sealed class MineruClient : IMineruClient, IDisposable
{
    public const string DefaultBaseUrl = "https://mineru.net/api/v4";
    private readonly HttpClient _http;
    private readonly string _token;
    private readonly string _baseUrl;

    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(15);
    public int MaxPolls { get; set; } = 240;

    public MineruClient(string token, HttpMessageHandler? handler = null, string baseUrl = DefaultBaseUrl)
    {
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.Timeout = TimeSpan.FromSeconds(120);
        _token = token;
        _baseUrl = baseUrl.TrimEnd('/');
    }

    public async Task<string> ExtractLayoutJsonAsync(string fileName, byte[] pdfBytes, MineruOptions options, CancellationToken ct = default)
    {
        var file = new Dictionary<string, object?> { ["name"] = fileName, ["data_id"] = "1" };
        if (options.Mode == MineruMode.Ocr) file["is_ocr"] = true;
        else if (options.Mode == MineruMode.Text) file["is_ocr"] = false;
        // Auto：不填 is_ocr（服务端自行判定）

        string body = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["enable_formula"] = options.EnableFormula,
            ["enable_table"] = options.EnableTable,
            ["language"] = options.Language,
            ["model_version"] = "vlm",
            ["files"] = new[] { file },
        });
        using var post = new HttpRequestMessage(HttpMethod.Post, _baseUrl + "/file-urls/batch")
        { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        post.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        using var postResp = await _http.SendAsync(post, ct);
        string postJson = await postResp.Content.ReadAsStringAsync(ct);
        if (!postResp.IsSuccessStatusCode)
            throw new InvalidOperationException($"MinerU 建批失败 HTTP {(int)postResp.StatusCode}");
        using var d = JsonDocument.Parse(postJson);
        int code = d.RootElement.GetProperty("code").GetInt32();
        if (code != 0)
        {
            // msg 可能缺省——TryGetProperty 给固定文案，不抛 KeyNotFoundException（错误诊断如实报 code）
            string msg = d.RootElement.TryGetProperty("msg", out var bm) ? bm.GetString() ?? "" : "";
            throw new InvalidOperationException(
                $"MinerU 建批失败 code={code} msg={(msg.Length > 0 ? msg : "（响应无 msg 字段）")}");
        }
        string batchId = d.RootElement.GetProperty("data").GetProperty("batch_id").GetString()!;
        string uploadUrl = d.RootElement.GetProperty("data").GetProperty("file_urls")[0].GetString()!;

        using (var put = new HttpRequestMessage(HttpMethod.Put, uploadUrl) { Content = new ByteArrayContent(pdfBytes) })
        {
            using var putResp = await _http.SendAsync(put, ct);
            if (!putResp.IsSuccessStatusCode)
                throw new InvalidOperationException($"MinerU 上传失败 HTTP {(int)putResp.StatusCode}");
        }

        for (int i = 0; i < MaxPolls; i++)
        {
            using var poll = new HttpRequestMessage(HttpMethod.Get, _baseUrl + "/extract-results/batch/" + batchId);
            poll.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
            using var pollResp = await _http.SendAsync(poll, ct);
            string pj = await pollResp.Content.ReadAsStringAsync(ct);
            // 轮询响应全面体检：非 2xx / 非法 JSON / 缺 code / code != 0 / extract_result 空 → 干净 InvalidOperationException
            if (!pollResp.IsSuccessStatusCode)
                throw new InvalidOperationException($"MinerU 轮询失败 HTTP {(int)pollResp.StatusCode}");
            JsonDocument pd;
            try { pd = JsonDocument.Parse(pj); }
            catch (JsonException je) { throw new InvalidOperationException("MinerU 轮询响应非法 JSON", je); }
            using (pd)
            {
                var root = pd.RootElement;
                if (!root.TryGetProperty("code", out var pc) || !pc.TryGetInt32(out int pollCode))
                    throw new InvalidOperationException("MinerU 轮询失败：响应缺 code 字段");
                if (pollCode != 0)
                {
                    string pmsg = root.TryGetProperty("msg", out var pm) ? pm.GetString() ?? "" : "";
                    throw new InvalidOperationException(
                        $"MinerU 轮询失败 code={pollCode} msg={(pmsg.Length > 0 ? pmsg : "（响应无 msg 字段）")}");
                }
                if (!root.TryGetProperty("data", out var dataEl) || dataEl.ValueKind != JsonValueKind.Object
                    || !dataEl.TryGetProperty("extract_result", out var arr) || arr.ValueKind != JsonValueKind.Array
                    || arr.GetArrayLength() == 0)
                    throw new InvalidOperationException("MinerU 轮询返回空结果");
                var item = arr[0];
                string state = item.TryGetProperty("state", out var st) ? st.GetString() ?? "" : "";
                if (state == "done")
                {
                    if (!item.TryGetProperty("full_zip_url", out var zu) || zu.ValueKind != JsonValueKind.String)
                        throw new InvalidOperationException("MinerU 轮询结果缺 full_zip_url");
                    string zipUrl = zu.GetString()!;
                    using var zipResp = await _http.GetAsync(zipUrl, ct);
                    byte[] zipBytes = await zipResp.Content.ReadAsByteArrayAsync(ct);
                    return ExtractLayoutJsonFromZip(zipBytes);
                }
                if (state == "failed")
                    throw new InvalidOperationException(
                        $"MinerU 解析失败: {(item.TryGetProperty("err_msg", out var em) ? em.GetString() : "")}");
                await Task.Delay(PollInterval, ct);
            }
        }
        throw new InvalidOperationException($"MinerU 轮询超时（{MaxPolls} 次）");
    }

    /// <summary>从结果包 zip 取 layout.json（v4 只有 layout.json；缺则明确报错——坑 1）。</summary>
    public static string ExtractLayoutJsonFromZip(byte[] zipBytes)
    {
        using var zip = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        var entry = zip.Entries.FirstOrDefault(e =>
            e.Name.EndsWith("layout.json", StringComparison.OrdinalIgnoreCase));
        if (entry is null)
            throw new InvalidDataException("结果包缺 layout.json（MinerU v4 只产 layout.json，不接受 middle.json）");
        using var sr = new StreamReader(entry.Open(), Encoding.UTF8);
        return sr.ReadToEnd();
    }

    public void Dispose() => _http.Dispose();
}
