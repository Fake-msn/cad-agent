// TCH_COORD（TDbSymbCoord + TDbSymbWithText）结构化解码。
// RE 依据：docs/superpowers/specs/2026-12-28-tch-coord-design.md §2
//   - TDbSymbCoord::dwgInFields（V10 @0x1c377c80）：继承 TDbSymbWithText；own ver 2..6 legacy；
//     b178（精度高半字节 + IsAB 低位）、b179（象限）、p180 测量点、p198 显示坐标值、p1b0 引线拐点；
//     own≥4 d1d0、own≥5 d1d8、own≥6 f8/p1e0/TextNumber。
//   - 文本：GetText 以 p198.x/p198.y 按精度格式化为 "X=.../Y=..."（IsAB 时 "A=.../B=..."）。
//   - 新路（outer ver≥7 / own=7）无标本：本批 fail-closed（见 spec 边界）。

using System.Globalization;

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchCoordText(string Text, double X, double Y, double Height, double RotationRad);

public sealed record TchCoordGeom(
    int OwnVersion,
    int B178,
    int B179,
    bool IsAB,
    int Precision,
    double P180X,
    double P180Y,
    double P198X,
    double P198Y,
    double P1B0X,
    double P1B0Y,
    int C8,
    double D1D0,
    double D1D8,
    int F8,
    double? P1E0X,
    double? P1E0Y,
    string TextNumber,
    string Text1,
    string Text2,
    double ScaleFactor,
    double PaperHeight,
    double LayoutRotation,
    double TextRotation,
    IReadOnlyList<TchCoordText> Texts);

public static class TchCoordDecoder
{
    public static TchCoordGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            if (ver < 1) return null;
            if (ver < 7) return DecodeLegacy(ver, r, textStream);
            return null; // 新路（ver≥7）无标本 fail-closed
        }
        catch
        {
            return null;
        }
    }

    private static TchCoordGeom? DecodeLegacy(int ver, TchBitReader r, byte[]? textStream)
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

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw < 2 || ownRaw > 6) return null;
        int own = (int)ownRaw;
        if (r.ReadBits(8) is not ulong b178Raw) return null;
        if (r.ReadBits(8) is not ulong b179Raw) return null;
        var p180 = TchPayloadCodec.ReadRawPoint2d(r);
        var p198 = TchPayloadCodec.ReadRawPoint2d(r);
        var p1b0 = TchPayloadCodec.ReadRawPoint2d(r);
        if (p180 is null || p198 is null || p1b0 is null) return null;
        int c8 = 0;
        if (own > 2)
        {
            if (r.ReadBits(8) is not ulong c8Raw) return null;
            c8 = (int)c8Raw;
        }
        double d1d0 = -1000.0;
        if (own >= 4)
        {
            double? v = TchPayloadCodec.ReadBitDouble(r);
            if (v is null) return null;
            d1d0 = v.Value;
        }
        double d1d8 = 100000.0;
        if (own >= 5)
        {
            double? v = TchPayloadCodec.ReadBitDouble(r);
            if (v is null) return null;
            d1d8 = v.Value;
        }
        int f8 = 0;
        double? p1e0x = null, p1e0y = null;
        string textNumber = "";
        if (own >= 6)
        {
            if (r.ReadBits(8) is not ulong f8Raw) return null;
            f8 = (int)f8Raw;
            var p1e0 = TchPayloadCodec.ReadRawPoint2d(r);
            string? s = ReadStr()?.TrimEnd('\0');
            if (p1e0 is null || s is null) return null;
            p1e0x = p1e0.Value.X;
            p1e0y = p1e0.Value.Y;
            textNumber = s;
        }
        return Build(own, (int)b178Raw, (int)b179Raw, p180.Value, p198.Value, p1b0.Value,
            c8, d1d0, d1d8, f8, p1e0x, p1e0y, textNumber,
            paperHeight, d8, layoutRotation, textRotation);
    }

    private static TchCoordGeom? Build(
        int own, int b178, int b179, (double X, double Y) p180, (double X, double Y) p198,
        (double X, double Y) p1b0, int c8, double d1d0, double d1d8, int f8,
        double? p1e0x, double? p1e0y, string textNumber,
        double paperHeight, double? d8, double layoutRotation, double textRotation)
    {
        if (b178 < 0 || b178 > 255 || b179 < 0 || b179 > 255) return null;
        if (!double.IsFinite(p180.X) || !double.IsFinite(p180.Y)) return null;
        if (!double.IsFinite(p198.X) || !double.IsFinite(p198.Y)) return null;
        if (!double.IsFinite(p1b0.X) || !double.IsFinite(p1b0.Y)) return null;
        if (!double.IsFinite(d1d0) || !double.IsFinite(d1d8)) return null;
        if (p1e0x is double ex && !double.IsFinite(ex)) return null;
        if (p1e0y is double ey && !double.IsFinite(ey)) return null;
        if (!double.IsFinite(paperHeight) || paperHeight <= 0) return null;
        if (!double.IsFinite(layoutRotation) || !double.IsFinite(textRotation)) return null;
        double scale = TchPayloadCodec.ScaleOf(d8);
        double height = paperHeight * scale;
        if (!double.IsFinite(height) || height <= 0) return null;
        if (!TchPayloadCodec.TryNormalizeAngle(layoutRotation + textRotation, out double rotation)) return null;

        int precision = (b178 >> 4) & 0xF;
        bool isAB = (b178 & 1) != 0;
        string fmt = "F" + precision.ToString(CultureInfo.InvariantCulture);
        string text1 = (isAB ? "A=" : "X=") + p198.X.ToString(fmt, CultureInfo.InvariantCulture);
        string text2 = (isAB ? "B=" : "Y=") + p198.Y.ToString(fmt, CultureInfo.InvariantCulture);
        var texts = new List<TchCoordText>(2)
        {
            new(text1, p1b0.X, p1b0.Y + height * 0.5, height, rotation),
            new(text2, p1b0.X, p1b0.Y - height * 0.5, height, rotation),
        };
        return new TchCoordGeom(own, b178, b179, isAB, precision,
            p180.X, p180.Y, p198.X, p198.Y, p1b0.X, p1b0.Y,
            c8, d1d0, d1d8, f8, p1e0x, p1e0y, textNumber,
            text1, text2, scale, paperHeight, layoutRotation, textRotation, texts);
    }
}
