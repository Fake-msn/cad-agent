using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchElevationDecoderTests
{
    private static byte[] BuildLegacy(
        double layoutRotation = 0.0, double textRotation = 0.0,
        double paperHeight = 3.5, double scale = 100.0,
        string text = "12.345", double x = 10.0, double y = 20.0,
        int flags = 0, int own = 3, int fieldMode = 0)
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(layoutRotation);
        w.Bits(0, 8); // tbf
        WriteEntityFields(w, fieldMode);
        w.Bits(3, 8); // TDbSymbWithText legacy ver_w=3
        w.BitDouble(paperHeight);
        w.BitDouble(textRotation);
        w.BitShort8(7);
        w.Bits((ulong)own, 8);
        w.Bits((ulong)flags, 8);
        w.RawDouble(x);
        w.RawDouble(y);
        w.InlineStr(Encoding.ASCII.GetBytes(text));
        w.BitDouble(3.0); // +0x1a0
        if ((flags & 4) != 0) w.BitDouble(0.5); // +0x1b0
        if ((flags & 8) != 0) w.BitDouble(0.7); // +0x1a8
        w.BitDouble(-1000.0); // +0x1b8
        w.Bits(7, 8);         // +0x1d8
        w.RawDouble(0.0); w.RawDouble(0.0); // temp1
        w.RawDouble(0.0); w.RawDouble(0.0); // temp2
        w.InlineStr(Array.Empty<byte>());   // +0x1e0
        if (own >= 4) w.Bits(0, 8);         // +0x200
        return w.ToArray();
    }

    private static void WriteEntityFields(TchTestBitWriter w, int mode)
    {
        if (mode == 0)
        {
            w.BitLongZero();
        }
        else if (mode == 1)
        {
            // 标本实测字段：bool 1 bit（type 0）
            w.BitLong8(1);
            w.InlineStr(Encoding.ASCII.GetBytes("标高注释在右侧"));
            w.BitShort8(0);
            w.Bit(true);
        }
        else if (mode == 6)
        {
            // 标本实测字段：int BitLong（type 6）
            w.BitLong8(1);
            w.InlineStr(Encoding.ASCII.GetBytes("标高注释在右侧"));
            w.BitShort8(6);
            w.BitLong8(1);
        }
        else if (mode == 999)
        {
            w.BitLong8(1);
            w.InlineStr(Encoding.ASCII.GetBytes("未知"));
            w.BitShort8(201);
        }
        else if (mode >= 1000)
        {
            int depth = mode - 1000;
            for (int i = 0; i < depth; i++)
            {
                w.BitLong8(1);
                w.InlineStr(Encoding.ASCII.GetBytes("nested"));
                w.BitShort8(100);
            }
            w.BitLongZero();
        }
        else
        {
            // 全类型覆盖：0/1/2/3/4/5/6/7/100 嵌套/101 串/200 double
            w.BitLong8(11);
            w.InlineStr(Encoding.ASCII.GetBytes("b")); w.BitShort8(0); w.Bit(true);
            w.InlineStr(Encoding.ASCII.GetBytes("c1")); w.BitShort8(1); w.Bits(1, 8);
            w.InlineStr(Encoding.ASCII.GetBytes("c2")); w.BitShort8(2); w.Bits(2, 8);
            w.InlineStr(Encoding.ASCII.GetBytes("uc")); w.BitShort8(3); w.Bits(3, 8);
            w.InlineStr(Encoding.ASCII.GetBytes("s")); w.BitShort8(4); w.BitShort8(4);
            w.InlineStr(Encoding.ASCII.GetBytes("us")); w.BitShort8(5); w.BitShort8(5);
            w.InlineStr(Encoding.ASCII.GetBytes("i")); w.BitShort8(6); w.BitLong8(6);
            w.InlineStr(Encoding.ASCII.GetBytes("ui")); w.BitShort8(7); w.BitLong8(7);
            w.InlineStr(Encoding.ASCII.GetBytes("nested")); w.BitShort8(100);
            w.BitLong8(1); w.InlineStr(Encoding.ASCII.GetBytes("inner")); w.BitShort8(0); w.Bit(false);
            w.InlineStr(Encoding.ASCII.GetBytes("str")); w.BitShort8(101); w.InlineStr(Encoding.ASCII.GetBytes("v"));
            w.InlineStr(Encoding.ASCII.GetBytes("d")); w.BitShort8(200); w.BitDouble(1.5);
        }
    }

    [Fact]
    public void Decode_Legacy_ReturnsAnchorTextHeightAndRotation()
    {
        TchTextGeom? g = TchElevationDecoder.Decode(
            BuildLegacy(layoutRotation: 0.25, textRotation: 0.5, paperHeight: 7.0, scale: 100.0), null);

        Assert.NotNull(g);
        Assert.Equal("12.345", g!.Text);
        Assert.Equal(10.0, g.X, 3);
        Assert.Equal(20.0, g.Y, 3);
        Assert.Equal(700.0, g.Height, 3);
        Assert.Equal(0.75, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyRotationNormalized_AndOverflowFailsClosed()
    {
        TchTextGeom? neg = TchElevationDecoder.Decode(BuildLegacy(layoutRotation: -0.5), null);
        Assert.NotNull(neg);
        Assert.Equal(2.0 * Math.PI - 0.5, neg!.RotationRad, 6);

        Assert.Null(TchElevationDecoder.Decode(
            BuildLegacy(layoutRotation: 1.0e308, textRotation: 1.0e308), null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(6)]
    public void Decode_LegacyOutOfRangeOwnVersion_ReturnsNull(int own)
    {
        Assert.Null(TchElevationDecoder.Decode(BuildLegacy(own: own), null));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(6)]
    public void Decode_LegacyObservedFieldTypes_Decoded(int mode)
    {
        TchTextGeom? g = TchElevationDecoder.Decode(BuildLegacy(fieldMode: mode), null);
        Assert.NotNull(g);
        Assert.Equal("12.345", g!.Text);
    }

    [Fact]
    public void Decode_LegacyAllFieldTypes_Decoded()
    {
        TchTextGeom? g = TchElevationDecoder.Decode(BuildLegacy(fieldMode: 2), null);
        Assert.NotNull(g);
        Assert.Equal("12.345", g!.Text);
    }

    [Fact]
    public void Decode_LegacyUnknownFieldType_ReturnsNull()
    {
        Assert.Null(TchElevationDecoder.Decode(BuildLegacy(fieldMode: 999), null));
    }

    [Fact]
    public void Decode_LegacyNestedEntityFields_AtDepthLimitDecoded_BeyondLimitFailsClosed()
    {
        TchTextGeom? ok = TchElevationDecoder.Decode(BuildLegacy(fieldMode: 1000 + 8), null);
        Assert.NotNull(ok);
        Assert.Equal("12.345", ok!.Text);

        Assert.Null(TchElevationDecoder.Decode(BuildLegacy(fieldMode: 1000 + 9), null));
        Assert.Null(TchElevationDecoder.Decode(BuildLegacy(fieldMode: 1000 + 32), null));
    }

    [Fact]
    public void Decode_LegacyFlagsOptionalDoubles_Decoded()
    {
        TchTextGeom? g = TchElevationDecoder.Decode(BuildLegacy(flags: 12), null);
        Assert.NotNull(g);
        Assert.Equal("12.345", g!.Text);
        Assert.Equal(10.0, g.X, 3);
        Assert.Equal(20.0, g.Y, 3);
        Assert.Equal(350.0, g.Height, 3);
        Assert.Equal(0.0, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyOwn4TrailingByte_Decoded()
    {
        TchTextGeom? g = TchElevationDecoder.Decode(BuildLegacy(own: 4), null);
        Assert.NotNull(g);
        Assert.Equal("12.345", g!.Text);
    }

    [Theory]
    [InlineData(50)] // 0x32：bit5|bit4|bit1，4/8 位未置位
    [InlineData(54)] // 0x36：含 bit2(4)
    [InlineData(58)] // 0x3A：含 bit3(8)
    public void Decode_LegacyUnknownFlagsBits_PreserveFieldAlignment(int flags)
    {
        TchTextGeom? g = TchElevationDecoder.Decode(
            BuildLegacy(flags: flags, layoutRotation: 0.25, textRotation: 0.5), null);

        Assert.NotNull(g);
        Assert.Equal("12.345", g!.Text);
        Assert.Equal(10.0, g.X, 3);
        Assert.Equal(20.0, g.Y, 3);
        Assert.Equal(350.0, g.Height, 3);
        Assert.Equal(0.75, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyTruncatedBeforeFlagsByte_ReturnsNull()
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(100.0);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(3, 8);
        w.BitDouble(3.5);
        w.BitDouble(0.0);
        w.BitShort8(7);
        w.Bits(3, 8); // own 后即截断（无 flags 字节）
        Assert.Null(TchElevationDecoder.Decode(w.ToArray(), null));
    }

    [Fact]
    public void Decode_LegacyTruncatedPrefixes_ReturnsNull()
    {
        byte[] full = BuildLegacy();
        for (int len = 0; len < full.Length; len++)
            Assert.Null(TchElevationDecoder.Decode(full[..len], null));
    }

    [Fact]
    public void Decode_LegacyNonFiniteValues_ReturnsNull()
    {
        Assert.Null(TchElevationDecoder.Decode(BuildLegacy(x: double.NaN), null));
        Assert.Null(TchElevationDecoder.Decode(BuildLegacy(y: double.PositiveInfinity), null));
        Assert.Null(TchElevationDecoder.Decode(BuildLegacy(paperHeight: double.NaN), null));
        Assert.Null(TchElevationDecoder.Decode(BuildLegacy(paperHeight: 0.0), null));
        Assert.Null(TchElevationDecoder.Decode(BuildLegacy(textRotation: double.NaN), null));
    }

    [Fact]
    public void Decode_LegacyV6StreamContainer_ReadsStringsFromTextStream()
    {
        var main = new TchTestBitWriter();
        main.Bits(6, 8);
        main.BitDouble(50.0);
        main.BitDouble(0.25);
        main.Bits(0, 8);
        main.BitLongZero();
        main.Bits(3, 8);
        main.BitDouble(3.5);
        main.BitDouble(0.0);
        main.BitShort8(7);
        main.Bits(3, 8);
        main.Bits(0, 8);
        main.RawDouble(30.0);
        main.RawDouble(40.0);
        main.BitDouble(3.0);
        main.BitDouble(-1000.0);
        main.Bits(7, 8);
        main.RawDouble(0.0); main.RawDouble(0.0);
        main.RawDouble(0.0); main.RawDouble(0.0);
        var text = new TchTestBitWriter();
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str("StreamElevation\0");
        text.Utf16Str("");

        TchTextGeom? g = TchElevationDecoder.Decode(main.ToArray(), text.ToArray());

        Assert.NotNull(g);
        Assert.Equal("StreamElevation", g!.Text);
        Assert.Equal(30.0, g.X, 3);
        Assert.Equal(40.0, g.Y, 3);
        Assert.Equal(175.0, g.Height, 3);
        Assert.Equal(0.25, g.RotationRad, 6);
    }

    private static string EncV8(string target, int y = 0xdf, int xor = 0x09)
    {
        string u = "A" + target[0] + "B" + target.Substring(1);
        var sb = new StringBuilder();
        foreach (char ch in u)
        {
            int w = (ch ^ xor) & 0xffff;
            sb.Append((char)(y + w / 26)).Append((char)(y + w % 26));
        }
        return sb.ToString();
    }

    private static string EncV10(string target, int y = 0x76, int xor = 0x00)
    {
        string u = "AB" + target[0] + "C" + target.Substring(1);
        var sb = new StringBuilder();
        foreach (char ch in u)
        {
            int w = (ch ^ xor) & 0xffff;
            sb.Append((char)(y + w / 26)).Append((char)(y + w % 26));
        }
        return sb.ToString();
    }

    private const string Guid1 = "{B57091A6-F071-40A1-90B5-CF05B09C431A}";
    private const string Guid2 = "{2143F26C-50DE-40D1-8DC1-33A8F24F5E74}";

    private static (byte[] main, byte[] text) BuildStream(
        int ver = 10, int ver18 = 0x11, Func<string, string>? enc = null,
        double layoutRotation = 0.25, double textRotation = 0.5,
        string text = "12.345", double x = 10.0, double y = 20.0,
        double height = 3.5, double scale = 100.0, int flags = 0,
        int fieldType = 0, string tbf = "0")
    {
        enc ??= s => EncV8(s);
        var main = new TchTestBitWriter();
        main.Bits((ulong)ver, 8);
        main.Bits((ulong)ver18, 8);
        main.BitLong8(1);
        main.BitShort8(fieldType);
        if (fieldType == 0) main.Bit(true);
        else if (fieldType == 200) main.BitDouble(0.0);
        main.Bits(4, 8); // TDbSymbWithText new
        main.Bits((ulong)ver18, 8);
        main.Bits(5, 8); // TDbSymbElevation new
        main.Bits((ulong)ver18, 8);
        main.RawDouble(x);
        main.RawDouble(y);
        main.RawDouble(0.0); main.RawDouble(0.0);
        main.RawDouble(0.0); main.RawDouble(0.0);

        var t = new TchTestBitWriter();
        t.Utf16Str(Guid1);
        t.Utf16Str(enc(scale.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        t.Utf16Str(enc(layoutRotation.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        t.Utf16Str(enc(tbf));
        t.Utf16Str("标高注释在右侧");
        t.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        t.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        t.Utf16Str(Guid2);
        t.Utf16Str("0");
        t.Utf16Str(enc(height.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        t.Utf16Str(enc(textRotation.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        t.Utf16Str(enc("7"));
        t.Utf16Str(enc(flags.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        t.Utf16Str(text);
        t.Utf16Str(enc("3.0"));
        if ((flags & 4) != 0) t.Utf16Str(enc("0.5"));
        if ((flags & 8) != 0) t.Utf16Str(enc("0.7"));
        t.Utf16Str(enc("-1000"));
        t.Utf16Str(enc("7"));
        t.Utf16Str("");
        t.Utf16Str(enc("0"));
        return (main.ToArray(), t.ToArray());
    }

    [Fact]
    public void Decode_V8Encrypted_AnchorTextHeightRotation()
    {
        var (main, text) = BuildStream(10, 0x11, s => EncV8(s), layoutRotation: 5.7667, textRotation: 0.0);

        TchTextGeom? g = TchElevationDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("12.345", g!.Text);
        Assert.Equal(10.0, g.X, 3);
        Assert.Equal(20.0, g.Y, 3);
        Assert.Equal(350.0, g.Height, 3);
        Assert.Equal(5.7667, g.RotationRad, 3);
    }

    [Fact]
    public void Decode_V10Encrypted_FullPathDecoded()
    {
        var (main, text) = BuildStream(11, 0x12, s => EncV10(s),
            layoutRotation: 0.25, textRotation: 0.5, scale: 200.0, height: 3.5);

        TchTextGeom? g = TchElevationDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("12.345", g!.Text);
        Assert.Equal(10.0, g.X, 3);
        Assert.Equal(20.0, g.Y, 3);
        Assert.Equal(700.0, g.Height, 3);
        Assert.Equal(0.75, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_V8Encrypted_OptionalFlagFields_Decoded()
    {
        var (main, text) = BuildStream(flags: 12);
        TchTextGeom? g = TchElevationDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Equal("12.345", g!.Text);
    }

    [Fact]
    public void Decode_V8Encrypted_FieldTypeDouble_Decoded()
    {
        var (main, text) = BuildStream(fieldType: 200);
        TchTextGeom? g = TchElevationDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Equal("12.345", g!.Text);
    }

    [Fact]
    public void Decode_V8Encrypted_NonZeroTbf_ReturnsNull()
    {
        var (main, text) = BuildStream(tbf: "1");
        Assert.Null(TchElevationDecoder.Decode(main, text));
    }

    [Fact]
    public void Decode_V8UnknownFieldType_ReturnsNull()
    {
        var (main, text) = BuildStream(fieldType: 201);
        Assert.Null(TchElevationDecoder.Decode(main, text));
    }

    [Fact]
    public void Decode_V8TruncatedMainOrText_ReturnsNull()
    {
        var (main, text) = BuildStream();
        Assert.Null(TchElevationDecoder.Decode(main, null));
        Assert.Null(TchElevationDecoder.Decode(main, Array.Empty<byte>()));
        for (int len = 0; len < main.Length; len++)
            Assert.Null(TchElevationDecoder.Decode(main[..len], text));
        for (int len = 1; len < text.Length; len++)
            Assert.Null(TchElevationDecoder.Decode(main, text[..len]));
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public void Decode_UnsupportedVer7or8_ReturnsNull(int ver)
    {
        Assert.Null(TchElevationDecoder.Decode(new byte[] { (byte)ver, 0x11, 0x00 }, null));
    }

    [Fact]
    public void Decode_StreamBadVer18_ReturnsNull()
    {
        var w = new TchTestBitWriter();
        w.Bits(10, 8);
        w.Bits(0x13, 8);
        Assert.Null(TchElevationDecoder.Decode(w.ToArray(), new byte[] { 0x00 }));
    }
}
