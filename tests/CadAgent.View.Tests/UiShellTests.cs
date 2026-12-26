using Avalonia;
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

    /// <summary>T5：钉住 → 固定侧栏 + 画布左让位（页 3 对话卡宽 360 → 52+360=412）；取消钉住 → 恢复悬浮且画布回满宽。</summary>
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
        Assert.Equal(52 + 360, canvas.Margin.Left); // 对话卡宽 360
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

    /// <summary>
    /// 真机验收修复 1（spec §4「浮卡 z 高于工具岛（叠压可接受，稿同）」）：
    /// 悬浮根 Grid 子序中浮卡必须排在工具岛之后（z 更高），宽窗口工具岛不得盖住卡头。
    /// </summary>
    [AvaloniaFact]
    public void FloatingLayout_FloatingCard_ZAboveToolbarIsland()
    {
        using var f = new UiFixture();
        var w = f.Window;
        Assert.NotNull(w.FloatingCard);
        Assert.NotNull(w.ToolbarIsland);
        var root = Assert.IsType<Grid>(w.FloatingCard!.Parent);
        Assert.Same(root, w.ToolbarIsland!.Parent);
        int islandIdx = root.Children.IndexOf(w.ToolbarIsland);
        int cardIdx = root.Children.IndexOf(w.FloatingCard);
        Assert.True(islandIdx >= 0, "工具岛须在悬浮根 Grid 内");
        Assert.True(cardIdx > islandIdx,
            $"浮卡 z 须高于工具岛（实际 island={islandIdx}, card={cardIdx}）");
        // 临时绘制抽屉仍叠在浮卡之上（菜单可显示在卡上）。
        if (w.DrawToolDrawer is not null)
            Assert.True(root.Children.IndexOf(w.DrawToolDrawer) > cardIdx);
    }

    /// <summary>
    /// 真机验收修复 2：卡头「钉住」chip 存在且接线——点它钉住（PinnedPage 非 null、
    /// 画布左让位 52+360、文案「取消钉住」）；再点恢复悬浮；切页/关页后文案复位。
    /// </summary>
    [AvaloniaFact]
    public void PinButton_HeaderChip_TogglesPin_AndResyncsLabel()
    {
        using var f = new UiFixture();
        var w = f.Window;
        Assert.NotNull(w.PinButton);
        Assert.Equal("钉住", w.PinButton!.Content);
        w.OpenFromRail(3); Dispatcher.UIThread.RunJobs();
        Assert.Equal("钉住", w.PinButton.Content);
        var canvas = w.GetVisualDescendants().OfType<CadAgent.View.Controls.DrawingCanvas>().Single();

        // 点卡头 chip → 钉住
        w.PinButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.PinnedPage);
        Assert.Null(w.OpenCardPage);
        Assert.Equal(52 + 360, canvas.Margin.Left); // 页 3 对话卡宽 360
        Assert.Equal("取消钉住", w.PinButton.Content);

        // 再点 → 恢复悬浮
        w.PinButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Null(w.PinnedPage);
        Assert.Equal(3, w.OpenCardPage);
        Assert.Equal(0, canvas.Margin.Left);
        Assert.Equal("钉住", w.PinButton.Content);

        // 钉住后切页 → 自动取消钉住且文案复位
        w.PinButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.PinnedPage);
        w.OpenFromRail(4); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.PinnedPage);
        Assert.Equal(4, w.OpenCardPage);
        Assert.Equal("钉住", w.PinButton.Content);

        // 钉住后关闭 → 画布回满宽且文案复位
        w.PinButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, w.PinnedPage);
        Assert.Equal("取消钉住", w.PinButton.Content);
        w.CloseCard(); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.PinnedPage);
        Assert.Equal(0, canvas.Margin.Left);
        Assert.Equal("钉住", w.PinButton.Content);
    }

    /// <summary>
    /// 真机验收修复 3 + 终审补丁：rail 10 项标签完整可读（4 字标题 2+2 换行）；
    /// 视觉顺序 = 上组 7 面板 + 分隔线 + 下组 问题/签核/审计，页号语义不变（问题=7 签核=9 审计=8）；
    /// 下组点击按映射后的页号开卡（视觉第 8 项「签核」→ OpenCardPage=9）。
    /// </summary>
    [AvaloniaFact]
    public void RailLabels_AllTenTitlesComplete_WithWrapping()
    {
        using var f = new UiFixture();
        var w = f.Window;
        Assert.NotNull(w.RailHost);
        // 视觉顺序期望（与页号解耦：下组 问题(7) → 签核(9) → 审计(8)）。
        var expectedTitles = w.PanelTitles.Concat(new[] { "问题", "签核", "审计" }).ToList();
        var expectedPages = new[] { 0, 1, 2, 3, 4, 5, 6, 7, 9, 8 };
        var buttons = w.RailHost!.GetVisualDescendants().OfType<Button>()
            .Where(b => b.Tag is int).ToList(); // 视觉树顺序（StackPanel 子序）
        Assert.Equal(expectedTitles.Count, buttons.Count);
        Assert.Equal(10, buttons.Count);
        for (int i = 0; i < expectedTitles.Count; i++)
        {
            var b = buttons[i];
            Assert.Equal(expectedPages[i], (int)b.Tag!);
            var tb = Assert.IsType<TextBlock>(b.Content);
            Assert.Equal(TextWrapping.Wrap, tb.TextWrapping);
            Assert.Equal(TextAlignment.Center, tb.TextAlignment);
            string visible = string.Concat(tb.Text!.Where(c => !char.IsWhiteSpace(c)));
            Assert.Equal(expectedTitles[i], visible);
        }
        // 分隔线位于上组 7 项之后、下组 3 项之前（视觉树顺序）。
        var visualSeq = w.RailHost!.GetVisualDescendants()
            .Where(c => c is Button || (c is Border b && b.Name == "RailSeparator"))
            .ToList();
        int sepIdx = visualSeq.FindIndex(c => c is Border b && b.Name == "RailSeparator");
        Assert.True(sepIdx >= 0, "rail 须有分组分隔线");
        Assert.Equal(7, sepIdx); // 前 7 个为按钮，之后分隔线，再 3 个按钮
        Assert.Equal(11, visualSeq.Count);
        var sep = Assert.IsType<Border>(visualSeq[sepIdx]);
        Assert.Equal(1, sep.Height);
        Assert.InRange(sep.Width, 20, 32);
        Assert.NotNull(sep.Background);

        var visibleTexts = buttons
            .Select(b => string.Concat(((TextBlock)b.Content!).Text!.Where(c => !char.IsWhiteSpace(c))))
            .ToList();
        Assert.Contains("天读证据", visibleTexts);
        Assert.Contains("房间候选", visibleTexts);
        // Click 接线：点 rail「天读证据」(page 4) 打开对应卡。
        var b4 = buttons.Single(b => (int)b.Tag! == 4);
        b4.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(4, w.OpenCardPage);
        Assert.True(w.FloatingCard!.IsVisible);
        // 下组视觉顺序 问题(7) → 签核(9) → 审计(8)：视觉第 9 个按钮（0-based 8）「签核」→ 页 9（不是 8）。
        var signoff = buttons[8];
        Assert.Equal(9, (int)signoff.Tag!);
        Assert.Equal("签核", string.Concat(((TextBlock)signoff.Content!).Text!.Where(c => !char.IsWhiteSpace(c))));
        signoff.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(9, w.OpenCardPage);
        Assert.Equal("签核", w.PinButton!.Parent is Grid header
            ? header.Children.OfType<TextBlock>().First().Text
            : null);
    }

    /// <summary>
    /// 终审补丁（spec §4「浮卡宽：对话/问题清单 360，其余 340」）：
    /// 逐页 ActivatePanel 后 FloatingCard.Width 按页 360/340。
    /// </summary>
    [AvaloniaFact]
    public void FloatingCard_Width_PerPage_360ForChatAndIssues_Else340()
    {
        using var f = new UiFixture();
        var w = f.Window;
        Assert.NotNull(w.FloatingCard);
        for (int page = 0; page <= 9; page++)
        {
            w.ActivatePanel(page);
            Dispatcher.UIThread.RunJobs();
            double expected = page is 3 or 7 ? 360 : 340;
            Assert.Equal(expected, w.FloatingCard!.Width);
        }
        // 显式点名关键页（重述 spec 断言，便于失败定位）。
        w.ActivatePanel(3); Dispatcher.UIThread.RunJobs();
        Assert.Equal(360, w.FloatingCard!.Width); // 对话
        w.ActivatePanel(7); Dispatcher.UIThread.RunJobs();
        Assert.Equal(360, w.FloatingCard!.Width); // 问题清单
        w.ActivatePanel(0); Dispatcher.UIThread.RunJobs();
        Assert.Equal(340, w.FloatingCard!.Width); // 图层
    }

    /// <summary>
    /// 终审补丁（spec §4「Canvas.Margin.Left = 52 + 卡宽」）：钉住 340 页（图层 0）
    /// 让位 392、钉问题清单 7 让位 412；取消钉住恢复 0；钉住页的互斥切换（切浮卡）宽度与让位同步复位。
    /// </summary>
    [AvaloniaFact]
    public void Pin_CanvasReserve_UsesCurrentCardWidth()
    {
        using var f = new UiFixture();
        var w = f.Window;
        var canvas = w.GetVisualDescendants().OfType<CadAgent.View.Controls.DrawingCanvas>().Single();

        // 页 0（图层，340）：默认已打开 → 钉住让位 52+340=392。
        w.ActivatePanel(0); Dispatcher.UIThread.RunJobs();
        Assert.Equal(340, w.FloatingCard!.Width);
        w.PinToggle(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, w.PinnedPage);
        Assert.Equal(52 + 340, canvas.Margin.Left);
        // 取消钉住 → 回满幅。
        w.PinToggle(); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.PinnedPage);
        Assert.Equal(0, w.OpenCardPage);
        Assert.Equal(0, canvas.Margin.Left);

        // 钉住页 0 时切到页 3（对话，360）：钉住取消、宽度 360、画布回满幅。
        w.PinToggle(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, w.PinnedPage);
        Assert.Equal(52 + 340, canvas.Margin.Left);
        w.OpenFromRail(3); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.PinnedPage);
        Assert.Equal(3, w.OpenCardPage);
        Assert.Equal(360, w.FloatingCard.Width);
        Assert.Equal(0, canvas.Margin.Left);

        // 页 7（问题清单，360）：钉住让位 52+360=412。
        w.OpenFromRail(7); Dispatcher.UIThread.RunJobs();
        Assert.Equal(360, w.FloatingCard.Width);
        w.PinToggle(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(7, w.PinnedPage);
        Assert.Equal(52 + 360, canvas.Margin.Left);
        // 关闭钉住卡 → 画布恢复满幅。
        w.CloseCard(); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.PinnedPage);
        Assert.Equal(0, canvas.Margin.Left);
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

    // ===== T7：设置「界面布局」回滚项 + 即时切换 + 持久化 =====

    [AvaloniaFact]
    public void Settings_ChangeLayout_AppliesImmediately_AndPersists()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.ActivatePanel(6); // 设置
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(w.LayoutCombo);
        w.SetLayoutForTest(UiLayout.Classic);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(UiLayout.Classic, w.CurrentLayout);
        Assert.NotNull(w.LeftTabs);
        Assert.Equal(UiLayout.Classic, UiLayoutStore.Load(f.ProjectDir).Layout);
        w.SetLayoutForTest(UiLayout.Floating);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(UiLayout.Floating, w.CurrentLayout);
        Assert.Null(w.LeftTabs);
        Assert.Equal(UiLayout.Floating, UiLayoutStore.Load(f.ProjectDir).Layout);
    }

    [AvaloniaFact]
    public void Restart_ReadsPersistedClassic()
    {
        using var f = new UiFixture(UiLayout.Classic);
        Assert.Equal(UiLayout.Classic, f.Window.CurrentLayout);
        Assert.NotNull(f.Window.LeftTabs);
    }

    /// <summary>
    /// T7：真实 ComboBox 选中路径（用户操作）→ 保存 + ApplyLayout 即时切换；
    /// 初始选中=启动读到的布局；选已是当前的索引不触发保存（不写盘、不重建）。
    /// </summary>
    [AvaloniaFact]
    public void Settings_LayoutCombo_Select_AppliesImmediately_AndPersists()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.ActivatePanel(6); // 设置
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(w.LayoutCombo);
        Assert.Equal(0, w.LayoutCombo!.SelectedIndex); // 初始选中=悬浮（启动读到的布局）
        // 同索引选中（当前已是悬浮）不得保存：删掉持久化文件后选 0 不应重建文件。
        File.Delete(UiLayoutStore.PathOf(f.ProjectDir));
        w.LayoutCombo.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(UiLayout.Floating, w.CurrentLayout);
        Assert.Null(w.LeftTabs);
        Assert.False(File.Exists(UiLayoutStore.PathOf(f.ProjectDir)));
        // 用户改选「经典布局（回滚）」→ 即时切换 + 持久化。
        w.LayoutCombo.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(UiLayout.Classic, w.CurrentLayout);
        Assert.NotNull(w.LeftTabs);
        Assert.Equal(UiLayout.Classic, UiLayoutStore.Load(f.ProjectDir).Layout);
        // 再选已是当前的索引（1）不报错、仍为经典。
        w.LayoutCombo.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(UiLayout.Classic, w.CurrentLayout);
        Assert.NotNull(w.LeftTabs);
        // 改回「悬浮布局（默认）」→ 即时切回 + 持久化。
        w.LayoutCombo.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(UiLayout.Floating, w.CurrentLayout);
        Assert.Null(w.LeftTabs);
        Assert.Equal(UiLayout.Floating, UiLayoutStore.Load(f.ProjectDir).Layout);
    }

    /// <summary>T7：经典布局启动 → 设置下拉初始选中经典（1）。</summary>
    [AvaloniaFact]
    public void Settings_LayoutCombo_InitialSelection_MatchesPersistedClassic()
    {
        using var f = new UiFixture(UiLayout.Classic);
        var w = f.Window;
        w.ActivatePanel(6); // 设置
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(w.LayoutCombo);
        Assert.Equal(1, w.LayoutCombo!.SelectedIndex);
    }

    /// <summary>
    /// T7 错误通道：保存抛异常（ui-layout.json 被目录占位 → Save 必抛）→ 不崩进程，
    /// 经设置布局状态行明文披露，CurrentLayout/ComboBox 选中保持原布局（不半切换）。
    /// </summary>
    [AvaloniaFact]
    public void Settings_LayoutSaveFailure_DisclosesError_AndKeepsStateConsistent()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.ActivatePanel(6); // 设置
        Dispatcher.UIThread.RunJobs();
        string path = UiLayoutStore.PathOf(f.ProjectDir);
        File.Delete(path);
        Directory.CreateDirectory(path); // 占位为目录：任何 Save 的 WriteAllText 必抛
        // ComboBox 用户改选经典 → 失败不崩、状态行披露、选中回滚。
        w.LayoutCombo!.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(UiLayout.Floating, w.CurrentLayout); // 未切换
        Assert.Null(w.LeftTabs);
        Assert.Equal(0, w.LayoutCombo.SelectedIndex); // 选中回滚到实际布局
        Assert.NotNull(w.SettingsLayoutStatus);
        Assert.False(string.IsNullOrEmpty(w.SettingsLayoutStatus!.Text)); // 错误明文披露
        Assert.StartsWith("布局保存失败：", w.SettingsLayoutStatus.Text); // 中文错误前缀
        Assert.Equal(TokenColor("DangerBrush"), ((ISolidColorBrush)w.SettingsLayoutStatus.Foreground!).Color); // 令牌色 DangerBrush
        // 直接入口同口径：不抛、披露错误、状态不变。
        w.SetLayoutForTest(UiLayout.Classic);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(UiLayout.Floating, w.CurrentLayout);
        Assert.Null(w.LeftTabs);
        Assert.Equal(0, w.LayoutCombo.SelectedIndex);
        Assert.False(string.IsNullOrEmpty(w.SettingsLayoutStatus.Text));
        Assert.StartsWith("布局保存失败：", w.SettingsLayoutStatus.Text);
    }

    /// <summary>
    /// Spec §5：设置「界面布局」小节须带说明文案「切换即时生效」（令牌暗色小字，
    /// 与布局下拉同挂设置区块 StackPanel）。
    /// </summary>
    [AvaloniaFact]
    public void Settings_LayoutSection_ShowsImmediateEffectHint()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.ActivatePanel(6); // 设置
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(w.LayoutCombo);
        var hint = w.GetVisualDescendants().OfType<TextBlock>().SingleOrDefault(t => t.Text == "切换即时生效");
        Assert.NotNull(hint);
        // 挂在设置区块（与布局下拉同一 StackPanel）上。
        var section = w.LayoutCombo!.GetVisualAncestors().OfType<StackPanel>().First();
        Assert.Contains(section, hint!.GetVisualAncestors());
        // 令牌暗色小字：Foreground=TextDimBrush，FontSize=Font11。
        Assert.Equal(TokenColor("TextDimBrush"), ((ISolidColorBrush)hint.Foreground!).Color);
        Assert.True(Application.Current!.TryFindResource("Font11", out var fontObj));
        Assert.Equal((double)fontObj!, hint.FontSize);
    }

    private static Color TokenColor(string key)
    {
        Assert.True(Application.Current!.TryFindResource(key, out var v), $"缺少资源 {key}");
        return ((ISolidColorBrush)v!).Color;
    }

    /// <summary>
    /// T7：构造期初始 SelectedIndex 赋值不得触发保存——把 ui-layout.json 占位为目录
    /// 使任何 Save 必抛；窗口仍须正常构造（Load 视无文件 → 悬浮，选中 0）。
    /// </summary>
    [AvaloniaFact]
    public void Construction_LayoutInitialSelection_DoesNotSave()
    {
        using var f = new UiFixture();
        string path = UiLayoutStore.PathOf(f.ProjectDir);
        File.Delete(path);
        Directory.CreateDirectory(path); // Save 会抛；构造期若无保存则正常
        var w2 = new MainWindow(f.Vm, sessionGate: f.Gate, planPreview: f.PlanVm, chat: f.ChatVm);
        try
        {
            w2.Show();
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(UiLayout.Floating, w2.CurrentLayout);
            Assert.NotNull(w2.LayoutCombo);
            Assert.Equal(0, w2.LayoutCombo!.SelectedIndex);
        }
        finally { w2.Close(); }
    }
}
