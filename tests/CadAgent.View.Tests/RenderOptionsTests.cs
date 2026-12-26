using System.Reflection;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CadAgent.View.Controls;
using CadAgent.View.Rendering;
using CadAgent.View.Services;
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
        Assert.Equal(1.0, o.Quality.Interactive.TinyExtentPx);
        Assert.Equal(1.0, o.Quality.Interactive.SimplifyStepPx);
        Assert.Equal(4, o.Quality.Interactive.TextSkipBelowPx);
        Assert.Equal(10, o.Quality.Interactive.TextSimplifyBelowPx);
        Assert.Equal(2000, o.Selection.MaxPoints);
        Assert.Equal(0.25, o.Selection.MaxViewportFraction);
        Assert.Equal(128, o.Cache.MarginPx);
        Assert.Equal(150, o.Cache.IdleRefineMs);
        Assert.Equal(1.2, o.Interaction.WheelZoomBase);
        Assert.Equal(5, o.Interaction.PickTolerancePx);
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

    [Fact]
    public void IndexOptions_CustomCellRange_ChangesActualGridDimensions()
    {
        IReadOnlyList<RenderItem> items = new[] { Line("A", 0, 0, 100, 100), Line("B", 10, 10, 90, 90) };
        var small = new RenderItemIndex(items, RenderOptions.Default with
        {
            Index = new IndexOptions { MinCellsPerAxis = 2, MaxCellsPerAxis = 2, MaxCellsPerItem = 64 },
        });
        var large = new RenderItemIndex(items, RenderOptions.Default with
        {
            Index = new IndexOptions { MinCellsPerAxis = 7, MaxCellsPerAxis = 7, MaxCellsPerItem = 64 },
        });
        Assert.Equal(2, small.CellsX);
        Assert.Equal(2, small.CellsY);
        Assert.Equal(7, large.CellsX);
        Assert.Equal(7, large.CellsY);
    }

    [Fact]
    public void QualityThresholds_CustomValues_ChangeAllDecisionOutcomes()
    {
        var defaults = new QualityOptions();
        var custom = new QualityOptions
        {
            Refined = defaults.Refined with { TextSkipBelowPx = 1, TextSimplifyBelowPx = 3, HatchMinAreaPx2 = 100, HatchMaxPoints = 2, TinyExtentPx = 2 },
            Interactive = defaults.Interactive with { TextSkipBelowPx = 8, TextSimplifyBelowPx = 12, HatchMinAreaPx2 = 200, HatchMaxPoints = 1, TinyExtentPx = 4 },
        };
        foreach (RenderQuality quality in new[] { RenderQuality.Refined, RenderQuality.Interactive })
        {
            bool refined = quality == RenderQuality.Refined;
            Assert.NotEqual(RenderItemDrawer.DecideText(5, quality), RenderItemDrawer.DecideText(5, quality, custom));
            Assert.NotEqual(RenderItemDrawer.DecideHatch(2, 50, quality), RenderItemDrawer.DecideHatch(2, 50, quality, custom));
            Assert.NotEqual(RenderItemDrawer.DecideTiny(1.5, quality), RenderItemDrawer.DecideTiny(1.5, quality, custom));
            Assert.Equal(RenderDecision.Skip, RenderItemDrawer.DecideText(refined ? 0.5 : 7, quality, custom));
            Assert.Equal(RenderDecision.Simplified, RenderItemDrawer.DecideTiny(0.5, quality, custom));
        }
    }

    [Fact]
    public void SelectionOptions_CustomBudgets_ChangeOverBudgetDecision()
    {
        var projection = new CanvasProjection(0, 0, 1, 0, 0, 0, 0, 200, 200);
        var item = new RenderItem(RenderKind.Polyline, new[] { (0.0, 0.0), (60.0, 0.0), (60.0, 60.0) }, "0", 0xFFFFFF, null, 0, 0, "P");
        Assert.False(RenderItemDrawer.IsOverBudget(projection, item));
        Assert.True(RenderItemDrawer.IsOverBudget(projection, item, new SelectionOptions { MaxViewportFraction = 0.01 }));
        Assert.True(RenderItemDrawer.IsOverBudget(projection, item, new SelectionOptions { MaxPoints = 2 }));
    }

    [AvaloniaFact]
    public void QualityThresholds_CustomSimplifyStep_ChangesKeptVertexCount()
    {
        var item = new RenderItem(RenderKind.Polyline,
            Enumerable.Range(0, 101).Select(i => ((double)i, 0.0)).ToArray(), "0", 0xFFFFFF, null, 0, 0, "P");
        var projection = new CanvasProjection(0, 0, 1, 20, 50, 0, 0, 200, 100);
        var pens = new PenResolver();
        int Kept(double step)
        {
            var options = RenderOptions.Default with
            {
                Quality = new QualityOptions { Refined = new QualityOptions().Refined with { SimplifyStepPx = step }, Interactive = new QualityOptions().Interactive },
            };
            using var bitmap = new RenderTargetBitmap(new PixelSize(200, 100));
            using var context = bitmap.CreateDrawingContext();
            var drawer = new RenderItemDrawer(options);
            drawer.Draw(context, projection, new[] { item }, null, RenderQuality.Refined, pens, null, null, null, cull: false);
            return drawer.LastSimplifiedVertexCount;
        }
        Assert.True(Kept(0.01) > Kept(4));
        Assert.Equal(101, Kept(0.01));
        Assert.Equal(26, Kept(4));
    }

    [AvaloniaTheory]
    [InlineData(0, true)]
    [InlineData(128, false)]
    public void CacheOptions_CustomMargin_ControlsPanBlitVersusRebuild(int margin, bool rebuild)
    {
        var options = RenderOptions.Default with { Cache = new CacheOptions { MarginPx = margin, IdleRefineMs = 150 } };
        var vm = new CanvasViewModel(InjectionItems(), options);
        var canvas = new DrawingCanvas(vm, options);
        var window = new Window { Width = 300, Height = 200, Content = canvas };
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame();
            int before = canvas.BaseRenderCount;
            Assert.True(before > 0);
            vm.PanBy(0, 10);
            Dispatcher.UIThread.RunJobs();
            window.CaptureRenderedFrame();
            Assert.Equal(rebuild, canvas.BaseRenderCount > before);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(0.5, false)]
    [InlineData(5, true)]
    public void InteractionOptions_CustomPickTolerance_IsConsumedByMainWindowToolClick(double tolerance, bool selected)
    {
        string path = CadAgent.Data.Tests.DxfFixture.CreateTempDxf(doc =>
            doc.Entities.Add(new ACadSharp.Entities.Line { StartPoint = new CSMath.XYZ(0, 0, 0), EndPoint = new CSMath.XYZ(100, 0, 0) }));
        string project = Path.Combine(Path.GetTempPath(), "pick-options-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(project);
        // UI 重设计：用例按窗口坐标点击画布；显式落盘经典布局偏好，避免悬浮默认浮卡消费首击。
        UiLayoutStore.Save(project, UiLayout.Classic);
        var vm = new MainViewModel(path, project);
        var options = RenderOptions.Default with { Interaction = new InteractionOptions { WheelZoomBase = 1.2, PickTolerancePx = tolerance } };
        var window = new MainWindow(vm, renderOptions: options);
        window.Show();
        try
        {
            Dispatcher.UIThread.RunJobs();
            var canvasVm = window.Canvas!;
            var canvas = window.GetVisualDescendants().OfType<DrawingCanvas>().Single();
            var moveTool = window.GetVisualDescendants().OfType<Button>().Single(b => (b.Content as string) == "移动");
            moveTool.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            (double sx, double sy) = canvasVm.WorldToScreen(50, 0);
            var point = canvas.TranslatePoint(new Point(sx, sy + 3), window)!.Value;
            window.MouseDown(point, Avalonia.Input.MouseButton.Left);
            window.MouseUp(point, Avalonia.Input.MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(selected, canvasVm.SelectedHandle is not null);
        }
        finally
        {
            window.Close();
            File.Delete(path);
            File.Delete(path + ".working.dxf");
            try { Directory.Delete(project, true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Validate_MinGreaterThanMax_CorrectsMaximumAndWarns()
    {
        var result = (RenderOptions.Default with
        {
            Index = new IndexOptions { MinCellsPerAxis = 4096, MaxCellsPerAxis = 99999 },
        }).Validate();
        Assert.True(result.Options.Index.MaxCellsPerAxis >= result.Options.Index.MinCellsPerAxis);
        Assert.Contains(result.Warnings, w => w.Contains("index.maxCellsPerAxis", StringComparison.Ordinal)
            && w.Contains("corrected", StringComparison.Ordinal));
    }

    // ---- M-3（Task3 复审）：Validate 后对偶不变式 skip < simplify 恒成立 ----

    /// <summary>默认阈值组起步，仅覆写 Refined 文本两阈值（排除其余字段越界回退的混淆）。</summary>
    private static RenderOptions WithRefinedText(double skip, double simplify)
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
                    TinyExtentPx = d.Refined.TinyExtentPx,
                    SimplifyStepPx = d.Refined.SimplifyStepPx,
                    TextSkipBelowPx = skip,
                    TextSimplifyBelowPx = simplify,
                },
                Interactive = d.Interactive,
            },
        };
    }

    [Fact]
    public void Validate_LargeSkipWithOutOfRangeSimplify_CorrectsPairAndWarns()
    {
        // skip=30 合法但大；simplify 越界回退默认 6 ≤ skip → 矛盾对。
        // Validate 必须强制修正 simplify = max(skip+0.1, 默认) 并警告指名修正。
        var r = WithRefinedText(30, 0).Validate();
        var t = r.Options.Quality.Refined;
        Assert.Equal(30, t.TextSkipBelowPx);
        Assert.Equal(Math.Max(30 + 0.1, new QualityOptions().Refined.TextSimplifyBelowPx), t.TextSimplifyBelowPx);
        Assert.True(t.TextSkipBelowPx < t.TextSimplifyBelowPx);
        Assert.Contains(r.Warnings, w => w.Contains("quality.refined.textSimplifyBelowPx", StringComparison.Ordinal)
            && w.Contains("pair invariant", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(30, 0)]      // simplify 越界(0) → 默认 6 ≤ skip → 修正为 30.1
    [InlineData(30, 200)]    // simplify 越界(200>64) → 默认 6 ≤ skip → 修正为 30.1
    [InlineData(30, 30.05)]  // 合法但低于下限 skip+0.1 → 回退默认 6 → 修正
    [InlineData(30, 31)]     // 合法且 > skip → 原值保留
    [InlineData(2, 6)]       // 默认对 → 不动
    [InlineData(0.1, 0.2)]   // 下限贴边对 → 保留
    public void Validate_TextPairInvariant_AlwaysSkipBelowSimplify(double skip, double simplify)
    {
        var r = WithRefinedText(skip, simplify).Validate();
        var t = r.Options.Quality.Refined;
        Assert.True(t.TextSkipBelowPx < t.TextSimplifyBelowPx,
            $"输入 skip={skip}/simplify={simplify} → validate 后 skip={t.TextSkipBelowPx} >= simplify={t.TextSimplifyBelowPx}");
    }

    // ---- M-1（Task3 复审）：DTO 防漂移——配置记录每个可写属性须在载入 DTO 有同名字段 ----

    /// <summary>
    /// 新增/改名 RenderOptions 任一可写属性而忘加对应 DTO 字段时，JSON 会静默忽略该项——
    /// 本反射测试按「每对（配置记录, 载入 DTO）逐属性对齐」钉死，漂移即失败。
    /// </summary>
    [Fact]
    public void LoadDto_CoversEverySettableOptionsProperty()
    {
        var pairs = new (Type Options, Type Dto)[]
        {
            (typeof(RenderOptions), typeof(RenderOptionsDto)),
            (typeof(IndexOptions), typeof(IndexOptionsDto)),
            (typeof(QualityOptions), typeof(QualityOptionsDto)),
            (typeof(QualityThresholds), typeof(QualityThresholdsDto)),
            (typeof(QualityTier), typeof(QualityTierDto)),
            (typeof(SelectionOptions), typeof(SelectionOptionsDto)),
            (typeof(CacheOptions), typeof(CacheOptionsDto)),
            (typeof(InteractionOptions), typeof(InteractionOptionsDto)),
            (typeof(TextOptions), typeof(TextOptionsDto)),
        };
        foreach ((Type opt, Type dto) in pairs)
        {
            PropertyInfo[] settable = opt
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.SetMethod is not null && !p.SetMethod.IsStatic)
                .ToArray();
            Assert.NotEmpty(settable); // 反射口径失效（属性全丢）本身即异常
            foreach (PropertyInfo p in settable)
                Assert.True(dto.GetProperty(p.Name) is not null,
                    $"{dto.Name} 缺 {opt.Name}.{p.Name} 对应字段——该选项将被 JSON 载入静默忽略");
        }
    }

    // ---- M-4（Task3 复审）：重复常量防漂移（选「等值断言」方案，改动面最小） ----

    /// <summary>
    /// RenderMetrics.TextWidthPerHeight 与 RenderItemIndex 全可选 int ctor 的默认参数是
    /// 编译期常量（无法直接引用 option 实例默认），以等值断言钉住与 TextOptions/IndexOptions
    /// 默认同源；任一处漂移即失败。
    /// </summary>
    [Fact]
    public void DuplicatedLegacyConstants_MatchOptionDefaults()
    {
        // RenderMetrics 与 TextOptions 默认共用的命中盒宽度系数（const 非引用 option，同源断言）。
        Assert.Equal(RenderMetrics.TextWidthPerHeight, new TextOptions().WidthPerHeight);
        ConstructorInfo intCtor = typeof(RenderItemIndex).GetConstructors()
            .Single(c => c.GetParameters().Length == 4 && c.GetParameters()[1].ParameterType == typeof(int));
        ParameterInfo[] ps = intCtor.GetParameters();
        var d = new IndexOptions();
        Assert.Equal(d.MinCellsPerAxis, ps[1].DefaultValue);
        Assert.Equal(d.MaxCellsPerAxis, ps[2].DefaultValue);
        Assert.Equal(d.MaxCellsPerItem, ps[3].DefaultValue);
    }

    // ---- 切片 #4 Task 6：分级阈值 tier（按展开图元数选档，默认零变化）----

    [Fact]
    public void QualityTier_Default_IsZeroChange()
    {
        var q = RenderOptions.Default.Quality;
        Assert.Equal(0, q.Tier.LargeMinItems);                 // 0=永不切档
        Assert.Same(q, q.ForTier(1_000_000));                  // 未启用 → 原对象
        Assert.Equal(q.Refined, q.ForTier(1_000_000).Refined);
    }

    /// <summary>
    /// C1（Task6 复审）：QualityOptions.Tier ↔ QualityTier.Large 互嵌对象链不得在相等性/哈希里深挖。
    /// 钉住断言：异实例值语义相等（Assert.Equal 语义、无引用相等陷阱）+ GetHashCode 正常返回且两默认实例等哈希。
    /// 修复前此处任意一条即无限递归 StackOverflow（进程崩溃级）。
    /// </summary>
    [Fact]
    public void QualityTier_ValueEquality_Shallow_NoStackRecursion()
    {
        Assert.Equal(new QualityOptions(), RenderOptions.Default.Quality);      // 异实例相等（非引用相等）
        var a = new QualityOptions();
        var b = new QualityOptions();
        Assert.Equal(a.GetHashCode(), b.GetHashCode());                          // 哈希正常返回且同值等哈希
        Assert.Equal(new RenderOptions(), RenderOptions.Default);                // 外层记录合成相等性同受浅层截断保护
    }

    [Fact]
    public void QualityTier_LoadOverridesTier_AndFailOpenOnInvalid()
    {
        string good = Path.Combine(Path.GetTempPath(), "render-tier-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(good, """{ "quality": { "tier": { "largeMinItems": 500000, "large": { "refined": { "tinyExtentPx": 0.9 } } } } }""");
        string bad = Path.Combine(Path.GetTempPath(), "render-tier-bad-" + Guid.NewGuid().ToString("N") + ".json");
        File.WriteAllText(bad, """{ "quality": { "tier": { "largeMinItems": -5 } } }""");
        try
        {
            var loaded = RenderOptions.Load(good);
            Assert.Empty(loaded.Warnings);
            Assert.Equal(500000, loaded.Options.Quality.Tier.LargeMinItems);
            Assert.Equal(0.9, loaded.Options.Quality.Tier.Large.Refined.TinyExtentPx);
            Assert.Equal(0.5, loaded.Options.Quality.Tier.Large.Refined.SimplifyStepPx); // 其余回落默认
            Assert.Equal(4, loaded.Options.Quality.Refined.HatchMinAreaPx2);              // 默认档不受影响

            var invalid = RenderOptions.Load(bad);
            Assert.NotEmpty(invalid.Warnings);                    // 越界回退并警告
            Assert.Equal(0, invalid.Options.Quality.Tier.LargeMinItems);
        }
        finally
        {
            File.Delete(good);
            File.Delete(bad);
        }
    }

    [Fact]
    public void QualityTier_SelectsLargeOnlyAtOrAboveThreshold()
    {
        var q = new QualityOptions
        {
            Tier = new QualityTier
            {
                LargeMinItems = 100,
                Large = new QualityOptions { Refined = new QualityThresholds { TinyExtentPx = 0.9, TextSkipBelowPx = 3, TextSimplifyBelowPx = 7 } },
            },
        };
        Assert.Equal(0.5, q.ForTier(99).Refined.TinyExtentPx);
        Assert.Equal(0.9, q.ForTier(100).Refined.TinyExtentPx);
    }

    /// <summary>
    /// L7：<see cref="QualityTierJsonConverter.Read"/> 直钉——一层 JSON 读回值正确（缺省字段回落默认档）；
    /// 坏 JSON 抛 <see cref="System.Text.Json.JsonException"/>（钉现状行为，与转换器注释一致：
    /// Read 不捕获、由调用方兜底；RenderOptions.Load 外层 fail-open 不受此影响）。
    /// </summary>
    [Fact]
    public void QualityTierJsonConverter_Read_OneLayerJson_MapsValues_BadJson_ThrowsJsonException()
    {
        // 读入选项与 RenderOptions.Load 同口径（camelCase 键、大小写不敏感）。
        var readOptions = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var tier = System.Text.Json.JsonSerializer.Deserialize<QualityTier>(
            """{"largeMinItems":5,"large":{"refined":{"tinyExtentPx":0.9}}}""", readOptions)!;
        Assert.Equal(5, tier.LargeMinItems);
        Assert.Equal(0.9, tier.Large.Refined.TinyExtentPx);            // 显式覆盖落位
        Assert.Equal(0.5, tier.Large.Refined.SimplifyStepPx);          // 缺省字段回落默认档（Large 默认即默认档值）
        Assert.Equal(4, tier.Large.Refined.HatchMinAreaPx2);
        Assert.Equal(2, tier.Large.Refined.TextSkipBelowPx);
        Assert.Equal(6, tier.Large.Refined.TextSimplifyBelowPx);
        Assert.Equal(new QualityOptions().Interactive, tier.Large.Interactive); // interactive 节缺失 → 全默认

        Assert.Throws<System.Text.Json.JsonException>(() =>
            System.Text.Json.JsonSerializer.Deserialize<QualityTier>("{\"largeMinItems\":", readOptions)); // 坏 JSON → JsonException（现状行为）
    }
}
