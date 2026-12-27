using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchDrawingNameDecoderTests
{
    private static byte[] BuildLegacy(
        int version = 3, double layoutRotation = 0.0, double textRotation = 0.0,
        string name = "Plan", string scale = "1:100", double height = 7.0,
        double centerX = 10.0, double centerY = 20.0)
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(100.0);
        w.BitDouble(layoutRotation);
        w.Bits(0, 8);
        w.BitLongZero();
        w.BitShort8(version);
        w.BitDouble(0.0); w.BitDouble(0.0); w.BitDouble(0.0); // +0x150 首点
        w.InlineStr(Encoding.ASCII.GetBytes(name));
        w.InlineStr(Encoding.ASCII.GetBytes(scale));
        w.BitDouble(textRotation);
        w.BitDouble(height);
        w.BitDouble(5.0);
        w.BitDouble(0.7);
        w.BitDouble(0.6);
        w.Bit(true);
        w.BitShort8(1);
        w.BitShort8(7);
        w.BitDouble(centerX);
        w.BitDouble(centerY);
        w.BitDouble(0.0);
        return w.ToArray();
    }

    [Fact]
    public void Decode_Legacy_ReturnsCenterAnchorHeightAndRotation()
    {
        TchTextGeom? g = TchDrawingNameDecoder.Decode(
            BuildLegacy(layoutRotation: 0.25, textRotation: 0.5, height: 7.0), null);

        Assert.NotNull(g);
        Assert.Equal("Plan", g!.Text);
        Assert.Equal(10.0, g.X, 3);
        Assert.Equal(20.0, g.Y, 3);
        Assert.Equal(700.0, g.Height, 3);
        Assert.Equal(0.75, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyRotationNormalized_AndOverflowFailsClosed()
    {
        TchTextGeom? neg = TchDrawingNameDecoder.Decode(
            BuildLegacy(layoutRotation: -0.5), null);
        Assert.NotNull(neg);
        Assert.Equal(2.0 * Math.PI - 0.5, neg!.RotationRad, 6);

        Assert.Null(TchDrawingNameDecoder.Decode(
            BuildLegacy(layoutRotation: 1.0e308, textRotation: 1.0e308), null));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void Decode_LegacyOutOfRangeVersion_ReturnsNull(int version)
    {
        Assert.Null(TchDrawingNameDecoder.Decode(BuildLegacy(version: version), null));
    }

    [Fact]
    public void Decode_LegacyVersion2_Accepted()
    {
        TchTextGeom? g = TchDrawingNameDecoder.Decode(
            BuildLegacy(version: 2, layoutRotation: 0.25, height: 7.0), null);

        Assert.NotNull(g);
        Assert.Equal("Plan", g!.Text);
        Assert.Equal(10.0, g.X, 3);
        Assert.Equal(20.0, g.Y, 3);
        Assert.Equal(700.0, g.Height, 3);
        Assert.Equal(0.25, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyTruncatedPrefixes_ReturnsNull()
    {
        byte[] full = BuildLegacy();
        for (int len = 0; len < full.Length; len++)
            Assert.Null(TchDrawingNameDecoder.Decode(full[..len], null));
    }

    [Fact]
    public void Decode_LegacyNonFiniteValues_ReturnsNull()
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(100.0);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.BitShort8(3);
        w.BitDouble(0.0); w.BitDouble(0.0); w.BitDouble(0.0);
        w.InlineStr(Encoding.ASCII.GetBytes("Plan"));
        w.InlineStr(Array.Empty<byte>());
        w.BitDouble(0.0);
        w.BitDoubleRaw(double.NaN); // 字高 NaN
        w.BitDouble(5.0); w.BitDouble(0.7); w.BitDouble(0.6);
        w.Bit(true); w.BitShort8(1); w.BitShort8(7);
        w.BitDouble(1.0); w.BitDouble(2.0); w.BitDouble(0.0);
        Assert.Null(TchDrawingNameDecoder.Decode(w.ToArray(), null));
    }

    [Fact]
    public void Decode_LegacyNonFiniteCenter_ReturnsNull()
    {
        Assert.Null(TchDrawingNameDecoder.Decode(BuildLegacy(centerX: double.NaN), null));
        Assert.Null(TchDrawingNameDecoder.Decode(BuildLegacy(centerY: double.PositiveInfinity), null));
    }

    [Fact]
    public void Decode_LegacyV6StreamContainer_ReadsStringsFromTextStream()
    {
        var main = new TchTestBitWriter();
        main.Bits(6, 8);
        main.BitDouble(50.0);
        main.BitDouble(0.0);
        main.Bits(0, 8);
        main.BitLongZero();
        main.BitShort8(3);
        main.BitDouble(0.0); main.BitDouble(0.0); main.BitDouble(0.0);
        main.BitDouble(0.0); main.BitDouble(7.0); main.BitDouble(5.0); main.BitDouble(0.7); main.BitDouble(0.6);
        main.Bit(true);
        main.BitShort8(1);
        main.BitShort8(7);
        main.BitDouble(30.0); main.BitDouble(40.0); main.BitDouble(0.0);
        var text = new TchTestBitWriter();
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str("StreamPlan\0");
        text.Utf16Str("1:50");

        TchTextGeom? g = TchDrawingNameDecoder.Decode(main.ToArray(), text.ToArray());

        Assert.NotNull(g);
        Assert.Equal("StreamPlan", g!.Text);
        Assert.Equal(30.0, g.X, 3);
        Assert.Equal(40.0, g.Y, 3);
        Assert.Equal(350.0, g.Height, 3);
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
        int ver, int ver18, Func<string, string> enc,
        double layoutRotation, double textRotation,
        string name = "图名", double height = 7.0,
        double centerX = 10.0, double centerY = 20.0,
        int fieldType = 200)
    {
        var main = new TchTestBitWriter();
        main.Bits((ulong)ver, 8);
        main.Bits((ulong)ver18, 8);
        main.BitLong8(1);
        main.BitShort8(fieldType);
        if (fieldType == 200) main.BitDouble(0.0);
        main.BitShort8(4); // own version
        main.Bits((ulong)ver18, 8);
        main.BitDouble(0.0); main.BitDouble(0.0); main.BitDouble(0.0); // 首点
        main.BitDouble(centerY); // 流内顺序 (Y, Z, X)
        main.BitDouble(0.0);
        main.BitDouble(centerX);

        var text = new TchTestBitWriter();
        text.Utf16Str(Guid1);
        text.Utf16Str(enc("50.0"));
        text.Utf16Str(enc(layoutRotation.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        text.Utf16Str(enc("0"));
        text.Utf16Str("线下文字页宽");
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str(Guid2);
        text.Utf16Str(enc("0"));
        text.Utf16Str(name);
        text.Utf16Str("1:100");
        text.Utf16Str(enc(textRotation.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        text.Utf16Str(enc(height.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        text.Utf16Str(enc("5.0"));
        text.Utf16Str(enc("0.7"));
        text.Utf16Str(enc("0.6"));
        text.Utf16Str(enc("1.0"));
        text.Utf16Str(enc("1.0"));
        text.Utf16Str(enc("7.0"));
        return (main.ToArray(), text.ToArray());
    }

    [Fact]
    public void Decode_V8Encrypted_CenterYzxRotationAndHeight()
    {
        var (main, text) = BuildStream(10, 0x11, s => EncV8(s), layoutRotation: 5.7667, textRotation: 0.0);

        TchTextGeom? g = TchDrawingNameDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("图名", g!.Text);
        Assert.Equal(10.0, g.X, 3);   // X = 第 3 值
        Assert.Equal(20.0, g.Y, 3);   // Y = 第 1 值
        Assert.Equal(350.0, g.Height, 3);
        Assert.Equal(5.7667, g.RotationRad, 3);
    }

    [Fact]
    public void Decode_V10Encrypted_FullPathDecoded()
    {
        var (main, text) = BuildStream(11, 0x12, s => EncV10(s), layoutRotation: 0.25, textRotation: 0.5);

        TchTextGeom? g = TchDrawingNameDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("图名", g!.Text);
        Assert.Equal(10.0, g.X, 3);
        Assert.Equal(20.0, g.Y, 3);
        Assert.Equal(350.0, g.Height, 3);
        Assert.Equal(0.75, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_V8UnknownFieldType_ReturnsNull()
    {
        var (main, text) = BuildStream(10, 0x11, s => EncV8(s), 0.0, 0.0, fieldType: 201);
        Assert.Null(TchDrawingNameDecoder.Decode(main, text));
    }

    [Fact]
    public void Decode_V8TruncatedMainOrText_ReturnsNull()
    {
        var (main, text) = BuildStream(10, 0x11, s => EncV8(s), 0.0, 0.0);
        Assert.Null(TchDrawingNameDecoder.Decode(main, null));
        for (int len = 0; len < main.Length; len++)
            Assert.Null(TchDrawingNameDecoder.Decode(main[..len], text));
        for (int len = 1; len < text.Length; len++)
            Assert.Null(TchDrawingNameDecoder.Decode(main, text[..len]));
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public void Decode_UnsupportedVer7or8_ReturnsNull(int ver)
    {
        Assert.Null(TchDrawingNameDecoder.Decode(new byte[] { (byte)ver, 0x11, 0x00 }, null));
    }
}
