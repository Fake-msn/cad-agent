using System.Text.Json;
using CadAgent.Acceptance;

namespace CadAgent.Acceptance.Tests;

public sealed class AcceptanceReportWriterTests
{
    [Fact]
    public void Write_EmitsJsonAndMarkdown_AndRedactsAbsolutePathByDefault()
    {
        string dir = NewOutputDirectory();
        AcceptanceReport report = NewReport();

        AcceptanceReportWriter.Write(dir, report);

        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "report.json")));
        string markdown = File.ReadAllText(Path.Combine(dir, "report.md"));
        JsonElement root = json.RootElement;
        string evidencePath = root.GetProperty("cases")[0].GetProperty("evidence").GetProperty("path").GetString()!;

        Assert.Equal("Pass", root.GetProperty("overallStatus").GetString());
        Assert.Equal("Passed", root.GetProperty("cases")[0].GetProperty("status").GetString());
        Assert.False(root.TryGetProperty("OverallStatus", out _));
        Assert.Equal("secret.dwg", evidencePath);
        Assert.DoesNotContain(Path.GetTempPath(), evidencePath);
        Assert.Equal(1, root.GetProperty("summary").GetProperty("passed").GetInt32());
        Assert.Contains("真实语料未执行", markdown);
        Assert.Contains("真实 Green 未执行", markdown);
        Assert.DoesNotContain(Path.GetTempPath(), markdown);
        Assert.Equal(NewReportSecretPath(), report.Cases[0].Evidence["path"]);
    }

    [Fact]
    public void Write_RedactsAllPathEvidenceKeys_WithoutMutatingInput()
    {
        string dir = NewOutputDirectory();
        string root = Path.Combine(Path.GetTempPath(), "acceptance-private", "drawings");
        string file = Path.Combine(root, "secret.dwg");
        var evidence = new Dictionary<string, string>
        {
            ["path"] = file,
            ["file"] = file,
            ["root"] = root,
            ["directory"] = root,
            ["sha256"] = "abc"
        };
        AcceptanceReport report = NewReport() with
        {
            Cases = new[] { NewReport().Cases[0] with { Evidence = evidence } }
        };

        AcceptanceReportWriter.Write(dir, report);

        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "report.json")));
        JsonElement writtenEvidence = json.RootElement.GetProperty("cases")[0].GetProperty("evidence");
        Assert.Equal("secret.dwg", writtenEvidence.GetProperty("path").GetString());
        Assert.Equal("secret.dwg", writtenEvidence.GetProperty("file").GetString());
        Assert.Equal("drawings", writtenEvidence.GetProperty("root").GetString());
        Assert.Equal("drawings", writtenEvidence.GetProperty("directory").GetString());
        Assert.Equal("abc", writtenEvidence.GetProperty("sha256").GetString());
        Assert.Equal(file, evidence["path"]);
        Assert.Equal(root, evidence["root"]);
    }

    [Fact]
    public void Write_IncludePaths_PreservesEvidencePaths()
    {
        string dir = NewOutputDirectory();
        AcceptanceReport report = NewReport();

        AcceptanceReportWriter.Write(dir, report, includePaths: true);

        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "report.json")));
        Assert.Equal(NewReportSecretPath(), json.RootElement.GetProperty("cases")[0].GetProperty("evidence").GetProperty("path").GetString());
    }

    [Theory]
    [InlineData("report.json")]
    [InlineData("report.md")]
    public void Write_RejectsExistingFinalReport_AndLeavesNoTemporaryFiles(string existingFileName)
    {
        string dir = NewOutputDirectory();
        Directory.CreateDirectory(dir);
        string existingPath = Path.Combine(dir, existingFileName);
        File.WriteAllText(existingPath, "sentinel");

        Assert.Throws<IOException>(() => AcceptanceReportWriter.Write(dir, NewReport()));

        Assert.Equal("sentinel", File.ReadAllText(existingPath));
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Fact]
    public void Write_MarkdownShowsCountsAndFirstFailureReason()
    {
        string dir = NewOutputDirectory();
        AcceptanceCase passed = NewReport().Cases[0];
        AcceptanceReport report = NewReport() with
        {
            OverallStatus = AcceptanceStatus.Fail,
            ExitCode = AcceptanceExitCodes.Failure,
            Cases = new[]
            {
                passed,
                passed with { Id = "failed-case", Status = CaseStatus.Failed, Reason = "boom" },
                passed with { Id = "skipped-case", Status = CaseStatus.Skipped },
                passed with { Id = "missing-case", Status = CaseStatus.MissingPrerequisite }
            }
        };

        AcceptanceReportWriter.Write(dir, report);

        string markdown = File.ReadAllText(Path.Combine(dir, "report.md"));
        Assert.Contains("通过 1", markdown);
        Assert.Contains("失败 1", markdown);
        Assert.Contains("跳过 1", markdown);
        Assert.Contains("缺少前置 1", markdown);
        Assert.Contains("failed-case: boom", markdown);
    }

    private static string NewOutputDirectory()
        => Path.Combine(Path.GetTempPath(), "acceptance-report-" + Guid.NewGuid().ToString("N"));

    private static string NewReportSecretPath()
        => Path.Combine(Path.GetTempPath(), "secret.dwg");

    private static AcceptanceReport NewReport() => new(
        "1", Guid.NewGuid().ToString("N"), "smoke", AcceptanceStatus.Pass, 0,
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1, "abc", false, "win", "x64", "8.0", "8.0",
        null, null, new Dictionary<string, string>(), null, null, false, false,
        new[] { new AcceptanceCase("smoke", "smoke", CaseStatus.Passed, "ok", 1, null, null, null,
            new Dictionary<string, string> { ["path"] = NewReportSecretPath() }) });
}
