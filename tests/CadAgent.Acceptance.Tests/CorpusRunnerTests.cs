using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CadAgent.Acceptance;

namespace CadAgent.Acceptance.Tests;

public sealed class CorpusRunnerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "acceptance-corpus-runner-" + Guid.NewGuid().ToString("N"));

    public CorpusRunnerTests()
    {
        Directory.CreateDirectory(_root);
    }

    [Fact]
    public void Run_PassedTrx_WritesLogsAndReportEvidence()
    {
        string corpusRoot = CreateCorpus();
        string manifest = Path.Combine(corpusRoot, "manifest.json");
        string solution = CreateSolution();
        string outputDir = Path.Combine(_root, "report-pass");
        string? capturedFileName = null;
        IReadOnlyList<string>? capturedArguments = null;
        string? capturedWorkingDirectory = null;

        AcceptanceReport report = CorpusRunner.Run(
            manifest, corpusRoot, solution, outputDir, allowDirty: true,
            (fileName, arguments, workingDirectory) =>
            {
                capturedFileName = fileName;
                capturedArguments = arguments;
                capturedWorkingDirectory = workingDirectory;
                WriteTrx(outputDir, "CadAgent.Data.Tests.trx", """
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <Results>
                        <UnitTestResult testName="corpus.passed" outcome="Passed" duration="00:00:00.1" />
                        <UnitTestResult testName="corpus.skipped" outcome="NotExecuted" duration="00:00:00" />
                      </Results>
                    </TestRun>
                    """);
                return new CorpusRunner.ProcessResult(0, "dotnet stdout", "dotnet stderr");
            });

        Assert.Equal(AcceptanceStatus.Pass, report.OverallStatus);
        Assert.Equal(0, report.ExitCode);
        Assert.True(report.RealCorpusExecuted);
        Assert.False(report.LiveGreenExecuted);
        Assert.Equal("dotnet", capturedFileName);
        Assert.NotNull(capturedArguments);
        Assert.Equal(_root, capturedWorkingDirectory);
        Assert.Equal("test", capturedArguments[0]);
        Assert.Equal(solution, capturedArguments[1]);
        Assert.Equal("--filter", capturedArguments[2]);
        Assert.Equal("Category=RealCorpus", capturedArguments[3]);
        Assert.Equal("--logger", capturedArguments[4]);
        Assert.Equal("trx", capturedArguments[5]);
        Assert.Equal("--results-directory", capturedArguments[6]);
        Assert.Equal(Path.Combine(outputDir, "trx"), capturedArguments[7]);
        Assert.Equal("dotnet stdout", File.ReadAllText(Path.Combine(outputDir, "logs", "dotnet-test.stdout.log")));
        Assert.Equal("dotnet stderr", File.ReadAllText(Path.Combine(outputDir, "logs", "dotnet-test.stderr.log")));
        Assert.Equal(Sha256File(manifest), report.ManifestSha256);
        Assert.Equal(
            AggregateSha256(Path.Combine(outputDir, "trx", "CadAgent.Data.Tests.trx")),
            report.TrxSha256);
        Assert.Contains("Category=RealCorpus", report.TestCommand);
        Assert.Contains("--logger trx", report.TestCommand);
        Assert.Equal(2, report.Cases.Count);
        Assert.All(report.Cases, item => Assert.Equal("CadAgent.Data.Tests.trx", item.Evidence["project"]));
        Assert.Contains(report.Cases, item => item.Id == "corpus.passed" && item.Status == CaseStatus.Passed);
        Assert.Contains(report.Cases, item => item.Id == "corpus.skipped" && item.Status == CaseStatus.Skipped);
        Assert.True(File.Exists(Path.Combine(outputDir, "report.json")));
        Assert.True(File.Exists(Path.Combine(outputDir, "report.md")));
    }

    [Fact]
    public void Run_TwoTrxFiles_MergesAllProjectsAndCountsFailure()
    {
        string corpusRoot = CreateCorpus();
        string outputDir = Path.Combine(_root, "report-two-trx-fail");

        AcceptanceReport report = CorpusRunner.Run(
            Path.Combine(corpusRoot, "manifest.json"), corpusRoot, CreateSolution(), outputDir, allowDirty: true,
            (_, _, _) =>
            {
                // 模拟 solution 运行：每个测试项目各写一个 TRX（文件名不再互相覆盖）。
                WriteTrx(outputDir, "CadAgent.View.Tests.trx", """
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <Results>
                        <UnitTestResult testName="view.one" outcome="Passed" duration="00:00:00.1" />
                        <UnitTestResult testName="view.two" outcome="Passed" duration="00:00:00.1" />
                        <UnitTestResult testName="view.three" outcome="Failed" duration="00:00:00.1"><Output><ErrorInfo><Message>view boom</Message></ErrorInfo></Output></UnitTestResult>
                      </Results>
                    </TestRun>
                    """);
                WriteTrx(outputDir, "CadAgent.Data.Tests.trx", """
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <Results>
                        <UnitTestResult testName="data.one" outcome="Passed" duration="00:00:00.1" />
                        <UnitTestResult testName="data.two" outcome="Passed" duration="00:00:00.1" />
                        <UnitTestResult testName="data.three" outcome="Passed" duration="00:00:00.1" />
                        <UnitTestResult testName="data.four" outcome="Passed" duration="00:00:00.1" />
                      </Results>
                    </TestRun>
                    """);
                return new CorpusRunner.ProcessResult(1, "one project failed", "failed");
            });

        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.Equal(1, report.ExitCode);
        Assert.True(report.RealCorpusExecuted);
        // 并集：Data 4 + View 3 = 7，不得只剩后写文件里的 3 条。
        Assert.Equal(7, report.Cases.Count);
        Assert.Equal(7, report.Cases.Select(item => item.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(6, report.Cases.Count(item => item.Status == CaseStatus.Passed));
        AcceptanceCase failed = Assert.Single(report.Cases, item => item.Status == CaseStatus.Failed);
        Assert.Equal("view.three", failed.Id);
        Assert.Contains("view boom", failed.Reason);
        Assert.Equal("CadAgent.View.Tests.trx", failed.Evidence["project"]);
        Assert.Equal(4, report.Cases.Count(item => item.Evidence["project"] == "CadAgent.Data.Tests.trx"));
        Assert.Equal(3, report.Cases.Count(item => item.Evidence["project"] == "CadAgent.View.Tests.trx"));
        // 聚合指纹按文件名 Ordinal 排序，与写盘顺序无关。
        Assert.Equal(
            AggregateSha256(
                Path.Combine(outputDir, "trx", "CadAgent.Data.Tests.trx"),
                Path.Combine(outputDir, "trx", "CadAgent.View.Tests.trx")),
            report.TrxSha256);
    }

    [Fact]
    public void Run_TwoTrxFilesAllPassed_ReturnsPassWithMergedCaseCount()
    {
        string corpusRoot = CreateCorpus();
        string outputDir = Path.Combine(_root, "report-two-trx-pass");

        AcceptanceReport report = CorpusRunner.Run(
            Path.Combine(corpusRoot, "manifest.json"), corpusRoot, CreateSolution(), outputDir, allowDirty: true,
            (_, _, _) =>
            {
                WriteTrx(outputDir, "CadAgent.View.Tests.trx", """
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <Results>
                        <UnitTestResult testName="view.one" outcome="Passed" duration="00:00:00.1" />
                        <UnitTestResult testName="view.two" outcome="Passed" duration="00:00:00.1" />
                        <UnitTestResult testName="view.three" outcome="Passed" duration="00:00:00.1" />
                      </Results>
                    </TestRun>
                    """);
                WriteTrx(outputDir, "CadAgent.Data.Tests.trx", """
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <Results>
                        <UnitTestResult testName="data.one" outcome="Passed" duration="00:00:00.1" />
                        <UnitTestResult testName="data.two" outcome="Passed" duration="00:00:00.1" />
                        <UnitTestResult testName="data.three" outcome="Passed" duration="00:00:00.1" />
                        <UnitTestResult testName="data.four" outcome="Passed" duration="00:00:00.1" />
                      </Results>
                    </TestRun>
                    """);
                return new CorpusRunner.ProcessResult(0, "all passed", string.Empty);
            });

        Assert.Equal(AcceptanceStatus.Pass, report.OverallStatus);
        Assert.Equal(0, report.ExitCode);
        Assert.True(report.RealCorpusExecuted);
        Assert.Equal(7, report.Cases.Count);
        Assert.All(report.Cases, item => Assert.Equal(CaseStatus.Passed, item.Status));
    }

    [Fact]
    public void Run_ProjectEvidence_DoesNotLeakMachineOrUserName()
    {
        string corpusRoot = CreateCorpus();
        string outputDir = Path.Combine(_root, "report-project-privacy");
        string trxName = $"{Environment.MachineName}_{Environment.UserName}_probe.trx";

        AcceptanceReport report = CorpusRunner.Run(
            Path.Combine(corpusRoot, "manifest.json"), corpusRoot, CreateSolution(), outputDir, allowDirty: true,
            (_, _, _) =>
            {
                WriteTrx(outputDir, trxName, """
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <Results>
                        <UnitTestResult testName="corpus.passed" outcome="Passed" duration="00:00:00.1" />
                      </Results>
                    </TestRun>
                    """);
                return new CorpusRunner.ProcessResult(0, "ok", string.Empty);
            });

        AcceptanceCase item = Assert.Single(report.Cases);
        Assert.DoesNotContain(Environment.MachineName, item.Evidence["project"], StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.UserName, item.Evidence["project"], StringComparison.OrdinalIgnoreCase);
        string reportJson = File.ReadAllText(Path.Combine(outputDir, "report.json"));
        Assert.DoesNotContain(Environment.MachineName, reportJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Environment.UserName, reportJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Run_CorruptTrxAmongValid_ReturnsFailWithoutDroppingValidCases()
    {
        string corpusRoot = CreateCorpus();
        string outputDir = Path.Combine(_root, "report-corrupt-trx");

        AcceptanceReport report = CorpusRunner.Run(
            Path.Combine(corpusRoot, "manifest.json"), corpusRoot, CreateSolution(), outputDir, allowDirty: true,
            (_, _, _) =>
            {
                WriteTrx(outputDir, "CadAgent.Data.Tests.trx", """
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <Results>
                        <UnitTestResult testName="data.one" outcome="Passed" duration="00:00:00.1" />
                        <UnitTestResult testName="data.two" outcome="Passed" duration="00:00:00.1" />
                      </Results>
                    </TestRun>
                    """);
                WriteTrx(outputDir, "CadAgent.View.Tests.trx", "{");
                return new CorpusRunner.ProcessResult(0, "dotnet reported success", string.Empty);
            });

        // 单个 TRX 损坏必须 fail-closed：既不能当成功，也不能丢掉其它项目的有效用例。
        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.Equal(1, report.ExitCode);
        Assert.True(report.RealCorpusExecuted);
        Assert.Contains(report.Cases, item => item.Id == "trx" && item.Status == CaseStatus.Failed);
        Assert.Equal(2, report.Cases.Count(item => item.Status == CaseStatus.Passed));
        Assert.All(
            report.Cases.Where(item => item.Status == CaseStatus.Passed),
            item => Assert.Equal("CadAgent.Data.Tests.trx", item.Evidence["project"]));
    }

    [Fact]
    public void Run_FailedTrx_ReturnsFailAndPreservesFailureMessage()
    {
        string corpusRoot = CreateCorpus();
        string outputDir = Path.Combine(_root, "report-fail");

        AcceptanceReport report = CorpusRunner.Run(
            Path.Combine(corpusRoot, "manifest.json"), corpusRoot, CreateSolution(), outputDir, allowDirty: true,
            (_, _, _) =>
            {
                WriteTrx(outputDir, "CadAgent.Data.Tests.trx", """
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <Results>
                        <UnitTestResult testName="corpus.failed" outcome="Failed" duration="00:00:00.2"><Output><ErrorInfo><Message>boom &amp; bad</Message></ErrorInfo></Output></UnitTestResult>
                      </Results>
                    </TestRun>
                    """);
                return new CorpusRunner.ProcessResult(1, string.Empty, "failed");
            });

        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.Equal(1, report.ExitCode);
        Assert.True(report.RealCorpusExecuted);
        AcceptanceCase failed = Assert.Single(report.Cases);
        Assert.Equal("corpus.failed", failed.Id);
        Assert.Equal(CaseStatus.Failed, failed.Status);
        Assert.Contains("boom & bad", failed.Reason);
    }

    [Fact]
    public void Run_Report_DoesNotLeakAbsolutePaths()
    {
        string corpusRoot = CreateCorpus();
        string solution = CreateSolution();
        string outputDir = Path.Combine(_root, "report-path-safety");
        string message = $"boom {corpusRoot} {solution} {outputDir}";

        AcceptanceReport report = CorpusRunner.Run(
            Path.Combine(corpusRoot, "manifest.json"), corpusRoot, solution, outputDir, allowDirty: true,
            (_, _, _) =>
            {
                WriteTrx(outputDir, "CadAgent.Data.Tests.trx", $"""
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <Results>
                        <UnitTestResult testName="corpus.failed" outcome="Failed" duration="00:00:00.2"><Output><ErrorInfo><Message>{System.Security.SecurityElement.Escape(message)}</Message></ErrorInfo></Output></UnitTestResult>
                      </Results>
                    </TestRun>
                    """);
                return new CorpusRunner.ProcessResult(1, string.Empty, "failed");
            });

        AcceptanceCase failed = Assert.Single(report.Cases);
        Assert.DoesNotContain(corpusRoot, failed.Reason);
        Assert.DoesNotContain(solution, failed.Reason);
        Assert.DoesNotContain(outputDir, failed.Reason);
        Assert.NotNull(report.TestCommand);
        Assert.DoesNotContain(solution, report.TestCommand);
        Assert.DoesNotContain(outputDir, report.TestCommand);
        string reportJson = File.ReadAllText(Path.Combine(outputDir, "report.json"));
        Assert.DoesNotContain(corpusRoot, reportJson);
        Assert.DoesNotContain(solution, reportJson);
        Assert.DoesNotContain(outputDir, reportJson);
    }

    [Fact]
    public void Run_AllSkippedTrx_ReturnsNotRunAndMarksRealCorpusNotExecuted()
    {
        string corpusRoot = CreateCorpus();
        string outputDir = Path.Combine(_root, "report-skipped");

        AcceptanceReport report = CorpusRunner.Run(
            Path.Combine(corpusRoot, "manifest.json"), corpusRoot, CreateSolution(), outputDir, allowDirty: true,
            (_, _, _) =>
            {
                WriteTrx(outputDir, "CadAgent.Data.Tests.trx", """
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <Results>
                        <UnitTestResult testName="corpus.skipped" outcome="NotExecuted" duration="00:00:00" />
                      </Results>
                    </TestRun>
                    """);
                return new CorpusRunner.ProcessResult(0, "no tests executed", string.Empty);
            });

        Assert.Equal(AcceptanceStatus.NotRun, report.OverallStatus);
        Assert.Equal(2, report.ExitCode);
        Assert.False(report.RealCorpusExecuted);
        AcceptanceCase skipped = Assert.Single(report.Cases);
        Assert.Equal(CaseStatus.Skipped, skipped.Status);
    }

    [Fact]
    public void Run_MissingManifest_ReturnsNotRunWithoutInvokingDotnet()
    {
        string corpusRoot = Path.Combine(_root, "missing-corpus");
        Directory.CreateDirectory(corpusRoot);
        string outputDir = Path.Combine(_root, "report-missing-manifest");
        bool invoked = false;

        AcceptanceReport report = CorpusRunner.Run(
            Path.Combine(corpusRoot, "manifest.json"), corpusRoot, CreateSolution(), outputDir, allowDirty: true,
            (_, _, _) =>
            {
                invoked = true;
                return new CorpusRunner.ProcessResult(0, string.Empty, string.Empty);
            });

        Assert.Equal(AcceptanceStatus.NotRun, report.OverallStatus);
        Assert.Equal(2, report.ExitCode);
        Assert.False(report.RealCorpusExecuted);
        Assert.False(invoked);
        Assert.Null(report.TestCommand);
        Assert.Null(report.TrxSha256);
        Assert.Contains(report.Cases, item => item.Status == CaseStatus.MissingPrerequisite);
    }

    [Fact]
    public void Run_CorruptManifest_ReturnsFailWithoutInvokingDotnet()
    {
        string corpusRoot = CreateCorpus();
        string manifest = Path.Combine(corpusRoot, "manifest.json");
        File.WriteAllText(manifest, "{");
        string outputDir = Path.Combine(_root, "report-corrupt-manifest");
        bool invoked = false;

        AcceptanceReport report = CorpusRunner.Run(
            manifest, corpusRoot, CreateSolution(), outputDir, allowDirty: true,
            (_, _, _) =>
            {
                invoked = true;
                return new CorpusRunner.ProcessResult(0, string.Empty, string.Empty);
            });

        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.Equal(1, report.ExitCode);
        Assert.False(invoked);
        Assert.Contains(report.Cases, item => item.Status == CaseStatus.Failed && item.Id == "manifest-verify");
    }

    [Fact]
    public void Run_MissingSolution_ReturnsFailWithoutInvokingDotnet()
    {
        string corpusRoot = CreateCorpus();
        string outputDir = Path.Combine(_root, "report-missing-solution");
        bool invoked = false;

        AcceptanceReport report = CorpusRunner.Run(
            Path.Combine(corpusRoot, "manifest.json"), corpusRoot,
            Path.Combine(_root, "missing.sln"), outputDir, allowDirty: true,
            (_, _, _) =>
            {
                invoked = true;
                return new CorpusRunner.ProcessResult(0, string.Empty, string.Empty);
            });

        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.Equal(1, report.ExitCode);
        Assert.False(invoked);
        Assert.Contains(report.Cases, item => item.Status == CaseStatus.Failed && item.Id == "solution");
    }

    [Fact]
    public void Run_MissingTrx_ReturnsNotRunAndMarksRealCorpusNotExecuted()
    {
        string corpusRoot = CreateCorpus();
        string outputDir = Path.Combine(_root, "report-missing-trx");

        AcceptanceReport report = CorpusRunner.Run(
            Path.Combine(corpusRoot, "manifest.json"), corpusRoot, CreateSolution(), outputDir, allowDirty: true,
            (_, _, _) => new CorpusRunner.ProcessResult(0, "no trx", string.Empty));

        Assert.Equal(AcceptanceStatus.NotRun, report.OverallStatus);
        Assert.Equal(2, report.ExitCode);
        Assert.False(report.RealCorpusExecuted);
        Assert.Contains(
            report.Cases,
            item => item.Status == CaseStatus.MissingPrerequisite && item.Id == "trx");
        Assert.DoesNotContain(report.Cases, item => item.Status == CaseStatus.Failed);
    }

    [Fact]
    public void Run_MissingTrxWithDotnetFailure_ReturnsFail()
    {
        string corpusRoot = CreateCorpus();
        string outputDir = Path.Combine(_root, "report-missing-trx-failed");

        AcceptanceReport report = CorpusRunner.Run(
            Path.Combine(corpusRoot, "manifest.json"), corpusRoot, CreateSolution(), outputDir, allowDirty: true,
            (_, _, _) => new CorpusRunner.ProcessResult(1, "no trx", "boom"));

        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.Equal(1, report.ExitCode);
        Assert.Contains(report.Cases, item => item.Status == CaseStatus.Failed && item.Id == "dotnet-test");
    }

    [Fact]
    public void Run_StdoutReportsMoreProjectsThanTrxFiles_ReturnsFail()
    {
        string corpusRoot = CreateCorpus();
        string outputDir = Path.Combine(_root, "report-trx-overwritten");

        AcceptanceReport report = CorpusRunner.Run(
            Path.Combine(corpusRoot, "manifest.json"), corpusRoot, CreateSolution(), outputDir, allowDirty: true,
            (_, _, _) =>
            {
                // 两个项目都跑了，但同秒完成导致后一个 TRX 覆盖前一个：只剩一个文件。
                WriteTrx(outputDir, "CadAgent.Data.Tests.trx", """
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <Results>
                        <UnitTestResult testName="data.one" outcome="Passed" duration="00:00:00.1" />
                      </Results>
                    </TestRun>
                    """);
                string stdout = """
                    已通过! - 失败: 0，通过: 4，已跳过: 0，总计: 4 - CadAgent.Data.Tests.dll (net8.0)
                    已通过! - 失败: 0，通过: 3，已跳过: 0，总计: 3 - CadAgent.View.Tests.dll (net8.0)
                    """;
                return new CorpusRunner.ProcessResult(0, stdout, string.Empty);
            });

        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.Contains(
            report.Cases,
            item => item.Status == CaseStatus.Failed
                && item.Id == "trx"
                && item.Reason.Contains("2 个测试项目", StringComparison.Ordinal));
    }

    [Fact]
    public void Run_OverwrittenTrxAmongEmptyProjectTrx_ReturnsFail()
    {
        string corpusRoot = CreateCorpus();
        string outputDir = Path.Combine(_root, "report-overwrite-among-empty");

        AcceptanceReport report = CorpusRunner.Run(
            Path.Combine(corpusRoot, "manifest.json"), corpusRoot, CreateSolution(), outputDir, allowDirty: true,
            (_, _, _) =>
            {
                // 未匹配过滤器的项目也会生成空 TRX；两个实际执行的项目被同秒覆盖只剩一个，
                // 空 TRX 不应把缺失掩盖成"文件数够"。
                WriteTrx(outputDir, "CadAgent.Data.Tests.trx", """
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <Results>
                        <UnitTestResult testName="data.one" outcome="Passed" duration="00:00:00.1" />
                      </Results>
                    </TestRun>
                    """);
                WriteTrx(outputDir, "CadAgent.Core.Tests.trx", """
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <Results />
                    </TestRun>
                    """);
                string stdout = """
                    已通过! - 失败: 0，通过: 4，已跳过: 0，总计: 4 - CadAgent.Data.Tests.dll (net8.0)
                    已通过! - 失败: 0，通过: 3，已跳过: 0，总计: 3 - CadAgent.View.Tests.dll (net8.0)
                    """;
                return new CorpusRunner.ProcessResult(0, stdout, string.Empty);
            });

        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.Contains(
            report.Cases,
            item => item.Status == CaseStatus.Failed && item.Id == "trx");
    }

    [Fact]
    public void Run_EmptyTrxForUnmatchedProject_DoesNotFail()
    {
        string corpusRoot = CreateCorpus();
        string outputDir = Path.Combine(_root, "report-empty-unmatched-ok");

        AcceptanceReport report = CorpusRunner.Run(
            Path.Combine(corpusRoot, "manifest.json"), corpusRoot, CreateSolution(), outputDir, allowDirty: true,
            (_, _, _) =>
            {
                WriteTrx(outputDir, "CadAgent.Data.Tests.trx", """
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <Results>
                        <UnitTestResult testName="data.one" outcome="Passed" duration="00:00:00.1" />
                      </Results>
                    </TestRun>
                    """);
                WriteTrx(outputDir, "CadAgent.Core.Tests.trx", """
                    <TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">
                      <Results />
                    </TestRun>
                    """);
                string stdout = "已通过! - 失败: 0，通过: 1，已跳过: 0，总计: 1 - CadAgent.Data.Tests.dll (net8.0)";
                return new CorpusRunner.ProcessResult(0, stdout, string.Empty);
            });

        Assert.Equal(AcceptanceStatus.Pass, report.OverallStatus);
        Assert.DoesNotContain(report.Cases, item => item.Status == CaseStatus.Failed);
    }

    [Fact]
    public void AggregateTrxSha256_IsIndependentOfInputOrder()
    {
        string outputDir = Path.Combine(_root, "report-hash-order");
        Directory.CreateDirectory(Path.Combine(outputDir, "trx"));
        string first = Path.Combine(outputDir, "trx", "CadAgent.Data.Tests.trx");
        string second = Path.Combine(outputDir, "trx", "CadAgent.View.Tests.trx");
        File.WriteAllText(first, "<TestRun />", new UTF8Encoding(false));
        File.WriteAllText(second, "<TestRun />", new UTF8Encoding(false));

        string? forward = CorpusRunner.AggregateTrxSha256(new[] { first, second });
        string? reversedInput = CorpusRunner.AggregateTrxSha256(new[] { second, first });

        Assert.NotNull(forward);
        Assert.Equal(forward, reversedInput);
        Assert.Equal(AggregateSha256(first, second), forward);
    }

    [Fact]
    public void Run_NonEmptyOutputDirectory_ReturnsInvalidWithoutInvokingDotnet()
    {
        string corpusRoot = CreateCorpus();
        string outputDir = Path.Combine(_root, "report-nonempty");
        Directory.CreateDirectory(outputDir);
        File.WriteAllText(Path.Combine(outputDir, "keep.txt"), "keep");
        bool invoked = false;

        AcceptanceReport report = CorpusRunner.Run(
            Path.Combine(corpusRoot, "manifest.json"), corpusRoot, CreateSolution(), outputDir, allowDirty: true,
            (_, _, _) =>
            {
                invoked = true;
                return new CorpusRunner.ProcessResult(0, string.Empty, string.Empty);
            });

        Assert.Equal(AcceptanceStatus.Fail, report.OverallStatus);
        Assert.Equal(3, report.ExitCode);
        Assert.False(invoked);
        Assert.Equal("keep", File.ReadAllText(Path.Combine(outputDir, "keep.txt")));
        Assert.False(File.Exists(Path.Combine(outputDir, "report.json")));
    }

    [Fact]
    public void Cli_RunCorpusProfile_MissingManifest_ReturnsNotRunAndWritesReport()
    {
        string corpusRoot = Path.Combine(_root, "missing-cli-corpus");
        Directory.CreateDirectory(corpusRoot);
        string outputDir = Path.Combine(_root, "cli-report-missing-manifest");

        CliResult result = RunCli(
            "run", "--profile", "corpus",
            "--manifest", Path.Combine(corpusRoot, "manifest.json"),
            "--root", corpusRoot,
            "--solution", Path.Combine(_root, "CadAgent.sln"),
            "--out", outputDir,
            "--allow-dirty");

        Assert.True(result.ExitCode == 2, result.Stdout + result.Stderr);
        Assert.Contains("NotRun", result.Stdout);
        using JsonDocument json = JsonDocument.Parse(File.ReadAllText(Path.Combine(outputDir, "report.json")));
        Assert.Equal("NotRun", json.RootElement.GetProperty("overallStatus").GetString());
        Assert.False(json.RootElement.GetProperty("realCorpusExecuted").GetBoolean());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("testCommand").ValueKind);
    }

    [Fact]
    public void Cli_RunCorpusProfile_WithoutManifestOption_ReturnsInvalid()
    {
        string corpusRoot = Path.Combine(_root, "missing-cli-option-corpus");
        Directory.CreateDirectory(corpusRoot);

        CliResult result = RunCli(
            "run", "--profile", "corpus",
            "--root", corpusRoot,
            "--out", Path.Combine(_root, "cli-report-missing-option"),
            "--allow-dirty");

        Assert.Equal(3, result.ExitCode);
        Assert.Equal(string.Empty, result.Stdout);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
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
        startInfo.ArgumentList.Add(typeof(CorpusRunner).Assembly.Location);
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

    private sealed record CliResult(int ExitCode, string Stdout, string Stderr);

    private string CreateCorpus()
    {
        string corpusRoot = Path.Combine(_root, "corpus-" + Guid.NewGuid().ToString("N"));
        foreach ((string role, int count) in new[] { ("design", 4), ("structure", 6), ("plumbing", 2) })
        {
            string roleDirectory = Path.Combine(corpusRoot, role);
            Directory.CreateDirectory(roleDirectory);
            for (int i = 0; i < count; i++)
            {
                File.WriteAllBytes(Path.Combine(roleDirectory, $"drawing-{i:00}.dwg"), new byte[] { 1 });
            }
        }

        CorpusManifestService.Create(corpusRoot, "synthetic-corpus-runner");
        return corpusRoot;
    }

    private string CreateSolution()
    {
        string solution = Path.Combine(_root, "CadAgent.sln");
        File.WriteAllText(solution, "synthetic solution");
        return solution;
    }

    private static void WriteTrx(string outputDir, string fileName, string trx)
    {
        string trxDirectory = Path.Combine(outputDir, "trx");
        Directory.CreateDirectory(trxDirectory);
        File.WriteAllText(Path.Combine(trxDirectory, fileName), trx, new UTF8Encoding(false));
    }

    private static string Sha256File(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string AggregateSha256(params string[] paths)
    {
        string manifest = string.Concat(paths
            .OrderBy(path => Path.GetFileName(path), StringComparer.Ordinal)
            .Select(path => $"{Path.GetFileName(path)}:{Sha256File(path)}\n"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifest)));
    }
}
