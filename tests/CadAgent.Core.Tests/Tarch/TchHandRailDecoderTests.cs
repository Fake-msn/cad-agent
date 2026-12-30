using System.Globalization;
using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchHandRailDecoderTests
{
    private const string Guid1 = "{B57091A6-F071-40A1-90B5-CF05B09C431A}"; // layout 0
    private const string Guid2 = "{2143F26C-50DE-40D1-8DC1-33A8F24F5E74}";

    private static readonly (double X, double Y, double Z)[] Straight =
    {
        (0.0, 0.0, 0.0),
        (1000.0, 0.0, 0.0),
    };

    private static readonly (double X, double Y, double Z)[] Corner =
    {
        (0.0, 0.0, 0.0),
        (100.0, 0.0, 0.0),
        (100.0, 100.0, 0.0),
    };

    private static void WriteBitShort(TchTestBitWriter w, long v)
    {
        if (v == 0) w.Bits(0b10, 2);
        else if (v == 256) w.Bits(0b11, 2);
        else if (v is >= 1 and <= 255) w.BitShort8(v);
        else
        {
            w.Bits(0b00, 2);
            w.Bits((ulong)(v & 0xff), 8);
            w.Bits((ulong)((v >> 8) & 0xff), 8);
        }
    }

    private static byte[] BuildLegacy(
        (double X, double Y, double Z)[]? pts = null, double[]? bulges = null,
        double width = 50.0, double field208 = 120.0, double field1f8 = 900.0,
        int style = 2, int polyFlag = 0, int align = 0, int flags = 3,
        int ver = 5, int polyOwn = 2, int own = 2, int? countOverride = null)
    {
        pts ??= Straight;
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        w.BitDouble(50.0);
        w.BitDouble(0.0);
        w.Bits(1, 8); // tbf
        w.Bits(0, 8); // bit0 指针计数 0
        w.BitLongZero(); // entity fields count 0
        w.Bits((ulong)polyOwn, 8);
        w.Bits((ulong)own, 8);
        w.Bits((ulong)style, 8);
        w.Bits((ulong)polyFlag, 8);
        WriteBitShort(w, countOverride ?? pts.Length);
        for (int i = 0; i < pts.Length; i++)
        {
            w.BitDouble(pts[i].X);
            w.BitDouble(pts[i].Y);
            w.BitDouble(pts[i].Z);
            w.BitDouble(bulges is not null && i < bulges.Length ? bulges[i] : 0.0);
        }
        w.BitDouble(width);
        w.BitDouble(field208);
        w.BitDouble(field1f8);
        w.Bits((ulong)align, 8);
        w.Bits((ulong)flags, 8);
        return w.ToArray();
    }

    private static string EncNum(string target, int y, int xor, bool v10)
    {
        string t = (v10 ? "AB" : "A") + target[0] + "Z" + target.Substring(1);
        var sb = new StringBuilder();
        foreach (char ch in t)
        {
            int w = (ch ^ xor) & 0xFFFF;
            sb.Append((char)(y + (w / 26))).Append((char)(y + (w % 26)));
        }
        return sb.ToString();
    }

    private static string Num(double v) => v.ToString("R", CultureInfo.InvariantCulture);

    private static (byte[] Main, byte[] Text) BuildStream(
        (double X, double Y, double Z)[]? pts = null, double[]? bulges = null,
        double width = 50.0, double field208 = 120.0, double field1f8 = 900.0,
        int style = 2, int polyFlag = 0, int align = 0, int flags = 3,
        int ver = 10, int ver18 = 0x11, int polyOwn = 3, int polyOwn18 = 0x11,
        int own = 3, int own18 = 0x11, int? countOverride = null)
    {
        pts ??= Straight;
        int layout = TchPayloadCodec.LayoutOf(Guid1);
        (int X1, int Y1) = TchEncDim2Decoder.Keys(ver18, layout);
        int xor1 = (X1 >> 8) & 0xff;
        bool v10First = ver18 == 0x12;
        (int X2, int Y2) = TchEncDim2Decoder.Keys(own18, layout);
        int xor2 = (X2 >> 8) & 0xff;
        bool v10Second = own18 == 0x12;
        string E1(string s) => EncNum(s, Y1, xor1, v10First);
        string E2(string s) => EncNum(s, Y2, xor2, v10Second);

        int count = countOverride ?? pts.Length;
        var m = new TchTestBitWriter();
        m.Bits((ulong)ver, 8);
        m.Bits((ulong)ver18, 8);
        m.BitLongZero(); // entity fields count 0
        m.Bits((ulong)polyOwn, 8);
        m.Bits((ulong)polyOwn18, 8);
        m.Bits((ulong)own, 8);
        m.Bits((ulong)own18, 8);
        foreach (var p in pts)
        {
            // 主流点序 (a,b,c) = (Y,Z,X)
            m.BitDouble(p.Y);
            m.BitDouble(p.Z);
            m.BitDouble(p.X);
        }

        var t = new TchTestBitWriter();
        t.Utf16Str(Guid1);
        t.Utf16Str(E1("50"));
        t.Utf16Str(E1("0"));
        t.Utf16Str(E1("1")); // tbf=1
        t.Utf16Str(E1("5")); // bit0 计数 5（0 指针）
        t.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        t.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        t.Utf16Str(Guid2);
        t.Utf16Str(E1("0")); // layout2
        t.Utf16Str(E2(style.ToString(CultureInfo.InvariantCulture)));
        t.Utf16Str(E2(polyFlag.ToString(CultureInfo.InvariantCulture)));
        t.Utf16Str(E2(count.ToString(CultureInfo.InvariantCulture)));
        for (int i = 0; i < pts.Length; i++)
        {
            double b = bulges is not null && i < bulges.Length ? bulges[i] : 0.0;
            t.Utf16Str(E2(Num(b)));
        }
        t.Utf16Str(E2(Num(width)));
        t.Utf16Str(E2(Num(field208)));
        t.Utf16Str(E2(Num(field1f8)));
        t.Utf16Str(E2(align.ToString(CultureInfo.InvariantCulture)));
        t.Utf16Str(E2(flags.ToString(CultureInfo.InvariantCulture)));
        return (m.ToArray(), t.ToArray());
    }

    [Fact]
    public void Decode_LegacyV5_Alignment0_TwoSidesAndConnectors()
    {
        TchHandRailGeom? g = TchHandRailDecoder.Decode(BuildLegacy(), null);

        Assert.NotNull(g);
        Assert.Equal(5, g!.Version);
        Assert.Equal(2, g.PolyOwn);
        Assert.Equal(2, g.HandRailOwn);
        Assert.Equal(2, g.Style);
        Assert.Equal(0, g.PolyFlags);
        Assert.Equal(0, g.Alignment);
        Assert.Equal(3, g.Flags);
        Assert.Equal(50.0, g.Width);
        Assert.Equal(120.0, g.Field208);
        Assert.Equal(900.0, g.Field1f8);
        Assert.Equal(2, g.Vertices.Count);
        Assert.Equal(1000.0, g.Vertices[1].X);
        Assert.Single(g.PathPolylines);
        Assert.Equal(2, g.PathPolylines[0].Count);
        Assert.Equal(2, g.SidePolylines.Count);
        Assert.Equal(2, g.SideSegments.Count);
        // 直线 (0,0)→(1000,0)，w=50：-w/2 侧 y=+25，+w/2 侧 y=-25。
        Assert.Equal((0.0, 25.0), g.SidePolylines[0][0]);
        Assert.Equal((1000.0, 25.0), g.SidePolylines[0][1]);
        Assert.Equal((0.0, -25.0), g.SidePolylines[1][0]);
        Assert.Equal((1000.0, -25.0), g.SidePolylines[1][1]);
        Assert.Equal((0.0, 25.0), g.SideSegments[0][0]);
        Assert.Equal((0.0, -25.0), g.SideSegments[0][1]);
        Assert.Equal((1000.0, 25.0), g.SideSegments[1][0]);
        Assert.Equal((1000.0, -25.0), g.SideSegments[1][1]);
    }

    [Fact]
    public void Decode_LegacyV5_Corner_MiterJoin()
    {
        TchHandRailGeom? g = TchHandRailDecoder.Decode(BuildLegacy(pts: Corner), null);

        Assert.NotNull(g);
        Assert.Equal(3, g!.SidePolylines[0].Count);
        Assert.Equal(3, g.SidePolylines[1].Count);
        // 90° 拐点 miter：-25 侧 (0,25)→(75,25)→(75,100)；+25 侧 (0,-25)→(125,-25)→(125,100)。
        Assert.Equal((75.0, 25.0), g.SidePolylines[0][1]);
        Assert.Equal((75.0, 100.0), g.SidePolylines[0][2]);
        Assert.Equal((125.0, -25.0), g.SidePolylines[1][1]);
        Assert.Equal((125.0, 100.0), g.SidePolylines[1][2]);
    }

    [Fact]
    public void Decode_LegacyV5_Alignment1And2_AsymmetricSides()
    {
        TchHandRailGeom? a1 = TchHandRailDecoder.Decode(BuildLegacy(align: 1), null);
        Assert.NotNull(a1);
        Assert.Equal(1, a1!.Alignment);
        Assert.Equal((0.0, 0.0), a1.SidePolylines[0][0]);      // 基线
        Assert.Equal((0.0, -50.0), a1.SidePolylines[1][0]);    // 基线 +w（右侧）

        TchHandRailGeom? a2 = TchHandRailDecoder.Decode(BuildLegacy(align: 2), null);
        Assert.NotNull(a2);
        Assert.Equal(2, a2!.Alignment);
        Assert.Equal((0.0, 0.0), a2.SidePolylines[1][0]);      // 基线
        Assert.Equal((0.0, 50.0), a2.SidePolylines[0][0]);     // 基线 -w（左侧）
    }

    [Fact]
    public void Decode_LegacyV5_Bulge_TessellatedBaseline()
    {
        double[] bulges = { 1.0, 0.0 }; // 半圆弧
        TchHandRailGeom? g = TchHandRailDecoder.Decode(BuildLegacy(pts: Straight, bulges: bulges), null);

        Assert.NotNull(g);
        Assert.True(g!.PathPolylines[0].Count > 2);
        Assert.Equal(g.PathPolylines[0].Count, g.SidePolylines[0].Count);
        Assert.Equal(g.PathPolylines[0].Count, g.SidePolylines[1].Count);
        Assert.All(g.SidePolylines, pl => Assert.All(pl, p =>
            Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y))));
    }

    [Theory]
    [InlineData(10, 0x11)]
    [InlineData(10, 0x12)]
    [InlineData(11, 0x11)]
    public void Decode_Stream_MatchesWorldPointOrderAndGeometry(int ver, int ver18)
    {
        var pts = new (double X, double Y, double Z)[]
        {
            (100.0, 200.0, 300.0),
            (100.0, 250.0, 300.0),
        };
        var (main, text) = BuildStream(pts: pts, ver: ver, ver18: ver18, polyOwn18: ver18, own18: ver18);

        TchHandRailGeom? g = TchHandRailDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(ver, g!.Version);
        Assert.Equal(3, g.PolyOwn);
        Assert.Equal(3, g.HandRailOwn);
        Assert.Equal(2, g.Style);
        Assert.Equal(0, g.Alignment);
        Assert.Equal(3, g.Flags);
        Assert.Equal(50.0, g.Width);
        Assert.Equal(120.0, g.Field208);
        Assert.Equal(900.0, g.Field1f8);
        // 主流 (a,b,c)=(Y,Z,X) → 世界 (X=c, Y=a, Z=b)
        Assert.Equal((100.0, 200.0, 300.0, 0.0), g.Vertices[0]);
        Assert.Equal((100.0, 250.0, 300.0, 0.0), g.Vertices[1]);
        Assert.Equal(2, g.SidePolylines.Count);
        Assert.Equal(2, g.SideSegments.Count);
        Assert.All(g.SidePolylines, pl => Assert.Equal(2, pl.Count));
    }

    [Fact]
    public void Decode_Stream_Side1_And_Side2()
    {
        var (main1, text1) = BuildStream(align: 1);
        TchHandRailGeom? g1 = TchHandRailDecoder.Decode(main1, text1);
        Assert.NotNull(g1);
        Assert.Equal((0.0, 0.0), g1!.SidePolylines[0][0]);
        Assert.Equal((0.0, -50.0), g1.SidePolylines[1][0]);

        var (main2, text2) = BuildStream(align: 2);
        TchHandRailGeom? g2 = TchHandRailDecoder.Decode(main2, text2);
        Assert.NotNull(g2);
        Assert.Equal((0.0, 0.0), g2!.SidePolylines[1][0]);
        Assert.Equal((0.0, 50.0), g2.SidePolylines[0][0]);
    }

    [Fact]
    public void Decode_MinimalOrEmptyPayload_FailClosed()
    {
        Assert.Null(TchHandRailDecoder.Decode(null, null));
        Assert.Null(TchHandRailDecoder.Decode(Array.Empty<byte>(), null));
        Assert.Null(TchHandRailDecoder.Decode(new byte[] { 5 }, null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(7)]
    [InlineData(9)]
    [InlineData(12)]
    [InlineData(255)]
    public void Decode_UnknownVersion_FailClosed(int ver)
    {
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(ver: ver), null));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(4)]
    public void Decode_LegacyOwnUnsupported_FailClosed(int own)
    {
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(own: own), null));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    public void Decode_LegacyPolyOwnStreamOrInvalid_FailClosed(int polyOwn)
    {
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(polyOwn: polyOwn), null));
    }

    [Theory]
    [InlineData(4)]
    [InlineData(100)]
    [InlineData(255)]
    public void Decode_StyleOutOfEnum_FailClosed(int style)
    {
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(style: style), null));
        var (main, text) = BuildStream(style: style);
        Assert.Null(TchHandRailDecoder.Decode(main, text));
    }

    [Fact]
    public void Decode_ClosedPolyFlag_FailClosed()
    {
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(polyFlag: 1), null));
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(polyFlag: 2), null));
        var (main, text) = BuildStream(polyFlag: 1);
        Assert.Null(TchHandRailDecoder.Decode(main, text));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(255)]
    public void Decode_AlignmentInvalid_FailClosed(int align)
    {
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(align: align), null));
        var (main, text) = BuildStream(align: align);
        Assert.Null(TchHandRailDecoder.Decode(main, text));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(255)]
    public void Decode_FlagsWithout2DOrUnknownBits_FailClosed(int flags)
    {
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(flags: flags), null));
        var (main, text) = BuildStream(flags: flags);
        Assert.Null(TchHandRailDecoder.Decode(main, text));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-5.0)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Decode_WidthBad_FailClosed(double width)
    {
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(width: width), null));
        var (main, text) = BuildStream(width: width);
        Assert.Null(TchHandRailDecoder.Decode(main, text));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Decode_NonFiniteFields_FailClosed(double bad)
    {
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(field208: bad), null));
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(field1f8: bad), null));
        var p = new[] { (0.0, 0.0, 0.0), (100.0, bad, 0.0) };
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(pts: p), null));
    }

    [Fact]
    public void Decode_VertexCountOutOfRange_FailClosed()
    {
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(countOverride: 0), null));
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(countOverride: 1), null));
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(countOverride: 1025), null));
    }

    [Fact]
    public void Decode_ClosedRingHeadEqualsTail_FailClosed()
    {
        var ring = new[] { (0.0, 0.0, 0.0), (100.0, 0.0, 0.0), (100.0, 100.0, 0.0), (0.0, 0.0005, 0.0) };
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(pts: ring), null));
    }

    [Fact]
    public void Decode_OpenLastBulgeNonZero_FailClosed()
    {
        Assert.Null(TchHandRailDecoder.Decode(BuildLegacy(bulges: new[] { 0.0, 0.5 }), null));
    }

    [Fact]
    public void Decode_StreamContainerFailClosedCases()
    {
        // 缺文本流
        var (main, text) = BuildStream();
        Assert.Null(TchHandRailDecoder.Decode(main, null));
        // 非流容器 own（polyOwn!=3 / own!=3）
        var (m1, t1) = BuildStream(polyOwn: 2);
        Assert.Null(TchHandRailDecoder.Decode(m1, t1));
        var (m2, t2) = BuildStream(own: 2);
        Assert.Null(TchHandRailDecoder.Decode(m2, t2));
        // 非法 own18 / ver18
        var (m3, t3) = BuildStream(own18: 0x13);
        Assert.Null(TchHandRailDecoder.Decode(m3, t3));
        var (m4, t4) = BuildStream(polyOwn18: 0x13);
        Assert.Null(TchHandRailDecoder.Decode(m4, t4));
        var (m5, t5) = BuildStream(ver18: 0x13);
        Assert.Null(TchHandRailDecoder.Decode(m5, t5));
        // 截断
        Assert.Null(TchHandRailDecoder.Decode(main[..8], text));
        Assert.Null(TchHandRailDecoder.Decode(main, text[..12]));
    }
}
