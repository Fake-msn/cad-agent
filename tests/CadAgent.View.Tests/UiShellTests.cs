using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using CadAgent.View.ViewModels;
using Xunit;

namespace CadAgent.View.Tests;

public class UiShellTests
{
    [AvaloniaFact]
    public void Window_IsBorderless_AndHasCustomTitleBar()
    {
        using var f = new UiFixture();
        var w = f.Window;
        Assert.True(w.ExtendClientAreaToDecorationsHint);
        Assert.NotNull(w.TitleBar);
        Assert.NotNull(w.TitleText);
        Assert.Contains("CadAgent", w.TitleText!.Text);
        Assert.Contains(f.Vm.Title, w.TitleText.Text);
        Assert.NotNull(w.WindowMinimizeButton);
        Assert.NotNull(w.WindowMaximizeButton);
        Assert.NotNull(w.WindowCloseButton);
    }

    [AvaloniaFact]
    public void TitleBar_Buttons_AreWired()
    {
        using var f = new UiFixture();
        var w = f.Window;
        Assert.False(w.WindowCloseButton!.IsEffectivelyEnabled == false);
        // 双击标题栏切换最大化（headless 下 WindowState 可直接读写）
        w.WindowState = Avalonia.Controls.WindowState.Normal;
        w.WindowMaximizeButton!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Avalonia.Controls.WindowState.Maximized, w.WindowState);
        w.WindowMaximizeButton!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(Avalonia.Controls.WindowState.Normal, w.WindowState);
    }

    /// <summary>
    /// 审查 Finding 1：加载失败（ErrorMessage 非空）的错误窗保留原生装饰，不设无边框壳，
    /// 否则既无原生装饰又无自绘标题栏 → 无法拖动/关闭。内容仍为该 TextBlock 错误文本。
    /// </summary>
    [AvaloniaFact]
    public void LoadFailedWindow_KeepsNativeDecorations_AndShowsErrorText()
    {
        string projectDir = Path.Combine(Path.GetTempPath(), "cadagent-ui-error-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(projectDir);
        try
        {
            string missing = Path.Combine(projectDir, "missing.dxf");
            var vm = new MainViewModel(missing, projectDir);
            Assert.NotNull(vm.ErrorMessage);
            var w = new MainWindow(vm);
            try
            {
                w.Show();
                Dispatcher.UIThread.RunJobs();
                Assert.False(w.ExtendClientAreaToDecorationsHint);
                var errorText = Assert.IsType<TextBlock>(w.Content);
                Assert.Equal(vm.ErrorMessage, errorText.Text);
            }
            finally { w.Close(); }
        }
        finally
        {
            try { Directory.Delete(projectDir, true); } catch { }
        }
    }

    /// <summary>
    /// 审查 Finding 2：关闭钮走 `.danger` 样式类，显示 DangerBrush 红底（不得被局部
    /// Background=Transparent 覆盖）。
    /// </summary>
    [AvaloniaFact]
    public void CloseButton_UsesDangerStyle_RedBackground()
    {
        using var f = new UiFixture();
        var close = f.Window.WindowCloseButton!;
        Assert.Contains("danger", close.Classes);
        var brush = Assert.IsAssignableFrom<ISolidColorBrush>(close.Background);
        Assert.Equal(Color.Parse("#EF4444"), brush.Color);
    }
}
