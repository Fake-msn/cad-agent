using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using CadAgent.View.Controls;
using CadAgent.View.Rendering;
using CadAgent.View.ViewModels;

namespace CadAgent.View.Tests;

/// <summary>
/// 项3 泛化 Task 3：RenderOptions 阈值配置化。
/// 前 5 例覆盖载入语义（默认逐值等同 / 部分覆盖 / 非法 JSON fail-open / 越界回退+警告 /
/// 缺文件警告）；后 2 例证明注入真正到达渲染（tinyExtentPx 放大 → 线退化为 1px 点，
/// 像素差判别）与测试 seam 优先级（直接注入 options 不经 JSON 校验）。
/// </summary>
public class RenderOptionsTests
{
    [Fact]
    public void Default_MatchesLegacyConstants()
    {
        var o = RenderOptions.Default;
        Assert.Equal(32, o.Index.MinCellsPerAxis);
        Assert.Equal(512, o.Index.MaxCellsPerAxis);
        Assert.Equal(64, o.Index.MaxCellsPerItem);
        Assert.Equal(4, o.Quality.Refined.HatchMinAreaPx2);
        Assert.Equal(2000, o.Quality.Refined.HatchMaxPoints);
        Assert.Equal(0.5, o.Quality.Refined.TinyExtentPx);
        Assert.Equal(0.5, o.Quality.Refined.SimplifyStepPx);
        Assert.Equal(2, o.Quality.Refined.TextSkipBelowPx);
        Assert.Equal(6, o.Quality.Refined.TextSimplifyBelowPx);
        Assert.Equal(16, o.Quality.Interactive.HatchMinAreaPx2);
        Assert.Equal(500, o.Quality.Interactive.HatchMaxPoints);
        Assert.Equal(2000, o.Selection.MaxPoints);
        Assert.Equal(0.25, o.Selection.MaxViewportFraction);
        Assert.Equal(128, o.Cache.MarginPx);
        Assert.Equal(150, o.Cache.IdleRefineMs);
        Assert.Equal(0.6, o.Text.WidthPerHeight);
    }

    [Fact]
    public void Load_PartialJson_OverridesOnlyGivenFields()
    {
        string path = Path.Combine(Path.GetTempPath(), "render-options-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, """{ "quality": { "refined": { "hatchMaxPoints": 1234 } }, "cache": { "marginPx": 64 } }""");
        try
        {
            var result = RenderOptions.Load(path);
            Assert.Empty(result.Warnings);
            Assert.Equal(1234, result.Options.Quality.Refined.HatchMaxPoints);
            Assert.Equal(4, result.Options.Quality.Refined.HatchMinAreaPx2);
            Assert.Equal(64, result.Options.Cache.MarginPx);
            Assert.Equal(150, result.Options.Cache.IdleRefineMs);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Load_InvalidJson_FallsBackToDefaultWithWarning()
    {
        string path = Path.Combine(Path.GetTempPath(), "render-options-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, "{ not json");
        try
        {
            var result = RenderOptions.Load(path);
            Assert.Equal(2000, result.Options.Quality.Refined.HatchMaxPoints);
            Assert.Contains(result.Warnings, w => w.Contains("config invalid", StringComparison.Ordinal));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Load_OutOfRange_ClampsFieldToDefaultWithWarning()
    {
        string path = Path.Combine(Path.GetTempPath(), "render-options-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(path, """{ "index": { "minCellsPerAxis": 0, "maxCellsPerAxis": 99999 }, "selection": { "maxViewportFraction": 2 } }""");
        try
        {
            var result = RenderOptions.Load(path);
            Assert.Equal(32, result.Options.Index.MinCellsPerAxis);
            Assert.Equal(512, result.Options.Index.MaxCellsPerAxis);
            Assert.Equal(0.25, result.Options.Selection.MaxViewportFraction);
            Assert.NotEmpty(result.Warnings);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Load_MissingFile_WarnsButKeepsDefault()
    {
        var result = RenderOptions.Load(Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".json"));
        Assert.Equal(2000, result.Options.Quality.Refined.HatchMaxPoints);
        Assert.Single(result.Warnings);
    }

    // ---- 注入到达渲染（判别式：像素差，而非仅计数器）----

    private static RenderItem Line(string handle, double x0, double y0, double x1, double y1) =>
        new(RenderKind.Line, new[] { (x0, y0), (x1, y1) }, "0", 0xFFFFFF, null, 0, 0, handle);

    /// <summary>长线 + 折线 + 圆：默认档全部按几何绘制；tinyExtentPx 注大后全部退化为 1px 点。</summary>
    private static IReadOnlyList<RenderItem> InjectionItems() => new RenderItem[]
    {
        Line("A", 0, 0, 100, 20),
        Line("B", 10, 40, 90, 60),
        new(RenderKind.Polyline, new[] { (0.0, 80.0), (50.0, 70.0), (100.0, 90.0) }, "0", 0x00FF00, null, 0, 0, "P"),
        new(RenderKind.Circle, new[] { (50.0, 30.0), (25.0, 0.0) }, "0", 0xFF0000, null, 0, 0, "C"),
    };

    /// <summary>基于默认阈值只改 Refined.TinyExtentPx（其余逐值取默认，排除混淆变量）。</summary>
    private static RenderOptions WithRefinedTinyExtent(double px)
    {
        var d = new QualityOptions();
        return new RenderOptions
        {
            Quality = new QualityOptions
            {
                Refined = new QualityThresholds
                {
                    HatchMinAreaPx2 = d.Refined.HatchMinAreaPx2,
                    HatchMaxPoints = d.Refined.HatchMaxPoints,
                    TinyExtentPx = px,
                    SimplifyStepPx = d.Refined.SimplifyStepPx,
                    TextSkipBelowPx = d.Refined.TextSkipBelowPx,
                    TextSimplifyBelowPx = d.Refined.TextSimplifyBelowPx,
                },
                // Interactive 同注大：本例全程 Refined 渲染，此值仅防计时器竞态分支歧义。
                Interactive = new QualityThresholds
                {
                    HatchMinAreaPx2 = d.Interactive.HatchMinAreaPx2,
                    HatchMaxPoints = d.Interactive.HatchMaxPoints,
                    TinyExtentPx = px,
                    SimplifyStepPx = d.Interactive.SimplifyStepPx,
                    TextSkipBelowPx = d.Interactive.TextSkipBelowPx,
                    TextSimplifyBelowPx = d.Interactive.TextSimplifyBelowPx,
                },
            },
        };
    }

    private static WriteableBitmap RenderFrame(IReadOnlyList<RenderItem> items, RenderOptions? options,
        out int drawnItems)
    {
        var vm = options is null ? new CanvasViewModel(items) : new CanvasViewModel(items, options);
        var canvas = options is null ? new DrawingCanvas(vm) : new DrawingCanvas(vm, options);
        canvas.DisableCacheForTests = true; // 直绘对照：绕开位图缓存，像素只反映 LOD 阈值
        var window = new Window { Width = 300, Height = 200, Content = canvas };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            window.CaptureRenderedFrame(); // 先消耗一帧，确保布局/Fit 完成
            WriteableBitmap? frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            drawnItems = canvas.LastDrawnItemCount;
            return frame!;
        }
        finally { window.Close(); }
    }

    /// <summary>亮像素数（任通道 ≥128；背景 #1E1E1E 与 1px 点外发光不计）。</summary>
    private static int BrightPixels(WriteableBitmap frame)
    {
        using ILockedFramebuffer fb = frame.Lock();
        int count = 0;
        for (int y = 0; y < fb.Size.Height; y++)
            for (int x = 0; x < fb.Size.Width; x++)
            {
                int offset = y * fb.RowBytes + x * 4;
                bool bright = false;
                for (int c = 0; c < 3; c++)
                    if (Marshal.ReadByte(fb.Address, offset + c) >= 128) { bright = true; break; }
                if (bright) count++;
            }
        return count;
    }

    /// <summary>通道差 >threshold 的像素数。</summary>
    private static int DifferingPixels(WriteableBitmap a, WriteableBitmap b, int threshold)
    {
        Assert.Equal(a.PixelSize, b.PixelSize);
        using ILockedFramebuffer fa = a.Lock();
        using ILockedFramebuffer fb = b.Lock();
        int count = 0;
        for (int y = 0; y < fa.Size.Height; y++)
            for (int x = 0; x < fa.Size.Width; x++)
            {
                int offset = y * fa.RowBytes + x * 4;
                bool differs = false;
                for (int c = 0; c < 3 && !differs; c++)
                    differs = Math.Abs(Marshal.ReadByte(fa.Address, offset + c)
                        - Marshal.ReadByte(fb.Address, offset + c)) > threshold;
                if (differs) count++;
            }
        return count;
    }

    [AvaloniaFact]
    public void InjectedOptions_TinyExtentPxReachesRendering_PixelDiscriminated()
    {
        IReadOnlyList<RenderItem> items = InjectionItems();

        WriteableBitmap baseline = RenderFrame(items, options: null, out int drawnDefault);
        WriteableBitmap injected = RenderFrame(items, WithRefinedTinyExtent(1000), out int drawnInjected);
        using (baseline)
        using (injected)
        {
            // 计数面：两帧进入绘制的图元数一致（LoD 只降级视觉，不改绘制集合——仅看计数不可判别）。
            Assert.Equal(4, drawnDefault);
            Assert.Equal(drawnDefault, drawnInjected);
            // 像素面：tinyExtentPx=1000 令全部线/折线/圆退化为 1px 点 → 亮像素骤减、逐像素有实质差。
            int brightDefault = BrightPixels(baseline);
            int brightInjected = BrightPixels(injected);
            Assert.True(brightDefault > 300, $"默认档应画出整线（亮像素 {brightDefault}）");
            Assert.True(brightInjected < brightDefault / 4,
                $"注入档图元应塌缩为点（亮像素 {brightInjected} << {brightDefault}）");
            Assert.True(DifferingPixels(baseline, injected, 8) > 100,
                "默认帧与注入帧须有实质像素差（注入确实到达渲染路径）");
        }
    }

    [AvaloniaFact]
    public void DefaultOptions_RenderIdenticalToLegacySeamPath()
    {
        // 默认注入路径（显式传 RenderOptions.Default）与不传参数逐像素一致：默认零变化。
        IReadOnlyList<RenderItem> items = InjectionItems();
        WriteableBitmap implicitDefault = RenderFrame(items, options: null, out _);
        WriteableBitmap explicitDefault = RenderFrame(items, RenderOptions.Default, out _);
        using (implicitDefault)
        using (explicitDefault)
            Assert.Equal(0, DifferingPixels(implicitDefault, explicitDefault, 8));
    }
}
