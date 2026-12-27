using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchNorthThumbDecoderTests
{
    private static byte[] BuildLegacy(
        int own = 1, double scale = 200.0, double layout = 0.0,
        double x = 58773.5, double y = -24332.6, double d168 = 12.0, double d170 = 1.55,
        double v180 = 5.0, int u188 = 7, string text = "", double p198x = 0.0, double p198y = 0.0,
        int fieldMode = 0)
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(layout);
        w.Bits(0, 8);
        if (fieldMode == 0) w.BitLongZero();
        else { w.BitLong8(1); w.InlineStr(Encoding.ASCII.GetBytes("bad")); w.BitShort8(201); }
        w.Bits((ulong)own, 8);
        w.RawDouble(x); w.RawDouble(y);
        w.BitDouble(d168); w.BitDouble(d170);
        if (own >= 2)
        {
            w.BitDouble(v180);
            w.BitShort8(u188);
            w.InlineStr(Encoding.ASCII.GetBytes(text));
            w.RawDouble(p198x); w.RawDouble(p198y);
        }
        return w.ToArray();
    }

    [Fact]
    public void Decode_LegacyOwn1_AppliesDefaults()
    {
        TchNorthThumbGeom? g = TchNorthThumbDecoder.Decode(BuildLegacy(), null);

        Assert.NotNull(g);
        Assert.Equal(1, g!.OwnVersion);
        Assert.Equal(58773.5, g.X, 3);
        Assert.Equal(-24332.6, g.Y, 3);
        Assert.Equal(12.0, g.D168, 6);
        Assert.Equal(1.55, g.D170, 6);
        Assert.Equal(5.0, g.V180, 6);
        Assert.Equal(7, g.U188);
        Assert.Equal("", g.Text);
        Assert.Null(g.P198X);
        Assert.Null(g.P198Y);
        Assert.Equal(200.0, g.ScaleFactor, 6);
        Assert.Equal(0.0, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyOwn2_DecodesTrailingFields()
    {
        TchNorthThumbGeom? g = TchNorthThumbDecoder.Decode(
            BuildLegacy(own: 2, v180: 8.5, u188: 9, text: "N", p198x: 1.5, p198y: 2.5, layout: 0.5), null);

        Assert.NotNull(g);
        Assert.Equal(2, g!.OwnVersion);
        Assert.Equal(8.5, g.V180, 6);
        Assert.Equal(9, g.U188);
        Assert.Equal("N", g.Text);
        Assert.Equal(1.5, g.P198X!.Value, 6);
        Assert.Equal(2.5, g.P198Y!.Value, 6);
        Assert.Equal(0.5, g.RotationRad, 6);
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
        double scale = 100.0, double layout = 0.0,
        double x = 100828.75, double y = 118414.58,
        double d168 = 12.0, double d170 = 1.9884, double v180 = 5.0, int u188 = 7,
        string text0 = "", double p198x = 0.0, double p198y = 0.0,
        int own = 3, string tbf = "0")
    {
        enc ??= s => EncV8(s);
        string N(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var main = new TchTestBitWriter();
        main.Bits((ulong)ver, 8);
        main.Bits((ulong)ver18, 8);
        main.BitLongZero();
        main.Bits((ulong)own, 8);
        main.Bits((ulong)ver18, 8);
        main.RawDouble(x); main.RawDouble(y);
        main.RawDouble(p198x); main.RawDouble(p198y);

        var t = new TchTestBitWriter();
        t.Utf16Str(Guid1);
        t.Utf16Str(enc(N(scale)));
        t.Utf16Str(enc(N(layout)));
        t.Utf16Str(enc(tbf));
        t.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        t.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        t.Utf16Str(Guid2);
        t.Utf16Str(enc("0"));
        t.Utf16Str(enc(N(d168)));
        t.Utf16Str(enc(N(d170)));
        t.Utf16Str(enc(N(v180)));
        t.Utf16Str(enc(N(u188)));
        t.Utf16Str(text0);
        return (main.ToArray(), t.ToArray());
    }

    [Fact]
    public void Decode_V8Stream_DecodesAngleAndFields()
    {
        var (main, text) = BuildStream();

        TchNorthThumbGeom? g = TchNorthThumbDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(3, g!.OwnVersion);
        Assert.Equal(100828.75, g.X, 2);
        Assert.Equal(118414.58, g.Y, 2);
        Assert.Equal(12.0, g.D168, 6);
        Assert.Equal(1.9884, g.D170, 6);
        Assert.Equal(5.0, g.V180, 6);
        Assert.Equal(7, g.U188);
        Assert.Equal("", g.Text);
        Assert.Equal(0.0, g.P198X!.Value, 6);
        Assert.Equal(100.0, g.ScaleFactor, 6);
    }

    [Fact]
    public void Decode_V10StreamWithText_TrimsNulAndLayoutRotation()
    {
        var (main, text) = BuildStream(11, 0x12, s => EncV10(s), layout: 0.25, text0: "N\0");

        TchNorthThumbGeom? g = TchNorthThumbDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("N", g!.Text);
        Assert.Equal(0.25, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_StreamErrorPaths_ReturnNull()
    {
        var (main, text) = BuildStream();
        Assert.Null(TchNorthThumbDecoder.Decode(main, null));
        Assert.Null(TchNorthThumbDecoder.Decode(main, Array.Empty<byte>()));
        var (mTbf, tTbf) = BuildStream(tbf: "1");
        Assert.Null(TchNorthThumbDecoder.Decode(mTbf, tTbf));
        var (mV, tV) = BuildStream(ver18: 0x13);
        Assert.Null(TchNorthThumbDecoder.Decode(mV, tV));
        var (mOwn, tOwn) = BuildStream(own: 2);
        Assert.Null(TchNorthThumbDecoder.Decode(mOwn, tOwn));
        for (int len = 0; len < main.Length; len++)
            Assert.Null(TchNorthThumbDecoder.Decode(main[..len], text));
        for (int len = 1; len < text.Length; len++)
            Assert.Null(TchNorthThumbDecoder.Decode(main, text[..len]));
    }

    [Fact]
    public void Decode_LegacyInvalidOrNonFinite_ReturnsNull()
    {
        Assert.Null(TchNorthThumbDecoder.Decode(BuildLegacy(own: 3), null));
        Assert.Null(TchNorthThumbDecoder.Decode(BuildLegacy(x: double.NaN), null));
        Assert.Null(TchNorthThumbDecoder.Decode(BuildLegacy(d168: double.NaN), null));
        Assert.Null(TchNorthThumbDecoder.Decode(BuildLegacy(layout: double.NaN), null));
        Assert.Null(TchNorthThumbDecoder.Decode(BuildLegacy(fieldMode: 1), null));
        Assert.Null(TchNorthThumbDecoder.Decode(Array.Empty<byte>(), null));
    }

    [Fact]
    public void Decode_LegacyTruncatedPrefixes_ReturnsNull()
    {
        byte[] full = BuildLegacy(own: 2, text: "N");
        for (int len = 0; len < full.Length; len++)
            Assert.Null(TchNorthThumbDecoder.Decode(full[..len], null));
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public void Decode_UnsupportedVer7or8_ReturnsNull(int ver)
    {
        Assert.Null(TchNorthThumbDecoder.Decode(new byte[] { (byte)ver, 0x11, 0x00 }, null));
    }
}
