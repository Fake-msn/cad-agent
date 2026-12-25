using Avalonia;
using ACadSharp.Entities;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;
using CadAgent.Data.Tests;
using CadAgent.View.Controls;
using CadAgent.View.Rendering;
using CadAgent.View.ViewModels;
using CSMath;
using Point = Avalonia.Point;

namespace CadAgent.View.Tests;

/// <summary>
/// 终审 Important #2：模型幅面（_layoutSheetActive == false）选中 tch: 只读图元时，
/// 守卫不得绕过 EditRouting 的 Locked 判定——Delete/Move 等动作须报
/// 「天正对象只读（已解析显示，不参与编辑）」，不弹确认、不发起 tx、不报「非法句柄」；
/// 状态栏目标文案按 tch: 前缀区分「天正对象（只读）」与「视口框（只读）」。
/// </summary>
public class TchModelEditGuardHeadlessTests
{
    private sealed class FixedIdentity : IIdentityProvider
    {
        public FixedIdentity(OperatorIdentity id) => Current = id;
        public OperatorIdentity Current { get; }
    }

    private static string ModelDxf() => DxfFixture.CreateTempDxf(doc =>
    {
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0) });
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 40, 0), EndPoint = new XYZ(100, 40, 0) });
    });

    private static TchOverlay WallOverlay() => new(
        new[]
        {
            new TchGeomRecord("W1", "TCH_WALL", "WALL", null,
                new[] { new TchGeomPolyline(new[] { (20.0, 20.0), (60.0, 20.0) }, false) }),
        },
        Array.Empty<TarchDecodedRecord>());

    private static Button ToolButton(MainWindow window, string label) =>
        window.GetVisualDescendants().OfType<Button>()
            .First(b => b is not CheckBox && (b.Content as string) == label);

    private static void ClickCanvasAtWorld(MainWindow window, double wx, double wy)
    {
        DrawingCanvas canvas = window.GetVisualDescendants().OfType<DrawingCanvas>().Single();
        (double sx, double sy) = window.Canvas!.WorldToScreen(wx, wy);
        Point p = canvas.TranslatePoint(new Point(sx, sy), window)!.Value;
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    private static (MainWindow Window, string Path, string ProjectDir) Show()
    {
        string path = ModelDxf();
        string projectDir = Path.Combine(Path.GetTempPath(), "cadagent-tch-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(projectDir);
        Assert.True(TchOverlayStore.Save(projectDir, path, WallOverlay()));
        var vm = new MainViewModel(path, projectDir);
        Assert.Null(vm.ErrorMessage);
        Assert.True(vm.Session.TchSupport.IsSupported("TCH_WALL"));
        var window = new MainWindow(vm, new FixedIdentity(new OperatorIdentity("tester", Role.Draw)));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return (window, path, projectDir);
    }

    private static void Cleanup(MainWindow window, string path, string projectDir)
    {
        window.Close();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.Delete(path);
        if (Directory.Exists(projectDir)) Directory.Delete(projectDir, true);
    }

    [AvaloniaFact]
    public void ModelSheet_TchItem_Delete_RefusedReadOnly_NoTx_NoConfirm()
    {
        (MainWindow window, string path, string projectDir) = Show();
        try
        {
            int tchIndex = window.Canvas!.Items.ToList().FindIndex(i => i.Handle.StartsWith("tch:"));
            Assert.True(tchIndex >= 0, "夹具 tch 墙未入模型幅面");
            RenderItem item = window.Canvas.Items[tchIndex];
            Assert.True(item.Locked);
            Assert.Equal(RenderSpace.ModelSpace, item.Space);

            // 状态栏目标文案按 tch: 前缀区分（非「视口框（只读）」）。
            window.Canvas.Select(tchIndex);
            Dispatcher.UIThread.RunJobs();
            Assert.Contains("目标 天正对象（只读）", window.Status!.Text);
            Assert.DoesNotContain("目标 视口框（只读）", window.Status.Text);

            ToolButton(window, "Delete").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(EditTool.Delete, window.Edit!.ActiveTool);
            window.Canvas.Select(tchIndex);
            bool confirmInvoked = false;
            window.ConfirmDeleteOverride = _ => { confirmInvoked = true; return Task.FromResult(true); };
            ToolButton(window, "Delete").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();

            Assert.False(confirmInvoked); // 守卫先于确认（不对只读目标弹确认）
            Assert.True(window.EditError!.IsVisible);
            Assert.Contains("天正对象只读", window.EditError.Text);
            Assert.DoesNotContain("非法句柄", window.EditError.Text);
            Assert.Empty(window.Edit!.RecentTxIds);
            Assert.False(File.Exists(Path.Combine(projectDir, ".cadagent", "audit.db"))); // 无 tx/无审计旁路
        }
        finally { Cleanup(window, path, projectDir); }
    }

    [AvaloniaFact]
    public void ModelSheet_TchItem_Move_RefusedReadOnly_NoTx()
    {
        (MainWindow window, string path, string projectDir) = Show();
        try
        {
            ToolButton(window, "Move").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(EditTool.Move, window.Edit!.ActiveTool);

            ClickCanvasAtWorld(window, 40, 20); // 命中 tch 墙折线

            Assert.True(window.EditError!.IsVisible);
            Assert.Contains("天正对象只读", window.EditError.Text);
            Assert.DoesNotContain("非法句柄", window.EditError.Text);
            Assert.Empty(window.Edit!.RecentTxIds);
            Assert.False(File.Exists(Path.Combine(projectDir, ".cadagent", "audit.db")));
        }
        finally { Cleanup(window, path, projectDir); }
    }
}
