// TCH_SPACE（TDbSpace）结构化解码 + 房间路径边界几何。
// RE 依据：docs/superpowers/specs/2026-12-29-tch-space-design.md §2
//   - TDbSpace::dwgInFields（V10 @0x1c31fe90）：TDbCurveEntity 公共层（同 Batch 14/15/16）后读 own 闸：
//     legacy own 4..7（<4 或 >=8 本容器 fail-closed）：主流直读 type BitShort + Location Point3d
//       + 2 内联串 + 10×BitDouble + ReadPoly2D 主边界 + displayFlags u8(+0x2a8) + 3×BitDouble/count u8
//       + 5×BitDouble + 2 内联串 + BitLong + u8 + 内联串 + BitShort + 2×BitDouble + u8 + 内联串
//       + 2×BitLong 计数 + (own>5 孔数 BitShort + 孔 ReadPoly2D + BitDouble) + (own==7 硬指针 + BitDouble)。
//     V8/V10 加密流 own 8..9（own18 0x11/0x12）：文本流加密标量；Location Point3d 主流流序 (a,b,c)→世界 (c,a,b)；
//       主边界/孔 ReadPoly2D 主流；字符串走文本流明文 UTF-16；own==9 额外 uchar/明文串/BitDouble；
//       own==8 AreaRatio 按 displayFlags bit0x40?0.5:1.0。
//   - 几何：GetPathPoly = this+0x1d0 主边界（TGGePoly2D）；GetHoleNum = this+0x260 孔列表；
//     flags bit0=closed；bulge 弧用 TchPointScan.TessellateOutline(16 段) 细分。
//   - 房间文本（Str170/Str178/SndName/TrdName 等）解码校验保留但不渲染（本切片只点亮边界折线）。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchSpaceVertex(double X, double Y, double Bulge);

public sealed record TchSpacePoly(
    int Flags,
    bool Closed,
    IReadOnlyList<TchSpaceVertex> Vertices,
    IReadOnlyList<(double X, double Y)> Outline);

public sealed record TchSpaceGeom(
    int Kind,
    double LocationX,
    double LocationY,
    double LocationZ,
    string Str170,
    string Str178,
    int DisplayFlags,
    double AreaRatio,
    double TextHeight,
    int AreaType,
    string Str360,
    string Str410,
    string Str420,
    TchSpacePoly Outer,
    IReadOnlyList<TchSpacePoly> Holes);

public static class TchSpaceDecoder
{
    private const double IntTolerance = 1e-6;
    private const int ArcSegments = 16;
    private const int MaxPolyCount = 1024;
    private const int MaxHoleCount = 1024;

    public static TchSpaceGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0) return null;
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            if (ver < 1) return null;
            if (ver < 7) return DecodeLegacy(ver, r, textStream);
            if (ver != 10 && ver != 11) return null;
            return DecodeStream(r, textStream);
        }
        catch
        {
            return null;
        }
    }

    // —— legacy 容器（TEntityBase ver 1..6；AC1018；标本 ver=5 own=5） ——

    private static TchSpaceGeom? DecodeLegacy(int ver, TchBitReader r, byte[]? textStream)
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
        string? ReadHdrStr() => hasStream ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);
        if (ver > 4 && !TchPayloadCodec.ReadEntityFields(r, ReadHdrStr)) return null;
        if (ver > 5 && !TchPayloadCodec.SkipXDataMap(r, ReadHdrStr)) return null;

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw < 4 || ownRaw > 7) return null;
        int own = (int)ownRaw;

        if (r.ReadBitShort() is not long kindRaw || kindRaw < 0 || kindRaw > 0xFFFF) return null;
        int kind = (int)kindRaw;
        double? lx = ReadFinite(r), ly = ReadFinite(r), lz = ReadFinite(r);
        if (lx is null || ly is null || lz is null) return null;
        string? str170 = TchPayloadCodec.ReadInlineAnsi(r);
        string? str178 = TchPayloadCodec.ReadInlineAnsi(r);
        if (str170 is null || str178 is null) return null;
        for (int i = 0; i < 10; i++)
        {
            if (ReadFinite(r) is null) return null; // +0x180..+0x1c8
        }
        TchSpacePoly? outer = ReadPoly(r);
        if (outer is null) return null;

        if (r.ReadBits(8) is not ulong displayRaw) return null;
        int displayFlags = (int)displayRaw;

        // own>=4 → 走 own>=3 的样式块（硬指针忽略 + 3 doubles + u8 计数 + 软指针忽略）。
        if (!TryFinite(ReadFinite(r), out double textHeight)) return null;
        if (ReadFinite(r) is null || ReadFinite(r) is null) return null;
        if (r.ReadBits(8) is null) return null;

        // own>3 全字段。
        for (int i = 0; i < 5; i++)
        {
            if (ReadFinite(r) is null) return null; // +0x320..+0x340
        }
        if (TchPayloadCodec.ReadInlineAnsi(r) is null) return null; // +0x348
        if (TchPayloadCodec.ReadInlineAnsi(r) is null) return null; // +0x350
        if (r.ReadBitLong() is not long f358 || f358 < 0 || f358 > int.MaxValue) return null;
        if (r.ReadBits(8) is not ulong areaTypeRaw) return null;
        int areaType = unchecked((sbyte)(byte)areaTypeRaw);
        string? str360 = TchPayloadCodec.ReadInlineAnsi(r);
        if (str360 is null) return null;
        if (r.ReadBitShort() is not long u368 || u368 < 0 || u368 > 0xFFFF) return null;
        if (ReadFinite(r) is null || ReadFinite(r) is null) return null; // +0x378/+0x380
        if (r.ReadBits(8) is null) return null; // +0x408
        string? str410 = TchPayloadCodec.ReadInlineAnsi(r);
        if (str410 is null) return null;
        if (r.ReadBitLong() is not long n1 || n1 < 0 || n1 > int.MaxValue) return null;
        if (r.ReadBitLong() is not long n2 || n2 < 0 || n2 > int.MaxValue) return null;

        var holes = new List<TchSpacePoly>();
        if (own > 5)
        {
            if (r.ReadBitShort() is not long hc || hc < 0 || hc > MaxHoleCount) return null;
            for (long i = 0; i < hc; i++)
            {
                TchSpacePoly? h = ReadPoly(r);
                if (h is null) return null;
                holes.Add(h);
            }
            if (ReadFinite(r) is null) return null; // +0x2a0
        }
        if (own == 7)
        {
            if (ReadFinite(r) is null) return null; // +0x2d8（硬指针句柄流忽略）
        }
        double areaRatio = own > 1 ? ((displayFlags & 0x40) != 0 ? 0.5 : 1.0) : 0.0;
        return new TchSpaceGeom(
            kind, lx.Value, ly.Value, lz.Value, str170, str178,
            displayFlags, areaRatio, textHeight, areaType,
            str360, str410, "", outer, holes);
    }

    // —— V8/V10 加密流（TEntityBase ver 10/11；AC1027；标本 own=8 own18=0x11） ——

    private static TchSpaceGeom? DecodeStream(TchBitReader r, byte[]? textStream)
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
        if (layout2 is null || !double.IsFinite(layout2.Value) || layout2.Value < 0 || layout2.Value > 255)
            return null;

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw < 8 || ownRaw > 9) return null;
        int own = (int)ownRaw;
        int own18 = (int)(r.ReadBits(8) ?? 0);
        if (own18 != 0x11 && own18 != 0x12) return null;
        (int X2, int Y2) = TchEncDim2Decoder.Keys(own18, layout);
        int xor2 = (X2 >> 8) & 0xff;
        bool v10b = own18 == 0x12;
        double? Next() => TchSymbWithTextCodec.DecNext(tr, Y2, xor2, v10b);

        double? kindD = Next();
        if (kindD is null || !TryInt(kindD.Value, 0, 0xFFFF, out int kind)) return null;
        var ptFlow = TchPayloadCodec.ReadBitDoublePoint3d(r);
        if (ptFlow is null) return null;
        // 主流流序 (a,b,c) → 世界 (X=c, Y=a, Z=b)。
        double lx = ptFlow.Value.Z, ly = ptFlow.Value.X, lz = ptFlow.Value.Y;
        if (!double.IsFinite(lx) || !double.IsFinite(ly) || !double.IsFinite(lz)) return null;
        string? str170 = TchPayloadCodec.ReadUtf16String(tr);
        string? str178 = TchPayloadCodec.ReadUtf16String(tr);
        if (str170 is null || str178 is null) return null;
        for (int i = 0; i < 10; i++)
        {
            if (!TryFinite(Next(), out _)) return null; // +0x180..+0x1c8
        }
        TchSpacePoly? outer = ReadPoly(r);
        if (outer is null) return null;

        double? displayD = Next();
        if (displayD is null || !TryInt(displayD.Value, 0, 0xFF, out int displayFlags)) return null;

        // +0x2b8/+0x2c0/+0x2c8（硬指针句柄流忽略），随后 u8 计数。
        if (!TryFinite(Next(), out double textHeight)) return null;
        if (!TryFinite(Next(), out _)) return null;
        if (!TryFinite(Next(), out _)) return null;
        double? nSoftD = Next();
        if (nSoftD is null || !TryInt(nSoftD.Value, 0, 0xFF, out _)) return null;

        for (int i = 0; i < 5; i++)
        {
            if (!TryFinite(Next(), out _)) return null; // +0x320..+0x340
        }
        if (TchPayloadCodec.ReadUtf16String(tr) is null) return null; // +0x348
        if (TchPayloadCodec.ReadUtf16String(tr) is null) return null; // +0x350
        double? f358D = Next();
        if (f358D is null || !TryInt(f358D.Value, 0, int.MaxValue, out _)) return null;
        double? areaTypeD = Next();
        if (areaTypeD is null || !TryInt(areaTypeD.Value, -128, 127, out int areaType)) return null;
        string? str360 = TchPayloadCodec.ReadUtf16String(tr);
        if (str360 is null) return null;
        double? u368D = Next();
        if (u368D is null || !TryInt(u368D.Value, 0, 0xFFFF, out _)) return null;
        if (!TryFinite(Next(), out _)) return null; // +0x378（+0x370 硬指针忽略）
        if (!TryFinite(Next(), out _)) return null; // +0x380
        double? f408D = Next();
        if (f408D is null || !TryInt(f408D.Value, 0, 0xFF, out _)) return null;
        string? str410 = TchPayloadCodec.ReadUtf16String(tr);
        if (str410 is null) return null;
        double? n1D = Next();
        if (n1D is null || !TryInt(n1D.Value, 0, int.MaxValue, out _)) return null;
        double? n2D = Next();
        if (n2D is null || !TryInt(n2D.Value, 0, int.MaxValue, out _)) return null;

        double? holeCountD = Next();
        if (holeCountD is null || !TryInt(holeCountD.Value, 0, MaxHoleCount, out int holeCount)) return null;
        var holes = new List<TchSpacePoly>(holeCount);
        for (int i = 0; i < holeCount; i++)
        {
            TchSpacePoly? h = ReadPoly(r);
            if (h is null) return null;
            holes.Add(h);
        }
        if (!TryFinite(Next(), out _)) return null; // +0x2a0
        if (!TryFinite(Next(), out _)) return null; // +0x2d8（+0x2d0 硬指针忽略）

        string str420 = "";
        double areaRatio;
        if (own > 8)
        {
            double? f419D = Next();
            if (f419D is null || !TryInt(f419D.Value, 0, 0xFF, out _)) return null;
            string? s420 = TchPayloadCodec.ReadUtf16String(tr);
            if (s420 is null) return null;
            str420 = s420;
            if (!TryFinite(Next(), out areaRatio)) return null;
        }
        else
        {
            areaRatio = (displayFlags & 0x40) != 0 ? 0.5 : 1.0;
        }
        return new TchSpaceGeom(
            kind, lx, ly, lz, str170, str178,
            displayFlags, areaRatio, textHeight, areaType,
            str360, str410, str420, outer, holes);
    }

    // —— 公共解析/组装 ——

    private static TchSpacePoly? ReadPoly(TchBitReader r)
    {
        if (r.ReadBits(8) is not ulong flagsRaw) return null;
        if (r.ReadBitShort() is not long count || count < 3 || count > MaxPolyCount) return null;
        var verts = new List<TchSpaceVertex>((int)count);
        for (long i = 0; i < count; i++)
        {
            double? x = r.ReadRawDouble();
            double? y = r.ReadRawDouble();
            double? bulge = TchPayloadCodec.ReadBitDouble(r);
            if (x is null || y is null || bulge is null) return null;
            if (!double.IsFinite(x.Value) || !double.IsFinite(y.Value) || !double.IsFinite(bulge.Value))
                return null;
            verts.Add(new TchSpaceVertex(x.Value, y.Value, bulge.Value));
        }
        bool closed = (flagsRaw & 1) != 0;
        if (!closed && verts[^1].Bulge != 0.0) return null;
        var outlineVerts = new List<TchOutlineVertex>(verts.Count);
        foreach (TchSpaceVertex v in verts) outlineVerts.Add(new TchOutlineVertex(v.X, v.Y, v.Bulge));
        var outline = TchPointScan.TessellateOutline(new TchOutline
        {
            Flags = (byte)(flagsRaw & 0xFF),
            Vertices = outlineVerts,
        }, ArcSegments);
        if (outline.Count < 3) return null;
        foreach (var p in outline)
        {
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) return null;
        }
        return new TchSpacePoly((int)flagsRaw, closed, verts, outline);
    }

    private static double? ReadFinite(TchBitReader r)
    {
        double? v = TchPayloadCodec.ReadBitDouble(r);
        return v is double d && double.IsFinite(d) ? d : null;
    }

    private static bool TryFinite(double? v, out double result)
    {
        if (v is double d && double.IsFinite(d))
        {
            result = d;
            return true;
        }
        result = 0.0;
        return false;
    }

    private static bool TryInt(double v, long min, long max, out int result)
    {
        result = 0;
        if (!double.IsFinite(v) || v < min || v > max) return false;
        double rounded = Math.Round(v);
        if (Math.Abs(v - rounded) > IntTolerance) return false;
        result = (int)rounded;
        return true;
    }
}
