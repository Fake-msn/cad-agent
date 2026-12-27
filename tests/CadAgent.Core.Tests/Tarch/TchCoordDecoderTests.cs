using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchCoordDecoderTests
{
    private static byte[] BuildLegacy(
        int ver = 5, int own = 4, double scale = 300.0, double layout = 0.0,
        double paper = 3.5, double textRotation = 0.0,
        int b178 = 0x30, int b179 = 0,
        double x = 17065.62898806462, double y = 30280.211447602014,
        double bx = 100.0, double by = 200.0,
        int c8 = 0, double d1d0 = -1000.0, double d1d8 = 100000.0,
        int f8 = 0, double p1e0x = 11.0, double p1e0y = 22.0, string textNumber = "",
        int fieldMode = 0)
    {
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        w.BitDouble(scale);
        w.BitDouble(layout);
        w.Bits(0, 8);
        WriteFields(w, fieldMode);
        w.Bits(3, 8);
        w.BitDouble(paper);
        w.BitDouble(textRotation);
        w.BitShort8(7);
        w.Bits((ulong)own, 8);
        w.Bits((ulong)b178, 8);
        w.Bits((ulong)b179, 8);
        w.RawDouble(x); w.RawDouble(y);
        w.RawDouble(x); w.RawDouble(y);
        w.RawDouble(bx); w.RawDouble(by);
        if (own > 2) w.Bits((ulong)c8, 8);
        if (own >= 4) w.BitDouble(d1d0);
        if (own >= 5) w.BitDouble(d1d8);
        if (own >= 6)
        {
            w.Bits((ulong)f8, 8);
            w.RawDouble(p1e0x); w.RawDouble(p1e0y);
            w.InlineStr(Encoding.ASCII.GetBytes(textNumber));
        }
        return w.ToArray();
    }

    private static void WriteFields(TchTestBitWriter w, int mode)
    {
        if (mode == 0) { w.BitLongZero(); return; }
        w.BitLong8(1);
        w.InlineStr(Encoding.ASCII.GetBytes("bad"));
        w.BitShort8(201);
    }

    [Fact]
    public void Decode_Legacy_FormatsXYTextsAndFields()
    {
        TchCoordGeom? g = TchCoordDecoder.Decode(BuildLegacy(), null);

        Assert.NotNull(g);
        Assert.Equal(4, g!.OwnVersion);
        Assert.Equal(0x30, g.B178);
        Assert.Equal(0, g.B179);
        Assert.False(g.IsAB);
        Assert.Equal(3, g.Precision);
        Assert.Equal(17065.628988, g.P198X, 6);
        Assert.Equal(30280.211448, g.P198Y, 6);
        Assert.Equal(100.0, g.P1B0X, 3);
        Assert.Equal(200.0, g.P1B0Y, 3);
        Assert.Equal(0, g.C8);
        Assert.Equal(-1000.0, g.D1D0, 6);
        Assert.Equal(100000.0, g.D1D8, 6);
        Assert.Equal("", g.TextNumber);
        Assert.Equal("X=17065.629", g.Text1);
        Assert.Equal("Y=30280.211", g.Text2);
        Assert.Equal(2, g.Texts.Count);
        Assert.Equal(1050.0, g.Texts[0].Height, 3);
        Assert.Equal(100.0, g.Texts[0].X, 3);
        Assert.Equal(725.0, g.Texts[0].Y, 3); // 拐点 + 0.5h
        Assert.Equal(100.0, g.Texts[1].X, 3);
        Assert.Equal(-325.0, g.Texts[1].Y, 3);
        Assert.Equal(0.0, g.Texts[1].RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyIsABAndPrecision_FormatsATextsAndRotation()
    {
        TchCoordGeom? g = TchCoordDecoder.Decode(
            BuildLegacy(b178: 0x21, b179: 2, layout: 0.25, textRotation: 0.5,
                x: -12.346, y: 678.904, bx: 0.0, by: 0.0), null);

        Assert.NotNull(g);
        Assert.True(g!.IsAB);
        Assert.Equal(2, g.Precision);
        Assert.Equal(2, g.B179);
        Assert.Equal("A=-12.35", g.Text1);
        Assert.Equal("B=678.90", g.Text2);
        Assert.Equal(0.75, g.Texts[0].RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyOwn2_UsesDefaults()
    {
        TchCoordGeom? g = TchCoordDecoder.Decode(
            BuildLegacy(own: 2, c8: 9, f8: 5, p1e0x: 77.0, textNumber: "ignored"), null);

        Assert.NotNull(g);
        Assert.Equal(0, g!.C8);
        Assert.Equal(-1000.0, g.D1D0, 6);
        Assert.Equal(100000.0, g.D1D8, 6);
        Assert.Equal(0, g.F8);
        Assert.Null(g.P1E0X);
        Assert.Equal("", g.TextNumber);
        Assert.Equal("X=17065.629", g.Text1);
    }

    [Fact]
    public void Decode_LegacyOwn3_ReadsC8WithDefaults()
    {
        TchCoordGeom? g = TchCoordDecoder.Decode(
            BuildLegacy(own: 3, c8: 6, d1d0: -500.0, d1d8: 123.0), null);

        Assert.NotNull(g);
        Assert.Equal(3, g!.OwnVersion);
        Assert.Equal(6, g.C8);
        Assert.Equal(-1000.0, g.D1D0, 6);
        Assert.Equal(100000.0, g.D1D8, 6);
        Assert.Equal(0, g.F8);
        Assert.Null(g.P1E0X);
        Assert.Equal("", g.TextNumber);
    }

    [Fact]
    public void Decode_LegacyOwn5_ReadsD1D0AndD1D8WithoutTrailingFields()
    {
        TchCoordGeom? g = TchCoordDecoder.Decode(
            BuildLegacy(own: 5, c8: 2, d1d0: -500.0, d1d8: 123.0,
                f8: 5, p1e0x: 77.0, textNumber: "ignored"), null);

        Assert.NotNull(g);
        Assert.Equal(5, g!.OwnVersion);
        Assert.Equal(2, g.C8);
        Assert.Equal(-500.0, g.D1D0, 6);
        Assert.Equal(123.0, g.D1D8, 6);
        Assert.Equal(0, g.F8);
        Assert.Null(g.P1E0X);
        Assert.Equal("", g.TextNumber);
    }

    [Fact]
    public void Decode_LegacyOwn6_DecodesTrailingFields()
    {
        TchCoordGeom? g = TchCoordDecoder.Decode(
            BuildLegacy(own: 6, c8: 1, d1d0: -500.0, d1d8: 123.0,
                f8: 5, p1e0x: 11.0, p1e0y: 22.0, textNumber: "X=1"), null);

        Assert.NotNull(g);
        Assert.Equal(1, g!.C8);
        Assert.Equal(-500.0, g.D1D0, 6);
        Assert.Equal(123.0, g.D1D8, 6);
        Assert.Equal(5, g.F8);
        Assert.Equal(11.0, g.P1E0X!.Value, 6);
        Assert.Equal(22.0, g.P1E0Y!.Value, 6);
        Assert.Equal("X=1", g.TextNumber);
        Assert.Equal("X=17065.629", g.Text1);
    }

    [Fact]
    public void Decode_LegacyFieldTableUnknown_ReturnsNull()
    {
        Assert.Null(TchCoordDecoder.Decode(BuildLegacy(fieldMode: 999), null));
    }

    [Fact]
    public void Decode_LegacyTruncatedPrefixes_ReturnsNull()
    {
        byte[] full = BuildLegacy(own: 6, textNumber: "X");
        for (int len = 0; len < full.Length; len++)
            Assert.Null(TchCoordDecoder.Decode(full[..len], null));
    }

    [Fact]
    public void Decode_LegacyInvalidOrNonFinite_ReturnsNull()
    {
        Assert.Null(TchCoordDecoder.Decode(BuildLegacy(own: 1), null));
        Assert.Null(TchCoordDecoder.Decode(BuildLegacy(own: 7), null));
        Assert.Null(TchCoordDecoder.Decode(BuildLegacy(x: double.NaN), null));
        Assert.Null(TchCoordDecoder.Decode(BuildLegacy(y: double.PositiveInfinity), null));
        Assert.Null(TchCoordDecoder.Decode(BuildLegacy(bx: double.NaN), null));
        Assert.Null(TchCoordDecoder.Decode(BuildLegacy(paper: double.NaN), null));
        Assert.Null(TchCoordDecoder.Decode(BuildLegacy(paper: 0.0), null));
        Assert.Null(TchCoordDecoder.Decode(BuildLegacy(layout: double.NaN), null));
        Assert.Null(TchCoordDecoder.Decode(Array.Empty<byte>(), null));
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(10)]
    public void Decode_StreamGenerationFailClosed_ReturnsNull(int ver)
    {
        Assert.Null(TchCoordDecoder.Decode(new byte[] { (byte)ver, 0x11, 0x00 }, new byte[] { 1, 2, 3 }));
    }
}
