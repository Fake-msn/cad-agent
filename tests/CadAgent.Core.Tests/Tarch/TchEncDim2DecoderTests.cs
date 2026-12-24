// TchEncDim2Decoder 单测：V8/V10 加密路 TCH_DIMENSION2 合成负载（配对加密串 + 主数据流位对齐）。
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchEncDim2DecoderTests
{
    private const string ZeroGuid = "{00000000-0000-0000-0000-000000000000}";
    private const string Guid2 = "{11111111-1111-1111-1111-111111111111}";

    /// <summary>明文数字串 → 配对加密串（Dec 的逆：反向修剪 + 每字符拆两位 + 对齐 Y/xor）。</summary>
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

    private static TchTestBitWriter MainWriter(int ver, int ver18)
    {
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        w.Bits((ulong)ver18, 8);
        return w;
    }

    private static byte[] WriteTextStream(IEnumerable<string> strings)
    {
        var w = new TchTestBitWriter();
        foreach (string s in strings)
        {
            w.Utf16Str(s);
        }
        w.Bits(0b10, 2); // BitShort 选择子 10 → 0 终止
        return w.ToArray();
    }

    [Fact]
    public void Decode_V10_WithPointTableAndTextTable()
    {
        const int y = 0x76, xor = 0x00;
        bool v10 = true;
        var texts = new List<string>
        {
            ZeroGuid,
            Encode("50", y, xor, v10),
            Encode("1.5", y, xor, v10),
            Encode("0", y, xor, v10),
            "TDBXDATAMAP_BLOCK_BEGIN_",
            "T20V9_dRealDist2DimLine",
            "TDBXDATAMAP_BLOCK_END_",
            Guid2,
            "L0",
            Encode("0.5", y, xor, v10),
            Encode("-12.25", y, xor, v10),
            Encode("2", y, xor, v10),
            Encode("100", y, xor, v10),
            Encode("200.5", y, xor, v10),
            Encode("6", y, xor, v10), // flags = 2|4
            Encode("1", y, xor, v10), // 点表 pn
            Encode("5", y, xor, v10), // 点表 key
            Encode("1", y, xor, v10), // 文本表 tn
            Encode("2", y, xor, v10), // 文本 key
            "100X2=200",
        };
        var w = MainWriter(11, 0x12);
        w.BitLongZero();          // TEntityFields count = 0
        w.BitLong8(5);            // XDataMap 类型码 double
        w.BitDouble(1.25);        // XDataMap 值
        w.Bits(2, 8);             // ver2 = 2（加密路）
        w.Bits(0x12, 8);          // own ver18
        w.BitDouble(1000.5);      // origin 流内第 1 个 = Y
        w.BitDouble(0.0);         // 第 2 个恒 0 = Z
        w.BitDouble(2000.25);     // 第 3 个 = X
        w.RawDouble(10.5);        // flags&2 点表 Point2d（主流 raw double ×2）
        w.RawDouble(20.5);

        TchEncDim2Result? res = TchEncDim2Decoder.Decode(w.ToArray(), texts);

        Assert.NotNull(res);
        Assert.Equal(11, res!.Ver);
        Assert.Equal(2, res.Ver2);
        Assert.Equal(0, res.Layout);
        Assert.Equal((2000.25, 1000.5, 0.0), res.Origin);
        Assert.Equal(0.5, res.D168);
        Assert.Equal(-12.25, res.D170);
        Assert.Equal(new[] { 100.0, 200.5 }, res.Segments);
        Assert.Equal(6, res.Flags);
        Assert.Equal(new[] { (2, "100X2=200") }, res.TextEntries);
    }

    [Fact]
    public void Decode_V8_NoXDataKey_NoPointTable()
    {
        const int y = 0xdf, xor = 0x09;
        bool v10 = false;
        var texts = new List<string>
        {
            ZeroGuid,
            Encode("50", y, xor, v10),
            Encode("0", y, xor, v10),
            Encode("0", y, xor, v10),
            "TDBXDATAMAP_BLOCK_BEGIN_",
            "TDBXDATAMAP_BLOCK_END_",
            Guid2,
            "L0",
            Encode("1.5707963", y, xor, v10),
            Encode("3.5", y, xor, v10),
            Encode("1", y, xor, v10),
            Encode("300", y, xor, v10),
            Encode("4", y, xor, v10),
            Encode("1", y, xor, v10),
            Encode("2", y, xor, v10),
            "260X9=2340",
        };
        var w = MainWriter(11, 0x11);
        w.BitLongZero();          // TEntityFields count = 0
        // V8：BEGIN→END 之间无 key，主流无 XDataMap 类型码/值
        w.Bits(2, 8);             // ver2
        w.Bits(0x11, 8);          // own ver18
        w.BitDouble(10.0);        // origin 流内第 1 个 = Y
        w.BitDouble(0.0);         // 第 2 个恒 0 = Z
        w.BitDouble(20.0);        // 第 3 个 = X

        TchEncDim2Result? res = TchEncDim2Decoder.Decode(w.ToArray(), texts);

        Assert.NotNull(res);
        Assert.Equal((20.0, 10.0, 0.0), res!.Origin);
        Assert.Equal(1.5707963, res!.D168);
        Assert.Equal(3.5, res.D170);
        Assert.Equal(new[] { 300.0 }, res.Segments);
        Assert.Equal(4, res.Flags);
        Assert.Equal(new[] { (2, "260X9=2340") }, res.TextEntries);
    }

    [Fact]
    public void ReadTextStrings_RoundTrip_And_Terminator()
    {
        byte[] stream = WriteTextStream(new[] { ZeroGuid, "TDBXDATAMAP_BLOCK_BEGIN_", "中文串" });
        IReadOnlyList<string> read = TchEncDim2Decoder.ReadTextStrings(stream);
        Assert.Equal(new[] { ZeroGuid, "TDBXDATAMAP_BLOCK_BEGIN_", "中文串" }, read);
        Assert.Empty(TchEncDim2Decoder.ReadTextStrings(Array.Empty<byte>()));
    }

    [Fact]
    public void Decode_Rejects_BadInputs()
    {
        const int y = 0x76, xor = 0x00;
        bool v10 = true;
        List<string> GoodTexts() => new()
        {
            ZeroGuid,
            Encode("50", y, xor, v10),
            Encode("0", y, xor, v10),
            Encode("0", y, xor, v10),
            "TDBXDATAMAP_BLOCK_BEGIN_",
            "T20V9_dRealDist2DimLine",
            "TDBXDATAMAP_BLOCK_END_",
            Guid2,
            "L0",
            Encode("0.5", y, xor, v10),
            Encode("0", y, xor, v10),
            Encode("1", y, xor, v10),
            Encode("100", y, xor, v10),
            Encode("0", y, xor, v10),
        };
        byte[] GoodMain()
        {
            var w = MainWriter(11, 0x12);
            w.BitLongZero();
            w.BitLong8(5);
            w.BitDouble(1.25);
            w.Bits(2, 8);
            w.Bits(0x12, 8);
            w.BitDouble(1.0);
            w.BitDouble(2.0);
            w.BitDouble(3.0);
            return w.ToArray();
        }

        Assert.NotNull(TchEncDim2Decoder.Decode(GoodMain(), GoodTexts()));
        // 文本串不足
        Assert.Null(TchEncDim2Decoder.Decode(GoodMain(), GoodTexts().Take(7).ToList()));
        // GUID 非法（第 4 位非数字）
        var badGuid = GoodTexts();
        badGuid[0] = "{" + new string('x', 40);
        Assert.Null(TchEncDim2Decoder.Decode(GoodMain(), badGuid));
        // ver 越界（加密路仅 9<=ver<12）
        Assert.Null(TchEncDim2Decoder.Decode(MainWriter(8, 0x12).ToArray(), GoodTexts()));
        // tbf != 0
        var badTbf = GoodTexts();
        badTbf[3] = Encode("1", y, xor, v10);
        Assert.Null(TchEncDim2Decoder.Decode(GoodMain(), badTbf));
        // TEntityFields count != 0
        Assert.Null(TchEncDim2Decoder.Decode(ReplaceMainCount(), GoodTexts()));
        // ver2 != 2
        Assert.Null(TchEncDim2Decoder.Decode(TamperVer2(), GoodTexts()));
        // XDataMap 未覆盖类型码
        Assert.Null(TchEncDim2Decoder.Decode(BadXData(), GoodTexts()));
        // 段数超出文本串余量
        var tooMany = GoodTexts();
        tooMany[11] = Encode("99", y, xor, v10);
        Assert.Null(TchEncDim2Decoder.Decode(GoodMain(), tooMany));

        byte[] ReplaceMainCount()
        {
            var w = MainWriter(11, 0x12);
            w.BitLong8(1); // fieldCnt != 0
            return w.ToArray();
        }

        byte[] TamperVer2()
        {
            var w = MainWriter(11, 0x12);
            w.BitLongZero();
            w.BitLong8(5);
            w.BitDouble(1.25);
            w.Bits(1, 8); // ver2 != 2
            return w.ToArray();
        }

        byte[] BadXData()
        {
            var w = MainWriter(11, 0x12);
            w.BitLongZero();
            w.BitLong8(99); // 未覆盖类型码
            return w.ToArray();
        }
    }
}
