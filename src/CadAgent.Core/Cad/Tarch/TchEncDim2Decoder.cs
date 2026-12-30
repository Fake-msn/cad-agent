// 天正 TCH_DIMENSION2 加密路解码器（V8 / V10，AC1027）
// 依据：TgDataEncrypt::TDReadItem 链路逆向（见 outputs/tch-native-decoding-20261224/ 11~12 号文档）
//   - TEntityBase 新路（ver>=9）：读 GUID → Layout2Wcs → layout → TDReadItem 逐字段（从文本流取串）
//   - TDbDimension2 own 层 ver2==2：ver18（0x12=V10 / 0x11=V8）→ Point3d(主数据流位读)→
//     TDReadItem(double,double,count,n×double,flags) → flags 条件段
//   - 文本串解密：配对解码 (c1-Y)*26+(c2-Y) → XOR 字节 (X>>8)&0xff → 修剪
//     （V10: delete(0);delete(0);delete(1) ；V8: delete(0);delete(1)）
//   - 量测文本 = flags & 4 的 readString 直读原文字符串

namespace CadAgent.Core.Cad.Tarch;

/// <summary>TCH_DIMENSION2 加密路解码结果。</summary>
public sealed record TchEncDim2Result(
    int Ver,
    int Ver2,
    int Layout,
    (double X, double Y, double Z) Origin,
    double D168,
    double D170,
    IReadOnlyList<double> Segments,
    int Flags,
    IReadOnlyList<(int Key, string Text)> TextEntries);

/// <summary>TCH_DIMENSION2 加密路解码（AC1027：V8 ver18=0x11 / V10 ver18=0x12）。</summary>
public static class TchEncDim2Decoder
{
    /// <summary>从文本段原始字节读出 ReadVariableText 串（AC1027：BitShort 长度 + 长度×2 字节 UTF-16LE）。</summary>
    public static IReadOnlyList<string> ReadTextStrings(byte[] textStream)
    {
        var list = new List<string>();
        var r = new TchBitReader(textStream);
        while (true)
        {
            long? len = r.ReadBitShort();
            if (len is null || len.Value == 0)
            {
                break;
            }
            int nbytes = (int)(len.Value << 1);
            var buf = new byte[nbytes];
            for (int i = 0; i < nbytes; i++)
            {
                ulong? b = r.ReadBits(8);
                if (b is null)
                {
                    return list;
                }
                buf[i] = (byte)b.Value;
            }
            list.Add(System.Text.Encoding.Unicode.GetString(buf).TrimEnd('\0'));
        }
        return list;
    }

    /// <summary>
    /// 解一条 TCH_DIMENSION2 的加密路（main=主数据流，textStream=捕获的文本段或不传则由 textStrings 给）。
    /// <paramref name="spans"/> 非空时收集主数据流明文字段的位位置（origin 三点 + flags&amp;2 点表；
    /// 方向/偏移/段长/flags 在 AC1027 是加密文本串，不记 span；失败时不写入任何 span）。
    /// </summary>
    public static TchEncDim2Result? Decode(
        byte[] main, IReadOnlyList<string> textStrings, List<TchFieldSpan>? spans = null)
    {
        if (textStrings.Count < 8)
        {
            return null;
        }
        if (!textStrings[0].StartsWith("{", StringComparison.Ordinal) || textStrings[0].Length < 32)
        {
            return null;
        }

        // Layout2Wcs: layout = guid[4]*100 + guid[16]*10 + guid[30]
        string guid = textStrings[0];
        if (!char.IsDigit(guid[4]) || !char.IsDigit(guid[16]) || !char.IsDigit(guid[30]))
        {
            return null;
        }
        int layout = (guid[4] - '0') * 100 + (guid[16] - '0') * 10 + (guid[30] - '0');

        var r = new TchBitReader(main);
        int ver = (int)(r.ReadBits(8) ?? 0);
        if (ver < 9 || ver >= 12)
        {
            return null; // 加密路只在 TEntityBase 新路 ver>=9
        }
        int ver18 = (int)(r.ReadBits(8) ?? 0);
        if (ver18 != 0x11 && ver18 != 0x12)
        {
            return null; // 仅覆盖 V8(0x11) / V10(0x12) 密钥表
        }
        (int X, int Y) = Keys(ver18, layout);
        int xor = (X >> 8) & 0xff;
        bool v10 = ver18 == 0x12;

        int ti = 1;
        int nText = textStrings.Count;
        // TEntityBase: this+8, this+0x10（文本串）
        double d8 = Dec(textStrings[ti++], Y, xor, v10) ?? double.NaN;
        double d10 = Dec(textStrings[ti++], Y, xor, v10) ?? double.NaN;
        int tbf = (int)(Dec(textStrings[ti++], Y, xor, v10) ?? 0);
        if (tbf != 0)
        {
            return null; // 本实现只覆盖 tbf==0
        }

        // TEntityFields::DwgIn：count 从主数据流（BitLong）；本图恒 0
        int fieldCnt = (int)(r.ReadBitLong() ?? 0);
        if (fieldCnt != 0)
        {
            return null;
        }

        // TDbXDataMap::dwgInFields：text BEGIN → [key → main 类型码/值] → text END
        while (ti < nText && textStrings[ti] != "TDBXDATAMAP_BLOCK_BEGIN_")
        {
            ti++;
        }
        if (ti >= nText)
        {
            return null;
        }
        ti++; // 过 BEGIN
        while (ti < nText && textStrings[ti] != "TDBXDATAMAP_BLOCK_END_")
        {
            ti++; // key 串
            int ty = (int)(r.ReadBitLong() ?? 0);
            switch (ty)
            {
                case 3: r.ReadBitLong(); break;
                case 5: r.ReadBitDouble(); break;
                case 8: ti++; break;
                case 0x4005: case 0x4006: case 0x4007: case 0x4008:
                    r.ReadBitDouble(); r.ReadBitDouble(); r.ReadBitDouble(); break;
                default: return null; // 未覆盖的 XDataMap 类型
            }
        }
        if (ti >= nText)
        {
            return null;
        }
        ti++; // 过 END

        // GUID2 (this+0x118) + this[0x120]
        if (ti < nText && textStrings[ti].StartsWith("{", StringComparison.Ordinal))
        {
            ti++;
        }
        if (ti >= nText)
        {
            return null;
        }
        ti++; // this[0x120]

        // —— own 层（主数据流）：ver2 / ver18 ——
        int ver2 = (int)(r.ReadBits(8) ?? 0);
        if (ver2 != 2)
        {
            return null; // 加密路 ver2==2
        }
        _ = (int)(r.ReadBits(8) ?? 0); // own ver18

        var trace = spans is null ? null : new List<TchFieldSpan>();
        // Point3d origin：主数据流 3 个 bit-double。实测（V8/V10 各 668/668 与 exploded DXF 对拍）：
        // 流内顺序为 (Y, Z, X) 相对 DWG WCS —— 第 3 个是 X、第 1 个是 Y、第 2 个恒 0 是 Z；
        // 按 (X,Y,Z) 直读会把锚点放到 y=0（锚点全孤立）。
        double a = ReadTrackedOrigin(r, trace, "origin.y");
        double b = ReadTrackedOrigin(r, trace, "origin.z");
        double c = ReadTrackedOrigin(r, trace, "origin.x");
        double ox = c, oy = a, oz = b;

        if (ti + 3 > nText)
        {
            return null; // d168 / d170 / count 文本串不足
        }
        double d168 = Dec(textStrings[ti++], Y, xor, v10) ?? double.NaN;
        double d170 = Dec(textStrings[ti++], Y, xor, v10) ?? double.NaN;
        int count = (int)(Dec(textStrings[ti++], Y, xor, v10) ?? 0);
        if (count < 0 || ti + count + 1 > nText)
        {
            return null; // 段长 + flags 文本串不足
        }
        var segs = new List<double>(count);
        for (int i = 0; i < count; i++)
        {
            segs.Add(Dec(textStrings[ti++], Y, xor, v10) ?? double.NaN);
        }
        int flags = (int)(Dec(textStrings[ti++], Y, xor, v10) ?? 0);
        var texts = new List<(int, string)>();
        if ((flags & 2) != 0 && ti < nText)
        {
            // 点表：count + n×(key + Point2d)
            int pn = (int)(Dec(textStrings[ti++], Y, xor, v10) ?? 0);
            for (int i = 0; i < pn; i++)
            {
                if (ti < nText) { ti++; } // key
                long sx = r.Position;
                double? px = r.ReadRawDouble();
                long sy = r.Position;
                double? py = r.ReadRawDouble(); // Point2d（主数据流，raw double ×2）
                if (trace is not null)
                {
                    if (px is not null)
                    {
                        trace.Add(new TchFieldSpan("point.x", i, sx, TchFieldTrace.RawDoubleSpanBits, 0));
                    }
                    if (py is not null)
                    {
                        trace.Add(new TchFieldSpan("point.y", i, sy, TchFieldTrace.RawDoubleSpanBits, 0));
                    }
                }
            }
        }
        if ((flags & 4) != 0 && ti < nText)
        {
            int tn = (int)(Dec(textStrings[ti++], Y, xor, v10) ?? 0);
            for (int i = 0; i < tn && ti < nText; i++)
            {
                int key = (int)(Dec(textStrings[ti++], Y, xor, v10) ?? 0);
                if (ti < nText)
                {
                    texts.Add((key, textStrings[ti++]));
                }
            }
        }
        if (spans is not null && trace is not null)
        {
            spans.AddRange(trace); // 解码成功才交付 span（fail-closed）
        }
        return new TchEncDim2Result(ver, ver2, layout, (ox, oy, oz), d168, d170, segs, flags, texts);
    }

    /// <summary>
    /// 严格读一个 origin 分量并记 span；读失败（越界或未定义选择子 3）→ NaN 继续（沿用旧
    /// <c>ReadBitDouble() ?? NaN</c> 的 NaN 语义），此时不记 span（值未知，位置不可信）。
    /// </summary>
    private static double ReadTrackedOrigin(TchBitReader r, List<TchFieldSpan>? trace, string field)
    {
        long start = r.Position;
        var read = r.ReadBitDoubleStrict();
        if (read is null)
        {
            return double.NaN;
        }
        trace?.Add(new TchFieldSpan(field, 0, start, TchFieldTrace.BitDoubleSpanBits, read.Value.Selector));
        return read.Value.Value;
    }

    internal static (int X, int Y) Keys(int ver18, int layout)
    {
        if (ver18 == 0x12)
        {
            if (layout < 5) return (layout * 10 + 0x72, layout * 8 + 0x76);
            if (layout < 10) return (layout * 11 + 0x93, layout * 8 + 0xda);
            if (layout < 15) return (layout * 13 + 0x13a, layout * 8 + 0x13e);
            if (layout < 20) return (layout * 15 + 0x9d, layout * 8 + 0x1a2);
            return (layout * 18 + 0xd6, layout * 3 + 0x206);
        }
        // 其它（如 V8 ver18=0x11）：else 分支
        int X = 0x9d2, Y = 0xc6;
        if (layout < 100)
        {
            Y = 0xdf;
            X = layout + 0x9d2;
        }
        return (X, Y);
    }

    internal static double? Dec(string s, int y, int xor, bool v10)
    {
        if (s.Length < 2)
        {
            return null;
        }
        var chars = new char[s.Length / 2];
        for (int i = 0; i < chars.Length; i++)
        {
            int v = ((s[i * 2] - y) * 26 + (s[i * 2 + 1] - y)) ^ xor;
            chars[i] = (char)(v & 0xffff);
        }
        string t = new string(chars);
        if (v10)
        {
            t = t.Length > 0 ? t.Substring(1) : t;
            t = t.Length > 0 ? t.Substring(1) : t;
        }
        else
        {
            t = t.Length > 0 ? t.Substring(1) : t;
        }
        if (t.Length > 1)
        {
            t = t.Substring(0, 1) + t.Substring(2);
        }
        return double.TryParse(t, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : null;
    }
}
