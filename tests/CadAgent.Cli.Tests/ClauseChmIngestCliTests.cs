using CadAgent.Cli;

namespace CadAgent.Cli.Tests;

public class ClauseChmIngestCliTests
{
    [Fact]
    public void ChmIngest_UsageGuard_NoArgs_Exit1()
    {
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "clause", "chm-ingest" }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("用法: clause chm-ingest", ew.ToString());
    }

    [Fact]
    public void ChmIngest_MissingChm_Exit1WithMessage()
    {
        string dir = Directory.CreateTempSubdirectory("cst-cli-").FullName;
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "clause", "chm-ingest", Path.Combine(dir, "nope.chm"), "--project", dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("CHM", ew.ToString());
        Directory.Delete(dir, true);
    }
}
