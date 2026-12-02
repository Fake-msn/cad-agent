using System.Diagnostics;
using System.Text;
using System.Text.Json;
using CadAgent.Acceptance;
using CadAgent.Core;

namespace CadAgent.Acceptance.Tests;

/// <summary>
/// Task 6：Green 全链（spec §8.3/§8.4）——合成 DXF 走真实 CLI 全链
/// intake → 直接扫描 → 自动裁定 → 重扫 → run(add-text) → 审计验链 → rollback，
/// 并断言源标本字节不变。工作目录/审计库全部落在夹具临时根目录内，由夹具清理。
/// </summary>
public sealed class GreenRunnerTests
{
    /// <summary>通过run的真实 case 集（不含 green-decision:*，其数量随裁定结果变化）。</summary>
    private static readonly string[] ChainCaseIds =
    {
        "green-git-worktree",
        "green-scenario",
        "green-specimen-sha",
        "green-isolation",
        "green-intake",
        "green-skill",
        "green-scan",
        "green-adjudication",
        "green-rescan",
        "green-tx",
        "green-audit",
        "green-rollback",
        "green-source-bytes",
        "green-copy-bytes",
        "green-audit-verify",
        "green-cleanup"
    };

    [Fact]
    public void Run_SyntheticGreen_PassesWithFullChainCasesAndDecisions()
    {
        using var fixture = new AcceptanceFixture();
        string scenario = fixture.WriteScenario();
        string outDir = fixture.NewOutputDir();
        byte[] before = File.ReadAllBytes(fixture.SpecimenPath);

        AcceptanceReport report = GreenRunner.Run(scenario, fixture.Root, fixture.Root, outDir, allowDirty: true);

        Assert.Equal(AcceptanceStatus.Pass, report.OverallStatus);
        Assert.Equal(0, report.ExitCode);
        Assert.True(report.LiveGreenExecuted);
        // 全链每一步一个 case，顺序固定（裁定决定 case 单列，不参与本断言）。
        Assert.Equal(
            ChainCaseIds,
            report.Cases
                .Where(item => !item.Id.StartsWith("green-decision:", StringComparison.Ordinal))
                .Select(item => item.Id));
        Assert.All(report.Cases, item => Assert.Equal(CaseStatus.Passed, item.Status));

        // 裁定决定入报告（spec §8.3.4 第 4 步）：层规则唯一命中 DIM_SYMB → Annotation。
        AcceptanceCase decision = Assert.Single(report.Cases, item => item.Id == "green-decision:layer:DIM_SYMB");
        Assert.Contains("Annotation", decision.Reason, StringComparison.Ordinal);
        Assert.Contains("unique-deterministic", decision.Reason, StringComparison.Ordinal);
        Assert.Equal("Annotation", decision.Evidence["value"]);
        Assert.Equal("unique-deterministic", decision.Evidence["rule"]);
        Assert.Equal("1", decision.Evidence["confidence"]);
        Assert.False(decision.Evidence.ContainsKey("distance"));

        // tx-start/tx-commit 绑定本次 txId（SnapshotRef 目录名），并证明事务改变了内容。
        AcceptanceCase audit = Assert.Single(report.Cases, item => item.Id == "green-audit");
        Assert.False(string.IsNullOrWhiteSpace(audit.Evidence["txId"]));
        Assert.NotEqual(audit.Evidence["txStartBefore"], audit.Evidence["txCommitAfter"]);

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
        Assert.Equal(1, report.ExitCode);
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
        Assert.Contains("green-decision:layer:DIM_SYMB", reportJson, StringComparison.Ordinal);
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
    public void Run_DirtyWorkTreeWithoutAllowDirty_FailsBeforeCopy()
    {
        using var fixture = new AcceptanceFixture();
        string repo = CreateDirtyRepository(fixture.Root);
        string scenario = fixture.WriteScenario();
        string outDir = fixture.NewOutputDir();
        byte[] before = File.ReadAllBytes(fixture.SpecimenPath);

        AcceptanceReport report = GreenRunner.Run(
            scenario, fixture.Root, fixture.Root, outDir, allowDirty: false,
            specimenOverride: null, workingDirectory: repo, gitProbe: null);

        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.Equal(1, report.ExitCode);
        Assert.False(report.LiveGreenExecuted);
        Assert.True(report.DirtyTree);
        // 独立 case：脏树闸；且闸闭合于复制/CLI 之前（无任何后续 case、无隔离目录）。
        AcceptanceCase gate = Assert.Single(report.Cases);
        Assert.Equal("green-git-worktree", gate.Id);
        Assert.Equal(CaseStatus.Failed, gate.Status);
        Assert.Empty(Directory.EnumerateDirectories(fixture.Root, "acceptance-green-*"));
        Assert.Equal(before, File.ReadAllBytes(fixture.SpecimenPath));
        Assert.Equal("dirty\n", File.ReadAllText(Path.Combine(repo, "untracked.txt")));
    }

    [Fact]
    public void Run_DirtyWorkTreeWithAllowDirty_PassesAndPreservesSourceBytes()
    {
        using var fixture = new AcceptanceFixture();
        string repo = CreateDirtyRepository(fixture.Root);
        string scenario = fixture.WriteScenario();
        string outDir = fixture.NewOutputDir();
        byte[] before = File.ReadAllBytes(fixture.SpecimenPath);

        AcceptanceReport report = GreenRunner.Run(
            scenario, fixture.Root, fixture.Root, outDir, allowDirty: true,
            specimenOverride: null, workingDirectory: repo, gitProbe: null);

        Assert.Equal(AcceptanceStatus.Pass, report.OverallStatus);
        Assert.True(report.LiveGreenExecuted);
        Assert.True(report.DirtyTree);
        AcceptanceCase gate = Assert.Single(report.Cases, item => item.Id == "green-git-worktree");
        Assert.Equal(CaseStatus.Passed, gate.Status);
        Assert.Equal(before, File.ReadAllBytes(fixture.SpecimenPath));
    }

    [Fact]
    public void Run_InjectedGitProbeDirty_IsRejectedWithoutGit()
    {
        using var fixture = new AcceptanceFixture();
        string scenario = fixture.WriteScenario();
        string outDir = fixture.NewOutputDir();
        var probed = new List<string>();

        AcceptanceReport report = GreenRunner.Run(
            scenario, fixture.Root, fixture.Root, outDir, allowDirty: false,
            specimenOverride: null, workingDirectory: fixture.Root,
            gitProbe: directory =>
            {
                probed.Add(directory);
                return new GreenRunner.GitSnapshot("deadbeef", Dirty: true);
            });

        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.False(report.LiveGreenExecuted);
        Assert.Equal(Path.GetFullPath(fixture.Root), Assert.Single(probed));
        Assert.Equal("green-git-worktree", Assert.Single(report.Cases).Id);
        Assert.Empty(Directory.EnumerateDirectories(fixture.Root, "acceptance-green-*"));
    }

    [Fact]
    public void Run_MappedLayerAssertionUnmet_FailsAndCleansUp()
    {
        using var fixture = new AcceptanceFixture();
        string scenario = fixture.WriteScenario(
            mutate: node => node["assertions"]!["requireMappedLayersAtLeast"] = 99);
        string outDir = fixture.NewOutputDir();
        byte[] before = File.ReadAllBytes(fixture.SpecimenPath);

        AcceptanceReport report = GreenRunner.Run(scenario, fixture.Root, fixture.Root, outDir, allowDirty: true);

        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.Equal(1, report.ExitCode);
        Assert.False(report.LiveGreenExecuted);
        AcceptanceCase rescan = Assert.Single(report.Cases, item => item.Id == "green-rescan");
        Assert.Equal(CaseStatus.Failed, rescan.Status);
        Assert.Contains("99", rescan.Reason, StringComparison.Ordinal);
        // 中途失败不得留下隔离目录；源标本字节不变；后续步骤不伪造 Passed。
        Assert.Empty(Directory.EnumerateDirectories(fixture.Root, "acceptance-green-*"));
        Assert.Equal(before, File.ReadAllBytes(fixture.SpecimenPath));
        Assert.DoesNotContain(report.Cases, item => item.Id is "green-tx" or "green-rollback");
        Assert.Equal(CaseStatus.Passed, Assert.Single(report.Cases, item => item.Id == "green-cleanup").Status);
    }

    [Fact]
    public void BelongsToTx_BindsBySnapshotDirectoryAndRejectsForeignOrMissing()
    {
        AuditEntry Entry(string snapshotRef) => new(
            DateTimeOffset.UtcNow, "tester", "Draw", "session", "plan",
            "tx-start", "plan-1", "{}", "A", "A", snapshotRef, "plan-1");

        Assert.True(GreenRunner.BelongsToTx(Entry(Path.Combine("snapshots", "tx-1", "copy.dxf")), "tx-1"));
        Assert.True(GreenRunner.BelongsToTx(Entry("snapshots/tx-1/copy.dxf"), "tx-1"));
        Assert.False(GreenRunner.BelongsToTx(Entry(Path.Combine("snapshots", "tx-2", "copy.dxf")), "tx-1"));
        Assert.False(GreenRunner.BelongsToTx(Entry(string.Empty), "tx-1"));
        Assert.False(GreenRunner.BelongsToTx(Entry(Path.Combine("snapshots", "tx-1", "copy.dxf")), string.Empty));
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

        // green 拒绝 corpus 专属参数（--manifest / --solution）。
        CliResult greenWithManifest = RunCli(
            "run", "--profile", "green",
            "--scenario", fixture.WriteScenario(),
            "--specimen-root", fixture.Root,
            "--work-root", fixture.Root,
            "--manifest", Path.Combine(fixture.Root, "manifest.json"),
            "--out", fixture.NewOutputDir());
        Assert.Equal(3, greenWithManifest.ExitCode);

        CliResult greenWithSolution = RunCli(
            "run", "--profile", "green",
            "--scenario", fixture.WriteScenario(),
            "--specimen-root", fixture.Root,
            "--work-root", fixture.Root,
            "--solution", Path.Combine(fixture.Root, "CadAgent.sln"),
            "--out", fixture.NewOutputDir());
        Assert.Equal(3, greenWithSolution.ExitCode);
    }

    [Fact]
    public void Cli_RunGreenSpecimenOverrideMissingPath_FailsWithCaseReason()
    {
        using var fixture = new AcceptanceFixture();
        string outDir = fixture.NewOutputDir();
        string missing = Path.Combine(fixture.Root, "missing-specimen.dxf");

        CliResult result = RunCli(
            "run", "--profile", "green",
            "--scenario", fixture.WriteScenario(),
            "--specimen-root", fixture.Root,
            "--work-root", fixture.Root,
            "--specimen", missing,
            "--out", outDir,
            "--allow-dirty");

        // 约定：runner 级失败＝Fail/1（参数形状本身合法，故不是 exit 3）。
        Assert.Equal(1, result.ExitCode);
        string reportJson = File.ReadAllText(Path.Combine(outDir, "report.json"));
        Assert.Contains("green-specimen-sha", reportJson, StringComparison.Ordinal);
        Assert.Contains("\"Failed\"", reportJson, StringComparison.Ordinal);
        Assert.Contains("\"liveGreenExecuted\": false", reportJson, StringComparison.Ordinal);
        Assert.Empty(Directory.EnumerateDirectories(fixture.Root, "acceptance-green-*"));
    }

    /// <summary>
    /// 在夹具临时根下构造真实脏树：`git init` + 一个未跟踪文件。
    /// 只落在 %TEMP% 内，不触碰本仓库工作树。
    /// </summary>
    private static string CreateDirtyRepository(string parent)
    {
        string repository = Path.Combine(parent, "git-dirty");
        Directory.CreateDirectory(repository);
        CliResult init = RunProcess("git", repository, "init");
        Assert.True(init.ExitCode == 0, init.Stdout + init.Stderr);
        File.WriteAllText(Path.Combine(repository, "untracked.txt"), "dirty\n", new UTF8Encoding(false));
        return repository;
    }

    private static CliResult RunProcess(string fileName, string workingDirectory, params string[] arguments)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = workingDirectory
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException($"无法启动 {fileName}。");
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
