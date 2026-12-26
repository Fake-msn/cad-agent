using System.Text.Json;
using ACadSharp.Entities;
using ACadSharp.Tables;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CadAgent.Core;
using CadAgent.Core.Chat;
using CadAgent.Data;
using CadAgent.Data.Semantic;
using CadAgent.Data.Tests;
using CadAgent.View.Controls;
using CadAgent.View.Services;
using CadAgent.View.ViewModels;
using Point = Avalonia.Point; // ACadSharp.Entities.Point 冲突

namespace CadAgent.View.Tests;

/// <summary>
/// manual-room 切片 Task 6 headless：房间候选 Tab「从选中图形设为房间」——
/// 画布点选闭合多段线 → TryMakeRoomFromSelection → ManualRoomService.Create（与 CLI 同一入口）
/// → 候选面出现「待确认」行 → 既有确认按钮升 Room 标注（/rooms 查询可见已确认）。
/// 夹具：temp 项目 + .cadagent + DXF（ROOM-A 层闭合 5m×4m 多段线 + 未闭合多段线）+
/// semantic.json（RoomSourceHash=当前图纸哈希，模拟已扫描项目，确认闸①前提）+ MainWindow。
/// 选中走既有 headless 画布左击路径（WorldToScreen → MouseDown/MouseUp，镜像 MainWindowHeadlessTests）。
/// </summary>
public class MakeRoomUiTests
{
    private sealed class FixedIdentity : IIdentityProvider
    {
        public FixedIdentity(OperatorIdentity id) => Current = id;
        public OperatorIdentity Current { get; }
    }

    private sealed class Fixture : IDisposable
    {
        public string ProjectDir { get; }
        public string AgentDir => Path.Combine(ProjectDir, ".cadagent");
        public string OverlayPath => Path.Combine(AgentDir, "semantic.json");
        public string AuditDbPath => Path.Combine(AgentDir, "audit.db");
        public string DxfPath { get; }
        public MainViewModel Vm { get; }
        public string CurrentHash { get; }
        public string ClosedHandle { get; }
        public string OpenHandle { get; }
        public string QuadSeedHandle { get; }
        public string DivergenceSeedHandle { get; }

        public Fixture()
        {
            ProjectDir = Path.Combine(Path.GetTempPath(), "cadagent-makeroom-ui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(AgentDir);
            // UI 重设计：本组用例按窗口坐标点选画布并同时打开房间候选面板；显式落盘经典布局偏好
            // （悬浮布局为默认，未钉浮卡会消费首次画布点击——布局壳行为由 UiShellTests 覆盖）。
            UiLayoutStore.Save(ProjectDir, UiLayout.Classic);
            DxfPath = DxfFixture.CreateTempDxf(doc =>
            {
                var layer = new Layer("ROOM-A");
                doc.Layers.Add(layer);
                // 闭合 5m×4m 矩形 → areaM2 = 20（同 T3/T4 夹具）。
                var closed = new List<LwPolyline.Vertex>
                {
                    new() { Location = new CSMath.XY(100, 100) },
                    new() { Location = new CSMath.XY(5100, 100) },
                    new() { Location = new CSMath.XY(5100, 4100) },
                    new() { Location = new CSMath.XY(100, 4100) },
                };
                doc.Entities.Add(new LwPolyline(closed) { IsClosed = true, Layer = layer });
                // 未闭合多段线（几何拒收路径夹具）。
                var open = new List<LwPolyline.Vertex>
                {
                    new() { Location = new CSMath.XY(7000, 100) },
                    new() { Location = new CSMath.XY(9000, 100) },
                    new() { Location = new CSMath.XY(9000, 2100) },
                };
                doc.Entities.Add(new LwPolyline(open) { IsClosed = false, Layer = layer });
                // I-6 四线矩形夹具（x 10000..14000, y 100..3100 → 12 m²）：选中一条边 → ChainQuad 成环。
                // 与既有图形/下一夹具相距 1000（远大于拾取容差换算的世界单位）。
                void AddLine(double x1, double y1, double x2, double y2) => doc.Entities.Add(new Line
                {
                    StartPoint = (CSMath.XYZ)new CSMath.XY(x1, y1),
                    EndPoint = (CSMath.XYZ)new CSMath.XY(x2, y2),
                    Layer = layer,
                });
                AddLine(10000, 100, 14000, 100);
                AddLine(14000, 100, 14000, 3100);
                AddLine(14000, 3100, 10000, 3100);
                AddLine(10000, 3100, 10000, 100);
                // I-6 角点分歧夹具（x 15000..19000）：角点 (15000,3100) 再挂一条竖线 →
                // 单边 seed 链走在该角点遇 2 条续接边 → 拒收「端点分歧」。
                AddLine(15000, 100, 19000, 100);
                AddLine(19000, 100, 19000, 3100);
                AddLine(19000, 3100, 15000, 3100);
                AddLine(15000, 3100, 15000, 100);
                AddLine(15000, 3100, 15000, 4100);
            });
            Vm = new MainViewModel(DxfPath, ProjectDir);
            Assert.Null(Vm.ErrorMessage);
            CurrentHash = Vm.Session.ComputeHash(); // 与 MainWindow.SafeDrawingHash 同源
            ClosedHandle = Vm.Session.Doc.Entities.OfType<LwPolyline>().Single(p => p.IsClosed).Handle.ToString();
            OpenHandle = Vm.Session.Doc.Entities.OfType<LwPolyline>().Single(p => !p.IsClosed).Handle.ToString();
            QuadSeedHandle = LineHandleBetween(10000, 100, 14000, 100);
            DivergenceSeedHandle = LineHandleBetween(15000, 100, 19000, 100);
            // 模拟已扫描项目：overlay 存在且 RoomSourceHash=当前图纸哈希（非 stale，确认闸①前提）。
            new SemanticOverlay { RoomSourceHash = CurrentHash }.Save(OverlayPath);
        }

        /// <summary>按端点坐标定位一条独立 LINE（方向不敏感，DXF 往返可能反向）。</summary>
        private string LineHandleBetween(double x1, double y1, double x2, double y2) =>
            Vm.Session.Doc.Entities.OfType<Line>()
                .Single(l =>
                    (Math.Abs(l.StartPoint.X - x1) < 1e-3 && Math.Abs(l.StartPoint.Y - y1) < 1e-3
                     && Math.Abs(l.EndPoint.X - x2) < 1e-3 && Math.Abs(l.EndPoint.Y - y2) < 1e-3)
                    || (Math.Abs(l.StartPoint.X - x2) < 1e-3 && Math.Abs(l.StartPoint.Y - y2) < 1e-3
                        && Math.Abs(l.EndPoint.X - x1) < 1e-3 && Math.Abs(l.EndPoint.Y - y1) < 1e-3))
                .Handle.ToString();

        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools(); // 写审计惰性建库，释放文件句柄
            File.Delete(DxfPath);
            if (Directory.Exists(ProjectDir)) Directory.Delete(ProjectDir, true);
        }
    }

    private static (MainWindow Window, MainViewModel Vm, Fixture F) ShowWindow()
    {
        var f = new Fixture();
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

    private static void SelectRoomTab(MainWindow window)
    {
        window.ActivatePanel(5); // 房间候选 = 第 6 面板（悬浮=开第 5 张卡；经典=切 LeftTabs[5]）
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>既有 headless 画布左击路径（镜像 MainWindowHeadlessTests.CanvasSelection_*）。</summary>
    private static void ClickCanvasAtWorld(MainWindow window, double wx, double wy)
    {
        DrawingCanvas canvas = window.GetVisualDescendants().OfType<DrawingCanvas>().Single();
        (double sx, double sy) = window.Canvas!.WorldToScreen(wx, wy);
        Point p = canvas.TranslatePoint(new Point(sx, sy), window)!.Value;
        window.MouseDown(p, MouseButton.Left);
        window.MouseUp(p, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void MakeRoomButton_FromSelectedPolyline_AddsPendingCandidate()
    {
        (MainWindow window, MainViewModel vm, Fixture f) = ShowWindow();
        try
        {
            SelectRoomTab(window);
            // 画布点选闭合多段线底边中点（世界坐标）→ SelectedHandle 为该多段线句柄。
            ClickCanvasAtWorld(window, 2600, 100);
            Assert.Equal(f.ClosedHandle, window.Canvas!.SelectedHandle);

            window.RoomNameInput!.Text = "商铺";
            Assert.Equal("从选中图形设为房间", window.MakeRoomButton!.Content);
            bool ok = window.TryMakeRoomFromSelection();
            Dispatcher.UIThread.RunJobs();

            Assert.True(ok);
            Assert.False(window.RoomCandidateError!.IsVisible); // 成功清错误行
            RoomCandidateRow row = Assert.Single(window.RoomCandidates!.Rows);
            Assert.Equal("商铺", row.Name);
            Assert.Contains("20.0", row.AreaText);
            Assert.Contains("待确认", row.StateText);
            Assert.False(row.Confirmed);
            Assert.Contains("待确认 1", window.RoomCandidateHeader!.Text);

            // 落盘：.cadagent/semantic.json 含该候选（待确认，字段按 spec §4）。
            SemanticOverlay saved = SemanticOverlay.Load(f.OverlayPath);
            RoomCandidate c = Assert.Single(saved.RoomCandidates);
            Assert.StartsWith("room-manual-", c.Id);
            Assert.Equal("商铺", c.Name);
            Assert.False(c.Confirmed);
            Assert.False(c.Rejected);
            Assert.Equal(20.0, c.AreaM2, 3);
            Assert.Equal(Provenance.HumanConfirmed, c.Provenance);
            Assert.Equal(new[] { f.ClosedHandle }, c.EvidenceHandles);

            // 审计：manual-room-created（view-room 口径，与面板 room-confirmed 同源）。
            using var audit = new SqliteAuditStore(f.AuditDbPath);
            AuditRecord created = Assert.Single(audit.ReadAll(), r => r.Entry.Kind == "manual-room-created");
            Assert.Equal("view", created.Entry.Session);
            Assert.Equal("view-room", created.Entry.Source);
            Assert.Equal("tester", created.Entry.Operator);
            Assert.Equal(f.ClosedHandle, created.Entry.Target);
            using var doc = JsonDocument.Parse(created.Entry.ParamsJson);
            JsonElement p = doc.RootElement;
            Assert.Equal(c.Id, p.GetProperty("id").GetString());
            Assert.Equal("商铺", p.GetProperty("name").GetString());
            Assert.Equal(c.PolygonHash, p.GetProperty("polygonHash").GetString());
            Assert.Equal(20.0, p.GetProperty("areaM2").GetDouble(), 3);
            Assert.Equal(f.ClosedHandle, p.GetProperty("handle").GetString());
            Assert.True(audit.VerifyChain(out string chainError), chainError);
        }
        finally { Cleanup(window, f); }
    }

    [AvaloniaFact]
    public void MakeRoomButton_NoSelection_RefusesWithMessage()
    {
        (MainWindow window, MainViewModel vm, Fixture f) = ShowWindow();
        try
        {
            SelectRoomTab(window);
            Assert.Null(window.Canvas!.SelectedHandle);
            window.RoomNameInput!.Text = "商铺";

            bool ok = window.TryMakeRoomFromSelection();
            Dispatcher.UIThread.RunJobs();

            Assert.False(ok);
            Assert.True(window.RoomCandidateError!.IsVisible);
            Assert.Contains("请先在画布选中图形", window.RoomCandidateError.Text);
            Assert.Empty(window.RoomCandidates!.Rows);
            Assert.Empty(SemanticOverlay.Load(f.OverlayPath).RoomCandidates); // 无候选落盘
            Assert.False(File.Exists(f.AuditDbPath)); // 无审计创建行（未触发任何写入）
        }
        finally { Cleanup(window, f); }
    }

    [AvaloniaFact]
    public void MakeRoomButton_UnclosedPolyline_RefusedWithRejectedAudit()
    {
        (MainWindow window, MainViewModel vm, Fixture f) = ShowWindow();
        try
        {
            SelectRoomTab(window);
            ClickCanvasAtWorld(window, 8000, 100); // 未闭合多段线底边中点
            Assert.Equal(f.OpenHandle, window.Canvas!.SelectedHandle);

            bool ok = window.TryMakeRoomFromSelection();
            Dispatcher.UIThread.RunJobs();

            Assert.False(ok);
            Assert.True(window.RoomCandidateError!.IsVisible);
            Assert.Contains("未闭合", window.RoomCandidateError.Text);
            Assert.Empty(window.RoomCandidates!.Rows);
            Assert.Empty(SemanticOverlay.Load(f.OverlayPath).RoomCandidates); // 失败不落盘候选
            using var audit = new SqliteAuditStore(f.AuditDbPath);
            AuditRecord rejected = Assert.Single(audit.ReadAll(), r => r.Entry.Kind == "manual-room-rejected");
            Assert.Equal(f.OpenHandle, rejected.Entry.Target);
            using var doc = JsonDocument.Parse(rejected.Entry.ParamsJson);
            Assert.Contains("未闭合", doc.RootElement.GetProperty("reason").GetString());
            Assert.True(audit.VerifyChain(out string chainError), chainError);
        }
        finally { Cleanup(window, f); }
    }

    // I-6：GUI 选中四线矩形的一条边 → ChainQuad 从单边 seed 链走成环 → 候选行出现（待确认）。
    [AvaloniaFact]
    public void MakeRoomButton_QuadEdgeSelected_FromFourLines_AddsPendingCandidate()
    {
        (MainWindow window, MainViewModel vm, Fixture f) = ShowWindow();
        try
        {
            SelectRoomTab(window);
            // 点选四线矩形底边中点 → SelectedHandle 为该 LINE 句柄（单线 seed）。
            ClickCanvasAtWorld(window, 12000, 100);
            Assert.Equal(f.QuadSeedHandle, window.Canvas!.SelectedHandle);

            window.RoomNameInput!.Text = "四线房";
            bool ok = window.TryMakeRoomFromSelection();
            Dispatcher.UIThread.RunJobs();

            Assert.True(ok);
            Assert.False(window.RoomCandidateError!.IsVisible);
            RoomCandidateRow row = Assert.Single(window.RoomCandidates!.Rows);
            Assert.Equal("四线房", row.Name);
            Assert.Contains("12.0", row.AreaText);
            Assert.Contains("待确认", row.StateText);
            Assert.False(row.Confirmed);

            // 落盘：候选待确认，证据=选中那条边（池内续接边不入证据）。
            SemanticOverlay saved = SemanticOverlay.Load(f.OverlayPath);
            RoomCandidate c = Assert.Single(saved.RoomCandidates);
            Assert.StartsWith("room-manual-", c.Id);
            Assert.Equal(12.0, c.AreaM2, 3);
            Assert.Equal(Provenance.HumanConfirmed, c.Provenance);
            Assert.False(c.Confirmed);
            Assert.Equal(new[] { f.QuadSeedHandle }, c.EvidenceHandles);

            using var audit = new SqliteAuditStore(f.AuditDbPath);
            AuditRecord created = Assert.Single(audit.ReadAll(), r => r.Entry.Kind == "manual-room-created");
            Assert.Equal(f.QuadSeedHandle, created.Entry.Target);
            Assert.Equal("view-room", created.Entry.Source);
            Assert.True(audit.VerifyChain(out string chainError), chainError);
        }
        finally { Cleanup(window, f); }
    }

    // I-6：GUI 选中分歧夹具一条边 → seed 链走在角点遇多条续接边 → 错误行含「端点分歧」明文拒收。
    [AvaloniaFact]
    public void MakeRoomButton_CornerDivergence_RefusedWithMessageAndRejectedAudit()
    {
        (MainWindow window, MainViewModel vm, Fixture f) = ShowWindow();
        try
        {
            SelectRoomTab(window);
            ClickCanvasAtWorld(window, 17000, 100); // 分歧夹具底边中点（seed）
            Assert.Equal(f.DivergenceSeedHandle, window.Canvas!.SelectedHandle);

            bool ok = window.TryMakeRoomFromSelection();
            Dispatcher.UIThread.RunJobs();

            Assert.False(ok);
            Assert.True(window.RoomCandidateError!.IsVisible);
            Assert.Contains("端点分歧", window.RoomCandidateError.Text);
            Assert.Empty(window.RoomCandidates!.Rows);
            Assert.Empty(SemanticOverlay.Load(f.OverlayPath).RoomCandidates); // 失败不落盘候选
            using var audit = new SqliteAuditStore(f.AuditDbPath);
            AuditRecord rejected = Assert.Single(audit.ReadAll(), r => r.Entry.Kind == "manual-room-rejected");
            Assert.Equal(f.DivergenceSeedHandle, rejected.Entry.Target);
            using var doc = JsonDocument.Parse(rejected.Entry.ParamsJson);
            Assert.Contains("端点分歧", doc.RootElement.GetProperty("reason").GetString());
            Assert.True(audit.VerifyChain(out string chainError), chainError);
        }
        finally { Cleanup(window, f); }
    }

    // I-5（spec §5：落盘先于审计）：失败注入——把 semantic.json 换成目录 → overlay.Save 的
    // File.Move 抛异常；断言返回 false、错误行可见、无「manual-room-created」审计行。
    // 顺序对调变异（先 Audit 后 Save）会在此留 created 行 → 本用例判红。
    [AvaloniaFact]
    public void MakeRoomButton_OverlaySaveFails_ReturnsFalse_ErrorVisible_NoCreatedAuditRow()
    {
        (MainWindow window, MainViewModel vm, Fixture f) = ShowWindow();
        try
        {
            SelectRoomTab(window);
            File.Delete(f.OverlayPath);
            Directory.CreateDirectory(f.OverlayPath); // 同名目录 → Save 落盘必败（窗口已加载 overlay 不受影响）
            ClickCanvasAtWorld(window, 2600, 100);
            Assert.Equal(f.ClosedHandle, window.Canvas!.SelectedHandle);
            window.RoomNameInput!.Text = "商铺";

            bool ok = window.TryMakeRoomFromSelection();
            Dispatcher.UIThread.RunJobs();

            Assert.False(ok);
            Assert.True(window.RoomCandidateError!.IsVisible);
            Assert.False(string.IsNullOrWhiteSpace(window.RoomCandidateError.Text)); // 错误可见
            Assert.Empty(window.RoomCandidates!.Rows);
            if (File.Exists(f.AuditDbPath))
            {
                using var audit = new SqliteAuditStore(f.AuditDbPath);
                Assert.DoesNotContain(audit.ReadAll(), r => r.Entry.Kind == "manual-room-created");
            }
        }
        finally { Cleanup(window, f); }
    }

    [AvaloniaFact]
    public async Task MakeRoomButton_ThenConfirm_RoomAnnotationVisibleToQuery()
    {
        (MainWindow window, MainViewModel vm, Fixture f) = ShowWindow();
        try
        {
            SelectRoomTab(window);
            ClickCanvasAtWorld(window, 2600, 100);
            Assert.Equal(f.ClosedHandle, window.Canvas!.SelectedHandle);
            window.RoomNameInput!.Text = "商铺";
            Assert.True(window.TryMakeRoomFromSelection());
            Dispatcher.UIThread.RunJobs();

            // I-6「确认后布灯预览过闸」：SemanticGate 即 PlanPreviewViewModel 执行 layout-lighting 时注入的闸
            // （既有 Cli LightingGateTests 覆盖 semantic map 标注路径；本链钉住 manual-room 确认→过闸）。
            // 待确认候选不算 Room 语义 → 闸拒；确认后升 Room 语义 → 闸放行。
            Assert.False(new SemanticGate(SemanticOverlay.Load(f.OverlayPath))
                .Check(new[] { SemanticClass.Room }).Allowed);

            RoomCandidateRow row = Assert.Single(window.RoomCandidates!.Rows);
            window.RoomCandidates.SelectedRow = row;
            window.RoomCandidates.ConfirmCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();

            Assert.True(window.RoomCandidates.Rows[0].Confirmed);
            Assert.Equal("已确认", window.RoomCandidates.Rows[0].StateText);
            Assert.True(SemanticOverlay.Load(f.OverlayPath).RoomCandidates[0].Confirmed);
            GateDecision gate = new SemanticGate(SemanticOverlay.Load(f.OverlayPath)).Check(new[] { SemanticClass.Room });
            Assert.True(gate.Allowed, gate.Reason);
            Assert.True(Assert.Single(window.Canvas.Rooms).Confirmed); // 画布叠加同源刷新
            using (var audit = new SqliteAuditStore(f.AuditDbPath))
                Assert.Single(audit.ReadAll(), r => r.Entry.Kind == "room-confirmed");

            // Room 标注对 /rooms 查询可见且已确认。
            var query = new ChatQueryService(vm.Session, f.ProjectDir, Array.Empty<string>());
            ChatQueryOutcome outcome = await query.ExecuteAsync(new ChatRoute(
                ChatRouteKind.Query, ChatCapabilities.Rooms, Array.Empty<string>(), null, null, null));
            Assert.True(outcome.Hit);
            Assert.Contains("商铺", outcome.Text);
            Assert.Contains("已确认", outcome.Text);
            Assert.Contains("20.0", outcome.Text);
        }
        finally { Cleanup(window, f); }
    }
}
