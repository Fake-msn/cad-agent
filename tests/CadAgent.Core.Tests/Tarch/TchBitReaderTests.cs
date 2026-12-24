// TchBitReader 移植验证
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch_binary.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
// 对应 Rust tests::test_bitreader_msb_order_and_bitshort。
//
// 移植目的：钉死位序（MSB-first）与 BitShort 选择子表（00→u16le / 01→8bit / 10→0 / 11→256）。

using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchBitReaderTests
{
    [Fact]
    public void ReadBits_IsMsbFirst()
    {
        var reader = new TchBitReader(new byte[] { 0b1010_0110, 0b0100_0000 });
        Assert.Equal(0b101UL, reader.ReadBits(3));
        Assert.Equal(0b00110UL, reader.ReadBits(5));

        // 选择子 01 表示随后 8 位即短值：0b0100_0001 0b1100_0000 → 7。
        var reader2 = new TchBitReader(new byte[] { 0b0100_0001, 0b1100_0000 });
        Assert.Equal(7L, reader2.ReadBitShort());
    }

    [Fact]
    public void ReadBitShort_LittleEndianSelector()
    {
        // 选择子 00 是小端 short；位流字节仍 MSB-first 消费，0x2C 后跟 0x01 解出 300。
        var writer = new TchTestBitWriter();
        writer.Bit(false);
        writer.Bit(false);
        writer.Bits(0x2C, 8);
        writer.Bits(0x01, 8);
        var reader = new TchBitReader(writer.ToArray());
        Assert.Equal(300L, reader.ReadBitShort());
    }

    [Fact]
    public void ReadBitShort_CompressedSelectors_10Zero_11Sentinel()
    {
        // 选择子表压缩分支边界：10 → 精确 0（2 位即止）、11 → 哨兵 256。
        var writer = new TchTestBitWriter();
        writer.Bits(0b10, 2);
        writer.Bits(0b11, 2);
        var reader = new TchBitReader(writer.ToArray());
        Assert.Equal(0L, reader.ReadBitShort());
        Assert.Equal(256L, reader.ReadBitShort());
    }
}
