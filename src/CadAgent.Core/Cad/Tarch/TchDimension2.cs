// 天正尺寸2量测串提取（TchDimension2）
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch_binary.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
//
// 移植目的：TCH_DIMENSION2 的量测串两代布局——内联代（bit 153/300/366/434/576 固定位场，
// extract_dimension2_run_inline）与 2007+ 尾部流代（漂移锚点的结构窗
// [x,y,z,dir,偏移,BitLong n,n×段]，extract_dimension2_run_stream + 对象比例解析）。
// 结构扫描一律用严格 BitDouble（选择子 11 拒绝），防止错位窗解出幻影零值。

namespace CadAgent.Core.Cad.Tarch;

/// <summary>内联代量测串（对应 Rust TchDimension2Run）。</summary>
public sealed record TchDimension2Run(double[] Anchor, double Direction, double DimlineOffset,
    IReadOnlyList<double> Segments);

/// <summary>对象级图面比例的编码方式（对应 Rust Dimension2ScaleSource）。</summary>
public enum Dimension2ScaleSource
{
    /// <summary>未压缩原始 double（选择子 00）。</summary>
    Raw,

    /// <summary>压缩 1.0（选择子 01）。</summary>
    Compressed,
}

/// <summary>
/// 2007+ 尾部流代量测串（对应 Rust TchDimension2StreamRun）：AnchorBit/EndBit 划定解码
/// 字段序列；DimlineOffsetPaper 是纸面单位的尺寸线偏移字段，乘对象比例得图面单位。
/// ObjectScale 与 ObjectScaleSource 同有或同无。
/// </summary>
public sealed record TchDimension2StreamRun(long AnchorBit, long EndBit, double[] Anchor, double Direction,
    double DimlineOffsetPaper, IReadOnlyList<double> Segments, double? ObjectScale,
    Dimension2ScaleSource? ObjectScaleSource)
{
    /// <summary>
    /// 图面单位尺寸线偏移（对应 Rust dimline_offset）：DimlineOffsetPaper × 对象比例。
    /// 失败原因仅 "object_scale_unresolved"（无对象比例）与 "dimline_offset_out_of_range"
    /// （乘积非有限或 |偏移| ≥ 1e8）。
    /// </summary>
    public (double? Offset, string? Failure) DimlineOffset()
    {
        if (ObjectScale is not double scale)
        {
            return (null, "object_scale_unresolved");
        }
        double offset = DimlineOffsetPaper * scale;
        if (!double.IsFinite(offset) || Math.Abs(offset) >= TchDimension2.CoordMaxAbs)
        {
            return (null, "dimline_offset_out_of_range");
        }
        return (offset, null);
    }
}

/// <summary>为什么没解出量测串（对应 Rust Dimension2StreamFailure）。两例皆无回退读法。</summary>
public enum Dimension2StreamFailure
{
    /// <summary>没有任何位起点满足结构谓词。</summary>
    NotFound,

    /// <summary>有候选但不能唯一确定一个串。</summary>
    Ambiguous,
}

/// <summary>TCH_DIMENSION2 量测串提取（对应 Rust extract_dimension2_run_inline / _stream）。</summary>
public static class TchDimension2
{
    /// <summary>单个尺寸对象最多量测段数（对应 Rust DIMENSION2_MAX_SEGMENTS）。</summary>
    public const int MaxSegments = 64;

    /// <summary>
    /// 原始（选择子 00）锚点坐标/段长的最小幅值（对应 Rust DIMENSION2_RAW_MIN_ABS）：
    /// 规范 BitDouble 写入器总是压缩精确 0.0/1.0，故 raw 零/次正规读值来自错位窗。
    /// </summary>
    public const double RawMinAbs = 1e-6;

    /// <summary>锚点坐标噪声上限（对应 Rust DIMENSION2_COORD_MAX_ABS），与 plausible_horizontal 同量级。</summary>
    public const double CoordMaxAbs = 1e8;

    /// <summary>raw 段长上限（对应 Rust DIMENSION2_SEGMENT_MAX）：坐标门的跨距。</summary>
    public const double SegmentMax = 2.0 * CoordMaxAbs;

    /// <summary>
    /// GB/T 50001 建筑制图比例系列分母（对应 Rust DIMENSION2_STANDARD_SCALES）：
    /// 公开标准而非调参阈值，对象比例仅在精确落系列时接受。
    /// </summary>
    private static readonly double[] StandardScales =
    {
        1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 10.0, 15.0, 20.0, 25.0, 30.0, 40.0, 50.0, 60.0, 80.0, 100.0,
        150.0, 200.0, 250.0, 300.0, 400.0, 500.0, 600.0, 1000.0, 2000.0, 5000.0,
    };

    /// <summary>对象比例场与锚点场间的固定位型（长）：(pattern, bit len)（对应 DIMENSION2_SCALE_SUFFIX_LONG）。</summary>
    private const long ScaleSuffixLongPattern = 0x8024_1501;
    private const int ScaleSuffixLongLen = 32;

    /// <summary>对象比例场与锚点场间的固定位型（短）（对应 DIMENSION2_SCALE_SUFFIX_SHORT）。</summary>
    private const long ScaleSuffixShortPattern = 0x8_0201;
    private const int ScaleSuffixShortLen = 20;

    /// <summary>
    /// 内联代布局提取（对应 Rust extract_dimension2_run_inline）：bit 300 锚点 X、366 锚点 Y、
    /// 434 方向（弧度）、153 尺寸线偏移、576 起连续原始 BitDouble 量测段（止于首个压缩值）。
    /// 段起点在 560..=644 内按最长连续串结构定位（偶位对齐 + 等长归位 576）。
    /// </summary>
    public static TchDimension2Run? ExtractRunInline(byte[] data)
    {
        double? x = new TchBitReader(data, 300).ReadBitDouble();
        double? y = new TchBitReader(data, 366).ReadBitDouble();
        double? direction = new TchBitReader(data, 434).ReadBitDouble();
        double? dimlineOffset = new TchBitReader(data, 153).ReadBitDouble();
        if (x is not double xv || y is not double yv
            || direction is not double dv || dimlineOffset is not double ov)
        {
            return null;
        }
        if (!double.IsFinite(xv) || !double.IsFinite(yv) || !double.IsFinite(dv) || !double.IsFinite(ov))
        {
            return null;
        }
        // 共享水平合理性即整个坐标门：贴原点一米内的图面锚点是合法的，固定位偏移已带
        // 布局证据——再加幅下界会静默丢掉近原点的合法串。
        if (!PlausibleHorizontal(xv) || !PlausibleHorizontal(yv))
        {
            return null;
        }
        if (Math.Abs(dv) > 4.0 * (2.0 * Math.PI))
        {
            return null;
        }

        // 量测串是连续未压缩 BitDouble 序列，止于首个压缩（两位）值。朴素起点是 576，
        // 但前置场在部分亚型压缩到可变宽度，串起点随之小移。起点由结构定位：在窄邻域
        // 扫最长连续串签名（校验过的性质：每段恰好 +66 bit）。
        List<double> ReadRun(long startBit)
        {
            var segments = new List<double>();
            var reader = new TchBitReader(data, startBit);
            while (segments.Count < MaxSegments)
            {
                long start = reader.Position;
                double? valueOpt = reader.ReadBitDouble();
                if (valueOpt is not double value)
                {
                    break;
                }
                // 串止于首个压缩 BitDouble：量测未压缩书写，其后字段压缩。
                if (reader.Position - start != 66)
                {
                    break;
                }
                // 段长按格式构造为正：串沿方向前进，负长会把链折回自身。
                if (!(double.IsFinite(value) && value > 0.1 && value < 100_000.0))
                {
                    break;
                }
                segments.Add(value);
            }
            return segments;
        }

        // 两条结构约束防错位窗取胜：字段边界恒偶位偏移（BitDouble 为 2 或 66 位），
        // 等长候选归位到规范起点 576。
        List<double> segments = new List<double>();
        long segmentsStart = 576;
        for (long startBit = 560; startBit <= 644; startBit += 2)
        {
            List<double> candidate = ReadRun(startBit);
            bool better = candidate.Count > segments.Count
                || (candidate.Count == segments.Count
                    && candidate.Count > 0
                    && Math.Abs(startBit - 576) < Math.Abs(segmentsStart - 576));
            if (better)
            {
                segments = candidate;
                segmentsStart = startBit;
            }
        }
        if (segments.Count == 0)
        {
            return null;
        }
        return new TchDimension2Run(new[] { xv, yv }, dv, ov, segments);
    }

    /// <summary>
    /// 2007+ 尾部流代布局提取（对应 Rust extract_dimension2_run_stream）：字段序
    /// [x, y, z, direction, 尺寸线偏移(纸面), BitLong n, n×段]，锚点位漂移；序列结束于
    /// <paramref name="streamStartBit"/> 之前。结构谓词全部走严格 BitDouble（选择子 11 拒绝）。
    /// 无回退读法。
    /// </summary>
    public static (TchDimension2StreamRun? Run, Dimension2StreamFailure? Failure) ExtractRunStream(byte[] data, long streamStartBit)
    {
        var spans = new List<(long AnchorBit, long EndBit)>();
        long limit = Math.Max(streamStartBit, 0);
        for (long anchorBit = 0; anchorBit < limit; anchorBit++)
        {
            Dimension2StreamFields? fields = ReadDimension2StreamFields(data, anchorBit, null);
            if (fields is not null && fields.EndBit <= streamStartBit)
            {
                spans.Add((anchorBit, fields.EndBit));
            }
        }
        // spans 已按锚点序。
        if (!TrySelectDimension2Span(spans, out (long AnchorBit, long EndBit) span, out Dimension2StreamFailure failure))
        {
            return (null, failure);
        }
        var segments = new List<double>();
        Dimension2StreamFields? chosen = ReadDimension2StreamFields(data, span.AnchorBit, segments);
        if (chosen is null)
        {
            return (null, Dimension2StreamFailure.NotFound);
        }
        (double Value, Dimension2ScaleSource Source)? scale = ResolveDimension2ObjectScale(data, span.AnchorBit);
        double? scaleValue = scale.HasValue ? scale.Value.Value : null;
        Dimension2ScaleSource? scaleSource = scale.HasValue ? scale.Value.Source : null;
        return (new TchDimension2StreamRun(span.AnchorBit, span.EndBit, chosen.Anchor, chosen.Direction,
            chosen.DimlineOffsetPaper, segments, scaleValue, scaleSource), null);
    }

    /// <summary>水平坐标合理带（对应 Rust plausible_horizontal）：有限且 1 < |v| < 1e8。</summary>
    private static bool PlausibleHorizontal(double v)
    {
        return double.IsFinite(v) && Math.Abs(v) > 1.0 && Math.Abs(v) < 1.0e8;
    }

    /// <summary>锚点坐标门（对应 Rust dimension2_stream_coord）：raw 在噪声带内或压缩零；压缩 1.0 永不是坐标。</summary>
    private static double? Dimension2StreamCoord((double Value, byte Selector) p)
    {
        switch (p.Selector)
        {
            case 0:
                double a = Math.Abs(p.Value);
                return double.IsFinite(p.Value) && a >= RawMinAbs && a < CoordMaxAbs ? p.Value : null;
            case 2:
                return p.Value;
            default:
                return null;
        }
    }

    /// <summary>段门（对应 Rust dimension2_stream_segment）：正 raw 长在 (1e-6, 2e8) 或压缩 1.0；压缩零不是量测。</summary>
    private static double? Dimension2StreamSegment((double Value, byte Selector) p)
    {
        switch (p.Selector)
        {
            case 0:
                return double.IsFinite(p.Value) && p.Value >= RawMinAbs && p.Value < SegmentMax ? p.Value : null;
            case 1:
                return p.Value;
            default:
                return null;
        }
    }

    /// <summary>方向门（对应 Rust dimension2_stream_direction）：压缩 0/1，或 raw 有限且 1e-6 ≤ |d| ≤ 8π。</summary>
    private static double? Dimension2StreamDirection((double Value, byte Selector) p)
    {
        switch (p.Selector)
        {
            case 0:
                double a = Math.Abs(p.Value);
                return double.IsFinite(p.Value) && a >= RawMinAbs && a <= 4.0 * (2.0 * Math.PI) ? p.Value : null;
            case 1:
            case 2:
                return p.Value;
            default:
                return null;
        }
    }

    /// <summary>结构窗的非段字段（对应 Rust Dimension2StreamFields）。</summary>
    private sealed record Dimension2StreamFields(double[] Anchor, double Direction, double DimlineOffsetPaper, long EndBit);

    /// <summary>
    /// 在 anchor_bit 评估结构谓词（对应 Rust read_dimension2_stream_fields）。仅当给出
    /// sink 时才把段推进列表，逐位扫描不分配。
    /// </summary>
    private static Dimension2StreamFields? ReadDimension2StreamFields(byte[] data, long anchorBit, List<double>? segments)
    {
        var reader = new TchBitReader(data, anchorBit);
        (double Value, byte Selector)? xr = reader.ReadBitDoubleStrict();
        if (xr is null)
        {
            return null;
        }
        double? x = Dimension2StreamCoord(xr.Value);
        if (x is not double xv)
        {
            return null;
        }
        (double Value, byte Selector)? yr = reader.ReadBitDoubleStrict();
        if (yr is null)
        {
            return null;
        }
        double? y = Dimension2StreamCoord(yr.Value);
        if (y is not double yv)
        {
            return null;
        }
        (double Value, byte Selector)? zr = reader.ReadBitDoubleStrict();
        if (zr is null || zr.Value.Selector != 2)
        {
            return null; // z：仅压缩零（raw 零是错位读）
        }
        (double Value, byte Selector)? dr = reader.ReadBitDoubleStrict();
        if (dr is null)
        {
            return null;
        }
        double? direction = Dimension2StreamDirection(dr.Value);
        if (direction is not double dv)
        {
            return null;
        }
        (double Value, byte Selector)? offsetRaw = reader.ReadBitDoubleStrict();
        if (offsetRaw is null)
        {
            return null;
        }
        double offsetPaper = offsetRaw.Value.Value;
        if (!double.IsFinite(offsetPaper) || Math.Abs(offsetPaper) >= CoordMaxAbs)
        {
            return null;
        }
        long? count = reader.ReadBitLong();
        if (count is null || count.Value < 1 || count.Value > MaxSegments)
        {
            return null;
        }
        for (long i = 0; i < count.Value; i++)
        {
            (double Value, byte Selector)? sr = reader.ReadBitDoubleStrict();
            if (sr is null)
            {
                return null;
            }
            double? segment = Dimension2StreamSegment(sr.Value);
            if (segment is not double seg)
            {
                return null;
            }
            segments?.Add(seg);
        }
        return new Dimension2StreamFields(new[] { xv, yv }, dv, offsetPaper, reader.Position);
    }

    /// <summary>
    /// 解析锚点场之前的对象级图面比例（对应 Rust resolve_dimension2_object_scale）：
    /// 比例场止于两个观测固定位型之一；未压缩读（系列成员 raw double）与压缩读（末两位 01
    /// = 1.0）恰有一个成立才解析，两者同真/同假皆 None。
    /// </summary>
    private static (double Value, Dimension2ScaleSource Source)? ResolveDimension2ObjectScale(byte[] data, long anchorBit)
    {
        long? fieldEnd = null;
        foreach ((long pattern, int len) in new[] { (ScaleSuffixLongPattern, ScaleSuffixLongLen), (ScaleSuffixShortPattern, ScaleSuffixShortLen) })
        {
            ulong? bits = new TchBitReader(data, anchorBit - len).ReadBits(len);
            if (bits is not null && bits.Value == (ulong)pattern)
            {
                fieldEnd = anchorBit - len;
                break;
            }
        }
        if (fieldEnd is null)
        {
            return null;
        }
        long fe = fieldEnd.Value;
        (double Value, Dimension2ScaleSource Source)? uncompressed = null;
        ulong? selRaw = new TchBitReader(data, fe - 66).ReadBits(2);
        if (selRaw is not null && selRaw.Value == 0)
        {
            double? raw = new TchBitReader(data, fe - 64).ReadRawDouble();
            if (raw is double v && double.IsFinite(v) && StandardScales.Any(s => Math.Abs(v - s) < 1e-9))
            {
                uncompressed = (v, Dimension2ScaleSource.Raw);
            }
        }
        (double Value, Dimension2ScaleSource Source)? compressed = null;
        ulong? selCompressed = new TchBitReader(data, fe - 2).ReadBits(2);
        if (selCompressed is not null && selCompressed.Value == 1)
        {
            compressed = (1.0, Dimension2ScaleSource.Compressed);
        }
        if (uncompressed is not null && compressed is null)
        {
            return uncompressed;
        }
        if (uncompressed is null && compressed is not null)
        {
            return compressed;
        }
        return null;
    }

    /// <summary>
    /// 在按锚点序给出的候选跨度 [anchor,end) 中选定真串（对应 Rust select_dimension2_span）：
    /// 跨度按锚点序聚成重叠簇（锚点位小于簇最大 end 即并入），簇内严格最大 end 者是串；
    /// 无候选 NotFound，两簇及以上或最大 end 并列 Ambiguous。
    /// </summary>
    private static bool TrySelectDimension2Span(IReadOnlyList<(long AnchorBit, long EndBit)> spans,
        out (long AnchorBit, long EndBit) span, out Dimension2StreamFailure failure)
    {
        span = default;
        if (spans.Count == 0)
        {
            failure = Dimension2StreamFailure.NotFound;
            return false;
        }
        long clusterEnd = spans[0].EndBit;
        for (int i = 1; i < spans.Count; i++)
        {
            if (spans[i].AnchorBit >= clusterEnd)
            {
                failure = Dimension2StreamFailure.Ambiguous;
                return false;
            }
            clusterEnd = Math.Max(clusterEnd, spans[i].EndBit);
        }
        int widestIndex = -1;
        int widestCount = 0;
        for (int i = 0; i < spans.Count; i++)
        {
            if (spans[i].EndBit == clusterEnd)
            {
                if (widestIndex < 0)
                {
                    widestIndex = i;
                }
                widestCount++;
            }
        }
        if (widestIndex < 0)
        {
            failure = Dimension2StreamFailure.NotFound;
            return false;
        }
        if (widestCount > 1)
        {
            failure = Dimension2StreamFailure.Ambiguous;
            return false;
        }
        span = spans[widestIndex];
        failure = default;
        return true;
    }
}
