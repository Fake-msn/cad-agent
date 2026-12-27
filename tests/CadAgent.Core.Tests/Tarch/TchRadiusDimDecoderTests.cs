using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchRadiusDimDecoderTests
{
    private static byte[] BuildLegacy(
        int ver = 5, int own = 1, int flags = 0, double scale = 150.0, double layoutRotation = 0.0,
        double d188 = 10.0, double cx = 0.0, double cy = 0.0, double px = 100.0, double py = 0.0,
        string? customText = null, double? customX = null, double? customY = null)
    {
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        w.BitDouble(scale);
        w.BitDouble(layoutRotation);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits((ulong)own, 8);
        w.BitShort8(flags);
        w.BitDouble(d188);
        w.BitDouble(cx); w.BitDouble(cy); w.BitDouble(0.0);
        w.RawDouble(px); w.RawDouble(py);
        if ((flags & 4) != 0) w.InlineStr(Encoding.ASCII.GetBytes(customText ?? ""));
        if ((flags & 2) != 0) { w.RawDouble(customX ?? 0.0); w.RawDouble(customY ?? 0.0); }
        return w.ToArray();
    }

    [Fact]
    public void Decode_LegacyDefaultText_RadiusPositionHeightRotation()
    {
        TchTextGeom? g = TchRadiusDimDecoder.Decode(BuildLegacy(), null);

        Assert.NotNull(g);
        Assert.Equal("R100", g!.Text);
        Assert.Equal(-1400.0, g.X, 3); // start=100-150*10=-1400，法向 +225 → y=225
        Assert.Equal(225.0, g.Y, 3);
        Assert.Equal(450.0, g.Height, 3);
        Assert.Equal(0.0, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyDiameterFlag_UsesPercentCAndDoubleRadius()
    {
        TchTextGeom? g = TchRadiusDimDecoder.Decode(BuildLegacy(flags: 16), null);
        Assert.NotNull(g);
        Assert.Equal("%%c200", g!.Text);
    }

    [Fact]
    public void Decode_LegacyCustomText_UsedVerbatim()
    {
        TchTextGeom? g = TchRadiusDimDecoder.Decode(BuildLegacy(flags: 4, customText: "R50"), null);
        Assert.NotNull(g);
        Assert.Equal("R50", g!.Text);
    }

    [Fact]
    public void Decode_LegacyCustomTextPosition_UsedDirectly()
    {
        TchTextGeom? g = TchRadiusDimDecoder.Decode(BuildLegacy(flags: 2, customX: 7.0, customY: 8.0), null);
        Assert.NotNull(g);
        Assert.Equal(7.0, g.X, 3);
        Assert.Equal(8.0, g.Y, 3);
        Assert.Equal("R100", g!.Text);
        Assert.Equal(0.0, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyCustomTextPosition_RotationSubtractsLayoutRotation()
    {
        TchTextGeom? g = TchRadiusDimDecoder.Decode(
            BuildLegacy(flags: 2, customX: 7.0, customY: 8.0, layoutRotation: 0.25), null);
        Assert.NotNull(g);
        Assert.Equal(7.0, g.X, 3);
        Assert.Equal(8.0, g.Y, 3);
        Assert.Equal(2.0 * Math.PI - 0.25, g!.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyEmptyCustomText_FallsBackToDefaultText()
    {
        TchTextGeom? g = TchRadiusDimDecoder.Decode(BuildLegacy(flags: 4, customText: ""), null);
        Assert.NotNull(g);
        Assert.Equal("R100", g!.Text);
        Assert.Equal(-1400.0, g.X, 3);
        Assert.Equal(225.0, g.Y, 3);
    }

    [Fact]
    public void Decode_LegacyCustomTextOverridesDiameterFlag()
    {
        TchTextGeom? g = TchRadiusDimDecoder.Decode(
            BuildLegacy(flags: 16 | 4, customText: "R50"), null);
        Assert.NotNull(g);
        Assert.Equal("R50", g!.Text);
    }

    [Fact]
    public void Decode_LegacyV6StreamContainer_TrimsTrailingNulFromCustomText()
    {
        var main = new TchTestBitWriter();
        main.Bits(6, 8);
        main.BitDouble(150.0);
        main.BitDouble(0.0);
        main.Bits(0, 8);
        main.BitLongZero();
        main.Bits(1, 8); // own=1
        main.BitShort8(4); // flags: custom text
        main.BitDouble(10.0);
        main.BitDouble(0.0); main.BitDouble(0.0); main.BitDouble(0.0);
        main.RawDouble(100.0); main.RawDouble(0.0);
        var text = new TchTestBitWriter();
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str("R50\0");

        TchTextGeom? g = TchRadiusDimDecoder.Decode(main.ToArray(), text.ToArray());

        Assert.NotNull(g);
        Assert.Equal("R50", g!.Text);
        Assert.Equal(-1400.0, g.X, 3);
        Assert.Equal(225.0, g.Y, 3);
        Assert.Equal(450.0, g.Height, 3);
        Assert.Equal(0.0, g.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyLayoutRotationSubtracted()
    {
        TchTextGeom? g = TchRadiusDimDecoder.Decode(BuildLegacy(layoutRotation: 0.25), null);
        Assert.NotNull(g);
        Assert.Equal(2.0 * Math.PI - 0.25, g!.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyNonFiniteOrZeroRadius_ReturnsNull()
    {
        Assert.Null(TchRadiusDimDecoder.Decode(BuildLegacy(d188: double.NaN), null));
        Assert.Null(TchRadiusDimDecoder.Decode(BuildLegacy(cx: double.NaN), null));
        Assert.Null(TchRadiusDimDecoder.Decode(BuildLegacy(px: 0.0, py: 0.0, cx: 0.0, cy: 0.0), null));
        Assert.Null(TchRadiusDimDecoder.Decode(Array.Empty<byte>(), null));
    }

    [Fact]
    public void Decode_LegacyTruncatedPrefixes_ReturnsNull()
    {
        byte[] full = BuildLegacy(flags: 6, customText: "X", customX: 1, customY: 2);
        for (int len = 0; len < full.Length; len++)
            Assert.Null(TchRadiusDimDecoder.Decode(full[..len], null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(3)]
    public void Decode_LegacyOutOfRangeOwnVersion_ReturnsNull(int own)
    {
        Assert.Null(TchRadiusDimDecoder.Decode(BuildLegacy(own: own), null));
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    public void Decode_UnsupportedVer_ReturnsNull(int ver)
    {
        Assert.Null(TchRadiusDimDecoder.Decode(new byte[] { (byte)ver, 0x11, 0x00 }, null));
    }
}
