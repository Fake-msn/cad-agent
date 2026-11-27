using System.Globalization;
using CadAgent.Data;
using CadAgent.View.Rendering;

namespace CadAgent.PerfBaseline;

/// <summary>
/// 单统计量分布摘要（spec §4）：Kind=统计名（MinExtentPx/Hatch/HatchPoints/PolylinePoints/
/// SegmentPx/TextSizePx），Count=样本数，P50/P90/P99=分位（无样本 → NaN）。
/// </summary>
internal sealed record CalibrationStat(string Kind, int Count, double P50, double P90, double P99);

/// <summary>单图校准报告：fit/2×/8× 三档分布 + 基于 atFit 的建议 options（只建议，不应用）。</summary>
internal sealed record CalibrationReport(string Drawing, string Discipline,
    IReadOnlyList<CalibrationStat> AtFit, IReadOnlyList<CalibrationStat> AtZoom2, IReadOnlyList<CalibrationStat> AtZoom8,
    RenderOptions Suggested);

/// <summary>
/// 阈值分布校准（项3泛化 Task 4，spec §4 硬规则：<b>只建议、绝不自动修改默认值</b>）。
/// 对每图在 fit/1600×1000 视口（与基线口径同尺寸）及其 2×/8× 缩放下采集投影分布：
/// 屏幕包围盒最长边（kind <c>MinExtentPx</c>，喂 TinyExtentPx）、Hatch 投影面积 px²
/// （<c>Hatch</c>，喂 HatchMinAreaPx2）、Hatch/Polyline 有限点数（<c>HatchPoints</c>/
/// <c>PolylinePoints</c>，喂 HatchMaxPoints）、折线段长中位数 px（<c>SegmentPx</c>，喂
/// SimplifyStepPx）、文字长×字高 px（<c>TextSizePx</c>，仅报告）。
/// 缩放只改 Scale（保持原点/偏移，纯分布用途）：长度类统计与 Scale 成比例、面积与 Scale²
/// 成比例，故世界量一次采集、逐档乘系数。<see cref="Suggest"/> 由 atFit 的
/// p50/p90/p99 报告分位在锚点间线性插值（0.95 于 p90..p99 段、0.10 自 p50 沿 p50..p90
/// 斜率外推并取非负）推出建议，全部夹取到 spec §4 有界区间，其余字段保持 current；
/// 返回新记录，绝不修改入参。
/// </summary>
internal static class Calibration
{
    /// <summary>分布采集视口（与基线 headless 帧口径一致）。</summary>
    public const int ViewportWidth = 1600;
    public const int ViewportHeight = 1000;

    // 统计 kind 名（报告与建议共用）。
    public const string KindExtent = "MinExtentPx";
    public const string KindHatchArea = "Hatch";
    public const string KindHatchPoints = "HatchPoints";
    public const string KindPolylinePoints = "PolylinePoints";
    public const string KindSegmentPx = "SegmentPx";
    public const string KindTextPx = "TextSizePx";

    /// <summary>报告固定统计序。</summary>
    public static readonly string[] StatKinds =
        { KindExtent, KindHatchArea, KindHatchPoints, KindPolylinePoints, KindSegmentPx, KindTextPx };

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
                extents, hatchAreas, hatchPoints, polylinePoints, segments, texts, fit.Scale * zoom);

            return new CalibrationReport(
                Path.GetFileName(source), discipline,
                StatsAt(1), StatsAt(2), StatsAt(8),
                Suggest(StatsAt(1), options));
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
    public static double Percentile(IReadOnlyList<double> sorted, double p)
    {
        double[] values = sorted.Where(double.IsFinite).ToArray();
        if (values.Length == 0) return double.NaN;
        Array.Sort(values);
        double pp = Math.Clamp(p, 0, 1);
        double idx = pp * (values.Length - 1);
        int lo = (int)Math.Floor(idx);
        int hi = Math.Min(lo + 1, values.Length - 1);
        return values[lo] + (values[hi] - values[lo]) * (idx - lo);
    }

    /// <summary>
    /// 由 atFit 统计推出建议（spec §4 夹取区间）：
    /// HatchMaxPoints=clamp(p95(HatchPoints)→[100,20000])、HatchMinAreaPx2=clamp(p10(Hatch)→[0.5,64])、
    /// TinyExtentPx=clamp(p10(MinExtentPx)→[0.25,2])、SimplifyStepPx=clamp(p10(SegmentPx)→[0.25,2])（无数据保持默认）；
    /// 其余字段与 Interactive 档保持 current。返回新记录，绝不修改入参；统计缺失/NaN → 该字段保持 current。
    /// </summary>
    public static RenderOptions Suggest(IReadOnlyList<CalibrationStat> atFit, RenderOptions current) =>
        SuggestCore(atFit, current, null);

    /// <summary>建议逐项理由（统计名/分位/夹取区间/raw 值），与 <see cref="Suggest"/> 同源计算；无建议 → 空。</summary>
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

        if (Quantile(Find(atFit, KindHatchPoints), 0.95) is double hp)
        {
            double clamped = Math.Clamp(hp, 100, 20000);
            maxPoints = (int)Math.Round(clamped, MidpointRounding.AwayFromZero);
            Add(rationale, ref changed, $"quality.refined.hatchMaxPoints: raw p95({KindHatchPoints})={Num(hp)} " +
                $"(interpolated from reported p90/p99), clamp [100,20000] -> {maxPoints}, current {r.HatchMaxPoints}");
        }
        if (Quantile(Find(atFit, KindHatchArea), 0.10) is double ha)
        {
            minArea = Math.Clamp(ha, 0.5, 64);
            Add(rationale, ref changed, $"quality.refined.hatchMinAreaPx2: raw p10({KindHatchArea})={Num(ha)}, " +
                $"clamp [0.5,64] -> {Num(minArea)}, current {Num(r.HatchMinAreaPx2)}");
        }
        if (Quantile(Find(atFit, KindExtent), 0.10) is double te)
        {
            tiny = Math.Clamp(te, 0.25, 2);
            Add(rationale, ref changed, $"quality.refined.tinyExtentPx: raw p10({KindExtent})={Num(te)}, " +
                $"clamp [0.25,2] -> {Num(tiny)}, current {Num(r.TinyExtentPx)}");
        }
        if (Quantile(Find(atFit, KindSegmentPx), 0.10) is double sp)
        {
            step = Math.Clamp(sp, 0.25, 2);
            Add(rationale, ref changed, $"quality.refined.simplifyStepPx: raw p10({KindSegmentPx})={Num(sp)}, " +
                $"clamp [0.25,2] -> {Num(step)}, current {Num(r.SimplifyStepPx)}");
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

    private static void Add(List<string>? rationale, ref bool changed, string line)
    {
        changed = true;
        rationale?.Add(line);
    }

    private static CalibrationStat? Find(IReadOnlyList<CalibrationStat> stats, string kind) =>
        stats.FirstOrDefault(s => s.Kind == kind);

    /// <summary>
    /// 由报告分位锚点 (0.5,p50)(0.9,p90)(0.99,p99) 分段线性求任意分位：
    /// p≤0.5 沿 p50→p90 斜率外推（下限取 0，阈值非负）；p&gt;0.99 取 p99。
    /// 统计缺失/样本数 0/p50 NaN → null（保持 current）；±Inf 由调用方夹取吸收。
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

    private static IReadOnlyList<CalibrationStat> BuildStats(
        List<double> extents, List<double> hatchAreas, List<double> hatchPoints,
        List<double> polylinePoints, List<double> segments, List<double> texts, double scale) => new[]
    {
        Stat(KindExtent, extents, scale),
        Stat(KindHatchArea, hatchAreas, scale * scale), // px²
        Stat(KindHatchPoints, hatchPoints, 1),           // 计数不随缩放
        Stat(KindPolylinePoints, polylinePoints, 1),
        Stat(KindSegmentPx, segments, scale),
        Stat(KindTextPx, texts, scale),
    };

    private static CalibrationStat Stat(string kind, List<double> worldValues, double factor)
    {
        double[] scaled = worldValues.Select(v => v * factor).ToArray();
        return new CalibrationStat(kind, scaled.Length,
            Percentile(scaled, 0.5), Percentile(scaled, 0.9), Percentile(scaled, 0.99));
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
