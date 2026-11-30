using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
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
    public void Run_OutputParentIsFile_ReturnsInvalidInsteadOfThrowing()
    {
        string blockedParent = Path.Combine(_root, "blocked-parent");
        File.WriteAllText(blockedParent, "keep");
        string outDir = Path.Combine(blockedParent, "report");

        AcceptanceReport report = SmokeRunner.Run(outDir, allowDirty: true);

        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.Equal(3, report.ExitCode);
        Assert.Equal("keep", File.ReadAllText(blockedParent));
    }

    [Fact]
    public void Run_OutputPathIsExistingFile_ReturnsInvalid()
    {
        string outDir = Path.Combine(_root, "report-file");
        File.WriteAllText(outDir, "keep");

        AcceptanceReport report = SmokeRunner.Run(outDir, allowDirty: true);

        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.Equal(3, report.ExitCode);
        Assert.Equal("keep", File.ReadAllText(outDir));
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

        CliResult rendered = RunCli(
            "report", "--input", Path.Combine(outDir, "report.json"), "--format", "json");
        Assert.True(rendered.ExitCode == 0, rendered.Stdout + rendered.Stderr);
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

    [Fact]
    public void Cli_ReportJson_WritesJsonToStdout()
    {
        string input = WriteReportInput("valid-report.json");
        string expected = File.ReadAllText(input);

        CliResult result = RunCli("report", "--input", input, "--format", "json");

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.Stderr);
        Assert.Equal(expected + Environment.NewLine, result.Stdout);
    }

    [Fact]
    public void Cli_ReportMarkdown_OutWritesFileWithoutStdout()
    {
        string input = WriteReportInput("valid-report.json");
        string output = Path.Combine(_root, "rendered.md");

        CliResult result = RunCli("report", "--input", input, "--format", "markdown", "--out", output);

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
        Assert.Equal(string.Empty, result.Stderr);
        string markdown = File.ReadAllText(output);
        Assert.Contains("真实语料未执行", markdown);
        Assert.Contains("synthetic-case", markdown);
    }

    [Fact]
    public void Cli_ReportOut_RefusesOverwrite()
    {
        string input = WriteReportInput("valid-report.json");
        string output = Path.Combine(_root, "existing.md");
        File.WriteAllText(output, "sentinel");

        CliResult result = RunCli("report", "--input", input, "--format", "markdown", "--out", output);

        Assert.Equal(3, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
        Assert.Equal("sentinel", File.ReadAllText(output));
        using JsonDocument error = JsonDocument.Parse(result.Stderr);
        Assert.False(error.RootElement.GetProperty("ok").GetBoolean());
    }

    [Fact]
    public void Cli_ReportIoFailure_DoesNotLeakPathsOrUser()
    {
        string input = WriteReportInput("valid-report.json");
        string blockedParent = Path.Combine(_root, "blocked-parent");
        File.WriteAllText(blockedParent, "keep");
        string output = Path.Combine(blockedParent, "rendered.md");

        CliResult result = RunCli("report", "--input", input, "--format", "markdown", "--out", output);

        Assert.Equal(3, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
        Assert.DoesNotContain(blockedParent, result.Stderr);
        Assert.DoesNotContain(_root, result.Stderr);
        Assert.DoesNotContain(Path.GetTempPath(), result.Stderr);
        if (!string.IsNullOrWhiteSpace(Environment.UserName))
        {
            Assert.DoesNotContain(Environment.UserName, result.Stderr);
        }

        using JsonDocument error = JsonDocument.Parse(result.Stderr);
        Assert.False(error.RootElement.GetProperty("ok").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(error.RootElement.GetProperty("error").GetString()));
    }

    [Theory]
    [InlineData("schema-version")]
    [InlineData("profile")]
    [InlineData("overall-status")]
    [InlineData("exit-code")]
    [InlineData("started-at")]
    [InlineData("finished-before-started")]
    [InlineData("duration")]
    [InlineData("git-commit")]
    [InlineData("os")]
    [InlineData("architecture")]
    [InlineData("dotnet-runtime")]
    [InlineData("dotnet-sdk")]
    [InlineData("manifest-sha")]
    [InlineData("scenario-sha")]
    [InlineData("trx-sha")]
    [InlineData("skill-hashes-empty")]
    [InlineData("skill-hash-invalid")]
    [InlineData("cases-null")]
    [InlineData("case-id-null")]
    [InlineData("case-profile-null")]
    [InlineData("case-reason-null")]
    [InlineData("case-status-invalid")]
    [InlineData("case-duration-negative")]
    [InlineData("case-input-sha-invalid")]
    [InlineData("case-evidence-null")]
    [InlineData("summary-mismatch")]
    [InlineData("smoke-real-corpus")]
    [InlineData("smoke-live-green")]
    [InlineData("missing-schema-version")]
    [InlineData("missing-cases")]
    [InlineData("missing-summary")]
    public void Cli_ReportStrictValidation_RejectsInvalidReportBeforeRendering(string mutation)
    {
        string input = WriteReportInput("invalid-report.json", root => MutateReport(root, mutation));
        string output = Path.Combine(_root, "must-not-render.md");

        CliResult result = RunCli(
            "report", "--input", input, "--format", "markdown", "--out", output);

        Assert.Equal(3, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
        Assert.False(File.Exists(output));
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
        new Dictionary<string, string> { ["cadagent"] = new string('a', 64) }, null, null, false, false,
        new[]
        {
            new AcceptanceCase("synthetic-case", "smoke", CaseStatus.Passed, "ok", 1, null, null, null,
                new Dictionary<string, string>())
        });

    private string WriteReportInput(string fileName, Action<JsonObject>? mutate = null)
    {
        string reportDir = Path.Combine(_root, "report-source-" + Guid.NewGuid().ToString("N"));
        AcceptanceReportWriter.Write(reportDir, NewReport());
        string source = Path.Combine(reportDir, "report.json");
        JsonObject root = JsonNode.Parse(File.ReadAllText(source))!.AsObject();
        mutate?.Invoke(root);
        string input = Path.Combine(_root, fileName);
        File.WriteAllText(input, root.ToJsonString());
        return input;
    }

    private static void MutateReport(JsonObject root, string mutation)
    {
        switch (mutation)
        {
            case "schema-version":
                root["schemaVersion"] = "2";
                break;
            case "profile":
                root["profile"] = "other";
                break;
            case "overall-status":
                root["overallStatus"] = "Unknown";
                break;
            case "exit-code":
                root["exitCode"] = 1;
                break;
            case "started-at":
                root["startedAtUtc"] = "not-a-date";
                break;
            case "finished-before-started":
                root["startedAtUtc"] = "2026-01-02T00:00:00Z";
                root["finishedAtUtc"] = "2026-01-01T00:00:00Z";
                break;
            case "duration":
                root["durationMs"] = -1;
                break;
            case "git-commit":
                root["gitCommit"] = " ";
                break;
            case "os":
                root["os"] = string.Empty;
                break;
            case "architecture":
                root["architecture"] = null;
                break;
            case "dotnet-runtime":
                root["dotnetRuntime"] = string.Empty;
                break;
            case "dotnet-sdk":
                root["dotnetSdk"] = null;
                break;
            case "manifest-sha":
                root["manifestSha256"] = "abc";
                break;
            case "scenario-sha":
                root["scenarioSha256"] = new string('z', 64);
                break;
            case "trx-sha":
                root["trxSha256"] = "abc";
                break;
            case "skill-hashes-empty":
                root["skillPackageHashes"] = new JsonObject();
                break;
            case "skill-hash-invalid":
                root["skillPackageHashes"] = new JsonObject { ["cadagent"] = "abc" };
                break;
            case "cases-null":
                root["cases"] = null;
                break;
            case "case-id-null":
                root["cases"]![0]!["id"] = null;
                break;
            case "case-profile-null":
                root["cases"]![0]!["profile"] = null;
                break;
            case "case-reason-null":
                root["cases"]![0]!["reason"] = null;
                break;
            case "case-status-invalid":
                root["cases"]![0]!["status"] = "Unknown";
                break;
            case "case-duration-negative":
                root["cases"]![0]!["durationMs"] = -1;
                break;
            case "case-input-sha-invalid":
                root["cases"]![0]!["inputSha256"] = "abc";
                break;
            case "case-evidence-null":
                root["cases"]![0]!["evidence"] = null;
                break;
            case "summary-mismatch":
                root["summary"]!["passed"] = 0;
                break;
            case "smoke-real-corpus":
                root["realCorpusExecuted"] = true;
                break;
            case "smoke-live-green":
                root["liveGreenExecuted"] = true;
                break;
            case "missing-schema-version":
                root.AsObject().Remove("schemaVersion");
                break;
            case "missing-cases":
                root.AsObject().Remove("cases");
                break;
            case "missing-summary":
                root.AsObject().Remove("summary");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mutation), mutation, "未知报告变更。");
        }
    }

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
