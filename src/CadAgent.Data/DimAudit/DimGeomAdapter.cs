// 移植口径：maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/topology.rs:655-700 @ e0c34b0
using ACadSharp;
using ACadSharp.Entities;
using CadAgent.Core.Cad;
using CadAgent.Core.Cad.DimAudit;
using CadAgent.Core.Cad.Scene;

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
}
