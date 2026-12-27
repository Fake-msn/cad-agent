// TCH_INDEXPOINTER（TDbSymbIndexPointer + TDbSymbWithText）结构化解码。
// RE 依据：docs/superpowers/specs/2026-12-28-tch-indexpointer-design.md §2
//   - TDbSymbIndexPointer::dwgInFields（V10 @0x1c378a60）：继承 TDbSymbWithText；
//     own ver ≤4 legacy / own ver=5 新路（ver18 + TDReadItem）。
//   - 文本：UpText +0x1c8、Text2/Down +0x1d0、IndexLabel +0x1d8、DrawingLabel +0x1e0、Text3 +0x318；
//     列表 +0x228（DrawingLabel 列表）/ +0x1e8（IndexLabel 列表）；p1=+0x180、p2=+0x198。
//     Up/Down 为空时仍绘制基础索引（INDEX/DRAWING）；列表项为附加索引对。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchIndexPointerText(
    string Role, string Text, double X, double Y, double Height, double RotationRad);

public sealed record TchIndexPointerGeom(
    int PointIndexStyle,
    double P1X,
    double P1Y,
    double P2X,
    double P2Y,
    double RadiusRaw,
    double TextBaseLenRaw,
    double Aux1C0Raw,
    double BaseLen2Raw,
    string IndexLabel,
    string DrawingLabel,
    string UpText,
    string DownText,
    string Text3,
    IReadOnlyList<string> SubDrawings,
    IReadOnlyList<string> SubIndexes,
    int Style270,
    double PaperHeight,
    double ScaleFactor,
    double LayoutRotation,
    double TextRotation,
    IReadOnlyList<TchIndexPointerText> Texts);

public static class TchIndexPointerDecoder
{
    public const string RoleUp = "UP";
    public const string RoleDown = "DOWN";
    public const string RoleIndex = "INDEX";
    public const string RoleDrawing = "DRAWING";
    public const string RoleSubIndex = "SUB_INDEX";
    public const string RoleSubDrawing = "SUB_DRAWING";
    public const string RoleText3 = "TEXT3";

    public static TchIndexPointerGeom? Decode(byte[]? main, byte[]? textStream)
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

    private static TchIndexPointerGeom? DecodeLegacy(int ver, TchBitReader r, byte[]? textStream)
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

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw > 4) return null;
        int own = (int)ownRaw;
        if (r.ReadBits(8) is not ulong pidxRaw) return null;
        int pidx = (int)pidxRaw;
        var p1 = TchPayloadCodec.ReadRawPoint2d(r);
        var p2 = TchPayloadCodec.ReadRawPoint2d(r);
        double? v1b0 = TchPayloadCodec.ReadBitDouble(r);
        double? v1b8 = TchPayloadCodec.ReadBitDouble(r);
        double? v1c0 = TchPayloadCodec.ReadBitDouble(r);
        if (p1 is null || p2 is null || v1b0 is null || v1b8 is null || v1c0 is null) return null;
        string? index = ReadStr()?.TrimEnd('\0');
        string? drawing = ReadStr()?.TrimEnd('\0');
        string? up = ReadStr()?.TrimEnd('\0');
        string? down = ReadStr()?.TrimEnd('\0');
        if (index is null || drawing is null || up is null || down is null) return null;

        var list1 = new List<string>();
        var list2 = new List<string>();
        if (own > 1)
        {
            if (r.ReadBits(8) is not ulong c1 || c1 > 1024) return null;
            for (int i = 0; i < (int)c1; i++)
            {
                string? s = ReadStr()?.TrimEnd('\0');
                if (s is null) return null;
                list1.Add(s);
            }
            if (r.ReadBits(8) is not ulong c2 || c2 > 1024) return null;
            for (int i = 0; i < (int)c2; i++)
            {
                string? s = ReadStr()?.TrimEnd('\0');
                if (s is null) return null;
                list2.Add(s);
            }
        }
        double d268, d278, d310;
        int v270;
        string text3;
        if (own < 3)
        {
            d268 = -1000.0; v270 = 3; d278 = 0.0; d310 = 0.0; text3 = "";
        }
        else
        {
            double? v268 = TchPayloadCodec.ReadBitDouble(r);
            double? v278 = TchPayloadCodec.ReadBitDouble(r);
            if (v268 is null || v278 is null) return null;
            if (r.ReadBits(8) is not ulong v270Raw) return null;
            if (!ReadPoly2D(r)) return null;
            double? v310 = TchPayloadCodec.ReadBitDouble(r);
            string? t3 = ReadStr()?.TrimEnd('\0');
            if (v310 is null || t3 is null) return null;
            d268 = v268.Value; d278 = v278.Value; d310 = v310.Value; text3 = t3; v270 = (int)v270Raw;
        }
        return Build(pidx, p1.Value, p2.Value, v1b0.Value, v1b8.Value, v1c0.Value,
            index, drawing, up, down, text3, list1, list2, v270, d310,
            paperHeight, d8, layoutRotation, textRotation);
    }

    private static TchIndexPointerGeom? DecodeStream(int ver, TchBitReader r, byte[]? textStream)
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

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw != 5) return null;
        int own18 = (int)(r.ReadBits(8) ?? 0);
        if (own18 != 0x11 && own18 != 0x12) return null;
        (int Xo, int Yo) = TchEncDim2Decoder.Keys(own18, layout);
        int xorO = (Xo >> 8) & 0xff;
        bool v10O = own18 == 0x12;
        double? Next() => TchSymbWithTextCodec.DecNext(tr, Yo, xorO, v10O);

        double? pidxD = Next();
        if (pidxD is not double pidxV || !TryByte(pidxV, out int pidx)) return null;
        var p1 = TchPayloadCodec.ReadRawPoint2d(r);
        var p2 = TchPayloadCodec.ReadRawPoint2d(r);
        if (p1 is null || p2 is null) return null;
        double? v1b0 = Next();
        double? v1b8 = Next();
        double? v1c0 = Next();
        string? index = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        string? drawing = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        string? up = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        string? down = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (v1b0 is null || v1b8 is null || v1c0 is null
            || index is null || drawing is null || up is null || down is null) return null;

        double? c1d = Next();
        if (c1d is not double c1v || !TryByte(c1v, out int c1)) return null;
        var list1 = new List<string>();
        for (int i = 0; i < c1; i++)
        {
            string? s = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
            if (s is null) return null;
            list1.Add(s);
        }
        double? c2d = Next();
        if (c2d is not double c2v || !TryByte(c2v, out int c2)) return null;
        var list2 = new List<string>();
        for (int i = 0; i < c2; i++)
        {
            string? s = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
            if (s is null) return null;
            list2.Add(s);
        }
        double? v268 = Next();
        double? v278 = Next();
        double? v270d = Next();
        if (v268 is null || v278 is null || v270d is not double v270v || !TryByte(v270v, out int v270)) return null;
        if (!ReadPoly2D(r)) return null;
        double? v310 = Next();
        string? text3 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (v310 is null || text3 is null) return null;
        return Build(pidx, p1.Value, p2.Value, v1b0.Value, v1b8.Value, v1c0.Value,
            index, drawing, up, down, text3, list1, list2, v270, v310.Value,
            paperHeight, d8, d10.Value, textRotation);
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

    private static bool ReadPoly2D(TchBitReader r)
    {
        if (r.ReadBits(8) is null) return false;
        long? count = r.ReadBitShort();
        if (count is null || count < 0 || count > 2048) return false;
        for (int i = 0; i < count.Value; i++)
        {
            var pt = TchPayloadCodec.ReadRawPoint2d(r);
            if (pt is null || !double.IsFinite(pt.Value.X) || !double.IsFinite(pt.Value.Y)) return false;
            double? bulge = TchPayloadCodec.ReadBitDouble(r);
            if (bulge is null || !double.IsFinite(bulge.Value)) return false;
        }
        return true;
    }

    private static TchIndexPointerGeom? Build(
        int pidx, (double X, double Y) p1, (double X, double Y) p2,
        double v1b0, double v1b8, double v1c0,
        string index, string drawing, string up, string down, string text3,
        List<string> list1, List<string> list2, int style270, double v310,
        double paperHeight, double? d8, double layoutRotation, double textRotation)
    {
        if (!double.IsFinite(p1.X) || !double.IsFinite(p1.Y) || !double.IsFinite(p2.X) || !double.IsFinite(p2.Y))
            return null;
        if (!double.IsFinite(paperHeight) || paperHeight <= 0) return null;
        if (!double.IsFinite(v1b0) || !double.IsFinite(v1b8) || !double.IsFinite(v1c0) || !double.IsFinite(v310)) return null;
        if (!double.IsFinite(layoutRotation) || !double.IsFinite(textRotation)) return null;
        double scale = TchPayloadCodec.ScaleOf(d8);
        double height = paperHeight * scale;
        if (!double.IsFinite(height) || height <= 0) return null;
        if (!TchPayloadCodec.TryNormalizeAngle(layoutRotation + textRotation, out double rotation)) return null;

        double len = v1b8 * scale;
        double bx = p2.X + Math.Cos(layoutRotation) * len;
        double by = p2.Y + Math.Sin(layoutRotation) * len;
        double nx = Math.Cos(layoutRotation + Math.PI / 2.0);
        double ny = Math.Sin(layoutRotation + Math.PI / 2.0);
        if (!double.IsFinite(bx) || !double.IsFinite(by)) return null;

        var texts = new List<TchIndexPointerText>();
        if (!string.IsNullOrWhiteSpace(up))
            texts.Add(new TchIndexPointerText(RoleUp, up, bx + nx * height, by + ny * height, height, rotation));
        if (!string.IsNullOrWhiteSpace(down))
            texts.Add(new TchIndexPointerText(RoleDown, down, bx - nx * height, by - ny * height, height, rotation));
        AddLabelPair(texts, RoleIndex, RoleDrawing, index, drawing, bx, by, height, rotation);

        double spacing = 2.0 * Math.Max(0.0, v1b0) * scale;
        if (list1.Count != list2.Count) return null;
        int n = list1.Count;
        for (int i = 1; i <= n; i++)
        {
            double cx = bx + Math.Cos(layoutRotation) * spacing * i;
            double cy = by + Math.Sin(layoutRotation) * spacing * i;
            if (!double.IsFinite(cx) || !double.IsFinite(cy)) return null;
            AddLabelPair(texts, RoleSubIndex, RoleSubDrawing, list2[i - 1], list1[i - 1], cx, cy, height, rotation);
        }
        if (!string.IsNullOrWhiteSpace(text3))
            texts.Add(new TchIndexPointerText(RoleText3, text3, bx, by, height, rotation));

        return new TchIndexPointerGeom(pidx, p1.X, p1.Y, p2.X, p2.Y, v1b0, v1b8, v1c0, v310,
            index, drawing, up, down, text3, list1, list2, style270,
            paperHeight, scale, layoutRotation, textRotation, texts);
    }

    private static void AddLabelPair(
        List<TchIndexPointerText> texts, string indexRole, string drawingRole,
        string index, string drawing, double cx, double cy, double height, double rotation)
    {
        bool hasIndex = !string.IsNullOrWhiteSpace(index);
        bool hasDrawing = !string.IsNullOrWhiteSpace(drawing);
        if (hasIndex)
            texts.Add(new TchIndexPointerText(indexRole, index, cx, hasDrawing ? cy + height * 0.5 : cy, height, rotation));
        if (hasDrawing)
            texts.Add(new TchIndexPointerText(drawingRole, drawing, cx, cy - height * 0.5, height, rotation));
    }
}
