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
using CadAgent.View.Controls;
using CadAgent.View.Rendering;
using CadAgent.View.ViewModels;

namespace CadAgent.View.Tests;

/// <summary>
/// 项3泛化 Task 6 §6.3：快照↔画布一致性（语料 gated）。
/// 同一份图元、同一 rect（首幅面 FrameBounds）、同一视口 1600×1000、同为 Refined 档：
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

        int comparedSheets = 0; // 防空幅面 continue 把整测 vacuous 化（Task6 复审 Minor）
        int downgradedSheets = 0; // 防「两侧同为 false」让降级集合对拍全体 vacuous（Task7 加固）
        foreach (string path in drawings)
        {
            string rel = Path.GetRelativePath(CorpusTestLocator.Resolve()!, path);
            string tempDir = Path.Combine(Path.GetTempPath(), "parity-case-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            string copy = Path.Combine(tempDir, Path.GetFileName(path));
            try
            {
                File.Copy(path, copy);
                var session = DrawingSession.Load(copy);
                var sheet = session.Sheets.FirstOrDefault(s => s.LayoutName == null) ?? session.Sheets.FirstOrDefault();
                Assert.NotNull(sheet); // 语料每图至少一个幅面（M1 基线前提；无幅面=登记簿泛化失败）
                var rect = sheet!.FrameBounds;
                IReadOnlyList<RenderItem> source = sheet.LayoutName == null
                    ? RenderModelBuilder.Build(session)
                    : BuildViewportSource(session, sheet);
                var items = RenderModelBuilder.CropToFrame(source, rect);
                if (items.Count == 0) continue; // 空幅面（如纯布局图）：对拍 vacuous，交由其他语料断言

                // ---- 快照路 ----
                var provider = new RenderSnapshotProvider(session) { CaptureDecisionsForTests = true };
                byte[] png = provider.RenderPng(sheet.SheetId, rect, W, H);
                int snapCount = provider.LastSnapshotItemCount;
                Assert.True(snapCount >= 0, $"{rel}: provider seam 未写入（LastSnapshotItemCount={snapCount}）");

                // ---- 画布路（同图元/同 rect/同尺寸/Refined/直绘） ----
                // 注意顺序：DrawingCanvas.OnSizeChanged 会在挂树首帧用 Bounds(Items) 自动 Fit——
                // 必须先 Show+RunJobs 让该回调落地，再显式 vm.Fit(rect)（与快照 FitView(rect) 同参），
                // 否则视口锚定到图元包围盒而非幅面 rect，产生整体位移假差异（首轮实证 3% 差异率根因）。
                var vm = new CanvasViewModel(items);
                vm.Fit(rect, W, H);
                var canvas = new DrawingCanvas(vm) { CaptureDrawerDecisionsForTests = true };
                var host = new Window
                {
                    Width = W,
                    Height = H,
                    SystemDecorations = SystemDecorations.None,
                    Content = canvas,
                };
                host.Show();
                Dispatcher.UIThread.RunJobs();
                canvas.Measure(new Size(W, H));
                canvas.Arrange(new Rect(0, 0, W, H));
                vm.Fit(rect, W, H); // 覆写自动 fit（OnSizeChanged 可能已按内容包围盒重 Fit）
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
                host.Close();
                Dispatcher.UIThread.RunJobs();
                int canvasCount = canvas.LastDrawnItemCount;

                // ---- 结构一致 ----
                Assert.True(Math.Abs(snapCount - canvasCount) <= 1,
                    $"{rel}: 帧计数漂移 snapshot={snapCount} canvas={canvasCount}（允许 ±1 边界舍入）");
                // §6.3 结构对拍补齐（Task6 复审 Important）：降级集合行为两侧一致——
                // 快照 LastSnapshotDowngraded seam 此前零断言，现与画布直绘抽屉同判据对拍。
                bool canvasDowngraded = canvas.LastHatchDowngraded > 0;
                Assert.Equal(provider.LastSnapshotDowngraded, canvasDowngraded);

                // §6.3 逐项结构对拍：快照预裁剪、画布按视口 cull，因此按渲染句柄取交集；
                // 但交集必须非平凡，防止只匹到 1 个图元却声称整幅结构一致。
                string[] common = provider.LastSnapshotDecisions.Keys
                    .Intersect(canvas.LastItemDecisions.Keys, StringComparer.Ordinal)
                    .OrderBy(h => h, StringComparer.Ordinal).ToArray();
                Assert.True(common.Length > 100 || common.Length > canvas.LastItemDecisions.Count * 0.10,
                    $"{rel}: 逐项对拍交集仅 {common.Length}/{canvas.LastItemDecisions.Count}，比较集 vacuous");
                foreach (string handle in common)
                    Assert.Equal(canvas.LastItemDecisions[handle], provider.LastSnapshotDecisions[handle]);

                string[] snapBoxes = provider.LastSnapshotDrawnBounds.Keys
                    .Where(h => common.Contains(h, StringComparer.Ordinal)).OrderBy(h => h, StringComparer.Ordinal).ToArray();
                string[] canvasBoxes = canvas.LastItemDrawnBounds.Keys
                    .Where(h => common.Contains(h, StringComparer.Ordinal)).OrderBy(h => h, StringComparer.Ordinal).ToArray();
                Assert.Equal(canvasBoxes, snapBoxes);
                foreach (string handle in snapBoxes)
                {
                    Rect a = provider.LastSnapshotDrawnBounds[handle];
                    Rect b = canvas.LastItemDrawnBounds[handle];
                    Assert.True(Math.Abs(a.X - b.X) <= 1e-6 && Math.Abs(a.Y - b.Y) <= 1e-6
                        && Math.Abs(a.Width - b.Width) <= 1e-6 && Math.Abs(a.Height - b.Height) <= 1e-6,
                        $"{rel}: bbox 漂移 handle={handle} snapshot={a} canvas={b}");
                }
                var snapSkipped = provider.LastSnapshotSkippedTextHandles
                    .Where(h => common.Contains(h, StringComparer.Ordinal)).ToHashSet(StringComparer.Ordinal);
                var canvasSkipped = canvas.LastSkippedTextHandles
                    .Where(h => common.Contains(h, StringComparer.Ordinal)).ToHashSet(StringComparer.Ordinal);
                Assert.True(snapSkipped.SetEquals(canvasSkipped),
                    $"{rel}: 文本 skip 集合不一致 snapshot=[{string.Join(',', snapSkipped.Order())}] " +
                    $"canvas=[{string.Join(',', canvasSkipped.Order())}]");
                Assert.All(snapSkipped, h => Assert.Equal(RenderDecision.Skip, provider.LastSnapshotDecisions[h]));

                comparedSheets++;
                if (canvasDowngraded) downgradedSheets++; // 记录一次「两侧一致且确已发生」的真实降级

                // ---- 像素抽样对拍 ----
                (double Rate, string First) diff = PixelDiff(png, canvasPng);
                Assert.True(diff.Rate < MaxDiffRate,
                    $"{rel}: 像素抽样差异率 {diff.Rate:P2} ≥ {MaxDiffRate:P0}（snapshot vs canvas）；首差异 {diff.First}");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch (IOException) { }
            }
        }
        Assert.True(comparedSheets > 0, "语料在场却全部空幅面 continue：对拍 vacuous，不变量未真正执行");
        // 存在性断言（Task7 加固）：降级集合对拍两侧同为 false 时 Assert.Equal 仍绿 → 须确认语料里
        // 至少一个幅面真的发生过一次 Hatch 降级（LastSnapshotDowngraded==LastHatchDowngraded>0==true），
        // 否则 §6.3「降级集合」facet 从未被执行、断言沦为同义反复。此事实不达标即红，不得静默。
        Assert.True(downgradedSheets > 0,
            $"语料在场、对拍 {comparedSheets} 幅面，却无一次真实 Hatch 降级（LastSnapshotDowngraded/LastHatchDowngraded 恒 false）：" +
            "降级集合 facet 从未被执行（vacuous）。请核实语料确无降级并显式记录该事实，而非让本不变量静默通过。");
    }

    /// <summary>布局幅面源（与 provider 同口径）：sheet 关联视口 → BuildViewport 纸面坐标。</summary>
    private static IReadOnlyList<RenderItem> BuildViewportSource(DrawingSession session, SheetRecord sheet)
    {
        string? vpHandle = sheet.TitleAttributes.GetValueOrDefault("viewportHandle");
        var vp = session.Doc.Layouts.Select(l => l.AssociatedBlock)
            .Where(b => b != null).SelectMany(b => b!.Entities)
            .OfType<ACadSharp.Entities.Viewport>()
            .FirstOrDefault(v => v.Handle.ToString() == vpHandle);
        return vp is null ? Array.Empty<RenderItem>() : RenderModelBuilder.BuildViewport(session.Doc, vp);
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
