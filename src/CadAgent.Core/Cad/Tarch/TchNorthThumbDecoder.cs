// TCH_NORTHTHUMB（TDbSymbNorthThumb）结构化解码。
// RE 依据：docs/superpowers/specs/2026-12-28-tch-nonvisible-text-design.md §2
//   - TDbSymbNorthThumb::dwgInFields（V10 @0x1c379d50）：继承 TDbCurveEntity；own<3 legacy
//     （p150 Point2d、d168/d170、own≥2 v180/u188/Text/p198；own<2 默认 v180=5,u188=7,Text=""），
//     own=3 新路（ver18 + TDReadItem：p150 主数据流 raw、d168/d170/v180/u188 文本流加密数、
//     Text UTF-16、p198 主数据流 raw）。
//   - 两标本（arch-s1 V8 / arch-s3 legacy）文本串均为空：北向符号无可见文本，仅解码记录。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchNorthThumbGeom(
    int OwnVersion,
    double X,
    double Y,
    double D168,
    double D170,
    double V180,
    int U188,
    string Text,
    double? P198X,
    double? P198Y,
    double ScaleFactor,
    double PaperHeight,
    double LayoutRotation,
    double RotationRad);

public static class TchNorthThumbDecoder
{
    private const double DefaultPaperHeight = 3.5;

    public static TchNorthThumbGeom? Decode(byte[]? main, byte[]? textStream)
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

    private static TchNorthThumbGeom? DecodeLegacy(int ver, TchBitReader r, byte[]? textStream)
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

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw < 1 || ownRaw > 2) return null;
        int own = (int)ownRaw;
        var p150 = TchPayloadCodec.ReadRawPoint2d(r);
        double? d168 = TchPayloadCodec.ReadBitDouble(r);
        double? d170 = TchPayloadCodec.ReadBitDouble(r);
        if (p150 is null || d168 is null || d170 is null) return null;
        double v180 = 5.0;
        int u188 = 7;
        string text = "";
        double? p198x = null, p198y = null;
        if (own >= 2)
        {
            // HardPointerId（句柄流，不占主/文本位）
            double? v = TchPayloadCodec.ReadBitDouble(r);
            if (v is null) return null;
            v180 = v.Value;
            if (r.ReadBitShort() is not long u) return null;
            u188 = (int)u;
            string? s = ReadStr()?.TrimEnd('\0');
            if (s is null) return null;
            text = s;
            var p198 = TchPayloadCodec.ReadRawPoint2d(r);
            if (p198 is null) return null;
            p198x = p198.Value.X;
            p198y = p198.Value.Y;
        }
        return Build(own, p150.Value, d168.Value, d170.Value, v180, u188, text, p198x, p198y, d8, layoutRotation);
    }

    private static TchNorthThumbGeom? DecodeStream(int ver, TchBitReader r, byte[]? textStream)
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

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw != 3) return null;
        int own18 = (int)(r.ReadBits(8) ?? 0);
        if (own18 != 0x11 && own18 != 0x12) return null;
        (int Xo, int Yo) = TchEncDim2Decoder.Keys(own18, layout);
        int xorO = (Xo >> 8) & 0xff;
        bool v10O = own18 == 0x12;
        double? Next() => TchSymbWithTextCodec.DecNext(tr, Yo, xorO, v10O);

        var p150 = TchPayloadCodec.ReadRawPoint2d(r);
        double? d168 = Next();
        double? d170 = Next();
        double? v180 = Next();
        double? u188d = Next();
        string? text = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        var p198 = TchPayloadCodec.ReadRawPoint2d(r);
        if (p150 is null || d168 is null || d170 is null || v180 is null || u188d is not double uv
            || !TryUShort(uv, out int u188) || text is null || p198 is null) return null;
        return Build(3, p150.Value, d168.Value, d170.Value, v180.Value, u188, text,
            p198.Value.X, p198.Value.Y, d8, d10.Value);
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

    private static TchNorthThumbGeom? Build(
        int own, (double X, double Y) p, double d168, double d170, double v180, int u188,
        string text, double? p198x, double? p198y, double? d8, double layoutRotation)
    {
        if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) return null;
        if (!double.IsFinite(d168) || !double.IsFinite(d170) || !double.IsFinite(v180)) return null;
        if (p198x is double ex && !double.IsFinite(ex)) return null;
        if (p198y is double ey && !double.IsFinite(ey)) return null;
        if (!double.IsFinite(layoutRotation)) return null;
        double scale = TchPayloadCodec.ScaleOf(d8);
        double height = DefaultPaperHeight * scale;
        if (!double.IsFinite(height) || height <= 0) return null;
        if (!TchPayloadCodec.TryNormalizeAngle(layoutRotation, out double rotation)) return null;
        return new TchNorthThumbGeom(own, p.X, p.Y, d168, d170, v180, u188, text,
            p198x, p198y, scale, DefaultPaperHeight, layoutRotation, rotation);
    }
}
