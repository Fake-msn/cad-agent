using CadAgent.Core;
using CadAgent.Core.Llm;
using CadAgent.Data.Relations;

namespace CadAgent.Data.Tests;

public class RelationAskTests
{
    private static RelationFacts Facts() => new(1, "a.dwg",
        new Dictionary<string, string>(),
        new[]
        {
            new ComponentFact("comp:S0:H1", "H1", "S0", SemanticClass.Lighting, "照明配电箱", "AL1", 100, 100, Provenance.LayerInference, 0.8, "照明层"),
            new ComponentFact("comp:S0:H2", "H2", "S0", SemanticClass.Equipment, "排风机", "PF-1", 200, 100, Provenance.LayerInference, 0.8, "设备"),
        },
        new[] { new SystemEdge("rel-sys:S0:H1", "comp:S0:H1", "lighting", "lighting/codePrefix/AL", Provenance.RuleInference, 0.95, "m") },
        new[] { new RoomEdge("rel-room:S0:H1", "comp:S0:H1", "R1", "变配电室", true, 1.0, "pip") },
        new[] { new FloorEdge("rel-floor:S0:H1", "comp:S0:H1", "S0", "floor:1", 1, FloorKind.Upper, 0.95, "e") },
        Array.Empty<RelationAmbiguity>(),
        new RelationResiduals(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>()), Array.Empty<string>());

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

    // I1 修正：query「照明配电箱」的 CJK 二元组（照明/明配/配电/电箱）与 rel-sys 文本（系统/lighting）零交集，
    // 实际命中=构件 comp:S0:H1 +「变配电室」房间边 rel-room:S0:H1（经「配电」二元组）；系统边命中见下例。
    [Fact]
    public void Recall_Query照明_FindsRoomAndComponent()
    {
        var hits = RelationRecall.Search(Facts(), "照明配电箱", 16);
        Assert.Contains(hits, h => h.FactId == "comp:S0:H1");
        Assert.Contains(hits, h => h.FactId == "rel-room:S0:H1");
        Assert.All(hits, h => Assert.True(h.Score > 0));
    }

    [Fact]
    public void Recall_Query系统_FindsSystemEdge()
    {
        var hits = RelationRecall.Search(Facts(), "系统", 16);
        Assert.Contains(hits, h => h.FactId == "rel-sys:S0:H1");
        Assert.All(hits, h => Assert.True(h.Score > 0));
    }

    [Fact]
    public void BuildPrompt_ListsIdsAndText()
    {
        var hits = RelationRecall.Search(Facts(), "照明配电箱", 16);
        string p = RelationAskService.BuildPrompt("照明配电箱有哪些？", hits);
        Assert.Contains("ID=comp:S0:H1", p);
        Assert.Contains("照明配电箱", p);
        Assert.Contains("照明配电箱有哪些？", p);
    }

    [Fact]
    public void Ask_CitationsInRecall_Succeeds()
    {
        var hits = new[] { new RelationHit("comp:S0:H1", "照明配电箱 AL1", 1.2) };
        var llm = new FakeLlm(_ => "有一个照明配电箱 [fact:comp:S0:H1]。");
        var r = RelationAskService.Ask("照明配电箱有哪些？", hits, llm);
        Assert.True(r.Ok);
        Assert.Contains("comp:S0:H1", r.CitedIds);
    }

    [Fact]
    public void Ask_ZeroCitation_Refuses()
    {
        var hits = new[] { new RelationHit("comp:S0:H1", "照明配电箱 AL1", 1.2) };
        var r = RelationAskService.Ask("q", hits, new FakeLlm(_ => "无引用回答"));
        Assert.False(r.Ok);
        Assert.Contains("引用", r.RefusalReason);
    }

    [Fact]
    public void Ask_CitationOutsideRecall_Refuses()
    {
        var hits = new[] { new RelationHit("comp:S0:H1", "照明配电箱 AL1", 1.2) };
        var r = RelationAskService.Ask("q", hits, new FakeLlm(_ => "见 [fact:comp:other]。"));
        Assert.False(r.Ok);
        Assert.Contains("comp:other", r.RefusalReason);
    }

    [Fact]
    public void Ask_LlmThrowsTwice_RefusesAfterBoundedRetry()
    {
        var hits = new[] { new RelationHit("comp:S0:H1", "照明配电箱 AL1", 1.2) };
        var llm = new FakeLlm(_ => throw new LlmException("boom"));
        var r = RelationAskService.Ask("q", hits, llm);
        Assert.False(r.Ok);
        Assert.Equal(2, llm.Calls);
    }

    [Fact]
    public void Ask_LlmThrowsOnceThenSucceeds_Recovers()
    {
        var hits = new[] { new RelationHit("comp:S0:H1", "照明配电箱 AL1", 1.2) };
        var llm = new FakeLlm(n => n == 1 ? throw new LlmException("transient") : "有一台 [fact:comp:S0:H1]。");
        var r = RelationAskService.Ask("q", hits, llm);
        Assert.True(r.Ok);
        Assert.Equal(2, llm.Calls);
        Assert.Contains("comp:S0:H1", r.CitedIds);
    }

    // ===== I3 边界：Search 截断/全量/零文档/空白查询 =====

    [Fact]
    public void Search_TopK1_TruncatesToTopHit()
    {
        var all = RelationRecall.Search(Facts(), "照明配电箱", 16);
        Assert.True(all.Count > 1);   // 夹具确有多个命中，截断断言才非恒真
        var hits = RelationRecall.Search(Facts(), "照明配电箱", 1);
        Assert.Single(hits);
        Assert.Equal("comp:S0:H1", hits[0].FactId);   // 4 个 CJK 二元组全中，分数最高
    }

    [Fact]
    public void Search_TopKZeroOrNegative_ReturnsAll()
    {
        var all = RelationRecall.Search(Facts(), "照明配电箱", 16);
        Assert.True(all.Count > 1);
        Assert.Equal(all.Count, RelationRecall.Search(Facts(), "照明配电箱", 0).Count);
        Assert.Equal(all.Count, RelationRecall.Search(Facts(), "照明配电箱", -3).Count);
    }

    [Fact]
    public void Search_EmptyFacts_ReturnsEmpty()
    {
        var empty = new RelationFacts(1, "a.dwg", new Dictionary<string, string>(),
            Array.Empty<ComponentFact>(), Array.Empty<SystemEdge>(), Array.Empty<RoomEdge>(),
            Array.Empty<FloorEdge>(), Array.Empty<RelationAmbiguity>(),
            new RelationResiduals(Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>()),
            Array.Empty<string>());
        Assert.Empty(RelationRecall.Search(empty, "照明配电箱", 16));
    }

    [Fact]
    public void Search_BlankOrEmptyQuery_ReturnsEmpty()
    {
        Assert.Empty(RelationRecall.Search(Facts(), "   \t ", 16));
        Assert.Empty(RelationRecall.Search(Facts(), "", 16));
    }

    // ===== I3：引用正则填充归一 + Distinct（历史上有过 fail-closed 旁路缺陷，必须钉住） =====

    [Fact]
    public void ExtractCitations_TrimsPaddingAndDedupes()
    {
        var cs = RelationAskService.ExtractCitations("a [fact: comp:S0:H1 ] b [fact:comp:S0:H1] c [fact:rel-room:S0:H1]");
        Assert.Equal(new[] { "comp:S0:H1", "rel-room:S0:H1" }, cs);
    }
}
