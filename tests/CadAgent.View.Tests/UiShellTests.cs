using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CadAgent.View.Services;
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

    /// <summary>T4：缺省悬浮布局——无左栏 Tab，rail/浮卡/工具岛/状态浮签齐备。</summary>
    [AvaloniaFact]
    public void FloatingLayout_IsDefault_HasRailCanvasIsland_NoLeftTabs()
    {
        using var f = new UiFixture();
        var w = f.Window;
        Assert.Equal(UiLayout.Floating, w.CurrentLayout);
        Assert.Null(w.LeftTabs);
        Assert.Equal(new[] { "图层", "纠偏", "裁定", "对话", "天读证据", "房间候选", "设置" }, w.PanelTitles);
        Assert.NotNull(w.RailHost);
        Assert.NotNull(w.FloatingCard);
        Assert.NotNull(w.ToolbarIsland);
        Assert.NotNull(w.StatusPill);
    }

    /// <summary>T4：悬浮下 ActivatePanel(3) 打开浮卡并挂入对话面板内容（ChatInput 进视觉树）。</summary>
    [AvaloniaFact]
    public void ActivatePanel_Floating_OpensCard_WithThatPanelContent()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.ActivatePanel(3); // 对话
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.FloatingCard!.IsVisible);
        Assert.Contains(w.GetVisualDescendants().OfType<TextBox>(), t => ReferenceEquals(t, w.ChatInput));
        Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "对话");
    }

    /// <summary>T4：经典布局下 ActivatePanel 切 LeftTabs 选中项。</summary>
    [AvaloniaFact]
    public void ActivatePanel_Classic_SwitchesTab()
    {
        using var f = new UiFixture(UiLayout.Classic);
        var w = f.Window;
        Assert.Equal(UiLayout.Classic, w.CurrentLayout);
        Assert.NotNull(w.LeftTabs);
        Assert.Equal(7, w.LeftTabs!.ItemCount);
        Assert.Equal(0, w.LeftTabs.SelectedIndex);
        w.ActivatePanel(3);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.LeftTabs.SelectedIndex);
    }

    /// <summary>T4：ApplyLayout 经典↔悬浮往返，且画布控件实例复用（不重建）。</summary>
    [AvaloniaFact]
    public void ApplyLayout_Toggles_AndKeepsCanvasInstance()
    {
        using var f = new UiFixture();
        var w = f.Window;
        var canvasBefore = w.GetVisualDescendants().OfType<CadAgent.View.Controls.DrawingCanvas>().Single();
        w.ApplyLayout(UiLayout.Classic);
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(w.LeftTabs);
        Assert.Null(w.RailHost);
        w.ApplyLayout(UiLayout.Floating);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(w.LeftTabs);
        Assert.NotNull(w.RailHost);
        var canvasAfter = w.GetVisualDescendants().OfType<CadAgent.View.Controls.DrawingCanvas>().Single();
        Assert.Same(canvasBefore, canvasAfter); // 画布控件实例复用（不重建）
    }

    /// <summary>T5：rail 点击开浮卡（盖上默认图层卡后点 3=对话），悬浮不挤压画布。</summary>
    [AvaloniaFact]
    public void RailClick_OpensCard_DoesNotShrinkCanvas()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.CloseCard(); // 先关掉默认图层卡
        Dispatcher.UIThread.RunJobs();
        var canvas = w.GetVisualDescendants().OfType<CadAgent.View.Controls.DrawingCanvas>().Single();
        var before = canvas.Bounds;
        Assert.False(w.FloatingCard!.IsVisible);
        w.OpenFromRail(3); // 点 rail「对话」
        Dispatcher.UIThread.RunJobs();
        Assert.True(w.FloatingCard.IsVisible);
        Assert.Equal(3, w.OpenCardPage);
        Assert.True(w.IsCardOpen(3));
        Assert.Equal(before.Width, canvas.Bounds.Width, 2); // 不挤压
        Assert.Equal(before.Height, canvas.Bounds.Height, 2);
    }

    /// <summary>T5：rail 点同页关、点其他页换卡（同屏一未钉浮卡互斥）。</summary>
    [AvaloniaFact]
    public void RailClick_SameTwice_TogglesClosed_OtherReplaces()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.OpenFromRail(3); Dispatcher.UIThread.RunJobs();
        w.OpenFromRail(4); Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, w.OpenCardPage); // 换卡
        Assert.False(w.IsCardOpen(3));
        Assert.True(w.IsCardOpen(4));
        w.OpenFromRail(4); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.OpenCardPage);
        Assert.False(w.FloatingCard!.IsVisible);
    }

    /// <summary>T5：钉住 → 固定侧栏 + 画布左让位（52+360）；取消钉住 → 恢复悬浮且画布回满宽。</summary>
    [AvaloniaFact]
    public void Pin_ShrinksCanvasLeft_AndUnpinRestores()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.OpenFromRail(3); Dispatcher.UIThread.RunJobs();
        var canvas = w.GetVisualDescendants().OfType<CadAgent.View.Controls.DrawingCanvas>().Single();
        double before = canvas.Bounds.Width;
        w.PinToggle(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.PinnedPage);
        Assert.Null(w.OpenCardPage);
        Assert.True(w.IsCardOpen(3));
        Assert.True(w.FloatingCard!.IsVisible);
        Assert.True(canvas.Bounds.Width < before - 300); // 左让位 ~52+360
        w.PinToggle(); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.PinnedPage);
        Assert.Equal(3, w.OpenCardPage); // 回悬浮态
        Assert.Equal(before, canvas.Bounds.Width, 2);
    }

    /// <summary>T5：Esc 关未钉浮卡；钉住卡 Esc 不关。</summary>
    [AvaloniaFact]
    public void Esc_ClosesUnpinnedCard_NotPinned()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.OpenFromRail(3); Dispatcher.UIThread.RunJobs();
        w.RaiseEscForTest(); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.OpenCardPage);
        Assert.False(w.FloatingCard!.IsVisible);
        w.OpenFromRail(3); w.PinToggle(); Dispatcher.UIThread.RunJobs();
        w.RaiseEscForTest(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.PinnedPage); // 钉住卡 Esc 不关
        Assert.True(w.FloatingCard.IsVisible);
    }

    /// <summary>T5：未钉浮卡开时点画布空白 → 收起并消费该击；钉住卡点画布不收起。</summary>
    [AvaloniaFact]
    public void CanvasClick_ClosesUnpinnedCard_ButNotPinned()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.OpenFromRail(3); Dispatcher.UIThread.RunJobs();
        w.Canvas!.ToolClickHandler!(0, 0); // 等价点画布
        Dispatcher.UIThread.RunJobs();
        Assert.Null(w.OpenCardPage);
        Assert.False(w.FloatingCard!.IsVisible);
        // 钉住卡：画布点击不收起
        w.OpenFromRail(3); w.PinToggle(); Dispatcher.UIThread.RunJobs();
        w.Canvas.ToolClickHandler!(0, 0);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.PinnedPage);
        Assert.True(w.FloatingCard.IsVisible);
    }
}
