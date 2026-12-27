// TCH_ELEVATION（TDbSymbElevation + TDbSymbWithText）结构化解码。
// RE 依据：docs/superpowers/specs/2026-12-26-tch-elevation-design.md §2
//   - TDbSymbWithText common head（TchSymbWithTextCodec：纸面字高 + 文本旋转）
//   - TDbSymbElevation::dwgInFields（V10 @0x1c378590）：own ver 2..4 直读 / ver 5 新路；
//     flags + Point2d 锚点（主数据流 raw 点对）+ 文本 + 数值 + 可选点/文本；own<2 未观测 fail-closed。

namespace CadAgent.Core.Cad.Tarch;

public static class TchElevationDecoder
{
    public static TchTextGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            if (ver < 1) return null;
            if (ver < 7) return DecodeLegacy(ver, r, textStream);
            if (ver < 9) return null;
            return DecodeStreamGeneration(ver, r, textStream);
        }
        catch
        {
            return null;
        }
    }

    private static TchTextGeom? DecodeLegacy(int ver, TchBitReader r, byte[]? textStream)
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

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw < 2 || ownRaw > 4) return null;
        int own = (int)ownRaw;
        if (r.ReadBits(8) is not ulong flagsRaw) return null;
        byte flags = (byte)flagsRaw;
        (double X, double Y)? anchor = TchPayloadCodec.ReadRawPoint2d(r);
        if (anchor is null) return null;
        string? text1 = ReadStr()?.TrimEnd('\0');
        if (text1 is null) return null;
        if (TchPayloadCodec.ReadBitDouble(r) is null) return null; // +0x1a0
        if ((flags & 4) != 0 && TchPayloadCodec.ReadBitDouble(r) is null) return null;
        if ((flags & 8) != 0 && TchPayloadCodec.ReadBitDouble(r) is null) return null;
        if (TchPayloadCodec.ReadBitDouble(r) is null) return null; // +0x1b8
        if (r.ReadBits(8) is null) return null; // +0x1d8
        if (TchPayloadCodec.ReadRawPoint2d(r) is null) return null; // temp1
        if (TchPayloadCodec.ReadRawPoint2d(r) is null) return null; // temp2
        if (ReadStr() is null) return null; // +0x1e0
        if (own >= 4 && r.ReadBits(8) is null) return null; // +0x200
        return Build(text1, anchor.Value.X, anchor.Value.Y, paperHeight, d8, layoutRotation, textRotation);
    }

    private static TchTextGeom? DecodeStreamGeneration(int ver, TchBitReader r, byte[]? textStream)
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
        double layoutRotation = d10.Value;

        if (!TchPayloadCodec.ReadEntityFields(r, () => TchPayloadCodec.ReadUtf16String(tr))) return null;
        if (!TchPayloadCodec.SkipXDataMap(r, () => TchPayloadCodec.ReadUtf16String(tr))) return null;
        string? guid2 = TchPayloadCodec.ReadUtf16String(tr);
        if (guid2 is null || !guid2.StartsWith("{", StringComparison.Ordinal)) return null;
        if (TchPayloadCodec.ReadUtf16String(tr) is null) return null;

        if (!TchSymbWithTextCodec.TryReadStreamNew(r, tr, layout, out double paperHeight, out double textRotation))
            return null;

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw != 5) return null;
        int own18 = (int)(r.ReadBits(8) ?? 0);
        if (own18 != 0x11 && own18 != 0x12) return null;
        (int Xo, int Yo) = TchEncDim2Decoder.Keys(own18, layout);
        int xorO = (Xo >> 8) & 0xff;
        bool v10O = own18 == 0x12;
        double? Next() => TchSymbWithTextCodec.DecNext(tr, Yo, xorO, v10O);

        double? flagsD = Next();
        if (flagsD is not double fd || !double.IsFinite(fd) || fd < 0 || fd > 255) return null;
        double flagsRounded = Math.Round(fd);
        if (Math.Abs(fd - flagsRounded) > 1e-6) return null;
        int flags = (int)flagsRounded;
        (double X, double Y)? anchor = TchPayloadCodec.ReadRawPoint2d(r);
        if (anchor is null) return null;
        string? text1 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (text1 is null) return null;
        if (Next() is null) return null; // +0x1a0
        if ((flags & 4) != 0 && Next() is null) return null;
        if ((flags & 8) != 0 && Next() is null) return null;
        if (Next() is null) return null; // +0x1b8
        if (Next() is null) return null; // +0x1d8
        if (TchPayloadCodec.ReadRawPoint2d(r) is null) return null; // temp1
        if (TchPayloadCodec.ReadRawPoint2d(r) is null) return null; // temp2
        if (TchPayloadCodec.ReadUtf16String(tr) is null) return null; // +0x1e0
        if (Next() is null) return null; // +0x200

        return Build(text1, anchor.Value.X, anchor.Value.Y, paperHeight, d8, layoutRotation, textRotation);
    }

    private static TchTextGeom? Build(
        string text, double x, double y, double paperHeight, double? d8,
        double layoutRotation, double textRotation)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) return null;
        double rotationSum = layoutRotation + textRotation;
        if (!TchPayloadCodec.TryNormalizeAngle(rotationSum, out double rotation)) return null;
        double height = paperHeight * TchPayloadCodec.ScaleOf(d8);
        if (!double.IsFinite(height) || height <= 0) return null;
        return new TchTextGeom(text, x, y, height, rotation);
    }
}
