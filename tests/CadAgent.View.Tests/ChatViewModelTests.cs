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
        var vm = f.MakeVm(client: new SequencedLlm(new[]
        {
            "不是JSON",
            """{"route":"ask","question":"哪几间房？"}""",
        }), profile: LocalProfile);
        await vm.SendAsync("帮我布灯");
        Assert.Equal("哪几间房？", vm.Messages[^1].Text);
    }

    [Fact]
    public async Task RouteInvalid_TwiceFails_FailClosed_AndRetryLogged()
    {
        using var f = new Fixture();
        var vm = f.MakeVm(client: new SequencedLlm(new[] { "垃圾1", "垃圾2" }), profile: LocalProfile);
        await vm.SendAsync("帮我布灯");
        Assert.Equal(ChatRouter.FailClosedText, vm.Messages[^1].Text);
        Assert.Contains("route-retry", File.ReadAllText(ChatFaultLog.PathFor(f.AgentDir)));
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
}
