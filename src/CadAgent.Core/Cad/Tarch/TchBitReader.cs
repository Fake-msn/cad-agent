// 天正位流读取器（TchBitReader）
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch_binary.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
//
// 移植目的：天正 TCH_* 二进制对象负载采用位打包三流 DWG 记录；本读取器提供恢复
// 字符串流、属性记录与位双精度坐标所需的确定性位级原语（peek_bits 语义：MSB-first，
// 越界返回 null 且不推进位偏移，count=0 返回 0）。

namespace CadAgent.Core.Cad.Tarch;

/// <summary>
/// 天正（TCH_*）二进制负载的位级读取器。位序 MSB-first；所有读取越界时返回 null
/// 且不推进 <see cref="Position"/>（对应 Rust Option::None）。
/// </summary>
public sealed class TchBitReader
{
    private readonly byte[] _data;

    /// <summary>当前位偏移（非字节偏移）。</summary>
    public long Position { get; set; }

    public TchBitReader(byte[] data, long position = 0)
    {
        _data = data ?? throw new ArgumentNullException(nameof(data));
        Position = position;
    }

    /// <summary>数据总位数。</summary>
    public long LengthBits => (long)_data.Length * 8L;

    /// <summary>
    /// Rust peek_bits：从 <paramref name="pos"/> 起读 <paramref name="count"/> 位（MSB-first）。
    /// 越界或 count>64 返回 null；count=0 返回 0。
    /// </summary>
    private static ulong? PeekBits(byte[] data, long pos, int count)
    {
        if (pos < 0 || count < 0 || count > 64 || pos + count > (long)data.Length * 8L)
        {
            return null;
        }
        if (count == 0)
        {
            return 0UL;
        }
        long bytePos = pos >> 3;
        int shift = (int)(pos & 7);
        int nbytes = (shift + count + 7) / 8; // Rust (shift + count).div_ceil(8)
        UInt128 acc = 0; // Rust u128：nbytes ≤ 9（72 bit），须超 64 位累加
        for (int idx = 0; idx < nbytes; idx++)
        {
            long bi = bytePos + idx;
            // Rust data.get(...).copied().unwrap_or(0)：防御式取字节，越界补 0
            byte b = bi >= 0 && bi < data.Length ? data[bi] : (byte)0;
            acc = (acc << 8) | b;
        }
        int right = nbytes * 8 - shift - count;
        ulong mask = count == 64 ? ulong.MaxValue : (1UL << count) - 1UL;
        return (ulong)((acc >> right) & mask);
    }

    /// <summary>读 count 位（MSB-first）并推进；越界返回 null 且不推进。count=0 → 0。</summary>
    public ulong? ReadBits(int count)
    {
        ulong? value = PeekBits(_data, Position, count);
        if (value is null)
        {
            return null;
        }
        Position += count;
        return value;
    }

    /// <summary>读 1 位为布尔。</summary>
    public bool? ReadBit()
    {
        ulong? value = ReadBits(1);
        return value is null ? null : value.Value != 0;
    }

    /// <summary>DWG BitShort：2 位选择子，00→u16le，01→8 位，10→0，11→哨兵 256。</summary>
    public long? ReadBitShort()
    {
        ulong? selector = ReadBits(2);
        if (selector is null)
        {
            return null;
        }
        switch (selector.Value)
        {
            case 0:
                ushort? word = ReadU16Le();
                return word is null ? null : (long)word.Value;
            case 1:
                ulong? byteValue = ReadBits(8);
                return byteValue is null ? null : (long)byteValue.Value;
            case 2:
                return 0L;
            default:
                return 256L;
        }
    }

    /// <summary>按两个 8 位字段读小端 unsigned short（低字节在前）。</summary>
    public ushort? ReadU16Le()
    {
        ulong? lo = ReadBits(8);
        if (lo is null)
        {
            return null;
        }
        ulong? hi = ReadBits(8);
        if (hi is null)
        {
            return null;
        }
        return (ushort)(lo.Value | (hi.Value << 8));
    }

    /// <summary>读 8 个 8 位字段为 IEEE-754 小端 double（位型同 f64::from_le_bytes）。</summary>
    public double? ReadRawDouble()
    {
        long bits = 0;
        for (int i = 0; i < 8; i++)
        {
            ulong? b = ReadBits(8);
            if (b is null)
            {
                return null;
            }
            bits |= (long)b.Value << (8 * i);
        }
        return BitConverter.Int64BitsToDouble(bits);
    }

    /// <summary>DWG BitDouble：选择子 0→原始 double，1→1.0，其余→0.0。</summary>
    public double? ReadBitDouble()
    {
        ulong? selector = ReadBits(2);
        if (selector is null)
        {
            return null;
        }
        switch (selector.Value)
        {
            case 0:
                return ReadRawDouble();
            case 1:
                return 1.0;
            default:
                return 0.0;
        }
    }

    /// <summary>
    /// 严格 DWG BitDouble：返回 (值, 选择子)，0=原始小端 double，1=压缩 1.0，2=压缩 0.0；
    /// 未定义选择子 3 返回 null 而不是读作 0.0（错位窗口落上 11 应失败而非解出幻影零值）。
    /// </summary>
    public (double Value, byte Selector)? ReadBitDoubleStrict()
    {
        ulong? selector = ReadBits(2);
        if (selector is null)
        {
            return null;
        }
        switch (selector.Value)
        {
            case 0:
                double? raw = ReadRawDouble();
                return raw is null ? null : (raw.Value, (byte)0);
            case 1:
                return (1.0, (byte)1);
            case 2:
                return (0.0, (byte)2);
            default:
                return null;
        }
    }

    /// <summary>
    /// DWG BitLong：选择子 0→32 位小端有符号整数（4 个 8 位字段，低字节在前），
    /// 1→1 个无符号字节，2→0，未定义选择子 3 返回 null。
    /// </summary>
    public long? ReadBitLong()
    {
        ulong? selector = ReadBits(2);
        if (selector is null)
        {
            return null;
        }
        switch (selector.Value)
        {
            case 0:
                uint value = 0;
                for (int shift = 0; shift <= 24; shift += 8)
                {
                    ulong? b = ReadBits(8);
                    if (b is null)
                    {
                        return null;
                    }
                    value |= (uint)b.Value << shift;
                }
                return (long)(int)value; // Rust value as i32 as i64：u32→i32 回绕后符号扩展
            case 1:
                ulong? byteValue = ReadBits(8);
                return byteValue is null ? null : (long)byteValue.Value;
            case 2:
                return 0L;
            default:
                return null;
        }
    }

    /// <summary>
    /// 读天正流中的 DWG 变宽 UTF-16LE 字符串：BitShort 长度；len≤0 或 >4096 → 空串
    /// （Some("")，不是 null）；底层位读越界 → null。未配对代理项按 U+FFFD 有损替换
    /// （Rust String::from_utf16_lossy 语义）。
    /// </summary>
    public string? ReadUtf16String()
    {
        long? len = ReadBitShort();
        if (len is null)
        {
            return null;
        }
        if (len.Value <= 0 || len.Value > 4096)
        {
            return string.Empty;
        }
        var units = new ushort[len.Value];
        for (int i = 0; i < units.Length; i++)
        {
            ulong? lo = ReadBits(8);
            if (lo is null)
            {
                return null;
            }
            ulong? hi = ReadBits(8);
            if (hi is null)
            {
                return null;
            }
            units[i] = (ushort)(lo.Value | (hi.Value << 8));
        }
        return FromUtf16Lossy(units);
    }

    /// <summary>Rust String::from_utf16_lossy：未配对代理项逐个替换为 U+FFFD。</summary>
    private static string FromUtf16Lossy(ushort[] units)
    {
        var chars = new List<char>(units.Length);
        for (int i = 0; i < units.Length; i++)
        {
            char c = (char)units[i];
            if (char.IsHighSurrogate(c) && i + 1 < units.Length && char.IsLowSurrogate((char)units[i + 1]))
            {
                chars.Add(c);
                chars.Add((char)units[i + 1]);
                i++;
            }
            else
            {
                chars.Add(char.IsSurrogate(c) ? '�' : c);
            }
        }
        return new string(chars.ToArray());
    }
}
