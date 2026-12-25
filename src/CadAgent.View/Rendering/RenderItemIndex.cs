namespace CadAgent.View.Rendering;

/// <summary>
/// 渲染图元空间索引（项3 Task 1）：一次性预计算每图元包围盒，均匀网格宽相位查询 +
/// 溢出一律候选表（长线/大 Hatch 跨格过多时不登记格子，避免索引爆炸）。
/// 命中语义与旧 <c>CanvasViewModel.HitTest</c> 完全一致：候选按 Items 序升序，再调用
/// 同一套精确判定 <see cref="Hits"/>；索引只做候选裁剪，不改判定数学。
/// 纯 C#（无 Avalonia 依赖），可 headless 单测。
/// 查询复用内部候选缓冲与去重戳，<b>非线程安全</b>（仅 UI 线程调用）。
/// </summary>
public sealed class RenderItemIndex
{
    /// <summary>文本命中盒宽度估算：每字符 0.6×字高（默认与绘制/画布共用 <see cref="RenderMetrics"/>；
    /// 注入 RenderOptions 时被 <see cref="TextOptions.WidthPerHeight"/> 覆盖）。</summary>
    private readonly double _textWidthPerHeight = RenderMetrics.TextWidthPerHeight;

    /// <summary>图元包围盒（无有效坐标的图元 Has=false：不入格、不参与查询）。</summary>
    private readonly struct Box
    {
        public readonly bool Has;
        public readonly double MinX, MinY, MaxX, MaxY;

        public Box(double minX, double minY, double maxX, double maxY)
        {
            Has = true;
            MinX = minX; MinY = minY; MaxX = maxX; MaxY = maxY;
        }
    }

    private readonly RenderItem[] _items;
    private readonly Box[] _boxes;
    private readonly int _cellsX, _cellsY;

    /// <summary>测试观测 seam：实际网格划分数（不参与生产判定）。</summary>
    internal int CellsX => _cellsX;
    internal int CellsY => _cellsY;
    private readonly double _gridMinX, _gridMinY, _gridMaxX, _gridMaxY, _cellSize;
    private readonly bool _hasContent;
    private readonly List<int>?[] _cells;
    private readonly int[] _overflow;
    /// <summary>去重戳（长度=Items.Count）：每查询自增，免去对重复登记项排序。</summary>
    private readonly int[] _stamp;
    private int _stampCounter;
    /// <summary>候选缓冲（每实例复用；查询结果另拷出）。</summary>
    private readonly List<int> _scratch = new();

    /// <param name="minCellsPerAxis">期望单轴最少格数（内容退化轴自动降为 1）。</param>
    /// <param name="maxCellsPerAxis">单轴格数上限（cell 由内容尺寸/√n 推出后仍受此夹取）。</param>
    /// <param name="maxCellsPerItem">单图元覆盖格数上限，超过则进溢出表（总是候选）。</param>
    public RenderItemIndex(
        IReadOnlyList<RenderItem> items,
        int minCellsPerAxis = 32,
        int maxCellsPerAxis = 512,
        int maxCellsPerItem = 64)
        : this(items, new IndexOptions
        {
            MinCellsPerAxis = minCellsPerAxis,
            MaxCellsPerAxis = maxCellsPerAxis,
            MaxCellsPerItem = maxCellsPerItem,
        }, new TextOptions())
    {
    }

    /// <summary>
    /// 配置注入重载（Task 3）。options 参数<b>不设默认值</b>：与本类既有全可选 int 重载并存时，
    /// <c>new RenderItemIndex(items)</c> 会因两个全可选构造歧义（CS0121）。
    /// </summary>
    public RenderItemIndex(IReadOnlyList<RenderItem> items, RenderOptions options)
        : this(items, options.Index, options.Text)
    {
    }

    private RenderItemIndex(IReadOnlyList<RenderItem> items, IndexOptions index, TextOptions text)
    {
        int minCellsPerAxis = index.MinCellsPerAxis;
        int maxCellsPerAxis = index.MaxCellsPerAxis;
        int maxCellsPerItem = index.MaxCellsPerItem;
        _textWidthPerHeight = text.WidthPerHeight;
        _items = items.ToArray();
        _boxes = new Box[_items.Length];
        _stamp = new int[_items.Length];
        var overflow = new List<int>();
        int maxCells = Math.Max(1, maxCellsPerItem);

        int contentCount = 0;
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        for (int i = 0; i < _items.Length; i++)
        {
            if (!TryBox(_items[i], out Box b))
            {
                _boxes[i] = default;
                continue;
            }
            _boxes[i] = b;
            contentCount++;
            if (b.MinX < minX) minX = b.MinX;
            if (b.MinY < minY) minY = b.MinY;
            if (b.MaxX > maxX) maxX = b.MaxX;
            if (b.MaxY > maxY) maxY = b.MaxY;
        }

        if (contentCount == 0)
        {
            _cells = Array.Empty<List<int>?>();
            _overflow = Array.Empty<int>();
            return;
        }

        double width = maxX - minX, height = maxY - minY;
        int lo = Math.Max(1, minCellsPerAxis), hi = Math.Max(lo, maxCellsPerAxis);
        int desired = Math.Clamp((int)Math.Ceiling(Math.Sqrt(_items.Length)), lo, hi);
        // cell = max(w,h)/clamp(√n, lo, hi)：desired≤hi 保证两轴 ceil(内容/cell)≤hi。
        double extent = Math.Max(width, height);
        double cell = extent > 1e-12 ? extent / desired : 1.0;
        if (!double.IsFinite(cell) || cell <= 0) cell = 1.0;

        _gridMinX = minX;
        _gridMinY = minY;
        _gridMaxX = maxX;
        _gridMaxY = maxY;
        _hasContent = true;
        _cellSize = cell;
        _cellsX = AxisCells(width, cell, hi);
        _cellsY = AxisCells(height, cell, hi);
        _cells = new List<int>?[_cellsX * _cellsY];

        for (int i = 0; i < _items.Length; i++)
        {
            Box b = _boxes[i];
            if (!b.Has) continue;
            int x0 = CellOfX(b.MinX), x1 = CellOfX(b.MaxX);
            int y0 = CellOfY(b.MinY), y1 = CellOfY(b.MaxY);
            long span = (long)(x1 - x0 + 1) * (y1 - y0 + 1);
            if (span > maxCells)
            {
                overflow.Add(i); // 长实体溢出表：不登记格子，查询时总是候选（再按 bbox 过滤）
                continue;
            }
            for (int cy = y0; cy <= y1; cy++)
                for (int cx = x0; cx <= x1; cx++)
                    (_cells[cy * _cellsX + cx] ??= new List<int>()).Add(i);
        }

        _overflow = overflow.ToArray();
    }

    /// <summary>
    /// 全部图元包围盒并集（构造时预计算，O(1)；Text 含字盒宽高，比裸插入点保守）。
    /// 无有效图元 → NaN 角空标记（调用方以 NaN 判空）。
    /// </summary>
    public (double MinX, double MinY, double MaxX, double MaxY) ContentBounds =>
        _hasContent ? (_gridMinX, _gridMinY, _gridMaxX, _gridMaxY)
                    : (double.NaN, double.NaN, double.NaN, double.NaN);

    /// <summary>
    /// 视口矩形查询：返回包围盒与矩形相交（闭区间）且未被隐藏层过滤的图元索引，
    /// 按 Items 序升序。矩形须已归一（Min≤Max）；反相/NaN 矩形视为空。
    /// </summary>
    public IReadOnlyList<int> Query(
        (double MinX, double MinY, double MaxX, double MaxY) rect,
        IReadOnlySet<string>? hiddenLayers = null)
    {
        List<int> unique = Collect(rect, hiddenLayers);
        return unique.Count == 0 ? Array.Empty<int>() : unique.ToArray(); // 新数组：调用方可安全持有
    }

    /// <summary>
    /// 命中：bbox 扩 tolerance 的候选按索引升序，调用精确判定 <see cref="Hits"/> 取首个；
    /// 与旧线性 HitTest 完全一致（容差=世界单位，负容差夹 0）。
    /// </summary>
    public int? FirstHit(double x, double y, double tolerance, IReadOnlySet<string>? hiddenLayers = null)
    {
        double tol = Math.Max(0, tolerance);
        if (!double.IsFinite(x) || !double.IsFinite(y)) return null;
        foreach (int i in Collect((x - tol, y - tol, x + tol, y + tol), hiddenLayers))
            if (Hits(_items[i], x, y, tol)) return i;
        return null;
    }

    /// <summary>升序去重候选（复用 <see cref="_scratch"/>）；stamp 只用于跨格重复登记。</summary>
    private List<int> Collect(
        (double MinX, double MinY, double MaxX, double MaxY) rect,
        IReadOnlySet<string>? hiddenLayers)
    {
        _scratch.Clear();
        if (!IsValidRect(rect) || _items.Length == 0) return _scratch;

        int stamp = NextStamp();
        bool gridOverlap = rect.MaxX >= _gridMinX && rect.MinX <= _gridMaxX
            && rect.MaxY >= _gridMinY && rect.MinY <= _gridMaxY;
        if (gridOverlap && _cells.Length > 0)
        {
            int x0 = CellOfX(rect.MinX), x1 = CellOfX(rect.MaxX);
            int y0 = CellOfY(rect.MinY), y1 = CellOfY(rect.MaxY);
            for (int cy = y0; cy <= y1; cy++)
                for (int cx = x0; cx <= x1; cx++)
                    if (_cells[cy * _cellsX + cx] is { } bucket)
                        foreach (int i in bucket) AddCandidate(i, stamp, rect, hiddenLayers);
        }
        foreach (int i in _overflow) AddCandidate(i, stamp, rect, hiddenLayers);
        _scratch.Sort(); // 只对去重后的候选排序
        return _scratch;
    }

    private void AddCandidate(int i, int stamp,
        (double MinX, double MinY, double MaxX, double MaxY) rect,
        IReadOnlySet<string>? hiddenLayers)
    {
        if (_stamp[i] == stamp) return; // 同一图元跨多格重复登记
        _stamp[i] = stamp;
        if (hiddenLayers is not null && hiddenLayers.Contains(_items[i].Layer)) return;
        Box b = _boxes[i];
        if (b.MaxX < rect.MinX || b.MinX > rect.MaxX || b.MaxY < rect.MinY || b.MinY > rect.MaxY) return;
        _scratch.Add(i);
    }

    private int NextStamp()
    {
        if (_stampCounter == int.MaxValue) { Array.Clear(_stamp); _stampCounter = 0; }
        return ++_stampCounter;
    }

    /// <summary>
    /// 图元包围盒；无有效坐标（空点/无点圆/含非有限坐标）→ NaN 角 (NaN,NaN,NaN,NaN)。
    /// 索引越界 → <see cref="ArgumentOutOfRangeException"/>。
    /// </summary>
    public (double MinX, double MinY, double MaxX, double MaxY) BoundsOf(int index)
    {
        if ((uint)index >= (uint)_boxes.Length) throw new ArgumentOutOfRangeException(nameof(index));
        Box b = _boxes[index];
        return b.Has ? (b.MinX, b.MinY, b.MaxX, b.MaxY) : (double.NaN, double.NaN, double.NaN, double.NaN);
    }

    /// <summary>
    /// 精确命中判定（自旧 CanvasViewModel.Hits 原样迁入，索引与 VM 共用一份数学）：
    /// Line/Polyline 线段距离；Circle/Arc 径向距离（Arc 需角度落在 CCW 扫掠内，端点
    /// 按容差松弛）；Text 轴对齐字盒（宽=字符数×字高×0.6，旋转不参与）；Hatch 不参与命中。
    /// </summary>
    internal bool Hits(RenderItem item, double x, double y, double tol)
    {
        switch (item.Kind)
        {
            case RenderKind.Line:
                return item.Points.Count >= 2
                    && DistToSegment(x, y, item.Points[0], item.Points[1]) <= tol;

            case RenderKind.Circle:
            {
                if (item.Points.Count < 2) return false;
                (double cx, double cy) = item.Points[0];
                double r = Math.Abs(item.Points[1].X);
                double d = Math.Sqrt((x - cx) * (x - cx) + (y - cy) * (y - cy));
                return Math.Abs(d - r) <= tol;
            }

            case RenderKind.Arc:
            {
                if (item.Points.Count < 3) return false;
                (double cx, double cy) = item.Points[0];
                double r = Math.Abs(item.Points[1].X);
                double dx = x - cx, dy = y - cy;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (Math.Abs(d - r) > tol) return false;
                double startDeg = item.Points[1].Y;
                double span = NormDeg(item.Points[2].X - startDeg);
                if (span < 1e-9) return true; // start==end 视作整圆（与画布渲染一致）
                double angle = NormDeg(Math.Atan2(dy, dx) * 180.0 / Math.PI);
                double rel = NormDeg(angle - startDeg);
                double slackDeg = r > 1e-12 ? tol / r * 180.0 / Math.PI : 360;
                return rel <= span + slackDeg || rel >= 360 - slackDeg;
            }

            case RenderKind.Polyline:
            {
                if (item.Points.Count == 0) return false;
                if (item.Points.Count == 1)
                    return Dist(x, y, item.Points[0]) <= tol;
                for (int s = 0; s + 1 < item.Points.Count; s++)
                    if (DistToSegment(x, y, item.Points[s], item.Points[s + 1]) <= tol)
                        return true;
                return false;
            }

            case RenderKind.Text:
            {
                if (item.Points.Count < 1) return false;
                (double ix, double iy) = item.Points[0];
                double w = RenderTextMetrics.Width(item.Text, item.TextHeight, _textWidthPerHeight);
                double h = RenderTextMetrics.Height(item.Text, item.TextHeight);
                return x >= ix - tol && x <= ix + w + tol && y >= iy - tol && y <= iy + h + tol;
            }

            default:
                return false;
        }
    }

    /// <summary>
    /// 单图元包围盒：Line/Polyline/Hatch 顶点极值（跳过 NaN 路径分隔符与 ±Infinity）；
    /// Circle/Arc 圆心±半径（弧保守取整圆）；Text 插入点 + 字盒（宽=len×h×0.6，负尺寸归一）。
    /// 无有效坐标 → false（退化，不入索引）。
    /// </summary>
    private bool TryBox(RenderItem item, out Box box)
    {
        box = default;
        switch (item.Kind)
        {
            case RenderKind.Circle:
            case RenderKind.Arc:
            {
                if (item.Points.Count < 2) return false;
                (double cx, double cy) = item.Points[0];
                double r = Math.Abs(item.Points[1].X);
                if (!IsFinite(cx) || !IsFinite(cy) || !IsFinite(r)) return false;
                box = new Box(cx - r, cy - r, cx + r, cy + r);
                return true;
            }

            case RenderKind.Text:
            {
                // 索引盒 = 逻辑字盒。Task 2 文本剔除若复用该盒，需另留字形上升边距（绘制约 1.2×h）；
                // 此处不改索引语义。
                if (item.Points.Count < 1) return false;
                (double ix, double iy) = item.Points[0];
                if (!IsFinite(ix) || !IsFinite(iy)) return false;
                double h = RenderTextMetrics.Height(item.Text, item.TextHeight);
                double w = RenderTextMetrics.Width(item.Text, item.TextHeight, _textWidthPerHeight);
                if (!IsFinite(h) || !IsFinite(w)) { box = new Box(ix, iy, ix, iy); return true; }
                box = new Box(Math.Min(ix, ix + w), Math.Min(iy, iy + h),
                              Math.Max(ix, ix + w), Math.Max(iy, iy + h));
                return true;
            }

            default:
            {
                double minX = double.MaxValue, minY = double.MaxValue;
                double maxX = double.MinValue, maxY = double.MinValue;
                bool any = false;
                foreach ((double x, double y) in item.Points)
                {
                    if (!IsFinite(x) || !IsFinite(y)) continue; // NaN 路径分隔符 / ±Infinity
                    any = true;
                    if (x < minX) minX = x;
                    if (y < minY) minY = y;
                    if (x > maxX) maxX = x;
                    if (y > maxY) maxY = y;
                }
                if (!any) return false;
                box = new Box(minX, minY, maxX, maxY);
                return true;
            }
        }
    }

    private static bool IsValidRect((double MinX, double MinY, double MaxX, double MaxY) rect) =>
        IsFinite(rect.MinX) && IsFinite(rect.MinY) && IsFinite(rect.MaxX) && IsFinite(rect.MaxY)
        && rect.MinX <= rect.MaxX && rect.MinY <= rect.MaxY;

    private static bool IsFinite(double v) => double.IsFinite(v);

    private static int AxisCells(double extent, double cell, int maxCells)
    {
        if (extent <= 0) return 1;
        double c = Math.Ceiling(extent / cell);
        return (int)Math.Clamp(c, 1, maxCells);
    }

    /// <summary>x → 列号；先在 double 域夹取再转 int（极远坐标直接转 int 会回绕成 int.MinValue）。</summary>
    private int CellOfX(double x) =>
        _cellsX <= 1 ? 0 : (int)Math.Clamp(Math.Floor((x - _gridMinX) / _cellSize), 0.0, _cellsX - 1.0);

    /// <summary>y → 行号；双域夹取同 <see cref="CellOfX"/>。</summary>
    private int CellOfY(double y) =>
        _cellsY <= 1 ? 0 : (int)Math.Clamp(Math.Floor((y - _gridMinY) / _cellSize), 0.0, _cellsY - 1.0);

    private static double Dist(double x, double y, (double X, double Y) p)
    {
        double dx = x - p.X, dy = y - p.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>点到线段最短距离（投影参数夹在 [0,1]，端点外取端点距离）。</summary>
    private static double DistToSegment(double x, double y, (double X, double Y) a, (double X, double Y) b)
    {
        double abx = b.X - a.X, aby = b.Y - a.Y;
        double len2 = abx * abx + aby * aby;
        double t = len2 <= 1e-24 ? 0 : ((x - a.X) * abx + (y - a.Y) * aby) / len2;
        t = Math.Clamp(t, 0, 1);
        double px = a.X + t * abx, py = a.Y + t * aby;
        double dx = x - px, dy = y - py;
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double NormDeg(double deg) => ((deg % 360.0) + 360.0) % 360.0;
}
