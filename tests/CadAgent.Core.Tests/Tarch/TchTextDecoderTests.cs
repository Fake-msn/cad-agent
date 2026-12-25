using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchTextDecoderTests
{
    private static void WriteLegacyHeader(TchTestBitWriter w, int ver, double scale, bool withXData)
    {
        w.Bits((ulong)ver, 8);
        w.BitDouble(scale);
        w.BitDouble(0.0);
        w.Bits(0, 8);        // tbf
        w.BitLongZero();     // TEntityFields count
        if (withXData)
        {
            w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
            w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        }
    }

    [Fact]
    public void Decode_V5Inline_GbkText_ReturnsScaledAnchorHeightAndRotation()
    {
        var w = new TchTestBitWriter();
        WriteLegacyHeader(w, 5, 100.0, withXData: false);
        w.Bits(2, 8); // ver2
        w.InlineStr(new byte[] { 0xCF, 0xFB, 0xB7, 0xC0, 0xBF, 0xD8, 0xD6, 0xC6, 0xCA, 0xD2 }); // 消防控制室
        w.BitDouble(81827.9);
        w.BitDouble(20947.25);
        w.BitDouble(0.0);
        w.BitDouble(3.5);
        w.BitDouble(0.5);
        w.Bits(7, 8);
        w.Bits(0, 8);

        TchTextGeom? g = TchTextDecoder.Decode(w.ToArray(), null);

        Assert.NotNull(g);
        Assert.Equal("消防控制室", g!.Text);
        Assert.Equal(81827.9, g.X, 3);
        Assert.Equal(20947.25, g.Y, 3);
        Assert.Equal(350.0, g.Height, 3); // 纸面 3.5mm × 标注比例 100
        Assert.Equal(0.5, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_V5Inline_ShortAsciiTextWithNul_ReturnsText()
    {
        var w = new TchTestBitWriter();
        WriteLegacyHeader(w, 5, 50.0, withXData: false);
        w.Bits(2, 8);
        w.InlineStr(Encoding.ASCII.GetBytes("1"));
        w.BitDouble(1.0);
        w.BitDouble(2.0);
        w.BitDouble(0.0);
        w.BitDouble(5.0);
        w.BitDouble(0.0);
        w.Bits(5, 8);
        w.Bits(0, 8);

        TchTextGeom? g = TchTextDecoder.Decode(w.ToArray(), null);

        Assert.NotNull(g);
        Assert.Equal("1", g!.Text);
        Assert.Equal(250.0, g.Height, 3);
    }

    [Fact]
    public void Decode_V6Inline_EmptyXDataMap_ReturnsText()
    {
        var w = new TchTestBitWriter();
        WriteLegacyHeader(w, 6, 100.0, withXData: true);
        w.Bits(2, 8);
        w.InlineStr(Encoding.ASCII.GetBytes("A1"));
        w.BitDouble(10.0);
        w.BitDouble(20.0);
        w.BitDouble(0.0);
        w.BitDouble(5.0);
        w.BitDouble(0.0);
        w.Bits(7, 8);
        w.Bits(0, 8);

        TchTextGeom? g = TchTextDecoder.Decode(w.ToArray(), null);

        Assert.NotNull(g);
        Assert.Equal("A1", g!.Text);
        Assert.Equal(10.0, g.X, 3);
        Assert.Equal(20.0, g.Y, 3);
        Assert.Equal(500.0, g.Height, 3);
    }

    [Fact]
    public void Decode_V6StreamContainer_ReadsUtf16TextAndMainNumbers()
    {
        var main = new TchTestBitWriter();
        main.Bits(6, 8);
        main.BitDouble(100.0);
        main.BitDouble(0.0);
        main.Bits(0, 8);
        main.BitLongZero();
        main.Bits(2, 8); // ver2；字符串在文本流，主流无串字节
        main.BitDouble(-63441.49);
        main.BitDouble(141077.74);
        main.BitDouble(0.0);
        main.BitDouble(3.5);
        main.BitDouble(0.0);
        main.Bits(7, 8);
        main.Bits(0, 8);

        var text = new TchTestBitWriter();
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str("柴油发电机房接地见详图");

        TchTextGeom? g = TchTextDecoder.Decode(main.ToArray(), text.ToArray());

        Assert.NotNull(g);
        Assert.Equal("柴油发电机房接地见详图", g!.Text);
        Assert.Equal(-63441.49, g.X, 2);
        Assert.Equal(141077.74, g.Y, 2);
        Assert.Equal(350.0, g.Height, 3);
    }

    private static string EncV8(string target, int y = 0xdf, int xor = 0x09)
    {
        // Dec 先去首字符、再丢第二字符：u = "A" + t[0] + "B" + t[1..]
        string u = "A" + target[0] + "B" + target.Substring(1);
        var sb = new StringBuilder();
        foreach (char ch in u)
        {
            int w = (ch ^ xor) & 0xffff;
            int c0 = y + (w / 26), c1 = y + (w % 26);
            sb.Append((char)c0).Append((char)c1);
        }
        return sb.ToString();
    }

    private static string EncV10(string target, int y = 0x76, int xor = 0x00)
    {
        // Dec 去首字符两次、再丢第二字符：u = "A" + "B" + t[0] + "C" + t[1..]
        string u = "AB" + target[0] + "C" + target.Substring(1);
        var sb = new StringBuilder();
        foreach (char ch in u)
        {
            int w = (ch ^ xor) & 0xffff;
            int c0 = y + (w / 26), c1 = y + (w % 26);
            sb.Append((char)c0).Append((char)c1);
        }
        return sb.ToString();
    }

    private static (byte[] main, byte[] text) BuildStreamGeneration(
        int ver, int ver18, string encGuid1, Func<string, string> enc,
        Func<double, double, double, (double x, double y, double z)> point,
        string textValue, double height, double rot, int ver2 = 4)
    {
        var main = new TchTestBitWriter();
        main.Bits((ulong)ver, 8);
        main.Bits((ulong)ver18, 8);
        main.BitLongZero(); // fieldCnt
        main.Bits((ulong)ver2, 8); // ver2 >= 3 新路
        main.Bits((ulong)ver18, 8); // own18
        var (px, py, pz) = point(1, 2, 3);
        main.BitDouble(py);
        main.BitDouble(pz);
        main.BitDouble(px);

        var text = new TchTestBitWriter();
        text.Utf16Str(encGuid1);
        text.Utf16Str(enc("100.0")); // d8
        text.Utf16Str(enc("0.0"));   // d10
        text.Utf16Str(enc("0"));     // tbf
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str("{2143F26C-50DE-40D1-8DC1-33A8F24F5E74}");
        text.Utf16Str(enc("0.0"));   // layout 串（消费不读值）
        text.Utf16Str(textValue);
        text.Utf16Str(enc(height.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        text.Utf16Str(enc(rot.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        text.Utf16Str(enc("7"));
        text.Utf16Str(enc("0"));
        return (main.ToArray(), text.ToArray());
    }

    private const string Guid1 = "{B57091A6-F071-40A1-90B5-CF05B09C431A}";

    [Fact]
    public void Decode_V8Encrypted_YzxPointOrderAndHeightScaled()
    {
        var (main, text) = BuildStreamGeneration(
            10, 0x11, Guid1, s => EncV8(s),
            (x, y, z) => (12802.52, -131569.99, 0.0),
            "详幕施", 3.5, 0.25);

        TchTextGeom? g = TchTextDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("详幕施", g!.Text);
        Assert.Equal(12802.52, g.X, 2);   // 密路 (Y,Z,X) → X = 第 3 值
        Assert.Equal(-131569.99, g.Y, 2); // Y = 第 1 值
        Assert.Equal(350.0, g.Height, 3);
        Assert.Equal(0.25, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_V10Encrypted_ThreeStepTrimAndLayoutZeroKeys()
    {
        var (main, text) = BuildStreamGeneration(
            11, 0x12, Guid1, s => EncV10(s),
            (x, y, z) => (100.0, -200.0, 0.0),
            "testing", 5.0, 0.0);

        TchTextGeom? g = TchTextDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("testing", g!.Text);
        Assert.Equal(100.0, g.X, 3);
        Assert.Equal(-200.0, g.Y, 3);
        Assert.Equal(500.0, g.Height, 3);
    }

    [Fact]
    public void Decode_EmptyText_ReturnsRecordWithEmptyText()
    {
        var w = new TchTestBitWriter();
        WriteLegacyHeader(w, 5, 100.0, withXData: false);
        w.Bits(2, 8);
        w.InlineStr(Array.Empty<byte>()); // 仅 NUL
        w.BitDouble(59366.52);
        w.BitDouble(53135.64);
        w.BitDouble(0.0);
        w.BitDouble(2.5);
        w.BitDouble(0.0);
        w.Bits(5, 8);
        w.Bits(0, 8);

        TchTextGeom? g = TchTextDecoder.Decode(w.ToArray(), null);

        Assert.NotNull(g);
        Assert.Equal("", g!.Text);
        Assert.Equal(250.0, g.Height, 3);
    }

    [Theory]
    [InlineData(new byte[] { }, null)]
    [InlineData(new byte[] { 0x05 }, null)]
    [InlineData(new byte[] { 0x07, 0x11 }, null)]
    [InlineData(new byte[] { 0x08, 0x11, 0x00 }, null)]
    public void Decode_MalformedOrUnsupportedVersion_ReturnsNull(byte[] main, byte[]? text)
    {
        Assert.Null(TchTextDecoder.Decode(main, text));
    }

    [Fact]
    public void Decode_UnknownXDataMapType_ReturnsNull()
    {
        var w = new TchTestBitWriter();
        w.Bits(6, 8);
        w.BitDouble(100.0);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        w.InlineStr(Encoding.ASCII.GetBytes("k"));
        w.BitLong8(99); // 未覆盖类型
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));

        Assert.Null(TchTextDecoder.Decode(w.ToArray(), null));
    }

    [Fact]
    public void Decode_NonPositivePaperHeight_ReturnsNull()
    {
        var w = new TchTestBitWriter();
        WriteLegacyHeader(w, 5, 100.0, withXData: false);
        w.Bits(2, 8);
        w.InlineStr(Encoding.ASCII.GetBytes("X"));
        w.BitDouble(1.0);
        w.BitDouble(2.0);
        w.BitDouble(0.0);
        w.BitDouble(0.0); // 非法字高
        w.BitDouble(0.0);
        w.Bits(5, 8);
        w.Bits(0, 8);

        Assert.Null(TchTextDecoder.Decode(w.ToArray(), null));
    }

    [Fact]
    public void Decode_V5Inline_ScaleNonPositive_FallsBackToOne()
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(0.0); // 非法比例 → 回落 1.0
        w.BitDouble(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(2, 8);
        w.InlineStr(Encoding.ASCII.GetBytes("S"));
        w.BitDouble(1.0);
        w.BitDouble(2.0);
        w.BitDouble(0.0);
        w.BitDouble(4.0);
        w.BitDouble(0.0);
        w.Bits(5, 8);
        w.Bits(0, 8);

        TchTextGeom? g = TchTextDecoder.Decode(w.ToArray(), null);

        Assert.NotNull(g);
        Assert.Equal(4.0, g!.Height, 3);
    }

    private static byte[] BuildLegacy(
        int ver = 5, int ver2 = 2, double scale = 100.0, string text = "T",
        double x = 1.0, double y = 2.0, double height = 3.5, double rot = 0.0,
        int fieldCount = 0, bool includeB2 = true)
    {
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        w.BitDouble(scale);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        if (fieldCount == 0) w.BitLongZero(); else w.BitLong8((byte)fieldCount);
        if (ver == 6)
        {
            w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
            w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        }
        w.Bits((ulong)ver2, 8);
        w.InlineStr(Encoding.ASCII.GetBytes(text));
        w.BitDouble(x);
        w.BitDouble(y);
        w.BitDouble(0.0);
        w.BitDouble(height);
        w.BitDouble(rot);
        w.Bits(7, 8);
        if (includeB2 && ver2 > 1) w.Bits(0, 8);
        return w.ToArray();
    }

    [Fact]
    public void Decode_LegacyFieldCountNonZero_ReturnsNull()
    {
        Assert.Null(TchTextDecoder.Decode(BuildLegacy(fieldCount: 1), null));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    public void Decode_LegacyVer2Boundaries(int ver2, bool ok)
    {
        TchTextGeom? g = TchTextDecoder.Decode(BuildLegacy(ver2: ver2, includeB2: ver2 > 1), null);
        Assert.Equal(ok, g is not null);
    }

    [Theory]
    [InlineData(double.NaN, 1.0, 3.5, 0.0)]
    [InlineData(1.0, double.PositiveInfinity, 3.5, 0.0)]
    [InlineData(1.0, 2.0, double.PositiveInfinity, 0.0)]
    [InlineData(1.0, 2.0, double.NaN, 0.0)]
    [InlineData(1.0, 2.0, 3.5, double.NaN)]
    public void Decode_NonFiniteValues_ReturnsNull(double x, double y, double height, double rot)
    {
        Assert.Null(TchTextDecoder.Decode(BuildLegacy(x: x, y: y, height: height, rot: rot), null));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(-10.0)]
    [InlineData(1.0e7)]
    public void Decode_LegacyInvalidScale_FallsBackToPaperHeight(double scale)
    {
        TchTextGeom? g = TchTextDecoder.Decode(BuildLegacy(scale: scale, height: 4.0), null);
        Assert.NotNull(g);
        Assert.Equal(4.0, g!.Height, 3);
    }

    [Fact]
    public void Decode_SelectorThreeInFirstCoordinate_ReturnsNull()
    {
        var w = new TchTestBitWriter();
        WriteLegacyHeader(w, 5, 100.0, withXData: false);
        w.Bits(2, 8);
        w.InlineStr(Encoding.ASCII.GetBytes("T"));
        w.Bits(0b11, 2); // 非法 BitDouble 选择子

        Assert.Null(TchTextDecoder.Decode(w.ToArray(), null));
    }

    [Fact]
    public void Decode_LegacyPayloadTruncatedAtAnyPrefix_ReturnsNull()
    {
        byte[] full = BuildLegacy(ver: 6);
        for (int len = 0; len < full.Length; len++)
        {
            Assert.Null(TchTextDecoder.Decode(full[..len], null));
        }
    }

    [Fact]
    public void Decode_V8TruncatedMainOrText_ReturnsNull()
    {
        var (main, text) = BuildStreamGeneration(
            10, 0x11, Guid1, s => EncV8(s),
            (x, y, z) => (10.0, 20.0, 0.0), "text", 3.5, 0.0);
        for (int len = 0; len < main.Length; len++)
        {
            Assert.Null(TchTextDecoder.Decode(main[..len], text));
        }
        for (int len = 1; len < text.Length; len++)
        {
            Assert.Null(TchTextDecoder.Decode(main, text[..len]));
        }
    }

    [Theory]
    [InlineData(0x10)]
    [InlineData(0x00)]
    public void Decode_V8InvalidVer18_ReturnsNull(int ver18)
    {
        var (main, text) = BuildStreamGeneration(
            10, ver18, Guid1, s => EncV8(s),
            (x, y, z) => (10.0, 20.0, 0.0), "text", 3.5, 0.0);
        Assert.Null(TchTextDecoder.Decode(main, text));
    }

    [Fact]
    public void Decode_V8InvalidGuidOrLayout_ReturnsNull()
    {
        var (mainBadGuid, textBadGuid) = BuildStreamGeneration(
            10, 0x11, "not-a-guid", s => EncV8(s),
            (x, y, z) => (10.0, 20.0, 0.0), "text", 3.5, 0.0);
        Assert.Null(TchTextDecoder.Decode(mainBadGuid, textBadGuid));

        const string BadLayoutGuid = "{B57x91A6-F071-40A1-90B5-CF05B09C431A}";
        var (mainBadLayout, textBadLayout) = BuildStreamGeneration(
            10, 0x11, BadLayoutGuid, s => EncV8(s),
            (x, y, z) => (10.0, 20.0, 0.0), "text", 3.5, 0.0);
        Assert.Null(TchTextDecoder.Decode(mainBadLayout, textBadLayout));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(5)]
    public void Decode_V8Ver2OutOfRange_ReturnsNull(int ver2)
    {
        var (main, text) = BuildStreamGeneration(
            10, 0x11, Guid1, s => EncV8(s),
            (x, y, z) => (10.0, 20.0, 0.0), "text", 3.5, 0.0, ver2: ver2);
        Assert.Null(TchTextDecoder.Decode(main, text));
    }

    [Fact]
    public void Decode_V6Inline_NonEmptyXDataMapSupportedTypes_StillDecodes()
    {
        var w = new TchTestBitWriter();
        w.Bits(6, 8);
        w.BitDouble(100.0);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        w.InlineStr(Encoding.ASCII.GetBytes("k5"));
        w.BitLong8(5);
        w.BitDouble(1.5);
        w.InlineStr(Encoding.ASCII.GetBytes("k3"));
        w.BitLong8(3);
        w.BitLong8(7);
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        w.Bits(2, 8);
        w.InlineStr(Encoding.ASCII.GetBytes("X"));
        w.BitDouble(5.0);
        w.BitDouble(6.0);
        w.BitDouble(0.0);
        w.BitDouble(3.5);
        w.BitDouble(0.0);
        w.Bits(7, 8);
        w.Bits(0, 8);

        TchTextGeom? g = TchTextDecoder.Decode(w.ToArray(), null);

        Assert.NotNull(g);
        Assert.Equal("X", g!.Text);
        Assert.Equal(5.0, g.X, 3);
        Assert.Equal(6.0, g.Y, 3);
        Assert.Equal(350.0, g.Height, 3);
    }

    [Fact]
    public void Decode_V6StreamContainerEmptyText_ReturnsEmptyTextRecord()
    {
        var main = new TchTestBitWriter();
        main.Bits(6, 8);
        main.BitDouble(100.0);
        main.BitDouble(0.0);
        main.Bits(0, 8);
        main.BitLongZero();
        main.Bits(2, 8);
        main.BitDouble(1.0);
        main.BitDouble(2.0);
        main.BitDouble(0.0);
        main.BitDouble(2.0);
        main.BitDouble(0.0);
        main.Bits(5, 8);
        main.Bits(0, 8);
        var text = new TchTestBitWriter();
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str("");

        TchTextGeom? g = TchTextDecoder.Decode(main.ToArray(), text.ToArray());

        Assert.NotNull(g);
        Assert.Equal("", g!.Text);
        Assert.Equal(200.0, g.Height, 3);
    }
}
