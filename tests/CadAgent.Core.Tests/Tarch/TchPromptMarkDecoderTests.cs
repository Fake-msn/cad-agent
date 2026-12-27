using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchPromptMarkDecoderTests
{
    private static void WriteShort(TchTestBitWriter w, int v)
    {
        if (v >= 0 && v <= 255) { w.BitShort8(v); return; }
        w.Bits(0, 2);
        w.Bits((ulong)(v & 0xff), 8);
        w.Bits((ulong)((v >> 8) & 0xff), 8);
    }

    private static byte[] BuildLegacy(
        int ver = 5, int own = 3, double scale = 150.0, double layout = 0.0,
        string text = "重叠墙体", double x = 15799.69, double y = 41199.69,
        int v158 = 0, int v15c = 0, double d180 = 40.0, double d188 = 40.0,
        double d190 = 0.0, int u198 = 14694, int fieldMode = 0)
    {
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        w.BitDouble(scale);
        w.BitDouble(layout);
        w.Bits(0, 8);
        WriteFields(w, fieldMode);
        w.Bits((ulong)own, 8);
        w.BitLong8((byte)v158);
        w.Bits((ulong)v15c, 8);
        w.InlineStr(Encoding.ASCII.GetBytes(text));
        w.RawDouble(x); w.RawDouble(y);
        w.BitDouble(d180); w.BitDouble(d188); w.BitDouble(d190);
        if (own > 2) WriteShort(w, u198);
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
    public void Decode_Legacy_DecodesTextPositionAndFields()
    {
        TchPromptMarkGeom? g = TchPromptMarkDecoder.Decode(BuildLegacy(text: "DuplicateWall"), null);

        Assert.NotNull(g);
        Assert.Equal("DuplicateWall", g!.Text);
        Assert.Equal(15799.69, g.X, 2);
        Assert.Equal(41199.69, g.Y, 2);
        Assert.Equal(525.0, g.Height, 2); // 3.5*150 默认纸面字高
        Assert.Equal(0.0, g.RotationRad, 6);
        Assert.Equal(0, g.V158);
        Assert.Equal(0, g.V15C);
        Assert.Equal(40.0, g.D180, 6);
        Assert.Equal(40.0, g.D188, 6);
        Assert.Equal(0.0, g.D190, 6);
        Assert.Equal(14694, g.U198);
        Assert.Equal(150.0, g.ScaleFactor, 6);
    }

    [Fact]
    public void Decode_LegacyOwn2_SkipsU198()
    {
        TchPromptMarkGeom? g = TchPromptMarkDecoder.Decode(
            BuildLegacy(own: 2, text: "Err", layout: 0.25), null);

        Assert.NotNull(g);
        Assert.Equal("Err", g!.Text);
        Assert.Equal(0, g.U198);
        Assert.Equal(0.25, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyV6StreamContainer_TrimsTrailingNul()
    {
        var main = new TchTestBitWriter();
        main.Bits(6, 8);
        main.BitDouble(250.0);
        main.BitDouble(0.0);
        main.Bits(0, 8);
        main.BitLongZero();
        main.Bits(3, 8);
        main.BitLong8(0);
        main.Bits(0, 8);
        main.RawDouble(10.0); main.RawDouble(20.0);
        main.BitDouble(40.0); main.BitDouble(40.0); main.BitDouble(0.0);
        WriteShort(main, 6592);
        var text = new TchTestBitWriter();
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str("重合的墙体\0");

        TchPromptMarkGeom? g = TchPromptMarkDecoder.Decode(main.ToArray(), text.ToArray());

        Assert.NotNull(g);
        Assert.Equal("重合的墙体", g!.Text);
        Assert.Equal(10.0, g.X, 3);
        Assert.Equal(20.0, g.Y, 3);
        Assert.Equal(875.0, g.Height, 2);
        Assert.Equal(6592, g.U198);
    }

    [Fact]
    public void Decode_LegacyFieldTableUnknown_ReturnsNull()
    {
        Assert.Null(TchPromptMarkDecoder.Decode(BuildLegacy(fieldMode: 999), null));
    }

    [Fact]
    public void Decode_LegacyTruncatedPrefixes_ReturnsNull()
    {
        byte[] full = BuildLegacy(text: "X");
        for (int len = 0; len < full.Length; len++)
            Assert.Null(TchPromptMarkDecoder.Decode(full[..len], null));
    }

    [Fact]
    public void Decode_InvalidOrNonFinite_ReturnsNull()
    {
        Assert.Null(TchPromptMarkDecoder.Decode(BuildLegacy(own: 1), null));
        Assert.Null(TchPromptMarkDecoder.Decode(BuildLegacy(own: 4), null));
        Assert.Null(TchPromptMarkDecoder.Decode(BuildLegacy(x: double.NaN), null));
        Assert.Null(TchPromptMarkDecoder.Decode(BuildLegacy(y: double.PositiveInfinity), null));
        Assert.Null(TchPromptMarkDecoder.Decode(BuildLegacy(d180: double.NaN), null));
        Assert.Null(TchPromptMarkDecoder.Decode(BuildLegacy(layout: double.NaN), null));
        Assert.Null(TchPromptMarkDecoder.Decode(Array.Empty<byte>(), null));
    }

    [Theory]
    [InlineData(7)]
    [InlineData(10)]
    public void Decode_StreamGenerationFailClosed_ReturnsNull(int ver)
    {
        Assert.Null(TchPromptMarkDecoder.Decode(new byte[] { (byte)ver, 0x11, 0x00 }, new byte[] { 1, 2 }));
    }
}
