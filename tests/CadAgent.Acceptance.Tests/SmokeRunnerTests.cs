using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using CadAgent.Acceptance;

namespace CadAgent.Acceptance.Tests;

public sealed class SmokeRunnerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "acceptance-smoke-tests-" + Guid.NewGuid().ToString("N"));

    public SmokeRunnerTests()
    {
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void Run_SyntheticClosure_PassesAndMarksRealCorpusNotExecuted()
    {
        string outDir = Path.Combine(_root, "report");

        AcceptanceReport report = SmokeRunner.Run(outDir, allowDirty: true);

        Assert.Equal(AcceptanceStatus.Pass, report.OverallStatus);
        Assert.Equal(0, report.ExitCode);
        Assert.False(report.RealCorpusExecuted);
        Assert.False(report.LiveGreenExecuted);
        Assert.Contains(report.Cases, c => c.Id == "synthetic-tx-rollback" && c.Status == CaseStatus.Passed);
        Assert.Contains(report.Cases, c => c.Id == "synthetic-source-bytes" && c.Status == CaseStatus.Passed);
        Assert.Contains(report.Cases, c => c.Id == "temp-cleanup" && c.Status == CaseStatus.Passed);
        Assert.True(File.Exists(Path.Combine(outDir, "report.json")));
        Assert.True(File.Exists(Path.Combine(outDir, "report.md")));
        string reportJson = File.ReadAllText(Path.Combine(outDir, "report.json"));
        Assert.DoesNotContain("acceptance-smoke-", reportJson);
        Assert.DoesNotContain("SourcePath", reportJson);
        Assert.DoesNotContain("confirmedBy", reportJson);
        if (!string.IsNullOrEmpty(Environment.UserName))
        {
            Assert.DoesNotContain(Environment.UserName, reportJson);
        }

        string markdown = File.ReadAllText(Path.Combine(outDir, "report.md"));
        Assert.Contains("真实语料未执行", markdown);
        Assert.Contains("真实 Green 未执行", markdown);
    }

    [Fact]
    public void Run_NonEmptyOutputDirectory_ReturnsInvalid()
    {
        string outDir = Path.Combine(_root, "report");
        Directory.CreateDirectory(outDir);
        string keepPath = Path.Combine(outDir, "keep.txt");
        File.WriteAllText(keepPath, "keep");

        AcceptanceReport report = SmokeRunner.Run(outDir, allowDirty: true);

        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.Equal(3, report.ExitCode);
        Assert.Equal("keep", File.ReadAllText(keepPath));
        Assert.False(File.Exists(Path.Combine(outDir, "report.json")));
    }

    [Fact]
    public void CliRunner_AppendsProjectAndCapturesOutput()
    {
        string projectDir = Path.Combine(_root, "cli-project");

        CliResult result = CliRunner.Run(projectDir, "roles", "show");

        Assert.Equal(0, result.ExitCode);
        Assert.NotEmpty(result.Stdout);
        Assert.Equal(string.Empty, result.Stderr);
        Assert.True(Directory.Exists(Path.Combine(projectDir, ".cadagent")));
    }

    [Fact]
    public void Cli_RunSmokeProfile_ReturnsPassAndWritesReport()
    {
        string outDir = Path.Combine(_root, "cli-report");

        CliResult result = RunCli("run", "--profile", "smoke", "--out", outDir, "--allow-dirty");

        Assert.True(result.ExitCode == 0, result.Stdout + result.Stderr);
        Assert.Contains("真实语料未执行", result.Stdout);
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "report.json")));
        Assert.Equal("Pass", json.RootElement.GetProperty("overallStatus").GetString());
        Assert.False(json.RootElement.GetProperty("realCorpusExecuted").GetBoolean());
        Assert.False(json.RootElement.GetProperty("liveGreenExecuted").GetBoolean());
    }

    [Fact]
    public void Cli_ReportMarkdown_RendersFromJsonInput()
    {
        string reportDir = Path.Combine(_root, "report-input");
        AcceptanceReportWriter.Write(reportDir, NewReport());
        string input = Path.Combine(reportDir, "report.json");

        CliResult result = RunCli("report", "--input", input, "--format", "markdown");

        Assert.True(result.ExitCode == 0, result.Stdout + result.Stderr);
        Assert.Contains("真实语料未执行", result.Stdout);
        Assert.Contains("真实 Green 未执行", result.Stdout);
        Assert.Contains("synthetic-case", result.Stdout);
    }

    [Fact]
    public void Cli_ReportInvalidSchema_ReturnsInvalid()
    {
        string input = Path.Combine(_root, "invalid-report.json");
        File.WriteAllText(input, "{}");

        CliResult result = RunCli("report", "--input", input, "--format", "json");

        Assert.Equal(3, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
        using JsonDocument error = JsonDocument.Parse(result.Stderr);
        Assert.False(error.RootElement.GetProperty("ok").GetBoolean());
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private static AcceptanceReport NewReport() => new(
        "1", Guid.NewGuid().ToString("N"), "smoke", AcceptanceStatus.Pass, 0,
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow, 1, "abc", false,
        RuntimeInformation.OSDescription, RuntimeInformation.OSArchitecture.ToString(),
        Environment.Version.ToString(), "8.0", null, null,
        new Dictionary<string, string>(), null, null, false, false,
        new[]
        {
            new AcceptanceCase("synthetic-case", "smoke", CaseStatus.Passed, "ok", 1, null, null, null,
                new Dictionary<string, string>())
        });

    private CliResult RunCli(params string[] arguments)
    {
        var startInfo = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        startInfo.ArgumentList.Add(typeof(SmokeRunner).Assembly.Location);
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("无法启动验收 CLI。");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(30_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw new TimeoutException("验收 CLI 执行超时。");
        }

        return new CliResult(process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }
}
