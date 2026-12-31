// 天正 TCH_DIMENSION2 旧格式（V5 内联路，AC1018/R2004）：ver<7 阶梯 + 内联 ASCII 串 + 明文数值。
// 依据：outputs/tch-native-decoding-20261224/12-v10-main-stream-alignment.md §九（s3 136 条 / elec-01 6 条实测）。

using System.Text;

namespace CadAgent.Core.Cad.Tarch;

/// <summary>TCH_DIMENSION2 旧格式（V5）解码结果。</summary>
public sealed record TchDim2V5Result(
    int Ver,
    int Ver2,
    (double X, double Y, double Z) Origin,
    double DirectionRad,
    double DimlineOffset,
    IReadOnlyList<double> Segments,
    int Flags,
    IReadOnlyList<(int Key, string Text)> TextEntries);

/// <summary>TCH_DIMENSION2 旧格式（V5）解码：AC1018 主数据流明文布局（无加密、串内联）。</summary>
public static class TchDim2V5Decoder
{
    /// <summary>
    /// 解一条 V5 TCH_DIMENSION2（main=类专有数据流）。ver>=7 或结构不符 → null。
    /// 字段序（实测 136/136 s3 + 6/6 elec-01）：
    /// ver → d8(ver&gt;1) → d10(ver&gt;2) → tbf(ver&gt;3) → TEntityFields count(ver&gt;4，须 0)
    /// → XDataMap(ver&gt;5) → ver2(&lt;2) → origin Point3d → d140 方向 → d148 偏移
    /// → BitShort n + n×段长 → BitShort flags → flags&amp;2 点表 / flags&amp;4 文本表。
    /// <paramref name="spans"/> 非空时收集可定位字段的位位置（失败时不写入任何 span）。
    /// </summary>
    public static TchDim2V5Result? Decode(byte[] main, List<TchFieldSpan>? spans = null)
    {
        if (main is null || main.Length == 0)
        {
            return null;
        }
        var r = new TchBitReader(main);
        long? verByte = (long?)r.ReadBits(8);
        if (verByte is null || verByte < 1 || verByte >= 7)
        {
            return null;
        }
        long ver = verByte.Value;
        if (ver > 1 && r.ReadBitDouble() is null)
        {
            return null;
        }
        if (ver > 2 && r.ReadBitDouble() is null)
        {
            return null;
        }
        if (ver > 3 && r.ReadBits(8) is null)
        {
            return null;
        }
        if (ver > 4 && r.ReadBitLong() != 0)
        {
            return null; // TEntityFields count（实测恒 0）
        }
        if (ver > 5)
        {
            if (ReadVariableText(r) is null)
            {
                return null;
            }
            while (true)
            {
                string? key = ReadVariableText(r);
                if (key is null)
                {
                    return null;
                }
                if (key == "TDBXDATAMAP_BLOCK_END_")
                {
                    break;
                }
                long? ty = r.ReadBitLong();
                if (ty is null)
                {
                    return null;
                }
                switch (ty.Value)
                {
                    case 3:
                        if (r.ReadBitLong() is null) return null;
                        break;
                    case 5:
                        if (r.ReadBitDouble() is null) return null;
                        break;
                    case 8:
                        if (ReadVariableText(r) is null) return null;
                        break;
                    case 0x4005:
                    case 0x4006:
                    case 0x4007:
                    case 0x4008:
                        for (int i = 0; i < 3; i++)
                        {
                            if (r.ReadBitDouble() is null) return null;
                        }
                        break;
                    case 0x4009:
                        if (ReadVariableText(r) is null) return null;
                        break;
                    default:
                        return null;
                }
            }
        }
        long? ver2 = (long?)r.ReadBits(8);
        if (ver2 is null || ver2 >= 2)
        {
            return null;
        }
        var trace = spans is null ? null : new List<TchFieldSpan>();
        if (!TryReadBitDoubleField(r, trace, "origin.x", 0, out double ox)
            || !TryReadBitDoubleField(r, trace, "origin.y", 0, out double oy)
            || !TryReadBitDoubleField(r, trace, "origin.z", 0, out double oz))
        {
            return null;
        }
        if (!TryReadBitDoubleField(r, trace, "dir", 0, out double dir)
            || !TryReadBitDoubleField(r, trace, "off", 0, out double off))
        {
            return null;
        }
        long? n = r.ReadBitShort();
        if (n is null)
        {
            return null;
        }
        var segs = new List<double>((int)n.Value);
        for (int i = 0; i < n.Value; i++)
        {
            if (!TryReadBitDoubleField(r, trace, "segment", i, out double seg))
            {
                return null;
            }
            segs.Add(seg);
        }
        long? flags = r.ReadBitShort();
        if (flags is null)
        {
            return null;
        }
        var texts = new List<(int, string)>();
        if ((flags.Value & 2) != 0)
        {
            long? pn = r.ReadBitShort();
            if (pn is null)
            {
                return null;
            }
            for (int i = 0; i < pn.Value; i++)
            {
                if (r.ReadBitShort() is null)
                {
                    return null;
                }
                long sx = r.Position;
                if (r.ReadRawDouble() is null)
                {
                    return null;
                }
                long sy = r.Position;
                if (r.ReadRawDouble() is null)
                {
                    return null;
                }
                if (trace is not null)
                {
                    trace.Add(new TchFieldSpan("point.x", i, sx, TchFieldTrace.RawDoubleSpanBits, 0));
                    trace.Add(new TchFieldSpan("point.y", i, sy, TchFieldTrace.RawDoubleSpanBits, 0));
                }
            }
        }
        if ((flags.Value & 4) != 0)
        {
            long? tn = r.ReadBitShort();
            if (tn is null)
            {
                return null;
            }
            for (int i = 0; i < tn.Value; i++)
            {
                long? key = r.ReadBitShort();
                string? text = ReadVariableText(r);
                if (key is null || text is null)
                {
                    return null;
                }
                texts.Add(((int)key.Value, text));
            }
        }
        if (spans is not null && trace is not null)
        {
            spans.AddRange(trace); // 解码成功才交付 span（fail-closed）
        }
        return new TchDim2V5Result(
            (int)ver, (int)ver2.Value, (ox, oy, oz), dir, off, segs, (int)flags.Value, texts);
    }

    /// <summary>
    /// 严格读一个 BitDouble 字段并在成功时记 span（BitStart 指向选择子首位）。
    /// 未定义选择子 3 / 越界 → <see cref="TchBitReader.ReadBitDoubleStrict"/> 返回 null → 字段读取失败
    /// （fail-closed，不读作幻影零值）；调用方据此返回 null。
    /// </summary>
    private static bool TryReadBitDoubleField(
        TchBitReader r, List<TchFieldSpan>? trace, string field, int index, out double value)
    {
        long start = r.Position;
        var read = r.ReadBitDoubleStrict();
        if (read is null)
        {
            value = 0;
            return false;
        }
        value = read.Value.Value;
        trace?.Add(new TchFieldSpan(field, index, start, TchFieldTrace.BitDoubleSpanBits, read.Value.Selector));
        return true;
    }

    /// <summary>AC1018 内联 ASCII 串：BitShort 长度 + 逐字节 8 位（去 NUL，同 ACadSharp ReadVariableText）。</summary>
    private static string? ReadVariableText(TchBitReader r)
    {
        long? len = r.ReadBitShort();
        if (len is null)
        {
            return null;
        }
        if (len.Value <= 0)
        {
            return string.Empty;
        }
        if (len.Value > 4096)
        {
            return null;
        }
        var buf = new byte[len.Value];
        for (int i = 0; i < buf.Length; i++)
        {
            ulong? b = r.ReadBits(8);
            if (b is null)
            {
                return null;
            }
            buf[i] = (byte)b.Value;
        }
        return Encoding.ASCII.GetString(buf).Replace("\0", "");
    }
}
