using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CadAgent.Core;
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
}
