using ACadSharp.Entities;
using ACadSharp.Objects;
using ACadSharp.Tables;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Tests;
using CadAgent.View.Controls;
using CadAgent.View.Editing;
using CadAgent.View.Rendering;
using CadAgent.View.ViewModels;
using CSMath;

namespace CadAgent.View.Tests;

/// <summary>
/// 项3泛化 Task 6 §6.3：快照↔画布一致性（语料 gated）。
/// 同一份图元、同一 rect、同一视口 1600×1000、同为 Refined 档：
/// 真实语料至少覆盖模型全幅/半幅 Intersect 瓦片；纸面布局优先取真实语料首个可渲染幅面，
/// 本批语料无可用视口时由独立合成布局夹具保证 facet 非 vacuous，不把缺失伪装成真实覆盖。
/// <see cref="RenderSnapshotProvider.RenderPng"/>（SnapshotControl 直出）与
/// <see cref="DrawingCanvas"/>（DisableCache 直绘、Refined）必须结构一致
/// （实绘帧计数 ±1，仅容边界舍入）且像素抽样（每 16×16 取 1 点）差异率 &lt; 2%。
/// 两路投影同源（CanvasProjection.FitView ≡ vm.Fit 口径，0.9 留白+居中），差异只可能来自
/// 裁剪/降级/绘制管线漂移——正是本不变量要抓的。结构对拍含降级集合：
/// <c>provider.LastSnapshotDowngraded == canvas.LastHatchDowngraded &gt; 0</c>（spec §6.3「降级集合」面），
/// 且至少一个幅面被真实对拍（防空幅面 continue 全体 vacuous），并要求语料里至少发生过一次真实降级
/// （两侧同为 false 时等值断言仍绿 → 用存在性断言把「降级 facet 从未执行」逼成红，Task7 加固）。
/// 语料缺失静默返回；无计时断言。
/// </summary>
public class SnapshotCanvasParityTests
{
    private const int W = 1600;
    private const int H = 1000;
    private const int SampleStride = 16;
    private const double MaxDiffRate = 0.02;
    private const int ChannelEpsilon = 32; // 抗锯齿/浮点抖动容差（背景两路同 #1E1E1E，非差异源）

    [AvaloniaFact]
    public void Snapshot_AndCanvas_Agree_CorpusGated()
    {
        CorpusTestLocator.EnsureValid();
        var drawings = CorpusTestLocator.Drawings();
        if (drawings.Count == 0) return; // CI 无语料：等价 Skip（不 Assert.Fail）

        int comparedSheets = 0, modelTiles = 0, layoutSheets = 0, downgradedSheets = 0;
        foreach (string path in drawings)
        {
            string rel = Path.GetRelativePath(CorpusTestLocator.Resolve()!, path).Replace('\\', '/');
            string tempDir = Path.Combine(Path.GetTempPath(), "parity-case-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string copy = Path.Combine(tempDir, Path.GetFileName(path));
            try
            {
                File.Copy(path, copy);
                var session = DrawingSession.Load(copy);
                var model = session.Sheets.FirstOrDefault(s => s.LayoutName == null);
                Assert.True(model is not null, $"{rel}: 语料图纸缺模型幅面");

                IReadOnlyList<RenderItem> modelSource = RenderModelBuilder.Build(session);
                var fullRect = model!.FrameBounds;
                var fullItems = RenderModelBuilder.CropToFrame(modelSource, fullRect);
                Assert.True(fullItems.Count > 0, $"{rel}: 模型全幅裁剪为空");
                if (CompareScenario(session, model, fullRect, fullItems, rel + "/model-full")) downgradedSheets++;
                comparedSheets++;

                // 模型半幅瓦片：至少一张图走 CropToFrameIntersect，覆盖跨瓦片几何而非仅锚点裁剪。
                if (modelTiles == 0)
                {
                    var halfRect = (fullRect.MinX, fullRect.MinY,
                        (fullRect.MinX + fullRect.MaxX) / 2, (fullRect.MinY + fullRect.MaxY) / 2);
                    var tileItems = RenderModelBuilder.CropToFrameIntersect(modelSource, halfRect);
                    if (tileItems.Count > 0)
                    {
                        if (CompareScenario(session, model, halfRect, tileItems, rel + "/model-half-intersect")) downgradedSheets++;
                        comparedSheets++;
                        modelTiles++;
                    }
                }

                // 纸面布局全幅：真实语料若有可渲染布局则优先纳入；无布局时仍由合成夹具覆盖，不要求本批语料凭空提供。
                if (layoutSheets == 0)
                    foreach (var layout in session.Sheets.Where(s => s.LayoutName != null))
                    {
                        var layoutItems = RenderModelBuilder.CropToFrame(BuildLayoutSource(session, layout), layout.FrameBounds);
                        if (layoutItems.Count == 0) continue;
                        if (CompareScenario(session, layout, layout.FrameBounds, layoutItems, rel + "/layout-full")) downgradedSheets++;
                        comparedSheets++;
                        layoutSheets++;
                        break;
                    }
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); }
                catch (IOException ex) { Console.WriteLine($"WARN temp cleanup failed: {tempDir}: {ex.GetType().Name}: {ex.Message}"); }
            }
        }
        Assert.True(modelTiles > 0, "语料在场却未执行任何模型半幅瓦片对拍");
        Assert.True(comparedSheets > 0, "语料在场却全部空幅面：对拍 vacuous");
        Assert.True(downgradedSheets > 0,
            $"语料在场、对拍 {comparedSheets} 幅面/瓦片，却无一次真实 Hatch 降级：降级集合 facet 未执行（vacuous）");
    }

    [AvaloniaFact]
    public void Snapshot_AndCanvas_Agree_SyntheticPaperLayout()
    {
        string path = DxfFixture.CreateTempDxf(doc =>
        {
            doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(1000, 0, 0) });
            doc.Entities.Add(new Line { StartPoint = new XYZ(5000, 5000, 0), EndPoint = new XYZ(6000, 5000, 0) });
            var layout = new Layout("布局1");
            doc.Layouts.Add(layout);
            layout.AddViewport(new Viewport
            {
                Center = new XYZ(500, 350, 0), Width = 1000, Height = 700,
                ViewTarget = new XYZ(0, 0, 0), ViewHeight = 200,
            });
        });
        try
        {
            var session = DrawingSession.Load(path);
            var layout = session.Sheets.Single(s => s.LayoutName != null);
            var rect = layout.FrameBounds;
            var items = RenderModelBuilder.CropToFrame(BuildLayoutSource(session, layout), rect);
            Assert.NotEmpty(items);
            CompareScenario(session, layout, rect, items, "synthetic/layout-full");
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".working.dxf");
        }
    }

    private static bool CompareScenario(DrawingSession session, SheetRecord sheet,
        (double MinX, double MinY, double MaxX, double MaxY) rect, IReadOnlyList<RenderItem> items, string label)
    {
        var provider = new RenderSnapshotProvider(session) { CaptureDecisionsForTests = true };
        byte[] png = provider.RenderPng(sheet.SheetId, rect, W, H);
        int snapCount = provider.LastSnapshotItemCount;
        Assert.True(snapCount > 0, $"{label}: provider 空帧（LastSnapshotItemCount={snapCount}）");

        var vm = new CanvasViewModel(items);
        vm.Fit(rect, W, H);
        var canvas = new DrawingCanvas(vm) { CaptureDrawerDecisionsForTests = true };
        var host = new Window
        {
            Width = W, Height = H, SystemDecorations = SystemDecorations.None, Content = canvas,
        };
        try
        {
            host.Show();
            Dispatcher.UIThread.RunJobs();
            canvas.Measure(new Size(W, H));
            canvas.Arrange(new Rect(0, 0, W, H));
            vm.Fit(rect, W, H); // 覆写挂树首帧按内容包围盒的自动 fit
            canvas.DisableCacheForTests = true;
            canvas.SetQualityForTests(RenderQuality.Refined);
            byte[] canvasPng;
            using (var rtb = new RenderTargetBitmap(new PixelSize(W, H)))
            {
                rtb.Render(canvas);
                using var ms = new MemoryStream();
                rtb.Save(ms);
                canvasPng = ms.ToArray();
            }
            int canvasCount = canvas.LastDrawnItemCount;
            Assert.True(Math.Abs(snapCount - canvasCount) <= 1,
                $"{label}: 帧计数漂移 snapshot={snapCount} canvas={canvasCount}（允许 ±1）");
            bool canvasDowngraded = canvas.LastHatchDowngraded > 0;
            Assert.Equal(provider.LastSnapshotDowngraded, canvasDowngraded);

            string[] common = provider.LastSnapshotDecisions.Keys
                .Intersect(canvas.LastItemDecisions.Keys, StringComparer.Ordinal)
                .OrderBy(h => h, StringComparer.Ordinal).ToArray();
            var commonSet = common.ToHashSet(StringComparer.Ordinal);
            Assert.True(common.Length > 100 || common.Length > canvas.LastItemDecisions.Count * 0.10,
                $"{label}: 逐项对拍交集仅 {common.Length}/{canvas.LastItemDecisions.Count}，比较集 vacuous");
            foreach (string handle in common)
                Assert.Equal(canvas.LastItemDecisions[handle], provider.LastSnapshotDecisions[handle]);

            string[] snapBoxes = provider.LastSnapshotDrawnBounds.Keys
                .Where(h => commonSet.Contains(h)).OrderBy(h => h, StringComparer.Ordinal).ToArray();
            string[] canvasBoxes = canvas.LastItemDrawnBounds.Keys
                .Where(h => commonSet.Contains(h)).OrderBy(h => h, StringComparer.Ordinal).ToArray();
            Assert.Equal(canvasBoxes, snapBoxes);
            foreach (string handle in snapBoxes)
            {
                Rect a = provider.LastSnapshotDrawnBounds[handle];
                Rect b = canvas.LastItemDrawnBounds[handle];
                Assert.True(Math.Abs(a.X - b.X) <= 1e-6 && Math.Abs(a.Y - b.Y) <= 1e-6
                    && Math.Abs(a.Width - b.Width) <= 1e-6 && Math.Abs(a.Height - b.Height) <= 1e-6,
                    $"{label}: bbox 漂移 handle={handle} snapshot={a} canvas={b}");
            }
            var snapSkipped = provider.LastSnapshotSkippedTextHandles
                .Where(h => commonSet.Contains(h)).ToHashSet(StringComparer.Ordinal);
            var canvasSkipped = canvas.LastSkippedTextHandles
                .Where(h => commonSet.Contains(h)).ToHashSet(StringComparer.Ordinal);
            Assert.True(snapSkipped.SetEquals(canvasSkipped),
                $"{label}: 文本 skip 集合不一致 snapshot=[{string.Join(',', snapSkipped.Order())}] canvas=[{string.Join(',', canvasSkipped.Order())}]");
            Assert.All(snapSkipped, h => Assert.Equal(RenderDecision.Skip, provider.LastSnapshotDecisions[h]));

            (double Rate, string First) diff = PixelDiff(png, canvasPng);
            Assert.True(diff.Rate < MaxDiffRate,
                $"{label}: 像素抽样差异率 {diff.Rate:P2} ≥ {MaxDiffRate:P0}；首差异 {diff.First}");
            return canvasDowngraded;
        }
        finally
        {
            host.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    /// <summary>布局幅面源（与 provider/MainWindow 同口径）：纸面图元 → 视口内模型 → 锁定视口框。</summary>
    private static IReadOnlyList<RenderItem> BuildLayoutSource(DrawingSession session, SheetRecord sheet)
    {
        string? vpHandle = sheet.TitleAttributes.GetValueOrDefault("viewportHandle");
        var vp = session.Doc.Layouts.Select(l => l.AssociatedBlock)
            .Where(b => b != null).SelectMany(b => b!.Entities)
            .OfType<ACadSharp.Entities.Viewport>()
            .FirstOrDefault(v => v.Handle.ToString() == vpHandle);
        if (vp is null) return Array.Empty<RenderItem>();
        var ctx = EditRouting.ContextFrom(vp);
        return RenderModelBuilder.ComposeLayout(session.Doc, sheet.LayoutName!, ctx is null ? null : vp);
    }

    /// <summary>两 PNG 每 16×16 取 1 点，任通道差 &gt; <see cref="ChannelEpsilon"/> 记差异；返回（差异率, 首差异诊断）。</summary>
    private static (double Rate, string First) PixelDiff(byte[] pngA, byte[] pngB)
    {
        (int W, int H, byte[] Px) a = Decode(pngA);
        (int W, int H, byte[] Px) b = Decode(pngB);
        Assert.Equal(a.W, b.W);
        Assert.Equal(a.H, b.H);
        int samples = 0, diff = 0;
        string first = "-";
        for (int y = 0; y < a.H; y += SampleStride)
            for (int x = 0; x < a.W; x += SampleStride)
            {
                int i = (y * a.W + x) * 4;
                samples++;
                for (int c = 0; c < 3; c++)
                    if (Math.Abs(a.Px[i + c] - b.Px[i + c]) > ChannelEpsilon)
                    {
                        diff++;
                        if (diff == 1)
                            first = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                                $"({x},{y}) A=#{a.Px[i + 2]:X2}{a.Px[i + 1]:X2}{a.Px[i]:X2} B=#{b.Px[i + 2]:X2}{b.Px[i + 1]:X2}{b.Px[i]:X2}");
                        break;
                    }
            }
        return ((double)diff / samples, first);
    }

    private static (int W, int H, byte[] Px) Decode(byte[] png)
    {
        using var bmp = new Bitmap(new MemoryStream(png));
        int w = bmp.PixelSize.Width, h = bmp.PixelSize.Height;
        var wb = new WriteableBitmap(bmp.PixelSize, bmp.Dpi, PixelFormat.Bgra8888, AlphaFormat.Premul);
        using (ILockedFramebuffer fb = wb.Lock()) bmp.CopyPixels(fb, AlphaFormat.Premul);
        byte[] px = new byte[w * h * 4];
        using (ILockedFramebuffer fb = wb.Lock())
            for (int y = 0; y < h; y++)
                Marshal.Copy(fb.Address + y * fb.RowBytes, px, y * w * 4, w * 4);
        wb.Dispose();
        return (w, h, px);
    }
}
