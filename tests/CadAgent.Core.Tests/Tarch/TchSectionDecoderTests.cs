using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchSectionDecoderTests
{
    private static byte[] BuildLegacy(
        int own = 1, byte flag = 1, double scale = 150.0, double layoutRotation = 0.0,
        double paperHeight = 3.5, string text = "1",
        (double X, double Y)[]? points = null,
        double x1 = 10.0, double y1 = 20.0, double x2 = 110.0, double y2 = 20.0)
    {
        points ??= new[] { (0.0, 0.0), (100.0, 0.0) };
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(layoutRotation);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(3, 8);
        w.BitDouble(paperHeight);
        w.BitDouble(0.0);
        w.BitShort8(7);
        w.Bits((ulong)own, 8);
        w.Bits(flag, 8);
        w.BitDouble(Math.PI / 2.0); // d210
        w.Bits((ulong)points.Length, 8);
        foreach (var (px, py) in points) { w.RawDouble(px); w.RawDouble(py); }
        w.InlineStr(Encoding.ASCII.GetBytes(text));
        w.RawDouble(x1); w.RawDouble(y1);
        w.RawDouble(x2); w.RawDouble(y2);
        if (own >= 2)
        {
            w.InlineStr(Array.Empty<byte>()); // text2
            w.RawDouble(0); w.RawDouble(0);    // idx1
            w.RawDouble(0); w.RawDouble(0);    // idx2
            w.BitDouble(3.5);                 // d290
            w.BitShort8(0);                    // ushort
            w.BitDouble(-1000.0);              // d298
            w.BitDouble(0.0);                  // d2a8
        }
        return w.ToArray();
    }

    [Fact]
    public void Decode_Legacy_ReturnsTextAndTwoEndLocations()
    {
        TchSectionGeom? g = TchSectionDecoder.Decode(
            BuildLegacy(text: "2", x1: -5762.09, y1: 33524.69, x2: 92158.16, y2: 33517.22), null);

        Assert.NotNull(g);
        Assert.Equal("2", g!.Text);
        Assert.Equal(-5762.09, g.X1, 2);
        Assert.Equal(33524.69, g.Y1, 2);
        Assert.Equal(92158.16, g.X2, 2);
        Assert.Equal(33517.22, g.Y2, 2);
        Assert.Equal(525.0, g.Height, 3);
        Assert.Equal(0.0, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyOwn2_ParsesTrailingIndexFields()
    {
        TchSectionGeom? g = TchSectionDecoder.Decode(BuildLegacy(own: 2), null);
        Assert.NotNull(g);
        Assert.Equal("1", g!.Text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    [InlineData(7)]
    public void Decode_LegacyOutOfRangeOwnVersion_ReturnsNull(int own)
    {
        Assert.Null(TchSectionDecoder.Decode(BuildLegacy(own: own), null));
    }

    [Fact]
    public void Decode_LegacyTruncatedPrefixes_ReturnsNull()
    {
        byte[] full = BuildLegacy();
        for (int len = 0; len < full.Length; len++)
            Assert.Null(TchSectionDecoder.Decode(full[..len], null));
    }

    [Fact]
    public void Decode_LegacyNonFiniteOrInvalid_ReturnsNull()
    {
        Assert.Null(TchSectionDecoder.Decode(BuildLegacy(paperHeight: double.NaN), null));
        Assert.Null(TchSectionDecoder.Decode(BuildLegacy(paperHeight: 0.0), null));
        Assert.Null(TchSectionDecoder.Decode(BuildLegacy(x1: double.NaN), null));
        Assert.Null(TchSectionDecoder.Decode(BuildLegacy(points: new[] { (0.0, 0.0) }), null));
        Assert.Null(TchSectionDecoder.Decode(Array.Empty<byte>(), null));
    }

    [Fact]
    public void Decode_LegacyTruncatedBeforeFlagByte_ReturnsNull()
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(150.0);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(3, 8);
        w.BitDouble(3.5);
        w.BitDouble(0.0);
        w.BitShort8(7);
        w.Bits(1, 8); // own 后即截断（无 flag 字节）
        Assert.Null(TchSectionDecoder.Decode(w.ToArray(), null));
    }

    [Fact]
    public void Decode_LegacyV6StreamContainer_TrimsTrailingNul()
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
        main.Bits(1, 8); // own=1
        main.Bits(1, 8); // flag
        main.BitDouble(Math.PI / 2.0);
        main.Bits(2, 8);
        main.RawDouble(0.0); main.RawDouble(0.0);
        main.RawDouble(100.0); main.RawDouble(0.0);
        main.RawDouble(10.0); main.RawDouble(20.0);
        main.RawDouble(110.0); main.RawDouble(20.0);
        var text = new TchTestBitWriter();
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str("StreamSec\0");

        TchSectionGeom? g = TchSectionDecoder.Decode(main.ToArray(), text.ToArray());

        Assert.NotNull(g);
        Assert.Equal("StreamSec", g!.Text);
        Assert.Equal(10.0, g.X1, 3);
        Assert.Equal(20.0, g.Y1, 3);
        Assert.Equal(110.0, g.X2, 3);
        Assert.Equal(20.0, g.Y2, 3);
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

    private const string Guid1 = "{B57091A6-F071-40A1-90B5-CF05B09C431A}";

    private static (byte[] main, byte[] text) BuildStream(
        int ver = 10, int ver18 = 0x11, double scale = 50.0, double layout = 0.0,
        double paper = 5.0, string text1 = "1", byte flag = 1,
        double d210 = 0.0, double tailAngle = 0.0,
        (double X, double Y)[]? points = null,
        double x1 = 0.0, double y1 = 0.0, double x2 = 0.0, double y2 = 0.0,
        int own = 3, int own18 = 0x11)
    {
        points ??= new[] { (0.0, 0.0), (100.0, 0.0) };
        string N(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var main = new TchTestBitWriter();
        main.Bits((ulong)ver, 8);
        main.Bits((ulong)ver18, 8);
        main.BitLongZero();
        main.Bits(4, 8); // SymbWithText new
        main.Bits((ulong)ver18, 8);
        main.Bits((ulong)own, 8);
        main.Bits((ulong)own18, 8);
        foreach (var (px, py) in points) { main.RawDouble(px); main.RawDouble(py); }
        main.RawDouble(x1); main.RawDouble(y1);
        main.RawDouble(x2); main.RawDouble(y2);
        main.RawDouble(0); main.RawDouble(0); // idx1
        main.RawDouble(0); main.RawDouble(0); // idx2
        // list points none (lcnt=0)

        var t = new TchTestBitWriter();
        t.Utf16Str(Guid1);
        t.Utf16Str(EncV8(N(scale)));
        t.Utf16Str(EncV8(N(layout)));
        t.Utf16Str(EncV8("0"));
        t.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        t.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        t.Utf16Str("{2143F26C-50DE-40D1-8DC1-33A8F24F5E74}");
        t.Utf16Str("0");
        t.Utf16Str(EncV8(N(paper)));
        t.Utf16Str(EncV8("0"));
        t.Utf16Str(EncV8("7"));
        t.Utf16Str(EncV8(N(flag)));
        t.Utf16Str(EncV8(N(d210)));
        t.Utf16Str(EncV8(N(points.Length)));
        t.Utf16Str(text1);
        t.Utf16Str(""); // text2
        t.Utf16Str(EncV8("3.5"));
        t.Utf16Str(EncV8("0"));
        t.Utf16Str(EncV8("-1000"));
        t.Utf16Str(EncV8(N(tailAngle)));
        t.Utf16Str(EncV8("0")); // lcnt
        t.Utf16Str(EncV8("0"));
        t.Utf16Str(EncV8("0"));
        t.Utf16Str(EncV8("0"));
        t.Utf16Str(EncV8("0"));
        t.Utf16Str(EncV8("0"));
        return (main.ToArray(), t.ToArray());
    }

    [Fact]
    public void Decode_V8Stream_ZeroLocalOffsets_UsesDefaultEndLocations()
    {
        var (main, text) = BuildStream(ver: 10, ver18: 0x11, scale: 50.0, paper: 5.0, flag: 1,
            d210: 0.0, tailAngle: 0.0);

        TchSectionGeom? g = TchSectionDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("1", g!.Text);
        // 默认极距 = 字高(5*50=250) + 6*比例(300) = 550
        Assert.Equal(550.0, g.X1, 3);
        Assert.Equal(0.0, g.Y1, 3);
        Assert.Equal(650.0, g.X2, 3);
        Assert.Equal(0.0, g.Y2, 3);
        Assert.Equal(250.0, g.Height, 3);
    }

    [Fact]
    public void Decode_V8Stream_LocalOffsetsAddedToDefaults_AndLayoutRotation()
    {
        var (main, text) = BuildStream(layout: 0.25, flag: 1, x1: 1.0, y1: 2.0, x2: 3.0, y2: 4.0,
            d210: 0.0, tailAngle: 0.0, points: new[] { (0.0, 0.0), (100.0, 0.0) });

        TchSectionGeom? g = TchSectionDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(551.0, g!.X1, 3);
        Assert.Equal(2.0, g.Y1, 3);
        Assert.Equal(653.0, g.X2, 3);
        Assert.Equal(4.0, g.Y2, 3);
        Assert.Equal(0.25, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_V8Stream_FlagZero_DefaultDistanceHasNoExtraSpan()
    {
        var (main, text) = BuildStream(scale: 50.0, paper: 5.0, flag: 0, d210: 0.0, tailAngle: 0.0);

        TchSectionGeom? g = TchSectionDecoder.Decode(main, text);

        Assert.NotNull(g);
        // flag=0：极距 = 字高 250（无 6×比例 300 附加）
        Assert.Equal(250.0, g!.X1, 3);
        Assert.Equal(0.0, g.Y1, 3);
        Assert.Equal(350.0, g.X2, 3);
        Assert.Equal(0.0, g.Y2, 3);
    }

    [Fact]
    public void Decode_V8Stream_TailEndUsesTailAngleFieldNotHeadAngle()
    {
        var (main, text) = BuildStream(scale: 50.0, paper: 5.0, flag: 1,
            d210: 0.0, tailAngle: Math.PI / 2.0, points: new[] { (0.0, 0.0), (100.0, 0.0) });

        TchSectionGeom? g = TchSectionDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(550.0, g!.X1, 3); // 头端沿 d210=0 偏移 550
        Assert.Equal(0.0, g.Y1, 3);
        Assert.Equal(100.0, g.X2, 3); // 尾端沿 d298=π/2 偏移 550
        Assert.Equal(550.0, g.Y2, 3);
    }

    [Fact]
    public void Decode_StreamErrorPaths_ReturnNull()
    {
        var (main, text) = BuildStream();
        Assert.Null(TchSectionDecoder.Decode(main, null));
        Assert.Null(TchSectionDecoder.Decode(main, Array.Empty<byte>()));
        var (mOwn, tOwn) = BuildStream(own: 2);
        Assert.Null(TchSectionDecoder.Decode(mOwn, tOwn));
        var (mO18, tO18) = BuildStream(own18: 0x13);
        Assert.Null(TchSectionDecoder.Decode(mO18, tO18));
        var (mV, tV) = BuildStream(ver18: 0x13);
        Assert.Null(TchSectionDecoder.Decode(mV, tV));
        for (int len = 0; len < main.Length; len++)
            Assert.Null(TchSectionDecoder.Decode(main[..len], text));
        for (int len = 1; len < text.Length; len++)
            Assert.Null(TchSectionDecoder.Decode(main, text[..len]));
    }
}
