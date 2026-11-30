using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace CadAgent.Acceptance;

public static class AcceptanceReportWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly HashSet<string> PathEvidenceKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "path",
        "file",
        "root",
        "directory"
    };

    public static void Write(string outputDir, AcceptanceReport report, bool includePaths = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outputDir);
        ArgumentNullException.ThrowIfNull(report);

        Directory.CreateDirectory(outputDir);
        string jsonPath = Path.Combine(outputDir, "report.json");
        string markdownPath = Path.Combine(outputDir, "report.md");
        if (File.Exists(jsonPath) || File.Exists(markdownPath))
        {
            throw new IOException("验收报告已存在，拒绝覆盖。");
        }

        AcceptanceReport safeReport = CopyReport(report, includePaths);
        string json = SerializeReport(safeReport);
        string markdown = RenderMarkdown(safeReport);
        string jsonTmp = jsonPath + ".tmp";
        string markdownTmp = markdownPath + ".tmp";

        try
        {
            File.WriteAllText(jsonTmp, json, new UTF8Encoding(false));
            File.WriteAllText(markdownTmp, markdown, new UTF8Encoding(false));
            File.Move(jsonTmp, jsonPath, overwrite: false);
            File.Move(markdownTmp, markdownPath, overwrite: false);
        }
        catch
        {
            DeleteTemporaryFile(jsonTmp);
            DeleteTemporaryFile(markdownTmp);
            throw;
        }
    }

    private static AcceptanceReport CopyReport(AcceptanceReport report, bool includePaths)
        => report with
        {
            SkillPackageHashes = new Dictionary<string, string>(report.SkillPackageHashes),
            Cases = report.Cases.Select(item => item with
            {
                Evidence = CopyEvidence(item.Evidence, includePaths)
            }).ToArray()
        };

    private static Dictionary<string, string> CopyEvidence(
        IReadOnlyDictionary<string, string> evidence,
        bool includePaths)
    {
        var copy = new Dictionary<string, string>(evidence.Count, StringComparer.Ordinal);
        foreach ((string key, string value) in evidence)
        {
            copy[key] = !includePaths && PathEvidenceKeys.Contains(key) && !string.IsNullOrWhiteSpace(value)
                ? Path.GetFileName(value.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
                : value;
        }

        return copy;
    }

    private static string SerializeReport(AcceptanceReport report)
    {
        JsonObject json = JsonSerializer.SerializeToNode(report, JsonOptions) as JsonObject
            ?? throw new InvalidOperationException("无法序列化验收报告。");
        json["summary"] = new JsonObject
        {
            ["passed"] = report.Cases.Count(item => item.Status == CaseStatus.Passed),
            ["failed"] = report.Cases.Count(item => item.Status == CaseStatus.Failed),
            ["skipped"] = report.Cases.Count(item => item.Status == CaseStatus.Skipped),
            ["missingPrerequisite"] = report.Cases.Count(item => item.Status == CaseStatus.MissingPrerequisite)
        };
        return json.ToJsonString(JsonOptions);
    }

    private static string RenderMarkdown(AcceptanceReport report)
    {
        int passed = report.Cases.Count(item => item.Status == CaseStatus.Passed);
        int failed = report.Cases.Count(item => item.Status == CaseStatus.Failed);
        int skipped = report.Cases.Count(item => item.Status == CaseStatus.Skipped);
        int missingPrerequisite = report.Cases.Count(item => item.Status == CaseStatus.MissingPrerequisite);
        AcceptanceCase? firstFailure = report.Cases.FirstOrDefault(item => item.Status == CaseStatus.Failed);

        var markdown = new StringBuilder();
        markdown.AppendLine("# 验收报告");
        markdown.AppendLine();
        markdown.AppendLine($"- 总体状态：{report.OverallStatus}");
        markdown.AppendLine($"- 真实语料{(report.RealCorpusExecuted ? "已执行" : "未执行")}（realCorpusExecuted={FormatBool(report.RealCorpusExecuted)}）");
        markdown.AppendLine($"- 真实 Green {(report.LiveGreenExecuted ? "已执行" : "未执行")}（liveGreenExecuted={FormatBool(report.LiveGreenExecuted)}）");
        markdown.AppendLine($"- 用例计数：通过 {passed} / 失败 {failed} / 跳过 {skipped} / 缺少前置 {missingPrerequisite}");
        markdown.AppendLine($"- 首个失败原因：{(firstFailure is null ? "无" : $"{EscapeMarkdown(firstFailure.Id)}: {EscapeMarkdown(firstFailure.Reason)}")}");
        markdown.AppendLine();
        markdown.AppendLine("## 用例");
        markdown.AppendLine();
        markdown.AppendLine("| 用例 | Profile | 状态 | 耗时(ms) | 原因 |");
        markdown.AppendLine("| --- | --- | --- | ---: | --- |");
        foreach (AcceptanceCase item in report.Cases)
        {
            markdown.AppendLine($"| {EscapeMarkdown(item.Id)} | {EscapeMarkdown(item.Profile)} | {item.Status} | {item.DurationMs} | {EscapeMarkdown(item.Reason)} |");
        }

        return markdown.ToString();
    }

    private static string FormatBool(bool value) => value ? "true" : "false";

    private static string EscapeMarkdown(string value)
        => value.Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

    private static void DeleteTemporaryFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
