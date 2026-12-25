// TCH_TEXT（TDbText）结构化解码（V5/V6 内联、V6 文本流容器、V8/V10 加密路）
// RE 依据：docs/superpowers/specs/2026-12-26-tch-remaining-classes-design.md §2.1
//   - V5 kernel TDbText::dwgInFields / V10 TDbText::dwgInFields：own 层 ver2→硬指针→text→
//     Point3d→height→rotation→u8→[ver2>1 u8]；V10 own ver2>=3 改走 TDReadItem 文本流加密数
//   - 公共层 TEntityBase：ver<7 旧路（V5/V6）；ver>=9 新路（V8 ver18=0x11 / V10 0x12）
//   - 坐标序：V5/V6 为 (X,Y,Z)；V8/V10 加密路为 (Y,Z,X)（与 TCH_DIMENSION2 同源）

using System.Text;

namespace CadAgent.Core.Cad.Tarch;

/// <summary>TCH_TEXT 解码几何（纯值；句柄/图层/空间由 Data 层 overlay 补盖）。</summary>
public sealed record TchTextGeom(
    string Text,
    double X,
    double Y,
    double Height,
    double RotationRad);

/// <summary>TCH_TEXT overlay 记录（含句柄、类名、图层与空间归属）。</summary>
public sealed record TchTextRecord(
    string Handle,
    string DxfClass,
    string? Layer,
    string? Space,
    string Text,
    double X,
    double Y,
    double Height,
    double RotationRad);

/// <summary>TCH_TEXT 解码器：单对象纯函数，结构不符/截断/非有限数 → null（fail-closed）。</summary>
public static class TchTextDecoder
{
    public static TchTextGeom? Decode(byte[]? main, byte[]? textStream)
    {
        if (main is null || main.Length == 0)
        {
            return null;
        }
        try
        {
            var r = new TchBitReader(main);
            int ver = (int)(r.ReadBits(8) ?? 0);
            if (ver < 1)
            {
                return null;
            }
            return ver < 7
                ? DecodeLegacy(ver, r, textStream)
                : ver < 9
                    ? null // ver 7/8 未见真实样本：不猜布局
                    : DecodeStreamGeneration(ver, r, textStream);
        }
        catch
        {
            return null;
        }
    }

    // 旧路（ver<7，AC1018 内联或 AC1027 容器内 TArch ver=5/6）：字符串在主流（内联 GBK）
    // 或文本流（R2010+ 容器 UTF-16）；句柄在句柄流，不占主流。
    private static TchTextGeom? DecodeLegacy(int ver, TchBitReader r, byte[]? textStream)
    {
        double? d8 = ver > 1 ? ReadBitDouble(r) : null;
        if (ver > 1 && d8 is null) return null;
        if (ver > 2 && ReadBitDouble(r) is null) return null;
        if (ver > 3 && r.ReadBits(8) is null) return null;
        if (ver > 4 && r.ReadBitLong() is null) return null;

        bool hasTextStream = textStream is { Length: > 0 };
        TchBitReader? tr = hasTextStream ? new TchBitReader(textStream!) : null;

        if (ver > 5)
        {
            string? begin = hasTextStream ? ReadUtf16String(tr!) : ReadInlineAnsi(r);
            if (begin is null || !begin.StartsWith("TDBXDATAMAP_BLOCK_BEGIN_", StringComparison.Ordinal))
                return null;
            while (true)
            {
                string? key = hasTextStream ? ReadUtf16String(tr!) : ReadInlineAnsi(r);
                if (key is null) return null;
                if (key.StartsWith("TDBXDATAMAP_BLOCK_END_", StringComparison.Ordinal)) break;
                long? ty = r.ReadBitLong();
                if (ty is null) return null;
                switch (ty.Value)
                {
                    case 3:
                        if (r.ReadBitLong() is null) return null;
                        break;
                    case 5:
                        if (ReadBitDouble(r) is null) return null;
                        break;
                    case 8:
                        if ((hasTextStream ? ReadUtf16String(tr!) : ReadInlineAnsi(r)) is null) return null;
                        break;
                    case 0x4005:
                    case 0x4006:
                    case 0x4007:
                    case 0x4008:
                        for (int i = 0; i < 3; i++)
                            if (ReadBitDouble(r) is null) return null;
                        break;
                    case 0x4009:
                        if ((hasTextStream ? ReadUtf16String(tr!) : ReadInlineAnsi(r)) is null) return null;
                        break;
                    default:
                        return null;
                }
            }
        }

        if (r.ReadBits(8) is not ulong ver2Raw || ver2Raw > 2)
        {
            return null;
        }
        int ver2 = (int)ver2Raw;
        string? text = hasTextStream
            ? ReadUtf16String(tr!)?.TrimEnd('\0')
            : ReadInlineAnsi(r);
        if (text is null) return null;

        double?[] pt = new double?[3];
        for (int i = 0; i < 3; i++) pt[i] = ReadBitDouble(r);
        if (pt.Any(p => p is null)) return null;
        double? paperHeight = ReadBitDouble(r);
        double? rot = ReadBitDouble(r);
        if (paperHeight is null || rot is null) return null;
        if (r.ReadBits(8) is null) return null;
        if (ver2 > 1 && r.ReadBits(8) is null) return null;

        double scale = d8 is > 0 and < 1.0e6 ? d8.Value : 1.0;
        return Build(text, pt[0]!.Value, pt[1]!.Value, paperHeight.Value, rot.Value, scale);
    }

    // 新路（ver>=9：V8 ver18=0x11 / V10 0x12）：主数据流位读 + 文本流加密串（TDReadItem）。
    private static TchTextGeom? DecodeStreamGeneration(int ver, TchBitReader r, byte[]? textStream)
    {
        if (textStream is not { Length: > 0 })
        {
            return null;
        }
        int ver18 = (int)(r.ReadBits(8) ?? 0);
        if (ver18 != 0x11 && ver18 != 0x12)
        {
            return null;
        }
        var tr = new TchBitReader(textStream);
        string? guid1 = ReadUtf16String(tr);
        if (guid1 is null || !guid1.StartsWith("{", StringComparison.Ordinal))
        {
            return null;
        }
        int layout = LayoutOf(guid1);
        if (layout < 0)
        {
            return null;
        }
        (int X, int Y) = TchEncDim2Decoder.Keys(ver18, layout);
        int xor = (X >> 8) & 0xff;
        bool v10 = ver18 == 0x12;

        string? sD8 = ReadUtf16String(tr);
        string? sD10 = ReadUtf16String(tr);
        string? sTbf = ReadUtf16String(tr);
        if (sD8 is null || sD10 is null || sTbf is null) return null;
        double? d8 = TchEncDim2Decoder.Dec(sD8, Y, xor, v10);
        double? d10 = TchEncDim2Decoder.Dec(sD10, Y, xor, v10);
        int tbf = (int)(TchEncDim2Decoder.Dec(sTbf, Y, xor, v10) ?? -999);
        if (d8 is null || d10 is null || tbf != 0) return null;
        if (r.ReadBitLong() is not 0) return null;

        string? xbegin = ReadUtf16String(tr);
        if (xbegin is null || !xbegin.StartsWith("TDBXDATAMAP_BLOCK_BEGIN_", StringComparison.Ordinal))
            return null;
        while (true)
        {
            string? key = ReadUtf16String(tr);
            if (key is null) return null;
            if (key.StartsWith("TDBXDATAMAP_BLOCK_END_", StringComparison.Ordinal)) break;
            long? ty = r.ReadBitLong();
            if (ty is null) return null;
            switch (ty.Value)
            {
                case 3:
                    if (r.ReadBitLong() is null) return null;
                    break;
                case 5:
                    if (ReadBitDouble(r) is null) return null;
                    break;
                case 8:
                    if (ReadUtf16String(tr) is null) return null;
                    break;
                case 0x4005:
                case 0x4006:
                case 0x4007:
                case 0x4008:
                    for (int i = 0; i < 3; i++)
                        if (ReadBitDouble(r) is null) return null;
                    break;
                case 0x4009:
                    if (ReadUtf16String(tr) is null) return null;
                    break;
                default:
                    return null;
            }
        }

        string? guid2 = ReadUtf16String(tr);
        if (guid2 is null || !guid2.StartsWith("{", StringComparison.Ordinal)) return null;
        if (ReadUtf16String(tr) is null) return null; // layout 字节串（消费）

        if (r.ReadBits(8) is not ulong ver2Raw || ver2Raw > 4)
        {
            return null;
        }
        int ver2 = (int)ver2Raw;
        double scale = d8 is > 0 and < 1.0e6 ? d8.Value : 1.0;

        if (ver2 >= 3)
        {
            int own18 = (int)(r.ReadBits(8) ?? 0);
            if (own18 != 0x11 && own18 != 0x12)
            {
                return null;
            }
            (int X2, int Y2) = TchEncDim2Decoder.Keys(own18, layout);
            int xor2 = (X2 >> 8) & 0xff;
            bool v10b = own18 == 0x12;

            string? text = ReadUtf16String(tr);
            if (text is null) return null;
            double?[] pt = new double?[3];
            for (int i = 0; i < 3; i++) pt[i] = ReadBitDouble(r);
            if (pt.Any(p => p is null)) return null;
            string? s1 = ReadUtf16String(tr);
            string? s2 = ReadUtf16String(tr);
            string? s3 = ReadUtf16String(tr);
            string? s4 = ReadUtf16String(tr);
            if (s1 is null || s2 is null || s3 is null || s4 is null) return null;
            double? h = TchEncDim2Decoder.Dec(s1, Y2, xor2, v10b);
            double? rot = TchEncDim2Decoder.Dec(s2, Y2, xor2, v10b);
            double? b1 = TchEncDim2Decoder.Dec(s3, Y2, xor2, v10b);
            double? b2 = TchEncDim2Decoder.Dec(s4, Y2, xor2, v10b);
            if (h is null || rot is null || b1 is null || b2 is null) return null;
            // 加密路 Point3d 流内顺序为 (Y, Z, X)：pt[0]=Y、pt[2]=X。
            return Build(text, pt[2]!.Value, pt[0]!.Value, h.Value, rot.Value, scale);
        }

        // V8/V10 legacy own 路（ver2<3，未见真实样本）：字符串与加密数仍在文本流/主流。
        string? ltext = ReadUtf16String(tr);
        if (ltext is null) return null;
        double?[] lpt = new double?[3];
        for (int i = 0; i < 3; i++) lpt[i] = ReadBitDouble(r);
        if (lpt.Any(p => p is null)) return null;
        string? d1 = ReadUtf16String(tr);
        string? d2 = ReadUtf16String(tr);
        string? d3 = ReadUtf16String(tr);
        string? d4 = ReadUtf16String(tr);
        if (d1 is null || d2 is null || d3 is null || d4 is null) return null;
        double? lh = TchEncDim2Decoder.Dec(d1, Y, xor, v10);
        double? lrot = TchEncDim2Decoder.Dec(d2, Y, xor, v10);
        if (lh is null || lrot is null) return null;
        return Build(ltext, lpt[0]!.Value, lpt[1]!.Value, lh.Value, lrot.Value, scale);
    }

    private static TchTextGeom? Build(
        string text, double x, double y, double paperHeight, double rotationRad, double scale)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y)) return null;
        if (!double.IsFinite(paperHeight) || paperHeight <= 0) return null;
        if (!double.IsFinite(rotationRad)) return null;
        double height = paperHeight * scale;
        if (!double.IsFinite(height) || height <= 0) return null;
        return new TchTextGeom(text, x, y, height, rotationRad);
    }

    private static double? ReadBitDouble(TchBitReader r)
    {
        (double Value, byte Selector)? st = r.ReadBitDoubleStrict();
        return st is null ? null : st.Value.Value;
    }

    private static string? ReadUtf16String(TchBitReader r)
    {
        long? len = r.ReadBitShort();
        if (len is null || len < 0 || len > 4096) return null;
        if (len == 0) return "";
        var buf = new byte[len.Value * 2];
        for (int i = 0; i < buf.Length; i++)
        {
            ulong? b = r.ReadBits(8);
            if (b is null) return null;
            buf[i] = (byte)b.Value;
        }
        return Encoding.Unicode.GetString(buf);
    }

    private static string? ReadInlineAnsi(TchBitReader r)
    {
        long? len = r.ReadBitShort();
        if (len is null || len < 0 || len > 4096) return null;
        if (len == 0) return "";
        var buf = new byte[len.Value];
        for (int i = 0; i < buf.Length; i++)
        {
            ulong? b = r.ReadBits(8);
            if (b is null) return null;
            buf[i] = (byte)b.Value;
        }
        int n = buf.Length;
        while (n > 0 && buf[n - 1] == 0) n--;
        if (n == 0) return "";
        byte[] core = buf[..n];
        bool ascii = true;
        foreach (byte b in core)
        {
            if (b >= 0x80) { ascii = false; break; }
        }
        if (ascii)
        {
            return new string(core.Select(b => (char)b).ToArray());
        }
        return TchTextCodec.DecodeByteString(core);
    }

    private static int LayoutOf(string guid)
    {
        if (guid.Length < 32 || !char.IsDigit(guid[4]) || !char.IsDigit(guid[16]) || !char.IsDigit(guid[30]))
        {
            return -1;
        }
        return (guid[4] - '0') * 100 + (guid[16] - '0') * 10 + (guid[30] - '0');
    }
}
