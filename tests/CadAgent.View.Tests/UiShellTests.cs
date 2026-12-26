using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Handlers;
using CadAgent.Data.Tests;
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
            Assert.False(w.DiffToggle!.IsEnabled); // M-5：SetEditBusy 同源禁 DiffToggle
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
        Assert.True(w.DiffToggle!.IsEnabled); // M-5：DiffToggle 同步恢复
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

    // ===== ISTQB 补强轮（I-1..I-4 / M-1..M-7）=====

    private static Avalonia.Interactivity.RoutedEventArgs ClickArgs() =>
        new(Button.ClickEvent);

    /// <summary>
    /// I-1：项目目录写入语法坏 ui-layout.json → 构造 MainWindow 不抛，回退悬浮布局，
    /// 且经既有披露通道（ErrorMessage/StateNote/PlanError）明文说明损坏回退。
    /// </summary>
    [AvaloniaFact]
    public void CorruptLayoutJson_FallsBackToFloating_AndDiscloses()
    {
        string projectDir = Path.Combine(Path.GetTempPath(), "cadagent-ui-corrupt-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(projectDir, ".cadagent"));
        string dxfPath = DxfFixture.CreateTempDxf(doc => doc.Entities.Add(new ACadSharp.Entities.Line
        { StartPoint = new CSMath.XYZ(0, 0, 0), EndPoint = new CSMath.XYZ(100, 0, 0) }));
        try
        {
            File.WriteAllText(UiLayoutStore.PathOf(projectDir), "{ not json");
            var vm = new MainViewModel(dxfPath, projectDir);
            Assert.Null(vm.ErrorMessage);
            MainWindow? w = null;
            Exception? ex = Record.Exception(() =>
            {
                w = new MainWindow(vm);
                w.Show();
                Dispatcher.UIThread.RunJobs();
            });
            Assert.Null(ex); // 坏偏好文件绝不崩窗口
            try
            {
                Assert.Equal(UiLayout.Floating, w!.CurrentLayout);
                Assert.Null(w.LeftTabs);
                Assert.NotNull(w.FloatingCard);
                Assert.True(w.FloatingCard!.IsVisible);
                Assert.Equal(0, w.OpenCardPage);
                Assert.Null(w.PinnedPage);
                const string expected = "界面布局配置文件损坏，已回退为悬浮布局";
                Assert.NotNull(w.ErrorMessage);
                Assert.Contains(expected, w.ErrorMessage);
                Assert.NotNull(w.StateNote);
                Assert.True(w.StateNote!.IsVisible);
                Assert.Contains(expected, w.StateNote.Text ?? "");
                Assert.NotNull(w.PlanError);
                Assert.True(w.PlanError!.IsVisible);
                Assert.Contains(expected, w.PlanError.Text ?? "");
            }
            finally { w?.Close(); }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { File.Delete(dxfPath); } catch { }
            try { Directory.Delete(projectDir, true); } catch { }
        }
    }

    /// <summary>
    /// I-2（spec §6 显式）：绘制抽屉真实点击链路——默认主按钮「直线」、抽屉初始隐藏；
    /// ▾ 点开/点关；点「多段线」选项（真实 Click）→ 激活 + 主按钮改字 + 抽屉收起；
    /// 主按钮激活上次所选（先切回「选择」仍激活多段线）；再开点「直线」→ 切回直线。
    /// </summary>
    [AvaloniaFact]
    public void Drawer_RealClicks_ToggleOptions_AndMainButtonReactivatesLastTool()
    {
        using var f = new UiFixture();
        var w = f.Window;
        Assert.Equal("直线", w.DrawToolButton!.Content);
        Assert.NotNull(w.DrawToolChevronButton);
        Assert.False(w.DrawToolDrawer!.IsVisible); // 初始抽屉隐藏

        // ▾ 开 → 关 → 开（真实 Click 接线）
        w.DrawToolChevronButton!.RaiseEvent(ClickArgs()); Dispatcher.UIThread.RunJobs();
        Assert.True(w.DrawToolDrawer.IsVisible);
        w.DrawToolChevronButton.RaiseEvent(ClickArgs()); Dispatcher.UIThread.RunJobs();
        Assert.False(w.DrawToolDrawer.IsVisible);
        w.DrawToolChevronButton.RaiseEvent(ClickArgs()); Dispatcher.UIThread.RunJobs();
        Assert.True(w.DrawToolDrawer.IsVisible);

        // 点「多段线」选项按钮（真实 Click → PickDrawTool）
        Assert.NotNull(w.DrawPolylineOption);
        w.DrawPolylineOption!.RaiseEvent(ClickArgs()); Dispatcher.UIThread.RunJobs();
        Assert.Equal(EditTool.Polyline, w.Edit!.ActiveTool);
        Assert.Equal("多段线", w.DrawToolButton.Content);
        Assert.False(w.DrawToolDrawer.IsVisible); // 选中即收起

        // 切回「选择」后点主按钮 → 激活上次所选（多段线），不是恒为直线
        Button selectBtn = w.GetVisualDescendants().OfType<Button>()
            .First(b => (b.Content as string) == "选择");
        selectBtn.RaiseEvent(ClickArgs()); Dispatcher.UIThread.RunJobs();
        Assert.Equal(EditTool.Select, w.Edit.ActiveTool);
        w.DrawToolButton.RaiseEvent(ClickArgs()); Dispatcher.UIThread.RunJobs();
        Assert.Equal(EditTool.Polyline, w.Edit.ActiveTool);
        Assert.Equal("多段线", w.DrawToolButton.Content);

        // 再开抽屉点「直线」→ 切回直线
        w.DrawToolChevronButton.RaiseEvent(ClickArgs()); Dispatcher.UIThread.RunJobs();
        Assert.True(w.DrawToolDrawer.IsVisible);
        w.DrawLineOption!.RaiseEvent(ClickArgs()); Dispatcher.UIThread.RunJobs();
        Assert.Equal(EditTool.Line, w.Edit.ActiveTool);
        Assert.Equal("直线", w.DrawToolButton.Content);
        Assert.False(w.DrawToolDrawer.IsVisible);
    }

    /// <summary>M-5：PickDrawTool 白名单——非绘制工具（Select/Move）no-op，不改工具/主按钮。</summary>
    [AvaloniaFact]
    public void PickDrawTool_NonDrawTools_AreNoOp()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.DrawToolChevronButton!.RaiseEvent(ClickArgs()); Dispatcher.UIThread.RunJobs();
        w.DrawPolylineOption!.RaiseEvent(ClickArgs()); Dispatcher.UIThread.RunJobs();
        Assert.Equal(EditTool.Polyline, w.Edit!.ActiveTool);
        Assert.Equal("多段线", w.DrawToolButton!.Content);

        foreach (EditTool tool in new[] { EditTool.Select, EditTool.Move })
        {
            w.PickDrawTool(tool); Dispatcher.UIThread.RunJobs();
            Assert.Equal(EditTool.Polyline, w.Edit.ActiveTool);
            Assert.Equal("多段线", w.DrawToolButton.Content);
        }
    }

    /// <summary>
    /// I-3：工具岛折叠——初始展开且把手「收起」；真实点 Click → 折叠/「展开」且工具岛仍在树内；
    /// 再点 → 展开/「收起」。
    /// </summary>
    [AvaloniaFact]
    public void FoldIslandButton_TogglesBodyAndLabel_IslandStaysInTree()
    {
        using var f = new UiFixture();
        var w = f.Window;
        Assert.NotNull(w.ToolbarIsland);
        Assert.NotNull(w.FoldIslandButton);
        Assert.True(w.IslandBodyVisible);
        Assert.Equal("收起", w.FoldIslandButton!.Content);

        w.FoldIslandButton.RaiseEvent(ClickArgs()); Dispatcher.UIThread.RunJobs();
        Assert.False(w.IslandBodyVisible);
        Assert.Equal("展开", w.FoldIslandButton.Content);
        var root = Assert.IsType<Grid>(w.ToolbarIsland!.Parent);
        Assert.Contains(w.ToolbarIsland, root.Children);
        Assert.Contains(w.ToolbarIsland.GetVisualDescendants().OfType<Button>(),
            b => ReferenceEquals(b, w.DrawToolButton));

        w.FoldIslandButton.RaiseEvent(ClickArgs()); Dispatcher.UIThread.RunJobs();
        Assert.True(w.IslandBodyVisible);
        Assert.Equal("收起", w.FoldIslandButton.Content);
        Assert.Contains(w.ToolbarIsland, root.Children);
    }

    /// <summary>
    /// I-4①：切布局状态迁移——未钉开卡或钉住（让位 412）→ 经典 → 悬浮：
    /// OpenCardPage/PinnedPage/画布 Margin 复位、无幽灵卡、悬浮回默认卡 0 且 chip 文案「钉住」。
    /// </summary>
    [AvaloniaFact]
    public void ApplyLayout_ResetsOpenAndPinnedCardState_NoGhostCard()
    {
        using var f = new UiFixture();
        var w = f.Window;
        var canvas = w.GetVisualDescendants().OfType<CadAgent.View.Controls.DrawingCanvas>().Single();

        // A) 未钉开卡 → 经典：OpenCardPage 复位
        w.OpenFromRail(3); Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.OpenCardPage);
        w.ApplyLayout(UiLayout.Classic); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.OpenCardPage);
        Assert.Null(w.PinnedPage);
        Assert.NotNull(w.LeftTabs);
        Assert.Equal(0, canvas.Margin.Left);
        Assert.False(w.IsCardOpen(3));

        // B) 经典 → 悬浮：默认卡 0、chip 复位
        w.ApplyLayout(UiLayout.Floating); Dispatcher.UIThread.RunJobs();
        Assert.NotNull(w.FloatingCard);
        Assert.True(w.FloatingCard!.IsVisible);
        Assert.Equal(0, w.OpenCardPage);
        Assert.Null(w.PinnedPage);
        Assert.Equal("钉住", w.PinButton!.Content);
        Assert.Equal(0, canvas.Margin.Left);

        // C) 钉住（页 3 让位 412）→ 经典：PinnedPage/Margin 复位
        w.OpenFromRail(3); Dispatcher.UIThread.RunJobs();
        w.PinToggle(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.PinnedPage);
        Assert.Equal(412, canvas.Margin.Left);
        w.ApplyLayout(UiLayout.Classic); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.PinnedPage);
        Assert.Null(w.OpenCardPage);
        Assert.NotNull(w.LeftTabs);
        Assert.Equal(0, canvas.Margin.Left);
        Assert.False(w.IsCardOpen(3));

        // D) 再切回悬浮：无残留钉住/页 3 卡
        w.ApplyLayout(UiLayout.Floating); Dispatcher.UIThread.RunJobs();
        Assert.NotNull(w.FloatingCard);
        Assert.True(w.FloatingCard!.IsVisible);
        Assert.Equal(0, w.OpenCardPage);
        Assert.Null(w.PinnedPage);
        Assert.False(w.IsCardOpen(3));
        Assert.Equal("钉住", w.PinButton!.Content);
        Assert.Equal(0, canvas.Margin.Left);
    }

    /// <summary>
    /// I-4②：布局往返复用同一批面板控件实例且状态不丢——ChatInput/LayerList 实例不变、
    /// 输入文本保留，画布实例不变。
    /// </summary>
    [AvaloniaFact]
    public void ApplyLayout_KeepsPanelInstancesAndInputState()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.ChatInput!.Text = "保留态";
        var chatInput = w.ChatInput;
        var layerList = w.LayerList!;
        var canvas = w.GetVisualDescendants().OfType<CadAgent.View.Controls.DrawingCanvas>().Single();

        w.ApplyLayout(UiLayout.Classic); Dispatcher.UIThread.RunJobs();
        Assert.NotNull(w.LeftTabs);
        Assert.Same(chatInput, w.ChatInput);
        Assert.Same(layerList, w.LayerList);
        Assert.Contains(w.GetVisualDescendants().OfType<ListBox>(),
            l => ReferenceEquals(l, layerList)); // 经典 tab0=图层，已挂回树
        Assert.Equal("保留态", chatInput.Text);
        Assert.Same(canvas, w.GetVisualDescendants().OfType<CadAgent.View.Controls.DrawingCanvas>().Single());

        w.ApplyLayout(UiLayout.Floating); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.LeftTabs);
        Assert.Same(chatInput, w.ChatInput);
        Assert.Same(layerList, w.LayerList);
        Assert.Contains(w.GetVisualDescendants().OfType<ListBox>(),
            l => ReferenceEquals(l, layerList)); // 悬浮默认卡 0=图层
        Assert.Equal("保留态", w.ChatInput!.Text);
        w.ActivatePanel(3); Dispatcher.UIThread.RunJobs();
        Assert.Contains(w.GetVisualDescendants().OfType<TextBox>(),
            t => ReferenceEquals(t, chatInput)); // 对话面板重新挂入浮卡且仍是同一实例
        Assert.Equal("保留态", chatInput.Text);
        Assert.Same(canvas, w.GetVisualDescendants().OfType<CadAgent.View.Controls.DrawingCanvas>().Single());
    }

    /// <summary>I-4③：经典态下经 LayoutCombo 真实选中「悬浮布局」→ 即时切换并持久化。</summary>
    [AvaloniaFact]
    public void Settings_ClassicLayout_ComboSelectFloating_AppliesAndPersists()
    {
        using var f = new UiFixture(UiLayout.Classic);
        var w = f.Window;
        w.ActivatePanel(6); // 设置
        Dispatcher.UIThread.RunJobs();
        Assert.NotNull(w.LayoutCombo);
        Assert.Equal(1, w.LayoutCombo!.SelectedIndex);
        w.LayoutCombo.SelectedIndex = 0;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(UiLayout.Floating, w.CurrentLayout);
        Assert.Null(w.LeftTabs);
        Assert.NotNull(w.RailHost);
        Assert.Equal(0, w.LayoutCombo.SelectedIndex);
        var loaded = UiLayoutStore.Load(f.ProjectDir);
        Assert.Equal(UiLayout.Floating, loaded.Layout);
        Assert.False(loaded.Corrupt);
    }

    /// <summary>I-4③ 对称路径：经典态保存失败 → 不崩、披露、保持经典且选中回滚到 1。</summary>
    [AvaloniaFact]
    public void Settings_ClassicLayout_LayoutSaveFailure_DisclosesAndRollsBack()
    {
        using var f = new UiFixture(UiLayout.Classic);
        var w = f.Window;
        w.ActivatePanel(6); // 设置
        Dispatcher.UIThread.RunJobs();
        string path = UiLayoutStore.PathOf(f.ProjectDir);
        File.Delete(path);
        Directory.CreateDirectory(path); // 占位为目录：Save 必抛
        w.LayoutCombo!.SelectedIndex = 0; // 改选悬浮 → 保存失败
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(UiLayout.Classic, w.CurrentLayout); // 不半切换
        Assert.NotNull(w.LeftTabs);
        Assert.Equal(1, w.LayoutCombo.SelectedIndex); // 选中回滚到实际布局
        Assert.NotNull(w.SettingsLayoutStatus);
        Assert.StartsWith("布局保存失败：", w.SettingsLayoutStatus!.Text);
        Assert.Equal(TokenColor("DangerBrush"), ((ISolidColorBrush)w.SettingsLayoutStatus.Foreground!).Color);
        w.SetLayoutForTest(UiLayout.Floating);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(UiLayout.Classic, w.CurrentLayout);
        Assert.NotNull(w.LeftTabs);
        Assert.Equal(1, w.LayoutCombo.SelectedIndex);
        Assert.StartsWith("布局保存失败：", w.SettingsLayoutStatus.Text);
    }

    /// <summary>
    /// M-1：悬浮未钉卡开时画布首击「收起并消费」——返回 true、卡关、不落锚点、Choice 不变；
    /// 钉住态同点击不拦截工具逻辑（落锚点）。
    /// </summary>
    [AvaloniaFact]
    public void CanvasFirstClick_WithUnpinnedCard_ConsumesWithoutAnchor_ButPinnedStillAnchors()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.DrawToolButton!.RaiseEvent(ClickArgs()); Dispatcher.UIThread.RunJobs();
        Assert.Equal(EditTool.Line, w.Edit!.ActiveTool);
        w.Canvas!.Select(0);
        Assert.Equal(0, w.Canvas.SelectedIndex);
        Assert.Equal(0, w.OpenCardPage); // 默认浮卡开

        bool consumed = w.Canvas.ToolClickHandler!(20, 20);
        Dispatcher.UIThread.RunJobs();
        Assert.True(consumed); // 消费本次点击
        Assert.Null(w.OpenCardPage);
        Assert.False(w.FloatingCard!.IsVisible);
        Assert.Null(w.Canvas.PendingPoint); // 未落锚点
        Assert.Equal(EditTool.Line, w.Edit.ActiveTool);
        Assert.Equal(0, w.Canvas.SelectedIndex);

        // 钉住态：同点击不收起卡、不拦截工具逻辑 → 落锚点
        w.OpenFromRail(3); w.PinToggle(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.PinnedPage);
        bool pinnedConsumed = w.Canvas.ToolClickHandler!(20, 20);
        Dispatcher.UIThread.RunJobs();
        Assert.True(pinnedConsumed);
        Assert.Equal(3, w.PinnedPage);
        Assert.True(w.FloatingCard.IsVisible);
        Assert.NotNull(w.Canvas.PendingPoint);
    }

    /// <summary>
    /// M-2：HandleEsc 返回语义——无卡 false；未钉开卡 true 且关闭；钉住 false 且不关；
    /// Unpin 后再 Esc true。
    /// </summary>
    [AvaloniaFact]
    public void HandleEsc_ReturnsConsumedOnlyForUnpinnedCard()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.CloseCard(); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.OpenCardPage);
        Assert.False(w.RaiseEscForTest()); // 无卡 → 不消费

        w.OpenFromRail(3); Dispatcher.UIThread.RunJobs();
        Assert.True(w.RaiseEscForTest()); // 未钉卡 → 关闭并消费
        Dispatcher.UIThread.RunJobs();
        Assert.Null(w.OpenCardPage);
        Assert.False(w.FloatingCard!.IsVisible);

        w.OpenFromRail(3); w.PinToggle(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.PinnedPage);
        Assert.False(w.RaiseEscForTest()); // 钉住卡 → 不消费、不关闭
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.PinnedPage);
        Assert.True(w.FloatingCard.IsVisible);

        w.PinToggle(); Dispatcher.UIThread.RunJobs(); // Unpin → 回未钉开卡
        Assert.Null(w.PinnedPage);
        Assert.Equal(3, w.OpenCardPage);
        Assert.True(w.RaiseEscForTest()); // Unpin 后再 Esc → 关闭并消费
        Dispatcher.UIThread.RunJobs();
        Assert.Null(w.OpenCardPage);
        Assert.False(w.FloatingCard.IsVisible);
    }

    /// <summary>M-3：rail 点当前钉住页 → Unpin 分支（回悬浮、画布恢复、chip 复位）。</summary>
    [AvaloniaFact]
    public void OpenFromRail_OnPinnedPage_UnpinsToFloating()
    {
        using var f = new UiFixture();
        var w = f.Window;
        var canvas = w.GetVisualDescendants().OfType<CadAgent.View.Controls.DrawingCanvas>().Single();
        w.OpenFromRail(3); w.PinToggle(); Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.PinnedPage);
        Assert.Equal(412, canvas.Margin.Left);
        Assert.Equal("取消钉住", w.PinButton!.Content);

        w.OpenFromRail(3); Dispatcher.UIThread.RunJobs(); // 同页 rail 点击 → 取消钉住回悬浮
        Assert.Null(w.PinnedPage);
        Assert.Equal(3, w.OpenCardPage);
        Assert.True(w.FloatingCard!.IsVisible);
        Assert.Equal(0, canvas.Margin.Left);
        Assert.Equal("钉住", w.PinButton.Content);
    }

    /// <summary>M-3：无卡时 PinToggle 为 no-op（不开卡、不钉、不改状态）。</summary>
    [AvaloniaFact]
    public void PinToggle_WithoutCard_IsNoOp()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.CloseCard(); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.OpenCardPage);
        Assert.Null(w.PinnedPage);
        w.PinToggle(); Dispatcher.UIThread.RunJobs();
        Assert.Null(w.PinnedPage);
        Assert.Null(w.OpenCardPage);
        Assert.False(w.FloatingCard!.IsVisible);
    }

    /// <summary>
    /// M-3：越界目标不抛不改状态——悬浮 ActivatePanel(-1/10)、OpenFromRail(99/-1)；
    /// 经典 ActivatePanel(7/99) 与 OpenFromRail(99/-1)。
    /// </summary>
    [AvaloniaFact]
    public void OutOfRange_PanelAndRailTargets_AreIgnored_NoThrow()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.CloseCard(); Dispatcher.UIThread.RunJobs();
        Exception? ex = Record.Exception(() =>
        {
            w.ActivatePanel(-1); w.ActivatePanel(10);
            w.OpenFromRail(99); w.OpenFromRail(-1);
        });
        Assert.Null(ex);
        Dispatcher.UIThread.RunJobs();
        Assert.Null(w.OpenCardPage);
        Assert.Null(w.PinnedPage);
        Assert.False(w.FloatingCard!.IsVisible);

        w.OpenFromRail(3); Dispatcher.UIThread.RunJobs();
        ex = Record.Exception(() =>
        {
            w.ActivatePanel(-1); w.ActivatePanel(10);
            w.OpenFromRail(99); w.OpenFromRail(-1);
        });
        Assert.Null(ex);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w.OpenCardPage); // 原状态保持
        Assert.Null(w.PinnedPage);
        Assert.True(w.FloatingCard.IsVisible);

        using var f2 = new UiFixture(UiLayout.Classic);
        var w2 = f2.Window;
        w2.ActivatePanel(3); Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w2.LeftTabs!.SelectedIndex);
        ex = Record.Exception(() =>
        {
            w2.ActivatePanel(7); w2.ActivatePanel(99); w2.ActivatePanel(-1);
            w2.OpenFromRail(99); w2.OpenFromRail(-1);
        });
        Assert.Null(ex);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(3, w2.LeftTabs.SelectedIndex); // 越界不动选中项
        Assert.Null(w2.PinnedPage);
        Assert.Null(w2.OpenCardPage);
    }

    /// <summary>
    /// M-4：LayoutCombo 非法索引（-1）→ 处理器回滚到 0，不写盘、不重建（同 FloatingCard 引用）。
    /// 注：Avalonia 11.3.2 下直接赋 SelectedIndex=-1 的 SelectionChanged 内再改索引会被
    /// selection model 覆盖（见 strengthen-report），故以非法索引态 + SelectionChanged 路由事件
    /// 驱动同一处理器分支。
    /// </summary>
    [AvaloniaFact]
    public void Settings_LayoutCombo_InvalidIndex_RollsBackWithoutSaveOrRebuild()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.ActivatePanel(6); // 设置
        Dispatcher.UIThread.RunJobs();
        var cardBefore = w.FloatingCard;
        Assert.NotNull(cardBefore);
        string path = UiLayoutStore.PathOf(f.ProjectDir);
        File.Delete(path);
        w.LayoutCombo!.SelectedIndex = -1; // 进入非法索引态
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(-1, w.LayoutCombo.SelectedIndex);
        w.LayoutCombo.RaiseEvent(new SelectionChangedEventArgs(
            Avalonia.Controls.Primitives.SelectingItemsControl.SelectionChangedEvent,
            new List<object>(), Array.Empty<object>()));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, w.LayoutCombo.SelectedIndex); // 回滚到实际布局
        Assert.Equal(UiLayout.Floating, w.CurrentLayout);
        Assert.Null(w.LeftTabs);
        Assert.Same(cardBefore, w.FloatingCard); // 未重建
        Assert.False(File.Exists(path)); // 未写盘
    }

    /// <summary>
    /// M-4：SelectionChanged 事件目标 == 当前布局（构造：直接 ApplyLayout 后 combo 选中与
    /// 当前布局错位）→ 同目标守卫 no-op：不保存、不重建。
    /// </summary>
    [AvaloniaFact]
    public void Settings_LayoutCombo_TargetEqualsCurrent_IsNoOp_NoSaveNoRebuild()
    {
        using var f = new UiFixture();
        var w = f.Window;
        w.ActivatePanel(6); // 设置
        Dispatcher.UIThread.RunJobs();
        w.ApplyLayout(UiLayout.Classic); // 绕过 combo：当前经典，combo 仍选中 0
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(UiLayout.Classic, w.CurrentLayout);
        Assert.Equal(0, w.LayoutCombo!.SelectedIndex);
        var tabsBefore = w.LeftTabs;
        Assert.NotNull(tabsBefore);
        string path = UiLayoutStore.PathOf(f.ProjectDir);
        File.Delete(path);
        w.LayoutCombo.SelectedIndex = 1; // 事件触发：target=Classic == CurrentLayout → no-op
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(UiLayout.Classic, w.CurrentLayout);
        Assert.Same(tabsBefore, w.LeftTabs); // 未重建
        Assert.False(File.Exists(path)); // 未写盘
    }

    /// <summary>M-5：对话轮在途（ChatBusy）→ PickDrawTool（真实选项点击与直接入口）被结构闸拦截，取消后恢复。</summary>
    [AvaloniaFact]
    public async Task ChatBusy_GatesPickDrawTool_AndRecoversAfterCancel()
    {
        string dxfPath = DxfFixture.CreateTempDxf(doc => doc.Entities.Add(new ACadSharp.Entities.Line
        { StartPoint = new CSMath.XYZ(0, 0, 0), EndPoint = new CSMath.XYZ(10, 0, 0) }));
        string projectDir = Path.Combine(Path.GetTempPath(), "cadagent-uichatbusy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(projectDir);
        var vm = new MainViewModel(dxfPath, projectDir);
        Assert.Null(vm.ErrorMessage);
        var blocking = new BlockingLlm();
        var chatVm = new ChatViewModel(vm.Session, projectDir, vm.SkillDirs,
            clientOverride: blocking, profileOverride: ChatLocalProfile());
        var w = new MainWindow(vm, chat: chatVm);
        w.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            Assert.Equal("直线", w.DrawToolButton!.Content);
            Assert.Equal(EditTool.Select, w.Edit!.ActiveTool);
            w.ChatInput!.Text = "算一下";
            w.ChatSendButton!.RaiseEvent(ClickArgs());
            await blocking.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Dispatcher.UIThread.RunJobs();
            Assert.True(chatVm.IsBusy);

            // 真实选项点击路径（RaiseEvent 绕过禁用态）→ 结构闸拦截
            w.DrawToolChevronButton!.RaiseEvent(ClickArgs()); Dispatcher.UIThread.RunJobs();
            w.DrawPolylineOption!.RaiseEvent(ClickArgs()); Dispatcher.UIThread.RunJobs();
            Assert.Equal("直线", w.DrawToolButton.Content);
            Assert.Equal(EditTool.Select, w.Edit.ActiveTool);
            // 直接入口同口径
            w.PickDrawTool(EditTool.Rect); Dispatcher.UIThread.RunJobs();
            Assert.Equal("直线", w.DrawToolButton.Content);
            Assert.Equal(EditTool.Select, w.Edit.ActiveTool);

            // 取消在途轮 → 恢复
            w.ChatCancelButton!.RaiseEvent(ClickArgs());
            for (int i = 0; i < 100 && chatVm.IsBusy; i++) await Task.Delay(50);
            Dispatcher.UIThread.RunJobs();
            Assert.False(chatVm.IsBusy);
            w.PickDrawTool(EditTool.Rect); Dispatcher.UIThread.RunJobs();
            Assert.Equal(EditTool.Rect, w.Edit.ActiveTool);
            Assert.Equal("矩形", w.DrawToolButton.Content);
        }
        finally
        {
            w.Close();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { File.Delete(dxfPath); } catch { }
            try { Directory.Delete(projectDir, true); } catch { }
        }
    }

    /// <summary>M-5：diff 加载在途（_diffBusy，经会话闸阻塞 BuildDiff）→ PickDrawTool 被结构闸拦截，完成后恢复。</summary>
    [AvaloniaFact]
    public async Task DiffBusy_GatesPickDrawTool_AndRecoversAfterLoad()
    {
        string projectDir = Path.Combine(Path.GetTempPath(), "cadagent-uidiffbusy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(projectDir, ".cadagent"));
        string dxfPath = DxfFixture.CreateTempDxf(doc => doc.Entities.Add(new ACadSharp.Entities.Line
        { StartPoint = new CSMath.XYZ(0, 0, 0), EndPoint = new CSMath.XYZ(100, 0, 0) }));
        try
        {
            var session = DrawingSession.Load(dxfPath);
            using (var seedAudit = new SqliteAuditStore(Path.Combine(projectDir, ".cadagent", "audit.db")))
            {
                var snapshots = new SnapshotStore(Path.Combine(projectDir, ".cadagent", "snapshots"));
                var engine = new StepEngine(seedAudit, snapshots,
                    new FixedIdentity(new OperatorIdentity("tester", Role.Draw)),
                    new RoleChecker(), HandlerRegistry.All());
                using var doc = JsonDocument.Parse("""{"x1":0,"y1":60,"x2":100,"y2":60}""");
                engine.Run(new StepPlan("p1", new[] { new StepSpec("add-line", doc.RootElement.Clone()) }),
                    session, "s1");
            }
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

            var gate = new SemaphoreSlim(1, 1);
            var vm = new MainViewModel(dxfPath, projectDir);
            Assert.Null(vm.ErrorMessage);
            var w = new MainWindow(vm, sessionGate: gate);
            w.Show();
            Dispatcher.UIThread.RunJobs();
            try
            {
                w.ActivatePanel(8); // 审计
                Dispatcher.UIThread.RunJobs();
                Assert.NotNull(w.AuditList);
                Assert.True(w.AuditList!.ItemCount > 0);
                w.AuditList.SelectedIndex = 0; // 选中事务（Diff 未开 → 不触发加载）
                Dispatcher.UIThread.RunJobs();
                Assert.NotNull(w.Audit!.SelectedTxId);

                gate.Wait(); // 持闸：BuildDiff 的会话闸阻塞 → diff 在途
                w.DiffToggle!.IsChecked = true;
                Dispatcher.UIThread.RunJobs();
                Assert.False(w.DiffToggle.IsEnabled); // _diffBusy 已确立

                w.PickDrawTool(EditTool.Rect); Dispatcher.UIThread.RunJobs();
                Assert.Equal("直线", w.DrawToolButton!.Content);
                Assert.NotEqual(EditTool.Rect, w.Edit!.ActiveTool);

                gate.Release();
                for (int i = 0; i < 200 && !w.DiffToggle.IsEnabled; i++)
                {
                    await Task.Delay(20);
                    Dispatcher.UIThread.RunJobs();
                }
                Assert.True(w.DiffToggle.IsEnabled);
                w.PickDrawTool(EditTool.Rect); Dispatcher.UIThread.RunJobs();
                Assert.Equal(EditTool.Rect, w.Edit.ActiveTool);
                Assert.Equal("矩形", w.DrawToolButton.Content);
            }
            finally
            {
                if (gate.CurrentCount == 0) gate.Release();
                w.Close();
            }
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { File.Delete(dxfPath); } catch { }
            try { Directory.Delete(projectDir, true); } catch { }
        }
    }

    private static ProviderProfile ChatLocalProfile() => new(
        "local", "http://localhost:11434/v1", "fake-model",
        VisionCapable: false, DataPolicy.LocalOnly, new ProfileLimits());

    /// <summary>阻塞路由 LLM（镜像 ChatPanelHeadlessTests.BlockingLlm）：调用即挂起至 ct 取消。</summary>
    private sealed class BlockingLlm : ILlmClient
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task<ChatResponse> ChatAsync(ChatRequest request, CancellationToken ct = default)
        {
            Entered.TrySetResult();
            try { await Task.Delay(Timeout.Infinite, ct); }
            catch (OperationCanceledException) { throw; }
            return new ChatResponse("", new TokenUsage(0, 0), "fake");
        }
        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<string>>(new[] { "fake" });
    }

    private sealed class FixedIdentity : IIdentityProvider
    {
        public FixedIdentity(OperatorIdentity id) => Current = id;
        public OperatorIdentity Current { get; }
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
