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

    [Fact]
    public void Recall_Query照明_FindsComponentAndSystemEdge()
    {
        var hits = RelationRecall.Search(Facts(), "照明配电箱", 16);
        Assert.Contains(hits, h => h.FactId == "comp:S0:H1");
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
}
