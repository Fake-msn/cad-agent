using System.Globalization;
using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchOpeningDecoderTests
{
    private const string Guid1 = "{B57091A6-F071-40A1-90B5-CF05B09C431A}";
    private const string Guid2 = "{2143F26C-50DE-40D1-8DC1-33A8F24F5E74}";

    private static void WriteBitShort(TchTestBitWriter w, long v)
    {
        if (v == 0) w.Bits(0b10, 2);
        else if (v == 256) w.Bits(0b11, 2);
        else if (v is >= 1 and <= 255) w.BitShort8(v);
        else { w.Bits(0b00, 2); w.U16Le((ushort)v); }
    }

    private static void WriteBitLong(TchTestBitWriter w, int v)
    {
        if (v == 0) w.BitLongZero();
        else if (v is >= 1 and <= 255) w.BitLong8((byte)v);
        else w.BitLong32(v);
    }

    private static byte[] BuildLegacy(
        int ver = 5, int own = 4, double scale = 100.0, double layoutRot = 0.0, int tbf = 3,
        int fieldMode = 0, bool withXData = false,
        double ix = 1000.0, double iy = 2000.0, double iz = 900.0,
        double width = 1000.0, double thickness = 100.0, double height = 2100.0, double rot = 0.0,
        int quad = 3, int kind = 0, double d198 = 0.0, string label = "M1023",
        double lx = 900.0, double ly = 2500.0, double lz = 0.0,
        int flag = 512,
        double d258 = 3.5, double d2e0 = 100.0, double d300 = 40.0, double d308 = 40.0,
        int segCount = 0,
        int i208 = 0, int s350 = 7, int b352 = 0, string str358 = "",
        double d360 = 0.0, double d368 = 0.0, double d370 = 0.0, double d378 = 0.0, double d210 = 100.0,
        double d1e0 = 11.0, double d1e8 = 22.0, double d1f8 = 33.0, double d200 = 44.0)
    {
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        if (ver > 1) w.BitDouble(scale);
        if (ver > 2) w.BitDouble(layoutRot);
        if (ver > 3)
        {
            w.Bits((ulong)tbf, 8);
            if ((tbf & 1) != 0) w.Bits(0, 8);
            if ((tbf & 2) != 0) w.Bits(0, 8);
        }
        if (ver > 4)
        {
            switch (fieldMode)
            {
                case 0:
                    w.BitLongZero();
                    break;
                case 1:
                    w.BitLong8(1);
                    w.InlineStr(Encoding.ASCII.GetBytes("WFUSE"));
                    w.BitShort8(101);
                    w.InlineStr(Encoding.ASCII.GetBytes("WINDOW"));
                    break;
                case 2:
                    w.BitLong8(1);
                    w.InlineStr(Encoding.ASCII.GetBytes("OFFSET"));
                    w.BitShort8(200);
                    w.BitDouble(0.5);
                    break;
                case 3:
                    w.BitLong8(1);
                    w.InlineStr(Encoding.ASCII.GetBytes("BAD"));
                    w.BitShort8(201);
                    break;
                case 4:
                    w.BitLong8(1);
                    w.InlineStr(Encoding.ASCII.GetBytes("NEST"));
                    w.BitShort8(100);
                    w.BitLong8(1);
                    w.InlineStr(Encoding.ASCII.GetBytes("INNER"));
                    w.BitShort8(201);
                    break;
                case 5:
                    w.BitLong8(12);
                    w.InlineStr(Encoding.ASCII.GetBytes("f0")); w.BitShort8(0); w.Bit(true);
                    w.InlineStr(Encoding.ASCII.GetBytes("f1")); w.BitShort8(1); w.Bits(0x41, 8);
                    w.InlineStr(Encoding.ASCII.GetBytes("f2")); w.BitShort8(2); w.Bits(0x42, 8);
                    w.InlineStr(Encoding.ASCII.GetBytes("f3")); w.BitShort8(3); w.Bits(0x43, 8);
                    w.InlineStr(Encoding.ASCII.GetBytes("f4")); w.BitShort8(4); w.BitShort8(7);
                    w.InlineStr(Encoding.ASCII.GetBytes("f5")); w.BitShort8(5); w.BitShort8(8);
                    w.InlineStr(Encoding.ASCII.GetBytes("f6")); w.BitShort8(6); w.BitLong8(9);
                    w.InlineStr(Encoding.ASCII.GetBytes("f7")); w.BitShort8(7); w.BitLong8(10);
                    w.InlineStr(Encoding.ASCII.GetBytes("f100")); w.BitShort8(100); w.BitLongZero();
                    w.InlineStr(Encoding.ASCII.GetBytes("f208")); w.BitShort8(208);
                    w.InlineStr(Encoding.ASCII.GetBytes("f101")); w.BitShort8(101);
                    w.InlineStr(Encoding.ASCII.GetBytes("FSTR"));
                    w.InlineStr(Encoding.ASCII.GetBytes("f200")); w.BitShort8(200); w.BitDouble(2.5);
                    break;
            }
        }
        if (ver > 5)
        {
            w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
            if (withXData)
            {
                w.InlineStr(Encoding.ASCII.GetBytes("TCH_KEY"));
                w.BitLong8(3);
                w.BitLong8(1);
            }
            w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        }
        w.Bits((ulong)own, 8);
        w.BitDouble(ix); w.BitDouble(iy); w.BitDouble(iz);
        w.BitDouble(width); w.BitDouble(thickness); w.BitDouble(height); w.BitDouble(rot);
        w.Bits((ulong)quad, 8);
        w.Bits((ulong)kind, 8);
        w.BitDouble(d198);
        w.InlineStr(Encoding.ASCII.GetBytes(label));
        w.BitDouble(lx); w.BitDouble(ly); w.BitDouble(lz);
        int effFlag = flag;
        if (own < 2)
        {
            w.Bits((ulong)(flag & 0xFF), 8);
            if ((flag & 1) != 0) effFlag = (flag & 0xFF) | 0x101;
        }
        else
        {
            WriteBitShort(w, flag);
        }
        if ((effFlag & 1) != 0 || kind == 10)
        {
            w.BitDouble(d1e0);
            w.BitDouble(d1e8);
        }
        if (kind is 6 or 7 or 10)
        {
            w.BitDouble(d1f8);
            if (kind is 6 or 10) w.BitDouble(d200);
        }
        if (own >= 2)
        {
            w.BitDouble(d258); w.BitDouble(d2e0); w.BitDouble(d300); w.BitDouble(d308);
            WriteBitShort(w, segCount);
            if (own > 2)
            {
                WriteBitLong(w, i208);
                WriteBitShort(w, s350);
                w.Bit(b352 != 0);
                w.InlineStr(Encoding.ASCII.GetBytes(str358));
                w.BitDouble(d360); w.BitDouble(d368); w.BitDouble(d370); w.BitDouble(d378);
            }
            if (own > 3) w.BitDouble(d210);
        }
        return w.ToArray();
    }

    private static string Enc(string target, int y, int xor, bool v10)
    {
        string u = (v10 ? "AB" : "A") + target[0] + "Z" + target.Substring(1);
        var sb = new StringBuilder();
        foreach (char ch in u)
        {
            int w = (ch ^ xor) & 0xFFFF;
            sb.Append((char)(y + w / 26)).Append((char)(y + w % 26));
        }
        return sb.ToString();
    }

    private static string Num(double v) => v.ToString(CultureInfo.InvariantCulture);

    private static (byte[] Main, byte[] Text) BuildStream(
        int ver = 10, int ver18 = 0x11,
        double ix = 1000.0, double iy = 2000.0, double iz = 900.0,
        double width = 1000.0, double thickness = 100.0, double height = 2100.0, double rot = 0.0,
        int quad = 3, int kind = 0, double d198 = 0.0, string label = "M1023",
        double lx = 900.0, double ly = 2500.0, double lz = 0.0,
        int flag = 512, int tbf = 3, int cnt1 = 5, int cnt2 = 3,
        int fieldMode = 0, bool withXData = false,
        double d258 = 3.5, double d2e0 = 100.0, double d300 = 40.0, double d308 = 40.0,
        int segCount = 0, int i208 = 0, int s350 = 7, int b352 = 0, string str358 = "",
        double d360 = 0.0, double d368 = 0.0, double d370 = 0.0, double d378 = 0.0, double d210 = 100.0,
        double d1e0 = 11.0, double d1e8 = 22.0, double d1f8 = 33.0, double d200 = 44.0,
        string guid1 = Guid1, string guid2 = Guid2, string layout2Text = "0",
        int ownGate = 6, int ownVer18 = -1)
    {
        bool v10 = ver18 == 0x12;
        int yKey = v10 ? 0x76 : 0xdf;
        int xor = v10 ? 0 : 0x09;
        string E(string s) => Enc(s, yKey, xor, v10);

        var main = new TchTestBitWriter();
        main.Bits((ulong)ver, 8);
        main.Bits((ulong)ver18, 8);

        var text = new TchTestBitWriter();
        text.Utf16Str(guid1);
        text.Utf16Str(E("100.0")); // d8
        text.Utf16Str(E("0.0"));   // d10
        text.Utf16Str(E(tbf.ToString(CultureInfo.InvariantCulture)));
        if ((tbf & 1) != 0) text.Utf16Str(E(cnt1.ToString(CultureInfo.InvariantCulture)));
        if ((tbf & 2) != 0) text.Utf16Str(E(cnt2.ToString(CultureInfo.InvariantCulture)));

        switch (fieldMode)
        {
            case 0:
                main.BitLongZero();
                break;
            case 1:
                main.BitLong8(1);
                text.Utf16Str("WFUSE");
                main.BitShort8(101);
                text.Utf16Str("WINDOW");
                break;
            case 2:
                main.BitLong8(1);
                text.Utf16Str("OFFSET");
                main.BitShort8(200);
                main.BitDouble(0.5);
                break;
            case 3:
                main.BitLong8(1);
                text.Utf16Str("BAD");
                main.BitShort8(201);
                break;
        }
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        if (withXData)
        {
            text.Utf16Str("TCH_KEY");
            main.BitLong8(3);
            main.BitLong8(1);
        }
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str(guid2);
        text.Utf16Str(E(layout2Text));
        main.Bits((ulong)ownGate, 8);
        main.Bits((ulong)(ownVer18 < 0 ? ver18 : ownVer18), 8);
        main.BitDouble(iy); main.BitDouble(iz); main.BitDouble(ix); // 流序 (a,b,c) → 世界 (c,a,b)

        text.Utf16Str(E(Num(width)));
        text.Utf16Str(E(Num(thickness)));
        text.Utf16Str(E(Num(height)));
        text.Utf16Str(E(Num(rot)));
        text.Utf16Str(E(quad.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(E(kind.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(E(Num(d198)));
        text.Utf16Str(label);
        main.BitDouble(ly); main.BitDouble(lz); main.BitDouble(lx);
        text.Utf16Str(E(flag.ToString(CultureInfo.InvariantCulture)));
        if ((flag & 1) != 0 || kind == 10)
        {
            text.Utf16Str(E(Num(d1e0)));
            text.Utf16Str(E(Num(d1e8)));
        }
        if (kind is 6 or 7 or 10)
        {
            text.Utf16Str(E(Num(d1f8)));
            if (kind is 6 or 10) text.Utf16Str(E(Num(d200)));
        }
        text.Utf16Str(E(Num(d258)));
        text.Utf16Str(E(Num(d2e0)));
        text.Utf16Str(E(Num(d300)));
        text.Utf16Str(E(Num(d308)));
        text.Utf16Str(E(segCount.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(E(i208.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(E(s350.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(E(b352.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(str358);
        text.Utf16Str(E(Num(d360)));
        text.Utf16Str(E(Num(d368)));
        text.Utf16Str(E(Num(d370)));
        text.Utf16Str(E(Num(d378)));
        text.Utf16Str(E(Num(d210)));
        return (main.ToArray(), text.ToArray());
    }

    [Fact]
    public void Decode_LegacyV5Own4_Fields101_ParsesFieldsAndOutline()
    {
        TchOpeningGeom? g = TchOpeningDecoder.Decode(BuildLegacy(fieldMode: 1), null);

        Assert.NotNull(g);
        Assert.Equal(1000.0, g!.InsertX);
        Assert.Equal(2000.0, g.InsertY);
        Assert.Equal(900.0, g.InsertZ);
        Assert.Equal(1000.0, g.Width);
        Assert.Equal(100.0, g.Thickness);
        Assert.Equal(2100.0, g.Height);
        Assert.Equal(0.0, g.RotationRad);
        Assert.Equal(3, g.Quadrant);
        Assert.Equal(0, g.Kind);
        Assert.Equal("M1023", g.Label);
        Assert.Equal(900.0, g.LabelX);
        Assert.Equal(2500.0, g.LabelY);
        Assert.Equal(512, g.Flag1D8);
        Assert.Equal(3.5, g.D258);
        Assert.Equal(100.0, g.D2E0);
        Assert.Equal(40.0, g.D300);
        Assert.Equal(40.0, g.D308);
        Assert.Equal(7, g.S350);
        Assert.False(g.B352);
        Assert.Equal("", g.Str358);
        Assert.Equal(100.0, g.D210);
        Assert.Equal(4, g.Outline.Count);
        Assert.Equal((1500.0, 1950.0), g.Outline[0]);
        Assert.Equal((1500.0, 2050.0), g.Outline[1]);
        Assert.Equal((500.0, 2050.0), g.Outline[2]);
        Assert.Equal((500.0, 1950.0), g.Outline[3]);
    }

    [Fact]
    public void Decode_LegacyV6Own5_InlineXDataAndField200_Parses()
    {
        var main = BuildLegacy(ver: 6, own: 5, fieldMode: 2, withXData: true,
            i208: 7, s350: 9, b352: 1, str358: "tag", d210: 120.0, flag: 1536);

        TchOpeningGeom? g = TchOpeningDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(1536, g!.Flag1D8);
        Assert.Equal(7, g.I208);
        Assert.Equal(9, g.S350);
        Assert.True(g.B352);
        Assert.Equal("tag", g.Str358);
        Assert.Equal(120.0, g.D210);
    }

    [Fact]
    public void Decode_LegacyAllKnownFieldTypes_Parses()
    {
        TchOpeningGeom? g = TchOpeningDecoder.Decode(BuildLegacy(own: 4, fieldMode: 5), null);

        Assert.NotNull(g);
        Assert.Equal(1000.0, g!.Width);
        Assert.Equal("M1023", g.Label);
    }

    [Fact]
    public void Decode_LegacyOwn1_DefaultsAndFlagByteBit0Promotion()
    {
        var g0 = TchOpeningDecoder.Decode(BuildLegacy(ver: 5, own: 1, flag: 0), null);
        Assert.NotNull(g0);
        Assert.Equal(0, g0!.Flag1D8);
        Assert.Equal(0.0, g0.D258);
        Assert.Equal(0.0, g0.D210);
        Assert.Equal(0, g0.S350);

        var g1 = TchOpeningDecoder.Decode(BuildLegacy(ver: 5, own: 1, flag: 1), null);
        Assert.NotNull(g1);
        Assert.Equal(0x101, g1!.Flag1D8);
    }

    [Fact]
    public void Decode_LegacyFlagBit0_ConsumesTwoExtraDoublesBeforeD258()
    {
        TchOpeningGeom? g = TchOpeningDecoder.Decode(BuildLegacy(own: 4, flag: 1, d258: 7.25), null);

        Assert.NotNull(g);
        Assert.Equal(7.25, g!.D258);
        Assert.Equal(1, g.Flag1D8);
    }

    [Theory]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(10)]
    public void Decode_LegacyKindConditionalExtras_KeepAlignment(int kind)
    {
        TchOpeningGeom? g = TchOpeningDecoder.Decode(
            BuildLegacy(own: 4, kind: kind, flag: 512, d258: 8.5, d210: 321.0), null);

        Assert.NotNull(g);
        Assert.Equal(kind, g!.Kind);
        Assert.Equal(8.5, g.D258);
        Assert.Equal(321.0, g.D210);
    }

    [Fact]
    public void Decode_LegacyKind4BayWindow_FailClosed()
    {
        Assert.Null(TchOpeningDecoder.Decode(BuildLegacy(own: 4, kind: 4), null));
    }

    [Fact]
    public void Decode_LegacyNonZeroSegmentCount_FailClosed()
    {
        Assert.Null(TchOpeningDecoder.Decode(BuildLegacy(own: 4, segCount: 1), null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(8)]
    public void Decode_InvalidOuterVersion_ReturnsNull(int ver)
    {
        Assert.Null(TchOpeningDecoder.Decode(BuildLegacy(ver: ver), null));
    }

    [Fact]
    public void Decode_LegacyOwn6WithoutStream_FailClosed()
    {
        Assert.Null(TchOpeningDecoder.Decode(BuildLegacy(own: 6), null));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void Decode_LegacyUnknownFieldType_FailClosed(int fieldMode)
    {
        Assert.Null(TchOpeningDecoder.Decode(BuildLegacy(own: 4, fieldMode: fieldMode), null));
    }

    [Fact]
    public void Decode_LegacyNonFiniteOrNonPositiveGeometry_FailClosed()
    {
        Assert.Null(TchOpeningDecoder.Decode(BuildLegacy(own: 4, width: 0.0), null));
        Assert.Null(TchOpeningDecoder.Decode(BuildLegacy(own: 4, thickness: -1.0), null));
        Assert.Null(TchOpeningDecoder.Decode(BuildLegacy(own: 4, ix: double.NaN), null));
        Assert.Null(TchOpeningDecoder.Decode(BuildLegacy(own: 4, rot: double.PositiveInfinity), null));
    }

    [Fact]
    public void Decode_LegacyTruncated_ReturnsNull()
    {
        byte[] full = BuildLegacy(own: 4, fieldMode: 1);
        Assert.Null(TchOpeningDecoder.Decode(full[..(full.Length / 2)], null));
        Assert.Null(TchOpeningDecoder.Decode(Array.Empty<byte>(), null));
        Assert.Null(TchOpeningDecoder.Decode(null, null));
    }

    [Fact]
    public void Decode_StreamV8_InsertYzxOrderAndOutline()
    {
        var (main, text) = BuildStream(ver: 10, ver18: 0x11, fieldMode: 1,
            rot: 4.71238898038469, width: 1500.0, thickness: 100.0, label: "FM甲1523");

        TchOpeningGeom? g = TchOpeningDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(1000.0, g!.InsertX, 6); // 流第 3 值
        Assert.Equal(2000.0, g.InsertY, 6); // 流第 1 值
        Assert.Equal(900.0, g.InsertZ, 6);  // 流第 2 值
        Assert.Equal(1500.0, g.Width);
        Assert.Equal(100.0, g.Thickness);
        Assert.Equal(2100.0, g.Height);
        Assert.Equal(4.71238898038469, g.RotationRad, 6);
        Assert.Equal(3, g.Quadrant);
        Assert.Equal(0, g.Kind);
        Assert.Equal("FM甲1523", g.Label);
        Assert.Equal(900.0, g.LabelX, 6);
        Assert.Equal(2500.0, g.LabelY, 6);
        Assert.Equal(0.0, g.LabelZ, 6);
        Assert.Equal(512, g.Flag1D8);
        Assert.Equal(3.5, g.D258);
        Assert.Equal(7, g.S350);
        Assert.Equal(100.0, g.D210);
        Assert.Equal(4, g.Outline.Count);
        Assert.Equal(950.0, g.Outline[0].X, 1); // 1000 - h
        Assert.Equal(1250.0, g.Outline[0].Y, 1);
        Assert.Equal(1050.0, g.Outline[1].X, 1);
        Assert.Equal(1250.0, g.Outline[1].Y, 1);
        Assert.Equal(1050.0, g.Outline[2].X, 1);
        Assert.Equal(2750.0, g.Outline[2].Y, 1);
        Assert.Equal(950.0, g.Outline[3].X, 1);
        Assert.Equal(2750.0, g.Outline[3].Y, 1);
    }

    [Fact]
    public void Decode_StreamV8_Field200AndXDataMapAndTbfCounts_Parses()
    {
        var (main, text) = BuildStream(ver: 10, ver18: 0x11, fieldMode: 2, withXData: true,
            tbf: 3, cnt1: 5, cnt2: 3, i208: 4, s350: 9, b352: 1, str358: "tail", d210: 150.0);

        TchOpeningGeom? g = TchOpeningDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(4, g!.I208);
        Assert.Equal(9, g.S350);
        Assert.True(g.B352);
        Assert.Equal("tail", g.Str358);
        Assert.Equal(150.0, g.D210);
    }

    [Fact]
    public void Decode_StreamV10_ThreeStepTrim_Parses()
    {
        var (main, text) = BuildStream(ver: 11, ver18: 0x12, width: 1234.5, height: 1800.0,
            flag: 1024, d210: 175.0);

        TchOpeningGeom? g = TchOpeningDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(1234.5, g!.Width);
        Assert.Equal(1800.0, g.Height);
        Assert.Equal(1024, g.Flag1D8);
        Assert.Equal(175.0, g.D210);
    }

    [Fact]
    public void Decode_StreamKind4_FailClosed()
    {
        var (main, text) = BuildStream(kind: 4);
        Assert.Null(TchOpeningDecoder.Decode(main, text));
    }

    [Fact]
    public void Decode_StreamNonZeroSegmentCount_FailClosed()
    {
        var (main, text) = BuildStream(segCount: 1);
        Assert.Null(TchOpeningDecoder.Decode(main, text));
    }

    [Theory]
    [InlineData(0x10)]
    [InlineData(0x13)]
    [InlineData(0)]
    public void Decode_StreamInvalidVer18_FailClosed(int ver18)
    {
        var (main, text) = BuildStream(ver18: ver18);
        Assert.Null(TchOpeningDecoder.Decode(main, text));
    }

    [Fact]
    public void Decode_StreamMissingTextStream_FailClosed()
    {
        var (main, _) = BuildStream();
        Assert.Null(TchOpeningDecoder.Decode(main, null));
        Assert.Null(TchOpeningDecoder.Decode(main, Array.Empty<byte>()));
    }

    [Fact]
    public void Decode_StreamBadOwnGateOrOwnVer18OrGuid_FailClosed()
    {
        var (g5, t5) = BuildStream(ownGate: 5);
        Assert.Null(TchOpeningDecoder.Decode(g5, t5));
        var (go, to) = BuildStream(ownVer18: 0x13);
        Assert.Null(TchOpeningDecoder.Decode(go, to));
        var (gg, tg) = BuildStream(guid1: "not-a-guid");
        Assert.Null(TchOpeningDecoder.Decode(gg, tg));
        var (g2, t2) = BuildStream(guid2: "not-a-guid");
        Assert.Null(TchOpeningDecoder.Decode(g2, t2));
        var (gf, tf) = BuildStream(fieldMode: 3);
        Assert.Null(TchOpeningDecoder.Decode(gf, tf));
    }

    [Fact]
    public void Decode_StreamTruncated_ReturnsNull()
    {
        var (main, text) = BuildStream(fieldMode: 1);
        Assert.Null(TchOpeningDecoder.Decode(main[..(main.Length / 2)], text));
        Assert.Null(TchOpeningDecoder.Decode(main, text[..(text.Length / 2)]));
    }
}
