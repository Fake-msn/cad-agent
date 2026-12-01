using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CadAgent.Core;
using CadAgent.Data.Rules;
using Microsoft.Data.Sqlite;

namespace CadAgent.Acceptance;

public static partial class GreenRunner
{
    private static void RunCase(List<AcceptanceCase> cases, string id, string? inputSha256, GreenState state,
        Func<Dictionary<string, string>> action)
    {
        long started = Stopwatch.GetTimestamp();
        string? failure = null;
        Dictionary<string, string> evidence;
        try
        {
            evidence = action();
        }
        catch (Exception ex)
        {
            failure = Sanitize(ex.Message, state.SanitizePaths);
            evidence = new Dictionary<string, string>(StringComparer.Ordinal) { ["error"] = failure };
        }

        var sanitized = new Dictionary<string, string>(evidence.Count, StringComparer.Ordinal);
        foreach ((string key, string value) in evidence)
        {
            sanitized[key] = Sanitize(value, state.SanitizePaths);
        }

        cases.Add(new AcceptanceCase(
            id,
            Profile,
            failure is null ? CaseStatus.Passed : CaseStatus.Failed,
            failure ?? "ok",
            ElapsedMilliseconds(started),
            inputSha256,
            null,
            null,
            sanitized));
    }

    private static bool LastPassed(List<AcceptanceCase> cases)
        => cases.Count > 0 && cases[^1].Status == CaseStatus.Passed;

    /// <summary>
    /// 裁定决定入报告（spec §8.3.4 第 4 步"每个自动决定写入报告"）：每条
    /// <see cref="AdjudicationDecision"/> 生成一个 Passed case，
    /// Id=<c>green-decision:{kind}:{target}</c>，Reason 含 value 与 rule，
    /// Evidence 含 confidence/distance（null 省略），全部经脱敏。
    /// 仅作证据展示——整体成败仍由 green-adjudication 的 Errors 决定，不影响 liveGreenExecuted。
    /// </summary>
    private static void AppendDecisionCases(List<AcceptanceCase> cases, GreenState state)
    {
        foreach (AdjudicationDecision decision in state.Decisions)
        {
            var evidence = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["value"] = Sanitize(decision.Value, state.SanitizePaths),
                ["rule"] = Sanitize(decision.Rule, state.SanitizePaths)
            };
            if (decision.Confidence is double confidence)
            {
                evidence["confidence"] = confidence.ToString("R", CultureInfo.InvariantCulture);
            }

            if (decision.Distance is double distance)
            {
                evidence["distance"] = distance.ToString("R", CultureInfo.InvariantCulture);
            }

            cases.Add(new AcceptanceCase(
                Sanitize($"green-decision:{decision.Kind}:{decision.Target}", state.SanitizePaths),
                Profile,
                CaseStatus.Passed,
                Sanitize($"value={decision.Value}; rule={decision.Rule}", state.SanitizePaths),
                0,
                state.SourceSha256,
                null,
                null,
                evidence));
        }
    }

    /// <summary>
    /// tx 记录归属判定：txId 是 StepEngine 的事务号，只体现在快照引用的目录名
    /// （SnapshotRef = <c>&lt;agentDir&gt;/snapshots/&lt;txId&gt;/&lt;file&gt;</c>）。Target/PlanRef
    /// 都是 planId，无法区分同 session 的多次事务，故不能用作归属判据。
    /// </summary>
    internal static bool BelongsToTx(AuditEntry entry, string txId)
    {
        if (string.IsNullOrWhiteSpace(txId) || string.IsNullOrWhiteSpace(entry.SnapshotRef))
        {
            return false;
        }

        string? directory = Path.GetDirectoryName(entry.SnapshotRef);
        return directory is not null
               && string.Equals(Path.GetFileName(directory), txId, StringComparison.OrdinalIgnoreCase);
    }

    private static Dictionary<string, string> Evidence(params (string Key, string Value)[] items)
    {
        var evidence = new Dictionary<string, string>(items.Length, StringComparer.Ordinal);
        foreach ((string key, string value) in items)
        {
            evidence[key] = value;
        }

        return evidence;
    }

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static int RequiredArrayLength(JsonElement root, string name)
    {
        if (!root.TryGetProperty(name, out JsonElement element) || element.ValueKind != JsonValueKind.Array)
        {
            throw new GreenStepException($"intake stdout 缺少数组字段 {name}。");
        }

        return element.GetArrayLength();
    }

    private static JsonDocument ParseJson(string stdout)
    {
        try
        {
            return JsonDocument.Parse(stdout);
        }
        catch (JsonException)
        {
            throw new GreenStepException("CLI stdout 不是合法 JSON。");
        }
    }

    private static string FirstLine(CliResult result)
    {
        string value = string.IsNullOrWhiteSpace(result.Stderr) ? result.Stdout : result.Stderr;
        string line = value.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault() ?? "无输出";
        return line.Length <= 300 ? line : line[..300];
    }

    private static string AgentDir(GreenState state) => Path.Combine(state.ProjectDir!, AgentDirName);

    private static IIdentityProvider IdentityFor(string agentDir) =>
        new WindowsIdentityProvider(RoleConfig.Load(Path.Combine(agentDir, "roles.yaml")));

    private static void AppendAcceptanceAudit(string agentDir, string runId, string kind, string target,
        string hash, object payload)
    {
        using var audit = new SqliteAuditStore(Path.Combine(agentDir, "audit.db"));
        OperatorIdentity op = IdentityFor(agentDir).Current;
        audit.Append(new AuditEntry(
            DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), runId,
            SourceName, kind, target, JsonSerializer.Serialize(payload), hash, hash, "", ""));
    }

    /// <summary>
    /// add-text 计划 JSON：GreenTransaction.Params 是字符串表（scenario JSON 原文），
    /// x/y/height 必须还原为 JSON number（StepEngine 的 GetDouble 不接受字符串），
    /// 其余参数保持字符串（text/layer）。数值不可解析即 fail-closed，不伪造默认值。
    /// </summary>
    internal static string BuildPlanJson(GreenTransaction transaction, string runId)
    {
        var parameters = new JsonObject();
        foreach ((string key, string value) in transaction.Params)
        {
            if (key is "x" or "y" or "height")
            {
                if (!double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
                    || !double.IsFinite(number))
                {
                    throw new GreenStepException($"transaction.params.{key} 不是有限数值: {value}");
                }

                parameters[key] = number;
            }
            else
            {
                parameters[key] = value;
            }
        }

        return new JsonObject
        {
            ["planId"] = "acceptance-green-" + runId,
            ["steps"] = new JsonArray(new JsonObject
            {
                ["kind"] = transaction.Kind,
                ["params"] = parameters
            })
        }.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    private static string ResolveSpecimen(string specimenRoot, GreenScenario scenario, string? specimenOverride)
    {
        if (!string.IsNullOrWhiteSpace(specimenOverride))
        {
            string fullOverride = Path.GetFullPath(specimenOverride);
            if (!File.Exists(fullOverride))
            {
                throw new GreenStepException("specimen 覆盖路径不存在。");
            }

            return fullOverride;
        }

        if (string.IsNullOrWhiteSpace(specimenRoot))
        {
            throw new GreenStepException("缺少 specimen-root。");
        }

        string root = Path.GetFullPath(specimenRoot);
        if (!Directory.Exists(root))
        {
            throw new GreenStepException("specimen-root 目录不存在。");
        }

        string candidate = Path.GetFullPath(Path.Combine(root, scenario.Specimen.RelativePath));
        if (!IsWithin(root, candidate))
        {
            throw new GreenStepException("specimen.relativePath 不得跳出 specimen-root。");
        }

        if (!File.Exists(candidate))
        {
            throw new GreenStepException("标本文件不存在。");
        }

        return candidate;
    }

    private static bool IsWithin(string root, string candidate)
    {
        string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                        + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    private static string Sha256File(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string Sha256Text(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    /// <summary>包目录内容哈希（相对路径 + 内容，按相对路径序），报告 skillPackageHashes 用。</summary>
    private static string Sha256Directory(string directory)
    {
        using IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (string file in Directory
                     .EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            string relative = Path.GetRelativePath(directory, file).Replace('\\', '/');
            hash.AppendData(Encoding.UTF8.GetBytes(relative + "\n"));
            hash.AppendData(File.ReadAllBytes(file));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static IReadOnlyDictionary<string, string> CaptureSkillPackageHashes(GreenState state)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["builtin"] = Sha256Text(JsonSerializer.Serialize(BuiltinRules.Load()))
        };
        if (state.Scenario is null)
        {
            return hashes;
        }

        int index = 0;
        foreach (string directory in state.Scenario.SkillDirs)
        {
            index++;
            if (!Directory.Exists(directory))
            {
                continue;
            }

            string key = "skill:" + Path.GetFileName(directory);
            if (hashes.ContainsKey(key))
            {
                key += "#" + Number(index);
            }

            hashes[key] = Sha256Directory(directory);
        }

        return hashes;
    }

    private static void AddSanitizePath(List<string> paths, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        string full;
        try
        {
            full = Path.GetFullPath(value);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return;
        }

        if (!paths.Contains(full, StringComparer.OrdinalIgnoreCase))
        {
            paths.Add(full);
        }

        string? parent = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(parent) && !paths.Contains(parent, StringComparer.OrdinalIgnoreCase))
        {
            paths.Add(parent);
        }
    }

    private static string Sanitize(string value, IReadOnlyList<string> paths)
    {
        string sanitized = value;
        foreach (string path in paths
                     .Where(path => !string.IsNullOrWhiteSpace(path))
                     .OrderByDescending(path => path.Length))
        {
            string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            foreach (string variant in new[]
                     {
                         trimmed,
                         trimmed.Replace("\\", "\\\\"),
                         trimmed.Replace('\\', '/')
                     })
            {
                if (!string.IsNullOrEmpty(variant))
                {
                    sanitized = sanitized.Replace(variant, "<path>", StringComparison.OrdinalIgnoreCase);
                }
            }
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

    private static string? CleanupDirectory(string path)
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

    private static EnvironmentInfo CaptureEnvironment(string? workingDirectory, GitProbe? gitProbe)
    {
        string directory = string.IsNullOrWhiteSpace(workingDirectory)
            ? FindRepositoryRoot()
            : Path.GetFullPath(workingDirectory);
        GitSnapshot git = (gitProbe ?? ProbeGit)(directory);
        ProcessResult sdk = RunProcess("dotnet", new[] { "--version" }, directory);
        return new EnvironmentInfo(
            git.Commit,
            git.Dirty,
            RuntimeInformation.OSDescription,
            RuntimeInformation.OSArchitecture.ToString(),
            RuntimeInformation.FrameworkDescription,
            sdk.ExitCode == 0 && !string.IsNullOrWhiteSpace(sdk.Stdout) ? sdk.Stdout.Trim() : "unknown");
    }

    /// <summary>
    /// git 状态探测（默认实现）：HEAD + `status --porcelain`。与 CorpusRunner 同口径——
    /// 探测命令失败（非仓库/无 git）按脏树 fail-closed，宁拒绝不误放行。
    /// </summary>
    private static GitSnapshot ProbeGit(string workingDirectory)
    {
        ProcessResult head = RunProcess("git", new[] { "-C", workingDirectory, "rev-parse", "HEAD" }, workingDirectory);
        ProcessResult status = RunProcess("git", new[] { "-C", workingDirectory, "status", "--porcelain" }, workingDirectory);
        return new GitSnapshot(
            head.ExitCode == 0 && !string.IsNullOrWhiteSpace(head.Stdout) ? head.Stdout.Trim() : "unknown",
            status.ExitCode != 0 || !string.IsNullOrWhiteSpace(status.Stdout));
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

    private static long ElapsedMilliseconds(long startedTimestamp)
        => (long)((Stopwatch.GetTimestamp() - startedTimestamp) * 1000.0 / Stopwatch.Frequency);

    private sealed record EnvironmentInfo(
        string GitCommit,
        bool DirtyTree,
        string Os,
        string Architecture,
        string DotnetRuntime,
        string DotnetSdk);

    /// <summary>git 工作树快照（供脏树闸判定与报告字段）。</summary>
    internal sealed record GitSnapshot(string Commit, bool Dirty);

    /// <summary>git 状态探测委托（internal 重载可注入；默认执行真实 git 命令）。</summary>
    internal delegate GitSnapshot GitProbe(string workingDirectory);

    private sealed record ProcessResult(int ExitCode, string Stdout, string Stderr);
}
