using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml;
using CadAgent.Data.Rules;

namespace CadAgent.Acceptance;

public static class CorpusRunner
{
    private const string Profile = "corpus";
    private const string SchemaVersion = "1";
    private const string TrxFileName = "acceptance.trx";

    public static AcceptanceReport Run(
        string manifestPath,
        string root,
        string solutionPath,
        string outputDir,
        bool allowDirty)
        => Run(manifestPath, root, solutionPath, outputDir, allowDirty, RunProcess);

    internal static AcceptanceReport Run(
        string manifestPath,
        string root,
        string solutionPath,
        string outputDir,
        bool allowDirty,
        ProcessExecutor executor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDir);
        ArgumentNullException.ThrowIfNull(executor);

        string fullManifestPath = Path.GetFullPath(manifestPath);
        string fullRoot = Path.GetFullPath(root);
        string fullSolutionPath = string.IsNullOrWhiteSpace(solutionPath)
            ? Path.Combine(FindRepositoryRoot(), "CadAgent.sln")
            : Path.GetFullPath(solutionPath);
        string workingDirectory = Path.GetDirectoryName(fullSolutionPath) ?? Directory.GetCurrentDirectory();
        string fullOutputDir = Path.GetFullPath(outputDir);
        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        long startedTimestamp = Stopwatch.GetTimestamp();
        EnvironmentInfo environment = CaptureEnvironment(workingDirectory);
        string? manifestSha256 = TrySha256File(fullManifestPath);
        var cases = new List<AcceptanceCase>();

        AcceptanceReport Complete(
            AcceptanceStatus status,
            int? exitCode = null,
            string? testCommand = null,
            string? trxSha256 = null,
            bool realCorpusExecuted = false,
            bool writeReport = true)
        {
            AcceptanceReport report = BuildReport(
                environment,
                status,
                exitCode ?? AcceptanceExitCodes.For(status),
                startedAt,
                startedTimestamp,
                manifestSha256,
                testCommand,
                trxSha256,
                realCorpusExecuted,
                cases);
            if (!writeReport)
            {
                return report;
            }

            try
            {
                AcceptanceReportWriter.Write(fullOutputDir, report);
                return report;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return report with
                {
                    OverallStatus = AcceptanceStatus.Fail,
                    ExitCode = AcceptanceExitCodes.Invalid
                };
            }
        }

        if (!IsOutputDirectoryAvailable(fullOutputDir, out string? outputError))
        {
            cases.Add(FailedCase("output-directory", outputError ?? "输出目录不可用。", fullOutputDir));
            return Complete(AcceptanceStatus.Fail, AcceptanceExitCodes.Invalid, writeReport: false);
        }

        if (!File.Exists(fullManifestPath))
        {
            cases.Add(new AcceptanceCase(
                "manifest-verify", Profile, CaseStatus.MissingPrerequisite,
                "corpus manifest 不存在。", 0, null, null, null,
                new Dictionary<string, string>()));
            return Complete(AcceptanceStatus.NotRun);
        }

        try
        {
            CorpusManifestService.Verify(fullManifestPath, fullRoot);
        }
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            cases.Add(FailedCase("manifest-verify", ex.Message, fullRoot, fullManifestPath));
            return Complete(AcceptanceStatus.Fail);
        }

        if (!File.Exists(fullSolutionPath))
        {
            cases.Add(FailedCase("solution", $"solution 不存在：{fullSolutionPath}", fullSolutionPath));
            return Complete(AcceptanceStatus.Fail);
        }

        if (!allowDirty && environment.DirtyTree)
        {
            cases.Add(FailedCase("git-worktree", "git 工作树不干净；如需继续请显式允许。", workingDirectory));
            return Complete(AcceptanceStatus.Fail);
        }

        string logsDirectory = Path.Combine(fullOutputDir, "logs");
        string trxDirectory = Path.Combine(fullOutputDir, "trx");
        string stdoutPath = Path.Combine(logsDirectory, "dotnet-test.stdout.log");
        string stderrPath = Path.Combine(logsDirectory, "dotnet-test.stderr.log");
        string trxPath = Path.Combine(trxDirectory, TrxFileName);
        try
        {
            Directory.CreateDirectory(logsDirectory);
            Directory.CreateDirectory(trxDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            cases.Add(FailedCase("output-directory", ex.Message, fullOutputDir));
            return Complete(AcceptanceStatus.Fail, AcceptanceExitCodes.Invalid, writeReport: false);
        }

        string[] arguments =
        {
            "test",
            fullSolutionPath,
            "--filter",
            "Category=RealCorpus",
            "--logger",
            $"trx;LogFileName={TrxFileName}",
            "--results-directory",
            trxDirectory
        };
        string reportSolutionPath = ToReportPath(fullSolutionPath, workingDirectory);
        string reportTrxDirectory = ToReportPath(trxDirectory, workingDirectory);
        string testCommand = $"dotnet test {QuoteArgument(reportSolutionPath)} --filter \"Category=RealCorpus\" "
            + $"--logger \"trx;LogFileName={TrxFileName}\" --results-directory {QuoteArgument(reportTrxDirectory)}";

        ProcessResult result;
        try
        {
            result = executor("dotnet", arguments, workingDirectory);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or IOException)
        {
            result = new ProcessResult(-1, string.Empty, ex.Message);
        }

        try
        {
            File.WriteAllText(stdoutPath, result.Stdout ?? string.Empty, new UTF8Encoding(false));
            File.WriteAllText(stderrPath, result.Stderr ?? string.Empty, new UTF8Encoding(false));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            cases.Add(FailedCase("logs", ex.Message, fullOutputDir));
            return Complete(
                AcceptanceStatus.Fail,
                AcceptanceExitCodes.Invalid,
                testCommand,
                TrySha256File(trxPath),
                writeReport: false);
        }

        string? trxSha256 = TrySha256File(trxPath);
        TrxSummary? summary = null;
        if (!File.Exists(trxPath))
        {
            cases.Add(FailedCase("trx", $"dotnet test 未生成 TRX：{trxPath}", trxPath));
        }
        else
        {
            try
            {
                summary = TrxSummaryReader.Read(trxPath);
            }
            catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or UnauthorizedAccessException)
            {
                cases.Add(FailedCase("trx", ex.Message, trxPath));
            }
        }

        if (summary is not null)
        {
            foreach (TrxCase item in summary.Cases)
            {
                cases.Add(ToAcceptanceCase(
                    item,
                    manifestSha256,
                    fullRoot,
                    workingDirectory,
                    fullSolutionPath,
                    fullOutputDir,
                    fullManifestPath));
            }
        }

        if (result.ExitCode != 0 && (summary is null || summary.Failed == 0))
        {
            cases.Add(FailedCase(
                "dotnet-test",
                $"exit {result.ExitCode}: {FirstLine(result.Stderr, result.Stdout)}",
                fullOutputDir,
                fullSolutionPath,
                fullRoot,
                fullManifestPath));
        }

        bool realCorpusExecuted = summary is not null && summary.Passed + summary.Failed > 0;
        AcceptanceStatus status = !realCorpusExecuted
            ? AcceptanceStatus.NotRun
            : summary!.Failed > 0
                ? AcceptanceStatus.Fail
                : AcceptanceStatus.Pass;
        if (result.ExitCode != 0 || cases.Any(item => item.Status == CaseStatus.Failed))
        {
            status = AcceptanceStatus.Fail;
        }

        return Complete(
            status,
            testCommand: testCommand,
            trxSha256: trxSha256,
            realCorpusExecuted: realCorpusExecuted);
    }

    private static AcceptanceCase ToAcceptanceCase(
        TrxCase item,
        string? manifestSha256,
        string corpusRoot,
        string workingDirectory,
        string solutionPath,
        string outputDir,
        string manifestPath)
    {
        CaseStatus status = item.Outcome switch
        {
            "Passed" => CaseStatus.Passed,
            "Failed" => CaseStatus.Failed,
            "NotExecuted" => CaseStatus.Skipped,
            _ => CaseStatus.Failed
        };
        string reason = status switch
        {
            CaseStatus.Passed => "ok",
            CaseStatus.Failed => string.IsNullOrWhiteSpace(item.Message) ? "Failed" : item.Message,
            _ => string.IsNullOrWhiteSpace(item.Message) ? "Skipped" : item.Message
        };
        string[] paths = { corpusRoot, workingDirectory, solutionPath, outputDir, manifestPath };
        return new AcceptanceCase(
            Sanitize(item.Name, paths),
            Profile,
            status,
            Sanitize(reason, paths),
            item.DurationMs,
            manifestSha256,
            "logs/dotnet-test.stdout.log",
            "logs/dotnet-test.stderr.log",
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["outcome"] = item.Outcome
            });
    }

    private static AcceptanceCase FailedCase(string id, string message, params string[] paths)
        => new(
            id, Profile, CaseStatus.Failed, Sanitize(message, paths), 0, null, null, null,
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["error"] = Sanitize(message, paths)
            });

    private static AcceptanceReport BuildReport(
        EnvironmentInfo environment,
        AcceptanceStatus status,
        int exitCode,
        DateTimeOffset startedAt,
        long startedTimestamp,
        string? manifestSha256,
        string? testCommand,
        string? trxSha256,
        bool realCorpusExecuted,
        IReadOnlyList<AcceptanceCase> cases)
    {
        DateTimeOffset finishedAt = DateTimeOffset.UtcNow;
        return new AcceptanceReport(
            SchemaVersion,
            Guid.NewGuid().ToString("N"),
            Profile,
            status,
            exitCode,
            startedAt,
            finishedAt,
            ElapsedMilliseconds(startedTimestamp),
            environment.GitCommit,
            environment.DirtyTree,
            environment.Os,
            environment.Architecture,
            environment.DotnetRuntime,
            environment.DotnetSdk,
            manifestSha256,
            null,
            CaptureSkillPackageHashes(),
            testCommand,
            trxSha256,
            realCorpusExecuted,
            false,
            cases);
    }

    private static IReadOnlyDictionary<string, string> CaptureSkillPackageHashes()
    {
        string builtinRulesJson = JsonSerializer.Serialize(BuiltinRules.Load());
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["builtin"] = Sha256Text(builtinRulesJson)
        };
    }

    private static EnvironmentInfo CaptureEnvironment(string workingDirectory)
    {
        ProcessResult head = RunProcess("git", new[] { "-C", workingDirectory, "rev-parse", "HEAD" }, workingDirectory);
        ProcessResult status = RunProcess("git", new[] { "-C", workingDirectory, "status", "--porcelain" }, workingDirectory);
        ProcessResult sdk = RunProcess("dotnet", new[] { "--version" }, workingDirectory);
        return new EnvironmentInfo(
            head.ExitCode == 0 && !string.IsNullOrWhiteSpace(head.Stdout) ? head.Stdout.Trim() : "unknown",
            status.ExitCode != 0 || !string.IsNullOrWhiteSpace(status.Stdout),
            RuntimeInformation.OSDescription,
            RuntimeInformation.OSArchitecture.ToString(),
            RuntimeInformation.FrameworkDescription,
            sdk.ExitCode == 0 && !string.IsNullOrWhiteSpace(sdk.Stdout) ? sdk.Stdout.Trim() : "unknown");
    }

    private static string FindRepositoryRoot()
    {
        string[] starts = { Directory.GetCurrentDirectory(), AppContext.BaseDirectory };
        foreach (string start in starts)
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (Directory.Exists(Path.Combine(directory.FullName, ".git"))
                    || File.Exists(Path.Combine(directory.FullName, ".git")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }

        return Directory.GetCurrentDirectory();
    }

    private static ProcessResult RunProcess(string fileName, IReadOnlyList<string> arguments, string workingDirectory)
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

        try
        {
            using Process process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("进程启动失败。");
            Task<string> stdout = process.StandardOutput.ReadToEndAsync();
            Task<string> stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(30 * 60 * 1000))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
                return new ProcessResult(-1, string.Empty, "timeout");
            }

            return new ProcessResult(
                process.ExitCode,
                stdout.GetAwaiter().GetResult(),
                stderr.GetAwaiter().GetResult());
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException)
        {
            return new ProcessResult(-1, string.Empty, ex.Message);
        }
    }

    private static bool IsOutputDirectoryAvailable(string path, out string? error)
    {
        error = null;
        if (File.Exists(path))
        {
            error = "输出路径是文件，不是目录。";
            return false;
        }

        if (!Directory.Exists(path))
        {
            return true;
        }

        try
        {
            if (Directory.EnumerateFileSystemEntries(path).Any())
            {
                error = "输出目录必须不存在或为空。";
                return false;
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = "无法读取输出目录。";
            return false;
        }
    }

    private static string? TrySha256File(string path)
    {
        try
        {
            using FileStream stream = File.OpenRead(path);
            return Convert.ToHexString(SHA256.HashData(stream));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string Sha256Text(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static string FirstLine(string? stderr, string? stdout)
    {
        string value = string.IsNullOrWhiteSpace(stderr) ? stdout ?? string.Empty : stderr;
        string line = value.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "无输出";
        return line.Length <= 500 ? line : line[..500];
    }

    private static string ToReportPath(string path, string relativeTo)
    {
        string relative = Path.GetRelativePath(relativeTo, path);
        return Path.IsPathRooted(relative) ? Path.GetFileName(path) : relative;
    }

    private static string QuoteArgument(string value)
        => value.Any(char.IsWhiteSpace) ? $"\"{value}\"" : value;

    private static string Sanitize(string value, params string[] paths)
    {
        string sanitized = value;
        foreach (string path in paths.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            sanitized = sanitized.Replace(path, "<path>", StringComparison.OrdinalIgnoreCase);
            sanitized = sanitized.Replace(path.Replace('\\', '/'), "<path>", StringComparison.OrdinalIgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(Environment.MachineName))
        {
            sanitized = sanitized.Replace(Environment.MachineName, "<machine>", StringComparison.OrdinalIgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(Environment.UserName))
        {
            sanitized = sanitized.Replace(Environment.UserName, "<user>", StringComparison.OrdinalIgnoreCase);
        }

        return sanitized;
    }

    private static long ElapsedMilliseconds(long startedTimestamp)
        => (long)((Stopwatch.GetTimestamp() - startedTimestamp) * 1000.0 / Stopwatch.Frequency);

    internal delegate ProcessResult ProcessExecutor(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory);

    internal sealed record ProcessResult(int ExitCode, string Stdout, string Stderr);

    private sealed record EnvironmentInfo(
        string GitCommit,
        bool DirtyTree,
        string Os,
        string Architecture,
        string DotnetRuntime,
        string DotnetSdk);
}
