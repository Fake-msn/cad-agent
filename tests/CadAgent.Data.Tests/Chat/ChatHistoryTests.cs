using CadAgent.Core.Chat;
using CadAgent.Data.Chat;

namespace CadAgent.Data.Tests.Chat;

public class ChatHistoryTests
{
    [Fact]
    public void Tokens_CjkCountsOne_AsciiFourPerToken()
    {
        Assert.Equal(5, ChatTokens.Estimate("现在几点？"));   // 5 CJK
        Assert.Equal(1, ChatTokens.Estimate("abcd"));        // 4 ascii → 1
        Assert.Equal(2, ChatTokens.Estimate("abcde"));       // ceil(5/4)=2
    }

    [Fact]
    public void Build_SkipsCancelledTurn()
    {
        var recs = new[]
        {
            new ChatRecord("t", ChatRecordKinds.UserMessage, "u1", "r1", "h"),
            new ChatRecord("t", ChatRecordKinds.AssistantMessage, "a1", "r1", "h"),
            new ChatRecord("t", ChatRecordKinds.UserMessage, "u2", "r2", "h"),
            new ChatRecord("t", ChatRecordKinds.TurnCancelled, "cancelled", "r2", "h"),
            new ChatRecord("t", ChatRecordKinds.UserMessage, "u3", "r3", "h"),
            new ChatRecord("t", ChatRecordKinds.AssistantMessage, "a3", "r3", "h"),
        };
        var msgs = ChatHistory.Build(recs);
        Assert.Equal(4, msgs.Count);
        Assert.DoesNotContain(msgs, m => m.Content == "u2");
        Assert.Equal("u1", msgs[0].Content);
        Assert.Equal("a3", msgs[^1].Content);
    }

    [Fact]
    public void Build_CompactedReplacesEarlierHistoryWithSummary()
    {
        var recs = new[]
        {
            new ChatRecord("t", ChatRecordKinds.UserMessage, "u1", "r1", "h"),
            new ChatRecord("t", ChatRecordKinds.AssistantMessage, "a1", "r1", "h"),
            new ChatRecord("t", ChatRecordKinds.Compacted, "摘要内容", "r2", "h", Shadowed: 2),
            new ChatRecord("t", ChatRecordKinds.UserMessage, "u3", "r3", "h"),
            new ChatRecord("t", ChatRecordKinds.AssistantMessage, "a3", "r3", "h"),
        };
        var msgs = ChatHistory.Build(recs);
        Assert.Equal(3, msgs.Count);
        Assert.Contains("摘要内容", msgs[0].Content);
        Assert.Equal("user", msgs[0].Role);
        Assert.Equal("u3", msgs[1].Content);
    }

    [Fact]
    public void FindIncompleteReqId_DetectsDanglingUserTurn()
    {
        var recs = new[]
        {
            new ChatRecord("t", ChatRecordKinds.UserMessage, "u1", "r1", "h"),
            new ChatRecord("t", ChatRecordKinds.AssistantMessage, "a1", "r1", "h"),
            new ChatRecord("t", ChatRecordKinds.UserMessage, "u2", "r2", "h"),
        };
        Assert.Equal("r2", ChatHistory.FindIncompleteReqId(recs));
        var ok = recs.Concat(new[] { new ChatRecord("t", ChatRecordKinds.AssistantMessage, "a2", "r2", "h") }).ToList();
        Assert.Null(ChatHistory.FindIncompleteReqId(ok));
        var cancelled = recs.Concat(new[] { new ChatRecord("t", ChatRecordKinds.TurnCancelled, "c", "r2", "h") }).ToList();
        Assert.Null(ChatHistory.FindIncompleteReqId(cancelled));
    }
}
