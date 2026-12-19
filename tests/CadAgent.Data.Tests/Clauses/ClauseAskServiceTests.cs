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

    // ===== 终审 I1：引用正则含空白——带空格 Id 可引用、且必进校验（不再旁路 fail-closed） =====

    [Fact]
    public void Ask_SpaceContainingId_IsCitableAndValidated()
    {
        const string id = "GBT50062-2008 电力装置的继电保护#15.1.2";
        var hits = new[] { Hit("GBT50062-2008 电力装置的继电保护", "15.1.2", "接线应简单可靠。") };
        var r = ClauseAskService.Ask("接线要求？", hits, new FakeLlm(_ => $"接线应简单可靠 [clause:{id}]。"));
        Assert.True(r.Ok, r.RefusalReason);
        Assert.Contains(id, r.CitedIds);
    }

    [Fact]
    public void Ask_FabricatedSpaceContainingId_RefusedWithIdInReason()
    {
        const string fake = "GBT50062-2008 电力装置#99.99.9";
        var hits = new[] { Hit("s", "8.1.2", "配电箱金属外壳应接地。") };
        var r = ClauseAskService.Ask("配电箱接地要求？", hits, new FakeLlm(_ => $"见 [clause:{fake}]。"));
        Assert.False(r.Ok);
        Assert.Contains(fake, r.RefusalReason);   // 旧正则下该标记不被提取 → 零引用拒答，理由不含 Id（校验旁路）
    }

    [Fact]
    public void ExtractCitations_TrimsPaddingAndDedupes()
    {
        var cs = ClauseAskService.ExtractCitations("a [clause: s#1.1 ] b [clause:s#1.1] c [clause:t#2.2]");
        Assert.Equal(new[] { "s#1.1", "t#2.2" }, cs);
    }
}
