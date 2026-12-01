using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CadAgent.Acceptance;

namespace CadAgent.Acceptance.Tests;

/// <summary>
/// Task 6：Green 全链（spec §8.3/§8.4）——合成 DXF 走真实 CLI 全链
/// intake → 直接扫描 → 自动裁定 → 重扫 → run(add-text) → 审计验链 → rollback，
/// 并断言源标本字节不变。工作目录/审计库全部落在夹具临时根目录内，由夹具清理。
/// </summary>
public sealed class GreenRunnerTests
{
    [Fact]
    public void Run_SyntheticGreen_PassesAndPreservesSourceBytes()
    {
        using var fixture = new AcceptanceFixture();
        string scenario = fixture.WriteScenario();
        string outDir = fixture.NewOutputDir();
        byte[] before = File.ReadAllBytes(fixture.SpecimenPath);

        AcceptanceReport report = GreenRunner.Run(scenario, fixture.Root, fixture.Root, outDir, allowDirty: true);

        Assert.Equal(AcceptanceStatus.Pass, report.OverallStatus);
        Assert.True(report.LiveGreenExecuted);
        Assert.Contains(report.Cases, c => c.Id == "green-rollback" && c.Status == CaseStatus.Passed);
        Assert.Equal(before, File.ReadAllBytes(fixture.SpecimenPath));
    }

    [Fact]
    public void Run_WrongSpecimenSha_FailsBeforeCopy()
    {
        using var fixture = new AcceptanceFixture();
        string scenario = fixture.WriteScenario(sha256: new string('0', 64));
        string outDir = fixture.NewOutputDir();

        AcceptanceReport report = GreenRunner.Run(scenario, fixture.Root, fixture.Root, outDir, allowDirty: true);

        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.False(report.LiveGreenExecuted);
        // 副本未创建：SHA 闸在隔离目录/复制之前闭合。
        Assert.Empty(Directory.EnumerateDirectories(fixture.Root, "acceptance-green-*"));
    }

    [Fact]
    public void Run_SyntheticGreen_ReportPassesStrictValidationWithoutAbsolutePaths()
    {
        using var fixture = new AcceptanceFixture();
        string scenario = fixture.WriteScenario();
        string outDir = fixture.NewOutputDir();

        AcceptanceReport report = GreenRunner.Run(scenario, fixture.Root, fixture.Root, outDir, allowDirty: true);
        Assert.Equal(AcceptanceStatus.Pass, report.OverallStatus);

        string reportJson = File.ReadAllText(Path.Combine(outDir, "report.json"));
        Assert.DoesNotContain(fixture.Root, reportJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Path.GetTempPath(), reportJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("acceptance-green-fixture-", reportJson, StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(Environment.UserName))
        {
            Assert.DoesNotContain(Environment.UserName, reportJson, StringComparison.OrdinalIgnoreCase);
        }

        CliResult rendered = RunCli(
            "report", "--input", Path.Combine(outDir, "report.json"), "--format", "json");
        Assert.True(rendered.ExitCode == 0, rendered.Stdout + rendered.Stderr);
        Assert.Contains("green", rendered.Stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void Cli_RunProfileArgumentValidation_RejectsMissingOrForeignOptions()
    {
        using var fixture = new AcceptanceFixture();

        CliResult missingGreen = RunCli(
            "run", "--profile", "green", "--out", fixture.NewOutputDir());
        Assert.Equal(3, missingGreen.ExitCode);

        CliResult smokeWithGreenOption = RunCli(
            "run", "--profile", "smoke", "--out", fixture.NewOutputDir(),
            "--scenario", fixture.WriteScenario());
        Assert.Equal(3, smokeWithGreenOption.ExitCode);

        CliResult corpusWithGreenOption = RunCli(
            "run", "--profile", "corpus",
            "--manifest", Path.Combine(fixture.Root, "manifest.json"),
            "--root", fixture.Root,
            "--specimen-root", fixture.Root,
            "--out", fixture.NewOutputDir());
        Assert.Equal(3, corpusWithGreenOption.ExitCode);
    }

    private static CliResult RunCli(params string[] arguments)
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
        startInfo.ArgumentList.Add(typeof(AcceptanceReport).Assembly.Location);
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("无法启动验收 CLI。");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            return new CliResult(-1, stdout.GetAwaiter().GetResult(), "timeout");
        }

        return new CliResult(
            process.ExitCode,
            stdout.GetAwaiter().GetResult(),
            stderr.GetAwaiter().GetResult());
    }
}
