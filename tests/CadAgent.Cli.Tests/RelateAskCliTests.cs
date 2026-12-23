using CadAgent.Cli;
using CadAgent.Core;
using CadAgent.Core.Audit;
using CadAgent.Core.Llm;
using CadAgent.Data.Relations;

namespace CadAgent.Cli.Tests;

public class RelateAskCliTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("relate-ask-").FullName;
    private readonly FakeLlm _llm = new();

    private sealed class FakeLlm : ILlmClient
    {
        public string Reply = "";
        public int Calls;
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        { Calls++; return Task.FromResult(new ChatResponse(Reply, new TokenUsage(1, 1), "chat-model")); }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
    }

    public RelateAskCliTests()
    {
        var agent = Path.Combine(_dir, ".cadagent");
        Directory.CreateDirectory(Path.Combine(agent, "relations"));
        var store = LlmConfigStore.Load(Path.Combine(agent, "llm-profiles.json"));
        store.Upsert(new ProviderProfile("chat", "https://example.test/v1", "chat-model", false, DataPolicy.CloudAllowed, new ProfileLimits()));
        store.SetActive("chat");
        store.Save();
        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", "sk-test");
        CommandRouter.LlmClientFactory = (p, k) => _llm;
        var hashes = RelationStore.ComputeSourceHashes(agent, null, new List<string>());
        RelationStore.Save(RelationStore.PathFor(agent), new RelationFacts(1, "a.dwg", hashes,
            new[] { new ComponentFact("comp:S0:H1", "H1", "S0", SemanticClass.Lighting, "照明配电箱", "AL1", 100, 100, Provenance.LayerInference, 0.8, "照明层") },
            new[] { new SystemEdge("rel-sys:S0:H1", "comp:S0:H1", "lighting", "lighting/codePrefix/AL", Provenance.RuleInference, 0.95, "m") },
            new[] { new RoomEdge("rel-room:S0:H1", "comp:S0:H1", "R1", "变配电室", true, 1.0, "pip") },
            Array.Empty<FloorEdge>(), Array.Empty<RelationAmbiguity>(),
            new RelationResiduals(Array.Empty<string>(), Array.Empty<string>(), new[] { "comp:S0:H1" }), Array.Empty<string>()));
    }

    public void Dispose()
    {
        CommandRouter.LlmClientFactory = null;
        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", null);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Ask_WithoutConfirmEgress_ExitsOne_NoLlmCall()
    {
        _llm.Reply = "有一个 [fact:comp:S0:H1]。";
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "ask", "照明配电箱", "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("--confirm-egress", ew.ToString());
        Assert.Equal(0, _llm.Calls);
    }

    [Fact]
    public void Ask_WithConfirm_CitedAnswer_Audit()
    {
        _llm.Reply = "有一个照明配电箱 [fact:comp:S0:H1]。";
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "ask", "照明配电箱", "--confirm-egress", "--project", _dir }, sw, ew);
        Assert.Equal(0, rc);
        Assert.Contains("派生回答，非原文", sw.ToString());
        Assert.Contains("comp:S0:H1", sw.ToString());
        var audit = new SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db")).ReadAll();
        Assert.Contains(audit, r => r.Entry.Kind == "relate-ask");
    }

    [Fact]
    public void Ask_CitationOutsideRecall_ExitsThree()
    {
        _llm.Reply = "见 [fact:comp:other]。";
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "ask", "照明配电箱", "--confirm-egress", "--project", _dir }, sw, ew);
        Assert.Equal(3, rc);
        Assert.Contains("拒答", ew.ToString());
    }
}
