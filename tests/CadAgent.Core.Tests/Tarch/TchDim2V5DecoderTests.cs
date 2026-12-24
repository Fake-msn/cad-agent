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

    [Fact]
    public void Decode_Rejects_NonV5AndBrokenInputs()
    {
        Assert.Null(TchDim2V5Decoder.Decode(Array.Empty<byte>()));
        Assert.Null(TchDim2V5Decoder.Decode(new byte[] { 0x0b, 0x12 })); // ver=11 ≥ 7 → 非 V5

        TchTestBitWriter ValidPrefix()
        {
            var w = new TchTestBitWriter();
            w.Bits(5, 8);
            w.BitDouble(1.0);
            w.BitDouble(0.0);
            w.Bits(0, 8);
            w.BitLongZero();
            w.Bits(1, 8); // ver2 = 1
            w.BitDouble(1.0); w.BitDouble(2.0); w.BitDouble(0.0);
            w.BitDouble(0.0); w.BitDouble(1.0);
            w.BitShort8(1);
            w.BitDouble(10.0);
            return w;
        }
        // 基础骨架能解出
        var ok = ValidPrefix();
        ok.BitShort8(0); // flags
        Assert.NotNull(TchDim2V5Decoder.Decode(ok.ToArray()));

        // ver2 >= 2 拒绝
        var badVer2 = new TchTestBitWriter();
        badVer2.Bits(5, 8);
        badVer2.BitDouble(1.0);
        badVer2.BitDouble(0.0);
        badVer2.Bits(0, 8);
        badVer2.BitLongZero();
        badVer2.Bits(2, 8);
        Assert.Null(TchDim2V5Decoder.Decode(badVer2.ToArray()));

        // fieldCnt != 0 拒绝
        var badCnt = new TchTestBitWriter();
        badCnt.Bits(5, 8);
        badCnt.BitDouble(1.0);
        badCnt.BitDouble(0.0);
        badCnt.Bits(0, 8);
        badCnt.BitLong8(1);
        Assert.Null(TchDim2V5Decoder.Decode(badCnt.ToArray()));

        // XDataMap 未知类型码拒绝
        var badXData = new TchTestBitWriter();
        badXData.Bits(6, 8);
        badXData.BitDouble(1.0);
        badXData.BitDouble(0.0);
        badXData.Bits(0, 8);
        badXData.BitLongZero();
        badXData.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        badXData.InlineStr(Encoding.ASCII.GetBytes("k1"));
        badXData.BitLong8(99);
        Assert.Null(TchDim2V5Decoder.Decode(badXData.ToArray()));

        // 截断（缺少段长）→ null
        Assert.Null(TchDim2V5Decoder.Decode(new byte[] { 0x05 }));
    }
}
