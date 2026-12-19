using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ClauseLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cst-log-" + Guid.NewGuid().ToString("N"));
    public ClauseLogTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Redact_MasksSkTokensAndAuthWords()
    {
        Assert.Equal("Bearer sk-***", ClauseLog.Redact("Bearer sk-ws-abc.def-123"));
        Assert.Equal("apiKey=sk-***", ClauseLog.Redact("apiKey=sk-xyz"));
        Assert.Equal("plain text", ClauseLog.Redact("plain text"));
    }

    [Fact]
    public void Redact_MasksJsonShapeAndBareAuthValues()
    {
        // JSON 形态：键/值带引号，值整体打码且不吞掉后续 JSON 结构
        string json = ClauseLog.Redact("{\"apiKey\":\"plain-secret-123\",\"x\":1}");
        Assert.DoesNotContain("plain-secret-123", json);
        Assert.Contains("\"x\":1", json);

        // 文本形态：authorization: 值
        Assert.DoesNotContain("bearer-abc", ClauseLog.Redact("authorization: bearer-abc"));
    }

    /// <summary>ISTQB F1：多词 auth 值（Bearer + token）整段打码——原值模式遇空格即停会漏 token 本体。</summary>
    [Fact]
    public void Redact_MasksMultiWordAuthValue_BearerTokenNotLeaked()
    {
        string s = ClauseLog.Redact("Authorization: Bearer abc.def");
        Assert.Equal("Authorization:sk-***", s);
        Assert.DoesNotContain("abc.def", s);
        Assert.DoesNotContain("Bearer", s);
    }

    /// <summary>ISTQB F1：JSON 形态值含空格整体打码，引号形态保留、`"x":1` 结构不吞。</summary>
    [Fact]
    public void Redact_MasksQuotedJsonAuthValueWithSpaces_KeepsStructure()
    {
        string s = ClauseLog.Redact("{\"apiKey\":\"plain-sec ret\",\"x\":1}");
        Assert.DoesNotContain("plain-sec ret", s);
        Assert.Contains("\"apiKey\":\"sk-***\"", s);
        Assert.Contains("\"x\":1", s);
    }

    [Fact]
    public void Write_AppendsJsonLineWithFieldsAndNoSecret()
    {
        ClauseLog.Write(_dir, ClauseLogLevel.Error, "clause embed", "embed-batch", "http-400",
            "bad body", new { status = 400, requestId = "req-1", apiKey = "sk-secret-123" });
        string path = ClauseLog.PathFor(_dir);
        Assert.True(File.Exists(path));
        string line = File.ReadAllLines(path).Single();
        Assert.Contains("\"level\":\"Error\"", line);
        Assert.Contains("\"stage\":\"embed-batch\"", line);
        Assert.Contains("\"requestId\":\"req-1\"", line);
        Assert.DoesNotContain("sk-secret", line);
    }

    [Fact]
    public void Write_RotatesAtThreshold_Keep3()
    {
        ClauseLog.MaxBytesForTests = 200;
        try
        {
            for (int i = 0; i < 6; i++)
                ClauseLog.Write(_dir, ClauseLogLevel.Info, "clause index", "segment", "ok", "entry " + i,
                    new { pad = new string('x', 80) });
            string dir = Path.Combine(_dir, "logs");
            Assert.True(File.Exists(Path.Combine(dir, "clause.log")));
            Assert.True(File.Exists(Path.Combine(dir, "clause.log.1")));
            Assert.False(File.Exists(Path.Combine(dir, "clause.log.4"))); // 只留 3 个轮转
        }
        finally { ClauseLog.MaxBytesForTests = ClauseLog.MaxBytes; }
    }
}
