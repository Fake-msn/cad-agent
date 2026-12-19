using System.Text.Json;
using CadAgent.Core;
using CadAgent.Core.Llm;
using CadAgent.Data.Clauses;
using CadAgent.Llm;

namespace CadAgent.Cli;

public static partial class CommandRouter
{
    /// <summary>clause ask &lt;问题&gt; [--top-k 8] [--profile &lt;name&gt;] [--confirm-egress]：
    /// hybrid 召回 top-K 原文→聊天 LLM→强制 [clause:ID] 引用校验（fail-closed）。
    /// --profile 归聊天档案（R-5）；嵌入走活动嵌入档案（TryResolveEmbedding useProfileOption:false）。
    /// 答案属派生层：只进 stdout+审计 clause-ask，不回写 index/Text。exit: 0=有引答 / 3=引用链拒答 / 1=配置·召回·LLM 失败。</summary>
    private static int ClauseAsk(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3)
        {
            stderr.WriteLine("用法: clause ask <问题> [--top-k 8] [--profile <name>] [--confirm-egress]");
            return 1;
        }
        string question = positional[2];
        int topK = 8;
        if (GetOption(args, "--top-k") is { Length: > 0 } tk && (!int.TryParse(tk, out topK) || topK <= 0))
        { stderr.WriteLine($"--top-k 须为正整数: {tk}"); return 1; }

        var load = LoadClauseIndex(args, agentDir, stderr);
        if (load.Index is null) { stderr.WriteLine(load.Error!); return 1; }

        // 2) 聊天档案 + 出境闸（照 CommandRouter.Building.cs TryRenderWithLlm 样板；ask 无降级路径→拒答）。
        // 终审 I2：整体前移到查询嵌入（任何网络调用）之前——原先先发查询嵌入才过闸，local-only 项目在被禁前已出境。
        var store = LlmConfigStore.Load(Path.Combine(agentDir, "llm-profiles.json"));
        string? chatName = GetOption(args, "--profile") ?? store.ActiveProfileName;
        var chatProfile = chatName is null ? null
            : store.Profiles.FirstOrDefault(p => string.Equals(p.Name, chatName, StringComparison.OrdinalIgnoreCase));
        if (chatProfile is null)
        {
            ClauseLog.Write(agentDir, ClauseLogLevel.Error, "clause ask", "config", "no-chat-profile", "未配置聊天档案");
            stderr.WriteLine("未配置聊天 profile（llm add/llm use，或 --profile <name>）");
            return 1;
        }
        var egress = new EgressPolicy(agentDir);
        var decision = egress.Evaluate(chatProfile, drawingData: true);
        if (decision == EgressDecision.BlockedLocalOnly)
        {
            ClauseLog.Write(agentDir, ClauseLogLevel.Error, "clause ask", "llm-call", "egress-blocked",
                "数据出境被本地约束阻止", new { profile = chatProfile.Name });
            stderr.WriteLine($"数据出境被本地约束阻止（local-only 或 profile 仅限 localhost，profile={chatProfile.Name}）");
            return 1;
        }
        if (decision == EgressDecision.NeedsFirstCloudConsent)
        {
            if (!args.Contains("--confirm-egress"))
            {
                ClauseLog.Write(agentDir, ClauseLogLevel.Warn, "clause ask", "llm-call", "egress-not-confirmed",
                    "LLM 出境未确认", new { profile = chatProfile.Name });
                stderr.WriteLine($"LLM 出境未确认（profile={chatProfile.Name}, policy={chatProfile.DataPolicy}）：加 --confirm-egress 确认");
                return 1;
            }
            egress.ConfirmCloudConsent();
            using (var consentAudit = OpenAudit(agentDir))
            {
                var op = Identity(agentDir).Current;
                consentAudit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                    "clause", "egress-consent", chatProfile.Name,
                    JsonSerializer.Serialize(new { profile = chatProfile.Name, endpoint = chatProfile.Endpoint }), "", "", "", ""));
            }
        }

        // 1) 嵌入档案/密钥（活动嵌入档案）+ 向量守卫 + hybrid 召回（R-5）
        if (!TryResolveEmbedding(args, agentDir, "clause ask", out var embProfile, out var embKey, out string? embErr,
                useProfileOption: false))
        { stderr.WriteLine(embErr); return 1; }
        var vectors = ClauseVectorStore.Load(ClauseVectorStore.PathFor(agentDir));
        if (vectors is null) { stderr.WriteLine("无 clause-vectors.json（请先 clause embed）"); return 1; }
        string indexHash = ClauseVectorStore.HashIndexFile(ClauseIndexStore.PathFor(agentDir));
        string? invalid = ClauseVectorStore.Validate(vectors, indexHash, embProfile);
        if (invalid is not null)
        {
            ClauseLog.Write(agentDir, ClauseLogLevel.Warn, "clause ask", "search", "vectors-invalid", invalid);
            stderr.WriteLine(invalid);
            return 1;
        }
        float[] qv;
        try
        {
            using var emb = (EmbeddingClientFactoryForTests ?? ((p, k) => new EmbeddingClient(p, k)))(embProfile, embKey);
            qv = emb.EmbedTextsAsync(new[] { question }).GetAwaiter().GetResult()[0];
        }
        catch (EmbeddingException ex)
        {
            ClauseLog.Write(agentDir, ClauseLogLevel.Error, "clause ask", "search", "query-embed-failed", ex.Message,
                new { status = ex.Status, requestId = ex.RequestId });
            stderr.WriteLine($"查询嵌入失败: {ex.Message}");
            return 1;
        }
        var hits = ClauseHybridSearch.Search(load.Index, vectors, question, qv, ClauseSearchMode.Hybrid, null, null, topK);
        if (hits.Count == 0)
        {
            ClauseLog.Write(agentDir, ClauseLogLevel.Warn, "clause ask", "search", "empty-recall", "召回为空，拒答");
            stderr.WriteLine("召回为空，拒答");
            return 1;
        }

        // 2) 聊天密钥（原位不动：key 解析/LLM 调用/审计/exit 语义均不动；档案解析+出境闸已前移至查询嵌入之前）
        var protector = new DpapiKeyProtector(Path.Combine(agentDir, "keys"));
        string? chatKey = DpapiKeyProtector.ResolveKey(protector, chatProfile.Name);
        if (string.IsNullOrEmpty(chatKey))
        {
            ClauseLog.Write(agentDir, ClauseLogLevel.Error, "clause ask", "config", "no-chat-key", "未找到聊天档案密钥");
            stderr.WriteLine($"未找到档案 {chatProfile.Name} 的密钥（<agentDir>/keys/ 或 CADAGENT_LLM_API_KEY）");
            return 1;
        }

        ClauseAskResult result;
        ILlmClient client = LlmClientFactory?.Invoke(chatProfile, chatKey) ?? new OpenAiClient(chatProfile, chatKey);
        try { result = ClauseAskService.Ask(question, hits, client); }
        finally { (client as IDisposable)?.Dispose(); }

        // 3) 审计（派生层只进 stdout+审计；不回写 index/Text）
        string qHash = ClauseAskService.HashQuestion(question);
        var recalledIds = hits.Select(h => h.Clause.Id).ToList();
        using (var audit = OpenAudit(agentDir))
        {
            var op = Identity(agentDir).Current;
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "clause", "clause-ask", qHash,
                JsonSerializer.Serialize(new
                {
                    questionHash = qHash, recalled = recalledIds, cited = result.CitedIds,
                    model = result.Model ?? chatProfile.Model, refused = !result.Ok, reason = result.RefusalReason,
                }), "", "", "", ""));
        }
        if (!result.Ok)
        {
            // 退出码契约（doc/Produces）：配置·召回·LLM 失败=1（无答案产出）；引用链拒答=3（有答案但零引用/集外引用）
            int code = result.Answer is null ? 1 : 3;
            ClauseLog.Write(agentDir, ClauseLogLevel.Warn, "clause ask", "ask", code == 3 ? "refused" : "ask-failed",
                result.RefusalReason ?? "refused",
                new { questionHash = qHash, cited = result.CitedIds, recalled = recalledIds.Count });
            stderr.WriteLine(code == 3
                ? $"拒答（引用链 fail-closed）: {result.RefusalReason}"
                : $"拒答: {result.RefusalReason}");
            return code;
        }
        ClauseLog.Write(agentDir, ClauseLogLevel.Info, "clause ask", "ask", "ok", "带引回答",
            new { questionHash = qHash, cited = result.CitedIds.Count, recalled = recalledIds.Count, model = result.Model });
        stdout.WriteLine("派生回答，非原文（仅供参考，[clause:ID] 回指条款原文）：");
        stdout.WriteLine(result.Answer);
        stdout.WriteLine($"引用: {string.Join(", ", result.CitedIds)}");
        return 0;
    }
}
