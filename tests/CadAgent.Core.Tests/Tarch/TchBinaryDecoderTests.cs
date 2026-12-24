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

    /// <summary>
    /// 合成「三元组与串候选共享位窗」的内联代负载（spec §3 值域不变量 2 的布点件）：
    /// 真三元组在 bit 0（X/Y raw BitDouble + 压缩零 Z，字段窗 [0,134)）；X 的小端字节
    /// [0]=0、[1]=串长即共享长度前缀（选择子 00 即 X 的 raw 选择子），[2..2+len) 是串
    /// 内容——串候选位窗 [0, 18+8·len) 与三元组窗必然重叠。其后 0x7F 填充（任意位移读
    /// 出的长度前缀皆越界，填充内不产生命中）+ 证据门 TDBXDATAMAP 条目 + 全空伪流
    /// （定位器先见伪流 → 流判退化 → 走内联代路径）。X/Y 位型经误读扫描核证：除布点串外
    /// 无第二个 ≥40 bit 命中与三元组窗重叠。
    /// </summary>
    private static byte[] OverlapPayload(double x, double y, int padBits)
    {
        var w = new TchTestBitWriter();
        w.BitDoubleRaw(x);
        w.BitDoubleRaw(y);
        w.BitDoubleZero();
        for (int i = 0; i < padBits; i++)
        {
            w.Bit(false);
        }
        for (int i = 0; i < 600; i++)
        {
            w.Bits(0x7F, 8);
        }
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        w.BitShort8(0);
        w.BitShort8(0);
        w.BitShort8(0);
        w.U16Le(30);
        w.Bit(true);
        return w.ToArray();
    }

    [Fact]
    public void InlineOverlap_LongStringHit_VetoesTriple()
    {
        // spec §3 不变量 2：内联代下 ≥5 字节长字符串位段与三元组重叠 → 弃三元组。
        // X 小端字节 [00 05 45 44 43 42 41 40]：共享候选 len=5、串 "EDCBA"，位窗
        // [0,58) 跨 58 bit ≥ MinVetoStringSpanBits(40)，与三元组窗 [0,134) 重叠 → 三元组弃。
        double x = BitConverter.Int64BitsToDouble(0x4041_4243_4445_0500L); // 小端 00 05 45 44 43 42 41 40
        double y = BitConverter.Int64BitsToDouble(unchecked((long)0xC18C_C255_3770_5D98UL));
        TchBinaryPayload decoded = TchBinaryDecoder.DecodeBinaryPayload(OverlapPayload(x, y, padBits: 7));

        Assert.True(decoded.InlineGeneration);
        // 长串候选以「更长者胜」保留为条目（证据在场），并完成否决。
        Assert.Contains(decoded.Stream!.Entries, e => e.StartBit == 0 && e.Text == "EDCBA");
        Assert.DoesNotContain(decoded.PointTriples, t => t.StartBit == 0);
    }

    [Fact]
    public void InlineOverlap_ShortNoiseHit_KeepsTriple()
    {
        // spec §3 不变量 2：短噪声不否决真位置——<5 字节（位窗 34 bit < 40）的串候选
        // 输掉平手（压缩三元组形状是更严格的证据），真三元组必须保留。
        // X 小端字节 [00 02 45 44 18 0B 06 40]：共享候选 len=2、串 "ED"，位窗 [0,34)。
        double x = BitConverter.Int64BitsToDouble(0x4006_0B18_4445_0200L); // 小端 00 02 45 44 18 0B 06 40
        double y = BitConverter.Int64BitsToDouble(unchecked((long)0xC18F_2F67_B757_1E77UL));
        TchBinaryPayload decoded = TchBinaryDecoder.DecodeBinaryPayload(OverlapPayload(x, y, padBits: 0));

        Assert.True(decoded.InlineGeneration);
        Assert.Contains(decoded.Stream!.Entries, e => e.StartBit == 0 && e.Text == "ED");
        TchPointTriple triple = Assert.Single(decoded.PointTriples, t => t.StartBit == 0);
        Assert.Equal(new[] { x, y, 0.0 }, triple.Values);
    }
}
