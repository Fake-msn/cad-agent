// 测试位写入器（TchTestBitWriter）
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch_binary.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
// 对应 Rust tests::BitWriter。
//
// 移植目的：为天正位流解码测试提供 MSB-first 合成负载写入助手（Bit/Bits/BitShort8/
// InlineStr/Utf16Str/U16Le/BitDoubleRaw/RawDouble/BitDoubleZero/BitDouble/BitLong8/
// BitLongZero，外加 PadTo(bit) 供按位对齐布点）。

namespace CadAgent.Core.Tests.Tarch;

/// <summary>MSB-first 位写入器（仅测试用），镜像 Rust tests::BitWriter。</summary>
public sealed class TchTestBitWriter
{
    private readonly List<byte> _bytes = new();

    /// <summary>当前位偏移（镜像 Rust <c>BitWriter::bit</c> 字段）。</summary>
    public long BitPosition { get; private set; }

    /// <summary>写出的字节（末字节未用位补 0）。镜像 Rust <c>bytes.clone()</c>。</summary>
    public byte[] ToArray() => _bytes.ToArray();

    /// <summary>写 1 bit（MSB-first，字节内高位在前）。</summary>
    public void Bit(bool value)
    {
        if (BitPosition % 8 == 0)
        {
            _bytes.Add(0);
        }
        if (value)
        {
            _bytes[^1] |= (byte)(0x80 >> (int)(BitPosition % 8));
        }
        BitPosition += 1;
    }

    /// <summary>写 count 位字段，value 的最高位先写（MSB-first）。</summary>
    public void Bits(ulong value, int count)
    {
        for (int shift = count - 1; shift >= 0; shift--)
        {
            Bit(((value >> shift) & 1) != 0);
        }
    }

    /// <summary>BitShort 的选择子-01 八位形式（值域 1..=255）。</summary>
    public void BitShort8(long v)
    {
        Bits(0b01, 2);
        Bits((ulong)v, 8);
    }

    /// <summary>AC1018 内联字节串：BitShort 长度（含结尾 null）+ 逐字节 8 位。</summary>
    public void InlineStr(byte[] bytes)
    {
        BitShort8(bytes.Length + 1);
        foreach (byte b in bytes)
        {
            Bits(b, 8);
        }
        Bits(0, 8);
    }

    /// <summary>2007+ 尾部流 UTF-16LE 串：BitShort 长度 + 每单元低字节在前、逐字节 8 位。</summary>
    public void Utf16Str(string s)
    {
        BitShort8(s.Length);
        foreach (char c in s)
        {
            ushort u = c;
            Bits((ulong)(u & 0xff), 8);
            Bits((ulong)(u >> 8), 8);
        }
    }

    /// <summary>小端 u16（低字节在前，逐字节 8 位）。</summary>
    public void U16Le(ushort v)
    {
        Bits((ulong)(v & 0xff), 8);
        Bits((ulong)(v >> 8), 8);
    }

    /// <summary>BitDouble 的选择子-00 原始形式。</summary>
    public void BitDoubleRaw(double v)
    {
        Bits(0b00, 2);
        RawDouble(v);
    }

    /// <summary>定宽小端 double（无压缩选择子）。位型与 f64::to_le_bytes 一致。</summary>
    public void RawDouble(double v)
    {
        long bits = BitConverter.DoubleToInt64Bits(v);
        for (int i = 0; i < 8; i++)
        {
            Bits((ulong)((bits >> (8 * i)) & 0xff), 8);
        }
    }

    /// <summary>BitDouble 精确零：选择子 10，仅 2 位，无后续。</summary>
    public void BitDoubleZero()
    {
        Bits(0b10, 2);
    }

    /// <summary>规范 BitDouble：1.0→选择子 01，0.0→10，否则 00+原始（Rust tests 布点助手）。</summary>
    public void BitDouble(double v)
    {
        if (v == 1.0)
        {
            Bits(0b01, 2);
        }
        else if (v == 0.0)
        {
            Bits(0b10, 2);
        }
        else
        {
            BitDoubleRaw(v);
        }
    }

    /// <summary>BitLong 的选择子-01 八位形式（Rust tests bit_long8）。</summary>
    public void BitLong8(byte n)
    {
        Bits(0b01, 2);
        Bits(n, 8);
    }

    /// <summary>BitLong 精确零：选择子 10（Rust tests bit_long_zero）。</summary>
    public void BitLongZero()
    {
        Bits(0b10, 2);
    }

    /// <summary>BitLong 选择子-00 三十二位形式（小端四字节，低字节在前）。</summary>
    public void BitLong32(int value)
    {
        Bits(0b00, 2);
        uint u = unchecked((uint)value);
        for (int shift = 0; shift <= 24; shift += 8)
        {
            Bits((u >> shift) & 0xff, 8);
        }
    }

    /// <summary>补 0 bit 至第 bit 位（供后续任务按位对齐布点）。</summary>
    public void PadTo(long bit)
    {
        while (BitPosition < bit)
        {
            Bit(false);
        }
    }
}
