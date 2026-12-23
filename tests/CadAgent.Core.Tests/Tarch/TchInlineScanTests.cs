// TchInlineScan 移植验证
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch_binary.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
//
// 移植目的：钉死 AC1018 内联字节串扫描（BitShort 字符数 + 逐字节）的候选过滤、
// 「更长者胜」占用位集重叠消解与 GBK/属性名恢复（scan_byte_string_hits / scan_byte_strings）。

using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchInlineScanTests
{
    private static byte[] Ac1018SamplePayload()
    {
        var writer = new TchTestBitWriter();
        writer.InlineStr(Encoding.ASCII.GetBytes("PIPE_SYSTEM_NAME"));
        writer.InlineStr(new byte[] { 0xce, 0xdb, 0xcb, 0xae }); // 污水 in GBK
        writer.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        return writer.ToArray();
    }

    [Fact]
    public void InlineScan_Decodes_Properties_And_Gbk()
    {
        // Rust test_ac1018_inline_byte_strings_decode_properties（扫描断言部分）。
        byte[] payload = Ac1018SamplePayload();
        var entries = TchInlineScan.ScanByteStrings(payload);
        Assert.Contains(entries, e => e.Text == "PIPE_SYSTEM_NAME");
        Assert.Contains(entries, e => e.Text == "污水");

        // 更长者胜：真实属性名保留完整位窗 [0, 146)（10bit 长度前缀 + 17×8bit 含 null）。
        var name = entries.Single(e => e.Text == "PIPE_SYSTEM_NAME");
        Assert.Equal(0, name.StartBit);
        Assert.Equal(146, name.EndBit);
    }

    [Fact]
    public void InlineScan_Then_ParseProperties_Pairs_Gbk_Value()
    {
        // Rust 同测试的属性表断言：扫描条目直接进 ParseProperties 得 PIPE_SYSTEM_NAME→污水。
        byte[] payload = Ac1018SamplePayload();
        var props = TchTextCodec.ParseProperties(TchInlineScan.ScanByteStrings(payload));
        Assert.Single(props);
        Assert.Equal("污水", props["PIPE_SYSTEM_NAME"]);
    }

    [Fact]
    public void InlineScan_LengthBoundary_64In_65Out()
    {
        // MAX_INLINE_STRING_LEN=64（含结尾 null）边界分区：63 字符 + null（长度前缀 64）
        // 恰上界收；64 字符 + null（长度前缀 65）刚越界拒（len > 上界 → 候选不成立）。
        var w = new TchTestBitWriter();
        w.InlineStr(Encoding.ASCII.GetBytes(new string('A', 63)));
        w.InlineStr(Encoding.ASCII.GetBytes(new string('B', 64)));
        byte[] payload = w.ToArray();

        var entries = TchInlineScan.ScanByteStrings(payload);
        Assert.Contains(entries, e => e.Text == new string('A', 63));
        Assert.DoesNotContain(entries, e => e.Text == new string('B', 64));
    }
}
