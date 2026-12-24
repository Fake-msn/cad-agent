// TchDimension2 移植验证
// 移植自 maiyulao-cad v11.7.0（MIT）rust/cadpeek_rs/src/domains/tarch_binary.rs @ e0c34b0
// Copyright (c) 2026 Maiyulao CAD (卖鱼佬看图王) Contributors（MIT，见 THIRD-PARTY-NOTICES.md）
//
// 移植目的：钉死 TCH_DIMENSION2 量测串的内联布局（bit 153/300/366/434/576）与
// 2007+ 尾部流结构窗解码（test_extract_dimension2_run_inline_*、test_dimension2_stream_exact_decode）。

using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchDimension2Tests
{
    private static byte[] WriteDimension2Payload(double x, double y, double direction, IReadOnlyList<double> segments)
    {
        // Rust tests::write_dimension2_payload：pad 153 → dimline 偏移 → pad 300 → 锚点
        // X/Y → pad 434 → 方向 → pad 576 → 逐段原始 BitDouble → 压缩零终止（run 界）。
        var w = new TchTestBitWriter();
        w.PadTo(153);
        w.BitDoubleRaw(-2081.5);
        w.PadTo(300);
        w.BitDoubleRaw(x);
        w.PadTo(366);
        w.BitDoubleRaw(y);
        w.PadTo(434);
        w.BitDoubleRaw(direction);
        w.PadTo(576);
        foreach (double seg in segments)
        {
            w.BitDoubleRaw(seg);
        }
        w.BitDoubleZero(); // 压缩终止：run 后字段压缩，run 结束于首个两位值
        w.BitDoubleZero();
        return w.ToArray();
    }

    [Fact]
    public void Dimension2Inline_ValidatedLayout()
    {
        // Rust test_extract_dimension2_run_inline_validated_layout：镜像对象对算术
        // 验证过的锚点/方向指派。
        byte[] payload = WriteDimension2Payload(3429112.10, 175455.24, Math.PI / 2, new[] { 1350.0, 2900.0, 1189.74 });
        TchDimension2Run? run = TchDimension2.ExtractRunInline(payload);
        Assert.NotNull(run);
        Assert.Equal(new[] { 3429112.10, 175455.24 }, run!.Anchor);
        Assert.True(Math.Abs(run.Direction - (Math.PI / 2)) < 1e-9);
        Assert.Equal(-2081.5, run.DimlineOffset);
        Assert.Equal(new[] { 1350.0, 2900.0, 1189.74 }, run.Segments);
    }

    [Fact]
    public void Dimension2Inline_RejectsEmptyAndNoise()
    {
        // Rust test_extract_dimension2_run_inline_rejects_empty_and_truncated。
        Assert.Null(TchDimension2.ExtractRunInline(Array.Empty<byte>()));
        Assert.Null(TchDimension2.ExtractRunInline(new byte[40]));
        // 有锚点无量测段：不是量测串。
        Assert.Null(TchDimension2.ExtractRunInline(WriteDimension2Payload(3429112.10, 175455.24, 0.0, Array.Empty<double>())));
        // 噪声字节不得解出量测串。
        var noise = new byte[200];
        for (int i = 0; i < 200; i++)
        {
            noise[i] = (byte)((i * 37 + 11) & 0xff); // Rust wrapping_mul(37).wrapping_add(11)
        }
        Assert.Null(TchDimension2.ExtractRunInline(noise));
    }

    [Fact]
    public void Dimension2Stream_Exact_Decode()
    {
        // Rust test_dimension2_stream_exact_decode（Dim2StreamSpec::default）：前缀 255bit +
        // 对象比例 50.0 + 32bit 固定后缀 + [x,y,z=0,dir,F5,BitLong n,n×段] + 12bit 尾 +
        // UTF-16 尾部流 + u16le 位长 + 哨兵。
        var w = new TchTestBitWriter();
        w.PadTo(255);
        w.BitDouble(50.0); // 对象比例（原始，非 0/1）
        w.Bits(0x8024_1501, 32); // DIMENSION2_SCALE_SUFFIX_LONG
        long anchorBit = w.BitPosition;
        w.BitDouble(123456.75);
        w.BitDouble(98765.25);
        w.BitDouble(0.0); // z：压缩零
        w.BitDouble(Math.PI / 2);
        w.BitDouble(7.5);
        w.BitLong8(3);
        w.BitDouble(1200.0);
        w.BitDouble(2400.0);
        w.BitDouble(3600.0);
        long endBit = w.BitPosition;
        for (int i = 0; i < 12; i++)
        {
            w.Bit(false); // trailer
        }
        long streamStartBit = w.BitPosition;
        foreach (string s in new[]
        {
            "TDBXDATAMAP_BLOCK_BEGIN_", "T20d3", "TDBXDATAMAP_BLOCK_END_", "{00000000-0000-0000-0000-000000000000}",
        })
        {
            w.Utf16Str(s);
        }
        long streamEndBit = w.BitPosition;
        w.U16Le((ushort)(streamEndBit - streamStartBit));
        w.Bit(true); // 哨兵
        byte[] data = w.ToArray();

        Assert.Equal(255 + 66 + 32, anchorBit);
        // 建流器写的流即生产定位器找到的流。
        Assert.Equal(streamStartBit, TchStringStreamReader.ReadStringStream(data)!.StartBit);

        (TchDimension2StreamRun? run, Dimension2StreamFailure? failure) = TchDimension2.ExtractRunStream(data, streamStartBit);
        Assert.Null(failure);
        Assert.NotNull(run);
        Assert.Equal(anchorBit, run!.AnchorBit);
        Assert.Equal(endBit, run.EndBit);
        Assert.Equal(new[] { 123456.75, 98765.25 }, run.Anchor);
        Assert.Equal(Math.PI / 2, run.Direction);
        Assert.Equal(7.5, run.DimlineOffsetPaper);
        Assert.Equal(new[] { 1200.0, 2400.0, 3600.0 }, run.Segments);
        Assert.Equal(50.0, run.ObjectScale);
        Assert.Equal(Dimension2ScaleSource.Raw, run.ObjectScaleSource);
    }

    /// <summary>
    /// 流代合成负载（镜像 Rust tests::write_dimension2_stream_payload / Dim2StreamSpec）：
    /// prefix 255 bit（fill 可选）+ 对象比例 50.0 + 32bit 固定后缀 + [x,y,z=0,dir,F5,
    /// BitLong n,n×段] + 12bit 尾 + UTF-16 尾部流 + u16le 位长 + 哨兵。
    /// </summary>
    private static byte[] WriteDimension2StreamPayload(IReadOnlyList<double> segments,
        bool prefixFill, long countOverride = -1)
    {
        var w = new TchTestBitWriter();
        for (int i = 0; i < 255; i++)
        {
            w.Bit(prefixFill);
        }
        w.BitDouble(50.0); // 对象比例（原始）
        w.Bits(0x8024_1501, 32); // DIMENSION2_SCALE_SUFFIX_LONG
        w.BitDouble(123456.75);
        w.BitDouble(98765.25);
        w.BitDouble(0.0); // z：压缩零
        w.BitDouble(Math.PI / 2);
        w.BitDouble(7.5);
        w.BitLong8((byte)(countOverride >= 0 ? countOverride : segments.Count));
        foreach (double seg in segments)
        {
            w.BitDouble(seg);
        }
        for (int i = 0; i < 12; i++)
        {
            w.Bit(false); // trailer
        }
        long streamStartBit = w.BitPosition;
        foreach (string s in new[]
        {
            "TDBXDATAMAP_BLOCK_BEGIN_", "T20d3", "TDBXDATAMAP_BLOCK_END_", "{00000000-0000-0000-0000-000000000000}",
        })
        {
            w.Utf16Str(s);
        }
        w.U16Le((ushort)(w.BitPosition - streamStartBit));
        w.Bit(true); // 哨兵
        return w.ToArray();
    }

    [Theory]
    [InlineData(new[] { 3e8 }, false)]
    [InlineData(new[] { 3e8 }, true)]
    [InlineData(new[] { 1200.0, 3e8, 3600.0 }, false)]
    [InlineData(new[] { 1200.0, 3e8, 3600.0 }, true)]
    public void Dimension2Stream_SegmentValueCeiling_Rejected(double[] segments, bool prefixFill)
    {
        // Rust test_dimension2_stream_segment_max_rejected 逐字语义：raw 段长须 < 2e8
        // （DIMENSION2_SEGMENT_MAX，段门），3e8 越顶 → 结构谓词不成立、无回退读法。
        // 两形状（单段越顶 / 中段越顶）× prefix_fill 双相皆 NotFound。
        byte[] data = WriteDimension2StreamPayload(segments, prefixFill);
        long streamStartBit = TchStringStreamReader.ReadStringStream(data)!.StartBit;

        (TchDimension2StreamRun? run, Dimension2StreamFailure? failure) =
            TchDimension2.ExtractRunStream(data, streamStartBit);
        Assert.Null(run);
        Assert.Equal(Dimension2StreamFailure.NotFound, failure);
    }

    [Fact]
    public void Dimension2Stream_SegmentCountBoundary_64In_65Out()
    {
        // 计数门 1..=DIMENSION2_MAX_SEGMENTS(64) 边界分区：恰 64 段解出全长串；
        // 65 段计数越界 → 无回退读法 NotFound。
        double[] segs64 = Enumerable.Range(1, 64).Select(i => 1200.0 * i).ToArray();
        byte[] data = WriteDimension2StreamPayload(segs64, prefixFill: false);
        long streamStartBit = TchStringStreamReader.ReadStringStream(data)!.StartBit;
        (TchDimension2StreamRun? run, Dimension2StreamFailure? failure) =
            TchDimension2.ExtractRunStream(data, streamStartBit);
        Assert.Null(failure);
        Assert.NotNull(run);
        Assert.Equal(segs64, run!.Segments);

        double[] segs65 = Enumerable.Range(1, 65).Select(i => 1200.0 * i).ToArray();
        data = WriteDimension2StreamPayload(segs65, prefixFill: false);
        streamStartBit = TchStringStreamReader.ReadStringStream(data)!.StartBit;
        (run, failure) = TchDimension2.ExtractRunStream(data, streamStartBit);
        Assert.Null(run);
        Assert.Equal(Dimension2StreamFailure.NotFound, failure);
    }
}
