using ACadSharp.Entities;
using ACadSharp.Tables;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CadAgent.Core;
using CadAgent.Core.Cad;
using CadAgent.Data;
using CadAgent.Data.Tests;
using CadAgent.View.ViewModels;
using CSMath;

namespace CadAgent.View.Tests;

/// <summary>
/// 房间候选面板 MainWindow headless coverage（修复轮 I4，[AvaloniaFact]，无 COM）：
/// 驳回成功 → 行状态 已驳回 + 头部计数更新 + 画布叠加 Rejected=true（I1：驳回后 UI 不得停在旧态）；
/// stale 确认 → 拒绝理由「过期」落到面板状态文本（I1：拒绝不得静默）；
/// semantic.json 损坏 → 打开窗口红字错误行可见（I2：初始加载错误不得被吞）；
/// Refresh 重建行后列表选中与 VM 选中一致（I3：选中不得漂移到不可见态）。
/// </summary>
public class RoomCandidatePanelHeadlessTests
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
        public string DxfPath { get; }
        public MainViewModel Vm { get; }
        public string CurrentHash { get; }

        public Fixture()
        {
            ProjectDir = Path.Combine(Path.GetTempPath(), "cadagent-roomcand-ui-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(AgentDir);
            DxfPath = DxfFixture.CreateTempDxf(doc =>
            {
                var wall = new Layer("W-WALL");
                doc.Layers.Add(wall);
                doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(6000, 0, 0), Layer = wall });
            });
            Vm = new MainViewModel(DxfPath, ProjectDir);
            Assert.Null(Vm.ErrorMessage);
            CurrentHash = Vm.Session.ComputeHash(); // 与 MainWindow.SafeDrawingHash 同源
        }

        /// <summary>写一份含一个候选的 semantic.json；roomSourceHash 缺省=当前图纸哈希
        /// （非 stale），显式传其他值 → stale（单一判据 RoomConfirmationService.IsStale）。</summary>
        public void WriteOverlay(string? roomSourceHash = null)
        {
            new SemanticOverlay
            {
                RoomSourceHash = roomSourceHash ?? CurrentHash,
                RoomCandidates = new List<RoomCandidate>
                {
                    new("room-a", "商铺", "S0",
                        new[] { 0d, 0, 6000, 0, 6000, 4000, 0, 4000 },
                        new InscribeRect(0, 0, 6000, 4000),
                        24.0, 0.75, Provenance.NativeParameter,
                        new[] { "w1" }, RoomCandidateFlags.None, "ph-1",
                        Confirmed: false, ConfirmedBy: null, ConfirmedTs: null, Rejected: false),
                },
            }.Save(OverlayPath);
        }

        public void Dispose()
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            File.Delete(DxfPath);
            if (Directory.Exists(ProjectDir)) Directory.Delete(ProjectDir, true);
        }
    }

    private static MainWindow Show(Fixture f)
    {
        var window = new MainWindow(f.Vm, new FixedIdentity(new OperatorIdentity("tester", Role.Review)));
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static void SelectRoomTab(MainWindow window)
    {
        window.ActivatePanel(5); // 房间候选 = 第 6 面板（悬浮=开第 5 张卡；经典=切 LeftTabs[5]）
        Dispatcher.UIThread.RunJobs();
    }

    private static void Click(Avalonia.Controls.Button button) =>
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

    [AvaloniaFact]
    public void RejectFlow_UpdatesRowHeaderAndCanvasOverlay()
    {
        using var f = new Fixture();
        f.WriteOverlay(); // RoomSourceHash = 当前图纸哈希 → 非 stale，驳回必成功
        MainWindow window = Show(f);
        try
        {
            SelectRoomTab(window);
            Assert.NotNull(window.RoomCandidates);
            Assert.Equal(1, window.RoomCandidateList!.ItemCount);
            Assert.Contains("待确认 1", window.RoomCandidateHeader!.Text);
            Assert.False(Assert.Single(window.Canvas!.Rooms).Rejected); // 叠加初始未驳回

            window.RoomCandidateList.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(window.RoomCandidates!.SelectedRow);

            Click(window.RoomRejectButton!);
            Dispatcher.UIThread.RunJobs();

            // I1：驳回成功后面板/画布立即反映（不再停在「待确认」旧态）。
            Assert.Equal("已驳回", window.RoomCandidates.Rows[0].StateText);
            Assert.Contains("待确认 0", window.RoomCandidateHeader!.Text);
            Assert.Contains("已驳回 1", window.RoomCandidateHeader.Text);
            RoomOverlay room = Assert.Single(window.Canvas!.Rooms);
            Assert.True(room.Rejected);
            Assert.False(room.Confirmed);
            // 落盘真实发生（窗口闭包走 overlay.Save → semantic.json）
            Assert.True(SemanticOverlay.Load(f.OverlayPath).RoomCandidates[0].Rejected);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void StaleConfirm_RefusedWithExpiredStatusInPanel()
    {
        using var f = new Fixture();
        f.WriteOverlay(roomSourceHash: "OLD-HASH"); // ≠ 当前图纸哈希 → stale 单一判据命中
        MainWindow window = Show(f);
        try
        {
            SelectRoomTab(window);
            Assert.Contains("已过期", window.RoomCandidateHeader!.Text); // stale 徽章
            window.RoomCandidateList!.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();

            Click(window.RoomConfirmButton!);
            Dispatcher.UIThread.RunJobs();

            // I1：拒绝理由必须显示在面板状态文本（不得静默）。
            Assert.Contains("过期", window.RoomCandidateStatus!.Text);
            Assert.False(window.RoomCandidates!.Rows[0].Confirmed);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void CorruptOverlayAtOpen_ShowsRedErrorLine()
    {
        using var f = new Fixture();
        File.WriteAllText(f.OverlayPath, "{ not-json");
        MainWindow window = Show(f);
        try
        {
            SelectRoomTab(window);
            // I2：初始加载错误不得被吞——红字行必须真的可见且带原因。
            Assert.True(window.RoomCandidateError!.IsVisible);
            Assert.Contains("semantic.json 读取失败", window.RoomCandidateError.Text);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Refresh_ReappliesListSelectionFromViewModel()
    {
        using var f = new Fixture();
        f.WriteOverlay();
        MainWindow window = Show(f);
        try
        {
            SelectRoomTab(window);
            window.RoomCandidateList!.SelectedIndex = 0;
            Dispatcher.UIThread.RunJobs();
            string selectedId = window.RoomCandidates!.SelectedRow!.Id;

            window.RoomCandidates.RefreshCommand.Execute(null); // 重建行（行实例全新）
            Dispatcher.UIThread.RunJobs();

            // I3 契约：VM 按 Id 保留选中，列表镜像 VM——同一实例，按钮作用于可见选中。
            Assert.NotNull(window.RoomCandidates.SelectedRow);
            Assert.Equal(selectedId, window.RoomCandidates.SelectedRow.Id);
            Assert.Same(window.RoomCandidates.SelectedRow, window.RoomCandidateList.SelectedItem);
        }
        finally { window.Close(); }
    }
}
