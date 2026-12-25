using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Chat;

/// <summary>事件类型（H-2：spec §3/§7.2）。</summary>
public static class ChatRecordKinds
{
    public const string UserMessage = "user_message";
    public const string AssistantMessage = "assistant_message";
    public const string TurnCancelled = "turn_cancelled";
    public const string Compacted = "compacted";
}

/// <summary>对话事件一行（JSONL，camelCase；Route 形如 "query:clause-search" / "draw:plan"；TxId 仅执行后有；Shadowed 仅 compacted 行）。</summary>
public sealed record ChatRecord(
    string Ts, string Kind, string Text, string ReqId, string DrawingHash,
    string? Route = null, string? TxId = null, int? Shadowed = null);

/// <summary>
/// 对话逐条落 <agentDir>/chat/<sessionId>.jsonl（追加式、只加不改，spec §3）。
/// 会话名 = yyyyMMdd-HHmmss-<6hex>（字典序≈时间序）；坏行跳过并计数；写入前过 ClauseLog.Redact 脱敏闸。
/// </summary>
public sealed class ChatSessionStore
{
    public const string DirName = "chat";

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public string AgentDir { get; }
    public string SessionId { get; }
    public string FilePath { get; }

    public ChatSessionStore(string agentDir, string sessionId)
    {
        if (string.IsNullOrWhiteSpace(sessionId) || sessionId.Contains('/') || sessionId.Contains('\\') || sessionId.Contains(".."))
            throw new ArgumentException($"非法会话名: {sessionId}", nameof(sessionId));
        AgentDir = agentDir;
        SessionId = sessionId;
        FilePath = Path.Combine(agentDir, DirName, sessionId + ".jsonl");
    }

    public static string NewSessionId(DateTimeOffset now) =>
        now.ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-"
        + Guid.NewGuid().ToString("N")[..6];

    /// <summary>历史会话名（新→旧；排除 faults.jsonl）。</summary>
    public static IReadOnlyList<string> ListSessions(string agentDir)
    {
        string dir = Path.Combine(agentDir, DirName);
        if (!Directory.Exists(dir)) return Array.Empty<string>();
        return Directory.GetFiles(dir, "*.jsonl")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(n => n is not null && !string.Equals(n, "faults", StringComparison.Ordinal))
            .OrderByDescending(n => n, StringComparer.Ordinal)
            .ToList()!;
    }

    /// <summary>追加一行；Text 过 ClauseLog.Redact（密钥永不入行）。</summary>
    public void Append(ChatRecord record)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var safe = record with { Text = ClauseLog.Redact(record.Text) };
        File.AppendAllText(FilePath, JsonSerializer.Serialize(safe, JsonOpts) + "\n", Encoding.UTF8);
    }

    /// <summary>读全部行；坏行跳过并返回条数（不整文件报废）。</summary>
    public (IReadOnlyList<ChatRecord> Records, int BadLines) Load()
    {
        if (!File.Exists(FilePath)) return (Array.Empty<ChatRecord>(), 0);
        var records = new List<ChatRecord>();
        int bad = 0;
        foreach (string line in File.ReadLines(FilePath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var r = JsonSerializer.Deserialize<ChatRecord>(line, JsonOpts);
                if (r is null) { bad++; continue; }
                records.Add(r);
            }
            catch (JsonException) { bad++; }
        }
        return (records, bad);
    }

    /// <summary>续聊 stale 判据：历史末条记录图纸哈希 ≠ 当前图纸哈希（无记录/空哈希=false）。</summary>
    public static bool IsStale(IReadOnlyList<ChatRecord> records, string currentDrawingHash)
    {
        if (records.Count == 0) return false;
        string? last = records[^1].DrawingHash;
        return !string.IsNullOrEmpty(last) && !string.Equals(last, currentDrawingHash, StringComparison.Ordinal);
    }
}
