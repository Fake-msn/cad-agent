using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Data.Rules;
using CSMath;
using Microsoft.Data.Sqlite;

namespace CadAgent.Acceptance;

public static class SmokeRunner
{
    private const string Profile = "smoke";
    private const string SchemaVersion = "1";
    private const string PlanJson = """
        {"planId":"acceptance-smoke","steps":[{"kind":"add-text","params":{"x":10,"y":10,"text":"acceptance smoke","height":350,"layer":"DIM_SYMB"}}]}
        """;

    public static AcceptanceReport Run(string outputDir, bool allowDirty)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDir);
        // smoke 不要求干净工作树；该参数仅与 corpus/green 的共用入口保持形状一致。
        _ = allowDirty;

        string fullOutputDir = Path.GetFullPath(outputDir);
        DateTimeOffset startedAt = DateTimeOffset.UtcNow;
        long startedTimestamp = Stopwatch.GetTimestamp();
        EnvironmentInfo environment = CaptureEnvironment();
        var cases = new List<AcceptanceCase>();

        if (!IsOutputDirectoryAvailable(fullOutputDir, out string? outputError))
        {
            cases.Add(new AcceptanceCase(
                "output-directory", Profile, CaseStatus.Failed,
                outputError ?? "输出目录不可用。", 0, null, null, null,
                new Dictionary<string, string>()));
            return BuildReport(
                environment, AcceptanceStatus.Fail, AcceptanceExitCodes.Invalid,
                startedAt, startedTimestamp, cases);
        }

        string tempRoot = Path.Combine(Path.GetTempPath(), "acceptance-smoke-" + Guid.NewGuid().ToString("N"));
        string? cleanupError = null;
        long cleanupDurationMs = 0;
        try
        {
            string projectDir = Path.Combine(tempRoot, "project");
            Directory.CreateDirectory(projectDir);
            string drawingPath = Path.Combine(projectDir, "synthetic.dxf");
            CreateSyntheticDrawing(drawingPath);
            byte[] sourceBytes = File.ReadAllBytes(drawingPath);
            string sourceSha256 = Convert.ToHexString(SHA256.HashData(sourceBytes));

            ExecuteCase(cases, "synthetic-intake", sourceSha256, tempRoot,
                () => CliRunner.Run(projectDir, "intake", drawingPath));
            if (WasPassed(cases))
            {
                ExecuteCase(cases, "synthetic-scan", sourceSha256, tempRoot,
                    () => CliRunner.Run(projectDir, "semantic", "scan", "--drawing", drawingPath));
            }

            if (WasPassed(cases))
            {
                ExecuteCase(cases, "synthetic-map", sourceSha256, tempRoot,
                    () => CliRunner.Run(projectDir, "semantic", "map", "--layer", "DIM_SYMB",
                        "--class", "Annotation", "--drawing", drawingPath));
            }

            string? txId = null;
            if (WasPassed(cases))
            {
                string planPath = Path.Combine(projectDir, "plan.json");
                ExecuteCase(cases, "synthetic-tx", sourceSha256, tempRoot,
                    () =>
                    {
                        File.WriteAllText(planPath, PlanJson, new System.Text.UTF8Encoding(false));
                        return CliRunner.Run(projectDir, "run", planPath, "--drawing", drawingPath);
                    },
                    ValidateRunResult,
                    result =>
                    {
                        using JsonDocument json = JsonDocument.Parse(result.Stdout);
                        txId = json.RootElement.GetProperty("txId").GetString();
                    });
            }

            if (WasPassed(cases) && !string.IsNullOrWhiteSpace(txId))
            {
                ExecuteCase(cases, "synthetic-tx-rollback", sourceSha256, tempRoot,
                    () => CliRunner.Run(projectDir, "rollback", txId!, "--drawing", drawingPath));
            }

            if (WasPassed(cases))
            {
                ExecuteCase(cases, "synthetic-audit-verify", sourceSha256, tempRoot,
                    () => CliRunner.Run(projectDir, "audit", "verify"));
            }

            ExecuteCase(cases, "synthetic-source-bytes", sourceSha256, tempRoot,
                () =>
                {
                    byte[] currentBytes = File.ReadAllBytes(drawingPath);
                    return currentBytes.AsSpan().SequenceEqual(sourceBytes)
                        ? new CliResult(0, "source bytes unchanged", string.Empty)
                        : new CliResult(1, string.Empty, "source bytes changed after synthetic closure");
                });
            SmokeLightingChain.Run(cases, tempRoot, projectDir);
            SmokeClauseChain.Run(cases, tempRoot, projectDir);
        }
        catch (Exception ex)
        {
            cases.Add(FailedCase("synthetic-setup", ex.Message, tempRoot));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            long cleanupStarted = Stopwatch.GetTimestamp();
            cleanupError = CleanupTempDirectory(tempRoot);
            cleanupDurationMs = ElapsedMilliseconds(cleanupStarted);
            if (cleanupError is not null)
            {
                Console.Error.WriteLine("WARN: " + Sanitize(cleanupError, tempRoot));
            }
        }

        cases.Add(new AcceptanceCase(
            "temp-cleanup", Profile,
            cleanupError is null ? CaseStatus.Passed : CaseStatus.Failed,
            cleanupError is null ? "ok" : Sanitize(cleanupError, tempRoot),
            cleanupDurationMs, null, null, null,
            new Dictionary<string, string>
            {
                ["warning"] = cleanupError is null ? string.Empty : Sanitize(cleanupError, tempRoot)
            }));

        AcceptanceStatus status = cases.Any(item => item.Status == CaseStatus.Failed)
            ? AcceptanceStatus.Fail
            : AcceptanceStatus.Pass;
        int exitCode = status == AcceptanceStatus.Pass
            ? AcceptanceExitCodes.Success
            : AcceptanceExitCodes.Failure;
        AcceptanceReport report = BuildReport(
            environment, status, exitCode, startedAt, startedTimestamp, cases);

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

    private static void CreateSyntheticDrawing(string path)
    {
        var document = new CadDocument();
        var layer = new Layer("DIM_SYMB");
        document.Layers.Add(layer);
        document.Entities.Add(new Line
        {
            StartPoint = (XYZ)new XY(0, 0),
            EndPoint = (XYZ)new XY(100, 0),
            Layer = layer
        });
        using FileStream stream = File.Create(path);
        DxfWriter.Write(stream, document);
    }

    internal static void ExecuteCase(
        List<AcceptanceCase> cases,
        string id,
        string inputSha256,
        string tempRoot,
        Func<CliResult> action,
        Func<CliResult, string?>? validate = null,
        Action<CliResult>? onSuccess = null)
    {
        long started = Stopwatch.GetTimestamp();
        CliResult? result = null;
        string? failure = null;
        try
        {
            result = action();
            if (result.ExitCode != 0)
            {
                failure = $"exit {result.ExitCode}: {FirstLine(result.Stderr, result.Stdout)}";
            }
            else
            {
                failure = validate?.Invoke(result);
                if (failure is null)
                {
                    onSuccess?.Invoke(result);
                }
            }
        }
        catch (Exception ex)
        {
            failure = ex.Message;
        }

        string reason = failure is null ? "ok" : Sanitize(failure, tempRoot);
        var evidence = new Dictionary<string, string>
        {
            ["exitCode"] = (result?.ExitCode ?? 1).ToString(System.Globalization.CultureInfo.InvariantCulture)
        };
        if (failure is null)
        {
            evidence["stdoutSha256"] = Sha256Text(result?.Stdout ?? string.Empty);
            evidence["stderrSha256"] = Sha256Text(result?.Stderr ?? string.Empty);
        }
        else
        {
            evidence["stdout"] = Sanitize(result?.Stdout ?? string.Empty, tempRoot);
            evidence["stderr"] = Sanitize(result?.Stderr ?? string.Empty, tempRoot);
        }

        cases.Add(new AcceptanceCase(
            id,
            Profile,
            failure is null ? CaseStatus.Passed : CaseStatus.Failed,
            reason,
            ElapsedMilliseconds(started),
            inputSha256,
            null,
            null,
            evidence));
    }

    private static string? ValidateRunResult(CliResult result)
    {
        try
        {
            using JsonDocument json = JsonDocument.Parse(result.Stdout);
            JsonElement root = json.RootElement;
            if (!root.TryGetProperty("ok", out JsonElement ok)
                || ok.ValueKind != JsonValueKind.True
                || !ok.GetBoolean())
            {
                return "run 未返回 ok=true";
            }

            if (!root.TryGetProperty("txId", out JsonElement txId)
                || txId.ValueKind != JsonValueKind.String
                || string.IsNullOrWhiteSpace(txId.GetString()))
            {
                return "run 未返回有效 txId";
            }

            return null;
        }
        catch (JsonException)
        {
            return "run stdout 不是合法 JSON";
        }
    }

    private static AcceptanceCase FailedCase(string id, string message, string tempRoot)
        => new(
            id, Profile, CaseStatus.Failed, Sanitize(message, tempRoot), 0, null, null, null,
            new Dictionary<string, string> { ["error"] = Sanitize(message, tempRoot) });

    private static bool WasPassed(List<AcceptanceCase> cases)
        => cases.Count > 0 && cases[^1].Status == CaseStatus.Passed;

    private static AcceptanceReport BuildReport(
        EnvironmentInfo environment,
        AcceptanceStatus status,
        int exitCode,
        DateTimeOffset startedAt,
        long startedTimestamp,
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
            null,
            null,
            CaptureSkillPackageHashes(),
            null,
            null,
            false,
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

    private static EnvironmentInfo CaptureEnvironment()
    {
        string repositoryRoot = FindRepositoryRoot();
        ProcessResult head = RunProcess("git", new[] { "-C", repositoryRoot, "rev-parse", "HEAD" }, repositoryRoot);
        ProcessResult status = RunProcess("git", new[] { "-C", repositoryRoot, "status", "--porcelain" }, repositoryRoot);
        ProcessResult sdk = RunProcess("dotnet", new[] { "--version" }, repositoryRoot);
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

    private static ProcessResult RunProcess(string fileName, string[] arguments, string workingDirectory)
    {
        var startInfo = new ProcessStartInfo(fileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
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
            if (!process.WaitForExit(5_000))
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
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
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

    private static string? CleanupTempDirectory(string path)
    {
        Exception? lastError = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, recursive: true);
                }

                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                lastError = ex;
                if (attempt < 3)
                {
                    Thread.Sleep(50);
                }
            }
        }

        return $"临时目录清理失败（已重试 3 次）：{lastError?.Message ?? "未知错误"}";
    }

    private static string FirstLine(string stderr, string stdout)
    {
        string value = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
        string line = value.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "无输出";
        return line.Length <= 500 ? line : line[..500];
    }

    private static string Sanitize(string value, string tempRoot)
    {
        string sanitized = value;
        string[] paths = { tempRoot, Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar) };
        foreach (string path in paths)
        {
            if (string.IsNullOrEmpty(path))
            {
                continue;
            }

            sanitized = sanitized.Replace(path, "<temp>", StringComparison.OrdinalIgnoreCase);
            sanitized = sanitized.Replace(path.Replace("\\", "\\\\"), "<temp>", StringComparison.OrdinalIgnoreCase);
            sanitized = sanitized.Replace(path.Replace('\\', '/'), "<temp>", StringComparison.OrdinalIgnoreCase);
        }

        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            if (!string.IsNullOrWhiteSpace(identity.Name))
            {
                sanitized = sanitized.Replace(identity.Name, "<user>", StringComparison.OrdinalIgnoreCase);
            }
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or System.ComponentModel.Win32Exception)
        {
            // 无法读取 Windows 集成身份时，仍使用下方的计算机名/用户名脱敏。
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

    private static string Sha256Text(string value)
        => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private static long ElapsedMilliseconds(long startedTimestamp)
        => (long)((Stopwatch.GetTimestamp() - startedTimestamp) * 1000.0 / Stopwatch.Frequency);

    private sealed record EnvironmentInfo(
        string GitCommit,
        bool DirtyTree,
        string Os,
        string Architecture,
        string DotnetRuntime,
        string DotnetSdk);

    private sealed record ProcessResult(int ExitCode, string Stdout, string Stderr);
}
