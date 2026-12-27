// TCH_DRAWINGINDEX（TDbSymbDrawingIndex + TDbSymbWithText）结构化解码。
// RE 依据：docs/superpowers/specs/2026-12-27-tch-drawingindex-design.md §2
//   - TDbSymbDrawingIndex::dwgInFields（V10 @0x1c378210）：继承 TDbSymbWithText；
//     own ver ≤2 legacy 直读 / ver=3 新路（ver18 + TDReadItem）。
//   - 文本：IndexLabel +0x1a8、DrawingLabel +0x1b0、ScaleText +0x1c8（默认 "1:100"）；
//     IsDrawScale +0x1b9；ScaleText 高度 +0x1d0、XDist +0x1d8；中心 +0x178 为 Point2d。
//   - XDataMap（T20d1/T20d3 图名等）在 5 标本均为空，本批不渲染图名分支（见 spec 边界）。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchDrawingIndexText(
    string Role, string Text, double X, double Y, double Height, double RotationRad);

public sealed record TchDrawingIndexGeom(
    string IndexLabel,
    string DrawingLabel,
    string ScaleText,
    double CenterX,
    double CenterY,
    double PaperHeight,
    double ScaleFactor,
    double LayoutRotation,
    double TextRotation,
    double ScaleHeightRaw,
    double ScaleXDistRaw,
    bool IsDrawScale,
    int OldStyle,
    double D190,
    double D1A0,
    double D1E0,
    double D198,
    IReadOnlyList<TchDrawingIndexText> Texts);

public static class TchDrawingIndexDecoder
{
    public const string RoleIndex = "INDEX";
    public const string RoleDrawing = "DRAWING";
    public const string RoleScale = "SCALE";

    public static TchDrawingIndexGeom? Decode(byte[]? main, byte[]? textStream)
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

    private static TchDrawingIndexGeom? DecodeLegacy(int ver, TchBitReader r, byte[]? textStream)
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

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw > 2) return null;
        int own = (int)ownRaw;
        var center = TchPayloadCodec.ReadRawPoint2d(r);
        if (center is null) return null;
        double? d190 = TchPayloadCodec.ReadBitDouble(r);
        double? d1a0 = TchPayloadCodec.ReadBitDouble(r);
        if (d190 is null || d1a0 is null) return null;
        string? indexLabel = ReadStr()?.TrimEnd('\0');
        string? drawingLabel = ReadStr()?.TrimEnd('\0');
        if (indexLabel is null || drawingLabel is null) return null;

        string scaleText;
        double d1d0, d1d8, d1e0 = 0.0;
        int b1b9, b1b8;
        if (own < 2)
        {
            scaleText = "1:100";
            d1d0 = 3.5;
            b1b9 = 0;
            d1d8 = d190.Value * 9.0 / 7.0;
            b1b8 = 2;
        }
        else
        {
            string? s = ReadStr()?.TrimEnd('\0');
            if (s is null) return null;
            scaleText = s;
            double? h = TchPayloadCodec.ReadBitDouble(r);
            double? xd = TchPayloadCodec.ReadBitDouble(r);
            if (h is null || xd is null) return null;
            d1d0 = h.Value;
            d1d8 = xd.Value;
            if (r.ReadBits(8) is not ulong isScaleRaw) return null;
            if (r.ReadBits(8) is not ulong oldStyleRaw) return null;
            b1b9 = (int)isScaleRaw;
            b1b8 = (int)oldStyleRaw;
            double? e0 = TchPayloadCodec.ReadBitDouble(r);
            if (e0 is null) return null;
            d1e0 = e0.Value;
        }
        return Build(indexLabel, drawingLabel, scaleText, center.Value.X, center.Value.Y,
            paperHeight, d8, layoutRotation, textRotation, d1d0, d1d8, b1b9 != 0, b1b8,
            d190.Value, d1a0.Value, d1e0, 0.0);
    }

    private static TchDrawingIndexGeom? DecodeStream(int ver, TchBitReader r, byte[]? textStream)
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

        if (!TchSymbWithTextCodec.TryReadStreamNew(r, tr, layout, out double paperHeight, out double textRotation))
            return null;

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw != 3) return null;
        int own18 = (int)(r.ReadBits(8) ?? 0);
        if (own18 != 0x11 && own18 != 0x12) return null;
        (int Xo, int Yo) = TchEncDim2Decoder.Keys(own18, layout);
        int xorO = (Xo >> 8) & 0xff;
        bool v10O = own18 == 0x12;
        double? Next() => TchSymbWithTextCodec.DecNext(tr, Yo, xorO, v10O);

        var center = TchPayloadCodec.ReadRawPoint2d(r);
        if (center is null) return null;
        double? d190 = Next();
        double? d1a0 = Next();
        string? indexLabel = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        string? drawingLabel = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        string? scaleText = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (d190 is null || d1a0 is null || indexLabel is null || drawingLabel is null || scaleText is null)
            return null;
        double? d1d0 = Next();
        double? d1d8 = Next();
        double? b1b9 = Next();
        double? b1b8 = Next();
        double? d1e0 = Next();
        double? d198 = Next();
        if (d1d0 is null || d1d8 is null || b1b9 is null || b1b8 is null || d1e0 is null || d198 is null)
            return null;
        if (!TryByte(b1b9.Value, out int isScale) || !TryByte(b1b8.Value, out int oldStyle)) return null;
        return Build(indexLabel, drawingLabel, scaleText, center.Value.X, center.Value.Y,
            paperHeight, d8, d10.Value, textRotation, d1d0.Value, d1d8.Value,
            isScale != 0, oldStyle, d190.Value, d1a0.Value, d1e0.Value, d198.Value);
    }

    private static bool TryByte(double v, out int b)
    {
        b = 0;
        if (!double.IsFinite(v) || v < 0 || v > 255) return false;
        double r = Math.Round(v);
        if (Math.Abs(v - r) > 1e-6) return false;
        b = (int)r;
        return true;
    }

    private static TchDrawingIndexGeom? Build(
        string indexLabel, string drawingLabel, string scaleText,
        double cx, double cy, double paperHeight, double? d8,
        double layoutRotation, double textRotation,
        double d1d0, double d1d8, bool isDrawScale, int oldStyle,
        double d190, double d1a0, double d1e0, double d198)
    {
        if (!double.IsFinite(cx) || !double.IsFinite(cy)) return null;
        if (!double.IsFinite(paperHeight) || paperHeight <= 0) return null;
        if (!double.IsFinite(layoutRotation) || !double.IsFinite(textRotation)) return null;
        if (!double.IsFinite(d1d0) || !double.IsFinite(d1d8)) return null;
        if (!double.IsFinite(d190) || !double.IsFinite(d1a0) || !double.IsFinite(d1e0) || !double.IsFinite(d198))
            return null;
        double scale = TchPayloadCodec.ScaleOf(d8);
        double height = paperHeight * scale;
        if (!double.IsFinite(height) || height <= 0) return null;
        double total = layoutRotation + textRotation;
        if (!TchPayloadCodec.TryNormalizeAngle(total, out double rotation)) return null;

        var texts = new List<TchDrawingIndexText>();
        bool hasIndex = !string.IsNullOrWhiteSpace(indexLabel);
        bool hasDrawing = !string.IsNullOrWhiteSpace(drawingLabel);
        if (hasIndex)
        {
            double y = hasDrawing ? cy + height * 0.5 : cy;
            texts.Add(new TchDrawingIndexText(RoleIndex, indexLabel, cx, y, height, rotation));
        }
        if (hasDrawing)
        {
            texts.Add(new TchDrawingIndexText(RoleDrawing, drawingLabel, cx, cy - height * 0.5, height, rotation));
        }
        if (isDrawScale && !string.IsNullOrWhiteSpace(scaleText))
        {
            double scaleHeight = d1d0 * scale;
            double scaleX = d1d8 * scale;
            double sx = cx + Math.Cos(layoutRotation) * scaleX;
            double sy = cy + Math.Sin(layoutRotation) * scaleX;
            if (!double.IsFinite(scaleHeight) || scaleHeight <= 0) return null;
            if (!double.IsFinite(sx) || !double.IsFinite(sy)) return null;
            texts.Add(new TchDrawingIndexText(RoleScale, scaleText, sx, sy, scaleHeight, rotation));
        }
        return new TchDrawingIndexGeom(indexLabel, drawingLabel, scaleText,
            cx, cy, paperHeight, scale, layoutRotation, textRotation,
            d1d0, d1d8, isDrawScale, oldStyle, d190, d1a0, d1e0, d198, texts);
    }
}
