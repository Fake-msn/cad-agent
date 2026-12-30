using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchConfigDecoderTests
{
    private static void WriteBitShort(TchTestBitWriter w, long v)
    {
        if (v is >= 1 and <= 255) w.BitShort8(v);
        else w.Bits(0b10, 2);
    }

    private static (byte[] Main, byte[] Text) BuildConfig(
        int ver = 11, int displayFlag = 19, int precision = 2, bool useText = false, int boolBits = 0,
        uint configFlags = 0)
    {
        var w = new TchTestBitWriter();
        var t = new TchTestBitWriter();
        void Str(string s)
        {
            if (useText) t.Utf16Str(s);
            else w.InlineStr(System.Text.Encoding.ASCII.GetBytes(s));
        }
        w.Bits((ulong)ver, 8);
        if (ver < 4) return (w.ToArray(), t.ToArray());
        w.BitDouble(1.0);
        w.BitDouble(2.0);
        WriteBitShort(w, 100);
        w.Bits(1, 8);
        w.Bits(2, 8);
        w.Bits((ulong)(displayFlag & 0xFF), 8);
        w.Bits(3, 8);
        w.BitDouble(3.0);
        w.BitDouble(4.0);
        w.Bits(4, 8);
        w.Bits(5, 8);
        // TDbConfig +0x4c ConfigFlags（BitLong）：原夹具恒写 BitLongZero()，导致该字段解码零判别力。
        if (configFlags == 0) w.BitLongZero();
        else if (configFlags <= 0xFF) w.BitLong8((byte)configFlags);
        else w.BitLong32((int)configFlags);
        w.BitDouble(5.0);
        w.BitDouble(6.0);
        for (int i = 0; i < 12; i++) Str("S" + i);
        for (int i = 0; i < 12; i++) w.BitDouble(0.0);
        for (int i = 0; i < 4; i++) Str("T" + i);
        w.BitDouble(0.0);
        w.BitDouble(0.0);
        for (int i = 0; i < 2; i++) Str("U" + i);
        w.BitDouble(0.0);
        w.BitDouble(0.0);
        for (int i = 0; i < 8; i++) w.Bit(((boolBits >> i) & 1) != 0);
        for (int i = 0; i < 8; i++) WriteBitShort(w, i + 1);
        w.BitDouble(0.3);
        w.Bits((ulong)(precision & 0xFF), 8);
        return (w.ToArray(), t.ToArray());
    }

    [Fact]
    public void Decode_V11InlineStrings_ReturnsDisplayFlagAndPrecision()
    {
        var (main, text) = BuildConfig(ver: 11, displayFlag: 19, precision: 3);
        TchGlobalConfig? cfg = TchConfigDecoder.Decode(main, text);
        Assert.NotNull(cfg);
        Assert.Equal(11, cfg!.Version);
        Assert.Equal(19, cfg.RoomDisplayFlag);
        Assert.Equal(3, cfg.AreaPrecision);
    }

    [Fact]
    public void Decode_V11TextStreamStrings_ReturnsDisplayFlagAndPrecision()
    {
        var (main, text) = BuildConfig(ver: 11, displayFlag: 19, precision: 2, useText: true);
        TchGlobalConfig? cfg = TchConfigDecoder.Decode(main, text);
        Assert.NotNull(cfg);
        Assert.Equal(11, cfg!.Version);
        Assert.Equal(19, cfg.RoomDisplayFlag);
        Assert.Equal(2, cfg.AreaPrecision);
    }

    [Fact]
    public void Decode_V8_ReturnsDisplayFlagAndPrecision()
    {
        var (main, text) = BuildConfig(ver: 8, displayFlag: 1, precision: 0);
        TchGlobalConfig? cfg = TchConfigDecoder.Decode(main, text);
        Assert.NotNull(cfg);
        Assert.Equal(8, cfg!.Version);
        Assert.Equal(1, cfg.RoomDisplayFlag);
        Assert.Equal(0, cfg.AreaPrecision);
    }

    [Fact]
    public void Decode_LegacyV4_ReturnsDisplayFlagWithDefaultPrecision()
    {
        var (main, text) = BuildConfig(ver: 4, displayFlag: 5);
        TchGlobalConfig? cfg = TchConfigDecoder.Decode(main, text);
        Assert.NotNull(cfg);
        Assert.Equal(4, cfg!.Version);
        Assert.Equal(5, cfg.RoomDisplayFlag);
        Assert.Equal(2, cfg.AreaPrecision);
    }

    [Fact]
    public void Decode_InvalidOrTruncatedInputs_FailClosed()
    {
        Assert.Null(TchConfigDecoder.Decode(null, null));
        Assert.Null(TchConfigDecoder.Decode(Array.Empty<byte>(), null));
        var (v3, t3) = BuildConfig(ver: 3);
        Assert.Null(TchConfigDecoder.Decode(v3, t3));
        var (v12, t12) = BuildConfig(ver: 12);
        Assert.Null(TchConfigDecoder.Decode(v12, t12));
        var (badPrec, badPrecT) = BuildConfig(ver: 11, precision: 9);
        Assert.Null(TchConfigDecoder.Decode(badPrec, badPrecT));
        var (main, text) = BuildConfig(ver: 11, precision: 2, useText: true);
        Assert.Null(TchConfigDecoder.Decode(main.Take(main.Length / 2).ToArray(), text));
        Assert.Null(TchConfigDecoder.Decode(main, text.Take(text.Length / 2).ToArray()));
    }

    [Fact]
    public void Default_HasFallbackDisplayFlagAndPrecision()
    {
        Assert.Equal(1, TchGlobalConfig.Default.RoomDisplayFlag);
        Assert.Equal(2, TchGlobalConfig.Default.AreaPrecision);
    }

    [Fact]
    public void Decode_V11_NonZeroConfigFlags_RoundTripsBit5()
    {
        var (main, text) = BuildConfig(ver: 11, configFlags: 0x20);
        TchGlobalConfig? cfg = TchConfigDecoder.Decode(main, text);
        Assert.NotNull(cfg);
        // SingleSectionControl = ((0x20 >> 5) & 1) != 0 = true
        Assert.Equal(0x20u, cfg!.ConfigFlags);
        Assert.True(cfg.SingleSectionControl);
    }

    [Fact]
    public void Decode_V11_ConfigFlagsBit4Only_DoesNotSetSingleSectionControl()
    {
        var (main, text) = BuildConfig(ver: 11, configFlags: 0x10);
        TchGlobalConfig? cfg = TchConfigDecoder.Decode(main, text);
        Assert.NotNull(cfg);
        // ((0x10 >> 5) & 1) = 0 → bit5 未置位
        Assert.Equal(0x10u, cfg!.ConfigFlags);
        Assert.False(cfg.SingleSectionControl);
    }

    [Fact]
    public void Decode_V11_ConfigFlagsWideValue_RoundTripsAllBits()
    {
        var (main, text) = BuildConfig(ver: 11, configFlags: 0x8000_0020u);
        TchGlobalConfig? cfg = TchConfigDecoder.Decode(main, text);
        Assert.NotNull(cfg);
        Assert.Equal(0x8000_0020u, cfg!.ConfigFlags);
        Assert.True(cfg.SingleSectionControl);
    }

    [Fact]
    public void Decode_LegacyV4_ConfigFlagsBlockNotRead_DefaultsZero()
    {
        // ver<7 在 +0x34 displayFlag 之后即返回，ConfigFlags 块未读 → 默认 0（SingleSectionControl=false）。
        var (main, text) = BuildConfig(ver: 4, displayFlag: 5, configFlags: 0x20);
        TchGlobalConfig? cfg = TchConfigDecoder.Decode(main, text);
        Assert.NotNull(cfg);
        Assert.Equal(0u, cfg!.ConfigFlags);
        Assert.False(cfg.SingleSectionControl);
    }
}
