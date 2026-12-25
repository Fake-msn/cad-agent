// 移植口径：maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/topology.rs:655-700 @ e0c34b0
using ACadSharp;
using ACadSharp.Entities;
using CadAgent.Core.Cad;
using CadAgent.Core.Cad.DimAudit;
using CadAgent.Core.Cad.Scene;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.DimAudit;

public sealed record DimSourceCounters(
    int Ordinary, int TarchDimension2, int Deduped, int SkippedNonLinear, int SkippedAnnotationText);

public static class DimGeomAdapter
{
    public static (IReadOnlyList<DimGeomRecord> Dims, int SkippedNonLinear, int SkippedAnnotationText, IReadOnlyList<string> Warnings)
        AdaptOrdinary(CadDocument doc, ScaleContext scaleCtx)
    {
        var dims = new List<DimGeomRecord>();
        var warnings = new List<string>();
        int skippedNonLinear = 0, skippedAnnotation = 0;
        double geomEps = scaleCtx.GeomEps();
        foreach (var ent in doc.Entities)
        {
            if (ent is not Dimension dim) continue;
            string handle = ent.Handle.ToString("X");
            try
            {
                string layer = ent.Layer?.Name ?? "0";
                if (layer.Equals("*LayerNameForDynamicConstraint", StringComparison.OrdinalIgnoreCase)) continue;
                if (dim is not DimensionAligned aligned) { skippedNonLinear++; continue; }
                Vec2 p1, p2, lp, axis;
                if (dim is DimensionLinear lin)
                {
                    p1 = new Vec2(lin.FirstPoint.X, lin.FirstPoint.Y);
                    p2 = new Vec2(lin.SecondPoint.X, lin.SecondPoint.Y);
                    lp = new Vec2(lin.DefinitionPoint.X, lin.DefinitionPoint.Y);
                    axis = new Vec2(Math.Cos(lin.Rotation), Math.Sin(lin.Rotation));
                }
                else
                {
                    p1 = new Vec2(aligned.FirstPoint.X, aligned.FirstPoint.Y);
                    p2 = new Vec2(aligned.SecondPoint.X, aligned.SecondPoint.Y);
                    lp = new Vec2(aligned.DefinitionPoint.X, aligned.DefinitionPoint.Y);
                    Vec2 dv = p2 - p1;
                    double len = GeometryCore.Hyp(dv.X, dv.Y);
                    axis = len > 0.0 && double.IsFinite(len) ? new Vec2(dv.X / len, dv.Y / len) : new Vec2(0, 0);
                }
                double dimlfac = 1.0;
                if (dim.GetActiveDimensionStyle() is { } style
                    && double.IsFinite(style.LinearScaleFactor) && style.LinearScaleFactor > 0.0)
                    dimlfac = style.LinearScaleFactor;
                double meas = Math.Abs(dim.Measurement) * dimlfac;
                if (!double.IsFinite(meas) || meas <= geomEps) continue;
                string shown = DimTextParse.ResolveOverrideText((dim.Text ?? "").Trim(), meas);
                if (shown.Length == 0) continue;
                if (DimTextParse.IsStandardDimAnnotation(shown) || DimTextParse.IsDescriptiveOrRangeDim(shown))
                { skippedAnnotation++; continue; }
                double? parsed = DimTextParse.ParseDimPhysicalValue(shown) ?? DimTextParse.ParseFirstNumber(shown);
                dims.Add(new DimGeomRecord(
                    handle, layer,
                    new Vec2(dim.TextMiddlePoint.X, dim.TextMiddlePoint.Y),
                    p1, p2, lp, axis, shown, meas, parsed));
            }
            catch (Exception ex)
            {
                // 单对象异常不杀批（spec §5.1）：跳过该对象 + 证据上浮。
                warnings.Add($"dim 适配失败（{handle}）: {ex.GetType().Name}");
            }
        }
        return (dims, skippedNonLinear, skippedAnnotation, warnings);
    }

    /// <summary>
    /// TCH_DIMENSION2 原图解码记录 → 尺寸几何（R-7 / spec §3.3）：逐段展开为独立 DimGeomRecord。
    /// 只取 DxfClass=TCH_DIMENSION2 且 DimensionRun 非 null、量测非空的记录；未解出 run 的记录
    /// （失败原因已随记录 Warnings 披露）与非该族记录静默跳过。方向/锚点缺失丢弃整条记录 +
    /// warning；段长非有限丢该段 + warning；标注文本与段数不匹配（且非空）不猜、shown 置空 + warning。
    /// 非模型空间（块内，rec.Space 非 null）记录在任何 run 处理之前整条排除并计数，
    /// 结束后仅当 n&gt;0 追加一条汇总 warning（T2c 口径：块内局部坐标不是世界坐标，不得入审计）。
    /// </summary>
    public static (IReadOnlyList<DimGeomRecord> Dims, IReadOnlyList<string> Warnings)
        AdaptTarch(IReadOnlyList<TarchDecodedRecord> records)
    {
        var dims = new List<DimGeomRecord>();
        var warnings = new List<string>();
        int skippedNonModel = 0;
        foreach (var rec in records)
        {
            if (!string.Equals(rec.DxfClass, "TCH_DIMENSION2", StringComparison.OrdinalIgnoreCase)) continue;
            if (rec.Space is not null) { skippedNonModel++; continue; }
            var run = rec.DimensionRun;
            if (run is null || run.Measurements is null || run.Measurements.Count == 0) continue;
            string handle = rec.Handle;
            string layer = rec.Layer ?? "0";
            if (run.AnchorX is not double ax || run.AnchorY is not double ay
                || !double.IsFinite(ax) || !double.IsFinite(ay))
            {
                warnings.Add($"dim2 锚点缺失（{handle}）");
                continue;
            }
            if (run.DirectionRad is not double dir || !double.IsFinite(dir))
            {
                warnings.Add($"dim2 方向缺失（{handle}）");
                continue;
            }
            var anchor = new Vec2(ax, ay);
            var axis = new Vec2(Math.Cos(dir), Math.Sin(dir));
            var normal = new Vec2(-axis.Y, axis.X);
            double offset = run.DimlineOffset is double off && double.IsFinite(off) ? off : 0.0;
            var dimLinePoint = anchor + normal * offset;
            var labels = run.MeasurementLabels ?? Array.Empty<string>();
            bool labelsPaired = labels.Count == run.Measurements.Count
                && labels.All(l => !string.IsNullOrWhiteSpace(l));
            if (!labelsPaired && labels.Count > 0)
            {
                warnings.Add($"dim2 标注文本与段数不匹配（{handle}）");
            }
            double acc = 0.0;
            for (int i = 0; i < run.Measurements.Count; i++)
            {
                double seg = run.Measurements[i];
                if (!double.IsFinite(seg))
                {
                    warnings.Add($"dim2 段长非有限（{handle}）");
                    continue;
                }
                var p1 = anchor + axis * acc;
                var p2 = anchor + axis * (acc + seg);
                acc += seg;
                // 文本位置不在量测串内：取段中点并平移尺寸线偏移（落在尺寸线处，非原图文本位置；spec §3.3 口径）。
                var textXy = (p1 + p2) * 0.5 + (dimLinePoint - anchor);
                string shown = "";
                double? parsed = null;
                if (labelsPaired)
                {
                    shown = labels[i];
                    parsed = DimTextParse.ParseDimPhysicalValue(shown) ?? DimTextParse.ParseFirstNumber(shown);
                }
                dims.Add(new DimGeomRecord(
                    handle, layer, textXy, p1, p2, dimLinePoint, axis, shown, Math.Abs(seg), parsed));
            }
        }
        if (skippedNonModel > 0)
            warnings.Add($"块内/非模型空间 TCH_DIMENSION2 已排除: {skippedNonModel} 条");
        return (dims, warnings);
    }

    /// <summary>
    /// 两源去重合并（R-8）：handle 大小写不敏感（OrdinalIgnoreCase），TCH 原图优先——同 handle 的
    /// 普通 DIMENSION 丢弃并计入 deduped；仅当 TCH 侧存在非空 shown 且全部与普通侧 shown 不同时
    /// 加冲突 warning（TCH 多段展开可同 handle 多条，全部保留）。
    /// </summary>
    public static (IReadOnlyList<DimGeomRecord> Dims, DimSourceCounters Counters, IReadOnlyList<string> Warnings)
        Merge(IReadOnlyList<DimGeomRecord> ordinary, IReadOnlyList<DimGeomRecord> tarch,
            int skippedNonLinear, int skippedAnnotationText)
    {
        var tarchByHandle = new Dictionary<string, List<DimGeomRecord>>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tarch)
        {
            if (!tarchByHandle.TryGetValue(t.Handle, out var list))
            {
                list = new List<DimGeomRecord>();
                tarchByHandle[t.Handle] = list;
            }
            list.Add(t);
        }
        var dims = new List<DimGeomRecord>(tarch);
        var warnings = new List<string>();
        int deduped = 0;
        foreach (var o in ordinary)
        {
            if (tarchByHandle.TryGetValue(o.Handle, out var tchList))
            {
                deduped++;
                var nonEmpty = tchList.Where(d => !string.IsNullOrEmpty(d.Shown)).ToList();
                if (nonEmpty.Count > 0 && !nonEmpty.Any(d => string.Equals(d.Shown, o.Shown, StringComparison.Ordinal)))
                {
                    string tchShown = string.Join(", ", tchList.Select(d => d.Shown));
                    warnings.Add(
                        $"handle 冲突 {o.Handle}：两侧标注不一致（tch=[{tchShown}] ordinary=\"{o.Shown}\"），以 TCH 原图为准");
                }
                continue;
            }
            dims.Add(o);
        }
        return (dims,
            new DimSourceCounters(ordinary.Count, tarch.Count, deduped, skippedNonLinear, skippedAnnotationText),
            warnings);
    }
}
