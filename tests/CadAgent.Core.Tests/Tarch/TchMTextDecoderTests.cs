using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchMTextDecoderTests
{
    private static byte[] BuildLegacyBase(
        int own = 1, double m1 = 3.0, double m2 = 4.0,
        double scale = 100.0, string text = "Line1\nLine2",
        double x = 10.0, double y = 20.0, double height = 3.5, double rot = 0.25)
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(2, 8); // TDbText own ver2
        w.InlineStr(Encoding.ASCII.GetBytes(text));
        w.BitDouble(x);
        w.BitDouble(y);
        w.BitDouble(0.0);
        w.BitDouble(height);
        w.BitDouble(rot);
        w.Bits(7, 8);
        w.Bits(0, 8);
        w.Bits((ulong)own, 8);
        if (own < 2)
        {
            w.BitDouble(m1);
            w.BitDouble(m2);
        }
        return w.ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void Decode_LegacyMTextOwn_ReturnsTextFieldAnchorHeightRotation(int own)
    {
        TchTextGeom? g = TchMTextDecoder.Decode(BuildLegacyBase(own: own), null);

        Assert.NotNull(g);
        Assert.Equal("Line1\nLine2", g!.Text);
        Assert.Equal(10.0, g.X, 3);
        Assert.Equal(20.0, g.Y, 3);
        Assert.Equal(350.0, g.Height, 3);
        Assert.Equal(0.25, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyOutOfRangeOwnVersion_ReturnsNull()
    {
        Assert.Null(TchMTextDecoder.Decode(BuildLegacyBase(own: 3), null));
        Assert.Null(TchMTextDecoder.Decode(BuildLegacyBase(own: 2), null)); // own=2 需文本流/新路
    }

    [Fact]
    public void Decode_LegacyTruncatedMTextOwnFields_ReturnsNull()
    {
        byte[] full = BuildLegacyBase(own: 1);
        Assert.Null(TchMTextDecoder.Decode(full[..^1], null));
        Assert.Null(TchMTextDecoder.Decode(full[..^4], null));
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

    private static (byte[] main, byte[] text) BuildStream(
        int ver = 10, int ver18 = 0x11, Func<string, string>? enc = null,
        int mtextOwn = 2, int mtextOwn18 = 0x11,
        string textValue = "Line1\nLine2", double x = 10.0, double y = 20.0,
        double height = 3.5, double rot = 0.25)
    {
        enc ??= s => EncV8(s);
        string N(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var main = new TchTestBitWriter();
        main.Bits((ulong)ver, 8);
        main.Bits((ulong)ver18, 8);
        main.BitLongZero();
        main.Bits(4, 8); // TDbText ver2>=3 新路
        main.Bits((ulong)ver18, 8);
        main.BitDouble(y); // 密路 (Y, Z, X)
        main.BitDouble(0.0);
        main.BitDouble(x);
        main.Bits((ulong)mtextOwn, 8);
        if (mtextOwn >= 2) main.Bits((ulong)mtextOwn18, 8);

        var t = new TchTestBitWriter();
        t.Utf16Str(Guid1);
        t.Utf16Str(enc(N(100.0))); // d8
        t.Utf16Str(enc(N(0.0)));   // d10
        t.Utf16Str(enc("0"));      // tbf
        t.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        t.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        t.Utf16Str("{2143F26C-50DE-40D1-8DC1-33A8F24F5E74}");
        t.Utf16Str(enc("0.0"));
        t.Utf16Str(textValue);
        t.Utf16Str(enc(N(height)));
        t.Utf16Str(enc(N(rot)));
        t.Utf16Str(enc("7"));
        t.Utf16Str(enc("0"));
        if (mtextOwn >= 2)
        {
            t.Utf16Str(enc(N(3.0)));
            t.Utf16Str(enc(N(4.0)));
        }
        return (main.ToArray(), t.ToArray());
    }

    [Fact]
    public void Decode_V8Encrypted_MTextOwn2Decoded()
    {
        var (main, text) = BuildStream(10, 0x11, s => EncV8(s));

        TchTextGeom? g = TchMTextDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("Line1\nLine2", g!.Text);
        Assert.Equal(10.0, g.X, 3);
        Assert.Equal(20.0, g.Y, 3);
        Assert.Equal(350.0, g.Height, 3);
        Assert.Equal(0.25, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_V10Encrypted_MTextOwn2Decoded()
    {
        var (main, text) = BuildStream(11, 0x12, s => EncV10(s), mtextOwn18: 0x12);

        TchTextGeom? g = TchMTextDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("Line1\nLine2", g!.Text);
        Assert.Equal(10.0, g.X, 3);
        Assert.Equal(20.0, g.Y, 3);
        Assert.Equal(350.0, g.Height, 3);
    }

    [Fact]
    public void Decode_StreamOutOfRangeOwnOrBadOwn18_ReturnsNull()
    {
        var (main3, text3) = BuildStream(mtextOwn: 3);
        Assert.Null(TchMTextDecoder.Decode(main3, text3));

        var (mainBad, textBad) = BuildStream(mtextOwn18: 0x13);
        Assert.Null(TchMTextDecoder.Decode(mainBad, textBad));
    }

    [Fact]
    public void Decode_StreamTruncatedMTextOwnFields_ReturnsNull()
    {
        var (main, text) = BuildStream();
        Assert.Null(TchMTextDecoder.Decode(main, null));
        Assert.Null(TchMTextDecoder.Decode(main, Array.Empty<byte>()));
        Assert.Null(TchMTextDecoder.Decode(main[..^1], text));
        for (int len = 1; len < text.Length; len++)
            Assert.Null(TchMTextDecoder.Decode(main, text[..len]));
    }
}
