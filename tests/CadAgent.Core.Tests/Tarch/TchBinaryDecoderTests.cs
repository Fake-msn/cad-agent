// TchBinaryDecoder 移植验证
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch_binary.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
//
// 移植目的：钉死两代判别（退化流检测、TDBXDATAMAP 证据门、内联否决规则、scan_end 路由）
// 与原始 BitDouble 小端往返（test_compressed_bitdouble_raw_roundtrip_le、
// test_trailing_stream_generation_unaffected_by_byte_scan、test_byte_scan_without_model_vocabulary_stays_inert、
// test_ac1018_inline_byte_strings_decode_properties、test_trailing_stream_generation_flag）。

using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchBinaryDecoderTests
{
    [Fact]
    public void CompressedBitDouble_RawRoundtripLE()
    {
        // Rust test_compressed_bitdouble_raw_roundtrip_le：位流里的原始 double 是小端
        // 字节序——曾因字节序混淆而盲扫失明的回归钉。
        var w = new TchTestBitWriter();
        w.Bits(0b00, 2); // raw 选择子
        w.RawDouble(93233.542);
        byte[] payload = w.ToArray();

        double? v = new TchBitReader(payload).ReadBitDouble();
        Assert.NotNull(v);
        Assert.True(Math.Abs(v.Value - 93233.542) < 1e-6);
    }

    [Fact]
    public void Decode_TrailingStreamGeneration()
    {
        // Rust test_trailing_stream_generation_unaffected_by_byte_scan：真实尾部流不得
        // 被字节扫描替换。
        var w = new TchTestBitWriter();
        w.PadTo(40); // 40 个几何占位 0 bit
        long streamStart = w.BitPosition;
        w.Utf16Str("PIPE_SYSTEM_NAME");
        w.Utf16Str("消防");
        long streamEnd = w.BitPosition;
        w.U16Le((ushort)(streamEnd - streamStart));
        w.Bit(true); // 哨兵

        TchBinaryPayload decoded = TchBinaryDecoder.DecodeBinaryPayload(w.ToArray());
        Assert.False(decoded.InlineGeneration);
        Assert.Equal("消防", decoded.Properties["PIPE_SYSTEM_NAME"]);
    }

    [Fact]
    public void Decode_InlineGeneration_And_EvidenceGate()
    {
        // Rust test_byte_scan_without_model_vocabulary_stays_inert：不带对象模型词表
        // （无 datamap 标记、无大写蛇形属性名）的字节串不得把负载翻成内联代。
        var w = new TchTestBitWriter();
        w.InlineStr(Encoding.ASCII.GetBytes("hello world"));
        w.InlineStr(new byte[] { 0xc5, 0xe7, 0xc1, 0xdc }); // 喷淋 in GBK
        TchBinaryPayload decoded = TchBinaryDecoder.DecodeBinaryPayload(w.ToArray());
        Assert.False(decoded.InlineGeneration);
    }

    [Fact]
    public void Decode_InlineProperties()
    {
        // Rust test_ac1018_inline_byte_strings_decode_properties：属性名 + GBK 值 +
        // datamap 标记 —— 内联代的精确邻接形状。
        var w = new TchTestBitWriter();
        w.InlineStr(Encoding.ASCII.GetBytes("PIPE_SYSTEM_NAME"));
        w.InlineStr(new byte[] { 0xce, 0xdb, 0xcb, 0xae }); // 污水 in GBK
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        TchBinaryPayload decoded = TchBinaryDecoder.DecodeBinaryPayload(w.ToArray());
        Assert.True(decoded.InlineGeneration);
        Assert.Equal("污水", decoded.Properties["PIPE_SYSTEM_NAME"]);
    }

    [Fact]
    public void Decode_TrailingStreamGenerationFlag()
    {
        // Rust test_trailing_stream_generation_flag 四例：带 TDBXDATAMAP 的真实尾部流 →
        // 真；无标记的非退化流 → 假；全空伪流 → 假；AC1018 内联 → 假（且内联真）。

        // ① TDBXDATAMAP 携带尾部流。
        var w = new TchTestBitWriter();
        w.PadTo(40);
        long start = w.BitPosition;
        w.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        w.U16Le((ushort)(w.BitPosition - start));
        w.Bit(true);
        TchBinaryPayload decoded = TchBinaryDecoder.DecodeBinaryPayload(w.ToArray());
        Assert.True(decoded.TrailingStreamGeneration);
        Assert.False(decoded.InlineGeneration);

        // ② 非退化流但无标记。
        w = new TchTestBitWriter();
        w.PadTo(40);
        start = w.BitPosition;
        w.Utf16Str("PIPE_SYSTEM_NAME");
        w.Utf16Str("消防");
        w.U16Le((ushort)(w.BitPosition - start));
        w.Bit(true);
        decoded = TchBinaryDecoder.DecodeBinaryPayload(w.ToArray());
        Assert.NotNull(decoded.Stream);
        Assert.False(decoded.TrailingStreamGeneration);

        // ③ 全空伪流（BitShort8 零长 ×3）。
        w = new TchTestBitWriter();
        w.PadTo(40);
        start = w.BitPosition;
        for (int i = 0; i < 3; i++)
        {
            w.BitShort8(0);
        }
        w.U16Le((ushort)(w.BitPosition - start));
        w.Bit(true);
        decoded = TchBinaryDecoder.DecodeBinaryPayload(w.ToArray());
        Assert.False(decoded.TrailingStreamGeneration);

        // ④ AC1018 内联字节串负载。
        w = new TchTestBitWriter();
        w.InlineStr(Encoding.ASCII.GetBytes("PIPE_SYSTEM_NAME"));
        w.InlineStr(new byte[] { 0xce, 0xdb, 0xcb, 0xae });
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        decoded = TchBinaryDecoder.DecodeBinaryPayload(w.ToArray());
        Assert.True(decoded.InlineGeneration);
        Assert.False(decoded.TrailingStreamGeneration);
    }
}
