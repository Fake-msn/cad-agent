using System.Text;
using System.Text.Json;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Chat;

/// <summary>
/// 对话故障日志（spec §5.2）：<agentDir>/chat/faults.jsonl，追加式；
/// 与审计分工=审计记“做了什么”，本日志记“哪里坏了”，靠 reqId 关联；detail/error 过脱敏闸；
/// 写失败静默吞（诊断不得拖垮主流程）。
/// </summary>
public static class ChatFaultLog
{
    public const string FileName = "faults.jsonl";
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string PathFor(string agentDir) => Path.Combine(agentDir, ChatSessionStore.DirName, FileName);

    public static void Write(string agentDir, string reqId, string component, string op,
        string error, string? detail, string session)
    {
        try
        {
            string dir = Path.Combine(agentDir, ChatSessionStore.DirName);
            Directory.CreateDirectory(dir);
            var obj = new Dictionary<string, object?>
            {
                ["ts"] = DateTimeOffset.UtcNow.ToString("O"),
                ["reqId"] = reqId,
                ["component"] = component,
                ["op"] = op,
                ["error"] = ClauseLog.Redact(error),
                ["detail"] = ClauseLog.Redact(detail ?? ""),
                ["session"] = session,
            };
            File.AppendAllText(PathFor(agentDir), JsonSerializer.Serialize(obj, JsonOpts) + "\n", Encoding.UTF8);
        }
        catch { /* 故障日志写失败不得拖垮主流程 */ }
    }
}
