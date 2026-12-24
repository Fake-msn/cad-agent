using System.IO.Compression;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests.Clauses;

public class MineruIngestTests
{
    private const string LayoutJson =
        """{"pdf_info":[{"page_idx":0,"para_blocks":[{"type":"title","lines":[{"spans":[{"content":"4.1 一般规定"}]}]},{"type":"text","lines":[{"spans":[{"content":"条文正文。"}]}]}]}]}""";

    private static byte[] ZipWith(params (string Name, string Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, content) in entries)
            {
                var e = zip.CreateEntry(name);
                using var s = e.Open();
                var bytes = System.Text.Encoding.UTF8.GetBytes(content);
                s.Write(bytes, 0, bytes.Length);
            }
        return ms.ToArray();
    }

    private sealed class FakeHandler : HttpMessageHandler
    {
        private readonly byte[] _zip;
        public int Uploads { get; private set; }
        public FakeHandler(byte[] zip) => _zip = zip;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            string url = request.RequestUri!.ToString();
            if (request.Method == HttpMethod.Post && url.EndsWith("/file-urls/batch"))
                return Task.FromResult(Json("""{"code":0,"data":{"batch_id":"b1","file_urls":["https://upload/x"]}}"""));
            if (request.Method == HttpMethod.Put && url == "https://upload/x")
            {
                Uploads++;
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
            }
            if (request.Method == HttpMethod.Get && url.EndsWith("/extract-results/batch/b1"))
                return Task.FromResult(Json("""{"code":0,"data":{"extract_result":[{"data_id":"1","state":"done","full_zip_url":"https://zip/x"}]}}"""));
            if (request.Method == HttpMethod.Get && url == "https://zip/x")
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(_zip) });
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }

        private static HttpResponseMessage Json(string s) =>
            new(System.Net.HttpStatusCode.OK) { Content = new StringContent(s, System.Text.Encoding.UTF8, "application/json") };
    }

    private static HttpResponseMessage Json(string s) =>
        new(System.Net.HttpStatusCode.OK) { Content = new StringContent(s, System.Text.Encoding.UTF8, "application/json") };

    private sealed class ScriptHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;
        public ScriptHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            => Task.FromResult(_respond(request));
    }

    /// <summary>建批+上传成功，轮询响应由 pollRespond 生成（钉轮询错误分支）。</summary>
    private static Func<HttpRequestMessage, HttpResponseMessage> BatchOkPoll(Func<HttpResponseMessage> pollRespond) =>
        req =>
        {
            string url = req.RequestUri!.ToString();
            if (req.Method == HttpMethod.Post && url.EndsWith("/file-urls/batch"))
                return Json("""{"code":0,"data":{"batch_id":"b1","file_urls":["https://upload/x"]}}""");
            if (req.Method == HttpMethod.Put) return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
            if (req.Method == HttpMethod.Get && url.EndsWith("/extract-results/batch/b1")) return pollRespond();
            return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        };

    [Fact]
    public async Task Client_PollsAndExtractsLayoutJson()
    {
        var handler = new FakeHandler(ZipWith(("out/layout.json", LayoutJson)));
        using var client = new MineruClient("tok", handler) { PollInterval = TimeSpan.Zero };
        string json = await client.ExtractLayoutJsonAsync("a.pdf", new byte[] { 1, 2, 3 }, new CadAgent.Core.MineruOptions());
        Assert.Contains("pdf_info", json);
        Assert.Equal(1, handler.Uploads);
    }

    [Fact]
    public async Task Client_ZipMissingLayoutJson_Errors()
    {
        // v4 只认 layout.json；只有 middle.json = 缺 layout.json（坑 1）
        var handler = new FakeHandler(ZipWith(("out/middle.json", LayoutJson)));
        using var client = new MineruClient("tok", handler) { PollInterval = TimeSpan.Zero };
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.ExtractLayoutJsonAsync("a.pdf", new byte[] { 1 }, new CadAgent.Core.MineruOptions()));
        Assert.Contains("layout.json", ex.Message);
    }

    [Fact]
    public void Service_WritesStampedFile_AndSegments()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cadagent-ingest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var r = ClauseIngestService.Write(dir, "GB50098", LayoutJson, new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero));
            Assert.Equal(1, r.EntryCount);
            Assert.Empty(r.Warnings);
            Assert.True(File.Exists(r.OutPath));
            Assert.EndsWith("MinerU_GB50098__20261224100000.json", r.OutPath);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Service_RerunSameStandard_ReplacesOldStampedFile()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cadagent-ingest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var r1 = ClauseIngestService.Write(dir, "GB50098", LayoutJson, new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero));
            var r2 = ClauseIngestService.Write(dir, "GB50098", LayoutJson, new DateTimeOffset(2026, 12, 24, 11, 0, 0, TimeSpan.Zero));
            Assert.False(File.Exists(r1.OutPath));
            Assert.True(File.Exists(r2.OutPath));
            Assert.Single(Directory.GetFiles(dir, "MinerU_GB50098__*.json"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Service_ZeroEntries_ReportsReasonAndFallback()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cadagent-ingest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string zero = """{"pdf_info":[{"page_idx":0,"para_blocks":[{"type":"text","lines":[{"spans":[{"content":"没有条款号的内容"}]}]}]}]}""";
            var r = ClauseIngestService.Write(dir, "GBT762", zero, DateTimeOffset.UtcNow);
            Assert.Equal(0, r.EntryCount);
            Assert.Contains(r.Warnings, w => w.Contains("零条目"));
            Assert.Contains(r.Warnings, w => w.Contains("兜底"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Client_CreateBatchMissingMsg_ThrowsCleanError()
    {
        // 建批错误分支缺 msg 字段 → 干净 InvalidOperationException（含 code），而非 KeyNotFoundException
        var handler = new ScriptHandler(_ => Json("""{"code":1002}"""));
        using var client = new MineruClient("tok", handler) { PollInterval = TimeSpan.Zero };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.ExtractLayoutJsonAsync("a.pdf", new byte[] { 1 }, new CadAgent.Core.MineruOptions()));
        Assert.Contains("建批失败", ex.Message);
        Assert.Contains("code=1002", ex.Message);
    }

    [Fact]
    public async Task Client_PollHttpError_ThrowsCleanError()
    {
        // 轮询非 2xx → 干净「轮询失败 HTTP …」，而非 JsonException
        var handler = new ScriptHandler(BatchOkPoll(() =>
            new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError)));
        using var client = new MineruClient("tok", handler) { PollInterval = TimeSpan.Zero };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.ExtractLayoutJsonAsync("a.pdf", new byte[] { 1 }, new CadAgent.Core.MineruOptions()));
        Assert.Contains("轮询失败", ex.Message);
        Assert.Contains("500", ex.Message);
    }

    [Fact]
    public async Task Client_PollErrorCode_ThrowsCleanError()
    {
        // 轮询 2xx 但 code != 0 → 干净「轮询失败 code=… msg=…」
        var handler = new ScriptHandler(BatchOkPoll(() =>
            Json("""{"code":1002,"msg":"quota exceeded"}""")));
        using var client = new MineruClient("tok", handler) { PollInterval = TimeSpan.Zero };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.ExtractLayoutJsonAsync("a.pdf", new byte[] { 1 }, new CadAgent.Core.MineruOptions()));
        Assert.Contains("轮询失败", ex.Message);
        Assert.Contains("code=1002", ex.Message);
        Assert.Contains("quota exceeded", ex.Message);
    }

    [Fact]
    public async Task Client_PollEmptyExtractResult_ThrowsCleanError()
    {
        // extract_result 空数组 → 干净「轮询返回空结果」，而非 IndexOutOfRangeException
        var handler = new ScriptHandler(BatchOkPoll(() =>
            Json("""{"code":0,"data":{"extract_result":[]}}""")));
        using var client = new MineruClient("tok", handler) { PollInterval = TimeSpan.Zero };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.ExtractLayoutJsonAsync("a.pdf", new byte[] { 1 }, new CadAgent.Core.MineruOptions()));
        Assert.Contains("空结果", ex.Message);
    }

    [Fact]
    public async Task Client_PollInvalidJson_ThrowsCleanError()
    {
        // 轮询 2xx 但非 JSON 错误形 → 干净「轮询响应非法 JSON」，而非 JsonException
        var handler = new ScriptHandler(BatchOkPoll(() =>
            new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = new StringContent("<html>bad gateway</html>", System.Text.Encoding.UTF8, "text/html") }));
        using var client = new MineruClient("tok", handler) { PollInterval = TimeSpan.Zero };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.ExtractLayoutJsonAsync("a.pdf", new byte[] { 1 }, new CadAgent.Core.MineruOptions()));
        Assert.Contains("非法 JSON", ex.Message);
    }

    [Fact]
    public async Task Client_PollDoneMissingZipUrl_ThrowsCleanError()
    {
        // state=done 但缺 full_zip_url → 干净报错，而非 KeyNotFoundException
        var handler = new ScriptHandler(BatchOkPoll(() =>
            Json("""{"code":0,"data":{"extract_result":[{"data_id":"1","state":"done"}]}}""")));
        using var client = new MineruClient("tok", handler) { PollInterval = TimeSpan.Zero };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.ExtractLayoutJsonAsync("a.pdf", new byte[] { 1 }, new CadAgent.Core.MineruOptions()));
        Assert.Contains("full_zip_url", ex.Message);
    }

    [Fact]
    public async Task Client_PollStateFailed_ReportsErrMsg()
    {
        // Minor8 台账补强（终审修复波）：state=="failed" → 干净报错且 err_msg 透出（排障可见）。
        var handler = new ScriptHandler(BatchOkPoll(() =>
            Json("""{"code":0,"data":{"extract_result":[{"data_id":"1","state":"failed","err_msg":"页数超限"}]}}""")));
        using var client = new MineruClient("tok", handler) { PollInterval = TimeSpan.Zero };
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.ExtractLayoutJsonAsync("a.pdf", new byte[] { 1 }, new CadAgent.Core.MineruOptions()));
        Assert.Contains("解析失败", ex.Message);
        Assert.Contains("页数超限", ex.Message);
    }

    [Fact]
    public async Task Client_PollWaitingThenDone_ExtractsLayoutJson()
    {
        // Minor8 台账补强（终审修复波）：两阶段轮询——首查 waiting（非终态）续轮，次查 done 落包。
        int polls = 0;
        byte[] zip = ZipWith(("out/layout.json", LayoutJson));
        var handler = new ScriptHandler(req =>
        {
            string url = req.RequestUri!.ToString();
            if (req.Method == HttpMethod.Post && url.EndsWith("/file-urls/batch"))
                return Json("""{"code":0,"data":{"batch_id":"b1","file_urls":["https://upload/x"]}}""");
            if (req.Method == HttpMethod.Put) return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
            if (req.Method == HttpMethod.Get && url.EndsWith("/extract-results/batch/b1"))
            {
                polls++;
                return polls == 1
                    ? Json("""{"code":0,"data":{"extract_result":[{"data_id":"1","state":"waiting"}]}}""")
                    : Json("""{"code":0,"data":{"extract_result":[{"data_id":"1","state":"done","full_zip_url":"https://zip/x"}]}}""");
            }
            if (req.Method == HttpMethod.Get && url == "https://zip/x")
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(zip) };
            return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        });
        using var client = new MineruClient("tok", handler) { PollInterval = TimeSpan.Zero };
        string json = await client.ExtractLayoutJsonAsync("a.pdf", new byte[] { 1 }, new CadAgent.Core.MineruOptions());
        Assert.Contains("pdf_info", json);
        Assert.Equal(2, polls); // 等待中→done 两阶段：恰好轮询两次
    }
}
