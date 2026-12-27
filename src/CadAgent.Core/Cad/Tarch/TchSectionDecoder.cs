// TCH_SYMB_SECTION（TDbSymbSection + TDbSymbWithText）结构化解码。
// RE 依据：docs/superpowers/specs/2026-12-26-tch-section-design.md §2
//   - TDbSymbSection::dwgInFields（V10 @0x1c37a0e0）：继承 TDbSymbWithText；
//     text1=+0x218、双端位置 +0x220/+0x238；own<3 legacy（实测 1）/ own>=3 新路（实测 3）。
//   - ExplodeOrDraw2d 将 text1 分别画在 +0x220 与 +0x238 两个位置（对齐 5 居中）。
//   - V8 新路存局部偏移（近 0）：以 GetDefaultTextLocation（默认点=端点+极距，极距=字高+6×比例）为基+偏移还原。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchSectionGeom(string Text, double X1, double Y1, double X2, double Y2, double Height, double RotationRad);

public static class TchSectionDecoder
{
    public static TchSectionGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            if (ver < 1) return null;
            return ver < 7 ? DecodeLegacy(ver, r, textStream) : ver < 9 ? null : DecodeStream(ver, r, textStream);
        }
        catch { return null; }
    }

    private static TchSectionGeom? DecodeLegacy(int ver, TchBitReader r, byte[]? textStream)
    {
        double? d8 = ver > 1 ? TchPayloadCodec.ReadBitDouble(r) : null;
        if (ver > 1 && d8 is null) return null;
        double layoutRotation = 0.0;
        if (ver > 2)
        {
            var d10 = TchPayloadCodec.ReadBitDouble(r);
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

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw < 1 || ownRaw > 2) return null; // legacy 实测 1；own>=3 新路
        int own = (int)ownRaw;
        if (r.ReadBits(8) is not ulong flagRaw) return null;
        byte flag = (byte)flagRaw;
        if (TchPayloadCodec.ReadBitDouble(r) is null) return null; // d210 头方向
        if (r.ReadBits(8) is not ulong pcRaw || pcRaw > 2048) return null;
        var poly = ReadPoints(r, (int)pcRaw);
        if (poly is null) return null;
        string? text1 = ReadStr()?.TrimEnd('\0');
        if (text1 is null) return null;
        var loc1 = TchPayloadCodec.ReadRawPoint2d(r);
        var loc2 = TchPayloadCodec.ReadRawPoint2d(r);
        if (loc1 is null || loc2 is null) return null;
        if (own >= 2)
        {
            if (ReadStr() is null) return null; // text2/index 本批不渲染（标本空）
            if (TchPayloadCodec.ReadRawPoint2d(r) is null) return null;
            if (TchPayloadCodec.ReadRawPoint2d(r) is null) return null;
            if (TchPayloadCodec.ReadBitDouble(r) is null) return null;
            if (r.ReadBitShort() is null) return null;
            if (TchPayloadCodec.ReadBitDouble(r) is null) return null;
            if (TchPayloadCodec.ReadBitDouble(r) is null) return null;
        }
        return Build(text1, loc1.Value, loc2.Value, poly, flag, 0, 0,
            d8, paperHeight, textRotation, layoutRotation, isV8: false);
    }

    private static TchSectionGeom? DecodeStream(int ver, TchBitReader r, byte[]? textStream)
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
        int xor = (X >> 8) & 0xff; bool v10 = ver18 == 0x12;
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

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw != 3) return null;
        int own18 = (int)(r.ReadBits(8) ?? 0);
        if (own18 != 0x11 && own18 != 0x12) return null;
        (int Xo, int Yo) = TchEncDim2Decoder.Keys(own18, layout);
        int xorO = (Xo >> 8) & 0xff; bool v10O = own18 == 0x12;
        double? Next() => TchSymbWithTextCodec.DecNext(tr, Yo, xorO, v10O);
        int? ByteOf(double? v)
        {
            if (v is not double d || !double.IsFinite(d) || d < 0 || d > 255) return null;
            double rq = Math.Round(d);
            return Math.Abs(d - rq) > 1e-6 ? null : (int)rq;
        }

        int? flag = ByteOf(Next());
        double? d210 = Next();
        int? pcnt = ByteOf(Next());
        if (flag is null || d210 is null || pcnt is null) return null;
        var poly = ReadPoints(r, pcnt.Value);
        if (poly is null) return null;
        string? text1 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (text1 is null) return null;
        var loc1 = TchPayloadCodec.ReadRawPoint2d(r);
        var loc2 = TchPayloadCodec.ReadRawPoint2d(r);
        if (loc1 is null || loc2 is null) return null;
        if (TchPayloadCodec.ReadUtf16String(tr) is null) return null; // text2/index（标本空）
        if (TchPayloadCodec.ReadRawPoint2d(r) is null) return null;
        if (TchPayloadCodec.ReadRawPoint2d(r) is null) return null;
        double? d290 = Next(), us = Next(), d298 = Next(), tailAngle = Next(), lcntRaw = Next();
        if (d290 is null || us is null || d298 is null || tailAngle is null) return null;
        if (ByteOf(lcntRaw) is not int lcnt) return null;
        var lpts = ReadPoints(r, lcnt);
        if (lpts is null) return null;
        if (Next() is null || Next() is null || Next() is null || ByteOf(Next()) is null || Next() is null) return null;
        return Build(text1, loc1.Value, loc2.Value, poly, flag.Value, d210.Value, tailAngle.Value,
            d8, paperHeight, textRotation, d10.Value, isV8: true);
    }

    private static List<(double X, double Y)>? ReadPoints(TchBitReader r, int count)
    {
        if (count < 0 || count > 2048) return null;
        var pts = new List<(double X, double Y)>(count);
        for (int i = 0; i < count; i++)
        {
            var p = TchPayloadCodec.ReadRawPoint2d(r);
            if (p is null || !double.IsFinite(p.Value.X) || !double.IsFinite(p.Value.Y)) return null;
            pts.Add(p.Value);
        }
        return pts;
    }

    private static TchSectionGeom? Build(
        string text, (double X, double Y) loc1, (double X, double Y) loc2,
        List<(double X, double Y)> poly, int flag, double d210, double d298,
        double? d8, double paperHeight, double textRotation, double layoutRotation, bool isV8)
    {
        if (poly.Count < 2) return null;
        if (!double.IsFinite(paperHeight) || paperHeight <= 0) return null;
        double scale = TchPayloadCodec.ScaleOf(d8);
        double height = paperHeight * scale;
        if (!double.IsFinite(height) || height <= 0) return null;
        if (!double.IsFinite(layoutRotation) || !double.IsFinite(textRotation)) return null;

        if (isV8)
        {
            double dist = height + (flag != 0 ? 6.0 * scale : 0.0);
            var head = poly[0];
            var tail = poly[^1];
            double a1 = d210;
            double a2 = d298; // V8 尾向角字段 +0x2a8（样本与 d210 一致）
            loc1 = (head.X + Math.Cos(a1) * dist + loc1.X, head.Y + Math.Sin(a1) * dist + loc1.Y);
            loc2 = (tail.X + Math.Cos(a2) * dist + loc2.X, tail.Y + Math.Sin(a2) * dist + loc2.Y);
        }
        if (!double.IsFinite(loc1.X) || !double.IsFinite(loc1.Y) || !double.IsFinite(loc2.X) || !double.IsFinite(loc2.Y))
            return null;
        double total = layoutRotation + textRotation;
        if (!TchPayloadCodec.TryNormalizeAngle(total, out double rotation)) return null;
        return new TchSectionGeom(text, loc1.X, loc1.Y, loc2.X, loc2.Y, height, rotation);
    }
}
