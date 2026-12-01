using System.Text;
using System.Text.Json;
using CadAgent.Acceptance;

Console.OutputEncoding = Encoding.UTF8;
if (args.Length == 1 && args[0] == "--help")
{
    PrintHelp();
    return AcceptanceExitCodes.Success;
}

if (args.Length == 0)
{
    return Invalid("非法参数。使用 --help 查看用法。");
}

try
{
    return args[0] switch
    {
        "manifest" => RunManifest(args[1..]),
        "run" => RunProfile(args[1..]),
        "report" => ReportCommand(args[1..]),
        _ => Invalid("非法参数。使用 --help 查看用法。")
    };
}
catch (ArgumentException ex)
{
    return Invalid(ex.Message);
}
catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
{
    PrintError("无法读取或写入文件。");
    return AcceptanceExitCodes.Failure;
}

static int RunManifest(string[] args)
{
    if (args.Length == 0)
    {
        return Invalid("manifest 需要子命令: create|verify。");
    }

    return args[0] switch
    {
        "create" => CreateManifest(args[1..]),
        "verify" => VerifyManifest(args[1..]),
        _ => Invalid("未知 manifest 子命令。使用 --help 查看用法。")
    };
}

static int CreateManifest(string[] args)
{
    string[] allowed = { "root", "out", "corpus-id" };
    if (!TryParseOptions(args, allowed, out Dictionary<string, string> options))
    {
        return Invalid("manifest create 需要 --root <dir> --out <json> --corpus-id <id>。");
    }

    CorpusManifest manifest = CorpusManifestService.Create(
        options["root"], options["corpus-id"], options["out"]);
    PrintSuccess(manifest);
    return AcceptanceExitCodes.Success;
}

static int VerifyManifest(string[] args)
{
    string[] allowed = { "manifest", "root" };
    if (!TryParseOptions(args, allowed, out Dictionary<string, string> options))
    {
        return Invalid("manifest verify 需要 --manifest <json> --root <dir>。");
    }

    CorpusManifest manifest = CorpusManifestService.Verify(options["manifest"], options["root"]);
    PrintSuccess(manifest);
    return AcceptanceExitCodes.Success;
}

static int RunProfile(string[] args)
{
    if (!TryParseRunOptions(args, out string profile, out string outputDir, out bool allowDirty, out Dictionary<string, string> options))
    {
        return Invalid("run 需要 --profile smoke|corpus|green --out <dir>；corpus 另需 --manifest <json> --root <dir>，green 另需 --scenario <json> --specimen-root <dir> --work-root <dir>。");
    }

    AcceptanceReport report;
    if (profile == "smoke")
    {
        if (options.Count != 0)
        {
            return Invalid("smoke profile 不接受其他 profile 参数。");
        }

        report = SmokeRunner.Run(outputDir, allowDirty);
    }
    else if (profile == "corpus")
    {
        if (!options.TryGetValue("manifest", out string? manifestPath)
            || !options.TryGetValue("root", out string? root))
        {
            return Invalid("corpus profile 需要 --manifest <json> --root <dir>。");
        }

        if (options.Keys.Any(key => key is "scenario" or "specimen-root" or "work-root" or "specimen"))
        {
            return Invalid("corpus profile 不接受 green 参数。");
        }

        report = CorpusRunner.Run(
            manifestPath,
            root,
            options.GetValueOrDefault("solution", string.Empty),
            outputDir,
            allowDirty);
    }
    else if (profile == "green")
    {
        if (!options.TryGetValue("scenario", out string? scenarioPath)
            || !options.TryGetValue("specimen-root", out string? specimenRoot)
            || !options.TryGetValue("work-root", out string? workRoot))
        {
            return Invalid("green profile 需要 --scenario <json> --specimen-root <dir> --work-root <dir>。");
        }

        if (options.ContainsKey("manifest") || options.ContainsKey("root") || options.ContainsKey("solution"))
        {
            return Invalid("green profile 不接受 corpus 参数。");
        }

        report = GreenRunner.Run(
            scenarioPath,
            specimenRoot,
            workRoot,
            outputDir,
            allowDirty,
            options.GetValueOrDefault("specimen"));
    }
    else
    {
        return Invalid("未知 profile；当前支持 smoke|corpus|green。");
    }

    Console.Out.WriteLine($"验收状态：{report.OverallStatus}（exit {report.ExitCode}）");
    Console.Out.WriteLine($"真实语料{(report.RealCorpusExecuted ? "已执行" : "未执行")}（realCorpusExecuted={FormatBool(report.RealCorpusExecuted)}）");
    Console.Out.WriteLine($"真实 Green {(report.LiveGreenExecuted ? "已执行" : "未执行")}（liveGreenExecuted={FormatBool(report.LiveGreenExecuted)}）");
    if (report.ExitCode != AcceptanceExitCodes.Invalid)
    {
        Console.Out.WriteLine($"报告：{Path.Combine(Path.GetFullPath(outputDir), "report.json")}");
    }

    return report.ExitCode;
}

static int ReportCommand(string[] args)
{
    if (!TryParseReportOptions(args, out string inputPath, out string format, out string? outputPath))
    {
        return Invalid("report 需要 --input <report.json> --format json|markdown [--out <file>]。");
    }

    try
    {
        string fullInputPath = Path.GetFullPath(inputPath);
        if (!File.Exists(fullInputPath))
        {
            return Invalid("报告输入文件不存在。");
        }

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(fullInputPath));
        ValidateReport(document.RootElement);
        string content = format == "json"
            ? document.RootElement.GetRawText()
            : RenderReportMarkdown(document.RootElement);
        if (!content.EndsWith('\n'))
        {
            content += Environment.NewLine;
        }

        if (outputPath is null)
        {
            Console.Out.Write(content);
            return AcceptanceExitCodes.Success;
        }

        string fullOutputPath = Path.GetFullPath(outputPath);
        if (File.Exists(fullOutputPath) || Directory.Exists(fullOutputPath))
        {
            return Invalid("报告输出文件已存在，拒绝覆盖。");
        }

        string? parent = Path.GetDirectoryName(fullOutputPath);
        if (!string.IsNullOrEmpty(parent))
        {
            Directory.CreateDirectory(parent);
        }

        using (var stream = new FileStream(fullOutputPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
        {
            writer.Write(content);
        }

        return AcceptanceExitCodes.Success;
    }
    catch (JsonException)
    {
        return Invalid("报告 JSON 非法。");
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        return Invalid("无法读取或写入报告。");
    }
}

static bool TryParseRunOptions(
    string[] args,
    out string profile,
    out string outputDir,
    out bool allowDirty,
    out Dictionary<string, string> options)
{
    profile = string.Empty;
    outputDir = string.Empty;
    allowDirty = false;
    options = new Dictionary<string, string>(StringComparer.Ordinal);
    var seen = new HashSet<string>(StringComparer.Ordinal);

    for (int i = 0; i < args.Length; i++)
    {
        if (args[i] == "--allow-dirty")
        {
            if (!seen.Add("allow-dirty"))
            {
                return false;
            }

            allowDirty = true;
            continue;
        }

        if (i + 1 >= args.Length)
        {
            return false;
        }

        string option = args[i++];
        string value = args[i];
        if (option != "--profile"
            && option != "--out"
            && option != "--manifest"
            && option != "--root"
            && option != "--solution"
            && option != "--scenario"
            && option != "--specimen-root"
            && option != "--work-root"
            && option != "--specimen")
        {
            return false;
        }

        string name = option[2..];
        if (!seen.Add(name)
            || string.IsNullOrWhiteSpace(value)
            || value.StartsWith("--", StringComparison.Ordinal))
        {
            return false;
        }

        if (name == "profile")
        {
            profile = value;
        }
        else if (name == "out")
        {
            outputDir = value;
        }
        else
        {
            options.Add(name, value);
        }
    }

    return profile.Length > 0 && outputDir.Length > 0;
}

static bool TryParseReportOptions(
    string[] args,
    out string inputPath,
    out string format,
    out string? outputPath)
{
    inputPath = string.Empty;
    format = string.Empty;
    outputPath = null;
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    if (args.Length == 0 || args.Length % 2 != 0)
    {
        return false;
    }

    for (int i = 0; i < args.Length; i += 2)
    {
        string option = args[i];
        string value = args[i + 1];
        if (option != "--input" && option != "--format" && option != "--out")
        {
            return false;
        }

        if (!options.TryAdd(option[2..], value)
            || string.IsNullOrWhiteSpace(value)
            || value.StartsWith("--", StringComparison.Ordinal))
        {
            return false;
        }
    }

    if (!options.TryGetValue("input", out inputPath!) || !options.TryGetValue("format", out format!))
    {
        return false;
    }

    if (format != "json" && format != "markdown")
    {
        return false;
    }

    options.TryGetValue("out", out outputPath);
    return true;
}

static bool TryParseOptions(
    string[] args,
    string[] allowed,
    out Dictionary<string, string> options)
{
    options = new Dictionary<string, string>(StringComparer.Ordinal);
    if (args.Length == 0 || args.Length % 2 != 0)
    {
        return false;
    }

    for (int i = 0; i < args.Length; i += 2)
    {
        string option = args[i];
        string value = args[i + 1];
        if (!option.StartsWith("--", StringComparison.Ordinal))
        {
            return false;
        }

        string name = option[2..];
        if (!allowed.Contains(name, StringComparer.Ordinal)
            || !options.TryAdd(name, value)
            || string.IsNullOrWhiteSpace(value)
            || value.StartsWith("--", StringComparison.Ordinal))
        {
            return false;
        }
    }

    return allowed.All(options.ContainsKey);
}

static void ValidateReport(JsonElement root)
{
    if (root.ValueKind != JsonValueKind.Object)
    {
        throw new ArgumentException("报告根节点必须为对象。");
    }

    if (RequireString(root, "schemaVersion") != "1")
    {
        throw new ArgumentException("报告 schemaVersion 非法。");
    }

    RequireString(root, "runId");
    string profile = RequireString(root, "profile");
    if (profile is not ("smoke" or "corpus" or "green"))
    {
        throw new ArgumentException("报告 profile 非法。");
    }

    string status = RequireString(root, "overallStatus");
    int expectedExitCode = status switch
    {
        "Pass" => AcceptanceExitCodes.Success,
        "Fail" => AcceptanceExitCodes.Failure,
        "NotRun" or "Partial" => AcceptanceExitCodes.NotRun,
        _ => throw new ArgumentException("报告 overallStatus 非法。")
    };
    if (!root.TryGetProperty("exitCode", out JsonElement exitCode)
        || !exitCode.TryGetInt32(out int code)
        || code != expectedExitCode)
    {
        throw new ArgumentException("报告 exitCode 与 overallStatus 不一致。");
    }

    DateTimeOffset startedAt = RequireDateTimeOffset(root, "startedAtUtc");
    DateTimeOffset finishedAt = RequireDateTimeOffset(root, "finishedAtUtc");
    if (finishedAt < startedAt)
    {
        throw new ArgumentException("报告 finishedAtUtc 早于 startedAtUtc。");
    }

    RequireNonNegativeInt64(root, "durationMs");
    RequireString(root, "gitCommit");
    RequireBool(root, "dirtyTree");
    RequireString(root, "os");
    RequireString(root, "architecture");
    RequireString(root, "dotnetRuntime");
    RequireString(root, "dotnetSdk");
    RequireNullableSha256(root, "manifestSha256");
    RequireNullableSha256(root, "scenarioSha256");
    ValidateSkillPackageHashes(root);
    RequireNullableString(root, "testCommand");
    RequireNullableSha256(root, "trxSha256");
    bool realCorpusExecuted = RequireBool(root, "realCorpusExecuted");
    bool liveGreenExecuted = RequireBool(root, "liveGreenExecuted");
    if (profile == "smoke" && (realCorpusExecuted || liveGreenExecuted))
    {
        throw new ArgumentException("smoke 报告不得标记真实语料或真实 Green 已执行。");
    }

    if (!root.TryGetProperty("cases", out JsonElement cases) || cases.ValueKind != JsonValueKind.Array)
    {
        throw new ArgumentException("报告 cases 必须为数组。");
    }

    int passed = 0;
    int failed = 0;
    int skipped = 0;
    int missingPrerequisite = 0;
    foreach (JsonElement item in cases.EnumerateArray())
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("报告 cases 元素必须为对象。");
        }

        RequireString(item, "id");
        string caseProfile = RequireString(item, "profile");
        if (caseProfile is not ("smoke" or "corpus" or "green"))
        {
            throw new ArgumentException("报告用例 profile 非法。");
        }

        string caseStatus = RequireString(item, "status");
        switch (caseStatus)
        {
            case "Passed": passed++; break;
            case "Failed": failed++; break;
            case "Skipped": skipped++; break;
            case "MissingPrerequisite": missingPrerequisite++; break;
            default:
                throw new ArgumentException("报告用例 status 非法。");
        }

        RequireString(item, "reason", allowEmpty: true);
        RequireNonNegativeInt64(item, "durationMs");
        RequireNullableSha256(item, "inputSha256");
        RequireNullableString(item, "stdoutRef");
        RequireNullableString(item, "stderrRef");
        ValidateEvidence(item);
    }

    if (!root.TryGetProperty("summary", out JsonElement summary) || summary.ValueKind != JsonValueKind.Object)
    {
        throw new ArgumentException("报告 summary 必须为对象。");
    }

    RequireSummaryCount(summary, "passed", passed);
    RequireSummaryCount(summary, "failed", failed);
    RequireSummaryCount(summary, "skipped", skipped);
    RequireSummaryCount(summary, "missingPrerequisite", missingPrerequisite);
}

static string RequireString(JsonElement element, string name, bool allowEmpty = false)
{
    if (!element.TryGetProperty(name, out JsonElement value)
        || value.ValueKind != JsonValueKind.String
        || (!allowEmpty && string.IsNullOrWhiteSpace(value.GetString())))
    {
        throw new ArgumentException($"报告缺少有效字段：{name}");
    }

    return value.GetString()!;
}

static void RequireNullableString(JsonElement element, string name)
{
    if (!element.TryGetProperty(name, out JsonElement value)
        || (value.ValueKind != JsonValueKind.String && value.ValueKind != JsonValueKind.Null))
    {
        throw new ArgumentException($"报告缺少有效字段：{name}");
    }
}

static bool RequireBool(JsonElement element, string name)
{
    if (!element.TryGetProperty(name, out JsonElement value)
        || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
    {
        throw new ArgumentException($"报告缺少有效布尔字段：{name}");
    }

    return value.GetBoolean();
}

static DateTimeOffset RequireDateTimeOffset(JsonElement element, string name)
{
    if (!element.TryGetProperty(name, out JsonElement value) || !value.TryGetDateTimeOffset(out DateTimeOffset timestamp))
    {
        throw new ArgumentException($"报告缺少有效时间字段：{name}");
    }

    return timestamp;
}

static long RequireNonNegativeInt64(JsonElement element, string name)
{
    if (!element.TryGetProperty(name, out JsonElement value)
        || value.ValueKind != JsonValueKind.Number
        || !value.TryGetInt64(out long number)
        || number < 0)
    {
        throw new ArgumentException($"报告缺少有效非负整数字段：{name}");
    }

    return number;
}

static void RequireNullableSha256(JsonElement element, string name)
{
    if (!element.TryGetProperty(name, out JsonElement value))
    {
        throw new ArgumentException($"报告缺少字段：{name}");
    }

    if (value.ValueKind == JsonValueKind.Null)
    {
        return;
    }

    if (value.ValueKind != JsonValueKind.String || !IsSha256(value.GetString()))
    {
        throw new ArgumentException($"报告字段不是有效 SHA-256：{name}");
    }
}

static void ValidateSkillPackageHashes(JsonElement root)
{
    if (!root.TryGetProperty("skillPackageHashes", out JsonElement hashes)
        || hashes.ValueKind != JsonValueKind.Object
        || !hashes.EnumerateObject().Any())
    {
        throw new ArgumentException("报告 skillPackageHashes 必须为非空对象。");
    }

    foreach (JsonProperty hash in hashes.EnumerateObject())
    {
        if (string.IsNullOrWhiteSpace(hash.Name)
            || hash.Value.ValueKind != JsonValueKind.String
            || !IsSha256(hash.Value.GetString()))
        {
            throw new ArgumentException("报告 skillPackageHashes 包含无效 SHA-256。");
        }
    }
}

static void ValidateEvidence(JsonElement item)
{
    if (!item.TryGetProperty("evidence", out JsonElement evidence) || evidence.ValueKind != JsonValueKind.Object)
    {
        throw new ArgumentException("报告用例 evidence 必须为对象。");
    }

    foreach (JsonProperty value in evidence.EnumerateObject())
    {
        if (value.Value.ValueKind != JsonValueKind.String)
        {
            throw new ArgumentException("报告用例 evidence 值必须为字符串。");
        }
    }
}

static void RequireSummaryCount(JsonElement summary, string name, int expected)
{
    if (!summary.TryGetProperty(name, out JsonElement value)
        || !value.TryGetInt32(out int actual)
        || actual != expected)
    {
        throw new ArgumentException($"报告 summary.{name} 与 cases 不一致。");
    }
}

static bool IsSha256(string? value)
    => value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

static string RenderReportMarkdown(JsonElement root)
{
    JsonElement cases = root.GetProperty("cases");
    int passed = 0;
    int failed = 0;
    int skipped = 0;
    int missingPrerequisite = 0;
    string? firstFailure = null;
    foreach (JsonElement item in cases.EnumerateArray())
    {
        switch (item.GetProperty("status").GetString())
        {
            case "Passed": passed++; break;
            case "Failed":
                failed++;
                firstFailure ??= $"{item.GetProperty("id").GetString()}: {item.GetProperty("reason").GetString()}";
                break;
            case "Skipped": skipped++; break;
            case "MissingPrerequisite": missingPrerequisite++; break;
        }
    }

    bool realCorpus = root.GetProperty("realCorpusExecuted").GetBoolean();
    bool liveGreen = root.GetProperty("liveGreenExecuted").GetBoolean();
    var markdown = new StringBuilder();
    markdown.AppendLine("# 验收报告");
    markdown.AppendLine();
    markdown.AppendLine($"- 总体状态：{root.GetProperty("overallStatus").GetString()}");
    markdown.AppendLine($"- 真实语料{(realCorpus ? "已执行" : "未执行")}（realCorpusExecuted={FormatBool(realCorpus)}）");
    markdown.AppendLine($"- 真实 Green {(liveGreen ? "已执行" : "未执行")}（liveGreenExecuted={FormatBool(liveGreen)}）");
    markdown.AppendLine($"- 用例计数：通过 {passed} / 失败 {failed} / 跳过 {skipped} / 缺少前置 {missingPrerequisite}");
    markdown.AppendLine($"- 首个失败原因：{(firstFailure is null ? "无" : EscapeMarkdown(firstFailure))}");
    markdown.AppendLine();
    markdown.AppendLine("## 用例");
    markdown.AppendLine();
    markdown.AppendLine("| 用例 | Profile | 状态 | 耗时(ms) | 原因 |");
    markdown.AppendLine("| --- | --- | --- | ---: | --- |");
    foreach (JsonElement item in cases.EnumerateArray())
    {
        markdown.AppendLine(
            $"| {EscapeMarkdown(item.GetProperty("id").GetString()!)} "
            + $"| {EscapeMarkdown(item.GetProperty("profile").GetString()!)} "
            + $"| {item.GetProperty("status").GetString()} "
            + $"| {item.GetProperty("durationMs").GetInt64()} "
            + $"| {EscapeMarkdown(item.GetProperty("reason").GetString()!)} |");
    }

    return markdown.ToString();
}

static string EscapeMarkdown(string value)
    => value.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

static string FormatBool(bool value) => value ? "true" : "false";

static void PrintHelp()
{
    Console.Out.WriteLine("CadAgent.Acceptance - 开发期验收 CLI");
    Console.Out.WriteLine();
    Console.Out.WriteLine("用法：");
    Console.Out.WriteLine("  CadAgent.Acceptance --help");
    Console.Out.WriteLine("  CadAgent.Acceptance manifest create --root <dir> --out <json> --corpus-id <id>");
    Console.Out.WriteLine("  CadAgent.Acceptance manifest verify --manifest <json> --root <dir>");
    Console.Out.WriteLine("  CadAgent.Acceptance run --profile smoke --out <dir> [--allow-dirty]");
    Console.Out.WriteLine("  CadAgent.Acceptance run --profile corpus --manifest <json> --root <dir> --out <dir> [--solution <sln>] [--allow-dirty]");
    Console.Out.WriteLine("  CadAgent.Acceptance run --profile green --scenario <json> --specimen-root <dir> --work-root <dir> --out <dir> [--specimen <file>] [--allow-dirty]");
    Console.Out.WriteLine("  CadAgent.Acceptance report --input <report.json> --format json|markdown [--out <file>]");
}

static void PrintSuccess(CorpusManifest manifest)
    => Console.Out.WriteLine(JsonSerializer.Serialize(new
    {
        ok = true,
        corpusId = manifest.CorpusId,
        files = manifest.Files.Count
    }));

static void PrintError(string message)
    => Console.Error.WriteLine(JsonSerializer.Serialize(new { ok = false, error = message }));

static int Invalid(string message)
{
    PrintError(message);
    return AcceptanceExitCodes.Invalid;
}
