// 天正组装层（TarchAssembler：类判别 / label 拼装 / fields 级解码编排）
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
//
// 移植目的：在解码层（TchBinary*）之上组装 TarchDecodedRecord——classify_tarch_class（含
// R-4 SPACE/ROOM→Space 扩展）、is_tarch_class_name、has_bounded_ascii_marker/
// scan_tarch_header_markers（前字边界防误报）、normalize_tarch_label_text（上标记法）、
// choose_binary_label、binary_points、multileader_leader_is_anchored、
// read_bit_double_at/find_annotation_scale/decode_text_height、dimension2_stream_entity
// 与 decode_binary_tarch_fields（代际路由 + label/字高/点/折线/量测组装全链）。

using System.Globalization;
using System.Text;

namespace CadAgent.Core.Cad.Tarch;

/// <summary>天正实体族（R-4 定序契约）。</summary>
public enum TarchEntityKind
{
    Axis,
    Wall,
    Opening,
    Column,
    Elevation,
    Text,
    Pipe,
    PipeFitting,
    Equipment,
    Dimension,
    Symbol,
    Other,
    Space,
}

/// <summary>组装层产物（R-3 契约）：解码证据 + 分类 + label 的持久化记录。</summary>
/// <param name="Handle">对象句柄（调用方给出的十六进制原文）。</param>
/// <param name="DxfClass">DXF 类名原文（合类后 DOOR/WINDOW 之分在此保留）。</param>
/// <param name="Kind">类判别结果。</param>
/// <param name="Layer">图层名（拿不到为 null）。</param>
/// <param name="Label">拼装后的标注（MULTILEADER 多行 join "\n"，上标记法归一）。</param>
/// <param name="TextItems">正文条目（内联代 DIMENSION2 为空，见 Rust text_items 字段）。</param>
/// <param name="Properties">稀疏属性表（管线外径/壁厚对入 PIPE_OUTER_DN/PIPE_THICK）。</param>
/// <param name="PointTriples">位置三元组（解码层扫描证据，TchBinaryPayload 同名字段透传）。</param>
/// <param name="Generation">代际："inline"（内联单字节）| "stream"（2007+ 尾部流）| "none"（两代判别皆假）。</param>
/// <param name="RawBytesLen">原始负载字节数。</param>
/// <param name="Warnings">上游告警字面量（experimental_heuristic 及量测串失败原因，逐字映射）。</param>
/// <param name="DimensionRun">TCH_DIMENSION2 量测串视图（R-5：TCH_DIMENSION2 记录恒非 null，非该族记录为 null）。</param>
public sealed record TarchDecodedRecord(
    string Handle,
    string DxfClass,
    TarchEntityKind Kind,
    string? Layer,
    string? Label,
    IReadOnlyList<string> TextItems,
    IReadOnlyDictionary<string, string?> Properties,
    IReadOnlyList<TchPointTriple> PointTriples,
    string Generation,
    int RawBytesLen,
    IReadOnlyList<string> Warnings,
    TchDimensionRunView? DimensionRun = null,
    string? Space = null);

/// <summary>
/// fields 级解码产物（对应 Rust TarchDecodedEntity 的移植子集）：decode_binary_tarch_fields
/// 的完整几何/量测输出。R-3 记录只承载其可投影部分，几何/量测字段由本类型如实保留供单测与
/// 后续任务按需消费。
/// </summary>
internal sealed class TarchDecodedFields
{
    public TarchEntityKind Kind { get; init; }

    public string DecodedFrom { get; set; } = "";

    public bool ExperimentalHeuristic { get; set; }

    public (double X, double Y)? Start { get; set; }

    public (double X, double Y)? End { get; set; }

    public (double X, double Y)? Center { get; set; }

    public double? Height { get; set; }

    public string? Label { get; set; }

    public IReadOnlyDictionary<string, string?> Properties { get; set; }
        = new SortedDictionary<string, string?>(StringComparer.Ordinal);

    public IReadOnlyList<string> TextItems { get; set; } = Array.Empty<string>();

    /// <summary>有序折线顶点（管线/柱轮廓/引线）。</summary>
    public IReadOnlyList<(double X, double Y)> Points { get; set; } = Array.Empty<(double, double)>();

    /// <summary>负载扫描出的位置三元组（供 TarchDecodedRecord.PointTriples 投影）。</summary>
    public IReadOnlyList<TchPointTriple> PointTriples { get; set; } = Array.Empty<TchPointTriple>();

    public string Generation { get; set; } = "none";

    public double? DirectionRad { get; set; }

    public double? DimlineOffset { get; set; }

    public IReadOnlyList<double> Measurements { get; set; } = Array.Empty<double>();

    public IReadOnlyList<string> MeasurementLabels { get; set; } = Array.Empty<string>();

    public double? ObjectScale { get; set; }

    public Dimension2ScaleSource? ObjectScaleSource { get; set; }

    public string? DimlineOffsetUnavailableReason { get; set; }

    public string? DimensionRunUnavailableReason { get; set; }

    /// <summary>TCH_DIMENSION2 量测串记录层投影（R-5；其余族为 null）。</summary>
    public TchDimensionRunView? DimensionRun { get; set; }
}

/// <summary>天正组装层（对应 tarch.rs 分类/label/fields 解码编排）。</summary>
public static class TarchAssembler
{
    /// <summary>引线落点容差（字高倍数；对应 Rust LEADER_LANDING_TEXT_HEIGHTS）。</summary>
    private const double LeaderLandingTextHeights = 1.0;

    /// <summary>引线可达半径（字高倍数；对应 Rust LEADER_REACH_TEXT_HEIGHTS）。</summary>
    private const double LeaderReachTextHeights = 100.0;

    /// <summary>TCH_DIMENSION2 标注纸面字高 mm（对应 Rust DIMENSION2_LABEL_PAPER_HEIGHT_MM）。</summary>
    private const double Dim2LabelPaperHeightMm = 3.0;

    /// <summary>标注比例常见系列（对应 Rust find_annotation_scale COMMON_SCALES）。</summary>
    private static readonly double[] CommonScales =
    {
        5.0, 10.0, 20.0, 25.0, 50.0, 100.0, 200.0, 250.0, 500.0, 1000.0,
    };

    /// <summary>管线外径标准系列（镀锌+无缝钢管，mm；对应 Rust STANDARD_OUTER）。</summary>
    private static readonly double[] StandardOuter =
    {
        21.3, 26.9, 33.7, 42.4, 48.3, 60.3, 76.1, 88.9, 114.3, 139.7, 168.3,
        108.0, 133.0, 159.0, 219.0, 273.0, 325.0, 377.0, 426.0, 480.0, 530.0, 630.0,
    };

    // ------------------------------------------------------------------
    // 公共契约面
    // ------------------------------------------------------------------

    /// <summary>
    /// 类名是否属天正（对应 Rust is_tarch_class_name / cad_enablers）：TCH_/TDb/TARCH 前缀，
    /// 或包含 TARCH/TIANZHENG。
    /// </summary>
    public static bool IsTarchClassName(string name)
    {
        string up = name.Trim().ToUpperInvariant();
        return up.StartsWith("TCH_", StringComparison.Ordinal)
            || up.StartsWith("TDB", StringComparison.Ordinal)
            || up.StartsWith("TARCH", StringComparison.Ordinal)
            || up.Contains("TARCH", StringComparison.Ordinal)
            || up.Contains("TIANZHENG", StringComparison.Ordinal);
    }

    /// <summary>
    /// 天正类名 → 实体族（对应 Rust classify_tarch_class 121-155，加 R-4 扩展
    /// TCH_SPACE/TCH_ROOM→Space）。非天正名返回 null；未匹配天正名返回 Other（原文在 DxfClass）。
    /// </summary>
    public static TarchEntityKind? ClassifyTarchClass(string name)
    {
        if (!IsTarchClassName(name))
        {
            return null;
        }
        string up = name.Trim().ToUpperInvariant();
        if (up.Contains("AXIS") || up.Contains("GRID"))
        {
            return TarchEntityKind.Axis;
        }
        if (up.Contains("WALL"))
        {
            return TarchEntityKind.Wall;
        }
        if (up.Contains("OPENING") || up.Contains("DOOR") || up.Contains("WINDOW"))
        {
            return TarchEntityKind.Opening;
        }
        if (up.Contains("COL"))
        {
            return TarchEntityKind.Column;
        }
        if (up.Contains("ELEV") || up.Contains("LEVEL"))
        {
            return TarchEntityKind.Elevation;
        }
        if (up.Contains("PIPEFITTING") || up.Contains("PIPEVALVE"))
        {
            return TarchEntityKind.PipeFitting;
        }
        if (up.Contains("PIPE"))
        {
            return TarchEntityKind.Pipe;
        }
        if (up.Contains("EQUIPMENT"))
        {
            return TarchEntityKind.Equipment;
        }
        if (up.Contains("TEXT") || up.Contains("DRAWINGNAME") || up.Contains("MULTILEADER"))
        {
            return TarchEntityKind.Text;
        }
        if (up.Contains("DIMENSION") || up.Contains("COORD"))
        {
            return TarchEntityKind.Dimension;
        }
        if (up.Contains("NORTHTHUMB") || up.Contains("DRAWINGINDEX")
            || up.Contains("INDEXPOINTER") || up.Contains("ARROW"))
        {
            return TarchEntityKind.Symbol;
        }

        // R-4 扩展：TCH_SPACE/TCH_ROOM→Space（上游 classify 会落 Other）。置于全部上游
        // 规则之后，凡上游有命中的名字映射不变。
        if (up.Contains("SPACE") || up.Contains("ROOM"))
        {
            return TarchEntityKind.Space;
        }
        return TarchEntityKind.Other;
    }

    /// <summary>
    /// 扫描文件头字节找天正签名（对应 Rust scan_tarch_header_markers）：TCH_/TArch/TDbSym/
    /// TIANZHENG，带前字 token 边界——PITCH_CIRCLE 等普通块名不误判。
    /// </summary>
    public static List<string> ScanTarchHeaderMarkers(byte[] buf)
    {
        var markers = new List<string>();
        foreach (string needle in new[] { "TCH_", "TArch", "TDbSym", "TIANZHENG" })
        {
            if (HasBoundedAsciiMarker(buf, Encoding.ASCII.GetBytes(needle)))
            {
                markers.Add(needle);
            }
        }
        return markers;
    }

    /// <summary>
    /// 组装解码记录（包装 decode_binary_tarch_fields）：非天正类名或不可解码负载返回 null
    /// （对齐上游 Option 语义）；handle/layer 由调用方盖章。
    /// </summary>
    public static TarchDecodedRecord? Decode(string handle, string dxfClass, string? layer, byte[] raw)
    {
        TarchDecodedFields? fields = DecodeBinaryTarchFields(dxfClass, raw, null, 1.0);
        if (fields is null)
        {
            return null;
        }
        var warnings = new List<string>();
        if (fields.ExperimentalHeuristic)
        {
            // 上游 enabler 告警字面量逐字映射。
            warnings.Add("position recovery uses reverse-engineered scan heuristics");
        }
        if (fields.DimensionRunUnavailableReason is string runReason)
        {
            warnings.Add(runReason);
        }
        if (fields.DimlineOffsetUnavailableReason is string offsetReason)
        {
            warnings.Add(offsetReason);
        }
        var dimensionRun = fields.DimensionRun
            ?? (string.Equals(dxfClass, "TCH_DIMENSION2", StringComparison.OrdinalIgnoreCase)
                ? new TchDimensionRunView(null, null, null, null, null, null, Array.Empty<double>(), Array.Empty<string>(), "not_found")
                : null);
        return new TarchDecodedRecord(
            handle,
            dxfClass,
            fields.Kind,
            layer,
            fields.Label,
            fields.TextItems,
            fields.Properties,
            fields.PointTriples,
            fields.Generation,
            raw.Length,
            warnings,
            dimensionRun);
    }

    // ------------------------------------------------------------------
    // 移植的功能函数（Rust 私有 fn 同义；internal 供同程序集测试直测，镜像 Rust 测试模块）
    // ------------------------------------------------------------------

    /// <summary>
    /// 上标记法归一（对应 Rust normalize_tarch_label_text 319-351）：^U 开关上标段，
    /// 段内 0-9/+/- 映射为上标字符，m^U2^U→m²。
    /// </summary>
    internal static string NormalizeTarchLabelText(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        bool superscript = false;
        for (int i = 0; i < raw.Length; i++)
        {
            char c = raw[i];
            if (c == '^' && i + 1 < raw.Length && raw[i + 1] == 'U')
            {
                i++;
                superscript = !superscript;
                continue;
            }
            if (superscript)
            {
                sb.Append(c switch
                {
                    '0' => '⁰',
                    '1' => '¹',
                    '2' => '²',
                    '3' => '³',
                    '4' => '⁴',
                    '5' => '⁵',
                    '6' => '⁶',
                    '7' => '⁷',
                    '8' => '⁸',
                    '9' => '⁹',
                    '+' => '⁺',
                    '-' => '⁻',
                    _ => c,
                });
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// label 选择（对应 Rust choose_binary_label 353-386）：Elevation 取首个带数字项、
    /// Text 按（非比例, 长度）取最大——图名胜过 1:250 比例；其余族无 label。
    /// </summary>
    internal static string? ChooseBinaryLabel(TarchEntityKind kind, IReadOnlyList<string> textItems)
    {
        if (textItems.Count == 0)
        {
            return null;
        }
        if (kind == TarchEntityKind.Elevation)
        {
            foreach (string s in textItems)
            {
                if (s.Any(char.IsAsciiDigit))
                {
                    return s;
                }
            }
            return textItems[0];
        }
        if (kind == TarchEntityKind.Text)
        {
            string? best = null;
            foreach (string item in textItems)
            {
                bool itemIsScale = item.Contains(':')
                    && item.All(c => char.IsAsciiDigit(c) || c == ':' || c == '%');
                // rank = (非比例, 长度) 的字典序（Rust 元组比较）：非比例项胜，同为非比例长者胜。
                if (best is null
                    || (!itemIsScale ? 1 : 0, item.Length)
                        .CompareTo((!IsScale(best) ? 1 : 0, best.Length)) > 0)
                {
                    best = item;
                }
            }
            return best;
        }
        return null;

        static bool IsScale(string s) => s.Contains(':')
            && s.All(c => char.IsAsciiDigit(c) || c == ':' || c == '%');
    }

    /// <summary>
    /// 引线结构校验（对应 Rust multileader_leader_is_anchored 441-458）：一端点落进
    /// 锚点一字高内且无顶点超出百字高可达半径；无锚点/字高即拒（宁缺毋滥）。
    /// </summary>
    internal static bool MultileaderLeaderIsAnchored(
        IReadOnlyList<(double X, double Y)> verts,
        (double X, double Y)? anchor,
        double? textHeight)
    {
        if (anchor is not { } a || textHeight is not double h)
        {
            return false;
        }
        if (!(double.IsFinite(h) && h > 0.0)
            || !(double.IsFinite(a.X) && double.IsFinite(a.Y)))
        {
            return false;
        }
        if (verts.Count == 0)
        {
            return false;
        }
        double Dist((double X, double Y) p)
            => Math.Sqrt(((p.X - a.X) * (p.X - a.X)) + ((p.Y - a.Y) * (p.Y - a.Y)));
        bool landed = Math.Min(Dist(verts[0]), Dist(verts[^1])) <= h * LeaderLandingTextHeights;
        return landed && verts.All(p => Dist(p) <= h * LeaderReachTextHeights);
    }

    /// <summary>
    /// 标注字高解码（对应 Rust decode_text_height 488-521）：仅 TCH_TEXT/TCH_MTEXT；
    /// 稀疏对象省略默认值——纸面代（entity_mode=1）按比例 1，模型/块代（0/2）按 1:100。
    /// </summary>
    internal static double? DecodeTextHeight(
        byte[] raw,
        string className,
        byte? entityMode,
        TchPoint point,
        long? streamStart)
    {
        string up = className.ToUpperInvariant();
        if (up != "TCH_TEXT" && up != "TCH_MTEXT")
        {
            return null;
        }
        if (streamStart is long s && point.EndBit + 2 >= s)
        {
            return null;
        }
        double? scaledOpt = new TchBitReader(raw, point.EndBit).ReadBitDouble();
        if (scaledOpt is not double scaled
            || !double.IsFinite(scaled) || scaled <= 0.0 || scaled > 1000.0)
        {
            return null;
        }
        double defaultScale = entityMode switch
        {
            1 => 1.0,
            0 or 2 => 100.0,
            _ => 1.0,
        };
        double scale = FindAnnotationScale(raw, point.StartBit) ?? defaultScale;
        double height = scaled * scale;
        return double.IsFinite(height) && height > 0.0 && height < 1.0e7 ? height : null;
    }

    /// <summary>
    /// fields 级解码编排（对应 Rust decode_binary_tarch_fields 626-1129）：代际路由、
    /// label/字高/点/折线/量测组装。entityMode/dimScale 对应 Rust 同名参数（Decode 固定
    /// null/1.0，与 decode_binary_tarch_entity 的 dim_scale=1.0 口径一致）。
    /// </summary>
    internal static TarchDecodedFields? DecodeBinaryTarchFields(
        string dxfName,
        byte[] raw,
        byte? entityMode,
        double dimScale)
    {
        if (ClassifyTarchClass(dxfName) is not TarchEntityKind kind)
        {
            return null;
        }
        TchBinaryPayload payload = TchBinaryDecoder.DecodeBinaryPayload(raw);
        string generation = payload.InlineGeneration
            ? "inline"
            : payload.TrailingStreamGeneration ? "stream" : "none";

        // TCH_DIMENSION2 在字符串内容门之前解码：量测是二进制字段而非流文本。尾部流
        // （2007+）代走 dimension2_stream_entity 且绝不落入通用点扫描；否则前 2007 固定
        // 位读法，除非负载带非空纯数文本（前 2007 对象无正文），此时该布局不适用、继续
        // 走下方通用路径。
        if (kind == TarchEntityKind.Dimension
            && dxfName.Equals("TCH_DIMENSION2", StringComparison.OrdinalIgnoreCase))
        {
            if (payload.TrailingStreamGeneration)
            {
                if (payload.Stream?.StartBit is not long streamStartBit)
                {
                    return null;
                }
                return Dimension2StreamEntity(dxfName, kind, raw, payload, streamStartBit, generation);
            }
            bool streamCarryingMeasurements = payload.TextItems.Any(t =>
            {
                string trimmed = t.Trim();
                return trimmed.Length > 0
                    && double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out _);
            });
            if (!streamCarryingMeasurements)
            {
                TchDimension2Run? run = TchDimension2.ExtractRunInline(raw);
                if (run is not null)
                {
                    return new TarchDecodedFields
                    {
                        Kind = kind,
                        DecodedFrom = "tch_binary_inline_dimension2",
                        Start = (run.Anchor[0], run.Anchor[1]),
                        Center = (run.Anchor[0], run.Anchor[1]),
                        DirectionRad = run.Direction,
                        DimlineOffset = run.DimlineOffset,
                        Measurements = run.Segments,
                        TextItems = Array.Empty<string>(),
                        MeasurementLabels = Array.Empty<string>(),
                        Properties = payload.Properties,
                        PointTriples = payload.PointTriples,
                        Generation = generation,
                        DimensionRun = new TchDimensionRunView(run.Anchor[0], run.Anchor[1], run.Direction, run.DimlineOffset, null, null, run.Segments, Array.Empty<string>(), null),
                    };
                }
            }
        }

        // 尾部流布局（2007+）以流起点为几何边界；内联单字节代字符串与几何场交错，无边界
        // ——首字符串不是几何边界，位置与尾随字高场可在负载任意处。
        long? streamStart = payload.InlineGeneration ? null : payload.Stream?.StartBit;
        if (payload.Stream is null
            || (payload.TextItems.Count == 0 && payload.Properties.Count == 0))
        {
            return null;
        }
        List<TchPoint> points = BinaryPoints(payload, streamStart, kind);

        // Raw 相邻 double 扫描仅在 2007+ 尾部流代验证过；内联代全负载密二进制、错位相邻
        // f64 对会解出天文物级锚点，故内联代关闭该扫描。
        List<TchRawPoint>? ScanRawPositions(bool kindMatches, bool evenIfTriples)
        {
            if ((points.Count > 0 && !evenIfTriples) || !kindMatches || payload.InlineGeneration)
            {
                return null;
            }
            return TchPointScan.ScanRawXyPositionsBefore(raw, streamStart ?? ((long)raw.Length * 8L));
        }
        List<TchRawPoint>? elevationScan = ScanRawPositions(kind == TarchEntityKind.Elevation, false);
        TchRawPoint? rawElevationPoint = elevationScan is { Count: > 0 } ? elevationScan[0] : null;

        // T20 multileader 两族存储：压缩三元组族走 binary_points；raw-double 族锚点是
        // 相邻全宽 f64 对（箭头尖/文本落点两份近似副本），第二副本后紧跟纸面字高。取尾随
        // 高度落进纸面高度带的最后一个大幅值候选——串流小值工件过不了幅值或高度门。
        List<TchRawPoint>? mlScan = ScanRawPositions(
            dxfName.Equals("TCH_MULTILEADER", StringComparison.OrdinalIgnoreCase), true);
        TchRawPoint? rawMlPoint = null;
        if (mlScan is not null)
        {
            List<TchRawPoint> large = mlScan
                .Where(p => Math.Max(Math.Abs(p.X), Math.Abs(p.Y)) > 1.0e4
                    && p.HeightAfter is double hh && hh >= 0.5 && hh <= 20.0)
                .ToList();
            if (large.Count > 0)
            {
                double maxMag = large.Max(p => Math.Max(Math.Abs(p.X), Math.Abs(p.Y)));
                double floor = maxMag * 1.0e-3;
                large.RemoveAll(p => Math.Max(Math.Abs(p.X), Math.Abs(p.Y)) < floor);
                if (large.Count > 0)
                {
                    rawMlPoint = large[^1];
                }
            }
        }

        // raw-double 对是位置的原生存储（位差验证：变化位全在两坐标块）；压缩三元组命中
        // 在这些负载里是同存储的重叠误读或格式常量——验证过的 raw 候选优先。
        (double X, double Y)? first = rawMlPoint is { } rmp ? (rmp.X, rmp.Y)
            : points.Count > 0 ? (points[0].X, points[0].Y)
            : rawElevationPoint is { } rep ? (rep.X, rep.Y)
            : null;
        (double X, double Y)? second = points.Count > 1 ? (points[1].X, points[1].Y) : null;

        string? label;
        if (dxfName.Equals("TCH_MULTILEADER", StringComparison.OrdinalIgnoreCase)
            && payload.TextItems.Count > 1)
        {
            // 多行引注（堆叠上下行）：全保留，不只取最长行。
            label = NormalizeTarchLabelText(string.Join("\n", payload.TextItems));
        }
        else
        {
            label = ChooseBinaryLabel(kind, payload.TextItems) is string chosen
                ? NormalizeTarchLabelText(chosen)
                : null;
        }

        double? RawMlHeight()
        {
            // raw 族 multileader：存储高度是纸面 mm，须乘图纸自身 $DIMSCALE（压缩三元组
            // 族字段已是图面单位）；亚单位标注比例合法，仅非正/非有限回落 1.0。
            if (rawMlPoint?.HeightAfter is not double paper)
            {
                return null;
            }
            double scale = entityMode == 1
                ? 1.0
                : double.IsFinite(dimScale) && dimScale > 0.0 ? dimScale : 1.0;
            double h = paper * scale;
            return double.IsFinite(h) && h > 0.0 && h < 1.0e7 ? h : null;
        }
        double? height;
        if (rawMlPoint != null)
        {
            height = RawMlHeight();
        }
        else
        {
            height = points.Count > 0
                ? DecodeTextHeight(raw, dxfName, entityMode, points[0], streamStart)
                : null;
            height ??= rawElevationPoint?.HeightAfter;
        }

        var polyline = new List<(double X, double Y)>();
        (double X, double Y)? start;
        (double X, double Y)? end;
        (double X, double Y)? center;
        if (kind == TarchEntityKind.Pipe && payload.InlineGeneration)
        {
            // AC1018 内联代管线：压缩顶点三元组宽松扫描，再由链/标高配对提取决定族属。
            List<TchPointTriple> tripLoose = TchPointScan.ScanPipeVertexTriplesBefore(
                raw, (long)raw.Length * 8L);
            List<(double X, double Y)>? run = TchPointScan.ExtractInlinePipeRun(tripLoose);
            if (run is { Count: > 0 })
            {
                polyline.AddRange(run);
                (start, end, center) = (run[0], run[^1], run[0]);
            }
            else
            {
                // 未解出的管线也不报扫描工件为精确几何。
                (start, end, center) = (null, null, null);
            }
        }
        else if (kind == TarchEntityKind.Pipe)
        {
            // T20 v9 管线顶点序经网络连通性验证（顶点 2/3 与其他管线端点重合 84%/65%，
            // 81% 构件落共享顶点，末点从不共享=标签锚点）；首顶点 Z 精确零、后顶点带真实
            // 标高，故用标高三元组形态而非精确零硬性要求。
            long scanLimit = streamStart ?? ((long)raw.Length * 8L);
            List<TchPointTriple> triples = TchPointScan.ScanPipeVertexTriplesBefore(raw, scanLimit);
            List<TchPoint> pts = TchPointScan.PointsFromTriples(triples, null, 0.0);
            pts.RemoveAll(p => p.Order != "xyz");
            pts = pts.OrderBy(p => p.StartBit).ToList();
            if (pts.Count > 0)
            {
                double maxMag = pts.Max(p => Math.Max(Math.Abs(p.X), Math.Abs(p.Y)));
                if (maxMag > 1.0e4)
                {
                    double floor = maxMag * 1.0e-3;
                    pts.RemoveAll(p => Math.Max(Math.Abs(p.X), Math.Abs(p.Y)) < floor);
                }
            }

            // 同一顶点存多份（平面 z=0/带标高/重复引用）：按位序保首份精确 (x,y) 去重。
            var uniq = new List<TchPoint>();
            foreach (TchPoint p in pts)
            {
                if (uniq.Any(q => Math.Abs(q.X - p.X) < 1e-6 && Math.Abs(q.Y - p.Y) < 1e-6))
                {
                    continue;
                }
                uniq.Add(p);
            }
            var verts = uniq.Select(p => (p.X, p.Y)).ToList();
            DedupConsecutive(verts);

            // 标签锚点存于顶点之后、仅小幅偏移；真端点则延伸走线。按邻近而非计数裁决：
            // 落进走线自身范围内的尾随点是标签锚点。
            if (verts.Count >= 2)
            {
                double x0 = verts.Min(v => v.X), y0 = verts.Min(v => v.Y);
                double x1 = verts.Max(v => v.X), y1 = verts.Max(v => v.Y);
                double extent = Math.Sqrt(((x1 - x0) * (x1 - x0)) + ((y1 - y0) * (y1 - y0)));
                if (extent > 1e-9)
                {
                    (double X, double Y) last = verts[^1];
                    IReadOnlyList<(double X, double Y)> head = verts.Take(verts.Count - 1).ToList();
                    double SegDist((double X, double Y) p, (double X, double Y) a, (double X, double Y) b)
                    {
                        double dx = b.X - a.X, dy = b.Y - a.Y;
                        double len2 = (dx * dx) + (dy * dy);
                        if (len2 < 1e-12)
                        {
                            return Math.Sqrt(((p.X - a.X) * (p.X - a.X)) + ((p.Y - a.Y) * (p.Y - a.Y)));
                        }
                        double t = (((p.X - a.X) * dx) + ((p.Y - a.Y) * dy)) / len2;
                        t = Math.Clamp(t, 0.0, 1.0);
                        return Math.Sqrt(
                            ((p.X - (a.X + (t * dx))) * (p.X - (a.X + (t * dx))))
                            + ((p.Y - (a.Y + (t * dy))) * (p.Y - (a.Y + (t * dy)))));
                    }
                    double onRun = head.Count >= 2
                        ? Enumerable.Range(0, head.Count - 1)
                            .Select(i => SegDist(last, head[i], head[i + 1]))
                            .DefaultIfEmpty(double.PositiveInfinity)
                            .Min()
                        : head.Count == 1
                            ? Math.Sqrt(
                                ((head[0].X - last.X) * (head[0].X - last.X))
                                + ((head[0].Y - last.Y) * (head[0].Y - last.Y)))
                            : double.PositiveInfinity;
                    if (onRun < extent * 0.15)
                    {
                        verts.RemoveAt(verts.Count - 1);
                    }
                }
            }

            // 扫描噪声偶发远端离群顶点；真实管线是轴对齐折线，与任何兄弟不共享同轴坐标
            // 的孤立顶点是噪声。同轴比较亦拒绝重叠工件而不伤真实角点。
            if (verts.Count >= 2)
            {
                bool Share(int i) => verts
                    .Select((v, j) => (v, j))
                    .Any(o => o.j != i
                        && (Math.Abs(verts[i].X - o.v.X) < 1e-6 || Math.Abs(verts[i].Y - o.v.Y) < 1e-6));
                int i = 0;
                while (i < verts.Count && verts.Count >= 2)
                {
                    if (Share(i))
                    {
                        i++;
                    }
                    else
                    {
                        verts.RemoveAt(i);
                    }
                }
            }

            // 无佐证结构的孤立点对仅在轴对齐时可信（真实主例）；否则拒画垃圾对角线。
            if (verts.Count == 2)
            {
                bool axis = Math.Abs(verts[0].X - verts[1].X) < 1e-6
                    || Math.Abs(verts[0].Y - verts[1].Y) < 1e-6;
                if (!axis)
                {
                    verts.Clear();
                }
            }
            if (verts.Count >= 2)
            {
                polyline.AddRange(verts);
                (start, end, center) = (verts[0], verts[^1], first);
            }
            else
            {
                (start, end, center) = (null, null, first);
            }
        }
        else if (dxfName.Equals("TCH_MULTILEADER", StringComparison.OrdinalIgnoreCase))
        {
            // T20 引线路径存为间距恰 128 bit 的连续 raw y,x 对串（图面局部坐标，商业
            // 看图验证）。错位扫描噪声塌缩为固定 ±4..6 常量（格式样板字节错位读出），
            // 逐点拒绝使贴原点的真实顶点存活。仅 2007+ 代验证；内联代关扫描。
            long scanLimit = streamStart ?? ((long)raw.Length * 8L);
            List<(double X, double Y)> run = payload.InlineGeneration
                ? new List<(double X, double Y)>()
                : TchPointScan.ScanContiguousXyRunBefore(raw, scanLimit);
            double[] boilerplate = { 4.000081, 4.187572, 5.750077, 5.875073, 4.375064, 3.781277 };
            bool IsBoilerplate(double v) => boilerplate.Any(c => Math.Abs(Math.Abs(v) - c) < 1e-3);
            var verts = run.Where(p => !(IsBoilerplate(p.X) && IsBoilerplate(p.Y))).ToList();
            DedupConsecutive(verts);
            if (verts.Count >= 2)
            {
                double x0 = verts.Min(v => v.X), y0 = verts.Min(v => v.Y);
                double x1 = verts.Max(v => v.X), y1 = verts.Max(v => v.Y);
                double span = Math.Sqrt(((x1 - x0) * (x1 - x0)) + ((y1 - y0) * (y1 - y0)));
                // 配对形状本身不是引线证据：转置读与等距格式串也能过。引线只在与解出
                // 锚点结构相接时产出；无字高（压缩三元组族现状）即无引线——宁缺毋滥。
                if (span > 1e-6 && MultileaderLeaderIsAnchored(verts, first, height))
                {
                    polyline.AddRange(verts);
                    (start, end, center) = (verts[0], verts[^1], first);
                }
                else
                {
                    (start, end, center) = (null, null, first);
                }
            }
            else
            {
                (start, end, center) = (null, null, first);
            }
        }
        else if (kind == TarchEntityKind.Column)
        {
            // 柱截面存为 ReadPoly2D 轮廓：flags 字节、数字节、每顶点 raw X/Y + 压缩 bulge。
            // 最长可信串即整轮廓；弧 bulge 细分保留圆截面曲率。
            TchOutline? outline = TchPointScan.ScanOutlinePolygon(raw);
            if (outline is not null)
            {
                List<(double X, double Y)> verts = TchPointScan.TessellateOutline(outline, 16);
                if (verts.Count >= 2)
                {
                    polyline.AddRange(verts);
                    (start, end, center) = (verts[0], verts[^1], verts[0]);
                }
                else
                {
                    (start, end, center) = (null, null, first);
                }
            }
            else
            {
                (start, end, center) = (null, null, first);
            }
        }
        else if (kind is TarchEntityKind.Text or TarchEntityKind.Elevation
            or TarchEntityKind.Equipment or TarchEntityKind.PipeFitting
            or TarchEntityKind.Dimension or TarchEntityKind.Symbol)
        {
            (start, end, center) = (null, null, first);
        }
        else
        {
            (start, end, center) = (first, second, first);
        }

        var properties = new SortedDictionary<string, string?>(StringComparer.Ordinal);
        foreach ((string key, string? value) in payload.Properties)
        {
            properties[key] = value;
        }
        if (kind == TarchEntityKind.Pipe)
        {
            ApplyPipeDiameterProperties(raw, streamStart, properties);
        }
        return new TarchDecodedFields
        {
            Kind = kind,
            DecodedFrom = "dwg_binary_payload",
            ExperimentalHeuristic = first is not null,
            Start = start,
            End = end,
            Center = center,
            Height = height,
            Label = label,
            Properties = properties,
            TextItems = payload.TextItems,
            Points = polyline,
            PointTriples = payload.PointTriples,
            Generation = generation,
        };
    }

    // ------------------------------------------------------------------
    // 内部助手
    // ------------------------------------------------------------------

    /// <summary>
    /// 三元组布局解释 + 位置防误报（对应 Rust binary_points 388-423）：仅收 xyz 序、
    /// 流边界内、主幅值簇内，按 start_bit 排序。
    /// </summary>
    private static List<TchPoint> BinaryPoints(TchBinaryPayload payload, long? streamStart, TarchEntityKind kind)
    {
        _ = kind; // 上游签名保留但未用（Rust let _ = kind）
        List<TchPoint> points = TchPointScan.PointsFromTriples(payload.PointTriples, null, 0.0);
        // 首批受支持注释类按 X/Y/Z 序写位置；Y/Z/X 备选解释保留给管线布局扫描，此处
        // 只收观测原生序——接受备选会把重叠位窗变成假锚点。
        points.RemoveAll(p => p.Order != "xyz");
        if (streamStart is long s)
        {
            points.RemoveAll(p => p.StartBit >= s);
        }
        // 内联参数三元组常在真实世界坐标锚点前带小局部值：保主幅值簇而非盲取首三元组。
        if (points.Count > 0)
        {
            double maxMag = points.Max(p => Math.Max(Math.Abs(p.X), Math.Abs(p.Y)));
            if (maxMag > 1.0e4)
            {
                double floor = maxMag * 1.0e-3;
                points.RemoveAll(p => Math.Max(Math.Abs(p.X), Math.Abs(p.Y)) < floor);
            }
        }
        return points.OrderBy(p => p.StartBit).ToList();
    }

    /// <summary>逐位读 BitDouble（对应 Rust read_bit_double_at 460-462）。</summary>
    private static double? ReadBitDoubleAt(byte[] raw, long bit)
        => new TchBitReader(raw, bit).ReadBitDouble();

    /// <summary>
    /// 标注比例场定位（对应 Rust find_annotation_scale 464-486）：从插入点前 224 bit 窗口
    /// 回扫，仅接受精确标准图面比例——稀疏字段省略使偏移小幅漂移。
    /// </summary>
    private static double? FindAnnotationScale(byte[] raw, long positionStart)
    {
        for (long bit = positionStart - 1; bit >= positionStart - 224; bit--)
        {
            double? scale = ReadBitDoubleAt(raw, bit);
            if (scale is double v)
            {
                foreach (double s in CommonScales)
                {
                    if (Math.Abs(v - s) < 1e-9)
                    {
                        return s;
                    }
                }
            }
        }
        return null;
    }

    /// <summary>
    /// TCH_DIMENSION2 尾部流代组装（对应 Rust dimension2_stream_entity 560-620）：量测只来自
    /// extract_dimension2_run_stream、无回退几何；偏移与字高只乘对象自身比例场（绝不乘宿主
    /// $DIMSCALE），比例未解出时同无。
    /// </summary>
    private static TarchDecodedFields Dimension2StreamEntity(
        string dxfName,
        TarchEntityKind kind,
        byte[] raw,
        TchBinaryPayload payload,
        long streamStartBit,
        string generation)
    {
        _ = dxfName; // 上游签名保留（写入 Rust entity.dxf_class，记录层已有 DxfClass）
        var fields = new TarchDecodedFields
        {
            Kind = kind,
            DecodedFrom = "tch_binary_stream_dimension2",
            Properties = payload.Properties,
            TextItems = payload.TextItems,
            PointTriples = payload.PointTriples,
            Generation = generation,
        };
        (TchDimension2StreamRun? run, Dimension2StreamFailure? failure)
            = TchDimension2.ExtractRunStream(raw, streamStartBit);
        if (run is not null)
        {
            fields.Start = (run.Anchor[0], run.Anchor[1]);
            fields.Center = (run.Anchor[0], run.Anchor[1]);
            fields.DirectionRad = run.Direction;
            fields.ObjectScale = run.ObjectScale;
            fields.ObjectScaleSource = run.ObjectScaleSource;
            (double? offset, string? reason) = run.DimlineOffset();
            if (offset is double o)
            {
                fields.DimlineOffset = o;
            }
            else
            {
                fields.DimlineOffsetUnavailableReason = reason;
            }
            if (run.ObjectScale is double s)
            {
                double h = Dim2LabelPaperHeightMm * s;
                if (double.IsFinite(h) && h > 0.0)
                {
                    fields.Height = h;
                }
            }
            // 候选覆盖文本；接受与否（计数匹配且非空）由 dimension_chain 裁决（协议层，
            // 本切片范围外）——此处仅如实供给候选。
            fields.MeasurementLabels = payload.TextItems.Select(t => t.Trim()).ToList();
            fields.Measurements = run.Segments;
            fields.DimensionRun = new TchDimensionRunView(run.Anchor[0], run.Anchor[1], run.Direction, fields.DimlineOffset, run.ObjectScale, run.ObjectScaleSource, run.Segments, fields.MeasurementLabels, null);
        }
        else
        {
            fields.DimensionRunUnavailableReason = failure switch
            {
                Dimension2StreamFailure.Ambiguous => "ambiguous",
                _ => "not_found",
            };
            fields.DimensionRun = new TchDimensionRunView(null, null, null, null, null, null, Array.Empty<double>(), Array.Empty<string>(), fields.DimensionRunUnavailableReason);
        }
        return fields;
    }

    /// <summary>
    /// T20 v9 管线外径/壁厚字段对扫描（对应 Rust decode_binary_tarch_fields 1025-1100）：
    /// raw f64 字段对（间隔恒 86 bit、流前 850..=1150 bit 窗），标准系列命中优先。
    /// </summary>
    private static void ApplyPipeDiameterProperties(
        byte[] raw,
        long? streamStart,
        IDictionary<string, string?> properties)
    {
        double? ReadNative(long bit) => new TchBitReader(raw, bit).ReadRawDouble();
        long streamBits = streamStart ?? ((long)raw.Length * 8L);
        long scanEnd = Math.Min(streamBits, 2048) - 64;

        // 收全部候选而非首命中：位重叠窗可单过任一域门，真对存在时孤证不可信。
        var candidates = new List<(double Outer, double Thick)>();
        for (long bit = 0; bit < scanEnd; bit++)
        {
            if (bit + 86 + 64 >= streamBits)
            {
                break;
            }
            // 真字段对在所有观测布局族里距字符串流固定小距离；顶点数据在更早处。
            long streamRel = streamBits - bit;
            if (streamRel is < 850 or > 1150)
            {
                continue;
            }
            // 100.0 是该负载族的格式常量，从不是真实外径。
            if (ReadNative(bit) is double outer
                && outer >= 20.0 && outer <= 2000.0 && Math.Abs(outer - 100.0) > 1e-9)
            {
                if (ReadNative(bit + 86) is double thick && thick >= 1.0 && thick <= 20.0)
                {
                    if (!candidates.Any(c =>
                        Math.Abs(c.Outer - outer) < 1e-6 && Math.Abs(c.Thick - thick) < 1e-6))
                    {
                        candidates.Add((outer, thick));
                    }
                }
            }
        }

        (double Outer, double Thick)? standardHit = null;
        foreach ((double outer, double thick) in candidates)
        {
            if (StandardOuter.Any(s => Math.Abs(s - outer) < 0.05))
            {
                standardHit = (outer, thick);
                break;
            }
        }
        (double Outer, double Thick)? found;
        if (standardHit is not null)
        {
            found = standardHit;
        }
        else if (candidates.Count == 1)
        {
            // 非标准系列（塑料 De、紫铜）回退：孤候选不得是小整数（DN 公称数误读）。
            (double outer, double thick) = candidates[0];
            found = Math.Abs(outer % 1.0) > 1e-9 || outer > 300.0 ? (outer, thick) : null;
        }
        else
        {
            // 多个非标准候选无法分离真对与噪声：不报错尺寸。
            found = null;
        }
        if (found is { } pair)
        {
            properties["PIPE_OUTER_DN"] = TrimFloat(pair.Outer);
            properties["PIPE_THICK"] = TrimFloat(pair.Thick);
        }
    }

    /// <summary>连续重复点剔除（对应 Rust Vec::dedup_by 1e-6，保首份）。</summary>
    private static void DedupConsecutive(List<(double X, double Y)> verts)
    {
        for (int i = 1; i < verts.Count;)
        {
            if (Math.Abs(verts[i].X - verts[i - 1].X) < 1e-6
                && Math.Abs(verts[i].Y - verts[i - 1].Y) < 1e-6)
            {
                verts.RemoveAt(i);
            }
            else
            {
                i++;
            }
        }
    }

    /// <summary>四舍五入 4 位小数并去尾零（对应 Rust trim_float 2524-2528）。</summary>
    private static string TrimFloat(double v)
    {
        string s = v.ToString("F4", CultureInfo.InvariantCulture);
        return s.TrimEnd('0').TrimEnd('.');
    }

    /// <summary>
    /// 带前字 token 边界的 ASCII 标记匹配（对应 Rust has_bounded_ascii_marker 160-167）：
    /// 命中点前一字节非字母数字，PITCH_CIRCLE/HATCH_FILL 等普通名不误触发。
    /// </summary>
    private static bool HasBoundedAsciiMarker(byte[] buf, byte[] needle)
    {
        if (needle.Length == 0 || buf.Length < needle.Length)
        {
            return false;
        }
        for (int idx = 0; idx <= buf.Length - needle.Length; idx++)
        {
            bool match = true;
            for (int k = 0; k < needle.Length; k++)
            {
                if (buf[idx + k] != needle[k])
                {
                    match = false;
                    break;
                }
            }
            if (match
                && (idx == 0 || !char.IsAsciiLetterOrDigit((char)buf[idx - 1])))
            {
                return true;
            }
        }
        return false;
    }
}
