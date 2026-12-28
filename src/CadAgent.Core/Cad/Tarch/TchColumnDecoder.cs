// TCH_COLUMN（TDbColumn / TColumnData）结构化解码 + 截面轮廓重建。
// RE 依据：docs/superpowers/specs/2026-12-28-tch-column-design.md §2
//   - TDbColumn::dwgInFields（V10 @0x1c0f4710）：classBytes 起于 TEntityBase；base 后读 own 版本
//     （<7 legacy / 7..9 新路）；新路再读 own ver18（0x11/0x12）。
//   - legacy own 4..6：insert BitDoublePoint3d；ReadPoly2D 截面轮廓（flags u8 + count BitShort +
//     raw Point2d + BitDouble bulge）；elevation；shape u8；关联墙计数+软指针（句柄流忽略）；
//     material u8；flag BitShort + 硬指针（句柄流）；flag bit3 时 label/labelPos Point2d/textHeight；
//     own>4 第二列表计数+指针；own>5 insulateThick。
//   - 新路 own 7..9（own18 0x11/0x12）：insert 主流点序 (a,b,c)→世界 (c,a,b)；ReadPoly2D 主流；
//     其余标量走文本流加密串（shape/count/material/flag/insulateThick/thickness/str330/str338/d3c8），
//     硬/软指针走句柄流；flag bit3 时 label 明文串 + labelPos 主流 raw Point2d（TDReadItem 交换 x/y）
//     + textHeight；own>7 thickness + 两条明文串；own>8 d3c8。
//   - 轮廓即 TGGePoly2D this+0x200；flags bit0=closed（TGGePoly2D::IsClosed）；bulge 弧按
//     TchPointScan.TessellateOutline 细分（标本全部 bulge=0，截面点数 4/6/8/10）。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchColumnVertex(double X, double Y, double Bulge);

public sealed record TchColumnGeom(
    double InsertX,
    double InsertY,
    double InsertZ,
    double Elevation,
    int Shape,
    int Material,
    int Flag,
    string Label,
    double LabelX,
    double LabelY,
    double TextHeight,
    double InsulateThickness,
    double Thickness,
    string Str330,
    string Str338,
    double D3C8,
    int OutlineFlags,
    bool Closed,
    IReadOnlyList<TchColumnVertex> Vertices,
    IReadOnlyList<(double X, double Y)> Outline);

public static class TchColumnDecoder
{
    private const double IntTolerance = 1e-6;
    private const int ArcSegments = 16;

    public static TchColumnGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            if (ver < 1) return null;
            if (ver < 7) return DecodeLegacyBase(ver, r, textStream);
            if (ver < 9) return null;
            return DecodeStreamBase(r, textStream);
        }
        catch
        {
            return null;
        }
    }

    // —— legacy 容器（TEntityBase ver<7：AC1018 内联 / V6 内联 XDataMap） ——

    private static TchColumnGeom? DecodeLegacyBase(int ver, TchBitReader r, byte[]? textStream)
    {
        double? d8 = ver > 1 ? TchPayloadCodec.ReadBitDouble(r) : null;
        if (ver > 1 && d8 is null) return null;
        if (ver > 2 && TchPayloadCodec.ReadBitDouble(r) is null) return null;
        if (ver > 3)
        {
            if (r.ReadBits(8) is not ulong tbf) return null;
            if ((tbf & 1) != 0 && r.ReadBits(8) is not 0UL) return null;
            if ((tbf & 2) != 0 && r.ReadBits(8) is not 0UL) return null;
        }
        bool hasStream = textStream is { Length: > 0 };
        TchBitReader? tr = hasStream ? new TchBitReader(textStream!) : null;
        string? ReadStr() => hasStream ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);
        if (ver > 4 && !TchPayloadCodec.ReadEntityFields(r, ReadStr)) return null;
        if (ver > 5 && !TchPayloadCodec.SkipXDataMap(r, ReadStr)) return null;

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw < 4 || ownRaw > 6) return null;
        int own = (int)ownRaw;

        var insert = TchPayloadCodec.ReadBitDoublePoint3d(r);
        var poly = ReadPoly2D(r);
        double? elev = TchPayloadCodec.ReadBitDouble(r);
        if (insert is null || poly is null || elev is null) return null;
        if (r.ReadBits(8) is not ulong shapeRaw || shapeRaw > 8) return null;
        int shape = (int)shapeRaw;
        if (r.ReadBits(8) is not ulong list1Raw) return null;
        // 关联墙/岛壁句柄列表：软指针走独立句柄流，不占主流位（本切片仅保留计数，不解析句柄）。
        _ = list1Raw;

        if (r.ReadBits(8) is not ulong matRaw) return null;
        int material = (int)matRaw;
        if (r.ReadBitShort() is not long flagRaw || flagRaw < 0 || flagRaw > 0xFFFF) return null;
        int flag = (int)flagRaw;

        string label = "";
        double labelX = 0.0, labelY = 0.0, textHeight = 0.0;
        if (((flag >> 3) & 1) != 0)
        {
            string? lab = ReadStr();
            var lp = TchPayloadCodec.ReadRawPoint2d(r);
            double? th = TchPayloadCodec.ReadBitDouble(r);
            if (lab is null || lp is null || th is null) return null;
            label = lab.TrimEnd('\0');
            labelX = lp.Value.X;
            labelY = lp.Value.Y;
            textHeight = th.Value;
        }

        if (own > 4 && r.ReadBits(8) is null) return null;
        double insulateThick = 0.0;
        if (own > 5)
        {
            double? d2d0 = TchPayloadCodec.ReadBitDouble(r);
            if (d2d0 is null) return null;
            insulateThick = d2d0.Value;
        }

        return Build(insert.Value, elev.Value, shape, material, flag, label, labelX, labelY, textHeight,
            insulateThick, 0.0, "", "", 0.0, poly);
    }

    // —— V8/V10 加密路（TEntityBase ver>=9：AC1027；文本流 + 主/句柄流） ——

    private static TchColumnGeom? DecodeStreamBase(TchBitReader r, byte[]? textStream)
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
        double? tbfD = TchSymbWithTextCodec.DecNext(tr, Y, xor, v10);
        if (d8 is null || d10 is null || tbfD is null) return null;
        if (!TryInt(tbfD.Value, 0, 3, out int tbf)) return null;
        if ((tbf & 1) != 0 && TchSymbWithTextCodec.DecNext(tr, Y, xor, v10) is null) return null;
        if ((tbf & 2) != 0 && TchSymbWithTextCodec.DecNext(tr, Y, xor, v10) is null) return null;

        if (!TchPayloadCodec.ReadEntityFields(r, () => TchPayloadCodec.ReadUtf16String(tr))) return null;
        if (!TchPayloadCodec.SkipXDataMap(r, () => TchPayloadCodec.ReadUtf16String(tr))) return null;
        string? guid2 = TchPayloadCodec.ReadUtf16String(tr);
        if (guid2 is null || !guid2.StartsWith("{", StringComparison.Ordinal)) return null;
        string? sLayout2 = TchPayloadCodec.ReadUtf16String(tr);
        if (sLayout2 is null) return null;
        double? layout2 = TchEncDim2Decoder.Dec(sLayout2, Y, xor, v10);
        if (layout2 is null || !double.IsFinite(layout2.Value) || layout2.Value < 0 || layout2.Value > 255) return null;

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw < 7 || ownRaw > 9) return null;
        int own = (int)ownRaw;
        int own18 = (int)(r.ReadBits(8) ?? 0);
        if (own18 != 0x11 && own18 != 0x12) return null;
        (int X2, int Y2) = TchEncDim2Decoder.Keys(own18, layout);
        int xor2 = (X2 >> 8) & 0xff;
        bool v10b = own18 == 0x12;
        double? Next() => TchSymbWithTextCodec.DecNext(tr, Y2, xor2, v10b);

        var insFlow = TchPayloadCodec.ReadBitDoublePoint3d(r);
        if (insFlow is null) return null;
        var insert = (X: insFlow.Value.Z, Y: insFlow.Value.X, Z: insFlow.Value.Y);
        var poly = ReadPoly2D(r);
        if (poly is null) return null;

        double? elev = Next();
        double? shapeD = Next();
        double? list1D = Next();
        double? matD = Next();
        double? flagD = Next();
        if (elev is null || shapeD is null || list1D is null || matD is null || flagD is null) return null;
        if (!TryInt(shapeD.Value, 0, 8, out int shape)) return null;
        if (!TryInt(list1D.Value, 0, 0xFF, out int _)) return null;
        if (!TryInt(matD.Value, 0, 0xFF, out int material)) return null;
        if (!TryInt(flagD.Value, 0, 0xFFFF, out int flag)) return null;

        string label = "";
        double labelX = 0.0, labelY = 0.0, textHeight = 0.0;
        if (((flag >> 3) & 1) != 0)
        {
            string? lab = TchPayloadCodec.ReadUtf16String(tr);
            var lp = ReadRawPoint2d(r);
            double? th = Next();
            if (lab is null || lp is null || th is null) return null;
            label = lab.TrimEnd('\0');
            // TDReadItem(Point2d) 新路交换原始流序（X=rawY, Y=rawX）。
            labelX = lp.Value.Y;
            labelY = lp.Value.X;
            textHeight = th.Value;
        }

        double? list2D = Next();
        if (list2D is null || !TryInt(list2D.Value, 0, 0xFF, out int _)) return null;
        double? insulateD = Next();
        if (insulateD is null) return null;

        double thickness = 0.0;
        string str330 = "", str338 = "";
        double d3c8 = 0.0;
        if (own > 7)
        {
            double? thickD = Next();
            if (thickD is null) return null;
            thickness = thickD.Value;
            string? s1 = TchPayloadCodec.ReadUtf16String(tr);
            string? s2 = TchPayloadCodec.ReadUtf16String(tr);
            if (s1 is null || s2 is null) return null;
            str330 = s1.TrimEnd('\0');
            str338 = s2.TrimEnd('\0');
        }
        if (own > 8)
        {
            double? d = Next();
            if (d is null) return null;
            d3c8 = d.Value;
        }

        return Build((insert.X, insert.Y, insert.Z), elev.Value, shape, material, flag,
            label, labelX, labelY, textHeight, insulateD.Value, thickness, str330, str338, d3c8, poly);
    }

    private static (double X, double Y)? ReadRawPoint2d(TchBitReader r) => TchPayloadCodec.ReadRawPoint2d(r);

    private sealed record PolyData(int Flags, IReadOnlyList<TchColumnVertex> Vertices);

    private static PolyData? ReadPoly2D(TchBitReader r)
    {
        if (r.ReadBits(8) is not ulong flags) return null;
        if (r.ReadBitShort() is not long count || count < 2 || count > 64) return null;
        var verts = new List<TchColumnVertex>((int)count);
        for (long i = 0; i < count; i++)
        {
            var pt = TchPayloadCodec.ReadRawPoint2d(r);
            double? bulge = TchPayloadCodec.ReadBitDouble(r);
            if (pt is null || bulge is null) return null;
            if (!double.IsFinite(pt.Value.X) || !double.IsFinite(pt.Value.Y) || !double.IsFinite(bulge.Value))
                return null;
            verts.Add(new TchColumnVertex(pt.Value.X, pt.Value.Y, bulge.Value));
        }
        return new PolyData((int)flags, verts);
    }

    private static bool TryInt(double v, int min, int max, out int result)
    {
        result = 0;
        if (!double.IsFinite(v) || v < min || v > max) return false;
        double rounded = Math.Round(v);
        if (Math.Abs(v - rounded) > IntTolerance) return false;
        result = (int)rounded;
        return true;
    }

    private static TchColumnGeom? Build(
        (double X, double Y, double Z) insert,
        double elevation, int shape, int material, int flag,
        string label, double labelX, double labelY, double textHeight,
        double insulateThickness, double thickness, string str330, string str338, double d3c8,
        PolyData poly)
    {
        if (!double.IsFinite(insert.X) || !double.IsFinite(insert.Y) || !double.IsFinite(insert.Z)) return null;
        if (!double.IsFinite(elevation) || !double.IsFinite(textHeight)) return null;
        if (!double.IsFinite(labelX) || !double.IsFinite(labelY)) return null;
        // 标本 arch-s1 有 8 条 d328 异常大但有限（源图存储），只拒非有限、不参与几何/渲染。
        if (!double.IsFinite(insulateThickness) || !double.IsFinite(thickness) || !double.IsFinite(d3c8)) return null;
        if (label is null || str330 is null || str338 is null) return null;

        bool closed = (poly.Flags & 1) != 0;
        IReadOnlyList<TchColumnVertex> verts = poly.Vertices;
        if (!closed && verts[^1].Bulge != 0.0) return null;
        if (verts.Count == 2 && verts[0].Bulge == 0.0 && verts[1].Bulge == 0.0) return null;

        var outlineVerts = new List<TchOutlineVertex>(verts.Count);
        foreach (TchColumnVertex v in verts) outlineVerts.Add(new TchOutlineVertex(v.X, v.Y, v.Bulge));
        var outline = TchPointScan.TessellateOutline(new TchOutline
        {
            Flags = (byte)poly.Flags,
            Vertices = outlineVerts,
        }, ArcSegments);
        if (outline.Count < 2) return null;
        foreach (var p in outline)
        {
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) return null;
        }

        return new TchColumnGeom(
            insert.X, insert.Y, insert.Z, elevation, shape, material, flag,
            label, labelX, labelY, textHeight, insulateThickness, thickness, str330, str338, d3c8,
            poly.Flags, closed, verts, outline);
    }
}
