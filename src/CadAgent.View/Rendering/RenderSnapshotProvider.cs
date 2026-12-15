using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Themes.Fluent;
using CadAgent.Data;
using CadAgent.Data.Vision;

namespace CadAgent.View.Rendering;

/// <summary>
/// 离屏渲染 provider（生产接线 T2）：幅面瓦片矩形→PNG。Avalonia.Headless 平台
/// （UseHeadlessDrawing=false+UseSkia，HeadlessTestApp 同模式）一次初始化；
/// 模型幅面=CropToFrame 裁剪；布局幅面=ComposeLayout（纸面→视口内模型→视口框）再裁剪，
/// 与生产画布的 `ItemsForSheet → ComposeLayout` 布局内容同口径。
/// R1 平台守卫：会话已初始化平台（View.Tests headless / 生产窗口模式 Application.Current）
/// → 复用现有平台跳过 SetupWithoutStarting；仅未初始化时（生产 headless 入口进程）才建平台。
/// 窗口模式不受影响——守卫仅 provider 调用触发。
/// 项3 T4：绘制不再经 DrawingCanvas（无位图缓存/计时器/交互状态），改由
/// <see cref="SnapshotControl"/> 以 <see cref="CanvasProjection.FitView"/> + Refined 绘制器直出；
/// 快照纯函数（同输入同像素），须 UI 线程调用（Avalonia 平台约束）。
/// 模型源在构造期冻结、布局源在每 sheet 首用时冻结；provider 为短期渲染会话对象，
/// 调用方编辑/重载文档后须新建 provider，不得跨文档代际复用。
/// </summary>
public sealed class RenderSnapshotProvider : IRenderSnapshot
{
    private static bool _platformReady;
    private static readonly object _initLock = new();
    private readonly DrawingSession _session;
    private readonly IReadOnlyList<RenderItem> _modelItems;
    private readonly Dictionary<string, IReadOnlyList<RenderItem>> _layoutSources = new(StringComparer.Ordinal);

    /// <summary>测试观测 seam：默认关闭逐图元决策采集；仅快照对拍测试开启。</summary>
    internal bool CaptureDecisionsForTests { get; set; }
    private readonly RenderOptions _options;

    /// <summary>options null → 内置默认（默认零变化）；注入即快照绘制器/索引同批生效。</summary>
    public RenderSnapshotProvider(DrawingSession session, RenderOptions? options = null)
    {
        _session = session;
        _options = options ?? RenderOptions.Default;
        _modelItems = RenderModelBuilder.Build(session);
    }

    private sealed class SnapshotApp : Application
    {
        public override void Initialize() => Styles.Add(new FluentTheme());
    }

    /// <summary>
    /// 测试 seam（Task6 §6.3 快照↔画布一致性）：最近一次 RenderPng 实际绘制的图元数
    /// 与 Hatch/文本降级标志（多瓦片时为最后一瓦）。SnapshotControl 每帧末尾写入。
    /// </summary>
    internal int LastSnapshotItemCount { get; private set; } = -1;

    /// <inheritdoc cref="LastSnapshotItemCount"/> 的降级对偶：最近帧是否发生 Hatch 包围盒降级。
    internal bool LastSnapshotDowngraded { get; private set; }

    /// <summary>最近快照帧逐图元 LOD 决策（§6.3 与画布按句柄对拍）。</summary>
    private static readonly IReadOnlyDictionary<string, RenderDecision> EmptySnapshotDecisions = new Dictionary<string, RenderDecision>();
    private static readonly IReadOnlyDictionary<string, Rect> EmptySnapshotBounds = new Dictionary<string, Rect>();
    private static readonly IReadOnlySet<string> EmptySnapshotSkippedText = new HashSet<string>();
    internal IReadOnlyDictionary<string, RenderDecision> LastSnapshotDecisions { get; private set; } = EmptySnapshotDecisions;

    /// <summary>最近快照帧逐图元屏幕 bbox。</summary>
    internal IReadOnlyDictionary<string, Rect> LastSnapshotDrawnBounds { get; private set; } = EmptySnapshotBounds;

    /// <summary>最近快照帧因 LOD 跳过的文本句柄集合。</summary>
    internal IReadOnlySet<string> LastSnapshotSkippedTextHandles { get; private set; } = EmptySnapshotSkippedText;

    /// <summary>
    /// 快照专用离屏控件（项3 T4）：深色背景 + Refined 档全量绘制。
    /// 刻意不含位图交互缓存/静止计时器/选中高亮/中心线等叠加——确定性输出。
    /// </summary>
    private sealed class SnapshotControl : Control
    {
        private static readonly IBrush BackgroundBrush = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));

        private readonly IReadOnlyList<RenderItem> _items;
        private readonly CanvasProjection _projection;
        private readonly RenderItemDrawer _drawer;
        private readonly PenResolver _pens = new();
        private readonly TextCache _texts = new();

        /// <summary>本帧绘制器实际绘制（通过包围盒）的图元数；Render 末尾刷新。</summary>
        public int LastDrawnItemCount { get; private set; }

        /// <summary>本帧是否发生 Hatch 降级（Bbox/Simplified），与画布 LastHatchDowngraded 同口径。</summary>
        public bool LastDowngraded { get; private set; }

        public IReadOnlyDictionary<string, RenderDecision> Decisions => _drawer.LastItemDecisions;
        public IReadOnlyDictionary<string, Rect> DrawnBounds => _drawer.LastItemDrawnBounds;
        public IReadOnlySet<string> SkippedTextHandles => _drawer.LastSkippedTextHandles;

        public SnapshotControl(IReadOnlyList<RenderItem> items, CanvasProjection projection, RenderOptions options, bool captureDecisions)
        {
            _items = items;
            _projection = projection;
            _drawer = new RenderItemDrawer(options) { CaptureDecisionsForTests = captureDecisions };
            ClipToBounds = true;
        }

        protected override Size MeasureOverride(Size availableSize) => availableSize;

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            context.FillRectangle(BackgroundBrush, new Rect(Bounds.Size));
            _drawer.BeginFrame();
            // 图元已按 rect 裁剪（锚点/几何相交），快照无需再 cull；无选中/高亮。
            _drawer.Draw(context, _projection, _items, indices: null, RenderQuality.Refined,
                _pens, _texts, selected: null, highlighted: null,
                selectionBudgetExceeded: false, cull: false);
            // Task6 seam：帧末回写 drawer 计数（与 DrawingCanvas.LastDrawnItemCount 委托 _drawer 同法）。
            LastDrawnItemCount = _drawer.LastDrawnItemCount;
            LastDowngraded = _drawer.LastHatchDowngraded > 0;
        }
    }

    private static void EnsurePlatform()
    {
        if (_platformReady) return;
        lock (_initLock)
        {
            if (_platformReady) return;
            // R1：检测已初始化平台（headless 测试会话 / 窗口模式）→ 复用，绝不重复 Setup
            // （重复 SetupWithoutStarting 会抛平台已注册异常，破坏既有会话）。
            // 检测口径=Application.Current：Avalonia 11.3.2 ref 程序集中 AvaloniaLocator
            // .Current/.CurrentMutable 访问器为 internal（元数据探针实证，外部程序集 CS0117），
            // 而 headless 测试会话与窗口模式 Setup 均置 Application.Current——单判据即覆盖
            // R1 两分支（平台已初始化⇔Application.Current 非空，本仓库两入口皆然）。
            if (Application.Current != null)
            {
                _platformReady = true;
                return;
            }
            AppBuilder.Configure<SnapshotApp>()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .UseSkia()
                .SetupWithoutStarting();
            _platformReady = true;
        }
    }

    /// <summary>快照分段耗时（切片 #4 诊断口径，非门禁）：Crop=裁剪、Draw=布局+RTB分配+栅格化、Encode=PNG 编码。</summary>
    public sealed record SnapshotTimings(double CropMs, double DrawMs, double EncodeMs);

    public byte[] RenderPng(string sheetId, (double MinX, double MinY, double MaxX, double MaxY) rect, int w, int h) =>
        RenderPng(sheetId, rect, w, h, out _);

    public byte[] RenderPng(string sheetId, (double MinX, double MinY, double MaxX, double MaxY) rect, int w, int h, out SnapshotTimings timings)
    {
        var sheet = _session.Sheets.FirstOrDefault(s => s.SheetId == sheetId)
            ?? throw new ArgumentException($"未知幅面: {sheetId}", nameof(sheetId));
        EnsurePlatform();
        IReadOnlyList<RenderItem> source;
        if (sheet.LayoutName == null)
        {
            source = _modelItems;
        }
        else
        {
            if (!_layoutSources.TryGetValue(sheet.SheetId, out IReadOnlyList<RenderItem>? layoutSource))
            {
                var viewport = RenderModelBuilder.FindViewportByHandle(
                    _session.Doc, sheet.TitleAttributes.GetValueOrDefault("viewportHandle"))
                    ?? throw new ArgumentException($"布局幅面缺视口: {sheetId}", nameof(sheetId));
                layoutSource = RenderModelBuilder.ComposeSheetLayout(_session.Doc, sheet.LayoutName!, viewport);
                _layoutSources[sheet.SheetId] = layoutSource;
            }
            source = layoutSource;
        }
        // R6（视觉接线 T3）：瓦片级（rect≠幅面 bounds）用几何相交裁剪——穿越瓦片的长导线
        // 锚点在瓦片外，锚点裁剪会整体缺失（电缆可见性缺口）；幅面级（rect==FrameBounds，
        // overview/整幅）保持锚点语义（与幅面归属同口径）。
        var cropSw = Stopwatch.StartNew();
        IReadOnlyList<RenderItem> items = rect == sheet.FrameBounds
            ? RenderModelBuilder.CropToFrame(source, rect)
            : RenderModelBuilder.CropToFrameIntersect(source, rect);
        cropSw.Stop();

        // 投影以请求 rect 为准（世界/纸面矩形→w×h 像素，Fit 同口径：0.9 留白+居中）。
        CanvasProjection projection = CanvasProjection.FitView(rect, w, h);
        var drawSw = Stopwatch.StartNew();
        var control = new SnapshotControl(items, projection, _options, CaptureDecisionsForTests);
        control.Measure(new Size(w, h));
        control.Arrange(new Rect(0, 0, w, h));
        // R11③：using 确定性释放——RenderTargetBitmap 非托管像素面（约 19.6MB/瓦×82 瓦级）
        // 不得靠终结器延迟回收（内存峰值面）；Save 完毕即 Dispose。
        using var rtb = new RenderTargetBitmap(new PixelSize(w, h));
        rtb.Render(control);
        drawSw.Stop();
        // Task6 seam：快照帧计数回写（与画布帧计数对拍，§6.3 结构一致性口径）。
        LastSnapshotItemCount = control.LastDrawnItemCount;
        LastSnapshotDowngraded = control.LastDowngraded;
        LastSnapshotDecisions = control.Decisions;
        LastSnapshotDrawnBounds = control.DrawnBounds;
        LastSnapshotSkippedTextHandles = control.SkippedTextHandles;
        var encodeSw = Stopwatch.StartNew();
        using var ms = new MemoryStream();
        rtb.Save(ms);
        encodeSw.Stop();
        timings = new SnapshotTimings(cropSw.Elapsed.TotalMilliseconds, drawSw.Elapsed.TotalMilliseconds, encodeSw.Elapsed.TotalMilliseconds);
        return ms.ToArray();
    }
}
