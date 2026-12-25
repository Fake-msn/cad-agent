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

    /// <summary>T6：工具按钮全中文、旧英文/独立绘制按钮消失、绘制抽屉含 直线/多段线/矩形 三选项。</summary>
    [AvaloniaFact]
    public void Toolbar_AllChinese_Labels_AndDrawerContainsThreeDrawTools()
    {
        using var f = new UiFixture();
        var w = f.Window;
        var texts = w.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string).Where(t => t is not null).ToList();
        foreach (var zh in new[] { "选择", "文字", "移动", "删除", "改图层", "插入块", "改文字", "撤销", "子图元" })
            Assert.Contains(zh, texts);
        // 旧英文与独立绘制按钮不再出现
        foreach (var en in new[] { "Select", "Line", "ChangeLayer", "InsertBlock", "Undo" })
            Assert.DoesNotContain(en, texts);
        Assert.Equal("直线", w.DrawToolButton!.Content);
        Assert.NotNull(w.DrawToolDrawer);
        var opts = w.DrawToolDrawer!.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string).ToList();
        Assert.Contains("直线", opts);
        Assert.Contains("多段线", opts);
        Assert.Contains("矩形", opts);
    }

    /// <summary>T6：抽屉选绘制工具 → 激活该工具 + 主按钮显示上次所选 + 抽屉收起；三选项轮转。</summary>
    [AvaloniaFact]
    public void Drawer_PickPolyline_ActivatesTool_AndSplitShowsLastTool()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.ShowDrawToolDrawer(true);
        w.PickDrawTool(EditTool.Polyline); Dispatcher.UIThread.RunJobs();
        Assert.Equal(EditTool.Polyline, w.Edit!.ActiveTool);
        Assert.Equal("多段线", w.DrawToolButton!.Content);
        w.ShowDrawToolDrawer(true);
        w.PickDrawTool(EditTool.Rect); Dispatcher.UIThread.RunJobs();
        Assert.Equal(EditTool.Rect, w.Edit.ActiveTool);
        Assert.Equal("矩形", w.DrawToolButton.Content);
        w.ShowDrawToolDrawer(true);
        w.PickDrawTool(EditTool.Line); Dispatcher.UIThread.RunJobs();
        Assert.Equal(EditTool.Line, w.Edit.ActiveTool);
        Assert.Equal("直线", w.DrawToolButton.Content);
    }

    /// <summary>
    /// T6 修复轮 1（审查 Important）：编辑在途时输入行与绘制抽屉须与 _toolbar 同源禁用
    /// （抽屉在两布局下均不在 _toolbar 内）；且 PickDrawTool 在忙态须被结构闸忽略，
    /// 不得先改 _lastDrawTool/主按钮文案导致与 ActiveTool 不一致。
    /// </summary>
    [AvaloniaFact]
    public async Task EditBusy_DisablesInputsAndDrawer_AndPickDrawToolIgnored()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.DrawToolButton!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(EditTool.Line, w.Edit!.ActiveTool);
        w.CloseCard(); // 关掉默认浮卡（悬浮布局首击会先收起浮卡并消费）
        Dispatcher.UIThread.RunJobs();
        w.Canvas!.ToolClickHandler!(20, 20); // 首击锚点
        await f.Gate.WaitAsync(); // 持闸：提交后的编辑确定性停在会话闸上
        var tcs = new TaskCompletionSource();
        // EditCompleted 先于 RunEditAsync finally 清 busy——Background 优先级续体确保清 busy 先跑。
        void Handler() => Dispatcher.UIThread.Post(() => tcs.TrySetResult(), DispatcherPriority.Background);
        w.Edit.EditCompleted += Handler;
        try
        {
            w.Canvas.ToolClickHandler!(80, 30); // 第二击提交 → busy，阻塞在会话闸
            Dispatcher.UIThread.RunJobs();
            Assert.False(w.EditToolbar!.IsEnabled); // busy 已确立
            Assert.False(w.EditTextInput!.IsEffectivelyEnabled); // 输入行同步禁用（经 _toolbarInputs）
            Assert.False(w.DrawToolDrawer!.IsEnabled); // 抽屉不在 _toolbar 内，须单独禁用
            // 代码级绕过（RaiseEvent/直接调用）：忙态守卫须拦截，主按钮文案与工具一致。
            w.PickDrawTool(EditTool.Rect);
            Assert.Equal("直线", w.DrawToolButton.Content);
            Assert.Equal(EditTool.Line, w.Edit.ActiveTool);
            f.Gate.Release();
            await tcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            w.Edit.EditCompleted -= Handler;
            if (f.Gate.CurrentCount == 0) f.Gate.Release();
        }
        Assert.True(w.EditToolbar!.IsEnabled); // busy 清除后恢复
        Assert.True(w.EditTextInput!.IsEffectivelyEnabled);
        Assert.True(w.DrawToolDrawer!.IsEnabled);
    }
}
