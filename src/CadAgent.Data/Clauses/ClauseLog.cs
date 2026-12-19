using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace CadAgent.Data.Clauses;

public enum ClauseLogLevel { Info, Warn, Error }

/// <summary>
/// ③规范入RAG 诊断日志（spec §7 增补）：&lt;agentDir&gt;/logs/clause.log JSONL、append-only、
/// 5MB 轮转留 3 个；脱敏硬闸（sk- token / Authorization / apiKey）。每条失败必写。
/// 与 audit.db 分工：审计=动作摘要；日志=诊断细节（stage/HTTP/request_id/重试）。
/// </summary>
public static class ClauseLog
{
    public const string FileName = "clause.log";
    public const long MaxBytes = 5 * 1024 * 1024;
    public const int KeepRotated = 3;
    internal static long MaxBytesForTests = MaxBytes;

    private static readonly Regex SkRx = new(@"sk-[A-Za-z0-9._\-]+", RegexOptions.Compiled);
    // 键/值两侧允许可选引号（JSON 形态 "apiKey":"xxx"）；值打码到引号闭合（若带引号）或 `,`/`}`/换行/行尾——
    // 多词值（如 "Bearer abc.def"）整段掩成 sk-*** 不留 token 本体（ISTQB F1：原 [^"\s,}]+ 遇空格即停会漏掩）
    private static readonly Regex AuthWordRx = new("""(?i)("?)(authorization|api[_-]?key)("?)\s*[:=]\s*(?<v>"[^"]*"|[^\r\n,}]+)""", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOpts = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string PathFor(string agentDir) => Path.Combine(agentDir, "logs", FileName);

    public static string Redact(string s)
    {
        if (string.IsNullOrEmpty(s)) return s;
        s = SkRx.Replace(s, "sk-***");
        return AuthWordRx.Replace(s, m =>
        {
            int i = m.Value.IndexOfAny(new[] { ':', '=' });
            string val = m.Groups["v"].Value;
            string masked = val.StartsWith('"')
                ? "\"sk-***" + (val.Length > 1 && val[^1] == '"' ? "\"" : "")
                : "sk-***";
            return m.Value[..(i + 1)] + masked;
        });
    }

    /// <summary>纯格式化（可单测）：一行 JSON，字段序固定；data 以原生 JSON 嵌入。</summary>
    public static string FormatLine(DateTimeOffset ts, ClauseLogLevel level, string cmd, string stage,
        string code, string msg, string? dataJson)
    {
        var obj = new Dictionary<string, object?>
        {
            ["ts"] = ts.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ", CultureInfo.InvariantCulture),
            ["level"] = level.ToString(),
            ["cmd"] = cmd,
            ["stage"] = stage,
            ["code"] = code,
            ["msg"] = Redact(msg),
            ["data"] = DataValue(dataJson),
        };
        return JsonSerializer.Serialize(obj, JsonOpts);
    }

    /// <summary>data 过脱敏闸后以原生 JSON 嵌入（字段可读可检索）；非法 JSON 回退为转义字符串，不抛。</summary>
    private static object? DataValue(string? dataJson)
    {
        if (dataJson is null) return null;
        string red = Redact(dataJson);
        try { return JsonNode.Parse(red); }
        catch (JsonException) { return red; }
    }

    public static void Write(string agentDir, ClauseLogLevel level, string cmd, string stage,
        string code, string msg, object? data = null)
    {
        try
        {
            string path = PathFor(agentDir);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            RotateIfNeeded(path);
            string? dataJson = data is null ? null : JsonSerializer.Serialize(data, JsonOpts);
            File.AppendAllText(path, FormatLine(DateTimeOffset.UtcNow, level, cmd, stage, code, msg, dataJson) + "\n");
        }
        catch { /* 日志 best-effort：不因日志失败破坏主流程 */ }
    }

    private static void RotateIfNeeded(string path)
    {
        if (!File.Exists(path) || new FileInfo(path).Length < MaxBytesForTests) return;
        string oldest = path + "." + KeepRotated;
        if (File.Exists(oldest)) File.Delete(oldest);
        for (int i = KeepRotated - 1; i >= 1; i--)
        {
            string from = path + "." + i, to = path + "." + (i + 1);
            if (File.Exists(from)) { if (File.Exists(to)) File.Delete(to); File.Move(from, to); }
        }
        File.Move(path, path + ".1");
    }
}
