// TchFieldTrace 单测：解码器内记录字段位位置（span）——起点、位长、选择子与值可回读。
using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchFieldTraceTests
{
    [Fact]
    public void FromV5_OriginSpans_PointAtRawDoubles()
    {
        var w = new TchTestBitWriter();
        w.Bits(6, 8);                 // ver=6（ver>5 → 带 XDataMap 块）
        w.BitDoubleRaw(200.0);        // d8
        w.BitDoubleRaw(0.0);          // d10
        w.Bits(0, 8);                 // tbf
        w.BitLongZero();              // fieldCnt=0
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        w.Bits(1, 8);                 // ver2=1
        w.BitDoubleRaw(10.0); w.BitDoubleRaw(20.0); w.BitDoubleRaw(0.0);   // origin (X,Y,Z)
        w.BitDoubleRaw(0.5); w.BitDoubleRaw(3.0);                          // dir, off
        w.BitShort8(0);               // n=0 段
        w.BitShort8(0);               // flags=0
        byte[] main = w.ToArray();

        var spans = new List<TchFieldSpan>();
        var r = TchDim2V5Decoder.Decode(main, spans);
        Assert.NotNull(r);
        var ox = Assert.Single(spans, s => s.Field == "origin.x");
        Assert.Equal(0, ox.Selector);              // 原始 double
        Assert.Equal(66, ox.BitLength);            // 2 位选择子 + 64 位
        var probe = new TchBitReader(main, ox.BitStart + 2);
        Assert.Equal(10.0, probe.ReadRawDouble()); // 位置确实指向该值
    }

    [Fact]
    public void FromV5_TracesOriginDirOffSegmentsAndPoints()
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);                 // ver=5（无 XDataMap 块）
        w.BitDoubleRaw(200.0);        // d8
        w.BitDoubleRaw(0.0);          // d10
        w.Bits(0, 8);                 // tbf
        w.BitLongZero();              // fieldCnt=0
        w.Bits(1, 8);                 // ver2=1
        w.BitDoubleRaw(10.0); w.BitDoubleRaw(20.0); w.BitDoubleRaw(30.0);  // origin (X,Y,Z)
        w.BitDoubleRaw(0.5); w.BitDoubleRaw(3.0);                          // dir, off
        w.BitShort8(2);               // n=2 段
        w.BitDoubleRaw(100.25); w.BitDoubleRaw(200.5);
        w.BitShort8(2);               // flags=2（点表）
        w.BitShort8(1);               // pn=1
        w.BitShort8(7);               // 点 key
        w.RawDouble(1.5); w.RawDouble(2.5);
        byte[] main = w.ToArray();

        var spans = new List<TchFieldSpan>();
        var r = TchDim2V5Decoder.Decode(main, spans);
        Assert.NotNull(r);
        Assert.Equal(
            new[] { "origin.x", "origin.y", "origin.z", "dir", "off", "segment", "segment", "point.x", "point.y" },
            spans.Select(s => s.Field));

        AssertBitDoubleSpan(main, Assert.Single(spans, s => s.Field == "origin.x"), 0, 10.0);
        AssertBitDoubleSpan(main, Assert.Single(spans, s => s.Field == "origin.y"), 0, 20.0);
        AssertBitDoubleSpan(main, Assert.Single(spans, s => s.Field == "origin.z"), 0, 30.0);
        AssertBitDoubleSpan(main, Assert.Single(spans, s => s.Field == "dir"), 0, 0.5);
        AssertBitDoubleSpan(main, Assert.Single(spans, s => s.Field == "off"), 0, 3.0);
        AssertBitDoubleSpan(main, Assert.Single(spans, s => s.Field == "segment" && s.Index == 0), 0, 100.25);
        AssertBitDoubleSpan(main, Assert.Single(spans, s => s.Field == "segment" && s.Index == 1), 1, 200.5);
        AssertRawDoubleSpan(main, Assert.Single(spans, s => s.Field == "point.x"), 0, 1.5);
        AssertRawDoubleSpan(main, Assert.Single(spans, s => s.Field == "point.y"), 0, 2.5);
    }

    [Fact]
    public void FromEnc_TracesOriginYzxOrderAndPointsOnly()
    {
        const int y = 0x76, xor = 0x00;
        bool v10 = true;
        var texts = new List<string>
        {
            "{00000000-0000-0000-0000-000000000000}",
            Encode("50", y, xor, v10),
            Encode("1.5", y, xor, v10),
            Encode("0", y, xor, v10),
            "TDBXDATAMAP_BLOCK_BEGIN_",
            "T20V9_dRealDist2DimLine",
            "TDBXDATAMAP_BLOCK_END_",
            "{11111111-1111-1111-1111-111111111111}",
            "L0",
            Encode("0.5", y, xor, v10),   // d168（加密串 → 不记 span）
            Encode("-12.25", y, xor, v10), // d170（加密串 → 不记 span）
            Encode("2", y, xor, v10),     // count
            Encode("100", y, xor, v10),   // segment（加密串 → 不记 span）
            Encode("200.5", y, xor, v10),
            Encode("6", y, xor, v10),     // flags = 2|4
            Encode("1", y, xor, v10),     // pn
            Encode("5", y, xor, v10),     // 点 key
            Encode("1", y, xor, v10),     // tn
            Encode("2", y, xor, v10),     // 文本 key
            "100X2=200",
        };
        var w = new TchTestBitWriter();
        w.Bits(11, 8);
        w.Bits(0x12, 8);
        w.BitLongZero();              // TEntityFields count = 0
        w.BitLong8(5);                // XDataMap 类型码 double
        w.BitDouble(1.25);            // XDataMap 值
        w.Bits(2, 8);                 // ver2 = 2
        w.Bits(0x12, 8);              // own ver18
        w.BitDoubleRaw(1000.5);       // 流内第 1 个 = Y
        w.BitDoubleRaw(0.0);          // 第 2 个 = Z
        w.BitDoubleRaw(2000.25);      // 第 3 个 = X
        w.RawDouble(10.5); w.RawDouble(20.5); // flags&2 点表 Point2d
        byte[] main = w.ToArray();

        var r = TchEncDim2Decoder.Decode(main, texts);
        Assert.NotNull(r);
        IReadOnlyList<TchFieldSpan> spans = TchFieldTrace.FromEnc(r!, main, texts);
        Assert.Equal(
            new[] { "origin.y", "origin.z", "origin.x", "point.x", "point.y" },
            spans.Select(s => s.Field));

        AssertBitDoubleSpan(main, Assert.Single(spans, s => s.Field == "origin.y"), 0, 1000.5);
        AssertBitDoubleSpan(main, Assert.Single(spans, s => s.Field == "origin.z"), 0, 0.0);
        AssertBitDoubleSpan(main, Assert.Single(spans, s => s.Field == "origin.x"), 0, 2000.25);
        AssertRawDoubleSpan(main, Assert.Single(spans, s => s.Field == "point.x"), 0, 10.5);
        AssertRawDoubleSpan(main, Assert.Single(spans, s => s.Field == "point.y"), 0, 20.5);
    }

    [Fact]
    public void FromV5AndFromEnc_ReturnSpansMatchingDecode()
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDoubleRaw(200.0);
        w.BitDoubleRaw(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(1, 8);
        w.BitDoubleRaw(10.0); w.BitDoubleRaw(20.0); w.BitDoubleRaw(0.0);
        w.BitDoubleRaw(0.5); w.BitDoubleRaw(3.0);
        w.BitShort8(0);
        w.BitShort8(0);
        byte[] main = w.ToArray();

        var r = TchDim2V5Decoder.Decode(main);
        Assert.NotNull(r);
        IReadOnlyList<TchFieldSpan> traced = TchFieldTrace.FromV5(r!, main);

        Assert.Equal(5, traced.Count);
        Assert.Equal(
            new[] { "origin.x", "origin.y", "origin.z", "dir", "off" },
            traced.Select(s => s.Field));
    }

    [Fact]
    public void Decode_Failure_DoesNotPolluteCallerSpans()
    {
        // 载荷在 origin/dir/off 均成功后，截断于段长表内（n=1 但无段数字节）→ 返回 null，且不留下半截 span。
        var w = new TchTestBitWriter();
        w.Bits(5, 8);                 // ver=5
        w.BitDoubleRaw(200.0);        // d8
        w.BitDoubleRaw(0.0);          // d10
        w.Bits(0, 8);                 // tbf
        w.BitLongZero();              // fieldCnt=0
        w.Bits(1, 8);                 // ver2=1
        w.BitDoubleRaw(10.0); w.BitDoubleRaw(20.0); w.BitDoubleRaw(30.0); // origin
        w.BitDoubleRaw(0.5); w.BitDoubleRaw(3.0);                         // dir, off
        w.BitShort8(1);               // n=1 段：此处截断，无段数字节
        byte[] main = w.ToArray();

        var spans = new List<TchFieldSpan>();
        Assert.Null(TchDim2V5Decoder.Decode(main, spans));
        Assert.Empty(spans);
    }

    [Fact]
    public void DecodeEnc_Failure_DoesNotPolluteCallerSpans()
    {
        // main 在 origin 三点均成功后，文本串不足（ti + 3 > nText）→ 返回 null，且不留下半截 span。
        const int y = 0x76, xor = 0x00;
        bool v10 = true;
        var texts = new List<string>
        {
            "{00000000-0000-0000-0000-000000000000}",
            Encode("50", y, xor, v10),
            Encode("1.5", y, xor, v10),
            Encode("0", y, xor, v10),
            "TDBXDATAMAP_BLOCK_BEGIN_",
            "T20V9_dRealDist2DimLine",
            "TDBXDATAMAP_BLOCK_END_",
            "{11111111-1111-1111-1111-111111111111}",
            "L0", // 到此为止：d168/d170/count 三个文本串缺失
        };
        var w = new TchTestBitWriter();
        w.Bits(11, 8);
        w.Bits(0x12, 8);
        w.BitLongZero();
        w.BitLong8(5);
        w.BitDouble(1.25);
        w.Bits(2, 8);
        w.Bits(0x12, 8);
        w.BitDoubleRaw(1000.5); w.BitDoubleRaw(0.0); w.BitDoubleRaw(2000.25);
        byte[] main = w.ToArray();

        var spans = new List<TchFieldSpan>();
        Assert.Null(TchEncDim2Decoder.Decode(main, texts, spans));
        Assert.Empty(spans);
    }

    [Fact]
    public void FromV5_SelectorThree_IsRejected()
    {
        // 未定义选择子 3：ReadBitDoubleStrict 返回 null → 字段读取失败 → Decode 返回 null（fail-closed，不读作幻影零值）。
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDoubleRaw(200.0);
        w.BitDoubleRaw(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(1, 8);
        w.Bits(0b11, 2);              // origin.x 选择子 3（未定义）
        w.BitDoubleRaw(20.0); w.BitDoubleRaw(30.0);
        w.BitDoubleRaw(0.5); w.BitDoubleRaw(3.0);
        w.BitShort8(0);
        w.BitShort8(0);
        byte[] main = w.ToArray();

        var spans = new List<TchFieldSpan>();
        Assert.Null(TchDim2V5Decoder.Decode(main, spans));
        Assert.Empty(spans); // 失败不交付任何 span
    }

    [Fact]
    public void FromEnc_SelectorThree_YieldsNaNOriginAndNoSpan()
    {
        // 未定义选择子 3：strict 返回 null → origin.y=NaN 且不记其 span；后续 origin.z/x 与点表仍按 2 位选择子后对齐。
        const int y = 0x76, xor = 0x00;
        bool v10 = true;
        var texts = new List<string>
        {
            "{00000000-0000-0000-0000-000000000000}",
            Encode("50", y, xor, v10),
            Encode("1.5", y, xor, v10),
            Encode("0", y, xor, v10),
            "TDBXDATAMAP_BLOCK_BEGIN_",
            "T20V9_dRealDist2DimLine",
            "TDBXDATAMAP_BLOCK_END_",
            "{11111111-1111-1111-1111-111111111111}",
            "L0",
            Encode("0.5", y, xor, v10),
            Encode("-12.25", y, xor, v10),
            Encode("2", y, xor, v10),
            Encode("100", y, xor, v10),
            Encode("200.5", y, xor, v10),
            Encode("6", y, xor, v10),
            Encode("1", y, xor, v10),
            Encode("5", y, xor, v10),
            Encode("1", y, xor, v10),
            Encode("2", y, xor, v10),
            "100X2=200",
        };
        var w = new TchTestBitWriter();
        w.Bits(11, 8);
        w.Bits(0x12, 8);
        w.BitLongZero();
        w.BitLong8(5);
        w.BitDouble(1.25);
        w.Bits(2, 8);
        w.Bits(0x12, 8);
        w.Bits(0b11, 2);              // origin.y 选择子 3（未定义）
        w.BitDoubleRaw(0.0);          // origin.z
        w.BitDoubleRaw(2000.25);      // origin.x
        w.RawDouble(10.5); w.RawDouble(20.5);
        byte[] main = w.ToArray();

        var r = TchEncDim2Decoder.Decode(main, texts);
        Assert.NotNull(r);
        Assert.True(double.IsNaN(r!.Origin.Y)); // 该分量读作 NaN
        Assert.Equal(2000.25, r.Origin.X);
        Assert.Equal(0.0, r.Origin.Z);

        IReadOnlyList<TchFieldSpan> spans = TchFieldTrace.FromEnc(r!, main, texts);
        Assert.Equal(
            new[] { "origin.z", "origin.x", "point.x", "point.y" },
            spans.Select(s => s.Field)); // 无 origin.y span
        AssertBitDoubleSpan(main, Assert.Single(spans, s => s.Field == "origin.z"), 0, 0.0);
        AssertBitDoubleSpan(main, Assert.Single(spans, s => s.Field == "origin.x"), 0, 2000.25);
        AssertRawDoubleSpan(main, Assert.Single(spans, s => s.Field == "point.x"), 0, 10.5);
        AssertRawDoubleSpan(main, Assert.Single(spans, s => s.Field == "point.y"), 0, 20.5);
    }

    private static string Encode(string plain, int y, int xor, bool v10)
    {
        string t = (v10 ? "AB" : "A") + plain[0] + 'Z' + plain.Substring(1);
        var chars = new char[t.Length * 2];
        for (int i = 0; i < t.Length; i++)
        {
            int w = t[i] ^ xor;
            chars[i * 2] = (char)(w / 26 + y);
            chars[i * 2 + 1] = (char)(w % 26 + y);
        }
        return new string(chars);
    }

    private static void AssertBitDoubleSpan(byte[] main, TchFieldSpan span, int expectedIndex, double expected)
    {
        Assert.Equal(expectedIndex, span.Index);
        Assert.Equal(0, span.Selector);
        Assert.Equal(66, span.BitLength);
        var probe = new TchBitReader(main, span.BitStart + 2);
        Assert.Equal(expected, probe.ReadRawDouble());
    }

    private static void AssertRawDoubleSpan(byte[] main, TchFieldSpan span, int expectedIndex, double expected)
    {
        Assert.Equal(expectedIndex, span.Index);
        Assert.Equal(0, span.Selector);
        Assert.Equal(64, span.BitLength);
        var probe = new TchBitReader(main, span.BitStart);
        Assert.Equal(expected, probe.ReadRawDouble());
    }
}
