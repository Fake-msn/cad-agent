using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CadAgent.Data;
using CadAgent.View.Controls;
using CadAgent.View.Rendering;
using CadAgent.View.ViewModels;

namespace CadAgent.View.Tests;

/// <summary>
/// 项3泛化 Task 6 §6.2：LOD 语义不变——同一点击/选中在 Interactive 与 Refined 两档下
/// 命中索引与 SelectedSource 全同（LOD 只降像素，不得动选择语义）。
/// 语料面（前 3 图）把两档实际渲染各跑一帧（降级确实发生）后对拍命中/选择。
/// 无计时断言；语料缺失静默返回。
/// </summary>
public class LodSemanticInvarianceTests
{
    [AvaloniaFact]
    public void Lod_Quality_DoesNotChangeHitOrSelection()
    {
        var items = SyntheticMixedItems();
        var vm = new CanvasViewModel(items);
        var bounds = RenderModelBuilder.Bounds(items);
        vm.Fit(bounds, 800, 600);
        var canvas = new DrawingCanvas(vm);
        canvas.Measure(new Size(800, 600));
        canvas.Arrange(new Rect(0, 0, 800, 600));

        int? firstHit = null;
        SelectedSource? firstSource = null;
        foreach (var quality in new[] { RenderQuality.Interactive, RenderQuality.Refined })
        {
            canvas.SetQualityForTests(quality);
            Assert.Equal(0, vm.HitTest(1, 1, 5 / vm.Scale));
            vm.Select(vm.HitTest(1, 1, 5 / vm.Scale));
            Assert.Equal(items[0].Handle, vm.SelectedHandle);

            // 两档对拍：命中索引与 SelectedSource 逐字段相同（Refined 迭代序无关）。
            int? hit = vm.HitTest(5, 5, 5 / vm.Scale); // Circle 中心（Text 插入点亦可命中区外）
            vm.Select(hit);
            if (quality == RenderQuality.Interactive)
            {
                firstHit = hit;
                firstSource = vm.SelectedSource;
            }
            else
            {
                Assert.Equal(firstHit, hit);
                Assert.Equal(firstSource, vm.SelectedSource);
            }
        }
    }

    /// <summary>
    /// 语料面（前 3 图）：两档各烘一帧（Interactive 触发降级、Refined 全量）后，
    /// 100 随机探针 × 容差 {0.5,5,50} 的命中索引与 SelectedSource 在两档间全等。
    /// </summary>
    [AvaloniaFact]
    public void Lod_Quality_DoesNotChangeHitOrSelection_CorpusGated()
    {
        CorpusTestLocator.EnsureValid();
        var drawings = CorpusTestLocator.Drawings();
        if (drawings.Count == 0) return; // CI 无语料：等价 Skip（不 Assert.Fail）

        foreach (string path in drawings.Take(3))
        {
            string tempDir = Path.Combine(Path.GetTempPath(), "lod-case-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string copy = Path.Combine(tempDir, Path.GetFileName(path));
            Window? host = null;
            try
            {
                File.Copy(path, copy);
                var session = DrawingSession.Load(copy);
                var items = RenderModelBuilder.Build(session);
                var vm = new CanvasViewModel(items);
                vm.Fit(RenderModelBuilder.Bounds(items), 800, 600);
                var canvas = new DrawingCanvas(vm);
                host = new Window
                {
                    Width = 800,
                    Height = 600,
                    SystemDecorations = SystemDecorations.None,
                    Content = canvas,
                };
                host.Show();
                Dispatcher.UIThread.RunJobs();
                canvas.Measure(new Size(800, 600));
                canvas.Arrange(new Rect(0, 0, 800, 600));
                canvas.DisableCacheForTests = true; // 直绘路径：帧计数即本帧 drawer 计数

                int?[] hits = Array.Empty<int?>();
                SelectedSource?[] sources = Array.Empty<SelectedSource?>();
                foreach (RenderQuality quality in new[] { RenderQuality.Interactive, RenderQuality.Refined })
                {
                    canvas.SetQualityForTests(quality);
                    using (RenderTargetBitmap rtb = new(new PixelSize(800, 600))) rtb.Render(canvas);
                    var probeHits = new List<int?>();
                    var probeSources = new List<SelectedSource?>();
                    var rnd = new Random(101);
                    var b = RenderModelBuilder.Bounds(items);
                    for (int p = 0; p < 100; p++)
                    {
                        double x = b.MinX + rnd.NextDouble() * (b.MaxX - b.MinX);
                        double y = b.MinY + rnd.NextDouble() * (b.MaxY - b.MinY);
                        foreach (double tol in new[] { 0.5, 5, 50 })
                        {
                            int? hit = vm.HitTest(x, y, tol / vm.Scale);
                            vm.Select(hit);
                            probeHits.Add(hit);
                            probeSources.Add(vm.SelectedSource);
                        }
                    }
                    if (quality == RenderQuality.Interactive)
                    {
                        hits = probeHits.ToArray();
                        sources = probeSources.ToArray();
                    }
                    else
                    {
                        Assert.Equal(hits, probeHits);
                        Assert.Equal(sources, probeSources);
                    }
                }
                Assert.True(hits.Count(h => h is not null) > 0, $"{path}: LOD 语料探针零命中，等价 vacuous");
            }
            finally
            {
                if (host is not null)
                {
                    host.Close();
                    Dispatcher.UIThread.RunJobs();
                }
                try { Directory.Delete(tempDir, recursive: true); }
                catch (IOException ex) { Console.WriteLine($"WARN temp cleanup failed: {tempDir}: {ex.GetType().Name}: {ex.Message}"); }
            }
        }
    }

    private static IReadOnlyList<RenderItem> SyntheticMixedItems() => new[]
    {
        new RenderItem(RenderKind.Line, new[] { (0.0, 0.0), (2.0, 2.0) }, "0", 0xFFFFFF, null, 0, 0, "1"),
        new RenderItem(RenderKind.Circle, new[] { (5.0, 5.0) }, "0", 0xFFFFFF, null, 0, 0, "2"),
        new RenderItem(RenderKind.Text, new[] { (1.0, 1.0) }, "0", 0xFFFFFF, "A", 1.0, 0, "3"),
    };
}
