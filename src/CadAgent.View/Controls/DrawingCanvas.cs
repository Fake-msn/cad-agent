using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CadAgent.Core;
using CadAgent.View.Rendering;
using CadAgent.View.ViewModels;
// Task 3：本文件同时使用 Avalonia.Media.RenderOptions（blit 插值）与配置记录 RenderOptions——
// 两个 using 命名空间各有同名类型会 CS0104，配置侧起别名、Avalonia 侧保持原名。
using CadRenderOptions = CadAgent.View.Rendering.RenderOptions;

namespace CadAgent.View.Controls;

/// <summary>
/// 画布控件（计划4 T3；项3 T2 改走统一绘制器；T3 位图平移缓存 + 两阶段精绘）：渲染
/// CanvasViewModel 当前视口内图元（深色背景 #1E1E1E；视口裁剪 + LOD 由 RenderItemDrawer 执行），
/// 变换/命中全部委托 VM（WorldToScreen/ScreenToWorld/HitTest）。
/// 项3 T3 渲染顺序：基元（命中缓存 → blit 缓存位图；否则重建）→ 中心线/预览等只读叠加；
/// 选中/高亮叠加实时绘制（不烘焙，受 §3.2 预算）；diff 模式直绘并绕过缓存。
/// 交互期（滚轮/中键拖动/编辑工具点击）Quality=Interactive，静止 150ms 后 Refined 重建缓存（两阶段）；
/// 交互期缩放复用旧位图（按比例变换），平移在 128px 外扩内只做 blit，越界/失效重建。
/// 指针：滚轮→ZoomAt（光标锚点）；中键拖拽→PanBy（屏幕增量）；左键→ScreenToWorld
/// →T9 工具拦截（ToolClickHandler，MainWindow 按 ActiveTool 路由）→未消费则
/// HitTest（5px 容差换算世界单位）→Select。选中图元黄色 2px 高亮（文本黄色加粗）。
/// T9 绘制预览：PendingPoint 十字标记 + 到光标的橡皮筋线（Line 工具第一击）。
/// 天读证据：CanvasViewModel.ShowCenterlines 开时叠加青色虚线中心线（只读，不参与命中）。
/// 切片#2 T9：ShowRooms/ShowObstacles 开时叠加房间（多边形+内接矩形；已确认绿/已驳回灰）与
/// 障碍（按语义类着色；GeometryAvailable=false 红叉）；绘制顺序 [中心线, 房间, 障碍]，
/// 均为恒定设备像素线宽、只读、不参与命中/选择/包围盒。
/// 尺寸变化→Fit（重置 zoom/pan，T10 可升级为保持视图）。线宽恒定设备像素（CAD 习惯）。
/// 文本按水平渲染（RotationDeg 暂不参与，与 VM 文本命中盒一致）；插入点视为基线左端。
/// </summary>
public sealed class DrawingCanvas : Control
{
    // Task 3：原硬编码常量（WheelZoomBase=1.2 / PickTolerancePixels=5 / CacheMargin=128 /
    // DefaultIdleRefineMs=150）收敛为 _options（默认值逐值相等，默认零变化）；
    // IdleRefineMs 测试 seam 覆盖值（_idleRefineOverride）仍优先于配置值。
    private readonly CadRenderOptions _options;

    private static readonly IBrush BackgroundBrush = new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E));

    // T9 绘制预览：待定点十字 + 到光标的橡皮筋线（Line 工具第一击后）。
    private static readonly Pen PreviewPen = new(Brushes.Yellow, 1);

    // T6 对比叠加：before 灰幽灵 / added 绿 / removed 红 + 删除线。
    private static readonly Pen DiffBeforePen = new(new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80)), 1);
    private static readonly Pen DiffAddedPen = new(new SolidColorBrush(Color.FromRgb(0x00, 0xC8, 0x53)), 2);
    private static readonly Pen DiffRemovedPen = new(new SolidColorBrush(Color.FromRgb(0xE5, 0x39, 0x35)), 1);

    // 天读证据：中心线只读叠加（青色虚线）。DashStyle 图案按笔宽倍数（Avalonia 口径），
    // 恒定设备像素——中心线数据无宽度语义，不随缩放换算。
    private static readonly Pen CenterlinePen = new(new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF)), 2)
    {
        DashStyle = new DashStyle(new double[] { 4, 2 }, 0)
    };

    // 切片#2 T9：房间/障碍只读叠加画笔（恒定设备像素，与中心线同款——叠加数据无宽度语义）。
    // 房间：多边形青色虚线、内接矩形青色点线；已确认整体绿、已驳回整体灰。
    private static readonly Pen RoomPen = new(new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF)), 2)
    {
        DashStyle = new DashStyle(new double[] { 4, 2 }, 0)
    };
    private static readonly Pen RoomRectPen = new(new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF)), 1)
    {
        DashStyle = new DashStyle(new double[] { 1, 2 }, 0)
    };
    private static readonly Pen RoomConfirmedPen = new(new SolidColorBrush(Color.FromRgb(0x00, 0xC8, 0x53)), 2);
    private static readonly Pen RoomRejectedPen = new(new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80)), 1);

    // 障碍按类别着色（Wall 灰 / Column 橙 / Door·Window 蓝 / Equipment·Device 紫 / 其余灰）。
    private static readonly Pen ObstacleWallPen = new(new SolidColorBrush(Color.FromRgb(0x9E, 0x9E, 0x9E)), 1);
    private static readonly Pen ObstacleColumnPen = new(new SolidColorBrush(Color.FromRgb(0xFF, 0x9F, 0x0A)), 2);
    private static readonly Pen ObstacleOpeningPen = new(new SolidColorBrush(Color.FromRgb(0x40, 0x9E, 0xFF)), 1);
    private static readonly Pen ObstacleEquipmentPen = new(new SolidColorBrush(Color.FromRgb(0xB3, 0x8B, 0xFF)), 1);
    private static readonly Pen ObstacleOtherPen = new(new SolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80)), 1);

    // 「存在但不可测」（GeometryAvailable=false）红叉：反假绿关键口径（spec §11）。
    private static readonly Pen ObstacleUnavailablePen = new(new SolidColorBrush(Color.FromRgb(0xFF, 0x45, 0x45)), 2);

    // 项3 T2：统一绘制器 + 画笔/文字缓存（帧内复用；Task 3 位图缓存层复用同一 Resolver）。
    // 绘制器需注入 options → 构造体内赋值（字段初始化器先于 ctor 体，拿不到 _options）。
    private readonly RenderItemDrawer _drawer;
    private readonly PenResolver _pens = new();
    private readonly TextCache _texts = new();
    private IReadOnlyList<RenderItem>? _textMarginItems;
    private double _textMarginAscentWorld;
    private double _textMarginRightWorld;
    private bool _panning;
    private Point _lastPanPosition;
    private Size _lastFitSize;

    // 项3 T3 位图缓存：缓存层单独一个绘制器（避免覆盖本帧 LOD/降级计数），画笔/文字缓存共享。
    private readonly RenderItemDrawer _cacheDrawer;
    private RenderTargetBitmap? _cacheBitmap;
    private IReadOnlyList<RenderItem>? _cacheItems;
    private double _cacheScale = 1;
    private (double X, double Y) _cachePan;
    private Size _cacheBounds;
    private Size _cacheViewport;
    private Size _cacheLogicalSize;
    private double _cacheDpi = 1;
    /// <summary>缓存 key 的隐藏层集合（OrderIgnoreCase 集合相等比较，与枚举顺序无关）。</summary>
    private HashSet<string> _cacheHidden = new(StringComparer.OrdinalIgnoreCase);
    private RenderQuality _cacheQuality = RenderQuality.Refined;
    private (double MinX, double MinY, double OffsetX, double OffsetY) _cacheOrigin;

    // 两阶段交互：交互标记 + 静止计时器（150ms 后 Refined 重建缓存）。
    // 截止时刻用 Environment.TickCount64（单调钟；墙钟回拨不会提前/推迟精绘）。
    private bool _interacting;
    private long _interactionUntil;
    private DispatcherTimer? _idleTimer;

    /// <summary>T9：光标屏幕位置（仅 PendingPoint 存在时跟踪，预览橡皮筋用）。</summary>
    private Point? _hoverScreen;

    public DrawingCanvas(CanvasViewModel viewModel, CadRenderOptions? options = null)
    {
        // options null → VM 注入值 → 内置默认（默认零变化）；显式注入优先（seam 最高优先级）。
        _options = options ?? viewModel.Options;
        ViewModel = viewModel;
        _drawer = new RenderItemDrawer(_options);
        _cacheDrawer = new RenderItemDrawer(_options);
        SizeChanged += OnSizeChanged;
        Focusable = true;
        // T10（真机验证发现）：缩放/平移后图元可超出控件边界——裁剪到自身布局槽，
        // 否则内容溢出绘制到图层/签认等相邻面板之上。
        ClipToBounds = true;
    }

    /// <summary>画布视图模型（纯 C#，可单测）。</summary>
    public CanvasViewModel ViewModel { get; }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ViewModel.RenderInvalidated += InvalidateVisual;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ViewModel.RenderInvalidated -= InvalidateVisual;
        StopIdleTimer();
        // 单缓存：脱离即释放位图与锚点（不跨树/跨快照复用陈旧位图），重挂后按需重建。
        DisposeCache();
        _interacting = false;
        Quality = RenderQuality.Refined;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (e.NewSize.Width <= 0 || e.NewSize.Height <= 0 || e.NewSize == _lastFitSize) return;
        _lastFitSize = e.NewSize;
        ViewModel.Fit(RenderModelBuilder.Bounds(ViewModel.Items), e.NewSize.Width, e.NewSize.Height);
    }

    /// <summary>质量档（项3 §3.1）：默认 Refined；交互期切 Interactive、静止 150ms 后回 Refined。</summary>
    internal RenderQuality Quality { get; set; } = RenderQuality.Refined;

    /// <summary>测试 seam：headless 直接切档，不依赖真实 150ms 计时器。</summary>
    internal void SetQualityForTests(RenderQuality quality) => Quality = quality;

    /// <summary>状态栏注记（「概览」/「高亮为包围盒（图元过密）」）；MainWindow 经事件消费。</summary>
    internal string? LastRenderNote { get; private set; }

    /// <summary>
    /// 注记变化（Render 末尾值变化时触发；清空为 null 亦触发）——MainWindow 据此只刷新状态文本，
    /// 不得再触发重绘（避免渲染内自激）。
    /// </summary>
    internal event Action? RenderNoteChanged;

    /// <summary>测试 seam：直绘对照（关缓存），用于缓存 blit 与直绘的像素等价断言。</summary>
    internal bool DisableCacheForTests { get; set; }

    /// <summary>基元层从零绘制的次数（缓存重建/直绘）；平移复用缓存时不变（测试 seam）。</summary>
    internal int BaseRenderCount { get; private set; }

    /// <summary>测试 seam：本帧绘制器实际绘制（通过包围盒）的图元数；裁剪后小于 Items.Count。</summary>
    internal int LastDrawnItemCount => _drawer.LastDrawnItemCount;

    /// <summary>测试观测 seam：默认关闭逐图元决策采集，生产渲染不承担字典分配。</summary>
    internal bool CaptureDrawerDecisionsForTests
    {
        set
        {
            _drawer.CaptureDecisionsForTests = value;
            _cacheDrawer.CaptureDecisionsForTests = value;
        }
    }

    /// <summary>最近帧逐图元 LOD 决策（快照逐项对拍 seam）。</summary>
    internal IReadOnlyDictionary<string, RenderDecision> LastItemDecisions => _drawer.LastItemDecisions;

    /// <summary>最近帧逐图元屏幕 bbox（快照逐项对拍 seam）。</summary>
    internal IReadOnlyDictionary<string, Rect> LastItemDrawnBounds => _drawer.LastItemDrawnBounds;

    /// <summary>最近帧 LOD 跳过文本句柄集合（快照逐项对拍 seam）。</summary>
    internal IReadOnlySet<string> LastSkippedTextHandles => _drawer.LastSkippedTextHandles;

    /// <summary>测试/工具 seam：叠加绘制器本帧跳过的文本数（LOD Skip）。</summary>
    internal int LastTextSkipped => _drawer.LastTextSkipped;

    /// <summary>测试/工具 seam：叠加绘制器本帧 Hatch 降级数（Simplified/Bbox）。</summary>
    internal int LastHatchDowngraded => _drawer.LastHatchDowngraded;

    /// <summary>测试/工具 seam：最近一次基元层（缓存位图）烘焙时的文本跳过/Hatch 降级计数。
    /// 基元走 _cacheDrawer（与叠加层计数分离），冷帧/重建帧的降级实况记录在这里。</summary>
    internal int LastBaseTextSkipped { get; private set; }

    /// <inheritdoc cref="LastBaseTextSkipped"/>
    internal int LastBaseHatchDowngraded { get; private set; }

    /// <summary>测试 seam：同步走「静止 → Refined 重建缓存」路径（与计时器到点同一实现）。</summary>
    internal void ForceRefinedForTests() => RefineNow();

    /// <summary>测试 seam：把静止截止点设为指定毫秒数后调用真实 idle 回调，不依赖墙钟等待。</summary>
    internal void TriggerIdleForTests(long remainingMs = 0)
    {
        _interactionUntil = Environment.TickCount64 + remainingMs;
        OnIdleTick(this, EventArgs.Empty);
    }

    /// <summary>
    /// 静止精绘延迟（毫秒）：未覆盖时取配置值 <c>cache.idleRefineMs</c>（默认 150，逐值等于旧常量）；
    /// 测试 seam 显式赋值后仍优先于配置值（含置 0 → 不装真实计时器）。
    /// </summary>
    private int? _idleRefineOverride;
    internal int IdleRefineMs
    {
        get => _idleRefineOverride ?? _options.Cache.IdleRefineMs;
        set => _idleRefineOverride = value;
    }

    /// <summary>测试 seam：静止计时器是否在跑（RefineNow/detach/Close 后须为 false）。</summary>
    internal bool HasIdleTimer => _idleTimer is not null;

    /// <summary>测试 seam：静止计时器配置间隔（无计时器时为 null）。</summary>
    internal int? IdleTimerIntervalMs => _idleTimer is null ? null : checked((int)_idleTimer.Interval.TotalMilliseconds);

    /// <summary>测试 seam：是否驻留缓存位图（未挂树/直绘/diff 路径须为 false）。</summary>
    internal bool HasCacheBitmap => _cacheBitmap is not null;

    /// <summary>测试 seam：覆盖渲染缩放（headless 无 DPI 控制）；null → 平台值。</summary>
    internal double? RenderScalingForTests { get; set; }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        context.FillRectangle(BackgroundBrush, new Rect(Bounds.Size));

        // 项3 T2：帧开始冻结变换快照，绘制器不再回读 VM；帧计数只在此清零一次（diff 各 DrawOne 累加）。
        CanvasProjection projection = CanvasProjection.From(ViewModel);
        _drawer.BeginFrame();

        // T6 对比叠加：diff 模式直接绘（全量语义），不进缓存；关 diff 后按需重建。
        DiffOverlay? diff = ViewModel.DiffOverlay;
        bool baseInteractive; // 基元层实际呈现的是否交互档（注记「概览」只跟它走，不跟 Quality）
        if (diff is not null)
        {
            DisposeCache();
            RenderDiff(context, projection, diff);
            baseInteractive = Quality == RenderQuality.Interactive;
        }
        else if (TryDrawFromCache(context, projection))
        {
            // 基元来自缓存位图；选中/高亮叠加实时绘制（不烘焙，受 §3.2 预算）。
            baseInteractive = _cacheQuality == RenderQuality.Interactive;
            DrawSelectionOverlay(context, projection);
        }
        else
        {
            RenderBase(context, projection);
            baseInteractive = Quality == RenderQuality.Interactive;
        }

        // 天读证据：中心线叠加（ShowCenterlines 开时绘制；只读，不参与命中/选择）。
        if (ViewModel.ShowCenterlines)
            foreach (CenterlineSeg seg in ViewModel.Centerlines)
                context.DrawLine(CenterlinePen,
                    ScreenPoint(projection, (seg.X1, seg.Y1)), ScreenPoint(projection, (seg.X2, seg.Y2)));

        // 切片#2 T9：房间/障碍只读叠加——绘制顺序固定 [中心线, 房间, 障碍]；没有句柄参与命中，
        // 也不进包围盒（叠加不是图元，点不中、裁剪不变）。数据缺失只由面板给提示，画布不猜。
        if (ViewModel.ShowRooms) DrawRoomOverlays(context, projection);
        if (ViewModel.ShowObstacles) DrawObstacleOverlays(context, projection);
        // #1 切片在此追加净距冲突叠加（数据源 ClearanceReport）

        // T9 绘制预览：待定锚点十字标记 + 到当前光标的橡皮筋线（只读叠加，不参与命中）。
        if (ViewModel.PendingPoint is (double px, double py))
        {
            Point anchor = ScreenPoint(projection, (px, py));
            if (_hoverScreen is Point hover) context.DrawLine(PreviewPen, anchor, hover);
            context.DrawLine(PreviewPen, new Point(anchor.X - 6, anchor.Y), new Point(anchor.X + 6, anchor.Y));
            context.DrawLine(PreviewPen, new Point(anchor.X, anchor.Y - 6), new Point(anchor.X, anchor.Y + 6));
        }

        // 状态注记：叠加降级优先（数据在途），其次基元层为交互档位图时标「概览」。
        // 值变化才发事件（MainWindow 状态栏据此刷新；同值不重复通知）。
        SetRenderNote(_drawer.LastSelectionDowngraded ? "高亮为包围盒（图元过密）"
            : baseInteractive ? "概览"
            : null);
    }

    private void SetRenderNote(string? note)
    {
        if (note == LastRenderNote) return;
        LastRenderNote = note;
        RenderNoteChanged?.Invoke();
    }

    /// <summary>
    /// 房间只读叠加（切片#2 T9）：多边形 + 内接矩形；已确认绿、已驳回灰、待确认青色
    /// （多边形虚线 / 矩形点线）。无内接矩形（旋转/假定/未归属）只画多边形；
    /// 空多边形（假定区域无几何）不画——面板给出状态文案，画布不臆造几何。
    /// </summary>
    private void DrawRoomOverlays(DrawingContext context, CanvasProjection projection)
    {
        foreach (RoomOverlay room in ViewModel.Rooms)
        {
            (Pen polyPen, Pen rectPen) = room.Confirmed
                ? (RoomConfirmedPen, RoomConfirmedPen)
                : room.Rejected
                    ? (RoomRejectedPen, RoomRejectedPen)
                    : (RoomPen, RoomRectPen);
            DrawWorldRing(context, projection, room.Polygon, polyPen);
            if (room.Rect is { } r)
            {
                double[] rect = { r.X, r.Y, r.X + r.Width, r.Y, r.X + r.Width, r.Y + r.Depth, r.X, r.Y + r.Depth };
                DrawWorldRing(context, projection, rect, rectPen);
            }
        }
    }

    /// <summary>
    /// 障碍只读叠加（切片#2 T9）：先轮廓（有则画环）再 bbox 矩形，按语义类着色；
    /// GeometryAvailable=false（「存在但不可测」）在中心画红叉——不得当作无障碍。
    /// 既无轮廓也无 bbox 的不可测障碍没有可落点，只能由面板披露。
    /// </summary>
    private void DrawObstacleOverlays(DrawingContext context, CanvasProjection projection)
    {
        foreach (ObstacleOverlay obstacle in ViewModel.Obstacles)
        {
            Pen pen = ObstaclePen(obstacle.Class);
            bool drew = false;
            if (obstacle.Outline is { Count: >= 4 } outline)
            {
                DrawWorldRing(context, projection, outline, pen);
                drew = true;
            }
            if (obstacle.Bbox is { Length: >= 4 } bbox)
            {
                double[] rect = { bbox[0], bbox[1], bbox[2], bbox[1], bbox[2], bbox[3], bbox[0], bbox[3] };
                DrawWorldRing(context, projection, rect, pen);
                drew = true;
            }
            if (!obstacle.GeometryAvailable && drew
                && TryCenterOf(obstacle, out double cx, out double cy))
                DrawUnavailableCross(context, projection, cx, cy);
        }
    }

    private static Pen ObstaclePen(SemanticClass cls) => cls switch
    {
        SemanticClass.Wall => ObstacleWallPen,
        SemanticClass.Column => ObstacleColumnPen,
        SemanticClass.Door or SemanticClass.Window => ObstacleOpeningPen,
        SemanticClass.Equipment or SemanticClass.Device => ObstacleEquipmentPen,
        _ => ObstacleOtherPen,
    };

    /// <summary>不可测障碍的落点：bbox 中心优先，其次轮廓包围盒中心；无几何 → false。</summary>
    private static bool TryCenterOf(ObstacleOverlay obstacle, out double x, out double y)
    {
        x = y = 0;
        if (obstacle.Bbox is { Length: >= 4 } b)
        {
            x = (b[0] + b[2]) / 2;
            y = (b[1] + b[3]) / 2;
            return double.IsFinite(x) && double.IsFinite(y);
        }
        if (obstacle.Outline is { Count: >= 4 } outline)
        {
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
            for (int i = 0; i + 1 < outline.Count; i += 2)
            {
                if (!double.IsFinite(outline[i]) || !double.IsFinite(outline[i + 1])) continue;
                minX = Math.Min(minX, outline[i]);
                minY = Math.Min(minY, outline[i + 1]);
                maxX = Math.Max(maxX, outline[i]);
                maxY = Math.Max(maxY, outline[i + 1]);
            }
            if (minX > maxX || minY > maxY) return false;
            x = (minX + maxX) / 2;
            y = (minY + maxY) / 2;
            return true;
        }
        return false;
    }

    /// <summary>红叉（恒定设备像素半臂长）：不可测但存在。</summary>
    private static void DrawUnavailableCross(DrawingContext context, CanvasProjection projection, double worldX, double worldY)
    {
        const double half = 5;
        Point c = ScreenPoint(projection, worldX, worldY);
        context.DrawLine(ObstacleUnavailablePen, new Point(c.X - half, c.Y - half), new Point(c.X + half, c.Y + half));
        context.DrawLine(ObstacleUnavailablePen, new Point(c.X - half, c.Y + half), new Point(c.X + half, c.Y - half));
    }

    /// <summary>
    /// 世界坐标扁平数组 [x1,y1,…] 画闭合环：非有限坐标的段跳过（不画虚假连线）、不闭合
    /// （避免跨越空洞的斜线）；不足两点不画。叠加数据来自 overlay，可能被手工编辑/旧版本写坏。
    /// </summary>
    private static void DrawWorldRing(DrawingContext context, CanvasProjection projection,
        IReadOnlyList<double> coords, Pen pen)
    {
        int n = coords.Count / 2;
        if (n < 2) return;
        bool contiguous = true;
        Point? first = null, prev = null;
        for (int i = 0; i < n; i++)
        {
            double wx = coords[i * 2], wy = coords[i * 2 + 1];
            if (!double.IsFinite(wx) || !double.IsFinite(wy))
            {
                contiguous = false; // 空洞：保留已画段，但不补闭合线
                prev = null;
                continue;
            }
            Point p = ScreenPoint(projection, wx, wy);
            first ??= p;
            if (prev is Point q) context.DrawLine(pen, q, p);
            prev = p;
        }
        if (contiguous && first is Point a && prev is Point last) context.DrawLine(pen, last, a);
    }

    /// <summary>
    /// 主路径（项3 T2）：视口裁剪（索引查询）+ LOD；选中/高亮由绘制器最后重绘（受预算）。
    /// </summary>
    private void RenderBase(DrawingContext context, CanvasProjection projection)
    {
        RenderItem? selected = ViewModel.SelectedItem;
        IReadOnlyList<int>? indices = QueryIndices(projection);
        bool selectionBudgetExceeded = selected is not null && RenderItemDrawer.IsOverBudget(projection, selected, _options.Selection, _options.Text.WidthPerHeight);
        _drawer.Draw(context, projection, ViewModel.Items, indices, Quality, _pens, _texts,
            selected, ViewModel.HighlightedHandles, selectionBudgetExceeded);
        BaseRenderCount++;
    }

    /// <summary>缓存 blit 之上的选中/高亮叠加（实时绘制，不进位图）。</summary>
    private void DrawSelectionOverlay(DrawingContext context, CanvasProjection projection)
    {
        RenderItem? selected = ViewModel.SelectedItem;
        if (selected is null && ViewModel.HighlightedHandles.Count == 0) return;
        IReadOnlyList<int>? indices = QueryIndices(projection);
        bool selectionBudgetExceeded = selected is not null && RenderItemDrawer.IsOverBudget(projection, selected, _options.Selection, _options.Text.WidthPerHeight);
        _drawer.DrawSelection(context, projection, ViewModel.Items, indices, Quality, _pens, _texts,
            selected, ViewModel.HighlightedHandles, selectionBudgetExceeded);
    }

    /// <summary>
    /// T6 对比路径（保持旧语义/顺序）：before 幽灵层（removed 红 + 删除线），再按 Items 序
    /// 画 after 层（added 绿优先于选中黄）；逐图元复用 <see cref="RenderItemDrawer.DrawOne"/>。
    /// </summary>
    private void RenderDiff(DrawingContext context, CanvasProjection projection, DiffOverlay diff)
    {
        // 对比模式刻意忽略 HiddenLayers：before 幽灵层直接遍历 diff.BeforeItems
        // （快照全量），不走 VisibleItems——隐藏图层的历史状态也须可见才能完整对比。
        foreach (RenderItem before in diff.BeforeItems)
        {
            bool removed = before.Handle.Length > 0 && diff.RemovedHandles.Contains(before.Handle);
            Pen pen = removed ? DiffRemovedPen : DiffBeforePen;
            _drawer.DrawOne(context, projection, before, pen, Quality);
            if (removed) DrawStrike(context, projection, before);
        }

        RenderItem? selected = ViewModel.SelectedItem;
        foreach (RenderItem item in ViewModel.VisibleItems)
        {
            // T5：问题定位高亮集命中的图元与单选选中同样施加高亮（按真实句柄匹配）。
            bool highlight = IsSelected(item, selected)
                || (item.Handle.Length > 0 && ViewModel.HighlightedHandles.Contains(item.Handle));
            bool added = item.Handle.Length > 0 && diff.AddedHandles.Contains(item.Handle);
            Pen pen = added ? DiffAddedPen : highlight ? RenderItemDrawer.SelectionPen : _pens.ColorPen(item.ColorRgb);
            // diff 叠加层的高亮/新增同受 §3.2 预算（diff 直绘不进 DrawSelection）：
            // 超预算 → 包围盒 +2px 描边，与缓存路径的选中降级同像素语义。
            if ((highlight || added) && RenderItemDrawer.IsOverBudget(projection, item, _options.Selection, _options.Text.WidthPerHeight))
            {
                if (_drawer.TryDrawBudgetBox(context, projection, item, pen))
                    _drawer.MarkSelectionDowngraded(); // diff 路径与缓存路径同注记语义
                continue;
            }
            _drawer.DrawOne(context, projection, item, pen, Quality);
        }
        BaseRenderCount++;
    }

    /// <summary>
    /// 视口索引查询：视口全覆盖内容且无隐藏层 → null（绘制器全量，省一次查询）；
    /// 否则按世界视口查询（隐藏层在索引内过滤）。内容包围盒取索引构造时预计算值
    /// （O(1)，避免每帧全顶点扫描）。文本剔除留字形边距（绘制 ≈1.2×字高；字盒只含
    /// 逻辑字盒），右侧另按最大文本世界宽度加宽（文本向右延伸），均世界单位。
    /// </summary>
    private IReadOnlyList<int>? QueryIndices(CanvasProjection projection) =>
        QueryWorld(projection.WorldViewport());

    /// <summary>世界矩形 → 可见图元索引（null=全量捷径）；缓存外扩视口复用同一逻辑。</summary>
    private IReadOnlyList<int>? QueryWorld((double MinX, double MinY, double MaxX, double MaxY) rect)
    {
        (double minX, double minY, double maxX, double maxY) = rect;
        if (!(minX <= maxX && minY <= maxY)) return null; // 未 Fit：无有效视口（画布零尺寸）
        if (ViewModel.HiddenLayers.Count == 0)
        {
            (double bMinX, double bMinY, double bMaxX, double bMaxY) = ViewModel.Index.ContentBounds;
            if (!double.IsNaN(bMinX)
                && minX <= bMinX && minY <= bMinY && maxX >= bMaxX && maxY >= bMaxY)
                return null;
        }
        (double ascent, double right) = TextCullingMarginsWorld();
        return ViewModel.QueryViewport((minX - ascent, minY - ascent,
            maxX + Math.Max(ascent, right), maxY + ascent));
    }

    // ---- 项3 T3：位图平移缓存 ----

    /// <summary>缓存可用前提：已挂树（DPI 可查；离屏快照直绘不驻留位图）+ 有效尺寸/视口。</summary>
    private bool CacheAllowed(CanvasProjection projection) =>
        !DisableCacheForTests
        && TopLevel.GetTopLevel(this) is not null
        && Bounds.Width > 0 && Bounds.Height > 0
        && projection.ViewportW > 0 && projection.ViewportH > 0;

    private double CurrentRenderScaling =>
        RenderScalingForTests ?? TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;

    /// <summary>
    /// 缓存路径：结构键（items 引用/尺寸/DPI/隐藏层）→ 平移复用；缩放变化在交互期缩放旧图；
    /// 其余（尺寸/DPI/隐藏层/items/质量/平移越界）→ 同步重建后 blit。
    /// </summary>
    private bool TryDrawFromCache(DrawingContext context, CanvasProjection projection)
    {
        if (!CacheAllowed(projection)) return false;
        if (!CacheStructureMatches(projection))
        {
            RebuildCache(projection);
            BlitCache(context, projection, scaled: false);
            return true;
        }
        bool scaleSame = Math.Abs(projection.Scale - _cacheScale) <= 1e-12;
        double dx = projection.PanX - _cachePan.X;
        double dy = -(projection.PanY - _cachePan.Y);
        if (scaleSame)
        {
            // 交互期质量档变化不重建（沿用已烘焙的 Refined 位图）；静止后按质量档重建。
            bool qualitySame = _cacheQuality == Quality;
            if ((qualitySame || _interacting)
                && Math.Abs(dx) <= _options.Cache.MarginPx + 1e-6 && Math.Abs(dy) <= _options.Cache.MarginPx + 1e-6)
            {
                BlitCache(context, projection, scaled: false);
                return true;
            }
        }
        else if (_interacting)
        {
            // 交互期缩放：旧位图按 Scale1/Scale0 缩放，静止计时器到点后重建精绘。
            BlitCache(context, projection, scaled: true);
            return true;
        }
        RebuildCache(projection);
        BlitCache(context, projection, scaled: false);
        return true;
    }

    private bool CacheStructureMatches(CanvasProjection projection) =>
        _cacheBitmap is not null
        && ReferenceEquals(_cacheItems, ViewModel.Items)
        && _cacheBounds == new Size(Bounds.Width, Bounds.Height)
        && _cacheViewport == new Size(projection.ViewportW, projection.ViewportH)
        && Math.Abs(_cacheDpi - CurrentRenderScaling) <= 1e-9
        && _cacheHidden.SetEquals(ViewModel.HiddenLayers)
        // 原点（世界 min + 视口固定偏移）同属缓存 key：Fit/偏移变化即失效；Pan 另以锚点复用。
        && _cacheOrigin == (projection.MinX, projection.MinY, projection.OffsetX, projection.OffsetY);

    /// <summary>
    /// 隐藏层集合的缓存 key 快照（独立 HashSet；<see cref="HashSet{T}.SetEquals"/> 与枚举顺序无关）。
    /// 旧 HashCode 聚合存在碰撞可能（碰撞会复用错误位图），改为集合相等。
    /// </summary>
    private static HashSet<string> SnapshotHidden(IEnumerable<string> layers) =>
        new(layers, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 重建缓存位图（UI 线程）：私有缓存层以「背景 + 基元」绘制到 RenderTargetBitmap，
    /// 内容四周外扩 <c>cache.marginPx</c>（默认 128；extra offset 令内容右/下各留边距），
    /// 锚点 Pan 冻结在构建时刻，之后平移只做 blit 偏移。
    /// </summary>
    private void RebuildCache(CanvasProjection projection)
    {
        double dpi = CurrentRenderScaling;
        double margin = _options.Cache.MarginPx;
        double logicalW = Math.Ceiling(Bounds.Width) + 2 * margin;
        double logicalH = Math.Ceiling(Bounds.Height) + 2 * margin;
        var logical = new Size(logicalW, logicalH);
        var pixelSize = new PixelSize(
            Math.Max(1, (int)Math.Ceiling(logicalW * dpi)),
            Math.Max(1, (int)Math.Ceiling(logicalH * dpi)));

        CanvasProjection cacheProjection = projection with { ExtraOffsetX = margin, ExtraOffsetY = -margin };
        IReadOnlyList<int>? indices = QueryWorld(cacheProjection.WorldRectOf(0, 0, logicalW, logicalH));
        var layer = new CacheLayer(cacheProjection, ViewModel.Items, indices, Quality, _cacheDrawer, _pens, _texts);
        layer.Measure(logical);
        layer.Arrange(new Rect(logical));

        // 先释放旧位图再渲染新层：任一时刻只驻留一份缓存（峰值仍为 2×：Skia 渲染目标内部
        // 可能再分配同尺寸表面；DPI=2 时缓存像素约为单屏设备像素的 200%）。
        DisposeCache();
        var bitmap = new RenderTargetBitmap(pixelSize, new Vector(96 * dpi, 96 * dpi));
        bitmap.Render(layer);
        // 基元层降级实况冻结（观测 seam：缓存层绘制器每帧 BeginFrame 重置，重建后即存档）。
        LastBaseTextSkipped = _cacheDrawer.LastTextSkipped;
        LastBaseHatchDowngraded = _cacheDrawer.LastHatchDowngraded;

        _cacheBitmap = bitmap;
        _cacheItems = ViewModel.Items;
        _cacheScale = projection.Scale;
        _cachePan = (projection.PanX, projection.PanY);
        _cacheBounds = new Size(Bounds.Width, Bounds.Height);
        _cacheViewport = new Size(projection.ViewportW, projection.ViewportH);
        _cacheLogicalSize = logical;
        _cacheDpi = dpi;
        _cacheHidden = SnapshotHidden(ViewModel.HiddenLayers);
        _cacheQuality = Quality;
        _cacheOrigin = (projection.MinX, projection.MinY, projection.OffsetX, projection.OffsetY);
        BaseRenderCount++;
    }

    /// <summary>
    /// blit 缓存位图：平移 → 仅偏移（最近邻，像素保真）；缩放 → 以 Scale1/Scale0 仿射
    /// （与平移同一矩阵公式，f=1 时退化为偏移；Pan 差吸收锚点位移）。
    /// </summary>
    private void BlitCache(DrawingContext context, CanvasProjection projection, bool scaled)
    {
        if (_cacheBitmap is null) return;
        double f = scaled ? projection.Scale / _cacheScale : 1;
        // 源项取重建时刻的原点/锚点（位图 0,0 的世界→屏幕基准），目标用当前平移/缩放。
        double sourceX = _options.Cache.MarginPx + _cachePan.X + _cacheOrigin.OffsetX;
        double sourceY = _cacheViewport.Height - _cacheOrigin.OffsetY + _options.Cache.MarginPx - _cachePan.Y;
        double tx = projection.PanX + projection.OffsetX - f * sourceX;
        double ty = projection.ViewportH - projection.OffsetY - projection.PanY - f * sourceY;
        var dest = new Rect(0, 0, _cacheLogicalSize.Width, _cacheLogicalSize.Height);
        var options = new Avalonia.Media.RenderOptions
        {
            BitmapInterpolationMode = scaled ? BitmapInterpolationMode.HighQuality : BitmapInterpolationMode.None
        };
        using (context.PushTransform(new Matrix(f, 0, 0, f, tx, ty)))
        using (context.PushRenderOptions(options))
            context.DrawImage(_cacheBitmap, dest);
    }

    private void DisposeCache()
    {
        _cacheBitmap?.Dispose();
        _cacheBitmap = null;
        _cacheItems = null;
    }

    /// <summary>
    /// 交互标记（滚轮缩放/中键拖动/编辑工具点击）：切 Interactive 并重置 150ms 静止计时器；
    /// 静止到点 → Refined 重建缓存或按 Refined 重绘叠加层（两阶段精绘）。
    /// </summary>
    private void BeginInteraction()
    {
        _interacting = true;
        Quality = RenderQuality.Interactive;
        _interactionUntil = Environment.TickCount64 + IdleRefineMs;
        if (IdleRefineMs <= 0) return; // 测试：不装真实计时器（ForceRefinedForTests 驱动精绘）
        if (_idleTimer is null)
        {
            _idleTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(IdleRefineMs) };
            _idleTimer.Tick += OnIdleTick;
        }
        _idleTimer.Stop();
        _idleTimer.Interval = TimeSpan.FromMilliseconds(IdleRefineMs);
        _idleTimer.Start();
    }

    private void OnIdleTick(object? sender, EventArgs e)
    {
        long remaining = _interactionUntil - Environment.TickCount64;
        if (remaining > 0)
        {
            _idleTimer!.Stop();
            _idleTimer.Interval = TimeSpan.FromMilliseconds(remaining); // 提前触发 → 补足静止时间
            _idleTimer.Start();
            return;
        }
        StopIdleTimer();
        RefineNow();
    }

    /// <summary>静止精绘：先停表；视图/质量未变（缓存已是当前 Refined 快照）则只清注记并重绘叠加层。</summary>
    private void RefineNow()
    {
        StopIdleTimer();
        _interacting = false;
        bool wasInteractive = Quality == RenderQuality.Interactive;
        Quality = RenderQuality.Refined;
        CanvasProjection projection = CanvasProjection.From(ViewModel);
        if (CacheIsRefinedSnapshot(projection))
        {
            // 无变化的精绘（如工具点击后静止）：不重新栅格化；但位图之上的选中/高亮叠加层
            // 若按交互档画过（小字跳过/hatch 降 bbox/折线更粗）已陈旧——blit-only 重绘一次。
            if (wasInteractive || LastRenderNote is not null)
            {
                SetRenderNote(null); // 清注记即通知状态栏（下一次 Render 同值不再发）
                InvalidateVisual();
            }
            return;
        }
        if (_cacheBitmap is not null && Bounds.Width > 0 && Bounds.Height > 0)
            RebuildCache(projection);
        InvalidateVisual();
    }

    /// <summary>缓存即当前视图的 Refined 快照：结构键（含原点）+ 缩放 + 锚点均一致。</summary>
    private bool CacheIsRefinedSnapshot(CanvasProjection projection) =>
        _cacheBitmap is not null
        && _cacheQuality == RenderQuality.Refined
        && CacheStructureMatches(projection)
        && Math.Abs(_cacheScale - projection.Scale) <= 1e-12
        && _cachePan == (projection.PanX, projection.PanY);

    private void StopIdleTimer()
    {
        if (_idleTimer is null) return;
        _idleTimer.Stop();
        _idleTimer.Tick -= OnIdleTick;
        _idleTimer = null;
    }

    /// <summary>缓存层：私有 Control，只画背景 + 基元（无选中/高亮叠加/中心线/预览/diff）。</summary>
    private sealed class CacheLayer : Control
    {
        private readonly RenderItemDrawer _drawer;
        private readonly PenResolver _pens;
        private readonly TextCache _texts;

        public CacheLayer(CanvasProjection projection, IReadOnlyList<RenderItem> items,
            IReadOnlyList<int>? indices, RenderQuality quality,
            RenderItemDrawer drawer, PenResolver pens, TextCache texts)
        {
            Projection = projection;
            Items = items;
            Indices = indices;
            Quality = quality;
            _drawer = drawer;
            _pens = pens;
            _texts = texts;
            IsHitTestVisible = false;
        }

        public CanvasProjection Projection { get; }
        public IReadOnlyList<RenderItem> Items { get; }
        public IReadOnlyList<int>? Indices { get; }
        public RenderQuality Quality { get; }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            context.FillRectangle(BackgroundBrush, new Rect(Bounds.Size));
            _drawer.BeginFrame();
            _drawer.Draw(context, Projection, Items, Indices, Quality, _pens, _texts, null, null);
        }
    }

    /// <summary>
    /// 文本剔除边距（Items 引用变化时重算一次）：上升边距=1.2×最大世界字高（字形超出
    /// 逻辑字盒）；右向边距=最大文本世界宽度（len×字高×0.6，文本自插入点向右延伸）。
    /// </summary>
    private (double Ascent, double Right) TextCullingMarginsWorld()
    {
        if (!ReferenceEquals(_textMarginItems, ViewModel.Items))
        {
            double maxAscent = 0, maxWidth = 0;
            foreach (RenderItem item in ViewModel.Items)
            {
                if (item.Kind != RenderKind.Text) continue;
                double ascent = 1.2 * item.TextHeight
                    + Math.Max(0, RenderTextMetrics.Measure(item.Text).Lines - 1) * item.TextHeight;
                if (ascent > maxAscent) maxAscent = ascent;
                double width = RenderTextMetrics.Width(item.Text, item.TextHeight, _options.Text.WidthPerHeight);
                if (width > maxWidth) maxWidth = width;
            }
            _textMarginAscentWorld = maxAscent;
            _textMarginRightWorld = maxWidth;
            _textMarginItems = ViewModel.Items;
        }
        return (_textMarginAscentWorld, _textMarginRightWorld);
    }

    /// <summary>
    /// T6 removed 删除线：文本按字盒中线横划（宽=字符数×字高×0.6，与命中盒一致）；
    /// 其余图元沿包围盒对角线划叉（单线图元退化为端点连线时仍可见斜划）。
    /// 全非有限图元必须整条跳过：Bounds 回落单位幅面 (0,0,1,1) 会在**原点**画出虚假删除线
    /// （把不存在的几何标成 removed，Task6 复审 Minor——fix+钉测）。
    /// </summary>
    private void DrawStrike(DrawingContext context, CanvasProjection projection, RenderItem item)
    {
        if (item.Points.Count == 0) return;
        if (item.Kind == RenderKind.Text)
        {
            if (item.Points.Count < 1 || string.IsNullOrEmpty(item.Text)) return;
            if (!FinitePoint(item.Points[0])) return; // 插入点非有限 → 字盒无位置，不画
            double fontSize = item.TextHeight * projection.Scale;
            double width = RenderTextMetrics.Width(item.Text, item.TextHeight, _options.Text.WidthPerHeight) * projection.Scale;
            if (fontSize <= 0 || width <= 0) return;
            Point p = ScreenPoint(projection, item.Points[0]);
            double totalHeight = RenderTextMetrics.Height(item.Text, item.TextHeight) * projection.Scale;
            double y = p.Y - totalHeight / 2; // 多行按总字盒中线横划
            context.DrawLine(DiffRemovedPen, new Point(p.X, y), new Point(p.X + width, y));
            return;
        }
        bool anyFinite = false;
        foreach ((double x, double y) in item.Points)
            if (FinitePoint((x, y))) { anyFinite = true; break; }
        if (!anyFinite) return; // 全非有限：Bounds 回落 (0,0,1,1)，不得当真实包围盒用
        (double minX, double minY, double maxX, double maxY) = RenderModelBuilder.Bounds(new[] { item });
        if (maxX - minX <= 1e-12 && maxY - minY <= 1e-12) return; // 退化点无删除线
        Point a = ScreenPoint(projection, (minX, minY));
        Point b = ScreenPoint(projection, (maxX, maxY));
        context.DrawLine(DiffRemovedPen, a, b);
    }

    private static bool FinitePoint((double X, double Y) p) =>
        double.IsFinite(p.X) && double.IsFinite(p.Y);

    /// <summary>T4：按真实 DXF 句柄匹配选中图元（句柄唯一）；空句柄退化为引用比较。</summary>
    private static bool IsSelected(RenderItem item, RenderItem? selected) =>
        selected is not null
        && ((selected.Handle.Length > 0 && item.Handle == selected.Handle) || ReferenceEquals(item, selected));

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        BeginInteraction(); // 两阶段：缩放期 Interactive（旧位图缩放），静止 150ms 后精绘
        Point p = e.GetPosition(this);
        ViewModel.ZoomAt(Math.Pow(_options.Interaction.WheelZoomBase, e.Delta.Y), p.X, p.Y);
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        PointerPoint point = e.GetCurrentPoint(this);
        if (point.Properties.IsMiddleButtonPressed)
        {
            _panning = true;
            _lastPanPosition = point.Position;
            BeginInteraction();
            e.Pointer.Capture(this);
            e.Handled = true;
        }
        else if (point.Properties.IsLeftButtonPressed)
        {
            (double wx, double wy) = ViewModel.ScreenToWorld(point.Position.X, point.Position.Y);
            // T9：工具点击拦截（MainWindow 按 ActiveTool 路由）。只有「消费」才算交互——点击瞬间
            // 复用已烘焙位图、不整幅同步重建，静止 150ms 后精绘；未消费 → 默认选择（选择不是交互：
            // 不切交互档、不装计时器，避免每次选中都白重建一次）。
            bool consumed = ViewModel.ToolClickHandler?.Invoke(wx, wy) ?? false;
            if (consumed) BeginInteraction();
            else
            {
                double tolerance = _options.Interaction.PickTolerancePx / ViewModel.Scale;
                ViewModel.Select(ViewModel.HitTest(wx, wy, tolerance));
            }
            e.Handled = true;
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_panning)
        {
            // T9：有待定预览锚点时跟踪光标（橡皮筋线随动）。
            if (ViewModel.PendingPoint is not null)
            {
                _hoverScreen = e.GetPosition(this);
                InvalidateVisual();
            }
            return;
        }
        Point p = e.GetPosition(this);
        BeginInteraction();
        ViewModel.PanBy(p.X - _lastPanPosition.X, p.Y - _lastPanPosition.Y);
        _lastPanPosition = p;
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_panning && e.InitialPressMouseButton == MouseButton.Middle)
        {
            _panning = false;
            e.Pointer.Capture(null);
            e.Handled = true;
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _panning = false; // 捕获意外丢失（窗口失焦等）→ 退出拖拽，避免粘滞平移
    }

    private static Point ScreenPoint(CanvasProjection projection, (double X, double Y) world) =>
        ScreenPoint(projection, world.X, world.Y);

    private static Point ScreenPoint(CanvasProjection projection, double worldX, double worldY)
    {
        (double x, double y) = projection.WorldToScreen(worldX, worldY);
        return new Point(x, y);
    }
}
