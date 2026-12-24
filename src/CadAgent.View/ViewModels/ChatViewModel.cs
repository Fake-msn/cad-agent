using System.Text.Json;
using CadAgent.Core;
using CadAgent.Core.Chat;
using CadAgent.Data;
using CadAgent.Data.Chat;
using CadAgent.Llm;
using CadAgent.View.Services;

namespace CadAgent.View.ViewModels;

/// <summary>对话消息行（UI 绑定 / 测试断言）。Route 形如 "query:rooms"/"draw:plan"；TxId 仅执行后有。</summary>
public sealed record ChatMessageRow(string Role, string Text, string? Route = null, string? TxId = null);

/// <summary>
/// 多轮对话状态机（spec §1.2/§2）：输入 → 斜杠或 LLM 归类 → 分发（Query/Draw/Admin/Ask/Help）→ 落盘。
/// Draw 复用既有 PlanPreviewViewModel（AgentOrchestrator 原样）；Admin 走注入的 executor；
/// 每回合一个 reqId 贯穿对话行、chat-turn 审计、故障日志；无 LLM 时只认斜杠命令。
/// </summary>
public sealed class ChatViewModel
{
    private readonly DrawingSession _session;
    private readonly string _projectDir;
    private readonly string _agentDir;
    private readonly IReadOnlyList<string> _skillDirs;
    private readonly IAuditStore? _audit;
    private readonly IIdentityProvider? _identity;
    private readonly PlanPreviewViewModel? _planPreview;
    private readonly ILlmClient? _clientOverride;
    private readonly ProviderProfile? _profileOverride;
    private readonly List<ChatMessageRow> _rows = new();
    private readonly List<ChatRecord> _records = new();   // 事件镜像：LLM 历史的唯一来源（H-2）
    private ChatSessionStore _store;
    private CancellationTokenSource? _cts;

    /// <summary>权限动作执行器（MainWindow 接既有 Adjudication/Signoff/Export；测试注入 fake）。</summary>
    public Func<ChatRoute, Task<string>>? AdminExecutor { get; set; }

    /// <summary>H-3 压缩触发 token 阈值（默认 6000；测试可调小）。</summary>
    public int CompactionThresholdTokens { get; set; } = 6000;
    /// <summary>H-3 保留最近原文的 token 预算（默认 2000）。</summary>
    public int CompactionKeepTokens { get; set; } = 2000;

    public ChatViewModel(DrawingSession session, string projectDir, IReadOnlyList<string> skillDirs,
        IAuditStore? audit = null, IIdentityProvider? identity = null,
        PlanPreviewViewModel? planPreview = null, ILlmClient? clientOverride = null,
        ProviderProfile? profileOverride = null, Func<ChatRoute, Task<string>>? adminExecutor = null)
    {
        _session = session;
        _projectDir = projectDir;
        _agentDir = Path.Combine(projectDir, ".cadagent");
        _skillDirs = skillDirs;
        _audit = audit;
        _identity = identity;
        _planPreview = planPreview;
        _clientOverride = clientOverride;
        _profileOverride = profileOverride;
        AdminExecutor = adminExecutor;
        _store = new ChatSessionStore(_agentDir, ChatSessionStore.NewSessionId(DateTimeOffset.Now));
    }

    public IReadOnlyList<ChatMessageRow> Messages => _rows;
    public string SessionId => _store.SessionId;
    public bool IsBusy { get; private set; }
    public bool IsStale { get; private set; }
    public string? StaleNotice => IsStale ? "图纸已变化，旧对话仅作参考" : null;
    public string? ErrorMessage { get; private set; }
    public event Action? MessagesChanged;

    public static IReadOnlyList<string> ListSessions(string projectDir) =>
        ChatSessionStore.ListSessions(Path.Combine(projectDir, ".cadagent"));

    /// <summary>H-4：取消当前轮（在途路由 LLM / 查询 / 写图预览）；该轮落 turn_cancelled 不进后续上下文。</summary>
    public void Cancel()
    {
        _cts?.Cancel();
        _planPreview?.Cancel();
    }

    /// <summary>I5（终审修复波）：轮在途静默拒（return）——_store 不得在途被换，
    /// 否则本轮记录落进别的会话文件（记录错位）。</summary>
    public void NewSession()
    {
        if (IsBusy) return;
        _store = new ChatSessionStore(_agentDir, ChatSessionStore.NewSessionId(DateTimeOffset.Now));
        _rows.Clear();
        _records.Clear();
        IsStale = false;
        ErrorMessage = null;
        MessagesChanged?.Invoke();
    }

    /// <summary>I5（终审修复波）：轮在途静默拒（return，同 NewSession 口径）。</summary>
    public void LoadSession(string sessionId)
    {
        if (IsBusy) return;
        var store = new ChatSessionStore(_agentDir, sessionId);
        var (records, bad) = store.Load();
        var notes = new List<string>();
        string? incomplete = ChatHistory.FindIncompleteReqId(records);
        if (incomplete is not null)
        {
            var cancel = new ChatRecord(DateTimeOffset.Now.ToString("O"), ChatRecordKinds.TurnCancelled,
                "上一轮未完成，已按中断处理", incomplete,
                records.LastOrDefault(r => r.ReqId == incomplete)?.DrawingHash ?? "");
            store.Append(cancel);                       // H-2：补写 turn_cancelled（后续重放剔除该轮）
            records = records.Append(cancel).ToList();
            notes.Add("上一轮未完成，已按中断处理");
        }
        if (bad > 0) notes.Add($"对话文件有 {bad} 行损坏已跳过");

        _store = store;
        _rows.Clear();
        _records.Clear();
        _records.AddRange(records);
        foreach (var r in records)
        {
            var row = RowOf(r);
            if (row is not null) _rows.Add(row);
        }
        IsStale = ChatSessionStore.IsStale(records, _session.ComputeHash());
        ErrorMessage = notes.Count > 0 ? string.Join("；", notes) : null;
        MessagesChanged?.Invoke();
    }

    private static ChatMessageRow? RowOf(ChatRecord r) => r.Kind switch
    {
        ChatRecordKinds.UserMessage => new ChatMessageRow("user", r.Text, r.Route, r.TxId),
        ChatRecordKinds.AssistantMessage => new ChatMessageRow("assistant", r.Text, r.Route, r.TxId),
        ChatRecordKinds.TurnCancelled => new ChatMessageRow("system", r.Text, r.Route, r.TxId),
        _ => null,   // compacted 不进消息流
    };

    private (ILlmClient? Client, ProviderProfile? Profile) ResolveLlm()
    {
        ProviderProfile? profile = _profileOverride;
        ILlmClient? client = _clientOverride;
        if (profile is null)
        {
            var store = LlmConfigStore.Load(Path.Combine(_agentDir, "llm-profiles.json"));
            string? name = store.ActiveProfileName;
            profile = name is null ? null
                : store.Profiles.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        }
        if (profile is null) return (client, null);
        if (client is null)
        {
            var protector = new DpapiKeyProtector(Path.Combine(_agentDir, "keys"));
            string? key = DpapiKeyProtector.ResolveKey(protector, profile.Name);
            if (string.IsNullOrEmpty(key)) return (null, profile);
            client = new OpenAiClient(profile, key);
        }
        return (client, profile);
    }

    public async Task SendAsync(string text)
    {
        text = text.Trim();
        if (IsBusy || text.Length == 0) return;
        IsBusy = true;
        ErrorMessage = null;
        string reqId = Guid.NewGuid().ToString("N");
        string hash = _session.ComputeHash();
        using var cts = new CancellationTokenSource();
        _cts = cts;
        try
        {
            ChatRoute? route;
            if (text.StartsWith('/'))
            {
                AppendUser(text, reqId, hash);
                route = ChatRouter.TryParseSlash(text);
                if (route is null)
                {
                    AppendAssistant(ChatRouter.FailClosedText, reqId, hash, null, null);
                    return;
                }
            }
            else
            {
                var (client, profile) = ResolveLlm();
                if (client is null || profile is null)
                {
                    AppendUser(text, reqId, hash);
                    AppendAssistant(ChatRouter.NoLlmText, reqId, hash, null, null);
                    return;
                }
                await MaybeCompactAsync(client, profile, reqId, cts.Token);   // H-3：压缩记录先于本轮 user_message
                AppendUser(text, reqId, hash);
                var history = ChatHistory.Build(_records);
                route = await RouteAsync(client, profile, history, reqId, hash, cts.Token);
                if (route is null) return;   // 内部已落 FailClosed / 错误记录
            }

            var (reply, txId) = await DispatchAsync(route, reqId, hash, text, cts.Token);
            string tag = $"{route.Kind.ToString().ToLowerInvariant()}:{route.Capability}";
            AppendAssistant(reply, reqId, hash, tag, txId);
        }
        catch (OperationCanceledException)
        {
            AppendRecord(new ChatRecord(DateTimeOffset.Now.ToString("O"), ChatRecordKinds.TurnCancelled,
                "已取消该轮", reqId, hash));   // H-4：该轮不进后续上下文
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            _cts = null;
            IsBusy = false;
            MessagesChanged?.Invoke();
        }
    }

    /// <summary>H-1：路由归类（有界纠错 1 次）——schema 校验错误回给模型再试；仍败 fail-closed。</summary>
    private async Task<ChatRoute?> RouteAsync(ILlmClient client, ProviderProfile profile,
        IReadOnlyList<ChatMessage> history, string reqId, string hash, CancellationToken ct)
    {
        var msgs = new List<ChatMessage> { new("system", ChatRouter.BuildRouterPrompt()) };
        msgs.AddRange(history);
        string? lastError = null;
        for (int attempt = 1; attempt <= 2; attempt++)
        {
            try
            {
                ChatResponse resp = await client.ChatAsync(
                    new ChatRequest(msgs, profile.Limits.MaxTokensPerCall), ct);
                return ChatRouter.Parse(resp.Content);
            }
            catch (InvalidChatRouteException ex)
            {
                lastError = ex.Message;
                if (attempt == 1)
                {
                    string caps = string.Join(", ", ChatCapabilities.QuerySet.Concat(ChatCapabilities.AdminSet)
                        .Append(ChatCapabilities.Plan));
                    msgs.Add(new ChatMessage("user",
                        $"上次输出不合法：{ex.Message}。可用能力：{caps}。请只重新输出一个合法 JSON。"));
                }
            }
            catch (LlmException ex)
            {
                ChatFaultLog.Write(_agentDir, reqId, "llm", "route", ex.GetType().Name, ex.Message, SessionId);
                AppendAssistant($"助手暂不可用：{ex.Message}", reqId, hash, null, null);
                return null;
            }
        }
        ChatFaultLog.Write(_agentDir, reqId, "router", "route-retry", "InvalidChatRouteException",
            $"{lastError}（attempts=2）", SessionId);
        AppendAssistant(ChatRouter.FailClosedText, reqId, hash, null, null);
        return null;
    }

    /// <summary>H-3：历史 token 超阈值时把更早消息交 LLM 摘要（禁调工具），写 compacted 记录。</summary>
    private async Task MaybeCompactAsync(ILlmClient client, ProviderProfile profile, string reqId, CancellationToken ct)
    {
        var history = ChatHistory.Build(_records);
        int tokens = history.Sum(m => ChatTokens.Estimate(m.Content));
        if (tokens <= CompactionThresholdTokens) return;

        int keepFrom = history.Count;   // 默认不保留原文（全部进摘要）
        int budget = 0;
        for (int i = history.Count - 1; i >= 0; i--)
        {
            int t = ChatTokens.Estimate(history[i].Content);
            if (budget + t > CompactionKeepTokens) break;
            budget += t;
            keepFrom = i;
        }
        if (keepFrom <= 0) return;      // 没有可压缩的早段

        var prompt = history.Take(keepFrom).ToList();
        prompt.Add(new ChatMessage("user", "请把以上对话压缩成给下一个模型的交接摘要。不许调用任何工具，只输出摘要文本。"));
        try
        {
            ChatResponse r = await client.ChatAsync(new ChatRequest(prompt, profile.Limits.MaxTokensPerCall), ct);
            AppendRecord(new ChatRecord(DateTimeOffset.Now.ToString("O"), ChatRecordKinds.Compacted,
                r.Content, reqId, _session.ComputeHash(), Shadowed: keepFrom));
        }
        catch (Exception ex) when (ex is LlmException or JsonException)
        {
            ChatFaultLog.Write(_agentDir, reqId, "llm", "compact", ex.GetType().Name, ex.Message, SessionId);
        }
    }

    private async Task<(string Text, string? TxId)> DispatchAsync(ChatRoute route, string reqId, string hash, string text, CancellationToken ct)
    {
        switch (route.Kind)
        {
            case ChatRouteKind.Query:
            {
                var client = ResolveLlm().Client;
                var svc = new ChatQueryService(_session, _projectDir, _skillDirs, client);
                var outcome = await svc.ExecuteAsync(route, ct);
                ct.ThrowIfCancellationRequested();   // H-4：查询取消被 T5 吞成普通返回，此处补查落 turn_cancelled
                return (outcome.Text, null);
            }
            case ChatRouteKind.Draw:
            {
                if (_planPreview is null) return ("计划预览未装配（PlanPreview 不可用）。", null);
                _planPreview.Intent = route.Intent ?? text;
                await _planPreview.GenerateAsync();
                ct.ThrowIfCancellationRequested();   // H-4：Cancel() → PlanPreview.Cancel() → 视为取消该轮
                string reply = _planPreview.Status switch
                {
                    "Executed" => $"已执行计划（tx {_planPreview.LastTxId}）。",
                    "RejectedByHuman" => "已拒绝计划，未写图。",
                    "BlockedEgress" => "首次云端出境未确认，已阻止。",
                    _ => $"计划未执行：{_planPreview.Status} {_planPreview.ErrorMessage}",
                };
                return (reply, _planPreview.LastTxId);
            }
            case ChatRouteKind.Admin:
            {
                if (AdminExecutor is null) return ("权限动作未装配执行器。", null);
                try { return (await AdminExecutor(route), null); }
                catch (Exception ex) { return ($"执行失败：{ex.Message}", null); }
            }
            case ChatRouteKind.Ask:
                return (route.Question ?? "", null);
            default:
                return (ChatRouter.HelpText, null);
        }
    }

    private void AppendUser(string text, string reqId, string hash) =>
        AppendRecord(new ChatRecord(DateTimeOffset.Now.ToString("O"), ChatRecordKinds.UserMessage, text, reqId, hash));

    private void AppendAssistant(string text, string reqId, string hash, string? routeTag, string? txId) =>
        AppendRecord(new ChatRecord(DateTimeOffset.Now.ToString("O"), ChatRecordKinds.AssistantMessage, text, reqId, hash, routeTag, txId));

    /// <summary>事件落盘（重试一次，失败标未留存）+ 同步内存镜像 _records/_rows + chat-turn 审计。
    /// I3（终审修复波）：入口先脱敏——_rows（UI 行）与 _records（LLM 历史镜像）同源脱敏，
    /// 不再只有文件侧干净（Redact 幂等，落盘再过一次无害）。</summary>
    private void AppendRecord(ChatRecord record)
    {
        record = record with { Text = CadAgent.Data.Clauses.ClauseLog.Redact(record.Text) };
        bool persisted = false;
        for (int attempt = 0; attempt < 2 && !persisted; attempt++)
        {
            try { _store.Append(record); persisted = true; }
            catch (Exception ex)
            {
                if (attempt == 1)
                {
                    ChatFaultLog.Write(_agentDir, record.ReqId, "store", "append", ex.GetType().Name, ex.Message, SessionId);
                    ErrorMessage = $"对话落盘失败（本轮未留存）：{ex.Message}";
                }
            }
        }
        var row = RowOf(record);
        if (row is not null) _rows.Add(row);
        if (persisted) _records.Add(record);
        if (record.Kind is ChatRecordKinds.UserMessage or ChatRecordKinds.AssistantMessage)
            AuditTurn(record.ReqId, record.Kind, record.Route, record.TxId);
    }

    private void AuditTurn(string reqId, string kind, string? routeTag, string? txId)
    {
        if (_audit is null || _identity is null) return;
        try
        {
            var op = _identity.Current;
            _audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), SessionId,
                "chat", "chat-turn", SessionId,
                JsonSerializer.Serialize(new { reqId, kind, route = routeTag, txId }),
                "", "", "", ""));
        }
        catch (Exception ex)
        {
            ChatFaultLog.Write(_agentDir, reqId, "executor", "audit", ex.GetType().Name, ex.Message, SessionId);
        }
    }
}
