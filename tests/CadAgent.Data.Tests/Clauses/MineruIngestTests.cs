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
}
