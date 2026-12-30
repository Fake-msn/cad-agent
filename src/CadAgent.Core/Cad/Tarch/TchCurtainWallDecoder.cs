// TCH_CURTAIN_WALL（TDbCurtainWall 继承 TDbWall）结构化解码 + 墙基类中心线几何。
// RE 依据：docs/superpowers/specs/2026-12-28-tch-curtain-wall-design.md §2
//   - TDbCurtainWall::dwgInFields（V10 @0x1c25ef30）：先 TDbWall::dwgInFields（@0x1c1d6ce0），
//     再 own 闸（≤3；own==1 且 flag bit7 → flag=(flag&~0x80)|0x10000）：
//     own<3 主流直读（colAlign u8 + 6×BitDouble + rowNum/colNum u8 + 条件行列值数组 + 3 硬指针忽略）；
//     own==3 文本流加密标量（先读 own18 u8 0x11/0x12，colAlign/6 尺寸/rowNum/colNum/条件行列值数组）。
//     条件：row 数组仅在 (flag&0x100)==0 且 rowNum!=0 时读；col 数组仅在 (flag&0x10000)==0 且 colNum!=0 时读。
//   - TDbWall::dwgInFields：
//     legacy 容器（TEntityBase ver 1..6）：own 闸 7..11 字节混淆 blob
//       （7: 0x55 nibble 0xA swap+XOR 正映射；8/9: 0x55 nibble 0xB 仅 XOR 反映射；
//        10: 0x55 nibble 0xA swap+XOR 反映射；11: 0x59 nibble 0xD swap+XOR 反映射 + blob+0x55==flag+0xF）；
//       blob 后主流尾：v19c u8；flag&0x10 时 SkipPoly2D；c308 BitShort；style198 u8；c348 u8；
//       d1a8/d1c8/d1d0/d1d8/d1e0 5×BitDouble；c240 u8；bool2f0 1 bit；s2f8 内联串；d300 BitDouble；
//       own>8 时 c3c0 u8；软/硬指针走句柄流忽略。
//     V8/V10 加密流（TEntityBase ver 10/11）：ver18 u8 + GUID1/layout 加密头（d8/d10/tbf）+ TEntityFields
//       + TDbXDataMap + GUID2/layout2；own 闸 12 + own18 u8；p1/p2 各 3×BitDouble 主流流序 (a,b,c)→世界 (c,a,b)；
//       bulge/flag/d1b0/d1b8/d1c0/style19c/c308/style198/c348/d1a8/d1c8/d1d0/d1d8/d1e0/c240/bool2f0/d300/c3c0
//       走文本流加密标量（s2f8 为明文 UTF-16 串）；flag&0x10 时主流 SkipPoly2D；指针走句柄流忽略。
//   - 几何：沿用 TDbWall 中心线 p1→p2 + bulge 圆弧采样（TchWallGeomDecoder.BuildCenterline，8 段）；
//     幕墙行列/分格尺寸字段完整解码校验保留在模型中，本切片不渲染分格栅格（避免伪造未钉住的网格几何）。

namespace CadAgent.Core.Cad.Tarch;

public sealed record TchCurtainWallGeom(
    double StartX,
    double StartY,
    double StartZ,
    double EndX,
    double EndY,
    double EndZ,
    double Bulge,
    uint Flag,
    int ColAlignment,
    double ColU,
    double ColV,
    double RowU,
    double RowV,
    double GlazeDist,
    double RowDist,
    int RowNum,
    int ColNum,
    IReadOnlyList<double> RowValues,
    IReadOnlyList<double> ColValues,
    IReadOnlyList<(double X, double Y)> Centerline);

public static class TchCurtainWallDecoder
{
    private const double IntTolerance = 1e-6;
    private const int MaxPolyCount = 1024;

    public static TchCurtainWallGeom? Decode(byte[]? main, byte[]? textStream)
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

    // —— legacy 容器（TEntityBase ver 1..6；AC1018） ——

    private static TchCurtainWallGeom? DecodeLegacy(int ver, TchBitReader r, byte[]? textStream)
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

        if (r.ReadBits(8) is not ulong ownRaw || ownRaw < 7 || ownRaw > 11) return null;
        int own = (int)ownRaw;
        byte expectedNibble = own switch
        {
            7 or 10 => 0x0A,
            8 or 9 => 0x0B,
            _ => 0x0D,
        };
        bool swap = own is 7 or 10 or 11;
        bool reversed = own >= 8;
        int blobLen = own >= 11 ? 0x59 : 0x55;
        var blob = new byte[blobLen];
        for (int i = 0; i < blob.Length; i++)
        {
            if (r.ReadBits(8) is not ulong b) return null;
            blob[i] = (byte)b;
        }
        if ((blob[0] & 0x0f) != expectedNibble) return null;
        byte key = blob[0];
        for (int i = 1; i < blob.Length; i++)
        {
            byte d = blob[i];
            if (swap) d = (byte)((d >> 4) | (d << 4));
            blob[i] = (byte)(key ^ d);
        }

        int startOff = reversed ? 0x19 : 0x01;
        int endOff = reversed ? 0x01 : 0x19;
        double sx = BlobDouble(blob, startOff);
        double sy = BlobDouble(blob, startOff + 8);
        double sz = BlobDouble(blob, startOff + 16);
        double ex = BlobDouble(blob, endOff);
        double ey = BlobDouble(blob, endOff + 8);
        double ez = BlobDouble(blob, endOff + 16);
        double bulge = BlobDouble(blob, 0x31);
        uint flag = BlobU32(blob, 0x39);
        if (own == 11)
        {
            int tag = (int)BlobU32(blob, 0x55);
            if (unchecked(tag - (int)flag) != 0xF) return null;
        }

        // TDbWall legacy 尾（own 7..11 均 >5）：v19c + poly + 列表/样式/标量 + 内联串 + 可选 c3c0。
        if (r.ReadBits(8) is null) return null; // v19c +0x19c
        if ((flag & 0x10) != 0 && !SkipPoly2D(r)) return null;
        if (r.ReadBitShort() is null) return null; // list +0x308 计数（软指针句柄流忽略）
        if (r.ReadBits(8) is null) return null; // style +0x198（own!=1）
        if (r.ReadBits(8) is null) return null; // list +0x348 计数（软指针句柄流忽略）
        if (ReadFinite(r) is null) return null; // d1a8
        for (int i = 0; i < 4; i++)
        {
            if (ReadFinite(r) is null) return null; // d1c8/d1d0/d1d8/d1e0
        }
        if (r.ReadBits(8) is null) return null; // list +0x240 计数（软指针句柄流忽略）
        if (r.ReadBits(1) is null) return null; // bool +0x2f0（1 bit）
        if (TchPayloadCodec.ReadInlineAnsi(r) is null) return null; // s2f8
        if (ReadFinite(r) is null) return null; // d300
        if (own > 8 && r.ReadBits(8) is null) return null; // c3c0 计数

        if (r.ReadBits(8) is not ulong cOwnRaw || cOwnRaw > 3) return null;
        int cOwn = (int)cOwnRaw;
        if (cOwn == 1 && (flag & 0x80) != 0)
        {
            flag = (flag & ~0x80u) | 0x10000u;
        }
        // legacy 容器标本恒 cOwn=2；cOwn==3 走文本流 TDReadItem 需加密头/文本流，非本容器路径，fail-closed。
        if (cOwn >= 3) return null;
        return ReadCurtainDirect(r, flag, sx, sy, sz, ex, ey, ez, bulge);
    }

    // —— TDbCurtainWall 直读分支（own<3） ——

    private static TchCurtainWallGeom? ReadCurtainDirect(
        TchBitReader r, uint flag,
        double sx, double sy, double sz, double ex, double ey, double ez, double bulge)
    {
        if (r.ReadBits(8) is not ulong colAlignRaw) return null;
        int colAlign = (int)colAlignRaw;
        double? colU = ReadFinite(r);
        double? colV = ReadFinite(r);
        double? rowU = ReadFinite(r);
        double? rowV = ReadFinite(r);
        double? glaze = ReadFinite(r);
        double? rowDist = ReadFinite(r);
        if (colU is null || colV is null || rowU is null || rowV is null || glaze is null || rowDist is null)
            return null;
        if (r.ReadBits(8) is not ulong rowNumRaw || r.ReadBits(8) is not ulong colNumRaw) return null;
        int rowNum = (int)rowNumRaw;
        int colNum = (int)colNumRaw;

        var rows = new List<double>(rowNum);
        if ((flag & 0x100) == 0 && rowNum != 0)
        {
            for (int i = 0; i < rowNum; i++)
            {
                double? v = ReadFinite(r);
                if (v is null) return null;
                rows.Add(v.Value);
            }
        }
        var cols = new List<double>(colNum);
        if ((flag & 0x10000) == 0 && colNum != 0)
        {
            for (int i = 0; i < colNum; i++)
            {
                double? v = ReadFinite(r);
                if (v is null) return null;
                cols.Add(v.Value);
            }
        }
        // 3 个硬指针走句柄流忽略（不占主流位）。
        return Build(flag, colAlign, colU.Value, colV.Value, rowU.Value, rowV.Value, glaze.Value, rowDist.Value,
            rowNum, colNum, rows, cols, sx, sy, sz, ex, ey, ez, bulge);
    }

    // —— V8/V10 加密流（TEntityBase ver 10/11；AC1027） ——

    private static TchCurtainWallGeom? DecodeStream(TchBitReader r, byte[]? textStream)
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

        if (r.ReadBits(8) is not 12UL) return null; // TDbWall own 闸
        int own18 = (int)(r.ReadBits(8) ?? 0);
        if (own18 != 0x11 && own18 != 0x12) return null;
        (int X2, int Y2) = TchEncDim2Decoder.Keys(own18, layout);
        int xor2 = (X2 >> 8) & 0xff;
        bool v10b = own18 == 0x12;
        double? Next() => TchSymbWithTextCodec.DecNext(tr, Y2, xor2, v10b);

        var p1 = TchPayloadCodec.ReadBitDoublePoint3d(r);
        var p2 = TchPayloadCodec.ReadBitDoublePoint3d(r);
        if (p1 is null || p2 is null) return null;
        double sx = p1.Value.Z, sy = p1.Value.X, sz = p1.Value.Y;
        double ex = p2.Value.Z, ey = p2.Value.X, ez = p2.Value.Y;

        double? bulgeD = Next();
        double? flagD = Next();
        double? w1b0 = Next();
        double? w1b8 = Next();
        double? w1c0 = Next();
        if (bulgeD is null || flagD is null || w1b0 is null || w1b8 is null || w1c0 is null) return null;
        if (!double.IsFinite(bulgeD.Value)) return null;
        if (!double.IsFinite(w1b0.Value) || !double.IsFinite(w1b8.Value) || !double.IsFinite(w1c0.Value)) return null;
        if (!TryInt(flagD.Value, 0, int.MaxValue, out int flagInt)) return null;
        uint flag = (uint)flagInt;

        if (!TryFinite(Next(), out _)) return null; // style19c
        if ((flag & 0x10) != 0 && !SkipPoly2D(r)) return null;
        double? c308D = Next();
        if (c308D is null || !TryInt(c308D.Value, 0, 0xFFFF, out _)) return null;
        double? style198D = Next();
        if (style198D is null || !TryInt(style198D.Value, 0, 0xFF, out _)) return null;
        double? c348D = Next();
        if (c348D is null || !TryInt(c348D.Value, 0, 0xFF, out _)) return null;
        if (!TryFinite(Next(), out _)) return null; // d1a8
        for (int i = 0; i < 4; i++)
        {
            if (!TryFinite(Next(), out _)) return null; // d1c8/d1d0/d1d8/d1e0
        }
        double? c240D = Next();
        if (c240D is null || !TryInt(c240D.Value, 0, 0xFF, out _)) return null;
        double? boolD = Next();
        if (boolD is null || !TryInt(boolD.Value, 0, 1, out _)) return null;
        if (TchPayloadCodec.ReadUtf16String(tr) is null) return null; // s2f8
        if (!TryFinite(Next(), out _)) return null; // d300
        double? c3c0D = Next();
        if (c3c0D is null || !TryInt(c3c0D.Value, 0, 0xFF, out _)) return null;

        if (r.ReadBits(8) is not ulong cOwnRaw || cOwnRaw > 3) return null;
        int cOwn = (int)cOwnRaw;
        if (cOwn == 1 && (flag & 0x80) != 0)
        {
            flag = (flag & ~0x80u) | 0x10000u;
        }
        if (cOwn < 3)
        {
            return ReadCurtainDirect(r, flag, sx, sy, sz, ex, ey, ez, bulgeD.Value);
        }

        int cOwn18 = (int)(r.ReadBits(8) ?? 0);
        if (cOwn18 != 0x11 && cOwn18 != 0x12) return null;
        (int X3, int Y3) = TchEncDim2Decoder.Keys(cOwn18, layout);
        int xor3 = (X3 >> 8) & 0xff;
        bool v10c = cOwn18 == 0x12;
        double? NextC() => TchSymbWithTextCodec.DecNext(tr, Y3, xor3, v10c);

        double? colAlignD = NextC();
        if (colAlignD is null || !TryInt(colAlignD.Value, 0, 0xFF, out int colAlign)) return null;
        if (!TryFinite(NextC(), out double colU)) return null;
        if (!TryFinite(NextC(), out double colV)) return null;
        if (!TryFinite(NextC(), out double rowU)) return null;
        if (!TryFinite(NextC(), out double rowV)) return null;
        if (!TryFinite(NextC(), out double glaze)) return null;
        if (!TryFinite(NextC(), out double rowDist)) return null;
        double? rowNumD = NextC();
        double? colNumD = NextC();
        if (rowNumD is null || colNumD is null) return null;
        if (!TryInt(rowNumD.Value, 0, 0xFF, out int rowNum)) return null;
        if (!TryInt(colNumD.Value, 0, 0xFF, out int colNum)) return null;

        var rows = new List<double>(rowNum);
        if ((flag & 0x100) == 0 && rowNum != 0)
        {
            for (int i = 0; i < rowNum; i++)
            {
                if (!TryFinite(NextC(), out double v)) return null;
                rows.Add(v);
            }
        }
        var cols = new List<double>(colNum);
        if ((flag & 0x10000) == 0 && colNum != 0)
        {
            for (int i = 0; i < colNum; i++)
            {
                if (!TryFinite(NextC(), out double v)) return null;
                cols.Add(v);
            }
        }
        return Build(flag, colAlign, colU, colV, rowU, rowV, glaze, rowDist,
            rowNum, colNum, rows, cols, sx, sy, sz, ex, ey, ez, bulgeD.Value);
    }

    // —— 公共解析/组装 ——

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

    private static bool SkipPoly2D(TchBitReader r)
    {
        if (r.ReadBits(8) is null) return false;
        if (r.ReadBitShort() is not long count || count < 0 || count > MaxPolyCount) return false;
        for (long i = 0; i < count; i++)
        {
            double? x = r.ReadRawDouble();
            double? y = r.ReadRawDouble();
            double? bulge = TchPayloadCodec.ReadBitDouble(r);
            if (x is null || y is null || bulge is null) return false;
            if (!double.IsFinite(x.Value) || !double.IsFinite(y.Value) || !double.IsFinite(bulge.Value))
                return false;
        }
        return true;
    }

    private static double BlobDouble(byte[] blob, int offset)
    {
        long bits = 0;
        for (int i = 0; i < 8; i++)
        {
            bits |= (long)blob[offset + i] << (8 * i);
        }
        return BitConverter.Int64BitsToDouble(bits);
    }

    private static uint BlobU32(byte[] blob, int offset) =>
        (uint)(blob[offset] | (blob[offset + 1] << 8) | (blob[offset + 2] << 16) | (blob[offset + 3] << 24));

    private static TchCurtainWallGeom? Build(
        uint flag, int colAlign,
        double colU, double colV, double rowU, double rowV, double glaze, double rowDist,
        int rowNum, int colNum, IReadOnlyList<double> rows, IReadOnlyList<double> cols,
        double sx, double sy, double sz, double ex, double ey, double ez, double bulge)
    {
        if (!double.IsFinite(sx) || !double.IsFinite(sy) || !double.IsFinite(sz)) return null;
        if (!double.IsFinite(ex) || !double.IsFinite(ey) || !double.IsFinite(ez)) return null;
        if (!double.IsFinite(bulge)) return null;
        if (!double.IsFinite(colU) || !double.IsFinite(colV) || !double.IsFinite(rowU) || !double.IsFinite(rowV)
            || !double.IsFinite(glaze) || !double.IsFinite(rowDist)) return null;
        foreach (double v in rows)
        {
            if (!double.IsFinite(v)) return null;
        }
        foreach (double v in cols)
        {
            if (!double.IsFinite(v)) return null;
        }
        IReadOnlyList<(double X, double Y)>? center = TchWallGeomDecoder.BuildCenterline(sx, sy, ex, ey, bulge);
        if (center is null) return null;
        foreach (var p in center)
        {
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y)) return null;
        }
        return new TchCurtainWallGeom(
            sx, sy, sz, ex, ey, ez, bulge, flag, colAlign,
            colU, colV, rowU, rowV, glaze, rowDist,
            rowNum, colNum, rows, cols, center);
    }
}
