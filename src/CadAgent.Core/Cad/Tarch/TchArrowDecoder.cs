// TCH_ARROW（TDbSymbArrow + TDbSymbWithText）结构化解码。
// RE 依据：docs/superpowers/specs/2026-12-26-tch-arrow-design.md §2
//   - TDbSymbArrow::dwgInFields（V10 @0x1c3774f0）：继承 TDbSymbWithText；own<6 legacy / own=6 新路；
//     text1=+0x210、p1=+0x218；text2=+0x250、p2=+0x258；poly=+0x180 ReadPoly2D。
//   - 文本位置：存储 Point3d 即文本锚点；V8 样本存 0（0,0）时按原生默认公式 0.3×字高还原。
//   - 旋转：GetTextBaseDir（type1/3 首段方向、type2 投影方向、type4 末段方向+π）减布局旋转。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchArrowTextGeom(string Text, double X, double Y, double Height, double RotationRad);
public sealed record TchArrowGeom(TchArrowTextGeom Text1, TchArrowTextGeom? Text2, int ArrowType);

public static class TchArrowDecoder
{
    public static TchArrowGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            if (ver < 1) return null;
            return ver < 7 ? DecodeLegacy(ver, r, textStream) : ver < 9 ? null : DecodeStream(ver, r, textStream);
        }
        catch
        {
            return null;
        }
    }

    private static TchArrowGeom? DecodeLegacy(int ver, TchBitReader r, byte[]? textStream)
    {
        double? d8 = ver > 1 ? TchPayloadCodec.ReadBitDouble(r) : null;
        if (ver > 1 && d8 is null) return null;
        double layoutRotation = 0.0;
        if (ver > 2)
        {
            double? d10 = TchPayloadCodec.ReadBitDouble(r);
            if (d10 is null) return null;
            layoutRotation = d10.Value;
        }
        if (ver > 3 && r.ReadBits(8) is not 0UL) return null;
        bool hasStream = textStream is { Length: > 0 };
        TchBitReader? tr = hasStream ? new TchBitReader(textStream!) : null;
        string? ReadStr() => hasStream ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);
        if (ver > 4 && !TchPayloadCodec.ReadEntityFields(r, ReadStr)) return null;
        if (ver > 5 && !TchPayloadCodec.SkipXDataMap(r, ReadStr)) return null;
        if (!TchSymbWithTextCodec.TryReadLegacy(r, out double paperHeight, out double textRotation)) return null;

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw < 2 || ownRaw > 5) return null;
        int own = (int)ownRaw;
        if (r.ReadBits(8) is not ulong arrowTypeRaw) return null;
        int arrowType = (int)arrowTypeRaw;
        string? text1 = ReadStr();
        if (text1 is null) return null;
        var p1 = TchPayloadCodec.ReadBitDoublePoint3d(r);
        if (p1 is null) return null;
        var poly = ReadPoly2D(r);
        if (poly is null) return null;
        if (own > 1 && TchPayloadCodec.ReadBitDouble(r) is null) return null;   // +0x230
        if (own > 2 && r.ReadBits(8) is null) return null;                    // +0x238
        string text2 = "";
        bool showText2 = false;
        (double X, double Y, double Z)? p2 = null;
        if (own >= 4)
        {
            if (TchPayloadCodec.ReadBitDouble(r) is null) return null;        // +0x240
            bool? show = r.ReadBit();
            if (show is null) return null;
            showText2 = show.Value;
            string? t2 = ReadStr();
            if (t2 is null) return null;
            text2 = t2;
            p2 = TchPayloadCodec.ReadBitDoublePoint3d(r);
            if (p2 is null) return null;
        }
        return Build(text1, p1.Value, text2, showText2, p2, poly.Value, arrowType,
            d8, paperHeight, textRotation, layoutRotation);
    }

    private static TchArrowGeom? DecodeStream(int ver, TchBitReader r, byte[]? textStream)
    {
        if (textStream is not { Length: > 0 }) return null;
        int ver18 = (int)(r.ReadBits(8) ?? 0);
        if (ver18 != 0x11 && ver18 != 0x12) return null;
        var tr = new TchBitReader(textStream);
        string? guid1 = TchPayloadCodec.ReadUtf16String(tr);
        if (guid1 is null || !guid1.StartsWith("{", StringComparison.Ordinal)) return null;
        int layout = TchPayloadCodec.LayoutOf(guid1);
        if (layout < 0) return null;
        (int X, int Y) = TchEncDim2Decoder.Keys(ver18, layout);
        int xor = (X >> 8) & 0xff;
        bool v10 = ver18 == 0x12;
        double? d8 = TchSymbWithTextCodec.DecNext(tr, Y, xor, v10);
        double? d10 = TchSymbWithTextCodec.DecNext(tr, Y, xor, v10);
        double? tbf = TchSymbWithTextCodec.DecNext(tr, Y, xor, v10);
        if (d8 is null || d10 is null || tbf is null || tbf.Value != 0) return null;
        if (!TchPayloadCodec.ReadEntityFields(r, () => TchPayloadCodec.ReadUtf16String(tr))) return null;
        if (!TchPayloadCodec.SkipXDataMap(r, () => TchPayloadCodec.ReadUtf16String(tr))) return null;
        string? guid2 = TchPayloadCodec.ReadUtf16String(tr);
        if (guid2 is null || !guid2.StartsWith("{", StringComparison.Ordinal)) return null;
        if (TchPayloadCodec.ReadUtf16String(tr) is null) return null;
        if (!TchSymbWithTextCodec.TryReadStreamNew(r, tr, layout, out double paperHeight, out double textRotation)) return null;

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw != 6) return null;
        int own18 = (int)(r.ReadBits(8) ?? 0);
        if (own18 != 0x11 && own18 != 0x12) return null;
        (int Xo, int Yo) = TchEncDim2Decoder.Keys(own18, layout);
        int xorO = (Xo >> 8) & 0xff;
        bool v10O = own18 == 0x12;
        double? Next() => TchSymbWithTextCodec.DecNext(tr, Yo, xorO, v10O);

        double? at = Next();
        if (at is not double atv || !double.IsFinite(atv) || atv < 0 || atv > 255 || Math.Abs(atv - Math.Round(atv)) > 1e-6)
            return null;
        int arrowType = (int)Math.Round(atv);
        string? text1 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (text1 is null) return null;
        var p1Raw = TchPayloadCodec.ReadBitDoublePoint3d(r);
        if (p1Raw is null) return null;
        var poly = ReadPoly2D(r);
        if (poly is null) return null;
        if (Next() is null) return null; // +0x230
        double? b238 = Next();
        if (b238 is null || !double.IsFinite(b238.Value) || b238.Value < 0 || b238.Value > 255
            || Math.Abs(b238.Value - Math.Round(b238.Value)) > 1e-6) return null;
        if (Next() is null) return null; // +0x240
        double? b248 = Next();
        if (b248 is null || !double.IsFinite(b248.Value)) return null;
        bool showText2 = b248.Value > 0.5;
        string? text2 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (text2 is null) return null;
        var p2Raw = TchPayloadCodec.ReadBitDoublePoint3d(r);
        if (p2Raw is null) return null;

        // 流内 Point3d 序 (Y, Z, X)。
        var p1 = (X: p1Raw.Value.Item3, Y: p1Raw.Value.Item1, Z: p1Raw.Value.Item2);
        var p2 = (X: p2Raw.Value.Item3, Y: p2Raw.Value.Item1, Z: p2Raw.Value.Item2);
        return Build(text1, p1, text2, showText2, p2, poly.Value, arrowType,
            d8, paperHeight, textRotation, d10.Value);
    }

    private readonly record struct PolyData(IReadOnlyList<(double X, double Y)> Points);

    private static PolyData? ReadPoly2D(TchBitReader r)
    {
        if (r.ReadBits(8) is null) return null; // 标志（样本恒 0）
        long? count = r.ReadBitShort();
        if (count is null || count < 0 || count > 2048) return null;
        var pts = new List<(double X, double Y)>((int)count.Value);
        for (int i = 0; i < count.Value; i++)
        {
            var pt = TchPayloadCodec.ReadRawPoint2d(r);
            if (pt is null || !double.IsFinite(pt.Value.X) || !double.IsFinite(pt.Value.Y)) return null;
            var bulge = TchPayloadCodec.ReadBitDouble(r);
            if (bulge is null || !double.IsFinite(bulge.Value)) return null; // bulge（样本恒 0，直线段）
            pts.Add(pt.Value);
        }
        return new PolyData(pts);
    }

    private static TchArrowGeom? Build(
        string text1, (double X, double Y, double Z) p1,
        string text2, bool showText2, (double X, double Y, double Z)? p2,
        PolyData poly, int arrowType,
        double? d8, double paperHeight, double textRotation, double layoutRotation)
    {
        if (poly.Points.Count < 2) return null;
        if (!double.IsFinite(paperHeight) || paperHeight <= 0) return null;
        double height = paperHeight * TchPayloadCodec.ScaleOf(d8);
        if (!double.IsFinite(height) || height <= 0) return null;
        if (!double.IsFinite(layoutRotation) || !double.IsFinite(textRotation)) return null;

        if (!double.IsFinite(p1.X) || !double.IsFinite(p1.Y)) return null;
        var (x1, y1) = ResolvePoint(p1.X, p1.Y, arrowType, poly.Points, height, p2: false);
        if (!double.IsFinite(x1) || !double.IsFinite(y1)) return null;
        double? baseDir = BaseDirection(arrowType, poly.Points, x1, y1);
        if (baseDir is null) return null;
        if (!double.IsFinite(textRotation)) return null;
        // 原生 TDbSymbArrow::ExplodeOrDraw2d 用 GetTextBaseDir 经 Wcs2Layout 归一化作为文本旋转（实测 +0x160 恒 0）。
        double total = baseDir.Value - layoutRotation;
        if (!double.IsFinite(total)) return null;
        double rotation = Normalize(total);

        var g1 = new TchArrowTextGeom(text1.TrimEnd('\0'), x1, y1, height, rotation);
        TchArrowTextGeom? g2 = null;
        if (showText2 && p2 is not null && !string.IsNullOrEmpty(text2))
        {
            if (!double.IsFinite(p2.Value.X) || !double.IsFinite(p2.Value.Y)) return null;
            var (x2, y2) = ResolvePoint(p2.Value.X, p2.Value.Y, arrowType, poly.Points, height, p2: true);
            if (!double.IsFinite(x2) || !double.IsFinite(y2)) return null;
            g2 = new TchArrowTextGeom(text2.TrimEnd('\0'), x2, y2, height, rotation);
        }
        return new TchArrowGeom(g1, g2, arrowType);
    }

    private static (double X, double Y) ResolvePoint(
        double x, double y, int arrowType, IReadOnlyList<(double X, double Y)> pts, double height, bool p2)
    {
        // V8 样本存 (0,0) 哨兵：按原生默认公式（0.3×字高）从箭头几何还原。
        if (Math.Abs(x) > 1e-9 || Math.Abs(y) > 1e-9) return (x, y);
        var p0 = pts[0];
        var pn = pts[^1];
        double mx = (p0.X + pn.X) * 0.5, my = (p0.Y + pn.Y) * 0.5;
        double dx = pn.X - p0.X, dy = pn.Y - p0.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len <= 1e-12) return (mx, my);
        double nx = -dy / len, ny = dx / len; // 左法线
        double off = 0.3 * height;
        if (arrowType == 1 && !p2)
            return (p0.X - dx / len * off, p0.Y - dy / len * off);
        if (arrowType == 3)
            return (mx - nx * off, my - ny * off);
        if (p2)
            return (mx - nx * off, my - ny * off);
        return (mx + nx * off, my + ny * off);
    }

    private static double? BaseDirection(int arrowType, IReadOnlyList<(double X, double Y)> pts, double tx, double ty)
    {
        var p0 = pts[0];
        if (arrowType == 4)
        {
            var pa = pts[^2];
            var pb = pts[^1];
            double ang = Math.Atan2(pb.Y - pa.Y, pb.X - pa.X);
            return Normalize(ang + Math.PI);
        }
        double segDx = pts[1].X - p0.X, segDy = pts[1].Y - p0.Y;
        double segAng = Math.Atan2(segDy, segDx);
        if (arrowType == 1 || arrowType == 3)
            return Normalize(segAng);
        if (arrowType == 2)
        {
            double len2 = segDx * segDx + segDy * segDy;
            if (len2 <= 1e-18) return Normalize(segAng);
            double t = ((tx - p0.X) * segDx + (ty - p0.Y) * segDy) / len2;
            if (t < 0.0)
            {
                double d0 = Dist2(tx, ty, p0.X, p0.Y);
                double d1 = Dist2(tx, ty, pts[1].X, pts[1].Y);
                return Normalize(d0 < d1 ? segAng : segAng + Math.PI);
            }
            return Normalize(segAng);
        }
        return Normalize(segAng);
    }

    private static double Dist2(double ax, double ay, double bx, double by)
    {
        double dx = ax - bx, dy = ay - by;
        return dx * dx + dy * dy;
    }

    private static double Normalize(double radians)
    {
        if (!double.IsFinite(radians)) return double.NaN;
        const double twoPi = Math.PI * 2.0;
        double r = radians % twoPi;
        if (r < 0) r += twoPi;
        if (r < 1e-12 || twoPi - r < 1e-12) return 0.0;
        return r >= twoPi ? 0.0 : r;
    }
}
