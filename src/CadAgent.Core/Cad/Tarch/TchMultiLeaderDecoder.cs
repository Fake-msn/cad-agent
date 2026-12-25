// TCH_MULTILEADER（TDbSymbMultiLeader + TDbSymbWithText）结构化解码。
// RE 依据：docs/superpowers/specs/2026-12-26-tch-remaining-classes-batch2-design.md §2
//   - TDbSymbWithText::dwgInFields（V10 @0x1c37a9a0）：own ver<4 直读（硬指针→double→double→
//     [ver>=2 硬指针]→[ver>=3 ushort]）或新路（ver>=4：own ver18 → TDReadItem double/double→
//     硬指针→ushort）；TDbSymbWithText +0x158 = 纸面字高 mm。
//   - TDbSymbMultiLeader::dwgInFields（V10 @0x1c3794e0）：own ver2<7 直读 / ver2>=7 TDReadItem；
//     +0x180 = 文本锚点（主数据流 raw double 点对），+0x1f0/+0x1f8 = 两行文本，
//     +0x1a0 = 引线顶点列表（主数据流 raw double 点对）。
//   - 公共 TEntityBase 与 TEntityFields/XDataMap 处理同 TCH_TEXT（字段名串与文本流串分离）。

namespace CadAgent.Core.Cad.Tarch;

/// <summary>TCH_MULTILEADER 解码器：纯函数、零 I/O；结构不符/截断/非有限 → null（fail-closed）。</summary>
public static class TchMultiLeaderDecoder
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
            if (ver < 9) return null; // ver 7/8 未见真实样本
            return DecodeStreamGeneration(ver, r, textStream);
        }
        catch
        {
            return null;
        }
    }

    private static bool ReadEntityFields(TchBitReader r, Func<string?> readStr)
    {
        if (r.ReadBitLong() is not long count || count < 0 || count > 1024) return false;
        for (int i = 0; i < count; i++)
        {
            if (readStr() is null) return false;
            if (r.ReadBitShort() is not long ty) return false;
            // 实测 ML 字段表仅出现 type=200 double（线下文字页宽=0.0）；其余类型未观测，fail-closed。
            if (ty != 200 || TchPayloadCodec.ReadBitDouble(r) is null) return false;
        }
        return true;
    }

    private static bool SkipXDataMap(TchBitReader r, Func<string?> readStr)
    {
        string? begin = readStr();
        if (begin is null || !begin.StartsWith("TDBXDATAMAP_BLOCK_BEGIN_", StringComparison.Ordinal))
            return false;
        while (true)
        {
            string? key = readStr();
            if (key is null) return false;
            if (key.StartsWith("TDBXDATAMAP_BLOCK_END_", StringComparison.Ordinal)) return true;
            long? ty = r.ReadBitLong();
            if (ty is null) return false;
            switch (ty.Value)
            {
                case 3:
                    if (r.ReadBitLong() is null) return false;
                    break;
                case 5:
                    if (TchPayloadCodec.ReadBitDouble(r) is null) return false;
                    break;
                case 8:
                    if (readStr() is null) return false;
                    break;
                case 0x4005:
                case 0x4006:
                case 0x4007:
                case 0x4008:
                    for (int i = 0; i < 3; i++)
                        if (TchPayloadCodec.ReadBitDouble(r) is null) return false;
                    break;
                case 0x4009:
                    if (readStr() is null) return false;
                    break;
                default:
                    return false;
            }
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
        if (ver > 3 && r.ReadBits(8) is not 0UL) return null; // tbf 实测恒 0（非 0 列表布局未覆盖，fail-closed）

        bool hasStream = textStream is { Length: > 0 };
        TchBitReader? tr = hasStream ? new TchBitReader(textStream!) : null;
        string? ReadStr() => hasStream ? TchPayloadCodec.ReadUtf16String(tr!) : TchPayloadCodec.ReadInlineAnsi(r);

        if (ver > 4 && !ReadEntityFields(r, ReadStr)) return null;
        if (ver > 5 && !SkipXDataMap(r, ReadStr)) return null;

        // TDbSymbWithText own（legacy ver 0..3）
        if (r.ReadBits(8) is not ulong vwRaw || vwRaw > 3) return null;
        int vw = (int)vwRaw;
        double? paperHeight = TchPayloadCodec.ReadBitDouble(r);
        if (paperHeight is null) return null;
        double rotation = 0.0;
        if (vw >= 2)
        {
            double? d160 = TchPayloadCodec.ReadBitDouble(r);
            if (d160 is null) return null;
            rotation = d160.Value;
        }
        if (vw >= 3 && r.ReadBitShort() is null) return null;

        // TDbSymbMultiLeader own（legacy ver2 0..6）
        if (r.ReadBits(8) is not ulong v2Raw || v2Raw > 6) return null;
        int v2 = (int)v2Raw;
        if (r.ReadBits(8) is null) return null; // +0x178
        (double X, double Y)? anchor = TchPayloadCodec.ReadRawPoint2d(r);
        if (anchor is null) return null;
        if (TchPayloadCodec.ReadBitDouble(r) is null) return null; // +0x198
        if (r.ReadBits(8) is null) return null; // +0x1e8
        string? s1 = ReadStr();
        string? s2 = ReadStr();
        if (s1 is null || s2 is null) return null;
        if (r.ReadBits(8) is not ulong countRaw) return null;
        int count = (int)countRaw;
        for (int i = 0; i < count; i++)
            if (TchPayloadCodec.ReadRawPoint2d(r) is null) return null;
        if (v2 > 1 && TchPayloadCodec.ReadBitDouble(r) is null) return null;
        if (v2 >= 3)
        {
            if (TchPayloadCodec.ReadBitDouble(r) is null) return null;
            if (r.ReadBits(8) is null) return null;
            if (TchPayloadCodec.ReadBitDouble(r) is null) return null;
        }
        if (v2 >= 4)
        {
            if (r.ReadBits(8) is null) return null;
            if (TchPayloadCodec.ReadRawPoint2d(r) is null) return null;
        }
        if (v2 > 4)
        {
            if (TchPayloadCodec.ReadBitDoublePoint3d(r) is null) return null;
            if (TchPayloadCodec.ReadBitDoublePoint3d(r) is null) return null;
        }
        if (v2 == 6)
        {
            if (ReadStr() is null || ReadStr() is null) return null;
        }
        return Build(JoinLines(s1, s2), anchor.Value.X, anchor.Value.Y, paperHeight.Value, d8,
            layoutRotation, rotation);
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

        double? d8 = DecNext(tr, Y, xor, v10);
        double? d10 = DecNext(tr, Y, xor, v10);
        double? tbf = DecNext(tr, Y, xor, v10);
        if (d8 is null || d10 is null || tbf is null || tbf.Value != 0) return null;
        double layoutRotation = d10.Value;

        if (!ReadEntityFields(r, () => TchPayloadCodec.ReadUtf16String(tr))) return null;
        if (!SkipXDataMap(r, () => TchPayloadCodec.ReadUtf16String(tr))) return null;
        string? guid2 = TchPayloadCodec.ReadUtf16String(tr);
        if (guid2 is null || !guid2.StartsWith("{", StringComparison.Ordinal)) return null;
        if (TchPayloadCodec.ReadUtf16String(tr) is null) return null; // layout 串（消费）

        // TDbSymbWithText own：实测 V8 走 ver>=4 新路（own ver18 + TDReadItem）。
        if (r.ReadBits(8) is not ulong vwRaw || vwRaw != 4) return null;
        int own18 = (int)(r.ReadBits(8) ?? 0);
        if (own18 != 0x11 && own18 != 0x12) return null;
        (int Xw, int Yw) = TchEncDim2Decoder.Keys(own18, layout);
        int xorW = (Xw >> 8) & 0xff;
        bool v10W = own18 == 0x12;
        double? paperHeight = DecNext(tr, Yw, xorW, v10W);
        if (paperHeight is null) return null;
        double? rotation = DecNext(tr, Yw, xorW, v10W); // +0x160 SetTextRotation
        if (rotation is null) return null;
        if (DecNext(tr, Yw, xorW, v10W) is null) return null; // +0x170 ushort

        // TDbSymbMultiLeader own：实测 V8 走 ver2=7 新路（own ver18 + TDReadItem）。
        if (r.ReadBits(8) is not ulong v2Raw || v2Raw != 7) return null;
        int m18 = (int)(r.ReadBits(8) ?? 0);
        if (m18 != 0x11 && m18 != 0x12) return null;
        (int Xm, int Ym) = TchEncDim2Decoder.Keys(m18, layout);
        int xorM = (Xm >> 8) & 0xff;
        bool v10M = m18 == 0x12;
        double? Next() => DecNext(tr, Ym, xorM, v10M);

        if (ByteOf(Next()) is null) return null; // +0x178
        (double X, double Y)? anchor = TchPayloadCodec.ReadRawPoint2d(r);
        if (anchor is null) return null;
        if (Next() is null) return null;          // +0x198
        if (ByteOf(Next()) is null) return null;  // +0x1e8
        string? s1 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        string? s2 = TchPayloadCodec.ReadUtf16String(tr)?.TrimEnd('\0');
        if (s1 is null || s2 is null) return null;
        if (ByteOf(Next()) is not int count) return null;
        for (int i = 0; i < count; i++)
            if (TchPayloadCodec.ReadRawPoint2d(r) is null) return null;
        if (Next() is null) return null;          // +0x1e0
        if (Next() is null) return null;          // +0x210
        if (ByteOf(Next()) is null) return null;  // +0x17c
        if (Next() is null) return null;          // +0x218
        if (ByteOf(Next()) is null) return null;  // +0x224
        if (TchPayloadCodec.ReadRawPoint2d(r) is null) return null; // +0x228
        if (TchPayloadCodec.ReadBitDoublePoint3d(r) is null) return null; // +0x240
        if (TchPayloadCodec.ReadBitDoublePoint3d(r) is null) return null; // +0x258

        return Build(JoinLines(s1, s2), anchor.Value.X, anchor.Value.Y, paperHeight.Value, d8,
            layoutRotation, rotation.Value);
    }

    private static double? DecNext(TchBitReader tr, int y, int xor, bool v10)
    {
        string? s = TchPayloadCodec.ReadUtf16String(tr);
        return s is null ? null : TchEncDim2Decoder.Dec(s, y, xor, v10);
    }

    private static int? ByteOf(double? v)
    {
        if (v is not double d || !double.IsFinite(d) || d < 0 || d > 255) return null;
        double r = Math.Round(d);
        if (Math.Abs(d - r) > 1e-6) return null;
        return (int)r;
    }

    private static string JoinLines(string s1, string s2)
    {
        s1 = s1.TrimEnd('\0');
        s2 = s2.TrimEnd('\0');
        if (s1.Length == 0) return s2;
        if (s2.Length == 0) return s1;
        return s1 + "\n" + s2;
    }

    private static TchTextGeom? Build(
        string text, double x, double y, double paperHeight, double? d8,
        double layoutRotation, double textRotation)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) return null;
        if (!double.IsFinite(paperHeight) || paperHeight <= 0) return null;
        if (!double.IsFinite(layoutRotation) || !double.IsFinite(textRotation)) return null;
        double totalRotation = layoutRotation + textRotation;
        if (!double.IsFinite(totalRotation)) return null;
        double height = paperHeight * TchPayloadCodec.ScaleOf(d8);
        if (!double.IsFinite(height) || height <= 0) return null;
        return new TchTextGeom(text, x, y, height, NormalizeAngle(totalRotation));
    }

    private static double NormalizeAngle(double radians)
    {
        const double twoPi = Math.PI * 2.0;
        double r = radians % twoPi;
        if (r < 0) r += twoPi;
        return r >= twoPi ? 0.0 : r;
    }
}
