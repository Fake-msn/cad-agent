// TCH_AXIS_LABEL（TDbAxisLabelSet，非 TDbSymbWithText）结构化解码。
// RE 依据：docs/superpowers/specs/2026-12-28-tch-axislabel-design.md §2
//   - TDbAxisLabelSet::dwgInFields（V10 @0x1c22f420）：继承 TDbCurveEntity；
//     own ver ≤6 legacy / own ver=7 新路（ver18 + TDReadItem）。
//   - 轴线段 p160→p178（Point2d）、标签列表 +0x1a0（flags + 文本 + 偏移 + 可选 4 double）、
//     全局 +0x1e0/+0x1e8/+0x1f0/+0x1f8、u210/u212；f150 在 own 字节后读取。
//   - 文本渲染：标签串按轴段均匀排布（简化，见 spec §2.3 披露）。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchAxisLabelItem(
    int Flags, string Text, double Offset,
    double? D1, double? D2, double? D3, double? D4);

public sealed record TchAxisLabelText(string Text, double X, double Y, double Height, double RotationRad);

public sealed record TchAxisLabelGeom(
    int OwnVersion,
    int F150,
    double P160X,
    double P160Y,
    double P178X,
    double P178Y,
    double Bulge,
    IReadOnlyList<TchAxisLabelItem> Labels,
    double V1E0,
    double V1E8,
    double V1F0,
    double V1F8,
    int U210,
    int U212,
    double ScaleFactor,
    double PaperHeight,
    double LayoutRotation,
    IReadOnlyList<TchAxisLabelText> Texts);

public static class TchAxisLabelDecoder
{
    private const double DefaultPaperHeight = 3.5;

    public static TchAxisLabelGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            if (ver < 1) return null;
            if (ver < 7) return DecodeLegacy(ver, r, textStream);
            if (ver < 9) return null;
            return DecodeStream(ver, r, textStream);
        }
        catch
        {
            return null;
        }
    }

    private static TchAxisLabelGeom? DecodeLegacy(int ver, TchBitReader r, byte[]? textStream)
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

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw > 6) return null;
        int own = (int)ownRaw;
        int f150;
        if (own < 3)
        {
            if (r.ReadBits(8) is not ulong f150b) return null;
            f150 = (int)f150b;
        }
        else
        {
            if (r.ReadBitShort() is not long f150s) return null;
            f150 = (int)f150s;
        }
        var p160 = TchPayloadCodec.ReadRawPoint2d(r);
        var p178 = TchPayloadCodec.ReadRawPoint2d(r);
        double? bulge = TchPayloadCodec.ReadBitDouble(r);
        if (p160 is null || p178 is null || bulge is null) return null;

        int count;
        if (own < 6)
        {
            if (r.ReadBits(8) is not ulong cb || cb > 2048) return null;
            count = (int)cb;
        }
        else
        {
            if (r.ReadBitShort() is not long cs || cs < 0 || cs > 2048) return null;
            count = (int)cs;
        }
        var labels = new List<TchAxisLabelItem>(count);
        for (int i = 0; i < count; i++)
        {
            int flags;
            if (own < 3)
            {
                if (r.ReadBits(8) is not ulong fb) return null;
                flags = (int)fb;
            }
            else
            {
                if (r.ReadBitShort() is not long fs || fs < 0 || fs > 65535) return null;
                flags = (int)fs;
            }
            string? text = ReadStr()?.TrimEnd('\0');
            double? d0 = TchPayloadCodec.ReadBitDouble(r);
            if (text is null || d0 is null) return null;
            double? d1 = null, d2 = null, d3 = null, d4 = null;
            if (own > 2)
            {
                if ((flags & 0x80) != 0) { d1 = TchPayloadCodec.ReadBitDouble(r); if (d1 is null) return null; }
                if ((flags & 0x100) != 0) { d2 = TchPayloadCodec.ReadBitDouble(r); if (d2 is null) return null; }
            }
            if (own > 4)
            {
                if ((flags & 0x400) != 0) { d3 = TchPayloadCodec.ReadBitDouble(r); if (d3 is null) return null; }
                if ((flags & 0x800) != 0) { d4 = TchPayloadCodec.ReadBitDouble(r); if (d4 is null) return null; }
            }
            labels.Add(new TchAxisLabelItem(flags, text, d0.Value, d1, d2, d3, d4));
        }
        double? v1e0 = TchPayloadCodec.ReadBitDouble(r);
        double? v1e8 = TchPayloadCodec.ReadBitDouble(r);
        if (v1e0 is null || v1e8 is null) return null;
        double v1f0;
        if (own < 3) v1f0 = v1e8.Value;
        else
        {
            double? v = TchPayloadCodec.ReadBitDouble(r);
            if (v is null) return null;
            v1f0 = v.Value;
        }
        double? v1f8 = TchPayloadCodec.ReadBitDouble(r);
        if (v1f8 is null) return null;
        // own>=2 HardPointerId（句柄流，不占主/文本位）
        int u210 = 0, u212 = 0;
        if (own > 3)
        {
            if (r.ReadBitShort() is not long u) return null;
            u210 = (int)u;
        }
        if (own > 4)
        {
            if (r.ReadBitShort() is not long u) return null;
            u212 = (int)u;
        }
        return Build(own, f150, p160.Value, p178.Value, bulge.Value, labels,
            v1e0.Value, v1e8.Value, v1f0, v1f8.Value, u210, u212, d8, layoutRotation);
    }

    private static TchAxisLabelGeom? DecodeStream(int ver, TchBitReader r, byte[]? textStream)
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

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw != 7) return null;
        int own = 7;
        if (r.ReadBitShort() is not long f150s || f150s < 0 || f150s > 65535) return null;
        int f150 = (int)f150s;
        int own18 = (int)(r.ReadBits(8) ?? 0);
        if (own18 != 0x11 && own18 != 0x12) return null;
        (int Xo, int Yo) = TchEncDim2Decoder.Keys(own18, layout);
        int xorO = (Xo >> 8) & 0xff;
        bool v10O = own18 == 0x12;
        double? Next() => TchSymbWithTextCodec.DecNext(tr, Yo, xorO, v10O);

        var p160 = TchPayloadCodec.ReadRawPoint2d(r);
        var p178 = TchPayloadCodec.ReadRawPoint2d(r);
        if (p160 is null || p178 is null) return null;
        double? bulge = Next();
        double? countD = Next();
        if (bulge is null || countD is not double cv || !TryUShort(cv, out int count) || count > 2048) return null;

        var labels = new List<TchAxisLabelItem>(count);
        for (int i = 0; i < count; i++)
        {
            double? flagsD = Next();
            if (flagsD is not double fv || !TryUShort(fv, out int flags)) return null;
            string? text = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
            double? d0 = Next();
            if (text is null || d0 is null) return null;
            double? d1 = null, d2 = null, d3 = null, d4 = null;
            if ((flags & 0x80) != 0) { d1 = Next(); if (d1 is null) return null; }
            if ((flags & 0x100) != 0) { d2 = Next(); if (d2 is null) return null; }
            if ((flags & 0x400) != 0) { d3 = Next(); if (d3 is null) return null; }
            if ((flags & 0x800) != 0) { d4 = Next(); if (d4 is null) return null; }
            labels.Add(new TchAxisLabelItem(flags, text, d0.Value, d1, d2, d3, d4));
        }
        double? v1e0 = Next(), v1e8 = Next(), v1f0 = Next(), v1f8 = Next();
        double? u210d = Next(), u212d = Next();
        if (v1e0 is null || v1e8 is null || v1f0 is null || v1f8 is null
            || u210d is not double u210v || !TryUShort(u210v, out int u210)
            || u212d is not double u212v || !TryUShort(u212v, out int u212)) return null;
        return Build(own, f150, p160.Value, p178.Value, bulge.Value, labels,
            v1e0.Value, v1e8.Value, v1f0.Value, v1f8.Value, u210, u212, d8, d10.Value);
    }

    private static bool TryUShort(double v, out int b)
    {
        b = 0;
        if (!double.IsFinite(v) || v < 0 || v > 65535) return false;
        double r = Math.Round(v);
        if (Math.Abs(v - r) > 1e-6) return false;
        b = (int)r;
        return true;
    }

    private static TchAxisLabelGeom? Build(
        int own, int f150, (double X, double Y) a, (double X, double Y) b,
        double bulge, List<TchAxisLabelItem> labels,
        double v1e0, double v1e8, double v1f0, double v1f8, int u210, int u212,
        double? d8, double layoutRotation)
    {
        if (!double.IsFinite(a.X) || !double.IsFinite(a.Y) || !double.IsFinite(b.X) || !double.IsFinite(b.Y))
            return null;
        if (!double.IsFinite(bulge) || !double.IsFinite(v1e0) || !double.IsFinite(v1e8)
            || !double.IsFinite(v1f0) || !double.IsFinite(v1f8)) return null;
        if (!double.IsFinite(layoutRotation)) return null;
        foreach (TchAxisLabelItem it in labels)
        {
            if (!double.IsFinite(it.Offset)) return null;
            if (it.D1 is double x1 && !double.IsFinite(x1)) return null;
            if (it.D2 is double x2 && !double.IsFinite(x2)) return null;
            if (it.D3 is double x3 && !double.IsFinite(x3)) return null;
            if (it.D4 is double x4 && !double.IsFinite(x4)) return null;
        }
        double scale = TchPayloadCodec.ScaleOf(d8);
        double height = DefaultPaperHeight * scale;
        if (!double.IsFinite(height) || height <= 0) return null;
        if (!TchPayloadCodec.TryNormalizeAngle(layoutRotation, out double rotation)) return null;

        var texts = new List<TchAxisLabelText>(labels.Count);
        int n = labels.Count;
        for (int i = 0; i < n; i++)
        {
            double t = n == 1 ? 0.5 : (double)i / (n - 1);
            double x = a.X + (b.X - a.X) * t;
            double y = a.Y + (b.Y - a.Y) * t;
            if (!double.IsFinite(x) || !double.IsFinite(y)) return null;
            if (string.IsNullOrWhiteSpace(labels[i].Text)) continue;
            texts.Add(new TchAxisLabelText(labels[i].Text, x, y, height, rotation));
        }
        return new TchAxisLabelGeom(own, f150, a.X, a.Y, b.X, b.Y, bulge, labels,
            v1e0, v1e8, v1f0, v1f8, u210, u212, scale, DefaultPaperHeight, layoutRotation, texts);
    }
}
