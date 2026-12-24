// 尺度自适应容差体系（ScaleContext）——移植自 maiyulao-cad v11.7.0（MIT）
// rust/crates/cad-kernel/src/scale_context.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
//
// 移植目的：替换 CollectGeometry 等处写死的 1e-6/1e-9 绝对容差（零长段 1e-9 < 量化噪声的
// 根因）。所有 Class (b)（CAD 空间距离/重合/吸附）阈值从图幅对角线与中位文字高推导，
// 微米图到 GIS 坐标（1e-4..1e8）线性同变。

namespace CadAgent.Core.Cad;

/// <summary>CAD 图纸空间长度（原始绘图单位：mm/m/in/km 均可能）。</summary>
public readonly record struct CadUnits(double Value)
{
    public CadUnits Abs() => new(Math.Abs(Value));
    public CadUnits Scale(double factor) => new(Value * factor);
    public CadUnits MaxWith(CadUnits other) => new(Math.Max(Value, other.Value));
}

/// <summary>物理毫米长度，防止与 CAD 单位混用。</summary>
public readonly record struct PhysicalMm(double Value);

/// <summary>
/// 图幅与单位上下文，集中派生全部尺度自适应容差（原 #43 容差策略）。
/// 不变量：geom_eps ≤ coincident_tol ≤ collinear_tol ≤ snap_tol；
/// 一切阈值对坐标缩放线性同变（不允许绝对 CAD 单位地板）。
/// </summary>
public sealed class ScaleContext
{
    // Rust f64::MIN_POSITIVE = 最小正规格化数（注意不是 C# double.Epsilon 的次规格化下溢值）
    private const double MinPositiveNormal = 2.2250738585072014E-308;
    private const double Floor = MinPositiveNormal * 1e16;

    public double SheetW { get; }
    public double SheetH { get; }
    public double SheetDiag { get; }
    public double MedianTextH { get; }
    public short InsunitsCode { get; }
    public double? InsunitsToMm { get; }

    public ScaleContext(
        double spanW,
        double spanH,
        IReadOnlyList<double> textHeights,
        short insunitsCode,
        double? insunitsToMm)
    {
        double w = Math.Max(Math.Abs(spanW), Floor);
        double h = Math.Max(Math.Abs(spanH), Floor);
        double diag = Math.Max(Math.Sqrt(w * w + h * h), Floor);
        double maxReasonableTh = Math.Max(diag * 2.0, 1e7);

        var hs = new List<double>();
        foreach (double v in textHeights)
            if (double.IsFinite(v) && v > Floor && v <= maxReasonableTh)
                hs.Add(v);

        double medianTextH;
        if (hs.Count > 0)
        {
            hs.Sort();
            medianTextH = hs[hs.Count / 2];
        }
        else if (double.IsFinite(diag) && diag > Floor)
        {
            medianTextH = Math.Max(diag * 0.004, Floor);
        }
        else
        {
            medianTextH = insunitsToMm is { } s && s != 0 ? 3.5 / s : 1e-3;
        }

        SheetW = w;
        SheetH = h;
        SheetDiag = diag;
        MedianTextH = medianTextH;
        InsunitsCode = insunitsCode;
        InsunitsToMm = insunitsToMm;
    }

    public static ScaleContext FromSpanAndTextH(double spanW, double spanH, double medianTextH)
        => double.IsFinite(medianTextH) && medianTextH > 0
            ? new ScaleContext(spanW, spanH, new[] { medianTextH }, 0, null)
            : new ScaleContext(spanW, spanH, Array.Empty<double>(), 0, null);

    /// <summary>正齐次特征尺度（max(中位文字高, 图幅对角线×1e-3, 单位当量×1e-3)）。</summary>
    public double CharacteristicScale()
    {
        double byUnit = InsunitsToMm is { } f && double.IsFinite(f) && f > Floor ? 1.0 / f : 0.0;
        return Math.Max(Math.Max(Math.Max(MedianTextH, SheetDiag * 1e-3), byUnit * 1e-3), Floor);
    }

    /// <summary>退化几何下限：最小非零段长/圆弧半径/箭杆长。</summary>
    public double GeomEps()
        => Math.Max(Math.Max(Math.Max(MedianTextH * 1e-6, SheetDiag * 1e-8),
            64.0 * double.Epsilon * SheetDiag), Floor);

    /// <summary>顶点重合/去重/距离决胜容差。</summary>
    public double CoincidentTol()
        => Math.Max(Math.Max(MedianTextH * 1e-4, SheetDiag * 1e-7), GeomEps());

    /// <summary>共线/垂距/bbox 包含边距容差。</summary>
    public double CollinearTol()
        => Math.Max(Math.Max(MedianTextH * 1e-3, SheetDiag * 1e-6), CoincidentTol());

    /// <summary>端点接头/锚点吸附半径。</summary>
    public double SnapTol()
    {
        double lo = CollinearTol();
        double hi = Math.Max(Math.Max(MedianTextH * 0.6, SheetDiag * 2.5e-3), lo);
        return Math.Clamp(Math.Max(SheetDiag * 2.5e-4, MedianTextH * 0.05), lo, hi);
    }

    /// <summary>毫米容差 → CAD 单位（需已验证单位系数）。</summary>
    public CadUnits? MmToCad(PhysicalMm mm)
        => InsunitsToMm is { } f && double.IsFinite(f) && f > 1e-12 ? new CadUnits(mm.Value / f) : null;

    /// <summary>CAD 长度 → 物理毫米（需已验证单位系数）。</summary>
    public PhysicalMm? CadToMm(CadUnits cad)
        => InsunitsToMm is { } f && double.IsFinite(f) && f > 1e-12 ? new PhysicalMm(cad.Value * f) : null;

    /// <summary>单位已知走毫米换算，否则退回 sheet_diag × diag_frac。</summary>
    public CadUnits MmOrRelDiag(PhysicalMm mm, double diagFrac)
        => MmToCad(mm) ?? new CadUnits(Math.Max(SheetDiag * diagFrac, 1e-12));

    /// <summary>12 位有效数字舍入（尺度不变，米/公里图上不毁亚厘米值）。</summary>
    public static double RoundSig12(double v)
    {
        if (!double.IsFinite(v) || v == 0.0) return 0.0;
        double mag = Math.Floor(Math.Log10(Math.Abs(v)));
        double scale = Math.Pow(10.0, 11.0 - mag);
        // 对齐上游 round_sig12 的 `.round()`（half away from zero），非 C# 默认 banker's 舍入
        return double.IsFinite(scale) && scale > 0
            ? Math.Round(v * scale, MidpointRounding.AwayFromZero) / scale
            : v;
    }

    /// <summary>相似对齐的近恒等平移阈值（严格绑 unchanged_tol，不绑 diff 搜索半径）。</summary>
    public CadUnits NearIdentityTransTol(double unchangedTol)
        => new(Math.Max(Math.Max(SheetDiag * 1e-6, unchangedTol * 0.25), 1e-12));

    /// <summary>文字去重网格边长。</summary>
    public CadUnits TextDedupGrid()
        => new(Math.Max(MedianTextH * 0.25, 1e-12));

    /// <summary>文字行聚类纵向容差。</summary>
    public CadUnits TextRowYTol()
        => new(Math.Max(MedianTextH * 0.6, 1e-12));

    /// <summary>表格单元格边界内边距。</summary>
    public CadUnits TableCellPad(double cellMinDim)
        => new(Math.Max(Math.Max(cellMinDim * 0.04, MedianTextH * 0.1), 1e-12));

    /// <summary>WIPEOUT 遮挡边距。</summary>
    public CadUnits WipeoutPad()
        => new(Math.Max(Math.Max(MedianTextH * 0.05, SheetDiag * 1e-5), 1e-12));

    /// <summary>恢复的代理/注释文字高上限。</summary>
    public CadUnits ProxyTextHeightCap()
        => new(Math.Max(Math.Max(SheetDiag * 0.08, MedianTextH * 10.0), 1e-12));

    public double LeaderTextMaxDist()
        => Math.Max(Math.Max(MedianTextH * 8.0, SheetDiag * 0.03), 1e-9);

    public double LeaderGeomMaxDist()
        => Math.Max(Math.Max(MedianTextH * 25.0, SheetDiag * 0.08), 1e-9);

    public double DefaultDiffTol()
        => Math.Max(Math.Max(SheetDiag * 0.002, MedianTextH * 0.5), 1e-9);

    public double DefaultGapTol()
    {
        double hi = Math.Max(MedianTextH * 0.25, 1e-9);
        return Math.Clamp(SheetDiag * 2e-4, 1e-9, hi);
    }

    public double MinAreaEps()
        => Math.Max(Math.Pow(SheetDiag * 1e-4, 2), 1e-16);

    public double TextSearchRadius()
        => Math.Max(Math.Max(MedianTextH * 20.0, SheetDiag * 0.06), 1e-9);

    /// <summary>局部相对容差 span × frac，仅在机器舍入噪声处设地板（span × 16ε）。</summary>
    public static double RelativeSpanEps(double span, double frac)
    {
        double s = Math.Abs(span);
        if (!double.IsFinite(s) || s == 0.0) return double.Epsilon * 16.0;
        return Math.Max(s * frac, s * double.Epsilon * 16.0);
    }

    /// <summary>有限 2D 点列的跨度 max(宽, 高)。</summary>
    public static double PointsSpan(IReadOnlyList<(double X, double Y)> pts)
    {
        double x0 = double.PositiveInfinity, y0 = double.PositiveInfinity;
        double x1 = double.NegativeInfinity, y1 = double.NegativeInfinity;
        foreach (var (x, y) in pts)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y)) continue;
            x0 = Math.Min(x0, x);
            y0 = Math.Min(y0, y);
            x1 = Math.Max(x1, x);
            y1 = Math.Max(y1, y);
        }
        return x0 <= x1 && y0 <= y1 ? Math.Max(x1 - x0, y1 - y0) : 0.0;
    }

    /// <summary>
    /// point_in_polygon 的尺度相对边界容差：span × 1e-5 且封顶 1e-6
    /// （巨大边保留局部精度，微图按比例放大）。
    /// </summary>
    public static double PolygonBoundaryEps(IReadOnlyList<(double X, double Y)> poly)
    {
        const double displayBoundaryCap = 1e-6;
        double s = PointsSpan(poly);
        if (!double.IsFinite(s) || s <= 0.0) return double.Epsilon * 16.0;
        return Math.Max(Math.Min(s * 1e-5, displayBoundaryCap), MinPositiveNormal);
    }

    /// <summary>环闭合/重复闭合顶点容差（span × 1e-9）。</summary>
    public static double RingCloseEps(IReadOnlyList<(double X, double Y)> pts)
        => RelativeSpanEps(PointsSpan(pts), 1e-9);

    /// <summary>坐标相等容差（max(|a|,|b|) × 1e-9）。</summary>
    public static double CoordEqEps(double a, double b)
    {
        double mag = Math.Max(Math.Abs(a), Math.Abs(b));
        if (!double.IsFinite(mag) || mag == 0.0) return double.Epsilon * 16.0;
        return Math.Max(mag * 1e-9, mag * double.Epsilon * 16.0);
    }

    /// <summary>连通分量空间划分的 bbox 外扩边距（相对尺度）。</summary>
    public static double BboxPadRel((double X0, double Y0, double X1, double Y1) b, double padRel)
    {
        double diag = Math.Sqrt((b.X1 - b.X0) * (b.X1 - b.X0) + (b.Y1 - b.Y0) * (b.Y1 - b.Y0));
        double coordMag = Math.Max(Math.Max(Math.Abs(b.X0), Math.Abs(b.Y0)),
            Math.Max(Math.Abs(b.X1), Math.Abs(b.Y1)));
        double floor = Math.Max(Math.Max(coordMag, diag) * double.Epsilon * 16.0, MinPositiveNormal);
        return padRel <= 0 ? floor : Math.Max(diag * padRel, floor);
    }

    /// <summary>最小非退化面积阈值（按实体 bbox 面积缩放）。</summary>
    public static double AreaZeroEps((double X0, double Y0, double X1, double Y1) bbox)
    {
        double w = Math.Abs(bbox.X1 - bbox.X0);
        double h = Math.Abs(bbox.Y1 - bbox.Y0);
        double boxArea = w * h;
        return double.IsFinite(boxArea) && boxArea > 0
            ? Math.Max(boxArea * 1e-12, MinPositiveNormal)
            : MinPositiveNormal;
    }

    /// <summary>最小非退化段长（按端点坐标量级缩放）。</summary>
    public static double SegmentZeroEps((double X, double Y) p0, (double X, double Y) p1)
    {
        double mag = Math.Max(Math.Max(Math.Abs(p0.X), Math.Abs(p0.Y)),
            Math.Max(Math.Abs(p1.X), Math.Abs(p1.Y)));
        return double.IsFinite(mag) && mag > 0
            ? Math.Max(mag * 1e-12, MinPositiveNormal)
            : MinPositiveNormal;
    }
}
