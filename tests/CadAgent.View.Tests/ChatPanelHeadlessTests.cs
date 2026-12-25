using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CadAgent.Core;
using CadAgent.Data.Chat;
using CadAgent.Data.Tests;
using CadAgent.View.Controls;
using CadAgent.View.ViewModels;
using System.Reflection;
using Point = Avalonia.Point;

namespace CadAgent.View.Tests;

/// <summary>
/// chat-dialog T8 headless coverage ([AvaloniaFact])：对话 Tab（吸收计划页）+ 设置 Tab。
/// Tabs：7 tab 布局（对话 index 3 / 设置 index 6）+ 对话/发到对话控件就位；
/// Send：斜杠命令无 LLM 也走查询分发（ChatQueryService 确定性执行段），
/// 消息流 user/assistant 各一行落盘；设置：LLM 保存后列表刷新 + key 掩码
/// （PasswordChar + 状态行三态不回显明文）。
/// 夹具与 MainWindowHeadlessTests 同口径（临时 DXF + 临时项目目录）；
/// 默认身份（WindowsIdentityProvider）下 chat-turn 审计会惰性建 audit.db，
/// 删项目目录前须 ClearAllPools（Windows 文件句柄惯例）。
/// </summary>
public class ChatPanelHeadlessTests
{
    private static (MainWindow Window, string Path, string ProjectDir) ShowWindow()
    {
        string path = DxfFixture.CreateTempDxf(_ => { });
        string projectDir = Path.Combine(Path.GetTempPath(), "cadagent-chatui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(projectDir);
        var vm = new MainViewModel(path, projectDir);
        Assert.Null(vm.ErrorMessage);
        var window = new MainWindow(vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, path, projectDir);
    }

    private static void Cleanup(MainWindow window, string path, string projectDir)
    {
        window.Close();
        // chat-turn 审计惰性建库后 SQLite 池持文件句柄，Windows 下删目录前须清池。
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(path);
        if (Directory.Exists(projectDir)) Directory.Delete(projectDir, true);
    }

    /// <summary>本地 profile（DataPolicy.LocalOnly + localhost 端点；镜像 MainWindowHeadlessTests.LocalProfile）。</summary>
    private static ProviderProfile LocalProfile() => new(
        "local", "http://localhost:11434/v1", "fake-model",
        VisionCapable: false, DataPolicy.LocalOnly, new ProfileLimits());

    /// <summary>阻塞路由 LLM（镜像 ChatViewModelTests.BlockingLlm）：调用即挂起至 ct 取消。</summary>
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
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });
    }

    [AvaloniaFact]
    public void Tabs_ContainChatAndSettings()
    {
        (MainWindow window, string path, string projectDir) = ShowWindow();
        try
        {
            window.LeftTabs!.SelectedIndex = 3;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("对话", ((TabItem)window.LeftTabs.Items[3]!).Header);
            Assert.Equal("设置", ((TabItem)window.LeftTabs.Items[6]!).Header);
            Assert.NotNull(window.ChatInput);
            Assert.NotNull(window.ChatSendButton);
            Assert.NotNull(window.ChatMessagesList);
            Assert.NotNull(window.SendToChatButton);
            Assert.NotNull(window.ChatCancelButton); // T8 修复轮 1：取消入口控件就位
            Assert.NotNull(window.ChatStaleBanner);
            Assert.NotNull(window.ChatSessionSelector);
        }
        finally { Cleanup(window, path, projectDir); }
    }

    [AvaloniaFact]
    public void LegacyPlanTabAndEntries_Removed()
    {
        // I-8③（spec §6.1“对话 Tab 吸收计划页后旧入口归零”）：Tab 头里没有“计划”，
        // 原计划页控件字段 PlanIntentInput/GeneratePlanButton/FillIntentButton 已删，
        // 视觉树里也没有旧入口按钮文案（“生成计划”/“从问题填充”）。
        (MainWindow window, string path, string projectDir) = ShowWindow();
        try
        {
            var headers = window.LeftTabs!.Items.OfType<TabItem>()
                .Select(t => t.Header as string).ToList();
            Assert.Contains("对话", headers);
            Assert.DoesNotContain("计划", headers); // 旧「计划」页已下线
            var flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (string name in new[] { "PlanIntentInput", "GeneratePlanButton", "FillIntentButton" })
            {
                Assert.Null(typeof(MainWindow).GetProperty(name, flags));
                Assert.Null(typeof(MainWindow).GetField(name, flags));
                Assert.Null(typeof(MainWindow).GetField($"<{name}>k__BackingField", flags));
            }
            window.LeftTabs.SelectedIndex = 3;
            Dispatcher.UIThread.RunJobs();
            var buttonLabels = window.GetVisualDescendants().OfType<Button>()
                .Select(b => b.Content as string).ToList();
            Assert.DoesNotContain("生成计划", buttonLabels);
            Assert.DoesNotContain("从问题填充", buttonLabels);
        }
        finally { Cleanup(window, path, projectDir); }
    }

    /// <summary>I-8①：预置旧会话文件 → 下拉选中 → 消息行按历史铺进视觉树（续聊铺历史）。</summary>
    [AvaloniaFact]
    public void ChatSessionSelector_SelectExisting_RendersHistoryRows()
    {
        string path = DxfFixture.CreateTempDxf(_ => { });
        string projectDir = Path.Combine(Path.GetTempPath(), "cadagent-chatui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(projectDir);
        const string oldId = "20261224-100000-aaaaaa";
        var store = new ChatSessionStore(Path.Combine(projectDir, ".cadagent"), oldId);
        store.Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "旧需求", "r-old", "old-hash"));
        store.Append(new ChatRecord("t", ChatRecordKinds.AssistantMessage, "旧回复", "r-old", "old-hash"));
        var vm = new MainViewModel(path, projectDir);
        Assert.Null(vm.ErrorMessage);
        var window = new MainWindow(vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            window.LeftTabs!.SelectedIndex = 3;
            Dispatcher.UIThread.RunJobs();
            // 构造尾 RefreshChatSessionList 已列出历史会话（新→旧）。
            var listed = window.ChatSessionSelector!.ItemsSource!.Cast<string>().ToList();
            Assert.Contains(oldId, listed);

            window.ChatSessionSelector.SelectedItem = oldId; // 选中即 OnChatSessionSelected → LoadSession
            Dispatcher.UIThread.RunJobs();

            Assert.Equal(oldId, window.Chat!.SessionId);
            Assert.Equal(2, window.Chat.Messages.Count);
            // 视觉树真实渲染历史行（ItemTemplate “你：/助手：” 前缀）
            var texts = window.GetVisualDescendants().OfType<TextBlock>()
                .Select(t => t.Text ?? "").ToList();
            Assert.Contains(texts, t => t == "你：旧需求");
            Assert.Contains(texts, t => t == "助手：旧回复");
        }
        finally { Cleanup(window, path, projectDir); }
    }

    /// <summary>I-8②：ChatStaleBanner.IsVisible 接线——哈希不一致夹具可见，一致夹具隐藏。</summary>
    [AvaloniaFact]
    public void ChatStaleBanner_VisibleOnlyWhenHashMismatch()
    {
        string path = DxfFixture.CreateTempDxf(_ => { });
        string projectDir = Path.Combine(Path.GetTempPath(), "cadagent-chatui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(projectDir);
        var vm = new MainViewModel(path, projectDir);
        Assert.Null(vm.ErrorMessage);
        string currentHash = vm.Session.ComputeHash();
        string agentDir = Path.Combine(projectDir, ".cadagent");
        const string staleId = "20261224-100000-aaaaaa";
        const string freshId = "20261224-100001-bbbbbb";
        var staleStore = new ChatSessionStore(agentDir, staleId);
        staleStore.Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "旧需求", "r-old", "old-hash"));
        staleStore.Append(new ChatRecord("t", ChatRecordKinds.AssistantMessage, "旧回复", "r-old", "old-hash"));
        var freshStore = new ChatSessionStore(agentDir, freshId);
        freshStore.Append(new ChatRecord("t", ChatRecordKinds.UserMessage, "新需求", "r-new", currentHash));
        freshStore.Append(new ChatRecord("t", ChatRecordKinds.AssistantMessage, "新回复", "r-new", currentHash));
        var window = new MainWindow(vm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            window.LeftTabs!.SelectedIndex = 3;
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.ChatStaleBanner!.IsVisible); // 初始无会话：隐藏

            window.ChatSessionSelector!.SelectedItem = staleId; // 哈希不一致 → stale
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.Chat!.IsStale);
            Assert.True(window.ChatStaleBanner.IsVisible);

            window.ChatSessionSelector.SelectedItem = freshId; // 哈希一致 → 正常续聊
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.Chat.IsStale);
            Assert.False(window.ChatStaleBanner.IsVisible);
        }
        finally { Cleanup(window, path, projectDir); }
    }


    [AvaloniaFact]
    public async Task SendSlashRooms_AppendsAssistantMessage()
    {
        // 夹具同 Tabs 测试；点发送 → 消息列表出现助手行（无 LLM 也走斜杠查询）。
        (MainWindow window, string path, string projectDir) = ShowWindow();
        try
        {
            window.LeftTabs!.SelectedIndex = 3;
            Dispatcher.UIThread.RunJobs();
            window.ChatInput!.Text = "/rooms";

            // 发送轮收尾信号：SendAsync finally 触发 MessagesChanged（含落盘/审计）。
            var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Handler()
            {
                if (window.Chat!.Messages.Count >= 2) tcs.TrySetResult();
            }
            window.Chat!.MessagesChanged += Handler;
            try
            {
                window.ChatSendButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await tcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
                Dispatcher.UIThread.RunJobs();
            }
            finally { window.Chat.MessagesChanged -= Handler; }

            Assert.Equal(2, window.Chat.Messages.Count);
            Assert.Equal("user", window.Chat.Messages[0].Role);
            Assert.Equal("/rooms", window.Chat.Messages[0].Text);
            Assert.Equal("assistant", window.Chat.Messages[1].Role);
            Assert.False(string.IsNullOrWhiteSpace(window.Chat.Messages[1].Text));
            Assert.Contains("query:rooms", window.Chat.Messages[1].Route ?? "");
            // 面板同步：ItemsSource 为消息镜像快照（UpdateChatPanel 绑新快照强制刷新——
            // 同引用重绑且无 INotifyCollectionChanged 时 Avalonia 不重建容器，消息面板恒空；
            // 真机验收 2026-12-25 回归，行为口径=内容可见而非引用同一）。
            Assert.NotNull(window.ChatMessagesList!.ItemsSource);
            Assert.Equal(window.Chat.Messages,
                window.ChatMessagesList.ItemsSource!.Cast<ChatMessageRow>());
        }
        finally { Cleanup(window, path, projectDir); }
    }

    [AvaloniaFact]
    public void SettingsTab_SaveLlmProfile_MasksKeyAndRefreshesList()
    {
        // 设置页保存链（不触网）：四框 → SaveLlmProfile（CloudAllowed/无视觉）→
        // 列表刷新 + 状态行三态；key 明文绝不回显（PasswordChar + 状态行只显尾 4）。
        (MainWindow window, string path, string projectDir) = ShowWindow();
        string? savedEnv = Environment.GetEnvironmentVariable("CADAGENT_LLM_API_KEY");
        Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", null); // KeyStatus env 优先，清场保确定性
        try
        {
            window.LeftTabs!.SelectedIndex = 6;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal('•', window.SettingsLlmKey!.PasswordChar);
            Assert.Equal('•', window.SettingsEmbedKey!.PasswordChar);
            Assert.Equal('•', window.SettingsMineruToken!.PasswordChar);

            window.SettingsLlmName!.Text = "p1";
            window.SettingsLlmEndpoint!.Text = "http://localhost:11434/v1";
            window.SettingsLlmModel!.Text = "m1";
            window.SettingsLlmKey!.Text = "sk-secret-9876";
            window.SettingsLlmSaveButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.Single(window.Settings!.LlmProfiles);
            Assert.Equal("p1", window.Settings.LlmProfiles[0].Name);
            Assert.Same(window.Settings.LlmProfiles, window.SettingsLlmList!.ItemsSource);
            Assert.Contains("尾 9876", window.SettingsLlmStatus!.Text);
            Assert.DoesNotContain("sk-secret-9876", window.SettingsLlmStatus.Text); // 明文不回显
        }
        finally
        {
            Environment.SetEnvironmentVariable("CADAGENT_LLM_API_KEY", savedEnv);
            Cleanup(window, path, projectDir);
        }
    }

    [AvaloniaFact]
    public async Task Send_ThenCancel_TurnCancelled_AndDiscloses()
    {
        // T8 修复轮 1（发现 2）：取消按钮接 H-4 用户取消入口——发送中点取消 →
        // turn_cancelled 记录 +「已取消该轮」行（断言面镜像 ChatViewModelTests.
        // Cancel_RecordsTurnCancelled，在 headless 层走 UI 点击链）。
        // 可用性口径：无在途轮禁用 / 轮在途启用 / 轮结束恢复禁用。
        string path = DxfFixture.CreateTempDxf(_ => { });
        string projectDir = Path.Combine(Path.GetTempPath(), "cadagent-chatui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(projectDir);
        var vm = new MainViewModel(path, projectDir);
        Assert.Null(vm.ErrorMessage);
        var blocking = new BlockingLlm();
        var chatVm = new ChatViewModel(vm.Session, projectDir, vm.SkillDirs,
            clientOverride: blocking, profileOverride: LocalProfile());
        var window = new MainWindow(vm, chat: chatVm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            window.LeftTabs!.SelectedIndex = 3;
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.ChatCancelButton!.IsEnabled); // 无在途轮：不可用

            window.ChatInput!.Text = "算一下";
            var sendDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Handler()
            {
                if (chatVm.Messages.Count >= 2) sendDone.TrySetResult();
            }
            chatVm.MessagesChanged += Handler;
            try
            {
                window.ChatSendButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await blocking.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
                Dispatcher.UIThread.RunJobs();
                Assert.True(chatVm.IsBusy);
                Assert.True(window.ChatCancelButton.IsEnabled); // 轮在途：取消入口可用
                Assert.False(window.ChatSendButton.IsEnabled);  // 发送同步禁用

                window.ChatCancelButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // → Chat.Cancel()
                await sendDone.Task.WaitAsync(TimeSpan.FromSeconds(15));
                Dispatcher.UIThread.RunJobs();
            }
            finally { chatVm.MessagesChanged -= Handler; }

            // H-4 断言面（镜像 Cancel_RecordsTurnCancelled）：turn_cancelled 落盘 + 界面行。
            var (records, _) = new ChatSessionStore(Path.Combine(projectDir, ".cadagent"), chatVm.SessionId).Load();
            Assert.Contains(records, r => r.Kind == ChatRecordKinds.TurnCancelled);
            Assert.Contains(chatVm.Messages, m => m.Role == "system" && m.Text == "已取消该轮");
            Assert.True(blocking.Cancelled);
            Assert.False(window.ChatCancelButton.IsEnabled); // 轮结束恢复禁用
        }
        finally { Cleanup(window, path, projectDir); }
    }

    [AvaloniaFact]
    public void SettingsTab_SaveInvalidEndpoint_ShowsErrorAndKeepsProfileIntact()
    {
        // C1（终审修复波）：非法 endpoint 点保存 → ProfileValidator 抛 InvalidProfileException——
        // 同步 Click lambda 无 catch 即崩进程。现状态行显示 ex.Message、进程存活（测试走完）、
        // 既有档案未被写坏（Upsert 校验先于 Save，磁盘文件不动）。
        (MainWindow window, string path, string projectDir) = ShowWindow();
        try
        {
            window.LeftTabs!.SelectedIndex = 6;
            Dispatcher.UIThread.RunJobs();
            // 先存一个合法档案 p0（后续断言它不被坏输入写坏）。
            window.SettingsLlmName!.Text = "p0";
            window.SettingsLlmEndpoint!.Text = "http://localhost:11434/v1";
            window.SettingsLlmModel!.Text = "m0";
            window.SettingsLlmSaveButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Single(window.Settings!.LlmProfiles);

            // 非法 endpoint（同名覆盖 + 新名各一次）→ 状态行含错误文本。
            window.SettingsLlmName.Text = "p0";
            window.SettingsLlmEndpoint.Text = "not-a-uri";
            window.SettingsLlmModel.Text = "m1";
            window.SettingsLlmSaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("endpoint", window.SettingsLlmStatus!.Text); // 错误入状态行（不崩进程）
            Assert.Contains("URI", window.SettingsLlmStatus.Text);       // ProfileValidator 原文案

            // 档案未被写坏：p0 仍是原 endpoint/model，且无 p1 落盘。
            var store = CadAgent.Core.LlmConfigStore.Load(
                System.IO.Path.Combine(projectDir, ".cadagent", "llm-profiles.json"));
            var p0 = store.Profiles.Single(p => p.Name == "p0");
            Assert.Equal("http://localhost:11434/v1", p0.Endpoint);
            Assert.Equal("m0", p0.Model);
            Assert.DoesNotContain(store.Profiles, p => p.Name == "p1");

            // SetActive 未存档名同口径（C1 点名 llmUse/embedUse）：状态行报错不崩。
            window.SettingsLlmName.Text = "ghost";
            window.SettingsLlmUseButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("不存在", window.SettingsLlmStatus.Text);
        }
        finally { Cleanup(window, path, projectDir); }
    }

    [AvaloniaFact]
    public void SettingsTab_SaveInvalidEmbedEndpoint_ShowsErrorAndKeepsProfileIntact()
    {
        // C1：嵌入保存同口径——非法 endpoint → embedStatus 报错不崩，既有档案完好。
        (MainWindow window, string path, string projectDir) = ShowWindow();
        try
        {
            window.LeftTabs!.SelectedIndex = 6;
            Dispatcher.UIThread.RunJobs();
            window.SettingsEmbedName!.Text = "e0";
            window.SettingsEmbedEndpoint!.Text = "http://localhost:8080/embed";
            window.SettingsEmbedModel!.Text = "em0";
            window.SettingsEmbedSaveButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            window.SettingsEmbedName.Text = "e0";
            window.SettingsEmbedEndpoint.Text = "not-a-uri";
            window.SettingsEmbedSaveButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("endpoint", window.SettingsEmbedStatus!.Text);

            var store = CadAgent.Core.LlmConfigStore.Load(
                System.IO.Path.Combine(projectDir, ".cadagent", "llm-profiles.json"));
            Assert.Equal("http://localhost:8080/embed", store.EmbeddingProfiles.Single(p => p.Name == "e0").Endpoint);

            window.SettingsEmbedName.Text = "ghost";
            window.SettingsEmbedUseButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("不存在", window.SettingsEmbedStatus.Text);
        }
        finally { Cleanup(window, path, projectDir); }
    }

    [AvaloniaFact]
    public async Task EditTool_DuringInFlightChat_BusyGate_Rejected()
    {
        // I4（终审修复波）：对话轮在途点编辑工具/画布 → 被闸拒（反向 torn-read——查询在途时
        // 编辑不得发起）。镜像既有 busy 测试断言法：RaiseEvent 绕过 IsEnabled → 结构闸拦截。
        // 判别式：先激活 Line（锚点可观察）——在途画布点击若无闸会落 PendingPoint；
        // 在途切 Move 若无闸会换工具。两处都须被 ChatBusy 拦。
        // 画布夹具带真实图元（空图 fit 退化，屏幕坐标不可靠）。
        string path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Entities.Add(new ACadSharp.Entities.Line
            {
                StartPoint = new CSMath.XYZ(0, 0, 0),
                EndPoint = new CSMath.XYZ(10, 0, 0),
            });
            doc.Entities.Add(new ACadSharp.Entities.Line
            {
                StartPoint = new CSMath.XYZ(0, 20, 0),
                EndPoint = new CSMath.XYZ(10, 20, 0),
            });
        });
        string projectDir = Path.Combine(Path.GetTempPath(), "cadagent-chatui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(projectDir);
        var vm = new MainViewModel(path, projectDir);
        Assert.Null(vm.ErrorMessage);
        var blocking = new BlockingLlm();
        var chatVm = new ChatViewModel(vm.Session, projectDir, vm.SkillDirs,
            clientOverride: blocking, profileOverride: LocalProfile());
        var window = new MainWindow(vm, chat: chatVm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            window.LeftTabs!.SelectedIndex = 3;
            Dispatcher.UIThread.RunJobs();
            Button LineBtn() => window.GetVisualDescendants().OfType<Button>()
                .First(b => b is not CheckBox && (b.Content as string) == "Line");
            Button MoveBtn() => window.GetVisualDescendants().OfType<Button>()
                .First(b => b is not CheckBox && (b.Content as string) == "Move");
            DrawingCanvas canvas = window.GetVisualDescendants().OfType<DrawingCanvas>().Single();
            void ClickCanvas()
            {
                (double sx, double sy) = window.Canvas!.WorldToScreen(5, 10);
                Point p = canvas.TranslatePoint(new Point(sx, sy), window)!.Value;
                window.MouseDown(p, MouseButton.Left);
                window.MouseUp(p, MouseButton.Left);
                Dispatcher.UIThread.RunJobs();
            }

            LineBtn().RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // 基线：工具可激活
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(EditTool.Line, window.Edit!.ActiveTool);

            window.ChatInput!.Text = "算一下";
            window.ChatSendButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await blocking.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Dispatcher.UIThread.RunJobs();
            Assert.True(chatVm.IsBusy);

            // 画布点击（Line 首击本应落预览锚点）→ 结构闸消费，不落锚点。
            ClickCanvas();
            Assert.Null(window.Canvas!.PendingPoint);

            // 工具切换（RaiseEvent 绕过 IsEnabled）→ 结构闸拦截，ActiveTool 不变。
            MoveBtn().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(EditTool.Line, window.Edit.ActiveTool);

            // 收尾：取消该轮 → busy 清除后编辑入口恢复（锚点可落、工具可切）。
            window.ChatCancelButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 100 && chatVm.IsBusy; i++) await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
            Assert.False(chatVm.IsBusy);
            ClickCanvas();
            Assert.NotNull(window.Canvas.PendingPoint); // 恢复后锚点可落
            MoveBtn().RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(EditTool.Move, window.Edit.ActiveTool); // 恢复后工具可切
        }
        finally { Cleanup(window, path, projectDir); }
    }

    [AvaloniaFact]
    public async Task NewSessionAndSessionSwitch_DuringInFlightChat_Gated()
    {
        // I5（终审修复波）：轮在途点「新对话」/切会话 → 会话不切换、无记录错位。
        // UI 同步禁用（NewChatButton/ChatSessionSelector）+ ChatViewModel.NewSession/
        // LoadSession 开头 IsBusy return（结构闸，RaiseEvent 可绕过 IsEnabled）。
        string path = DxfFixture.CreateTempDxf(_ => { });
        string projectDir = Path.Combine(Path.GetTempPath(), "cadagent-chatui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(projectDir);
        var vm = new MainViewModel(path, projectDir);
        Assert.Null(vm.ErrorMessage);
        var blocking = new BlockingLlm();
        var chatVm = new ChatViewModel(vm.Session, projectDir, vm.SkillDirs,
            clientOverride: blocking, profileOverride: LocalProfile());
        var window = new MainWindow(vm, chat: chatVm);
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            window.LeftTabs!.SelectedIndex = 3;
            Dispatcher.UIThread.RunJobs();
            window.ChatInput!.Text = "算一下";
            window.ChatSendButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await blocking.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Dispatcher.UIThread.RunJobs();
            Assert.True(chatVm.IsBusy);
            Assert.False(window.NewChatButton!.IsEnabled);        // I5：UI 同步禁用
            Assert.False(window.ChatSessionSelector!.IsEnabled);

            string original = chatVm.SessionId;
            window.NewChatButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); // 绕过禁用态
            Assert.Equal(original, chatVm.SessionId); // 会话不切换
            Assert.NotEmpty(chatVm.Messages);          // 在途行不被清

            // 会话下拉切换同闸（换 ItemsSource 造非当前会话选中 → SelectionChanged）。
            window.ChatSessionSelector.ItemsSource = new[] { "20261224-100000-aaaaaa", original };
            window.ChatSessionSelector.SelectedItem = "20261224-100000-aaaaaa";
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(original, chatVm.SessionId); // 会话不切换

            window.ChatCancelButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            for (int i = 0; i < 100 && chatVm.IsBusy; i++) await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
            // 无记录错位：本轮记录（含收尾 turn_cancelled）落回原会话文件，目标会话文件未创建。
            var (records, _) = new ChatSessionStore(Path.Combine(projectDir, ".cadagent"), original).Load();
            Assert.Contains(records, r => r.Kind == ChatRecordKinds.UserMessage);
            Assert.Contains(records, r => r.Kind == ChatRecordKinds.TurnCancelled);
            Assert.False(File.Exists(Path.Combine(projectDir, ".cadagent", "chat", "20261224-100000-aaaaaa.jsonl")));
            Assert.True(window.NewChatButton.IsEnabled); // 轮结束恢复
        }
        finally { Cleanup(window, path, projectDir); }
    }
}
