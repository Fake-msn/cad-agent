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
