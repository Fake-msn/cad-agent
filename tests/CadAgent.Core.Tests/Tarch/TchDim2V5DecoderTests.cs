// TchDim2V5Decoder 单测：AC1018 旧格式 TCH_DIMENSION2 合成负载（ver<7 阶梯 + 内联 ASCII 串 + 明文数值）。
using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchDim2V5DecoderTests
{
    [Fact]
    public void Decode_Ver5_WithTextTable()
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);              // ver=5（无 XDataMap 块）
        w.BitDouble(200.0);        // d8
        w.BitDouble(0.0);          // d10
        w.Bits(0, 8);              // tbf
        w.BitLongZero();           // TEntityFields count = 0
        w.Bits(1, 8);              // ver2 = 1（< 2 明文路）
        w.BitDouble(55799.69);     // origin X
        w.BitDouble(111599.69);    // origin Y
        w.BitDouble(0.0);          // origin Z
        w.BitDouble(4.71238898038469); // d140 方向
        w.BitDouble(6.0);          // d148 偏移
        w.BitShort8(2);            // n = 2 段
        w.BitDouble(100.5);
        w.BitDouble(200.25);
        w.BitShort8(4);            // flags = 4（文本表）
        w.BitShort8(1);            // tn = 1
        w.BitShort8(2);            // key = 2
        w.InlineStr(Encoding.ASCII.GetBytes("650"));

        TchDim2V5Result? res = TchDim2V5Decoder.Decode(w.ToArray());

        Assert.NotNull(res);
        Assert.Equal(5, res!.Ver);
        Assert.Equal(1, res.Ver2);
        Assert.Equal((55799.69, 111599.69, 0.0), res.Origin);
        Assert.Equal(4.71238898038469, res.DirectionRad);
        Assert.Equal(6.0, res.DimlineOffset);
        Assert.Equal(new[] { 100.5, 200.25 }, res.Segments);
        Assert.Equal(4, res.Flags);
        Assert.Equal(new[] { (2, "650") }, res.TextEntries);
    }

    [Fact]
    public void Decode_Ver6_WithXDataMapAndPointTable()
    {
        var w = new TchTestBitWriter();
        w.Bits(6, 8);              // ver=6（ver>5 → XDataMap 块）
        w.BitDouble(100.0);        // d8
        w.BitDouble(0.0);          // d10
        w.Bits(0, 8);              // tbf
        w.BitLongZero();           // TEntityFields count = 0
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        w.Bits(1, 8);              // ver2 = 1
        w.BitDouble(-144189.76);   // origin X
        w.BitDouble(254368.55);    // origin Y
        w.BitDouble(0.0);          // origin Z
        w.BitDouble(6.283185307179586); // d140
        w.BitDouble(-2.3303061003470793); // d148
        w.BitShort8(1);            // n = 1
        w.BitDouble(1000.0);
        w.BitShort8(2);            // flags = 2（点表）
        w.BitShort8(1);            // pn = 1
        w.BitShort8(7);            // 点 key
        w.RawDouble(10.5);         // Point2d（主数据流 raw double ×2）
        w.RawDouble(20.5);

        TchDim2V5Result? res = TchDim2V5Decoder.Decode(w.ToArray());

        Assert.NotNull(res);
        Assert.Equal(6, res!.Ver);
        Assert.Equal((-144189.76, 254368.55, 0.0), res.Origin);
        Assert.Equal(6.283185307179586, res.DirectionRad);
        Assert.Equal(-2.3303061003470793, res.DimlineOffset);
        Assert.Equal(new[] { 1000.0 }, res.Segments);
        Assert.Equal(2, res.Flags);
        Assert.Empty(res.TextEntries);
    }

    private static TchTestBitWriter Header(int ver)
    {
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        if (ver > 1) w.BitDouble(10.0);
        if (ver > 2) w.BitDouble(0.0);
        if (ver > 3) w.Bits(0, 8);
        if (ver > 4) w.BitLongZero();
        return w;
    }

    private static void MinimalTail(TchTestBitWriter w)
    {
        w.Bits(1, 8);              // ver2 = 1
        w.BitDouble(1.0);          // origin X
        w.BitDouble(2.0);          // origin Y
        w.BitDouble(3.0);          // origin Z
        w.BitDouble(0.5);          // d140
        w.BitDouble(2.0);          // d148
        w.BitShort8(0);            // n = 0
        w.BitShort8(0);            // flags = 0
    }

    private static byte[] MinimalLadder(int ver)
    {
        var w = Header(ver);
        MinimalTail(w);
        return w.ToArray();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Decode_VerLadder_1To5_ParsesFields(int ver)
    {
        TchDim2V5Result? res = TchDim2V5Decoder.Decode(MinimalLadder(ver));

        Assert.NotNull(res);
        Assert.Equal(ver, res!.Ver);
        Assert.Equal((1.0, 2.0, 3.0), res.Origin);
        Assert.Equal(0.5, res.DirectionRad);
        Assert.Equal(2.0, res.DimlineOffset);
        Assert.Empty(res.Segments);
        Assert.Equal(0, res.Flags);
        Assert.Empty(res.TextEntries);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    public void Decode_VerOutOfRange_ReturnsNull(int ver)
    {
        Assert.Null(TchDim2V5Decoder.Decode(new byte[] { (byte)ver }));
        Assert.Null(TchDim2V5Decoder.Decode(MinimalLadder(ver)));
    }

    [Fact]
    public void Decode_Ver2Zero_Accepted()
    {
        var w = Header(5);
        w.Bits(0, 8); // ver2 = 0（< 2 明文路）
        w.BitDouble(1.0); w.BitDouble(2.0); w.BitDouble(3.0);
        w.BitDouble(0.5); w.BitDouble(2.0);
        w.BitShort8(0);
        w.BitShort8(0);

        TchDim2V5Result? res = TchDim2V5Decoder.Decode(w.ToArray());

        Assert.NotNull(res);
        Assert.Equal(0, res!.Ver2);
        Assert.Equal((1.0, 2.0, 3.0), res.Origin);
    }

    [Fact]
    public void Decode_Flags2And4_ParsesPointAndTextTables()
    {
        var w = Header(5);
        w.Bits(1, 8);
        w.BitDouble(1.0); w.BitDouble(2.0); w.BitDouble(3.0);
        w.BitDouble(0.5); w.BitDouble(2.0);
        w.BitShort8(1);
        w.BitDouble(100.0);
        w.BitShort8(6); // flags = 2|4
        w.BitShort8(1); // pn
        w.BitShort8(7); // point key
        w.RawDouble(10.5);
        w.RawDouble(20.5);
        w.BitShort8(1); // tn
        w.BitShort8(2); // text key
        w.InlineStr(Encoding.ASCII.GetBytes("650"));

        TchDim2V5Result? res = TchDim2V5Decoder.Decode(w.ToArray());

        Assert.NotNull(res);
        Assert.Equal(6, res!.Flags);
        Assert.Equal(new[] { 100.0 }, res.Segments);
        Assert.Equal(new[] { (2, "650") }, res.TextEntries);
    }

    [Fact]
    public void Decode_Ver6_XDataMapKnownValueTypes_Parsed()
    {
        var w = Header(6);
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        w.InlineStr(Encoding.ASCII.GetBytes("k3"));
        w.BitLong8(3);
        w.BitLong8(7);
        w.InlineStr(Encoding.ASCII.GetBytes("k5"));
        w.BitLong8(5);
        w.BitDouble(1.5);
        w.InlineStr(Encoding.ASCII.GetBytes("k8"));
        w.BitLong8(8);
        w.InlineStr(Encoding.ASCII.GetBytes("value"));
        w.InlineStr(Encoding.ASCII.GetBytes("kp"));
        w.BitLong32(0x4005);
        w.BitDouble(1.0); w.BitDouble(2.0); w.BitDouble(3.0);
        w.InlineStr(Encoding.ASCII.GetBytes("ks"));
        w.BitLong32(0x4009);
        w.InlineStr(Encoding.ASCII.GetBytes("str"));
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        MinimalTail(w);

        TchDim2V5Result? res = TchDim2V5Decoder.Decode(w.ToArray());

        Assert.NotNull(res);
        Assert.Equal(6, res!.Ver);
        Assert.Equal((1.0, 2.0, 3.0), res.Origin);
        Assert.Empty(res.Segments);
    }

    [Fact]
    public void Decode_EmptyNonV5OrTruncated_ReturnsNull()
    {
        Assert.Null(TchDim2V5Decoder.Decode(Array.Empty<byte>()));
        Assert.Null(TchDim2V5Decoder.Decode(new byte[] { 0x0b, 0x12 })); // ver=11 ≥ 7 → 非 V5
        Assert.Null(TchDim2V5Decoder.Decode(new byte[] { 0x05 })); // 截断
    }

    [Fact]
    public void Decode_Ver2NotLessThanTwo_ReturnsNull()
    {
        var badVer2 = Header(5);
        badVer2.Bits(2, 8);
        Assert.Null(TchDim2V5Decoder.Decode(badVer2.ToArray()));
    }

    [Fact]
    public void Decode_FieldCountNonZero_ReturnsNull()
    {
        var badCnt = new TchTestBitWriter();
        badCnt.Bits(5, 8);
        badCnt.BitDouble(1.0);
        badCnt.BitDouble(0.0);
        badCnt.Bits(0, 8);
        badCnt.BitLong8(1);
        Assert.Null(TchDim2V5Decoder.Decode(badCnt.ToArray()));
    }

    [Fact]
    public void Decode_XDataMapUnknownTypeOrMissingEnd_ReturnsNull()
    {
        var badType = Header(6);
        badType.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        badType.InlineStr(Encoding.ASCII.GetBytes("k1"));
        badType.BitLong8(99);
        Assert.Null(TchDim2V5Decoder.Decode(badType.ToArray()));

        var noEnd = Header(6);
        noEnd.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        noEnd.InlineStr(Encoding.ASCII.GetBytes("k1"));
        noEnd.BitLong8(5);
        noEnd.BitDouble(1.5);
        Assert.Null(TchDim2V5Decoder.Decode(noEnd.ToArray()));
    }
}
