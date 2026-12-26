using System.Text.Json;
using ACadSharp.Entities;
using ACadSharp.Tables;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CadAgent.Core;
using CadAgent.Data.Tests;
using CadAgent.View.Rendering;
using CadAgent.View.Services;
using CadAgent.View.ViewModels;
using CSMath;

namespace CadAgent.View.Tests;

/// <summary>
/// manual-room 切片 Task 5 headless：GUI 绘图工具「矩形」「多段线」——
/// 经既有编辑管道（ApplyAsync → view-edit 请求审计 → 准入闸 → StepEngine add-polyline）写图。
/// 夹具：temp 项目 + 一条 WALL 线 (0,0)-(100,0) + MainViewModel + MainWindow(vm, Draw 身份)。
/// 画布点击经 Canvas.ToolClickHandler（世界坐标，等价画布左击路由）。
/// 矩形：两击对角点 → 闭合 LwPolyline（4 顶点）；宽/高为 0 → 拒绝 + 错误行明文，无审计无 tx。
/// 多段线：逐点点击、点回首点（容差内）闭环收尾；仅模型空间；2 点后切工具清缓冲，不成图无 tx。
/// </summary>
public class EditToolPolylineTests
{
    private sealed class Fixture : IDisposable
    {
        public string ProjectDir { get; }
        public string DxfPath { get; }
        public string AgentDir => Path.Combine(ProjectDir, ".cadagent");
        public string AuditDbPath => Path.Combine(AgentDir, "audit.db");

        public Fixture()
        {
            ProjectDir = Path.Combine(Path.GetTempPath(), "cadagent-poly-ui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(AgentDir);
            DxfPath = DxfFixture.CreateTempDxf(doc =>
            {
                var wall = new Layer("WALL");
                doc.Layers.Add(wall);
                doc.Entities.Add(new Line
                {
                    StartPoint = new XYZ(0, 0, 0),
                    EndPoint = new XYZ(100, 0, 0),
                    Layer = wall,
                });
            });
        }

        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); // 编辑测试惰性建库，释放文件句柄
            File.Delete(DxfPath);
            if (Directory.Exists(ProjectDir)) Directory.Delete(ProjectDir, true);
        }
    }

    private sealed class FixedIdentity : IIdentityProvider
    {
        public FixedIdentity(OperatorIdentity id) => Current = id;
        public OperatorIdentity Current { get; }
    }

    private static (MainWindow Window, MainViewModel Vm, Fixture F) ShowWindow()
    {
        var f = new Fixture();
        // UI 重设计：工具点击经 ToolClickHandler 不经鼠标几何，但悬浮默认浮卡会先消费首击；
        // 本组测绘制工具语义，显式用经典布局避开浮卡消费（浮卡交互由 UiShellTests 覆盖）。
        UiLayoutStore.Save(f.ProjectDir, UiLayout.Classic);
        var vm = new MainViewModel(f.DxfPath, f.ProjectDir);
        Assert.Null(vm.ErrorMessage);
        var window = new MainWindow(vm, new FixedIdentity(new OperatorIdentity("tester", Role.Draw)));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, vm, f);
    }

    private static void Cleanup(MainWindow window, Fixture f)
    {
        window.Close();
        f.Dispose();
    }

    private static Button ToolButton(MainWindow window, string label)
    {
        // 工具栏内查找优先（「删除」等文案在设置面板也有同名按钮）；绘制抽屉选项不在 EditToolbar 内，
        // 回退到整窗查找（抽屉控件常驻视觉树，IsVisible 仅开合）。
        Button? toolbar = window.EditToolbar?.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => b is not CheckBox && (b.Content as string) == label);
        return toolbar ?? window.GetVisualDescendants().OfType<Button>()
            .First(b => b is not CheckBox && (b.Content as string) == label);
    }

    private static void ActivateTool(MainWindow window, string label)
    {
        ToolButton(window, label).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>等价画布左击：走 MainWindow 装配的 ToolClickHandler（世界坐标）。</summary>
    private static void ClickTool(MainWindow window, double wx, double wy)
    {
        Assert.NotNull(window.Canvas!.ToolClickHandler);
        Assert.True(window.Canvas.ToolClickHandler!(wx, wy));
    }

    /// <summary>触发编辑的 UI 动作并等待 EditCompleted（同 EditPanelHeadlessTests）。</summary>
    private static async Task ActAndWaitForEditAsync(MainWindow window, Action action)
    {
        var tcs = new TaskCompletionSource();
        void Handler() => tcs.TrySetResult();
        window.Edit!.EditCompleted += Handler;
        try
        {
            action();
            await tcs.Task.WaitAsync(TimeSpan.FromSeconds(15));
            Dispatcher.UIThread.RunJobs();
        }
        finally { window.Edit!.EditCompleted -= Handler; }
    }

    private static JsonElement Params(AuditRecord record) =>
        JsonDocument.Parse(record.Entry.ParamsJson).RootElement;

    // ---- 1. 矩形两击 → 闭合 LwPolyline（4 顶点）+ 审计 view-edit 先于 tx ----

    [AvaloniaFact]
    public async Task DrawRect_TwoClicks_AddsClosedLwPolyline()
    {
        (MainWindow window, MainViewModel vm, Fixture f) = ShowWindow();
        try
        {
            ActivateTool(window, "矩形");
            Assert.Equal(EditTool.Rect, window.Edit!.ActiveTool);
            Assert.False(File.Exists(f.AuditDbPath)); // 打开窗口/切工具不建库

            ClickTool(window, 200, 300);
            Assert.NotNull(window.Canvas!.PendingPoint); // 第一击设预览锚点，不提交
            Assert.Empty(vm.Session.Doc.Entities.OfType<LwPolyline>());
            Assert.Single(window.Canvas.Items); // 尚无新图元

            await ActAndWaitForEditAsync(window, () => ClickTool(window, 5200, 4300));

            Assert.Null(window.Canvas.PendingPoint); // 提交后清锚点
            Assert.Null(window.Edit.ErrorMessage);
            Assert.False(window.EditError!.IsVisible);
            Assert.Single(window.Edit.RecentTxIds);
            Assert.True(window.UndoButton!.IsEnabled);

            LwPolyline pl = Assert.Single(vm.Session.Doc.Entities.OfType<LwPolyline>());
            Assert.True(pl.IsClosed);
            Assert.Equal(4, pl.Vertices.Count);
            Assert.Equal(new[] { 200.0, 5200.0, 5200.0, 200.0 }, pl.Vertices.Select(v => v.Location.X).ToArray());
            Assert.Equal(new[] { 300.0, 300.0, 4300.0, 4300.0 }, pl.Vertices.Select(v => v.Location.Y).ToArray());
            // 刷新后的画布含新多段线图元
            Assert.Contains(window.Canvas.Items, i => i.Kind == RenderKind.Polyline);

            using var audit = new SqliteAuditStore(f.AuditDbPath);
            List<AuditRecord> records = audit.ReadAll().ToList();
            AuditRecord req = Assert.Single(records, r => r.Entry.Kind == "view-edit");
            AuditRecord start = Assert.Single(records, r => r.Entry.Kind == "tx-start");
            Assert.Single(records, r => r.Entry.Kind == "tx-commit");
            Assert.True(req.Seq < start.Seq); // 请求审计先于 tx（既有口径）
            Assert.Equal("view", req.Entry.Source);
            Assert.Equal("tester", req.Entry.Operator);
            JsonElement args = Params(req).GetProperty("args");
            Assert.True(args.GetProperty("closed").GetBoolean());
            Assert.Equal(8, args.GetProperty("points").GetArrayLength());
            AuditRecord step = Assert.Single(records, r => r.Entry.Kind == "step");
            Assert.Equal("add-polyline", Params(step).GetProperty("Kind").GetString());
            Assert.True(audit.VerifyChain(out string error), error);
        }
        finally { Cleanup(window, f); }
    }

    // ---- 2. 矩形零高/零宽 → 拒绝 + 错误行明文，无实体、无审计、无 tx ----

    [AvaloniaFact]
    public void DrawRect_ZeroHeight_RefusedWithMessage()
    {
        (MainWindow window, MainViewModel vm, Fixture f) = ShowWindow();
        try
        {
            ActivateTool(window, "矩形");
            Assert.Equal(EditTool.Rect, window.Edit!.ActiveTool);

            ClickTool(window, 200, 300);
            ClickTool(window, 5000, 300); // 两击同 y → 高 0
            Dispatcher.UIThread.RunJobs();

            Assert.Null(window.Canvas!.PendingPoint); // 拒绝后清锚点
            Assert.Empty(vm.Session.Doc.Entities.OfType<LwPolyline>());
            Assert.Empty(window.Edit.RecentTxIds);
            Assert.False(window.UndoButton!.IsEnabled);
            Assert.True(window.EditError!.IsVisible);
            Assert.Contains("宽高不能为 0", window.EditError.Text);
            Assert.False(File.Exists(f.AuditDbPath)); // 未进编辑管线：无 view-edit/无 tx

            // 同 x（宽 0）同样拒绝
            ClickTool(window, 400, 100);
            ClickTool(window, 400, 900);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(vm.Session.Doc.Entities.OfType<LwPolyline>());
            Assert.Empty(window.Edit.RecentTxIds);
            Assert.True(window.EditError.IsVisible);
            Assert.Contains("宽高不能为 0", window.EditError.Text);
            Assert.False(File.Exists(f.AuditDbPath));
        }
        finally { Cleanup(window, f); }
    }

    // ---- 3. 多段线：3 次点击 + 回点首点（容差内）→ 3 顶点闭合 ----

    [AvaloniaFact]
    public async Task Polyline_ClicksThenCloseAtFirstPoint_AddsClosed()
    {
        (MainWindow window, MainViewModel vm, Fixture f) = ShowWindow();
        try
        {
            ActivateTool(window, "多段线");
            Assert.Equal(EditTool.Polyline, window.Edit!.ActiveTool);

            ClickTool(window, 100, 100);
            Assert.NotNull(window.Canvas!.PendingPoint);
            ClickTool(window, 400, 100);
            ClickTool(window, 400, 400);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(vm.Session.Doc.Entities.OfType<LwPolyline>()); // 未收尾不落图
            Assert.Empty(window.Edit.RecentTxIds);
            Assert.False(File.Exists(f.AuditDbPath));

            // 第 4 击落在首点容差内 → 闭环收尾（闭合点击不追加为顶点）
            double tol = window.Canvas.Options.Interaction.PickTolerancePx / Math.Max(window.Canvas.Scale, 1e-9);
            Assert.True(tol > 0);
            await ActAndWaitForEditAsync(window, () => ClickTool(window, 100 + tol * 0.5, 100));

            Assert.Null(window.Canvas.PendingPoint);
            Assert.Null(window.Edit.ErrorMessage);
            Assert.False(window.EditError!.IsVisible);
            Assert.Single(window.Edit.RecentTxIds);
            LwPolyline pl = Assert.Single(vm.Session.Doc.Entities.OfType<LwPolyline>());
            Assert.True(pl.IsClosed);
            Assert.Equal(3, pl.Vertices.Count);
            Assert.Equal(new[] { 100.0, 400.0, 400.0 }, pl.Vertices.Select(v => v.Location.X).ToArray());
            Assert.Equal(new[] { 100.0, 100.0, 400.0 }, pl.Vertices.Select(v => v.Location.Y).ToArray());
            Assert.Contains(window.Canvas.Items, i => i.Kind == RenderKind.Polyline);

            using var audit = new SqliteAuditStore(f.AuditDbPath);
            List<AuditRecord> records = audit.ReadAll().ToList();
            Assert.Single(records, r => r.Entry.Kind == "view-edit");
            Assert.Single(records, r => r.Entry.Kind == "tx-start");
            Assert.Single(records, r => r.Entry.Kind == "tx-commit");
            AuditRecord step = Assert.Single(records, r => r.Entry.Kind == "step");
            Assert.Equal("add-polyline", Params(step).GetProperty("Kind").GetString());
            JsonElement stepParams = Params(step).GetProperty("Params");
            Assert.True(stepParams.GetProperty("closed").GetBoolean());
            Assert.Equal(6, stepParams.GetProperty("points").GetArrayLength());
            Assert.True(audit.VerifyChain(out string error), error);
        }
        finally { Cleanup(window, f); }
    }

    // ---- 4. 多段线：2 点后切工具 → 缓冲清空，无实体、无 tx ----

    [AvaloniaFact]
    public void Polyline_TwoPointsOnly_NoEntity_NoTx()
    {
        (MainWindow window, MainViewModel vm, Fixture f) = ShowWindow();
        try
        {
            ActivateTool(window, "多段线");
            ClickTool(window, 100, 100);
            ClickTool(window, 400, 100);
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(window.Canvas!.PendingPoint);
            Assert.Empty(vm.Session.Doc.Entities.OfType<LwPolyline>());

            // 2 点后切工具（SetActiveTool 等价）：清缓冲与预览锚点，未成图、无审计
            ActivateTool(window, "选择");
            Assert.Equal(EditTool.Select, window.Edit!.ActiveTool);
            Assert.Null(window.Canvas.PendingPoint);
            Assert.Empty(window.Edit.RecentTxIds);
            Assert.Empty(vm.Session.Doc.Entities.OfType<LwPolyline>());
            Assert.False(File.Exists(f.AuditDbPath));

            // 判别力：重新激活多段线后补两击（第 4 击落回首点）——若缓冲未清，会凑满 3 点闭环落图；
            // 清空后仅 2 点，不闭环。
            ActivateTool(window, "多段线");
            ClickTool(window, 400, 400);
            ClickTool(window, 100, 100);
            Dispatcher.UIThread.RunJobs();
            Assert.Empty(vm.Session.Doc.Entities.OfType<LwPolyline>());
            Assert.Empty(window.Edit.RecentTxIds);
            Assert.False(File.Exists(f.AuditDbPath));
        }
        finally { Cleanup(window, f); }
    }
}
