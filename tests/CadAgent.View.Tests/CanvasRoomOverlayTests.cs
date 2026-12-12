using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CadAgent.Core;
using CadAgent.View.Controls;
using CadAgent.View.Rendering;
using CadAgent.View.ViewModels;

namespace CadAgent.View.Tests;

/// <summary>切片#2 T9：房间/障碍叠加是只读的——默认关、Set 替换并通知、不参与命中与包围盒。
/// <para>构造口径：<see cref="CanvasViewModel"/> 无无参构造（必需 Items），按既有
/// CanvasCenterlineTests 夹具以空图元实例化（brief 允许按既有夹具构造，不为测试加重载）。</para></summary>
public class CanvasRoomOverlayTests
{
    private static RoomOverlay Room(string id) => new(id, "商铺",
        new[] { 0d, 0, 6000, 0, 6000, 4000, 0, 4000 }, new InscribeRect(0, 0, 6000, 4000), false, false);

    private static ObstacleOverlay Obstacle(string h) =>
        new(h, SemanticClass.Column, new[] { 100d, 100, 700, 700 }, null, true);

    private static CanvasViewModel New() => new(Array.Empty<RenderItem>());

    [Fact]
    public void Overlays_DefaultHidden()
    {
        var vm = New();
        Assert.False(vm.ShowRooms);
        Assert.False(vm.ShowObstacles);
        Assert.Empty(vm.Rooms);
        Assert.Empty(vm.Obstacles);
    }

    [Fact]
    public void SetRooms_ReplacesAndRaisesPropertyChanged()
    {
        var vm = New();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);

        vm.SetRooms(new[] { Room("room-a"), Room("room-b") });

        Assert.Equal(2, vm.Rooms.Count);
        Assert.Contains(nameof(CanvasViewModel.Rooms), raised);
        vm.SetRooms(Array.Empty<RoomOverlay>());
        Assert.Empty(vm.Rooms);
    }

    [Fact]
    public void ShowRooms_ToggleRaisesPropertyChanged()
    {
        var vm = New();
        var raised = new List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.ShowRooms = true;
        Assert.Contains(nameof(CanvasViewModel.ShowRooms), raised);
        vm.ShowRooms = true;                       // 同值不重复通知（沿用 ShowCenterlines 口径）
        Assert.Equal(1, raised.Count(n => n == nameof(CanvasViewModel.ShowRooms)));
    }

    [Fact]
    public void SetObstacles_KeepsUnavailableFlagForConsumer()
    {
        var vm = New();
        vm.SetObstacles(new[] { Obstacle("c1"), Obstacle("c2") with { GeometryAvailable = false } });
        Assert.Equal(2, vm.Obstacles.Count);
        Assert.Single(vm.Obstacles.Where(o => !o.GeometryAvailable));
    }

    // ---- 帧测试：[AvaloniaFact] 叠加像素实际落帧；默认关态无该色像素 ----

    private static RenderItem Line(double x0, double y0, double x1, double y1) =>
        new(RenderKind.Line, new[] { (x0, y0), (x1, y1) }, "0", 0xFFFFFF, null, 0, 0, "A1");

    private static CanvasViewModel Fitted() => new(new[] { Line(0, 0, 100, 0) });

    [AvaloniaFact]
    public void Canvas_RendersConfirmedRoomInGreen_WhenShown()
    {
        // 已确认房间绿色实线：关态帧无绿像素；开态帧出现绿色像素（证明叠加真的画了）。
        CanvasViewModel vm = Fitted();
        var canvas = new DrawingCanvas(vm);
        var window = new Window { Width = 800, Height = 600, Content = canvas };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            vm.SetRooms(new[]
            {
                new RoomOverlay("room-a", "商铺", new[] { 10d, 10, 90, 10, 90, 40, 10, 40 }, null, true, false)
            });

            window.CaptureRenderedFrame();
            WriteableBitmap? off = window.CaptureRenderedFrame();
            Assert.NotNull(off);
            Assert.Equal(0, CountGreenPixels(off!));

            vm.ShowRooms = true;
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame();
            WriteableBitmap? on = window.CaptureRenderedFrame();
            Assert.NotNull(on);
            Assert.True(CountGreenPixels(on!) > 100, "已确认房间须实际落帧（绿色像素可见）");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Canvas_MarksUnmeasurableObstacleWithRedCross()
    {
        // GeometryAvailable=false：红叉标记「存在但不可测」（不得画成无障碍的静默缺席）。
        CanvasViewModel vm = Fitted();
        var canvas = new DrawingCanvas(vm);
        var window = new Window { Width = 800, Height = 600, Content = canvas };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            vm.SetObstacles(new[]
            {
                new ObstacleOverlay("c1", SemanticClass.Column,
                    new[] { 40d, 5, 60, 25 }, null, GeometryAvailable: false)
            });

            window.CaptureRenderedFrame();
            Assert.Equal(0, CountRedPixels(window.CaptureRenderedFrame()!));

            vm.ShowObstacles = true;
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame();
            WriteableBitmap? on = window.CaptureRenderedFrame();
            Assert.NotNull(on);
            Assert.True(CountRedPixels(on!) > 20, "不可测障碍须以红叉落帧");
        }
        finally { window.Close(); }
    }

    /// <summary>统计绿色叠加像素（0x00C853）。修复轮 minor：要求绿色通道主导——三通道
    /// 排序后最高通道须显著高于次高（青色 0x00E5FF 绿蓝同亮被排除），且一通道近 0、
    /// 最高 &gt;150；背景 30/30/30 与白线 255/255/255 均不满足。不依赖帧通道序。</summary>
    private static int CountGreenPixels(WriteableBitmap frame)
    {
        using ILockedFramebuffer fb = frame.Lock();
        int count = 0;
        for (int y = 0; y < fb.Size.Height; y++)
            for (int x = 0; x < fb.Size.Width; x++)
            {
                int offset = y * fb.RowBytes + x * 4;
                int[] ch = { Marshal.ReadByte(fb.Address, offset), Marshal.ReadByte(fb.Address, offset + 1), Marshal.ReadByte(fb.Address, offset + 2) };
                Array.Sort(ch);
                int min = ch[0], mid = ch[1], max = ch[2];
                if (min < 60 && max > 150 && max - mid > 60) count++;
            }
        return count;
    }

    /// <summary>统计红色叠加像素（0xFF4545：min≈69、max=255；与绿/白/背景均不混淆）。</summary>
    private static int CountRedPixels(WriteableBitmap frame)
    {
        using ILockedFramebuffer fb = frame.Lock();
        int count = 0;
        for (int y = 0; y < fb.Size.Height; y++)
            for (int x = 0; x < fb.Size.Width; x++)
            {
                int offset = y * fb.RowBytes + x * 4;
                int c0 = Marshal.ReadByte(fb.Address, offset);
                int c1 = Marshal.ReadByte(fb.Address, offset + 1);
                int c2 = Marshal.ReadByte(fb.Address, offset + 2);
                int min = Math.Min(c0, Math.Min(c1, c2));
                int max = Math.Max(c0, Math.Max(c1, c2));
                if (min is > 40 and < 110 && max > 200) count++;
            }
        return count;
    }
}
