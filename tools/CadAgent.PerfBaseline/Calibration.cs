using System.Globalization;
using CadAgent.Data;
using CadAgent.View.Rendering;

namespace CadAgent.PerfBaseline;

/// <summary>
/// 单统计量分布摘要（spec §4）：Kind=统计名（图元级 MinExtentPx/Hatch/HatchPoints/PolylinePoints/
/// SegmentPx/TextSizePx；视口级 VisibleItems/VpHatchPoints/VpTextItems/SelCandidates/SelPoints/
/// SelAreaPx2），Count=样本数，P10/P50/P90/P95/P99=<b>对原始样本数组直接线性插值实测</b>的分位
/// （无样本 → 全 NaN）。分位不再由锚点外推伪造（旧实现在右偏分布上 p10 恒 ≤0 → 恒夹下限）。
/// </summary>
internal sealed record CalibrationStat(string Kind, int Count, double P10, double P50, double P90, double P95, double P99);

/// <summary>缓存级单平移步长结果（spec §4）：Frames=平移帧数，Rebuilds=期间基元层重绘次数
/// （BaseRenderCount 增量，含越界重建），Blits=Frames−Rebuilds（缓存 blit 复用帧），HitRate=Blits/Frames。</summary>
internal sealed record PanReuseStat(int StepPx, int Frames, int Blits, int Rebuilds, double HitRate);

/// <summary>缓存级报告（单图）：MarginPx=配置的 cache.marginPx（默认 128），Stats 按步长 32/64/128 排列。
/// Rebuilds 即「越界重建频率」的模拟估计（每帧重建概率 = Rebuilds/Frames）。</summary>
internal sealed record PanReuseReport(string Drawing, double MarginPx, IReadOnlyList<PanReuseStat> Stats);

/// <summary>单图校准报告：fit/2×/8× 三档分布（图元级 + 视口级）+ 基于 atFit 的建议 options（只建议，不应用）。</summary>
internal sealed record CalibrationReport(string Drawing, string Discipline,
    IReadOnlyList<CalibrationStat> AtFit, IReadOnlyList<CalibrationStat> AtZoom2, IReadOnlyList<CalibrationStat> AtZoom8,
    RenderOptions Suggested);

/// <summary>
/// 阈值分布校准（项3泛化 Task 4，spec §4 硬规则：<b>只建议、绝不自动修改默认值</b>）。
/// 对每图在 fit/1600×1000 视口（与基线口径同尺寸）及其 2×/8× 缩放下采集两类分布：
/// <b>图元级</b>——屏幕包围盒最长边（kind <c>MinExtentPx</c>，喂 TinyExtentPx）、Hatch 投影面积 px²
/// （<c>Hatch</c>，喂 HatchMinAreaPx2）、Hatch/Polyline 有限点数（<c>HatchPoints</c>/
/// <c>PolylinePoints</c>，喂 HatchMaxPoints）、折线段长中位数 px（<c>SegmentPx</c>，喂
/// SimplifyStepPx）、文字长×字高 px（<c>TextSizePx</c>，仅报告）；<b>视口级</b>（spec §4）——
/// 该档世界视口（空隐藏集 + <see cref="RenderItemIndex.Query"/> over WorldViewport）内可见图元数
/// （<c>VisibleItems</c>）、Hatch 有限点总和（<c>VpHatchPoints</c>）、文本图元数（<c>VpTextItems</c>），
/// 及选中候选分布：16×16 网格探针按画布命中同口径（bbox 扩 pickTolerancePx 的索引候选集）逐探针
/// 统计候选图元数（<c>SelCandidates</c>）/候选有限点数（<c>SelPoints</c>）/候选投影面积 px²
/// （<c>SelAreaPx2</c>）。缩放只改 Scale（保持原点/偏移，纯分布用途）：长度类统计与 Scale 成比例、
/// 面积与 Scale² 成比例，故世界量一次采集、逐档乘系数；视口级量为逐档实测。
/// <see cref="Suggest"/> 直接消费 atFit 的<b>实测</b> p10/p95（原始样本排序后线性插值，
/// <see cref="Percentile"/>）；仅当实测分位缺失（外部构造统计、P10/P95=NaN）而 p50 锚点存在时
/// 才回退锚点分段插值 <see cref="Quantile"/>，并在 rationale 明确标注 interpolated。建议全部夹取到
/// spec §4 有界区间，其余字段保持 current；返回新记录，绝不修改入参。
/// 缓存级（平移复用率，spec §4）需画布 seam，实现于 Program.ProbePanReuse（步长 32/64/128px）。
/// </summary>
internal static class Calibration
{
    /// <summary>分布采集视口（与基线 headless 帧口径一致）。</summary>
    public const int ViewportWidth = 1600;
    public const int ViewportHeight = 1000;

    /// <summary>选中候选探针网格单边数（每档 ProbesPerAxis² 个确定性网格探针）。</summary>
    public const int ProbesPerAxis = 16;

    /// <summary>缓存级平移步长（px，spec §4：32/64/128）。</summary>
    public static readonly int[] PanSteps = { 32, 64, 128 };

    /// <summary>缓存级每步长平移采样帧数。</summary>
    public const int PanFrames = 10;

    /// <summary>空隐藏层集合（视口级统计按「全部图层可见」口径）。</summary>
    private static readonly HashSet<string> EmptyHidden = new();

    // 统计 kind 名（报告与建议共用）。
    public const string KindExtent = "MinExtentPx";
    public const string KindHatchArea = "Hatch";
    public const string KindHatchPoints = "HatchPoints";
    public const string KindPolylinePoints = "PolylinePoints";
    public const string KindSegmentPx = "SegmentPx";
    public const string KindTextPx = "TextSizePx";
    public const string KindVisibleItems = "VisibleItems";
    public const string KindVpHatchPoints = "VpHatchPoints";
    public const string KindVpTextItems = "VpTextItems";
    public const string KindSelCandidates = "SelCandidates";
    public const string KindSelPoints = "SelPoints";
    public const string KindSelAreaPx2 = "SelAreaPx2";

    /// <summary>报告固定统计序（图元级 6 项 + 视口级 6 项）。</summary>
    public static readonly string[] StatKinds =
    {
        KindExtent, KindHatchArea, KindHatchPoints, KindPolylinePoints, KindSegmentPx, KindTextPx,
        KindVisibleItems, KindVpHatchPoints, KindVpTextItems, KindSelCandidates, KindSelPoints, KindSelAreaPx2,
    };

    /// <summary>
    /// 单图校准：源先复制进 %TEMP% 再 Load（与基线工具同口径，语料目录零写入），
    /// finally 清理副本目录；载入/构建失败直接抛（调用方按非零退出，不产出半成品）。
    /// </summary>
    public static CalibrationReport Run(string drawingPath, string discipline, RenderOptions options)
    {
        string source = Path.GetFullPath(drawingPath);
        string tempRoot = Path.Combine(Path.GetTempPath(), "cadagent-calibrate", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        string copy = Path.Combine(tempRoot, Path.GetFileName(source));
        try
        {
            File.Copy(source, copy, overwrite: true);
            DrawingSession session = DrawingSession.Load(copy);
            IReadOnlyList<RenderItem> items = RenderModelBuilder.Build(session);
            var index = new RenderItemIndex(items, options);
            CanvasProjection fit = CanvasProjection.FitView(index.ContentBounds, ViewportWidth, ViewportHeight);

            // 世界量一次采集（尺度无关），逐档乘 scale/scale²。
            var extents = new List<double>();
            var hatchAreas = new List<double>();
            var hatchPoints = new List<double>();
            var polylinePoints = new List<double>();
            var segments = new List<double>();
            var texts = new List<double>();
            for (int i = 0; i < items.Count; i++)
            {
                RenderItem item = items[i];
                (double minX, double minY, double maxX, double maxY) = index.BoundsOf(i);
                if (IsFiniteBox(minX, minY, maxX, maxY))
                    extents.Add(Math.Max(maxX - minX, maxY - minY)); // 世界包围盒最长边
                switch (item.Kind)
                {
                    case RenderKind.Hatch:
                        (int count, double area) = HatchStats(item.Points);
                        if (count > 0) hatchPoints.Add(count);
                        if (area > 0) hatchAreas.Add(area);
                        break;
                    case RenderKind.Polyline:
                        int n = FinitePointCount(item.Points);
                        if (n > 0) polylinePoints.Add(n);
                        double median = MedianSegmentWorld(item.Points);
                        if (median > 0) segments.Add(median);
                        break;
                    case RenderKind.Line:
                        double seg = SingleSegmentWorld(item.Points);
                        if (seg > 0) segments.Add(seg);
                        break;
                    case RenderKind.Text when item.TextHeight > 0 && double.IsFinite(item.TextHeight):
                        texts.Add(Math.Max(item.Text?.Length ?? 0, 1) * item.TextHeight); // 文字长×字高（世界）
                        break;
                }
            }

            IReadOnlyList<CalibrationStat> StatsAt(double zoom) => BuildStats(
                extents, hatchAreas, hatchPoints, polylinePoints, segments, texts,
                index, items, fit with { Scale = fit.Scale * zoom }, options);

            IReadOnlyList<CalibrationStat> atFit = StatsAt(1);
            return new CalibrationReport(
                Path.GetFileName(source), discipline,
                atFit, StatsAt(2), StatsAt(8),
                Suggest(atFit, options));
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    /// <summary>
    /// 专业归组（spec §2.1 语料子目录约定）：路径分段含 design/structure/plumbing（大小写不敏感、
    /// 须为完整段名）→ 该专业，否则 "other"。
    /// </summary>
    public static string DisciplineFromPath(string relativeOrFull)
    {
        foreach (string part in relativeOrFull.Split('/', '\\'))
        {
            switch (part.ToLowerInvariant())
            {
                case "design": return "design";
                case "structure": return "structure";
                case "plumbing": return "plumbing";
            }
        }
        return "other";
    }

    /// <summary>
    /// 分位数：忽略 NaN/±Inf、先排序（入参无需有序），线性插值（N 样本值域 [0, N-1]）；
    /// 无有效样本 → NaN。p 越界回夹 [0,1]。
    /// </summary>
    public static double Percentile(IReadOnlyList<double> values, double p)
    {
        double[] sorted = values.Where(double.IsFinite).ToArray();
        Array.Sort(sorted);
        return PercentileSorted(sorted, p);
    }

    /// <summary>对<b>已排序有限值数组</b>线性插值取分位（空数组 → NaN；p 越界回夹 [0,1]）。</summary>
    private static double PercentileSorted(double[] sorted, double p)
    {
        if (sorted.Length == 0) return double.NaN;
        double pp = Math.Clamp(p, 0, 1);
        double idx = pp * (sorted.Length - 1);
        int lo = (int)Math.Floor(idx);
        int hi = Math.Min(lo + 1, sorted.Length - 1);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (idx - lo);
    }

    /// <summary>
    /// 由 atFit 统计推出建议（spec §4 夹取区间），分位取<b>实测样本分位</b>：
    /// HatchMaxPoints=clamp(round(p95<sub>measured</sub>(HatchPoints))→[100,20000])、
    /// HatchMinAreaPx2=clamp(p10<sub>measured</sub>(Hatch)→[0.5,64])、
    /// TinyExtentPx=clamp(p10<sub>measured</sub>(MinExtentPx)→[0.25,2])、
    /// SimplifyStepPx=clamp(p10<sub>measured</sub>(SegmentPx)→[0.25,2])（无数据保持默认）；
    /// 其余字段与 Interactive 档保持 current。返回新记录，绝不修改入参；统计缺失/全 NaN → 该字段保持 current。
    /// </summary>
    public static RenderOptions Suggest(IReadOnlyList<CalibrationStat> atFit, RenderOptions current) =>
        SuggestCore(atFit, current, null);

    /// <summary>建议逐项理由（统计名/分位/实测或插值口径/夹取区间/值），与 <see cref="Suggest"/> 同源计算；无建议 → 空。</summary>
    public static IReadOnlyList<string> Rationale(IReadOnlyList<CalibrationStat> atFit, RenderOptions current)
    {
        var lines = new List<string>();
        SuggestCore(atFit, current, lines);
        return lines;
    }

    private static RenderOptions SuggestCore(IReadOnlyList<CalibrationStat> atFit, RenderOptions current, List<string>? rationale)
    {
        QualityThresholds r = current.Quality.Refined;
        int maxPoints = r.HatchMaxPoints;
        double minArea = r.HatchMinAreaPx2, tiny = r.TinyExtentPx, step = r.SimplifyStepPx;
        bool changed = false;

        if (QuantileOf(Find(atFit, KindHatchPoints), 0.95) is (double hp, bool hpMeasured))
        {
            double clamped = Math.Clamp(hp, 100, 20000);
            maxPoints = (int)Math.Round(clamped, MidpointRounding.AwayFromZero);
            Add(rationale, ref changed, $"quality.refined.hatchMaxPoints: {QuantNote("p95", KindHatchPoints, hp, hpMeasured, Find(atFit, KindHatchPoints)!.Count)}" +
                $", clamp [100,20000] -> {maxPoints}, current {r.HatchMaxPoints}");
        }
        if (QuantileOf(Find(atFit, KindHatchArea), 0.10) is (double ha, bool haMeasured))
        {
            minArea = Math.Clamp(ha, 0.5, 64);
            Add(rationale, ref changed, $"quality.refined.hatchMinAreaPx2: {QuantNote("p10", KindHatchArea, ha, haMeasured, Find(atFit, KindHatchArea)!.Count)}" +
                $", clamp [0.5,64] -> {Num(minArea)}, current {Num(r.HatchMinAreaPx2)}");
        }
        if (QuantileOf(Find(atFit, KindExtent), 0.10) is (double te, bool teMeasured))
        {
            tiny = Math.Clamp(te, 0.25, 2);
            Add(rationale, ref changed, $"quality.refined.tinyExtentPx: {QuantNote("p10", KindExtent, te, teMeasured, Find(atFit, KindExtent)!.Count)}" +
                $", clamp [0.25,2] -> {Num(tiny)}, current {Num(r.TinyExtentPx)}");
        }
        if (QuantileOf(Find(atFit, KindSegmentPx), 0.10) is (double sp, bool spMeasured))
        {
            step = Math.Clamp(sp, 0.25, 2);
            Add(rationale, ref changed, $"quality.refined.simplifyStepPx: {QuantNote("p10", KindSegmentPx, sp, spMeasured, Find(atFit, KindSegmentPx)!.Count)}" +
                $", clamp [0.25,2] -> {Num(step)}, current {Num(r.SimplifyStepPx)}");
        }

        if (!changed) return current; // 空/全不可用统计 → 原样返回（非变异）
        return current with
        {
            Quality = current.Quality with
            {
                Refined = r with
                {
                    HatchMaxPoints = maxPoints,
                    HatchMinAreaPx2 = minArea,
                    TinyExtentPx = tiny,
                    SimplifyStepPx = step,
                },
            },
        };
    }

    /// <summary>rationale 分位口径措辞：实测 → "measured p10(kind)=v from N samples"；锚点回退 → 明确标注 interpolated。</summary>
    private static string QuantNote(string label, string kind, double value, bool measured, int count) =>
        measured
            ? $"measured {label}({kind})={Num(value)} from {count} samples"
            : $"{label}({kind})={Num(value)} interpolated from reported p50/p90/p99 anchors (measured samples unavailable)";

    private static void Add(List<string>? rationale, ref bool changed, string line)
    {
        changed = true;
        rationale?.Add(line);
    }

    private static CalibrationStat? Find(IReadOnlyList<CalibrationStat> stats, string kind) =>
        stats.FirstOrDefault(s => s.Kind == kind);

    /// <summary>
    /// 建议消费的 p10/p95：<b>优先取实测样本分位</b>（P10/P95 字段，由原始样本数组经
    /// <see cref="Percentile"/> 精确插值）；实测分位非有限但 p50 锚点存在（外部构造的旧形状统计）
    /// → 回退 <see cref="Quantile"/> 锚点插值并标记 measured=false（rationale 须披露）；
    /// 统计缺失/Count≤0/两者皆不可用 → null（保持 current）。
    /// </summary>
    private static (double Value, bool Measured)? QuantileOf(CalibrationStat? stat, double p)
    {
        if (stat is null || stat.Count <= 0) return null;
        double measured = Math.Abs(p - 0.10) < 1e-9 ? stat.P10 : Math.Abs(p - 0.95) < 1e-9 ? stat.P95 : double.NaN;
        if (double.IsFinite(measured)) return (measured, true);
        double? interp = Quantile(stat, p);
        return interp is double v ? (v, false) : null;
    }

    /// <summary>
    /// 锚点回退（仅供<b>无样本</b>统计使用，见 <see cref="QuantileOf"/>）：由报告分位锚点
    /// (0.5,p50)(0.9,p90)(0.99,p99) 分段线性求任意分位：p≤0.5 沿 p50→p90 斜率外推（下限取 0，
    /// 阈值非负）；p&gt;0.99 取 p99。右偏分布下该外推<b>系统性偏低</b>（p10 常 ≤0 → 恒夹下限），
    /// 故实测路径不再使用。统计缺失/样本数 0/p50 NaN → null（保持 current）；±Inf 由调用方夹取吸收。
    /// </summary>
    private static double? Quantile(CalibrationStat? stat, double p)
    {
        if (stat is null || stat.Count <= 0 || double.IsNaN(stat.P50)) return null;
        double p50 = stat.P50;
        double p90 = double.IsNaN(stat.P90) ? p50 : stat.P90;
        double p99 = double.IsNaN(stat.P99) ? p90 : stat.P99;
        if (p <= 0.5)
        {
            double v = p50 + (p - 0.5) * (p90 - p50) / 0.4;
            return double.IsNaN(v) ? null : Math.Max(0, v);
        }
        if (p <= 0.9) return p50 + (p - 0.5) * (p90 - p50) / 0.4;
        return p90 + (p - 0.9) * (p99 - p90) / 0.09;
    }

    /// <summary>
    /// 单档统计 = 图元级 6 项（世界样本 × 系数）+ 视口级 6 项（该档世界视口实测）：
    /// 可见图元数 / 视口内 Hatch 有限点总和 / 视口内文本图元数（单值行，Count=1）+
    /// 选中候选三项（ProbesPerAxis² 个网格探针的候选数/有限点数/投影面积 px² 样本）。
    /// </summary>
    private static IReadOnlyList<CalibrationStat> BuildStats(
        List<double> extents, List<double> hatchAreas, List<double> hatchPoints,
        List<double> polylinePoints, List<double> segments, List<double> texts,
        RenderItemIndex index, IReadOnlyList<RenderItem> items, CanvasProjection zoomProjection, RenderOptions options)
    {
        double scale = zoomProjection.Scale;
        var stats = new List<CalibrationStat>
        {
            Stat(KindExtent, extents, scale),
            Stat(KindHatchArea, hatchAreas, scale * scale), // px²
            Stat(KindHatchPoints, hatchPoints, 1),           // 计数不随缩放
            Stat(KindPolylinePoints, polylinePoints, 1),
            Stat(KindSegmentPx, segments, scale),
            Stat(KindTextPx, texts, scale),
        };

        (double vpMinX, double vpMinY, double vpMaxX, double vpMaxY) = zoomProjection.WorldViewport();
        double visibleCount = 0, vpHatchPts = 0, vpTextItems = 0;
        var selCounts = new List<double>();
        var selPoints = new List<double>();
        var selAreas = new List<double>();
        bool hasViewport = vpMinX <= vpMaxX && vpMinY <= vpMaxY; // 未 Fit → 反相空标记
        if (hasViewport)
        {
            IReadOnlyList<int> visible = index.Query((vpMinX, vpMinY, vpMaxX, vpMaxY), EmptyHidden);
            visibleCount = visible.Count;
            foreach (int i in visible)
            {
                switch (items[i].Kind)
                {
                    case RenderKind.Hatch: vpHatchPts += FinitePointCount(items[i].Points); break;
                    case RenderKind.Text: vpTextItems++; break;
                }
            }
            // 选中候选：与画布命中同口径 —— bbox 扩 pickTolerancePx（世界 = px/scale）的索引候选集。
            double tol = Math.Max(0, options.Interaction.PickTolerancePx) / scale;
            double stepX = (vpMaxX - vpMinX) / ProbesPerAxis, stepY = (vpMaxY - vpMinY) / ProbesPerAxis;
            for (int ry = 0; ry < ProbesPerAxis; ry++)
            {
                double py = vpMinY + (ry + 0.5) * stepY;
                for (int rx = 0; rx < ProbesPerAxis; rx++)
                {
                    double px = vpMinX + (rx + 0.5) * stepX;
                    IReadOnlyList<int> cand = index.Query((px - tol, py - tol, px + tol, py + tol), EmptyHidden);
                    double pts = 0, areaWorld = 0;
                    foreach (int i in cand)
                    {
                        pts += FinitePointCount(items[i].Points);
                        (double minX, double minY, double maxX, double maxY) = index.BoundsOf(i);
                        if (IsFiniteBox(minX, minY, maxX, maxY))
                            areaWorld += (maxX - minX) * (maxY - minY);
                    }
                    selCounts.Add(cand.Count);
                    selPoints.Add(pts);
                    selAreas.Add(areaWorld * scale * scale);
                }
            }
        }
        stats.Add(Single(KindVisibleItems, visibleCount));
        stats.Add(Single(KindVpHatchPoints, vpHatchPts));
        stats.Add(Single(KindVpTextItems, vpTextItems));
        stats.Add(Stat(KindSelCandidates, selCounts, 1));
        stats.Add(Stat(KindSelPoints, selPoints, 1));
        stats.Add(Stat(KindSelAreaPx2, selAreas, 1));
        return stats;
    }

    /// <summary>单值统计行（视口级标量：p10=p50=p90=p95=p99=值，Count=1；无效视口 → 0）。</summary>
    private static CalibrationStat Single(string kind, double value) =>
        new(kind, 1, value, value, value, value, value);

    /// <summary>多样本统计行：过滤非有限、<b>排序一次</b>，五个分位全部从同一排序数组精确插值。</summary>
    private static CalibrationStat Stat(string kind, List<double> worldValues, double factor)
    {
        double[] sorted = worldValues.Select(v => v * factor).Where(double.IsFinite).ToArray();
        Array.Sort(sorted);
        return new CalibrationStat(kind, sorted.Length,
            PercentileSorted(sorted, 0.10), PercentileSorted(sorted, 0.50), PercentileSorted(sorted, 0.90),
            PercentileSorted(sorted, 0.95), PercentileSorted(sorted, 0.99));
    }

    private static bool IsFiniteBox(double minX, double minY, double maxX, double maxY) =>
        double.IsFinite(minX) && double.IsFinite(minY) && double.IsFinite(maxX) && double.IsFinite(maxY);

    private static int FinitePointCount(IReadOnlyList<(double X, double Y)> pts)
    {
        int n = 0;
        foreach ((double x, double y) in pts)
            if (double.IsFinite(x) && double.IsFinite(y)) n++;
        return n;
    }

    /// <summary>Hatch：有限点数 + 跨路径（NaN,NaN 分隔）各 figure 的 |shoelace| 面积和（EvenOdd 挖岛语义下的面积上界，世界单位²）。</summary>
    private static (int Count, double Area) HatchStats(IReadOnlyList<(double X, double Y)> pts)
    {
        int count = 0;
        double total = 0;
        var figure = new List<(double X, double Y)>();
        void Flush()
        {
            total += Math.Abs(Shoelace(figure));
            figure.Clear();
        }
        foreach ((double x, double y) in pts)
        {
            if (double.IsFinite(x) && double.IsFinite(y)) { count++; figure.Add((x, y)); }
            else if (figure.Count > 0) Flush();
        }
        if (figure.Count > 0) Flush();
        return (count, total);
    }

    private static double Shoelace(List<(double X, double Y)> ring)
    {
        if (ring.Count < 3) return 0;
        double sum = 0;
        for (int i = 0; i < ring.Count; i++)
        {
            (double x0, double y0) = ring[i];
            (double x1, double y1) = ring[(i + 1) % ring.Count];
            sum += x0 * y1 - x1 * y0;
        }
        return sum / 2;
    }

    /// <summary>折线（跨 NaN 分隔的每段路径）相邻点弦长中位数（世界单位）；不足一段 → 0。</summary>
    private static double MedianSegmentWorld(IReadOnlyList<(double X, double Y)> pts)
    {
        var lengths = new List<double>();
        for (int i = 1; i < pts.Count; i++)
        {
            (double x0, double y0) = pts[i - 1];
            (double x1, double y1) = pts[i];
            if (!double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1)) continue;
            lengths.Add(MathF.Sqrt((float)((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0))));
        }
        if (lengths.Count == 0) return 0;
        lengths.Sort();
        return lengths[lengths.Count / 2];
    }

    private static double SingleSegmentWorld(IReadOnlyList<(double X, double Y)> pts)
    {
        if (pts.Count < 2) return 0;
        (double x0, double y0) = pts[0];
        (double x1, double y1) = pts[1];
        if (!double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1)) return 0;
        return Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
    }

    public static string Num(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);

    private static void TryDeleteDirectory(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
