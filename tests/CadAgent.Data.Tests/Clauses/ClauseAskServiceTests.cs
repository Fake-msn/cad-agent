using CadAgent.Core;
using CadAgent.Core.Llm;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ClauseAskServiceTests
{
    private static ClauseHit Hit(string key, string clause, string text) => new(
        new ClauseRecord(key + "#" + clause, key, "GB 50054-2011", "pending-original", clause, null, text,
            null, null, ClauseLayer.Verified, "source-text", null, null, "a.htm", ClauseFlags.None), 0.03);

    private sealed class FakeLlm : ILlmClient
    {
        public int Calls;
        public Func<int, string> Reply;
        public FakeLlm(Func<int, string> reply) => Reply = reply;
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        { Calls++; return Task.FromResult(new ChatResponse(Reply(Calls), new TokenUsage(1, 1), "fake-model")); }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    private sealed class ThrowingLlm : ILlmClient
    {
        public int Calls;
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        { Calls++; throw new LlmException("boom"); }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    [Fact]
    public void BuildPrompt_ListsIdsAndVerbatimText()
    {
        string p = ClauseAskService.BuildPrompt("配电箱应如何接地？", new[] { Hit("s", "8.1.2", "配电箱金属外壳应接地。") });
        Assert.Contains("s#8.1.2", p);
        Assert.Contains("配电箱金属外壳应接地。", p);
        Assert.Contains("配电箱应如何接地？", p);
    }

    [Fact]
    public void Ask_CitationsInRecallSet_Succeeds()
    {
        var hits = new[] { Hit("s", "8.1.2", "配电箱金属外壳应接地。") };
        var llm = new FakeLlm(_ => "据规范，配电箱金属外壳应接地 [clause:s#8.1.2]。");
        var r = ClauseAskService.Ask("配电箱接地要求？", hits, llm);
        Assert.True(r.Ok);
        Assert.Null(r.RefusalReason);
        Assert.Contains("s#8.1.2", r.CitedIds);
        Assert.Equal("fake-model", r.Model);
    }

    [Fact]
    public void Ask_ZeroCitations_Refuses()
    {
        var hits = new[] { Hit("s", "8.1.2", "配电箱金属外壳应接地。") };
        var r = ClauseAskService.Ask("配电箱接地要求？", hits, new FakeLlm(_ => "配电箱应接地。"));
        Assert.False(r.Ok);
        Assert.Contains("引用", r.RefusalReason);
    }

    [Fact]
    public void Ask_CitationOutsideRecallSet_Refuses()
    {
        var hits = new[] { Hit("s", "8.1.2", "配电箱金属外壳应接地。") };
        var r = ClauseAskService.Ask("配电箱接地要求？", hits, new FakeLlm(_ => "见 [clause:s#9.9.9]。"));
        Assert.False(r.Ok);
        Assert.Contains("s#9.9.9", r.RefusalReason);
    }

    [Fact]
    public void Ask_LlmThrows_RetriesBoundedThenRefuses()
    {
        var hits = new[] { Hit("s", "8.1.2", "配电箱金属外壳应接地。") };
        var llm = new ThrowingLlm();
        var r = ClauseAskService.Ask("配电箱接地要求？", hits, llm);
        Assert.False(r.Ok);
        Assert.Equal(2, llm.Calls);
        Assert.Contains("LLM", r.RefusalReason);
    }

    [Fact]
    public void Ask_LlmThrowsOnceThenSucceeds_Recovers()
    {
        var hits = new[] { Hit("s", "8.1.2", "配电箱金属外壳应接地。") };
        var llm = new FakeLlm(n => n == 1 ? throw new LlmException("transient") : "应接地 [clause:s#8.1.2]。");
        var r = ClauseAskService.Ask("配电箱接地要求？", hits, llm);
        Assert.True(r.Ok);
        Assert.Equal(2, llm.Calls);
    }

    [Fact]
    public void HashQuestion_IsStableAndShort()
    {
        string a = ClauseAskService.HashQuestion("配电箱接地要求？");
        Assert.Equal(a, ClauseAskService.HashQuestion("配电箱接地要求？"));
        Assert.Equal(16, a.Length);
        Assert.NotEqual(a, ClauseAskService.HashQuestion("另一问"));
    }
}
