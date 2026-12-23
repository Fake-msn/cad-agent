using System.Text.Json;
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
        const string question = "照明配电箱";   // 问题原文（脱敏钉：审计载荷与 stdout 均不得出现）
        _llm.Reply = "有一台 [fact:comp:S0:H1]。";
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "ask", question, "--confirm-egress", "--project", _dir }, sw, ew);
        Assert.Equal(0, rc);
        Assert.Contains("派生回答，非原文", sw.ToString());
        Assert.Contains("comp:S0:H1", sw.ToString());
        Assert.Equal(1, _llm.Calls);
        var ask = new SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db")).ReadAll()
            .Select(r => r.Entry).Single(e => e.Kind == "relate-ask");
        using var pd = JsonDocument.Parse(ask.ParamsJson);
        Assert.False(string.IsNullOrEmpty(pd.RootElement.GetProperty("questionHash").GetString()));
        Assert.False(pd.RootElement.GetProperty("refused").GetBoolean());
        Assert.Contains("comp:S0:H1", pd.RootElement.GetProperty("recalled").EnumerateArray().Select(x => x.GetString()));
        Assert.Contains("comp:S0:H1", pd.RootElement.GetProperty("cited").EnumerateArray().Select(x => x.GetString()));
        Assert.DoesNotContain(question, ask.ParamsJson);
        Assert.DoesNotContain("sk-test", ask.ParamsJson);
        Assert.DoesNotContain(question, sw.ToString());
        Assert.DoesNotContain("sk-test", sw.ToString());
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

    /// <summary>派生层不回写：relate ask 前后 relations.json 字节 SHA256 相等。</summary>
    [Fact]
    public void Ask_WithConfirm_DoesNotRewriteRelationsJson()
    {
        _llm.Reply = "有一台 [fact:comp:S0:H1]。";
        string relPath = RelationStore.PathFor(Path.Combine(_dir, ".cadagent"));
        string before = RelationStore.Sha256Hex(relPath);
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "ask", "照明配电箱", "--confirm-egress", "--project", _dir }, sw, ew);
        Assert.Equal(0, rc);
        Assert.Equal(before, RelationStore.Sha256Hex(relPath));
    }

    /// <summary>EgressDecision.BlockedLocalOnly（local-only 硬约束）→ exit 1 且零 LLM 调用。</summary>
    [Fact]
    public void Ask_LocalOnly_Blocked_ExitOne_ZeroLlmCalls()
    {
        File.WriteAllText(Path.Combine(_dir, ".cadagent", "local-only.txt"), "本项目禁止数据出境\n");
        _llm.Reply = "有一台 [fact:comp:S0:H1]。";
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "ask", "照明配电箱", "--confirm-egress", "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("出境", ew.ToString());
        Assert.Equal(0, _llm.Calls);
    }

    /// <summary>I1①：无聊天 profile（llm-profiles.json 缺失 → 无活动档案）→ exit 1 + 指引文案 + 零 LLM 调用。</summary>
    [Fact]
    public void Ask_NoChatProfile_ExitOne_ZeroLlmCalls()
    {
        File.Delete(Path.Combine(_dir, ".cadagent", "llm-profiles.json"));
        _llm.Reply = "有一台 [fact:comp:S0:H1]。";
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "ask", "照明配电箱", "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("未配置聊天 profile", ew.ToString());
        Assert.Equal(0, _llm.Calls);
    }

    /// <summary>I1②：无密钥（无 DPAPI store 无 CADAGENT_LLM_API_KEY）→ exit 1 + 档案密钥文案 + 零 LLM 调用。</summary>
    [Fact]
    public void Ask_NoKey_ExitOne_ZeroLlmCalls()
    {
        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", null);   // 构造器注入的假 key 撤掉
        _llm.Reply = "有一台 [fact:comp:S0:H1]。";
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "ask", "照明配电箱", "--confirm-egress", "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("未找到档案 chat 的密钥", ew.ToString());
        Assert.Equal(0, _llm.Calls);
    }

    /// <summary>I1③：召回为空（问题词与 facts 零交集）→ exit 1 + 拒答文案 + 零 LLM 调用。</summary>
    [Fact]
    public void Ask_EmptyRecall_ExitOne_ZeroLlmCalls()
    {
        _llm.Reply = "有一台 [fact:comp:S0:H1]。";
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "ask", "量子隧穿效应", "--confirm-egress", "--project", _dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("召回为空，拒答", ew.ToString());   // CLI 层文案（服务层兜底文案是「拒答: 召回为空」，串形不同）
        Assert.Equal(0, _llm.Calls);
    }

    /// <summary>I4：首次云端出境确认（--confirm-egress 触发 NeedsFirstCloudConsent 通道）→
    /// 审计含 egress-consent 条目，载荷携 profile 相关字段（profile/endpoint），与 relate-ask 条目并存。</summary>
    [Fact]
    public void Ask_WithConfirm_Success_AuditHasEgressConsentEntry()
    {
        _llm.Reply = "有一台 [fact:comp:S0:H1]。";
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "relate", "ask", "照明配电箱", "--confirm-egress", "--project", _dir }, sw, ew);
        Assert.Equal(0, rc);
        var entries = new SqliteAuditStore(Path.Combine(_dir, ".cadagent", "audit.db")).ReadAll()
            .Select(r => r.Entry).ToList();
        var consent = entries.Single(e => e.Kind == "egress-consent");
        Assert.Equal("relate", consent.Source);
        Assert.Equal("chat", consent.Target);
        using var pd = JsonDocument.Parse(consent.ParamsJson);
        Assert.Equal("chat", pd.RootElement.GetProperty("profile").GetString());
        Assert.Equal("https://example.test/v1", pd.RootElement.GetProperty("endpoint").GetString());
        Assert.Single(entries.Where(e => e.Kind == "relate-ask"));
    }
}
