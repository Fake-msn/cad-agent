using System.Text.Json;
using ACadSharp.Entities;
using ACadSharp.Objects;
using ACadSharp.Tables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CadAgent.Core;
using CadAgent.Data.Tests;
using CadAgent.View.Controls;
using CadAgent.View.Rendering;
using CadAgent.View.Services;
using CadAgent.View.ViewModels;
using CSMath;
using Point = Avalonia.Point; // ACadSharp.Entities.Point 冲突

namespace CadAgent.View.Tests;

/// <summary>
/// 项2 Plan-2 Task 5 headless：布局幅面纸面空间编辑（移动/删除/改层/纸面新建线·字/改文字）、
/// 块子图元模式关拒绝、视口框只读回归、跨空间两击拒绝、纸面 Undo 还原。
/// 夹具：模型近线（视口内）+ 远线；布局1 视口（Center(500,350) 600×400 / viewHeight 200
/// → s=2，PaperRect (200,150)-(800,550)）+ 纸面线 (100,100)-(200,100) + 纸面标题块
/// Insert（属性「图名」=旧图名 @ (300,620)，字高 10）。纸面编辑参数断言含 space/layout。
/// 全部点击点落在内容 bounds 内（Fit 保证可见）且按空间区分：纸面点 x&lt;200 或 y&gt;550。
/// </summary>
public class PaperEditHeadlessTests
{
    private const string LayoutName = "布局1";

    private static string UniqueProjectDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cadagent-paper-ui-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    /// <param name="twist">视口 TwistAngle（弧度）：非 0 时布局仍登记（尺寸合法）但纸→模型不可映射；
    /// 纸面分支不经 CanMapModel，故纸面读写路径必须照常。</param>
    private static string PaperDxf(bool blockChild = false, string? extraLayer = null, double twist = 0)
        => DxfFixture.CreateTempDxf(doc =>
        {
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(50, 0, 0) });
            doc.Entities.Add(new Line { StartPoint = new XYZ(5000, 5000, 0), EndPoint = new XYZ(6000, 5000, 0) });
            if (extraLayer is not null) doc.Layers.Add(new Layer(extraLayer));
            if (blockChild)
            {
                var child = new BlockRecord("LUM_CHILD");
                child.Entities.Add(new Line { StartPoint = new XYZ(19, 19, 0), EndPoint = new XYZ(21, 21, 0) });
                doc.BlockRecords.Add(child);
                doc.Entities.Add(new Insert(child) { InsertPoint = new XYZ(20, 20, 0) });
            }
            var titleBlock = new BlockRecord("TB_TITLE");
            doc.BlockRecords.Add(titleBlock);
            var lumBlock = new BlockRecord("LUM_P"); // 纸面插块目标（点工具路径）
            lumBlock.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1, 0, 0) });
            doc.BlockRecords.Add(lumBlock);
            var layout = new Layout(LayoutName);
            doc.Layouts.Add(layout);
            layout.AddViewport(new Viewport
            {
                Center = new XYZ(500, 350, 0),
                Width = 600,
                Height = 400,
                ViewTarget = new XYZ(0, 0, 0),
                ViewHeight = 200,
                TwistAngle = twist,
            });
            layout.AssociatedBlock!.Entities.Add(
                new Line { StartPoint = new XYZ(100, 100, 0), EndPoint = new XYZ(200, 100, 0) });
            var title = new Insert(titleBlock) { InsertPoint = new XYZ(300, 620, 0) };
            var attr = new AttributeEntity { Tag = "图名", Value = "旧图名", Height = 10 };
            attr.InsertPoint = new XYZ(300, 620, 0);
            attr.AlignmentPoint = new XYZ(300, 620, 0);
            title.Attributes.Add(attr);
            layout.AssociatedBlock.Entities.Add(title);
        });

    private sealed class FixedIdentity : IIdentityProvider
    {
        public FixedIdentity(OperatorIdentity id) => Current = id;
        public OperatorIdentity Current { get; }
    }

    private static FixedIdentity DrawIdentity() => new(new OperatorIdentity("tester", Role.Draw));

    private static (MainWindow Window, string Path, string ProjectDir) Show(string dxfPath)
    {
        string projectDir = UniqueProjectDir();
        // UI 重设计：本组用例按窗口坐标点击画布并依赖经典停靠几何；显式落盘经典布局偏好
        // （悬浮布局为默认且浮卡会消费首次画布点击——布局壳行为由 UiShellTests 覆盖）。
        UiLayoutStore.Save(projectDir, UiLayout.Classic);
        var vm = new MainViewModel(dxfPath, projectDir);
        Assert.Null(vm.ErrorMessage);
        var window = new MainWindow(vm, DrawIdentity());
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, dxfPath, projectDir);
    }

    private static void Cleanup(MainWindow window, string path, string projectDir)
    {
        window.Close();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); // 编辑测试惰性建库，释放文件句柄
        File.Delete(path);
        if (Directory.Exists(projectDir)) Directory.Delete(projectDir, true);
    }

    private static Button ToolButton(MainWindow window, string label)
    {
        // 工具栏内查找优先（「删除」等文案在设置面板也有同名按钮）。
        Button? toolbar = window.EditToolbar?.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b is not CheckBox && (b.Content as string) == label);
        return toolbar ?? window.GetVisualDescendants().OfType<Button>()
            .First(b => b is not CheckBox && (b.Content as string) == label);
    }

    private static void ClickCanvasAtWorld(MainWindow window, double wx, double wy)
    {
        DrawingCanvas canvas = window.GetVisualDescendants().OfType<DrawingCanvas>().Single();
        (double sx, double sy) = window.Canvas!.WorldToScreen(wx, wy);
        Point p = canvas.TranslatePoint(new Point(sx, sy), window)!.Value;
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>触发编辑的 UI 动作并等待 EditCompleted（同 SheetSelector 夹具：Background 优先级确保清 busy 先跑）。</summary>
    private static async Task ActAndWaitForEditAsync(MainWindow window, Action action)
    {
        var tcs = new TaskCompletionSource();
        void Handler() => Dispatcher.UIThread.Post(() => tcs.TrySetResult(), DispatcherPriority.Background);
        window.Edit!.EditCompleted += Handler;
        try
        {
            action();
            await tcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Dispatcher.UIThread.RunJobs();
        }
        finally { window.Edit.EditCompleted -= Handler; }
    }

    private static void SelectLayoutSheet(MainWindow window)
    {
        window.SheetSelector!.SelectedIndex = 1;
        Dispatcher.UIThread.RunJobs();
    }

    private static int PaperLineIndex(MainWindow window) =>
        window.Canvas!.Items.ToList().FindIndex(i =>
            i.Space == RenderSpace.PaperSpace && !i.Locked && Math.Abs(i.Points[0].X - 100) < 1e-6);

    private static Line SavedPaperLine(CadAgent.Data.DrawingSession saved) =>
        saved.Doc.Layouts.First(l => l.Name == LayoutName)
            .AssociatedBlock!.Entities.OfType<Line>().Single();

    private static Insert SavedTitleInsert(CadAgent.Data.DrawingSession saved) =>
        saved.Doc.Layouts.First(l => l.Name == LayoutName)
            .AssociatedBlock!.Entities.OfType<Insert>().Single();

    private static int PaperAttributeIndex(MainWindow window) =>
        window.Canvas!.Items.ToList().FindIndex(i => i.AttributeTag == "图名");

    private static JsonElement Params(AuditRecord record) =>
        JsonDocument.Parse(record.Entry.ParamsJson).RootElement;

    /// <summary>Step 审计 params 含 space="paper"+layout（纸面写参数无旁路证据）。</summary>
    private static void AssertPaperScopeAudited(string projectDir, string kind)
    {
        using var audit = new SqliteAuditStore(Path.Combine(projectDir, ".cadagent", "audit.db"));
        AuditRecord step = Assert.Single(audit.ReadAll(), r =>
            r.Entry.Kind == "step" && Params(r).GetProperty("Kind").GetString() == kind);
        JsonElement p = Params(step).GetProperty("Params");
        Assert.Equal("paper", p.GetProperty("space").GetString());
        Assert.Equal(LayoutName, p.GetProperty("layout").GetString());
    }

    // ---- 1. 纸面线 Move：纸面增量原值（不 ÷s），模型不变，恰一 tx ----

    [AvaloniaFact]
    public async Task PaperLine_Move_WritesPaperDelta_ModelUntouched_OneTx()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf());
        try
        {
            SelectLayoutSheet(window);
            ToolButton(window, "移动").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            ClickCanvasAtWorld(window, 150, 100); // 命中纸面线 → 选中 + 基准 (100,100)
            Assert.NotNull(window.Canvas!.SelectedHandle);
            await ActAndWaitForEditAsync(window, () => ClickCanvasAtWorld(window, 250, 250)); // 空点 → (+150,+150)

            Assert.Null(window.Edit!.ErrorMessage);
            Assert.Single(window.Edit.RecentTxIds);

            var saved = CadAgent.Data.DrawingSession.Load(path);
            Line moved = SavedPaperLine(saved);
            Assert.Equal(250, moved.StartPoint.X, 6);
            Assert.Equal(250, moved.StartPoint.Y, 6);
            Assert.Equal(350, moved.EndPoint.X, 6);
            // 模型近线未动（纸面增量不得经 ÷s 落到模型）
            Assert.Contains(saved.Doc.Entities.OfType<Line>(),
                l => Math.Abs(l.StartPoint.X) < 1e-6 && Math.Abs(l.EndPoint.X - 50) < 1e-6);
            AssertPaperScopeAudited(projectDir, "move-entity");
        }
        finally { Cleanup(window, path, projectDir); }
    }

    // ---- 2. 纸面线 Delete：确认后落盘消失，恰一 tx ----

    [AvaloniaFact]
    public async Task PaperLine_Delete_Confirmed_RemovesPaperOnly_OneTx()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf());
        try
        {
            SelectLayoutSheet(window);
            int index = PaperLineIndex(window);
            Assert.True(index >= 0);

            ToolButton(window, "删除").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            window.Canvas!.Select(index);
            window.ConfirmDeleteOverride = _ => Task.FromResult(true);
            await ActAndWaitForEditAsync(window, () =>
                ToolButton(window, "删除").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));

            Assert.Null(window.Edit!.ErrorMessage);
            Assert.Single(window.Edit.RecentTxIds);
            var saved = CadAgent.Data.DrawingSession.Load(path);
            Assert.Empty(saved.Doc.Layouts.First(l => l.Name == LayoutName)
                .AssociatedBlock!.Entities.OfType<Line>()); // 纸面线消失
            Assert.Equal(2, saved.Doc.Entities.OfType<Line>().Count()); // 模型两线保留
            AssertPaperScopeAudited(projectDir, "delete-entity");
        }
        finally { Cleanup(window, path, projectDir); }
    }

    // ---- 3. 纸面线 ChangeLayer：落盘层名变，模型不变 ----

    [AvaloniaFact]
    public async Task PaperLine_ChangeLayer_WritesPaperLayer_Tx()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf(extraLayer: "W-墙体"));
        try
        {
            SelectLayoutSheet(window);
            ToolButton(window, "改图层").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            int index = PaperLineIndex(window);
            Assert.True(index >= 0);
            window.Canvas!.Select(index);
            Assert.Contains("W-墙体", window.EditLayerSelector!.ItemsSource!.Cast<string>());

            await ActAndWaitForEditAsync(window, () =>
                window.EditLayerSelector.SelectedItem = "W-墙体");

            Assert.Null(window.Edit!.ErrorMessage);
            Assert.Single(window.Edit.RecentTxIds);
            var saved = CadAgent.Data.DrawingSession.Load(path);
            Assert.Equal("W-墙体", SavedPaperLine(saved).Layer.Name);
            Assert.All(saved.Doc.Entities.OfType<Line>(), l => Assert.Equal("0", l.Layer.Name));
            AssertPaperScopeAudited(projectDir, "change-layer");
        }
        finally { Cleanup(window, path, projectDir); }
    }

    // ---- 4. 视口外 Line 两击 → 纸面新线（space/layout 审计，模型实体数不变）----

    [AvaloniaFact]
    public async Task LineToolOutsideViewport_WritesPaperLine_ModelCountUnchanged()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf());
        try
        {
            SelectLayoutSheet(window);
            ToolButton(window, "直线").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            ClickCanvasAtWorld(window, 150, 300); // 视口外纸面（x<200）→ 预览锚点
            Assert.NotNull(window.Canvas!.PendingPoint);
            await ActAndWaitForEditAsync(window, () => ClickCanvasAtWorld(window, 700, 600));

            Assert.Null(window.Edit!.ErrorMessage);
            Assert.Single(window.Edit.RecentTxIds);
            var saved = CadAgent.Data.DrawingSession.Load(path);
            var added = Assert.Single(saved.Doc.Layouts.First(l => l.Name == LayoutName)
                .AssociatedBlock!.Entities.OfType<Line>(), l => Math.Abs(l.StartPoint.X - 150) < 1e-6);
            Assert.Equal(300, added.StartPoint.Y, 6);
            Assert.Equal(700, added.EndPoint.X, 6);
            Assert.Equal(600, added.EndPoint.Y, 6);
            Assert.Equal(2, saved.Doc.Entities.OfType<Line>().Count()); // 模型实体数不变
            // 纸面坐标原值渲染（不套逆映射）
            Assert.Contains(window.Canvas.Items, i => i.Kind == RenderKind.Line
                && Math.Abs(i.Points[0].X - 150) < 1e-6 && Math.Abs(i.Points[1].X - 700) < 1e-6);
            AssertPaperScopeAudited(projectDir, "add-line");
        }
        finally { Cleanup(window, path, projectDir); }
    }

    // ---- 5. 视口外 Text → 纸面文字（纸面单位字高）----

    [AvaloniaFact]
    public async Task TextToolOutsideViewport_WritesPaperText()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf());
        try
        {
            SelectLayoutSheet(window);
            ToolButton(window, "文字").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            window.EditTextInput!.Text = "纸面字";
            window.TextHeightInput!.Text = "12"; // 纸面单位字高（不做换算）
            await ActAndWaitForEditAsync(window, () => ClickCanvasAtWorld(window, 700, 600));

            Assert.Null(window.Edit!.ErrorMessage);
            Assert.Single(window.Edit.RecentTxIds);
            var saved = CadAgent.Data.DrawingSession.Load(path);
            var text = Assert.Single(saved.Doc.Layouts.First(l => l.Name == LayoutName)
                .AssociatedBlock!.Entities.OfType<TextEntity>());
            Assert.Equal("纸面字", text.Value);
            Assert.Equal(12, text.Height, 6); // 落盘字高 = 输入值（纸面单位不换算）
            Assert.Equal(700, text.InsertPoint.X, 6);
            Assert.Equal(600, text.InsertPoint.Y, 6);
            Assert.Empty(saved.Doc.Entities.OfType<TextEntity>()); // 模型空间未写
            var item = Assert.Single(window.Canvas!.Items, i => i.Kind == RenderKind.Text && i.Text == "纸面字");
            Assert.Equal(700, item.Points[0].X, 6);
            AssertPaperScopeAudited(projectDir, "add-text");
        }
        finally { Cleanup(window, path, projectDir); }
    }

    // ---- 6. 改文字：纸面标题属性 → ATTRIB.Value 变 + 渲染文本更新 ----

    [AvaloniaFact]
    public async Task SetText_PaperAttribute_UpdatesValueAndRender()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf());
        try
        {
            SelectLayoutSheet(window);
            ToolButton(window, "改文字").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(EditTool.SetText, window.Edit!.ActiveTool);
            window.EditTextInput!.Text = "新图名";
            await ActAndWaitForEditAsync(window, () => ClickCanvasAtWorld(window, 305, 625)); // 属性文字盒内（(300,620)+盒 18×10，留边距防缩放）

            Assert.Null(window.Edit.ErrorMessage);
            Assert.Single(window.Edit.RecentTxIds);
            var saved = CadAgent.Data.DrawingSession.Load(path);
            var attr = Assert.Single(saved.Doc.Layouts.First(l => l.Name == LayoutName)
                .AssociatedBlock!.Entities.OfType<Insert>().Single().Attributes);
            Assert.Equal("新图名", attr.Value);
            // RefreshAfterEdit 重建纸面：画布属性文本随之更新
            var item = Assert.Single(window.Canvas!.Items, i => i.AttributeTag == "图名");
            Assert.Equal("新图名", item.Text);
        }
        finally { Cleanup(window, path, projectDir); }
    }

    // ---- 6b. 纸面属性项 Delete / Move：实例级（Insert 保留原位）I1 纸面回归 ----

    [AvaloniaFact]
    public async Task PaperAttribute_Delete_RemovesAttrib_InsertKept_OneTx()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf());
        try
        {
            SelectLayoutSheet(window);
            int index = PaperAttributeIndex(window);
            Assert.True(index >= 0);
            ToolButton(window, "删除").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            window.Canvas!.Select(index);
            window.ConfirmDeleteOverride = _ => Task.FromResult(true);
            await ActAndWaitForEditAsync(window, () =>
                ToolButton(window, "删除").RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));

            Assert.Null(window.Edit!.ErrorMessage);
            Assert.Single(window.Edit.RecentTxIds);
            var saved = CadAgent.Data.DrawingSession.Load(path);
            Assert.Empty(SavedTitleInsert(saved).Attributes); // 仅 ATTRIB 移除
            Assert.Contains(SavedTitleInsert(saved), saved.Doc.Layouts.First(l => l.Name == LayoutName)
                .AssociatedBlock!.Entities); // 父 Insert 保留
            AssertPaperScopeAudited(projectDir, "delete-entity");
        }
        finally { Cleanup(window, path, projectDir); }
    }

    [AvaloniaFact]
    public async Task PaperAttribute_Move_WritesPaperDelta_InsertUnchanged()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf());
        try
        {
            SelectLayoutSheet(window);
            ToolButton(window, "移动").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            ClickCanvasAtWorld(window, 305, 625); // 命中属性文字（盒内）→ 选中 + 基准 (300,620)
            Assert.NotNull(window.Canvas!.SelectedHandle);
            Assert.Contains(":attr:", window.Canvas.SelectedHandle);

            await ActAndWaitForEditAsync(window, () => ClickCanvasAtWorld(window, 405, 620)); // 纸面增量 +105

            Assert.Null(window.Edit!.ErrorMessage);
            Assert.Single(window.Edit.RecentTxIds);
            var saved = CadAgent.Data.DrawingSession.Load(path);
            Insert insert = SavedTitleInsert(saved);
            AttributeEntity attr = Assert.Single(insert.Attributes);
            Assert.Equal(405, attr.InsertPoint.X, 6);
            Assert.Equal(405, attr.AlignmentPoint.X, 6); // AlignmentPoint 与 InsertPoint 同施增量
            Assert.Equal(300, insert.InsertPoint.X, 6); // 父 Insert 原位
            AssertPaperScopeAudited(projectDir, "move-entity");
        }
        finally { Cleanup(window, path, projectDir); }
    }

    // ---- 6c. Undo：纸面属性改文字经整文档快照回滚（盘上值还原） ----

    [AvaloniaFact]
    public async Task UndoAfterPaperAttributeSetText_RestoresOnDiskValue()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf());
        try
        {
            SelectLayoutSheet(window);
            ToolButton(window, "改文字").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            window.EditTextInput!.Text = "新图名";
            await ActAndWaitForEditAsync(window, () => ClickCanvasAtWorld(window, 305, 625)); // 盒内点（同上）

            Assert.Null(window.Edit!.ErrorMessage);
            Assert.Single(window.Edit.RecentTxIds);
            Assert.Equal("新图名", Assert.Single(
                SavedTitleInsert(CadAgent.Data.DrawingSession.Load(path)).Attributes).Value);

            await ActAndWaitForEditAsync(window, () =>
                window.UndoButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));

            Assert.Null(window.Edit.ErrorMessage);
            Assert.Empty(window.Edit.RecentTxIds);
            Assert.Equal("旧图名", Assert.Single(
                SavedTitleInsert(CadAgent.Data.DrawingSession.Load(path)).Attributes).Value); // 盘上值还原
        }
        finally { Cleanup(window, path, projectDir); }
    }

    // ---- 7. 块内子图元：子图元模式关 → Move/Delete 拒绝（提示开启模式），无 tx ----

    [AvaloniaFact]
    public void BlockChild_MoveAndDelete_ToggleOff_ShowsEnableHint_NoTx()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf(blockChild: true));
        try
        {
            SelectLayoutSheet(window);
            int index = window.Canvas!.Items.ToList().FindIndex(i =>
                i.BlockName is not null && i.Space == RenderSpace.ModelSpace && !i.Locked);
            Assert.True(index >= 0, "夹具块子图元未入视口");

            // Move：首击命中块子图元 → 守卫拒绝（不选中、不落基准）
            ToolButton(window, "移动").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            ClickCanvasAtWorld(window, 578, 428); // 子线纸面位置 = s·(insert(20,20)+子(19,19)) + center = (578,428)
            Assert.Null(window.Canvas.SelectedHandle);
            Assert.True(window.EditError!.IsVisible);
            Assert.Contains("块子图元需开启「子图元」模式（全实例生效）", window.EditError.Text);
            Assert.Empty(window.Edit!.RecentTxIds);

            // Delete：选中块子图元 → 守卫先于确认拒绝
            ToolButton(window, "删除").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            window.Canvas.Select(index);
            bool confirmInvoked = false;
            window.ConfirmDeleteOverride = _ => { confirmInvoked = true; return Task.FromResult(true); };
            ToolButton(window, "删除").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.False(confirmInvoked);
            Assert.Contains("块子图元需开启「子图元」模式（全实例生效）", window.EditError!.Text);
            Assert.Empty(window.Edit.RecentTxIds);
            Assert.False(File.Exists(Path.Combine(projectDir, ".cadagent", "audit.db")));
        }
        finally { Cleanup(window, path, projectDir); }
    }

    // ---- 8. 视口框 Delete：既有「视口边框只读」（回归）----

    [AvaloniaFact]
    public void ViewportFrame_Delete_StillRefused()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf());
        try
        {
            SelectLayoutSheet(window);
            ToolButton(window, "删除").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            int frameIndex = window.Canvas!.Items.ToList().FindIndex(i => i.Locked);
            Assert.True(frameIndex >= 0);
            window.Canvas.Select(frameIndex);
            bool confirmInvoked = false;
            window.ConfirmDeleteOverride = _ => { confirmInvoked = true; return Task.FromResult(true); };
            ToolButton(window, "删除").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.False(confirmInvoked);
            Assert.True(window.EditError!.IsVisible);
            Assert.Contains("视口边框只读", window.EditError.Text);
            Assert.Empty(window.Edit!.RecentTxIds);
        }
        finally { Cleanup(window, path, projectDir); }
    }

    // ---- 9. Undo 一次纸面编辑 → 纸面还原 ----

    [AvaloniaFact]
    public async Task UndoAfterPaperMove_RestoresPaper()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf());
        try
        {
            SelectLayoutSheet(window);
            ToolButton(window, "移动").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            ClickCanvasAtWorld(window, 150, 100);
            await ActAndWaitForEditAsync(window, () => ClickCanvasAtWorld(window, 250, 250));
            Assert.Single(window.Edit!.RecentTxIds);
            Assert.Equal(250, SavedPaperLine(CadAgent.Data.DrawingSession.Load(path)).StartPoint.X, 6);

            await ActAndWaitForEditAsync(window, () =>
                window.UndoButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)));

            Assert.Null(window.Edit.ErrorMessage);
            Assert.Empty(window.Edit.RecentTxIds);
            Assert.Equal(100, SavedPaperLine(CadAgent.Data.DrawingSession.Load(path)).StartPoint.X, 6);
            Assert.Equal(100, Assert.Single(window.Canvas!.Items,
                i => i.Space == RenderSpace.PaperSpace && !i.Locked && i.Kind == RenderKind.Line).Points[0].X, 6);
        }
        finally { Cleanup(window, path, projectDir); }
    }

    // ---- 10. 跨空间两击（模型→纸面）：拒绝且无 tx（回归）----

    [AvaloniaFact]
    public void CrossSpaceTwoClicks_ModelThenPaper_Refused_NoTx()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf());
        try
        {
            SelectLayoutSheet(window);
            int before = window.Canvas!.Items.Count;
            ToolButton(window, "直线").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            ClickCanvasAtWorld(window, 500, 350); // 视口内 → 模型锚点
            Assert.NotNull(window.Canvas.PendingPoint);
            ClickCanvasAtWorld(window, 150, 300); // 视口外纸面 → 跨空间
            Assert.Null(window.Canvas.PendingPoint);
            Assert.True(window.EditError!.IsVisible);
            Assert.Contains("跨空间", window.EditError.Text);
            Assert.Empty(window.Edit!.RecentTxIds);
            Assert.Equal(before, window.Canvas.Items.Count);
        }
        finally { Cleanup(window, path, projectDir); }
    }

    // ---- 11. Move 二击复检：首击后选中漂移到块子图元（模式关）→ 拒绝，零 tx、盘上不变 ----

    [AvaloniaFact]
    public void Move_SelectionDriftToBlockChild_SecondClick_ToggleOff_ShowsEnableHint_NoTx()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf(blockChild: true));
        try
        {
            SelectLayoutSheet(window);
            ToolButton(window, "移动").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            ClickCanvasAtWorld(window, 150, 100); // 纸面线 → 选中 + 基准 (100,100)
            Assert.NotNull(window.Canvas!.SelectedHandle);

            // 选中漂移（SelectByHandle = 深读定位同一路径）：当前选中变为视口内块子图元。
            RenderItem child = window.Canvas.Items.Single(i => i.BlockName is not null
                && i.Space == RenderSpace.ModelSpace && !i.Locked);
            Assert.True(window.Canvas.SelectByHandle(child.Handle));
            Assert.Equal(child.Handle, window.Canvas.SelectedHandle);

            ClickCanvasAtWorld(window, 620, 380); // 空点目标：复检须拒绝（不得整父移动 Insert）

            Assert.True(window.EditError!.IsVisible);
            Assert.Contains("块子图元需开启「子图元」模式（全实例生效）", window.EditError.Text);
            Assert.Empty(window.Edit!.RecentTxIds);
            var saved = CadAgent.Data.DrawingSession.Load(path);
            Assert.Equal(100, SavedPaperLine(saved).StartPoint.X, 6); // 纸面未动
            Assert.Equal(20, saved.Doc.Entities.OfType<Insert>().Single().InsertPoint.X, 6); // 模型未动
            Assert.False(File.Exists(Path.Combine(projectDir, ".cadagent", "audit.db")));
        }
        finally { Cleanup(window, path, projectDir); }
    }

    // ---- 12. InsertBlock 点工具：视口外单击 → 纸面插块落盘（space/layout 审计，模型不变）----

    [AvaloniaFact]
    public async Task InsertBlockToolOutsideViewport_WritesPaperInsert_ModelUnchanged()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf());
        try
        {
            SelectLayoutSheet(window);
            ToolButton(window, "插入块").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            window.EditBlockInput!.Text = "LUM_P";
            window.BlockScaleInput!.Text = "2";
            await ActAndWaitForEditAsync(window, () => ClickCanvasAtWorld(window, 150, 300)); // 视口外纸面

            Assert.Null(window.Edit!.ErrorMessage);
            Assert.Single(window.Edit.RecentTxIds);
            var saved = CadAgent.Data.DrawingSession.Load(path);
            var paper = saved.Doc.Layouts.First(l => l.Name == LayoutName).AssociatedBlock!;
            var inserted = Assert.Single(paper.Entities.OfType<Insert>(), i => i.Block.Name == "LUM_P");
            Assert.Equal(150, inserted.InsertPoint.X, 6);
            Assert.Equal(300, inserted.InsertPoint.Y, 6);
            Assert.Equal(2, inserted.XScale, 6);
            Assert.Empty(saved.Doc.Entities.OfType<Insert>()); // 模型空间未写入
            AssertPaperScopeAudited(projectDir, "insert-block");
        }
        finally { Cleanup(window, path, projectDir); }
    }

    // ---- 13. twist 视口（0.3）：纸面分支先于 CanMapModel —— 纸面新建照常 ----

    /// <summary>
    /// 视图旋转下纸→模型不可映射（既有测试钉住视口内拒绝），但 PaperRect 外的点走 Paper
    /// 意图、不经 CanMapModel——两击仍须新建纸面线（一 tx、space/layout 审计、模型不变）。
    /// </summary>
    [AvaloniaFact]
    public async Task TwistedViewport_LineToolOutsidePaperRect_WritesPaperLine_OneTx()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf(twist: 0.3));
        try
        {
            Assert.Equal(2, window.SheetSelector!.ItemCount); // 旋转不影响幅面登记（尺寸合法）
            SelectLayoutSheet(window);
            ToolButton(window, "直线").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            ClickCanvasAtWorld(window, 150, 300); // PaperRect(200,150)-(800,550) 外 → 纸面锚点
            Assert.NotNull(window.Canvas!.PendingPoint);
            Assert.False(window.EditError!.IsVisible); // 纸面路由不得落旋转拒绝
            await ActAndWaitForEditAsync(window, () => ClickCanvasAtWorld(window, 700, 600));

            Assert.Null(window.Edit!.ErrorMessage);
            Assert.Single(window.Edit.RecentTxIds);
            var saved = CadAgent.Data.DrawingSession.Load(path);
            var added = Assert.Single(saved.Doc.Layouts.First(l => l.Name == LayoutName)
                .AssociatedBlock!.Entities.OfType<Line>(), l => Math.Abs(l.StartPoint.X - 150) < 1e-6);
            Assert.Equal(300, added.StartPoint.Y, 6);
            Assert.Equal(700, added.EndPoint.X, 6);
            Assert.Equal(600, added.EndPoint.Y, 6);
            Assert.Equal(2, saved.Doc.Entities.OfType<Line>().Count()); // 模型实体数不变
            AssertPaperScopeAudited(projectDir, "add-line");
        }
        finally { Cleanup(window, path, projectDir); }
    }

    /// <summary>twist 下纸面 Move 仍取原始纸面增量（不 ÷Scale、不经逆映射），模型不变。</summary>
    [AvaloniaFact]
    public async Task TwistedViewport_MovePaperLine_WritesRawPaperDelta_ModelUntouched()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf(twist: 0.3));
        try
        {
            SelectLayoutSheet(window);
            ToolButton(window, "移动").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            ClickCanvasAtWorld(window, 150, 100); // 纸面线命中（PaperRect 外）
            Assert.NotNull(window.Canvas!.SelectedHandle);
            await ActAndWaitForEditAsync(window, () => ClickCanvasAtWorld(window, 250, 250)); // 原始增量 (+150,+150)

            Assert.Null(window.Edit!.ErrorMessage);
            Assert.Single(window.Edit.RecentTxIds);
            var saved = CadAgent.Data.DrawingSession.Load(path);
            Line moved = SavedPaperLine(saved);
            Assert.Equal(250, moved.StartPoint.X, 6);
            Assert.Equal(250, moved.StartPoint.Y, 6);
            Assert.Equal(350, moved.EndPoint.X, 6);
            Assert.Equal(250, moved.EndPoint.Y, 6);
            Assert.Contains(saved.Doc.Entities.OfType<Line>(),
                l => Math.Abs(l.StartPoint.X) < 1e-6 && Math.Abs(l.EndPoint.X - 50) < 1e-6); // 模型未动
            AssertPaperScopeAudited(projectDir, "move-entity");
        }
        finally { Cleanup(window, path, projectDir); }
    }

    // ---- 14. 纸面属性 ChangeLayer：ATTRIB 改层、父 Insert 不变、一 tx ----

    [AvaloniaFact]
    public async Task PaperAttribute_ChangeLayer_SetsAttribLayer_InsertUnchanged_OneTx()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf(extraLayer: "A-属性"));
        try
        {
            SelectLayoutSheet(window);
            ToolButton(window, "改图层").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            int index = PaperAttributeIndex(window);
            Assert.True(index >= 0);
            window.Canvas!.Select(index);
            Assert.Contains("A-属性", window.EditLayerSelector!.ItemsSource!.Cast<string>());

            await ActAndWaitForEditAsync(window, () =>
                window.EditLayerSelector.SelectedItem = "A-属性");

            Assert.Null(window.Edit!.ErrorMessage);
            Assert.Single(window.Edit.RecentTxIds);
            var saved = CadAgent.Data.DrawingSession.Load(path);
            Insert insert = SavedTitleInsert(saved);
            Assert.Equal("A-属性", Assert.Single(insert.Attributes).Layer.Name); // 仅属性层变
            Assert.Equal("0", insert.Layer.Name); // 父 Insert 层不变
            AssertPaperScopeAudited(projectDir, "change-layer");
        }
        finally { Cleanup(window, path, projectDir); }
    }

    // ---- 15. 改文字空点：引导文案、零 tx（ApplySetTextClick 无命中分支） ----

    [AvaloniaFact]
    public void SetTextTool_EmptyCanvasClick_ReportsTargetHint_NoTx()
    {
        (MainWindow window, string path, string projectDir) = Show(PaperDxf());
        try
        {
            SelectLayoutSheet(window);
            ToolButton(window, "改文字").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(EditTool.SetText, window.Edit!.ActiveTool);
            ClickCanvasAtWorld(window, 700, 600); // 空点：无图元、无选中

            Assert.Null(window.Canvas!.SelectedHandle);
            Assert.True(window.EditError!.IsVisible);
            Assert.Contains("请点击文字或属性图元", window.EditError.Text);
            Assert.Empty(window.Edit.RecentTxIds);
            Assert.False(File.Exists(Path.Combine(projectDir, ".cadagent", "audit.db")));
        }
        finally { Cleanup(window, path, projectDir); }
    }
}
