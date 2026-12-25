using CadAgent.Core;
using CadAgent.Core.Chat;
using CadAgent.Data;
using CadAgent.Data.Chat;
using CadAgent.Data.Tests;
using CadAgent.View.ViewModels;

namespace CadAgent.View.Tests;

public class ChatViewModelTests
{
    private sealed class FixedIdentity : IIdentityProvider
    {
        public FixedIdentity(OperatorIdentity id) => Current = id;
        public OperatorIdentity Current { get; }
    }

    private sealed class ScriptedLlm : ILlmClient
    {
        private readonly string _content;
        private int _calls;
        public ScriptedLlm(string content) => _content = content;
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            _calls++;
            string body = _calls == 1 ? _content : """{"verdict":"ok"}""";
            return Task.FromResult(new ChatResponse(body, new TokenUsage(1, 1), "fake"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });
    }

    private static ProviderProfile LocalProfile => new(
        "local", "http://localhost:11434/v1", "fake-model",
        VisionCapable: false, DataPolicy.LocalOnly, new ProfileLimits());

    private sealed class Fixture : IDisposable
    {
        public string ProjectDir { get; }
        public string DxfPath { get; }
        public DrawingSession Session { get; }
        public SqliteAuditStore Audit { get; }
        public string AgentDir => Path.Combine(ProjectDir, ".cadagent");
        public FixedIdentity Identity { get; } = new(new OperatorIdentity("tester", Role.Draw));

        public Fixture()
        {
            ProjectDir = Path.Combine(Path.GetTempPath(), "cadagent-chatvm-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(AgentDir);
            DxfPath = DxfFixture.CreateTempDxf(doc =>
            {
                doc.Entities.Add(new ACadSharp.Entities.Line
                {
                    StartPoint = new CSMath.XYZ(0, 0, 0),
                    EndPoint = new CSMath.XYZ(10, 0, 0),
                });
            });
            Session = DrawingSession.Load(DxfPath);
            Audit = new SqliteAuditStore(Path.Combine(AgentDir, "audit.db"));
        }

        public ChatViewModel MakeVm(PlanPreviewViewModel? planPreview = null, ILlmClient? client = null,
            ProviderProfile? profile = null, Func<ChatRoute, Task<string>>? admin = null) =>
            new(Session, ProjectDir, Array.Empty<string>(), Audit, Identity, planPreview, client, profile, admin);

        public void Dispose()
        {
            Audit.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(DxfPath);
            if (Directory.Exists(ProjectDir)) Directory.Delete(ProjectDir, true);
        }
    }

    [Fact]
    public async Task SlashRooms_NoLlm_UsesQueryService_AndPersists()
    {
        using var f = new Fixture();
        var vm = f.MakeVm();
        await vm.SendAsync("/rooms");
        Assert.Equal(2, vm.Messages.Count);
        Assert.Equal("assistant", vm.Messages[^1].Role);
        Assert.False(string.IsNullOrWhiteSpace(vm.Messages[^1].Text));
        Assert.Contains("query:rooms", vm.Messages[^1].Route ?? "");
        var store = new ChatSessionStore(f.AgentDir, vm.SessionId);
        var (records, bad) = store.Load();
        Assert.Equal(0, bad);
        Assert.Equal(2, records.Count);
        Assert.Equal(records[0].ReqId, records[1].ReqId);
    }

    [Fact]
    public async Task FreeText_NoLlm_RepliesNoLlmGuidance()
    {
        using var f = new Fixture();
        var vm = f.MakeVm();
        await vm.SendAsync("给一层商铺布灯，间距3米");
        Assert.Equal(ChatRouter.NoLlmText, vm.Messages[^1].Text);
    }

    [Fact]
    public async Task FreeText_InvalidRoute_FailClosed_AndFaultLogged()
    {
        using var f = new Fixture();
        var vm = f.MakeVm(client: new ScriptedLlm("我这也不会输出JSON啊"), profile: LocalProfile);
        await vm.SendAsync("随便说点什么");
        Assert.Equal(ChatRouter.FailClosedText, vm.Messages[^1].Text);
        string faults = File.ReadAllText(ChatFaultLog.PathFor(f.AgentDir));
        Assert.Contains("\"component\":\"router\"", faults);
    }

    [Fact]
    public async Task FreeText_Draw_RoutesThroughPlanPreview_RecordsTxId()
    {
        using var f = new Fixture();
        var gate = new SemaphoreSlim(1, 1);
        var planVm = new PlanPreviewViewModel(f.Session, f.ProjectDir, f.Audit, f.Identity, new RoleChecker(), gate,
            new ScriptedLlm("""{"steps":[{"kind":"add-line","params":{"x1":0,"y1":5,"x2":10,"y2":5}}]}"""), LocalProfile);
        planVm.PreviewReady += () => planVm.ConfirmPlan(true);   // 自动确认响应预览
        var vm = f.MakeVm(planVm, new ScriptedLlm("""{"route":"draw","intent":"在 y=5 加一条线"}"""), LocalProfile);
        await vm.SendAsync("在 y=5 加一条线");
        Assert.Equal("Executed", planVm.Status);
        Assert.Contains("已执行", vm.Messages[^1].Text);
        Assert.Equal(planVm.LastTxId, vm.Messages[^1].TxId);
        Assert.Equal("draw:plan", vm.Messages[^1].Route);

        // I-3（spec §2.4/§6.1）：tx_id 三处同 id 对账——内存行已有断言，此处补
        // ①会话 jsonl 落盘 assistant 记录 TxId；②chat-turn 审计 payload txId。
        var (records, _) = new ChatSessionStore(f.AgentDir, vm.SessionId).Load();
        ChatRecord assistantRec = records.Single(r => r.Kind == ChatRecordKinds.AssistantMessage);
        Assert.Equal(planVm.LastTxId, assistantRec.TxId);
        Assert.Equal("draw:plan", assistantRec.Route);
        var turnDocs = f.Audit.ReadAll()
            .Where(r => r.Entry.Kind == "chat-turn")
            .Select(r => System.Text.Json.JsonDocument.Parse(r.Entry.ParamsJson))
            .ToList();
        try
        {
            var assistantTurn = Assert.Single(turnDocs,
                d => d.RootElement.GetProperty("kind").GetString() == ChatRecordKinds.AssistantMessage);
            Assert.Equal(planVm.LastTxId, assistantTurn.RootElement.GetProperty("txId").GetString());
        }
        finally
        {
            foreach (var d in turnDocs) d.Dispose();
        }
        // 审计侧 tx-start 快照目录名即 tx_id（StepEngine GUID 事务号）——同一 tx_id 可对账
        Assert.Contains(f.Audit.ReadAll(),
            r => r.Entry.Kind == "tx-start"
                && Path.GetFileName(Path.GetDirectoryName(r.Entry.SnapshotRef)) == planVm.LastTxId);
    }

    [Fact]
    public async Task FreeText_Ask_ShowsQuestion()
    {
        using var f = new Fixture();
        var vm = f.MakeVm(client: new ScriptedLlm("""{"route":"ask","question":"哪几间房？"}"""), profile: LocalProfile);
        await vm.SendAsync("帮我布灯");
        Assert.Equal("哪几间房？", vm.Messages[^1].Text);
    }

    [Fact]
    public async Task RouteRequest_SecondTurn_IncludesPriorUserAndAssistant_WithSystemFirst()
    {
        // I-1（spec §3/§6.1“指代补全带历史”）：第二轮路由请求必须带上一轮 user+assistant
        // 历史（system prompt 在首）。判别力：删 ChatViewModel.RouteAsync 的
        // `msgs.AddRange(history)` 后第二轮请求只剩 system → 本测试必红。
        using var f = new Fixture();
        var capture = new CapturingLlm();
        var vm = f.MakeVm(client: capture, profile: LocalProfile);
        await vm.SendAsync("第一问");
        await vm.SendAsync("第二问");

        Assert.Equal(2, capture.Requests.Count);
        List<ChatMessage> second = capture.Requests[1].ToList();
        Assert.Equal("system", second[0].Role); // system prompt 恒在首
        int iPriorUser = second.FindIndex(m => m.Role == "user" && m.Content == "第一问");
        int iPriorAssistant = second.FindIndex(m => m.Role == "assistant" && m.Content == "继续");
        int iCurrent = second.FindIndex(m => m.Role == "user" && m.Content == "第二问");
        Assert.True(iPriorUser > 0, "第二轮路由请求缺上一轮 user 消息");
        Assert.True(iPriorAssistant > iPriorUser, "第二轮路由请求缺上一轮 assistant 消息或顺序错");
        Assert.True(iCurrent > iPriorAssistant, "本轮 user 消息须在历史之后");
    }

    [Fact]
    public async Task RouteRequest_AfterLoadSession_IncludesLoadedHistory()
    {
        // I-1 续聊路径：LoadSession 读回的旧历史也必须喂给路由模型（指代补全不带历史则
        // “东边那几间也布”接不上）。判别力：删 `msgs.AddRange(history)` 或 LoadSession 的
        // `_records.AddRange(records)` → 请求缺旧历史 → 红。
        using var f = new Fixture();
        var store = new ChatSessionStore(f.AgentDir, "20261224-100000-aaaaaa");
        store.Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "旧问题", "r-old", f.Session.ComputeHash()));
        store.Append(new ChatRecord("t", ChatRecordKinds.AssistantMessage, "旧回答", "r-old", f.Session.ComputeHash()));
        var capture = new CapturingLlm();
        var vm = f.MakeVm(client: capture, profile: LocalProfile);
        vm.LoadSession("20261224-100000-aaaaaa");
        await vm.SendAsync("接着问");

        Assert.Equal(2, vm.Messages.Count(m => m.Role == "user")); // 旧 user + 新 user 行都在
        List<ChatMessage> req = Assert.Single(capture.Requests).ToList();
        Assert.Equal("system", req[0].Role);
        int iOldUser = req.FindIndex(m => m.Role == "user" && m.Content == "旧问题");
        int iOldAssistant = req.FindIndex(m => m.Role == "assistant" && m.Content == "旧回答");
        int iNew = req.FindIndex(m => m.Role == "user" && m.Content == "接着问");
        Assert.True(iOldUser > 0, "续聊路由请求缺载入的旧 user 历史");
        Assert.True(iOldAssistant > iOldUser, "续聊路由请求缺载入的旧 assistant 历史");
        Assert.True(iNew > iOldAssistant, "新 user 消息须在载入历史之后");
    }

    [Fact]
    public async Task FreeText_Admin_InvokesExecutor()
    {
        using var f = new Fixture();
        var vm = f.MakeVm(
            client: new ScriptedLlm("""{"route":"admin","capability":"export","params":{}}"""),
            profile: LocalProfile,
            admin: r => Task.FromResult($"done {r.Capability}"));
        await vm.SendAsync("导出报告");
        Assert.Contains("done export", vm.Messages[^1].Text);
    }

    [Fact]
    public async Task RouteInvalid_RetriedOnce_ThenSuccess()
    {
        // H-1：第一次输出非法 JSON → 错误回给模型再试 1 次 → 成功
        using var f = new Fixture();
        var llm = new SequencedLlm(new[]
        {
            "不是JSON",
            """{"route":"ask","question":"哪几间房？"}""",
        });
        var vm = f.MakeVm(client: llm, profile: LocalProfile);
        await vm.SendAsync("帮我布灯");
        Assert.Equal("哪几间房？", vm.Messages[^1].Text);
        Assert.Equal(2, llm.Calls); // T7 补强：纠错 1 次 + 首次 = 恰好 2 次（不许多打）
    }

    [Fact]
    public async Task RouteInvalid_TwiceFails_FailClosed_AndRetryLogged()
    {
        using var f = new Fixture();
        var llm = new SequencedLlm(new[] { "垃圾1", "垃圾2" });
        var vm = f.MakeVm(client: llm, profile: LocalProfile);
        await vm.SendAsync("帮我布灯");
        Assert.Equal(ChatRouter.FailClosedText, vm.Messages[^1].Text);
        Assert.Contains("route-retry", File.ReadAllText(ChatFaultLog.PathFor(f.AgentDir)));
        Assert.Equal(2, llm.Calls); // T7 补强：同轮最多 2 次——fail-closed 后不得再打 LLM
    }

    [Fact]
    public async Task Route_LlmException_NotRetried_RepliesUnavailable_AndFaultLogged()
    {
        // I-2（spec §5.1/§7.1）：归类 LLM 超时/报错（LlmException）→ 不重试（Calls==1）、
        // 助手行“助手暂不可用：{msg}”、故障日志 component=llm/op=route、无 route-retry。
        // 判别力：删 catch(LlmException) → 异常抛出无助手行；改成同样重试 → Calls==2；
        // 漏记故障日志 → faults 断言红。
        using var f = new Fixture();
        var llm = new ThrowingLlm("timeout");
        var vm = f.MakeVm(client: llm, profile: LocalProfile);
        await vm.SendAsync("帮我布灯");

        Assert.Equal(1, llm.Calls); // LlmException 不可重试：恰好 1 次
        Assert.Equal(2, vm.Messages.Count);
        Assert.Equal("assistant", vm.Messages[^1].Role);
        Assert.Contains("助手暂不可用", vm.Messages[^1].Text);
        Assert.Contains("timeout", vm.Messages[^1].Text);

        string faults = File.ReadAllText(ChatFaultLog.PathFor(f.AgentDir));
        Assert.DoesNotContain("route-retry", faults);
        var lines = faults.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var faultDocs = lines.Select(l => System.Text.Json.JsonDocument.Parse(l)).ToList();
        try
        {
            var llmFault = Assert.Single(faultDocs,
                d => d.RootElement.GetProperty("component").GetString() == "llm");
            Assert.Equal("route", llmFault.RootElement.GetProperty("op").GetString());
            Assert.Equal(nameof(LlmException), llmFault.RootElement.GetProperty("error").GetString());
            Assert.Equal("timeout", llmFault.RootElement.GetProperty("detail").GetString());
            // reqId 对账：落盘 user 行与故障日志同 reqId
            var (records, _) = new ChatSessionStore(f.AgentDir, vm.SessionId).Load();
            string rowReqId = records.Single(r => r.Kind == ChatRecordKinds.UserMessage).ReqId;
            Assert.Equal(rowReqId, llmFault.RootElement.GetProperty("reqId").GetString());
        }
        finally
        {
            foreach (var d in faultDocs) d.Dispose();
        }
    }

    [Fact]
    public async Task PersistFailure_ShowsRows_FlagsNotPersisted_AndLogsStoreFault()
    {
        // I-4（spec §5.1/§5.2）：对话落盘失败 → 本轮结果照常呈现在界面但标注“未留存”；
        // 重试一次仍败则提示，不吞对话。故障日志记 component=store, op=append。
        // 注入：把本轮会话 jsonl 目标预建为**目录**（File.AppendAllText 对目录必抛；
        // chat/ 目录本身可写 → faults.jsonl 照常落）。AppendRecord 循环 attempt 0/1：
        // 仅最后一次（attempt==1）写故障+ErrorMessage——若删重试循环或吞异常 → 红。
        using var f = new Fixture();
        var vm = f.MakeVm();
        string sessionPath = Path.Combine(f.AgentDir, "chat", vm.SessionId + ".jsonl");
        Directory.CreateDirectory(sessionPath); // 目标路径被目录占据 → 追加必失败

        await vm.SendAsync("/help");

        // UI 行照常呈现（user + assistant 都进 _rows，不吞对话）
        Assert.Equal(2, vm.Messages.Count);
        Assert.Equal("user", vm.Messages[0].Role);
        Assert.Equal("/help", vm.Messages[0].Text);
        Assert.Equal("assistant", vm.Messages[1].Role);
        Assert.Equal(ChatRouter.HelpText, vm.Messages[1].Text);
        Assert.Contains("未留存", vm.ErrorMessage ?? "");

        // 故障日志：user + assistant 各一条 store/append（每记录有界重试后仅记一次）
        string faultsPath = ChatFaultLog.PathFor(f.AgentDir);
        Assert.True(File.Exists(faultsPath), "落盘失败须写 faults.jsonl（store/append）");
        var faultLines = File.ReadAllLines(faultsPath).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        Assert.Equal(2, faultLines.Count);
        foreach (string line in faultLines)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(line);
            Assert.Equal("store", doc.RootElement.GetProperty("component").GetString());
            Assert.Equal("append", doc.RootElement.GetProperty("op").GetString());
        }
        Assert.True(Directory.Exists(sessionPath)); // 无部分会话文件落盘
    }

    [Fact]
    public async Task Cancel_RecordsTurnCancelled()
    {
        // H-4：在途路由被取消 → turn_cancelled 记录
        using var f = new Fixture();
        var blocking = new BlockingLlm();
        var vm = f.MakeVm(client: blocking, profile: LocalProfile);
        var send = vm.SendAsync("算一下");
        await blocking.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.Cancel();
        await send;
        var (records, _) = new ChatSessionStore(f.AgentDir, vm.SessionId).Load();
        Assert.Contains(records, r => r.Kind == ChatRecordKinds.TurnCancelled);
        Assert.True(blocking.Cancelled);
    }

    [Fact]
    public async Task Cancel_DuringQuery_RecordsTurnCancelled_AndExcludesFromHistory()
    {
        // H-4（修复轮 1）：查询在途取消 → turn_cancelled（同 reqId）+ 界面「已取消该轮」+ 不进后续 LLM 上下文。
        // 判别力：T5 ChatQueryService.ExecuteAsync 把查询中的 OCE 吞成普通返回（不改 T5），
        // 本 fake 路由 LLM 同口径——无视 ct 返回 query:rooms 路由，故 turn_cancelled 只能靠
        // Query 分发返回后的 ct 检查落盘；删掉该检查此测试必红（记录里只有普通轮）。
        using var f = new Fixture();
        var blocking = new BlockingQueryRouteLlm();
        var vm = f.MakeVm(client: blocking, profile: LocalProfile);
        var send = vm.SendAsync("查一下有哪些房间");
        await blocking.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.Cancel();          // 查询轮在途取消
        blocking.Release();   // 放行路由返回（fake 无视 ct，模拟 T5 吞掉 OCE）
        await send;

        var (records, _) = new ChatSessionStore(f.AgentDir, vm.SessionId).Load();
        string reqId = records.Single(r => r.Kind == ChatRecordKinds.UserMessage).ReqId;
        Assert.Contains(records, r => r.Kind == ChatRecordKinds.TurnCancelled && r.ReqId == reqId);
        Assert.DoesNotContain(records, r => r.Kind == ChatRecordKinds.AssistantMessage);
        Assert.Contains(vm.Messages, m => m.Role == "system" && m.Text == "已取消该轮");
        Assert.Empty(ChatHistory.Build(records));   // 该轮整轮剔除，不进后续 LLM 上下文
    }

    [Fact]
    public async Task Compaction_TriggersOverThreshold_WritesCompactedRecord()
    {
        // H-3：阈值调小 → 第二轮命中压缩，写 compacted 记录（压缩请求被 ClassifierLlm 用“压缩”识别）
        using var f = new Fixture();
        var vm = f.MakeVm(client: new ClassifierLlm(), profile: LocalProfile);
        vm.CompactionThresholdTokens = 5;
        vm.CompactionKeepTokens = 1;
        await vm.SendAsync("第一句很长很长的话");
        await vm.SendAsync("第二句也很长很长的话");
        var (records, _) = new ChatSessionStore(f.AgentDir, vm.SessionId).Load();
        Assert.Contains(records, r => r.Kind == ChatRecordKinds.Compacted);
        // T7 补强①：compacted 记录位于该轮 user_message 之前（顺序钉死——压缩先于本轮落盘）。
        string req2 = records.Last(r => r.Kind == ChatRecordKinds.UserMessage).ReqId;
        int compactedAt = records.ToList().FindIndex(r => r.Kind == ChatRecordKinds.Compacted);
        int user2At = records.ToList().FindIndex(r => r.Kind == ChatRecordKinds.UserMessage && r.ReqId == req2);
        Assert.True(compactedAt < user2At, $"compacted @{compactedAt} 须在该轮 user_message @{user2At} 之前");
    }

    [Fact]
    public async Task Compaction_BelowThreshold_NoCompactedRecord()
    {
        // T7 补强②：阈下不压缩——CompactionThresholdTokens 调大 → 两轮后无 compacted。
        using var f = new Fixture();
        var vm = f.MakeVm(client: new ClassifierLlm(), profile: LocalProfile);
        vm.CompactionThresholdTokens = 1_000_000;
        await vm.SendAsync("第一句很长很长的话");
        await vm.SendAsync("第二句也很长很长的话");
        var (records, _) = new ChatSessionStore(f.AgentDir, vm.SessionId).Load();
        Assert.DoesNotContain(records, r => r.Kind == ChatRecordKinds.Compacted);
    }

    [Fact]
    public async Task Send_SecretText_RedactedInRowsAndHistoryMirror()
    {
        // I3：脱敏镜像一致——UI 行（_rows）与 LLM 历史（_records → ChatHistory.Build）
        // 含明文而文件侧已脱敏的分叉修掉（AppendRecord 入口先 Redact）。Redact 幂等。
        // 判别式②：第二轮路由请求（fake 捕获 request.Messages = system + Build(_records)）
        // 亦不得含明文——内存镜像同源脱敏，而非只文件干净。
        using var f = new Fixture();
        var capture = new CapturingLlm();
        var vm = f.MakeVm(client: capture, profile: LocalProfile);
        await vm.SendAsync("帮我查 sk-secret-abcdef1234567890 的配置");
        await vm.SendAsync("继续查");
        Assert.Contains(vm.Messages, m => m.Role == "user");
        foreach (var row in vm.Messages)
            Assert.DoesNotContain("sk-secret-abcdef1234567890", row.Text);
        Assert.Contains("sk-***", vm.Messages[0].Text); // 脱敏形态落行（非整段吞掉）
        foreach (var msg in capture.SeenMessages)
            Assert.DoesNotContain("sk-secret-abcdef1234567890", msg.Content);
        var (records, _) = new ChatSessionStore(f.AgentDir, vm.SessionId).Load();
        foreach (var m in ChatHistory.Build(records))
            Assert.DoesNotContain("sk-secret-abcdef1234567890", m.Content);
    }

    [Fact]
    public async Task NewSessionAndLoadSession_WhileTurnInFlight_Refused()
    {
        // I5：轮在途 NewSession/LoadSession 无闸 → _store 被换、记录落进别的文件。
        // 现 NewSession/LoadSession 开头 IsBusy return（静默拒）：会话不切换、无记录错位。
        using var f = new Fixture();
        var blocking = new BlockingLlm();
        var vm = f.MakeVm(client: blocking, profile: LocalProfile);
        string original = vm.SessionId;
        var send = vm.SendAsync("算一下");
        await blocking.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.IsBusy);

        vm.NewSession();
        Assert.Equal(original, vm.SessionId); // 会话不切换
        Assert.NotEmpty(vm.Messages);          // 在途 user 行不被清

        vm.LoadSession("20261224-100000-aaaaaa");
        Assert.Equal(original, vm.SessionId); // 会话不切换

        vm.Cancel();
        await send;
        // 无记录错位：本轮记录（含收尾 turn_cancelled）全部落回原会话文件，
        // 目标会话文件不存在——无闸时 _store 被换，收尾记录会落进 aaaaaa.jsonl（判别式）。
        var (records, _) = new ChatSessionStore(f.AgentDir, original).Load();
        Assert.Contains(records, r => r.Kind == ChatRecordKinds.UserMessage);
        Assert.Contains(records, r => r.Kind == ChatRecordKinds.TurnCancelled);
        Assert.False(File.Exists(Path.Combine(f.AgentDir, "chat", "20261224-100000-aaaaaa.jsonl")));
    }

    [Fact]
    public async Task FailClosed_Round_ReqIdConsistent_AcrossRowsFaultsAudit()
    {
        // I6：reqId 三处串查（spec §5.2/§6.1）——对话行 reqId == faults.jsonl reqId
        // == chat-turn 审计 payload reqId，同 id 可串查。走 fail-closed 轮（fake LLM 返回垃圾）。
        using var f = new Fixture();
        var vm = f.MakeVm(client: new SequencedLlm(new[] { "垃圾1", "垃圾2" }), profile: LocalProfile);
        await vm.SendAsync("随便说点什么");

        // ① 对话行（落盘记录）
        var (records, _) = new ChatSessionStore(f.AgentDir, vm.SessionId).Load();
        string rowReqId = records.Single(r => r.Kind == ChatRecordKinds.UserMessage).ReqId;
        Assert.NotEmpty(rowReqId);
        Assert.All(records, r => Assert.Equal(rowReqId, r.ReqId));

        // ② faults.jsonl
        string faults = File.ReadAllText(ChatFaultLog.PathFor(f.AgentDir));
        using var faultDoc = System.Text.Json.JsonDocument.Parse(
            faults.Split('\n', StringSplitOptions.RemoveEmptyEntries).Single());
        Assert.Equal(rowReqId, faultDoc.RootElement.GetProperty("reqId").GetString());

        // ③ chat-turn 审计 payload
        var turns = f.Audit.ReadAll().Where(r => r.Entry.Kind == "chat-turn").ToList();
        Assert.NotEmpty(turns);
        foreach (var t in turns)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(t.Entry.ParamsJson);
            Assert.Equal(rowReqId, doc.RootElement.GetProperty("reqId").GetString());
        }
    }

    [Fact]
    public void LoadSession_IncompleteTurn_AppendsTurnCancelled_AndDiscloses()
    {
        // H-2：悬空轮（只有 user_message 无回复）→ LoadSession 补写 turn_cancelled + 披露
        using var f = new Fixture();
        var store = new ChatSessionStore(f.AgentDir, "20261224-100000-aaaaaa");
        store.Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "旧需求", "r1", "h"));
        var vm = f.MakeVm();
        vm.LoadSession("20261224-100000-aaaaaa");
        var (records, _) = store.Load();
        Assert.Contains(records, r => r.Kind == ChatRecordKinds.TurnCancelled && r.ReqId == "r1");
        Assert.Contains("上一轮未完成", vm.ErrorMessage ?? "");
    }

    [Fact]
    public void LoadSession_StaleFlag_And_BadLineReport()
    {
        using var f = new Fixture();
        var store = new ChatSessionStore(f.AgentDir, "20261224-100000-aaaaaa");
        store.Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "旧需求", "r1", "old-hash"));
        store.Append(new ChatRecord("t", ChatRecordKinds.AssistantMessage, "旧回复", "r1", "old-hash"));
        var vm = f.MakeVm();
        vm.LoadSession("20261224-100000-aaaaaa");
        Assert.True(vm.IsStale);
        Assert.Contains("图纸已变化", vm.StaleNotice ?? "");
        Assert.Equal(2, vm.Messages.Count);

        var fresh = new ChatSessionStore(f.AgentDir, "20261224-100001-bbbbbb");
        fresh.Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "新需求", "r2", f.Session.ComputeHash()));
        fresh.Append(new ChatRecord("t", ChatRecordKinds.AssistantMessage, "新回复", "r2", f.Session.ComputeHash()));
        File.AppendAllText(fresh.FilePath, "garbage-line\n");
        vm.LoadSession("20261224-100001-bbbbbb");
        Assert.False(vm.IsStale);
        Assert.Contains("1 行", vm.ErrorMessage ?? "");
    }

    [Fact]
    public void NewSession_ClearsMessages_AndStale()
    {
        using var f = new Fixture();
        var vm = f.MakeVm();
        vm.LoadSession("20261224-100000-aaaaaa"); // 不存在 → 空
        vm.NewSession();
        Assert.Empty(vm.Messages);
        Assert.False(vm.IsStale);
    }

    private sealed class SequencedLlm : ILlmClient
    {
        private readonly string[] _responses;
        private int _i;
        public SequencedLlm(string[] responses) => _responses = responses;
        /// <summary>T7 补强：调用计数（钉「同轮最多 2 次」上限）。</summary>
        public int Calls => _i;
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            string s = _responses[Math.Min(_i++, _responses.Length - 1)];
            return Task.FromResult(new ChatResponse(s, new TokenUsage(1, 1), "fake"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });
    }

    private sealed class BlockingLlm : ILlmClient
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool Cancelled { get; private set; }
        public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            Entered.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { Cancelled = true; throw; }
            return new ChatResponse("", new TokenUsage(0, 0), "fake");
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });
    }

    /// <summary>
    /// 查询在途取消用：路由调用挂起到 Release()，返回 query:rooms 路由且**无视 ct**——
    /// 模拟 T5 ChatQueryService.ExecuteAsync 把 OperationCanceledException 吞成普通返回的既有行为
    /// （取消兑现不了，只能靠 ChatViewModel 在查询返回后的 ct 检查落 turn_cancelled）。
    /// </summary>
    private sealed class BlockingQueryRouteLlm : ILlmClient
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public void Release() => _release.TrySetResult();
        public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            Entered.TrySetResult();
            await _release.Task;   // 故意不接 ct：取消不在此处兑现（T5 同口径）
            return new ChatResponse("""{"route":"query","capability":"rooms","terms":[]}""",
                new TokenUsage(1, 1), "fake");
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });
    }

    /// <summary>按最后一条消息是否含“压缩”区分：压缩请求回摘要；路由请求回 ask 路由。</summary>
    private sealed class ClassifierLlm : ILlmClient
    {
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            string last = request.Messages[^1].Content;
            string body = last.Contains("压缩")
                ? "SUMMARY 摘要"
                : """{"route":"ask","question":"继续"}""";
            return Task.FromResult(new ChatResponse(body, new TokenUsage(1, 1), "fake"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });
    }

    /// <summary>捕获全部入站消息（I3 判别式②：LLM 历史镜像不得含明文）；路由一律回 ask。
    /// Requests 按次保存（I-1：逐轮路由请求含历史断言）。</summary>
    private sealed class CapturingLlm : ILlmClient
    {
        public List<ChatMessage> SeenMessages { get; } = new();
        public List<IReadOnlyList<ChatMessage>> Requests { get; } = new();
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            Requests.Add(request.Messages.ToList());
            SeenMessages.AddRange(request.Messages);
            return Task.FromResult(new ChatResponse(
                """{"route":"ask","question":"继续"}""", new TokenUsage(1, 1), "fake"));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });
    }

    /// <summary>路由调用即抛 LlmException（I-2：不重试/助手暂不可用/faults llm/route）。</summary>
    private sealed class ThrowingLlm : ILlmClient
    {
        private readonly string _message;
        public ThrowingLlm(string message) => _message = message;
        public int Calls { get; private set; }
        public Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromException<ChatResponse>(new LlmException(_message));
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default)
            => Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });
    }
}
