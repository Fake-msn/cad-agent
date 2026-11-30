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
    PrintError(ex.Message);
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
    if (!TryParseRunOptions(args, out string profile, out string outputDir, out bool allowDirty))
    {
        return Invalid("run 需要 --profile smoke --out <dir> [--allow-dirty]。");
    }

    if (!string.Equals(profile, "smoke", StringComparison.Ordinal))
    {
        return Invalid("当前仅支持 --profile smoke。");
    }

    AcceptanceReport report = SmokeRunner.Run(outputDir, allowDirty);
    Console.Out.WriteLine($"验收状态：{report.OverallStatus}（exit {report.ExitCode}）");
    Console.Out.WriteLine($"真实语料未执行（realCorpusExecuted={FormatBool(report.RealCorpusExecuted)}）");
    Console.Out.WriteLine($"真实 Green 未执行（liveGreenExecuted={FormatBool(report.LiveGreenExecuted)}）");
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
        return Invalid("无法读取或写入报告：" + ex.Message);
    }
}

static bool TryParseRunOptions(
    string[] args,
    out string profile,
    out string outputDir,
    out bool allowDirty)
{
    profile = string.Empty;
    outputDir = string.Empty;
    allowDirty = false;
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
        if (option != "--profile" && option != "--out")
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
        else
        {
            outputDir = value;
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

    RequireString(root, "schemaVersion");
    RequireString(root, "runId");
    RequireString(root, "profile");
    string status = RequireString(root, "overallStatus");
    if (status is not ("Pass" or "Fail" or "NotRun" or "Partial"))
    {
        throw new ArgumentException("报告 overallStatus 非法。");
    }

    if (!root.TryGetProperty("exitCode", out JsonElement exitCode)
        || exitCode.ValueKind != JsonValueKind.Number
        || !exitCode.TryGetInt32(out int code)
        || code is < 0 or > 3)
    {
        throw new ArgumentException("报告 exitCode 非法。");
    }

    RequireString(root, "gitCommit");
    RequireBool(root, "dirtyTree");
    RequireString(root, "os");
    RequireString(root, "architecture");
    RequireString(root, "dotnetRuntime");
    RequireString(root, "dotnetSdk");
    RequireBool(root, "realCorpusExecuted");
    RequireBool(root, "liveGreenExecuted");
    if (!root.TryGetProperty("cases", out JsonElement cases) || cases.ValueKind != JsonValueKind.Array)
    {
        throw new ArgumentException("报告 cases 必须为数组。");
    }

    foreach (JsonElement item in cases.EnumerateArray())
    {
        if (item.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("报告 cases 元素必须为对象。");
        }

        RequireString(item, "id");
        RequireString(item, "profile");
        RequireString(item, "status");
        RequireString(item, "reason", allowEmpty: true);
        if (!item.TryGetProperty("durationMs", out JsonElement durationMs)
            || durationMs.ValueKind != JsonValueKind.Number
            || !durationMs.TryGetInt64(out long milliseconds)
            || milliseconds < 0)
        {
            throw new ArgumentException("报告用例缺少有效 durationMs。");
        }
    }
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

static void RequireBool(JsonElement element, string name)
{
    if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
    {
        throw new ArgumentException($"报告缺少有效布尔字段：{name}");
    }
}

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
