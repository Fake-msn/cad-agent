using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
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
}
