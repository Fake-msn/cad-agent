using CadAgent.Core.Cad;
using CadAgent.Core.Cad.DimAudit;
using CadAgent.Core.Cad.Scene;

namespace CadAgent.Core.Tests.DimAudit;

internal static class DimAuditTestKit
{
    private static int _h;

    public static ScaleContext Ctx(double spanW, double spanH, short insunits = 4, double? toMm = 1.0)
        => new(spanW, spanH, Array.Empty<double>(), insunits, toMm);

    public static NormalizedScene Scene(params SceneEntity[] ents) => new(ents);

    public static SceneEntity Rect(string layer, double x0, double y0, double x1, double y1)
        => new()
        {
            HandleHex = "P" + (++_h).ToString("X"), EType = "LWPOLYLINE", Layer = layer, Space = "Model", Closed = true,
            Points = new[] { new Vec2(x0, y0), new Vec2(x1, y0), new Vec2(x1, y1), new Vec2(x0, y1) },
            Bbox = new Aabb(x0, y0, x1, y1),
        };

    public static SceneEntity Line(double x0, double y0, double x1, double y1)
        => new()
        {
            HandleHex = "L" + (++_h).ToString("X"), EType = "LINE", Layer = "0", Space = "Model",
            Points = new[] { new Vec2(x0, y0), new Vec2(x1, y1) },
            Bbox = new Aabb(Math.Min(x0, x1), Math.Min(y0, y1), Math.Max(x0, x1), Math.Max(y0, y1)),
        };

    public static SceneEntity Circle(double cx, double cy, double r)
        => new()
        {
            HandleHex = "C" + (++_h).ToString("X"), EType = "CIRCLE", Layer = "0", Space = "Model",
            ProjectedArc = new ProjectedArc(new Vec2(cx, cy), new Vec2(r, 0), new Vec2(0, r), 0, 2 * Math.PI),
            Bbox = new Aabb(cx - r, cy - r, cx + r, cy + r),
        };

    public static SceneEntity Arc(double cx, double cy, double r, double start, double sweep)
        => new()
        {
            HandleHex = "A" + (++_h).ToString("X"), EType = "ARC", Layer = "0", Space = "Model",
            ProjectedArc = new ProjectedArc(new Vec2(cx, cy), new Vec2(r, 0), new Vec2(0, r), start, sweep),
            Bbox = new Aabb(cx - r, cy - r, cx + r, cy + r),
        };

    /// <summary>上游测试 2 顶点 bulge=1.0 闭合 LWPOLYLINE 的等价段集：两段半圆。</summary>
    public static SceneEntity BulgeCircle(double cx, double cy, double r)
        => new()
        {
            HandleHex = "B" + (++_h).ToString("X"), EType = "LWPOLYLINE", Layer = "CURVE", Space = "Model", Closed = true,
            Points = new[] { new Vec2(cx - r, cy), new Vec2(cx + r, cy) },
            CurveSegments = new PolyCurveSeg[]
            {
                new PolyCurveSeg.Arc(new ProjectedArc(new Vec2(cx, cy), new Vec2(r, 0), new Vec2(0, r), Math.PI, Math.PI)),
                new PolyCurveSeg.Arc(new ProjectedArc(new Vec2(cx, cy), new Vec2(r, 0), new Vec2(0, r), 0, Math.PI)),
            },
            Bbox = new Aabb(cx - r, cy - r, cx + r, cy + r),
        };

    public static DimGeomRecord VDim(double xAnchor, double y0, double y1, double dimLineX, string? overrideText = null)
    {
        double meas = Math.Abs(y1 - y0);
        string shown = overrideText ?? DimTextParse.FormatDimensionNumber(meas);
        double? parsed = DimTextParse.ParseDimPhysicalValue(shown) ?? DimTextParse.ParseFirstNumber(shown);
        return new DimGeomRecord("D" + (++_h).ToString("X"), "DIM", new Vec2(dimLineX, 0.5 * (y0 + y1)),
            new Vec2(xAnchor, y0), new Vec2(xAnchor, y1), new Vec2(dimLineX, y1), new Vec2(0, 1), shown, meas, parsed);
    }

    /// <summary>上游 make_hdim：水平 linear（rotation=0）→ axis=(1,0)，measured=|x2−x1|。</summary>
    public static DimGeomRecord HDim(double x1, double y1, double x2, double y2, double dimLineY)
    {
        double meas = Math.Abs(x2 - x1);
        string shown = DimTextParse.FormatDimensionNumber(meas);
        double? parsed = DimTextParse.ParseDimPhysicalValue(shown) ?? DimTextParse.ParseFirstNumber(shown);
        return new DimGeomRecord("H" + (++_h).ToString("X"), "DIM", new Vec2(0.5 * (x1 + x2), dimLineY),
            new Vec2(x1, y1), new Vec2(x2, y2), new Vec2(x2, dimLineY), new Vec2(1, 0), shown, meas, parsed);
    }

    /// <summary>向上游测试 3 的 aligned 尺寸（1590-1595 行数值）。</summary>
    public static DimGeomRecord AlignedDiag()
    {
        double off = 200.0 / Math.Sqrt(2.0);
        double meas = 2.0 * off;
        string shown = DimTextParse.FormatDimensionNumber(meas);
        double? parsed = DimTextParse.ParseDimPhysicalValue(shown) ?? DimTextParse.ParseFirstNumber(shown);
        return new DimGeomRecord("AD" + (++_h).ToString("X"), "DIM", new Vec2(350, 650),
            new Vec2(500 - off, 500 - off), new Vec2(500 + off, 500 + off),
            new Vec2(500 + off - 150, 500 + off + 150),
            new Vec2(1.0 / Math.Sqrt(2.0), 1.0 / Math.Sqrt(2.0)), shown, meas, parsed);
    }
}
