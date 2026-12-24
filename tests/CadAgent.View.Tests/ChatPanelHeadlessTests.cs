using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CadAgent.Core;
using CadAgent.Data.Chat;
using CadAgent.Data.Tests;
using CadAgent.View.ViewModels;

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
            // 面板同步：ItemsSource 即消息镜像（UpdateChatPanel）。
            Assert.NotNull(window.ChatMessagesList!.ItemsSource);
            Assert.Same(window.Chat.Messages, window.ChatMessagesList.ItemsSource);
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
}
