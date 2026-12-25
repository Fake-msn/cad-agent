using CadAgent.Cli;
using CadAgent.Data.Clauses;

namespace CadAgent.Cli.Tests;

public class ClauseIngestCliTests
{
    private sealed class FakeMineru : IMineruClient
    {
        public Task<string> ExtractLayoutJsonAsync(string fileName, byte[] pdfBytes, CadAgent.Core.MineruOptions options, CancellationToken ct = default)
            => Task.FromResult("""{"pdf_info":[{"page_idx":0,"para_blocks":[{"type":"title","lines":[{"spans":[{"content":"4.1 一般规定"}]}]},{"type":"text","lines":[{"spans":[{"content":"正文。"}]}]}]}]}""");
    }

    [Fact]
    public void Cli_Usage_MissingArgs_Exit1()
    {
        string project = Path.Combine(Path.GetTempPath(), "cadagent-ingest-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(project);
        try
        {
            var sw = new StringWriter();
            var ew = new StringWriter();
            int rc = CommandRouter.Run(new[] { "clause", "ingest", "--project", project }, sw, ew);
            Assert.Equal(1, rc);
            Assert.Contains("用法", ew.ToString());
        }
        finally { Directory.Delete(project, true); }
    }

    [Fact]
    public void Cli_MissingToken_Exit1()
    {
        string project = Path.Combine(Path.GetTempPath(), "cadagent-ingest-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(project, ".cadagent"));
        string pdf = Path.Combine(project, "x.pdf");
        File.WriteAllBytes(pdf, new byte[] { 1 });
        string? old = Environment.GetEnvironmentVariable("MINERU_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("MINERU_TOKEN", null);
            var sw = new StringWriter();
            var ew = new StringWriter();
            int rc = CommandRouter.Run(new[] { "clause", "ingest", pdf, "--name", "GBXXXX", "--project", project, "--standards", project }, sw, ew);
            Assert.Equal(1, rc);
            Assert.Contains("MinerU token", ew.ToString());
        }
        finally
        {
            Environment.SetEnvironmentVariable("MINERU_TOKEN", old);
            Directory.Delete(project, true);
        }
    }

    // I-5（同机理）：落盘失败不写审计——--standards 指向已有文件 → ClauseIngestService.Write
    // 的 CreateDirectory 抛异常 → 落盘失败 exit 1；审计在 Write 成功后才打开 → 无 clause-ingested 行。
    [Fact]
    public void Cli_WriteFails_Exit1_NoAuditRow()
    {
        string project = Path.Combine(Path.GetTempPath(), "cadagent-ingest-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(project, ".cadagent"));
        string pdf = Path.Combine(project, "x.pdf");
        File.WriteAllBytes(pdf, new byte[] { 1 });
        string standardsAsFile = Path.Combine(project, "not-a-dir");
        File.WriteAllText(standardsAsFile, "x");
        var prev = CommandRouter.MineruClientFactoryForTests;
        CommandRouter.MineruClientFactoryForTests = (_, _) => new FakeMineru();
        string? old = Environment.GetEnvironmentVariable("MINERU_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("MINERU_TOKEN", "test-token");
            var sw = new StringWriter();
            var ew = new StringWriter();
            int rc = CommandRouter.Run(new[] { "clause", "ingest", pdf, "--name", "GBXXXX", "--project", project, "--standards", standardsAsFile }, sw, ew);
            Assert.Equal(1, rc);
            Assert.Contains("落盘失败", ew.ToString());
            Assert.Equal("", sw.ToString().Trim());
            string auditDb = Path.Combine(project, ".cadagent", "audit.db");
            Assert.False(File.Exists(auditDb));            // 落盘失败即返回：不建/不写审计库
            Assert.Empty(Directory.GetFiles(project, "MinerU_*", SearchOption.TopDirectoryOnly));
        }
        finally
        {
            CommandRouter.MineruClientFactoryForTests = prev;
            Environment.SetEnvironmentVariable("MINERU_TOKEN", old);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Directory.Delete(project, true);
        }
    }

    [Fact]
    public void Cli_WithFakeClient_WritesStampedJson()
    {
        string project = Path.Combine(Path.GetTempPath(), "cadagent-ingest-cli-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(project, ".cadagent"));
        string standards = Path.Combine(project, "standards-src");
        Directory.CreateDirectory(standards);
        string pdf = Path.Combine(project, "x.pdf");
        File.WriteAllBytes(pdf, new byte[] { 1 });
        var prev = CommandRouter.MineruClientFactoryForTests;
        CommandRouter.MineruClientFactoryForTests = (_, _) => new FakeMineru();
        string? old = Environment.GetEnvironmentVariable("MINERU_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("MINERU_TOKEN", "test-token");
            var sw = new StringWriter();
            var ew = new StringWriter();
            int rc = CommandRouter.Run(new[] { "clause", "ingest", pdf, "--name", "GBXXXX", "--project", project, "--standards", standards }, sw, ew);
            Assert.Equal(0, rc);
            Assert.Single(Directory.GetFiles(standards, "MinerU_GBXXXX__*.json"));
            Assert.Contains("\"entries\":1", sw.ToString().Replace(" ", ""));

            // T4 台账补强（终审修复波）：审计断言——clause-ingested kind + 先落盘后审计。
            // 先落盘后审计的可观测口径：审计行 Target 指向的戳记文件此刻已在磁盘上
            // （Write 先于 audit.Append；若顺序颠倒，落盘失败时会有审计行而无产物）。
            using var audit = new CadAgent.Core.SqliteAuditStore(Path.Combine(project, ".cadagent", "audit.db"));
            var row = audit.ReadAll().Single(r => r.Entry.Kind == "clause-ingested");
            Assert.Equal("clause", row.Entry.Source);
            string stamped = Directory.GetFiles(standards, "MinerU_GBXXXX__*.json").Single();
            Assert.Equal(stamped, row.Entry.Target);          // 审计指向已落盘产物
            Assert.True(File.Exists(row.Entry.Target));        // 先落盘后审计：读审计时产物必在
            Assert.Contains("entries", row.Entry.ParamsJson);
        }
        finally
        {
            CommandRouter.MineruClientFactoryForTests = prev;
            Environment.SetEnvironmentVariable("MINERU_TOKEN", old);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();   // audit.db 池化连接先清再删（套件惯例）
            Directory.Delete(project, true);
        }
    }
}
