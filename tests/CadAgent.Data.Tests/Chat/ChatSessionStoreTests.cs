using System.Globalization;
using CadAgent.Data.Chat;

namespace CadAgent.Data.Tests.Chat;

public class ChatSessionStoreTests
{
    private static string TempDir()
    {
        string d = Path.Combine(Path.GetTempPath(), "cadagent-chat-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void AppendThenLoad_Roundtrip()
    {
        string dir = TempDir();
        try
        {
            var store = new ChatSessionStore(dir, "s1");
            store.Append(new ChatRecord("2026-12-24T10:00:00+08:00", ChatRecordKinds.UserMessage, "给一层商铺布灯", "req1", "hash1"));
            store.Append(new ChatRecord("2026-12-24T10:00:01+08:00", ChatRecordKinds.AssistantMessage, "已生成计划", "req1", "hash1", "draw:plan", "tx1"));
            var (records, bad) = store.Load();
            Assert.Equal(2, records.Count);
            Assert.Equal(0, bad);
            Assert.Equal("draw:plan", records[1].Route);
            Assert.Equal("tx1", records[1].TxId);
            Assert.Equal("user_message", records[0].Kind);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Load_SkipsBadLines_AndDisclosesCount()
    {
        string dir = TempDir();
        try
        {
            var store = new ChatSessionStore(dir, "s1");
            store.Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "ok", "r", "h"));
            File.AppendAllText(store.FilePath, "{not valid json\n");
            File.AppendAllText(store.FilePath, "null\n");
            var (records, bad) = store.Load();
            Assert.Single(records);
            Assert.Equal(2, bad);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Append_RedactsSecrets_ViaClauseLogGate()
    {
        string dir = TempDir();
        try
        {
            var store = new ChatSessionStore(dir, "s1");
            store.Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "key=sk-abcdef1234567890", "r", "h"));
            string raw = File.ReadAllText(store.FilePath);
            Assert.DoesNotContain("sk-abcdef1234567890", raw);
            Assert.Contains("sk-***", raw);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ListSessions_Descending_ExcludesFaults()
    {
        string dir = TempDir();
        try
        {
            new ChatSessionStore(dir, "20261224-090000-aaaaaa").Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "a", "r", "h"));
            new ChatSessionStore(dir, "20261224-100000-bbbbbb").Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "b", "r", "h"));
            ChatFaultLog.Write(dir, "r", "router", "parse", "err", "d", "s");
            var sessions = ChatSessionStore.ListSessions(dir);
            Assert.Equal(new[] { "20261224-100000-bbbbbb", "20261224-090000-aaaaaa" }, sessions);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void IsStale_ComparesLastRecordDrawingHash()
    {
        var recs = new[] { new ChatRecord("t", ChatRecordKinds.UserMessage, "x", "r", "hashA") };
        Assert.False(ChatSessionStore.IsStale(recs, "hashA"));
        Assert.True(ChatSessionStore.IsStale(recs, "hashB"));
        Assert.False(ChatSessionStore.IsStale(Array.Empty<ChatRecord>(), "hashB"));
    }

    [Fact]
    public void FaultLog_WritesSchema_AndRedactsDetail()
    {
        string dir = TempDir();
        try
        {
            ChatFaultLog.Write(dir, "req-1", "router", "parse-route", "InvalidChatRouteException", "detail sk-abcdef1234567890", "s1");
            string line = File.ReadAllLines(ChatFaultLog.PathFor(dir)).Single();
            Assert.DoesNotContain("sk-abcdef1234567890", line);
            Assert.Contains("\"reqId\":\"req-1\"", line);
            Assert.Contains("\"component\":\"router\"", line);
            Assert.Contains("\"op\":\"parse-route\"", line);
            Assert.Contains("\"session\":\"s1\"", line);
            Assert.Contains("\"ts\":", line);
            Assert.Contains("\"error\":", line);
            Assert.Contains("\"detail\":", line);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void NewSessionId_UsesInvariantTimestampFormat()
    {
        // T2 台账补强（终审修复波）：yyyyMMdd-HHmmss-<6hex> 前缀——非公历文化
        // （如 th-TH 佛历）下环境文化格式化会破坏「字典序≈时间序」，须 InvariantCulture。
        var now = new DateTimeOffset(2026, 12, 25, 1, 2, 3, TimeSpan.Zero);
        string id = ChatSessionStore.NewSessionId(now);
        Assert.StartsWith("20261225-010203-", id);
        Assert.Matches(@"^\d{8}-\d{6}-[0-9a-f]{6}$", id);

        string? saved = CultureInfo.CurrentCulture?.Name;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("th-TH"); // 佛历：yyyy 变 2569
            Assert.StartsWith("20261225-010203-", ChatSessionStore.NewSessionId(now));
        }
        finally { CultureInfo.CurrentCulture = saved is null ? CultureInfo.InvariantCulture : CultureInfo.GetCultureInfo(saved); }
    }
}
