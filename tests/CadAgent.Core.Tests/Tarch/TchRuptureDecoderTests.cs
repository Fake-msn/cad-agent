using System.Globalization;
using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchRuptureDecoderTests
{
    private const string Guid1 = "{B57091A6-F071-40A1-90B5-CF05B09C431A}";
    private const string Guid2 = "{2143F26C-50DE-40D1-8DC1-33A8F24F5E74}";

    private static string Num(double v) => v.ToString(CultureInfo.InvariantCulture);

    private static string Enc(string target, int y, int xor, bool v10)
    {
        string u = (v10 ? "AB" : "A") + target[0] + "Z" + target.Substring(1);
        var sb = new StringBuilder();
        foreach (char ch in u)
        {
            int w = (ch ^ xor) & 0xFFFF;
            sb.Append((char)(y + (w / 26))).Append((char)(y + (w % 26)));
        }
        return sb.ToString();
    }

    private static byte[] BuildLegacy(
        int ver = 5, int own = 1, double scale = 50.0,
        double x1 = 131323.16975539946, double y1 = 19988.66774559277,
        double x2 = 144584.8098735494, double y2 = 19988.667745592786,
        int count = 1, int tbf = 0, int tbfCount = 0, bool withXData = false)
    {
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        if (ver > 1) w.BitDouble(scale);
        if (ver > 2) w.BitDouble(0.0);
        if (ver > 3)
        {
            w.Bits((ulong)tbf, 8);
            if ((tbf & 1) != 0) w.Bits((ulong)tbfCount, 8);
            if ((tbf & 2) != 0) w.Bits((ulong)tbfCount, 8);
        }
        if (ver > 4) w.BitLongZero();
        if (ver > 5)
        {
            w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
            if (withXData)
            {
                w.InlineStr(Encoding.ASCII.GetBytes("K"));
                w.BitLong8(3);
                w.BitLong8(1);
            }
            w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        }
        w.Bits((ulong)own, 8);
        w.RawDouble(x1); w.RawDouble(y1); w.RawDouble(x2); w.RawDouble(y2);
        w.Bits((ulong)count, 8);
        return w.ToArray();
    }

    private static (byte[] Main, byte[] Text) BuildStream(
        int ver = 10, int ver18 = 0x11, int own = 2, int own18 = 0x11,
        double scale = 50.0,
        double x1 = 131323.16975539946, double y1 = 19988.66774559277,
        double x2 = 144584.8098735494, double y2 = 19988.667745592786,
        int count = 1, int tbf = 0, string b120 = "0",
        string guid1 = Guid1, string guid2 = Guid2, string countText = "")
    {
        int YOf(int v) => (v == 0x11 ? 0x11 : 0x12) == 0x12 ? 0x76 : 0xdf;
        int XorOf(int v) => (v == 0x11 ? 0x11 : 0x12) == 0x12 ? 0 : 0x09;
        bool V10Of(int v) => (v == 0x11 ? 0x11 : 0x12) == 0x12;
        string E(string s) => Enc(s, YOf(ver18), XorOf(ver18), V10Of(ver18));
        string EO(string s) => Enc(s, YOf(own18), XorOf(own18), V10Of(own18));

        var main = new TchTestBitWriter();
        var text = new TchTestBitWriter();
        main.Bits((ulong)ver, 8);
        main.Bits((ulong)ver18, 8);
        text.Utf16Str(guid1);
        text.Utf16Str(E(Num(scale)));
        text.Utf16Str(E("0"));
        text.Utf16Str(E(tbf.ToString(CultureInfo.InvariantCulture)));
        if ((tbf & 1) != 0) text.Utf16Str(E("5"));
        if ((tbf & 2) != 0) text.Utf16Str(E("3"));
        main.BitLongZero();
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str(guid2);
        text.Utf16Str(E(b120));
        main.Bits((ulong)own, 8);
        if (own == 2)
        {
            main.Bits((ulong)own18, 8);
            main.RawDouble(x1); main.RawDouble(y1); main.RawDouble(x2); main.RawDouble(y2);
            text.Utf16Str(EO(countText.Length > 0 ? countText : count.ToString(CultureInfo.InvariantCulture)));
        }
        else
        {
            main.RawDouble(x1); main.RawDouble(y1); main.RawDouble(x2); main.RawDouble(y2);
            main.Bits((ulong)count, 8);
        }
        return (main.ToArray(), text.ToArray());
    }

    [Fact]
    public void Decode_LegacyV5_Own1_RealShapeWithZigzag6Points()
    {
        TchRuptureGeom? g = TchRuptureDecoder.Decode(BuildLegacy(), null);
        Assert.NotNull(g);
        Assert.Equal(5, g!.Version);
        Assert.Equal(1, g.OwnVersion);
        Assert.Equal(50.0, g.Scale);
        Assert.Equal(1, g.RuptureNum);
        Assert.Equal(131323.16975539946, g.StartX, 6);
        Assert.Equal(19988.66774559277, g.StartY, 6);
        Assert.Equal(144584.8098735494, g.EndX, 6);
        Assert.Equal(19988.667745592786, g.EndY, 6);
        IReadOnlyList<(double X, double Y)> seg = Assert.Single(g.Segments);
        Assert.Equal(6, seg.Count);
        Assert.Equal((131323.16975539946, 19988.66774559277), seg[0]);
        Assert.Equal(137897.73981447442, seg[1].X, 6);
        Assert.Equal(19988.66774559278, seg[1].Y, 6);
        Assert.Equal(137935.95668907237, seg[2].X, 6);
        Assert.Equal(20093.66774559278, seg[2].Y, 6);
        Assert.Equal(137972.98535502114, seg[3].X, 6);
        Assert.Equal(19883.66774559278, seg[3].Y, 6);
        Assert.Equal(138010.23981447442, seg[4].X, 6);
        Assert.Equal(19988.66774559278, seg[4].Y, 6);
        Assert.Equal(144584.8098735494, seg[5].X, 6);
        Assert.Equal(19988.667745592786, seg[5].Y, 6);
    }

    [Fact]
    public void Decode_LegacyV6_Own0_WithXData_Passes()
    {
        byte[] main = BuildLegacy(ver: 6, own: 0, withXData: true,
            scale: 100.0, x1: 0.0, y1: 0.0, x2: 1000.0, y2: 0.0, count: 1);
        TchRuptureGeom? g = TchRuptureDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Equal(6, g!.Version);
        Assert.Equal(0, g.OwnVersion);
        Assert.Equal(100.0, g.Scale);
        Assert.Equal(6, Assert.Single(g.Segments).Count);
    }

    [Fact]
    public void Decode_StreamV10_Own2_RealShapeWithZigzag6Points()
    {
        var (main, text) = BuildStream();
        TchRuptureGeom? g = TchRuptureDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Equal(10, g!.Version);
        Assert.Equal(2, g.OwnVersion);
        Assert.Equal(50.0, g.Scale);
        Assert.Equal(1, g.RuptureNum);
        Assert.Equal(131323.16975539946, g.StartX, 6);
        Assert.Equal(19988.66774559277, g.StartY, 6);
        IReadOnlyList<(double X, double Y)> seg = Assert.Single(g.Segments);
        Assert.Equal(6, seg.Count);
        Assert.Equal(137897.73981447442, seg[1].X, 6);
        Assert.Equal(137935.95668907237, seg[2].X, 6);
        Assert.Equal(20093.66774559278, seg[2].Y, 6);
        Assert.Equal(137972.98535502114, seg[3].X, 6);
        Assert.Equal(19883.66774559278, seg[3].Y, 6);
    }

    [Fact]
    public void Decode_StreamV10_Own18V10Keys_Parses()
    {
        var (main, text) = BuildStream(ver18: 0x12, own18: 0x12);
        TchRuptureGeom? g = TchRuptureDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Equal(1, g!.RuptureNum);
        Assert.Equal(6, Assert.Single(g.Segments).Count);
    }

    [Fact]
    public void Decode_StreamOwnLessThan2_DirectBranch_Parses()
    {
        var (main, text) = BuildStream(own: 1, scale: 100.0,
            x1: 0.0, y1: 0.0, x2: 1000.0, y2: 0.0, count: 1);
        TchRuptureGeom? g = TchRuptureDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Equal(1, g!.OwnVersion);
        Assert.Equal(100.0, g.Scale);
        Assert.Equal(6, Assert.Single(g.Segments).Count);
    }

    [Fact]
    public void Decode_Stream_TbfPointerCounts_AcceptsAndContinues()
    {
        var (m1, t1) = BuildStream(tbf: 1);
        Assert.NotNull(TchRuptureDecoder.Decode(m1, t1));
        var (m3, t3) = BuildStream(tbf: 3);
        Assert.NotNull(TchRuptureDecoder.Decode(m3, t3));
    }

    [Fact]
    public void Decode_MultiSegment_Count3_SplitsIntoThreeZigzags()
    {
        byte[] main = BuildLegacy(scale: 100.0, x1: 0.0, y1: 0.0, x2: 900.0, y2: 0.0, count: 3);
        TchRuptureGeom? g = TchRuptureDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Equal(3, g!.RuptureNum);
        Assert.Equal(3, g.Segments.Count);
        Assert.All(g.Segments, s => Assert.Equal(6, s.Count));
        // 每段 300 长：首尾沿 x 轴等分推进
        Assert.Equal((0.0, 0.0), g.Segments[0][0]);
        Assert.Equal(37.5, g.Segments[0][1].X, 6); // (300-225)/2
        Assert.Equal(300.0, g.Segments[0][5].X, 6);
        Assert.Equal(300.0, g.Segments[1][0].X, 6);
        Assert.Equal(600.0, g.Segments[1][5].X, 6);
        Assert.Equal(900.0, g.Segments[2][5].X, 6);
    }

    [Fact]
    public void Decode_ShortSegment_FallsBackTo2PointLine()
    {
        // total 100 / count 2 => seg 50 < 2.25*100=225 => 每段直线 2 点
        byte[] main = BuildLegacy(scale: 100.0, x1: 0.0, y1: 0.0, x2: 100.0, y2: 0.0, count: 2);
        TchRuptureGeom? g = TchRuptureDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Equal(2, g!.Segments.Count);
        Assert.All(g.Segments, s => Assert.Equal(2, s.Count));
        Assert.Equal((50.0, 0.0), g.Segments[0][1]);
        Assert.Equal((100.0, 0.0), g.Segments[1][1]);
    }

    [Fact]
    public void Decode_InvalidInputs_FailClosed()
    {
        Assert.Null(TchRuptureDecoder.Decode(null, null));
        Assert.Null(TchRuptureDecoder.Decode(Array.Empty<byte>(), null));
        Assert.Null(TchRuptureDecoder.Decode(BuildLegacy(ver: 1), null));
        Assert.Null(TchRuptureDecoder.Decode(BuildLegacy(own: 3), null));
        Assert.Null(TchRuptureDecoder.Decode(BuildLegacy(own: 2), null));
        Assert.Null(TchRuptureDecoder.Decode(BuildLegacy(count: 0), null));
        Assert.Null(TchRuptureDecoder.Decode(BuildLegacy(scale: 0.0), null));
        Assert.Null(TchRuptureDecoder.Decode(BuildLegacy(scale: -5.0), null));
        Assert.Null(TchRuptureDecoder.Decode(BuildLegacy(
            x1: 10.0, y1: 10.0, x2: 10.0, y2: 10.0), null));
        Assert.Null(TchRuptureDecoder.Decode(BuildLegacy(x1: double.NaN), null));
        Assert.Null(TchRuptureDecoder.Decode(BuildLegacy(tbf: 1, tbfCount: 1), null)); // legacy tbf 非零计数 fail-closed
        byte[] ok = BuildLegacy();
        Assert.Null(TchRuptureDecoder.Decode(ok.Take(ok.Length / 2).ToArray(), null));

        var (main, text) = BuildStream();
        Assert.NotNull(TchRuptureDecoder.Decode(main, text));
        Assert.Null(TchRuptureDecoder.Decode(main, null));
        Assert.Null(TchRuptureDecoder.Decode(main, Array.Empty<byte>()));
        Assert.Null(TchRuptureDecoder.Decode(main.Take(main.Length / 2).ToArray(), text));
        Assert.Null(TchRuptureDecoder.Decode(main, text.Take(text.Length / 2).ToArray()));
        Assert.Null(TchRuptureDecoder.Decode(BuildStream(ver: 12).Main, BuildStream(ver: 12).Text));
        Assert.Null(TchRuptureDecoder.Decode(BuildStream(own: 3).Main, BuildStream(own: 3).Text));
        Assert.Null(TchRuptureDecoder.Decode(BuildStream(count: 0).Main, BuildStream(count: 0).Text));
        Assert.Null(TchRuptureDecoder.Decode(BuildStream(b120: "300").Main, BuildStream(b120: "300").Text));
        Assert.Null(TchRuptureDecoder.Decode(
            BuildStream(countText: "1.5").Main, BuildStream(countText: "1.5").Text));
    }
}
