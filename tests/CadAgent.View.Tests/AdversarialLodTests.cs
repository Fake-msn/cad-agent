using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CadAgent.View.Controls;
using CadAgent.View.Rendering;
using CadAgent.View.ViewModels;
using Xunit;

namespace CadAgent.View.Tests;

/// <summary>
/// 项3泛化 Task 5：对抗语料正确性不变量（索引↔线性一致 / 选中预算 / 非有限点 / 零长图元 /
/// Interactive 档 Hatch bbox 降级）。小体量替身（≤2,000 图元），只断正确性，绝不断耗时。
/// 百万级场景由 tools/CadAgent.PerfBaseline --adversarial 承担（该处才计帧/命中时延）。
/// </summary>
public class AdversarialLodTests
{
    // ---- 1. 稠密重叠簇：索引命中 == 线性参考命中；覆盖全视口图元触发选中预算 ----

    [Fact]
    public void DenseCluster_IndexMatchesLinear_AndSelectionBudgetTriggers()
    {
        var items = Enumerable.Range(0, 2000)
            .Select(i => new RenderItem(RenderKind.Line, new[] { (0.0, 0.0), (10.0, 10.0) }, "0", 0xFFFFFF, null, 0, 0, ((ulong)i + 1).ToString()))
            .ToList();
        var index = new RenderItemIndex(items);
        var vm = new CanvasViewModel(items);
        var bounds = RenderModelBuilder.Bounds(items);
        vm.Fit(bounds, 800, 600);

        // 5px 拾取容差（世界单位 = px/scale）：10×10 网格探针，索引结果须逐点等于线性首个命中。
        for (int x = 0; x < 10; x++)
        for (int y = 0; y < 10; y++)
            Assert.Equal(LinearFirst(index, items, x, y, 5 / vm.Scale), vm.HitTest(x, y, 5 / vm.Scale));

        // 容差 0（精确对角）再核一遍：仅 x==y 探针可命中，其余必须同为 null（无假阳性）。
        for (int x = 0; x < 10; x++)
        for (int y = 0; y < 10; y++)
            Assert.Equal(LinearFirst(index, items, x + 0.5, y, 0), vm.HitTest(x + 0.5, y, 0));

        Assert.True(RenderItemDrawer.IsOverBudget(CanvasProjection.From(vm), items[0], null),
            "单个覆盖全视口的图元应触发选中预算（>25% 视口）");
    }

    // ---- 2. 非有限点：查询/命中不得抛异常，且有效子段仍可命中 ----

    [Fact]
    public void NonFinitePoints_AreSkippedWithoutThrowing()
    {
        var pts = new[] { (double.NaN, 1.0), (1.0, double.PositiveInfinity), (2.0, 2.0), (3.0, 3.0) };
        var item = new RenderItem(RenderKind.Polyline, pts, "0", 0xFFFFFF, null, 0, 0, "1");
        var index = new RenderItemIndex(new[] { item });

        var ex = Record.Exception(() => index.Query((0, 0, 10, 10), null));
        Assert.Null(ex);

        // 非有限查询矩形 / 非有限探针：静默跳过（空结果 / null），不抛。
        Assert.Null(Record.Exception(() => index.Query((double.NaN, 0, 10, 10), null)));
        Assert.Null(Record.Exception(() => index.FirstHit(double.PositiveInfinity, 0, 1)));
        Assert.Null(index.FirstHit(double.NaN, double.NaN, 1));

        // (2,2)-(3,3) 子段是真实几何：近对角探针在索引与线性参考下同为命中 0。
        var vm = new CanvasViewModel(new[] { item });
        for (int i = 0; i < 8; i++)
        {
            double px = 1.5 + i * 0.25, py = 1.5 + i * 0.25;
            Assert.Equal(LinearFirst(index, vm.Items, px, py, 0.05), vm.HitTest(px, py, 0.05));
        }
        Assert.Null(vm.HitTest(0.5, 0.5, 0.05)); // NaN/Inf 顶点不构成几何（不误报 (1,Inf) 方向的假命中）
    }

    // ---- 3. 零长图元：命中只发生在退化点自身附近，无假阳性；索引↔线性一致 ----

    [Fact]
    public void ZeroLengthItems_NoFalseHits()
    {
        var items = new List<RenderItem>
        {
            new(RenderKind.Line, new[] { (5.0, 5.0), (5.0, 5.0) }, "0", 0xFFFFFF, null, 0, 0, "ZL1"),
            new(RenderKind.Arc, new[] { (2.0, 2.0), (0.0, 0.0), (90.0, 0.0) }, "0", 0xFFFFFF, null, 0, 0, "ZL2"),
        };
        var index = new RenderItemIndex(items);
        var vm = new CanvasViewModel(items);

        // 零长线：自身点 0 容差命中；距离 √8≈2.83 > 2.5 不命中，> 2.83+ 容差才命中。
        Assert.Equal(0, vm.HitTest(5, 5, 0));
        Assert.Null(vm.HitTest(7, 7, 2.5));
        Assert.Equal(0, vm.HitTest(7, 7, 2.9));
        // 零半径弧：圆心 (2,2) 附近命中（r=0 → 退化整圆），远离圆心不命中。
        // （探针 (4,4) 距弧心 √8≈2.83，但距 (5,5) 零长线 √2≈1.41——容差取 1.3 避开线项。）
        Assert.Equal(1, vm.HitTest(2, 2, 0));
        Assert.Null(vm.HitTest(4, 4, 1.3));
        Assert.Equal(0, vm.HitTest(4, 4, 1.5)); // 1.5 容差命中零长线（合法，非弧的假阳性）
        Assert.Null(vm.HitTest(0, 4, 1.3)); // 距弧心 √8、距线 (5,5)√10 —— 双不命中

        // 8×8 网格 × 3 容差：索引与线性参考逐点一致（既不漏也不假报）。
        foreach (double tol in new[] { 0.0, 0.5, 2.0 })
            for (int x = 0; x < 8; x++)
            for (int y = 0; y < 8; y++)
                Assert.Equal(LinearFirst(index, items, x + 0.5, y + 0.5, tol), vm.HitTest(x + 0.5, y + 0.5, tol));
    }

    // ---- 4. 巨型 Hatch（替身）：Interactive 档走 bbox 降级（LastHatchDowngraded>0） ----

    [AvaloniaFact]
    public void GiantHatch_Interactive_Quality_DowngradesToBbox_AndCounts()
    {
        // 1,200 点（>Interactive HatchMaxPoints=500，<Refined 2000）→ Interactive 必须 Bbox 降级；
        // Refined 档决策为 Full（不依赖渲染，纯阈值钉全）。
        var corners = new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 10.0), (0.0, 10.0) };
        var pts = new (double X, double Y)[1200];
        for (int i = 0; i < pts.Length; i++) pts[i] = corners[i % 4];
        var hatch = new RenderItem(RenderKind.Hatch, pts, "0", 0x00FFFF, null, 0, 0, "HUGE", Fill: true);
        var items = new[] { hatch };

        Assert.Equal(RenderDecision.Bbox, RenderItemDrawer.DecideHatch(pts.Length, 100_000, RenderQuality.Interactive));
        Assert.NotEqual(RenderDecision.Bbox, RenderItemDrawer.DecideHatch(pts.Length, 100_000, RenderQuality.Refined));

        var vm = new CanvasViewModel(items);
        var canvas = new DrawingCanvas(vm);
        var window = new Window { Width = 240, Height = 200, Content = canvas };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            vm.Fit(RenderModelBuilder.Bounds(items), 240, 200);
            canvas.DisableCacheForTests = true; // 直绘路径：本帧计数即 _drawer 计数
            canvas.SetQualityForTests(RenderQuality.Interactive);
            window.CaptureRenderedFrame(); // 预热一帧
            WriteableBitmap? frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);

            Assert.Equal(1, canvas.LastDrawnItemCount);
            Assert.True(canvas.LastHatchDowngraded > 0,
                $"Interactive 档巨型 Hatch 须降级（LastHatchDowngraded={canvas.LastHatchDowngraded}）");
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    // ---- 线性参考：按 Items 序逐项精确 Hits（绕过索引宽相位），取首个命中下标 ----

    private static int? LinearFirst(RenderItemIndex index, IReadOnlyList<RenderItem> items, double x, double y, double tol)
    {
        for (int i = 0; i < items.Count; i++)
            if (index.Hits(items[i], x, y, tol)) return i;
        return null;
    }
}
