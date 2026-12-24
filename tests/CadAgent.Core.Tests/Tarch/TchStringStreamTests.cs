// TchStringStream 移植验证
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch_binary.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
// 对应 Rust tests（尾部 UTF-16 流构造）。
//
// 移植目的：钉死尾部字符串流的「40 个前导 0 bit + 两条 UTF-16LE 条目 + u16le 位长哨兵 +
// 流存在标志位」定位与条目解码（find_string_stream / read_string_stream）。

using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchStringStreamTests
{
    [Fact]
    public void FindStringStream_LocatesTrailingUtf16Stream()
    {
        var writer = new TchTestBitWriter();
        writer.PadTo(40); // 40 个 0 bit（前置负载位）
        long streamStart = writer.BitPosition;
        writer.Utf16Str("PIPE_SYSTEM_NAME");
        writer.Utf16Str("消防");
        long streamEnd = writer.BitPosition;
        writer.U16Le((ushort)(streamEnd - streamStart)); // 流位长哨兵
        writer.Bit(true); // 流存在标志位
        byte[] data = writer.ToArray();

        var found = TchStringStreamReader.FindStringStream(data, data.Length * 8L);
        Assert.NotNull(found);
        Assert.Equal((streamStart, streamEnd), found!.Value);
        Assert.Equal((40L, 348L), found.Value);

        var stream = TchStringStreamReader.ReadStringStream(data);
        Assert.NotNull(stream);
        Assert.Equal(streamStart, stream!.StartBit);
        Assert.Equal(streamEnd, stream.EndBit);
        Assert.Equal(new[] { "PIPE_SYSTEM_NAME", "消防" }, stream.Entries.Select(e => e.Text).ToArray());
    }
}
