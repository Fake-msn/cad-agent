using CadAgent.Core;

namespace CadAgent.Data.Chat;

/// <summary>
/// 会话事件重放（H-2/H-3，spec §3/§7.2）：会话文件是唯一来源——
/// compacted 之前的消息用摘要（一条 user 消息「[此前对话摘要]」）替换；
/// turn_cancelled 的轮整轮剔除；FindIncompleteReqId 检测悬空轮（有 user_message 无回复）。
/// </summary>
public static class ChatHistory
{
    /// <summary>悬空轮：某 reqId 有 user_message，但既无 assistant_message 也无 turn_cancelled。返回 reqId 或 null。</summary>
    public static string? FindIncompleteReqId(IReadOnlyList<ChatRecord> records)
    {
        string? open = null;
        foreach (var r in records)
        {
            switch (r.Kind)
            {
                case ChatRecordKinds.UserMessage: open = r.ReqId; break;
                case ChatRecordKinds.AssistantMessage:
                case ChatRecordKinds.TurnCancelled:
                    if (open == r.ReqId) open = null;
                    break;
            }
        }
        return open;
    }

    /// <summary>重放为 LLM 消息列表：summary 替换更早历史；取消的轮剔除。</summary>
    public static IReadOnlyList<ChatMessage> Build(IReadOnlyList<ChatRecord> records)
    {
        int start = -1;
        for (int i = records.Count - 1; i >= 0; i--)
            if (records[i].Kind == ChatRecordKinds.Compacted) { start = i; break; }

        var msgs = new List<ChatMessage>();
        if (start >= 0)
            msgs.Add(new ChatMessage("user", "[此前对话摘要]\n" + records[start].Text));

        var cancelled = records.Where(r => r.Kind == ChatRecordKinds.TurnCancelled)
            .Select(r => r.ReqId).ToHashSet(StringComparer.Ordinal);

        for (int i = start + 1; i < records.Count; i++)
        {
            var r = records[i];
            if (cancelled.Contains(r.ReqId)) continue;
            if (r.Kind == ChatRecordKinds.UserMessage) msgs.Add(new ChatMessage("user", r.Text));
            else if (r.Kind == ChatRecordKinds.AssistantMessage) msgs.Add(new ChatMessage("assistant", r.Text));
        }
        return msgs;
    }
}
