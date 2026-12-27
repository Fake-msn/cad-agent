using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchArrowDecoderTests
{
    private static byte[] BuildLegacy(
        int own = 4, int arrowType = 2, double scale = 100.0, double paperHeight = 3.5,
        double layoutRotation = 0.0, double textRotation = 0.0,
        string text1 = "0.38%", double x1 = 50.0, double y1 = 10.0,
        string text2 = "", bool show2 = false, double x2 = 0.0, double y2 = 0.0,
        (double X, double Y)[]? points = null, int fieldMode = 0)
    {
        points ??= new[] { (0.0, 0.0), (100.0, 0.0) };
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(scale);
        w.BitDouble(layoutRotation);
        w.Bits(0, 8);
        WriteFields(w, fieldMode);
        w.Bits(3, 8); // TDbSymbWithText legacy
        w.BitDouble(paperHeight);
        w.BitDouble(textRotation);
        w.BitShort8(7);
        w.Bits((ulong)own, 8);
        w.Bits((ulong)arrowType, 8);
        w.InlineStr(Encoding.ASCII.GetBytes(text1));
        w.BitDouble(x1); w.BitDouble(y1); w.BitDouble(0.0);
        w.Bits(0, 8); // poly flag
        w.BitShort8(points.Length);
        foreach (var (px, py) in points)
        {
            w.RawDouble(px); w.RawDouble(py); w.BitDouble(0.0);
        }
        if (own > 1) w.BitDouble(3.0);
        if (own > 2) w.Bits(1, 8);
        if (own >= 4)
        {
            w.BitDouble(-1000.0);
            w.Bit(show2);
            w.InlineStr(Encoding.ASCII.GetBytes(text2));
            w.BitDouble(x2); w.BitDouble(y2); w.BitDouble(0.0);
        }
        return w.ToArray();
    }

    private static void WriteFields(TchTestBitWriter w, int mode)
    {
        if (mode == 0) { w.BitLongZero(); return; }
        if (mode == 1) { w.BitLong8(1); w.InlineStr(Encoding.ASCII.GetBytes("f")); w.BitShort8(0); w.Bit(true); return; }
        w.BitLong8(1); w.InlineStr(Encoding.ASCII.GetBytes("f")); w.BitShort8(201); // 未知类型
    }

    [Fact]
    public void Decode_LegacyType2_Text1AndText2PositionsAndHeight()
    {
        TchArrowGeom? g = TchArrowDecoder.Decode(BuildLegacy(
            text1: "0.38%", x1: 60.0, y1: 20.0,
            text2: "185.21", show2: true, x2: 40.0, y2: -5.0), null);

        Assert.NotNull(g);
        Assert.Equal(2, g!.ArrowType);
        Assert.Equal("0.38%", g.Text1.Text);
        Assert.Equal(60.0, g.Text1.X, 3);
        Assert.Equal(20.0, g.Text1.Y, 3);
        Assert.Equal(350.0, g.Text1.Height, 3);
        Assert.Equal(0.0, g.Text1.RotationRad, 6);
        Assert.NotNull(g.Text2);
        Assert.Equal("185.21", g.Text2!.Text);
        Assert.Equal(40.0, g.Text2.X, 3);
        Assert.Equal(-5.0, g.Text2.Y, 3);
        Assert.Equal(350.0, g.Text2.Height, 3);
    }

    [Fact]
    public void Decode_LegacyShow2FalseOrEmptyText2_NoSecondaryText()
    {
        Assert.Null(TchArrowDecoder.Decode(BuildLegacy(text2: "ignored", show2: false, x2: 1, y2: 2), null)!.Text2);
        Assert.Null(TchArrowDecoder.Decode(BuildLegacy(text2: "", show2: true), null)!.Text2);
    }

    [Fact]
    public void Decode_LegacyType1AndType3_BaseDirectionFromFirstSegment()
    {
        // type1 首段向上 → π/2
        TchArrowGeom? t1 = TchArrowDecoder.Decode(BuildLegacy(
            arrowType: 1, points: new[] { (0.0, 0.0), (0.0, 100.0) }), null);
        Assert.NotNull(t1);
        Assert.Equal(Math.PI / 2.0, t1!.Text1.RotationRad, 6);

        // type3 首段向左 → π
        TchArrowGeom? t3 = TchArrowDecoder.Decode(BuildLegacy(
            arrowType: 3, points: new[] { (100.0, 0.0), (0.0, 0.0) }), null);
        Assert.NotNull(t3);
        Assert.Equal(Math.PI, t3!.Text1.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyType4_UsesLastSegmentDirectionPlusPi()
    {
        TchArrowGeom? g = TchArrowDecoder.Decode(BuildLegacy(
            arrowType: 4, x1: 5.0, y1: 5.0,
            points: new[] { (0.0, 0.0), (10.0, 0.0), (10.0, 10.0) }), null);

        Assert.NotNull(g);
        // 末段 (10,0)→(10,10) 方向 π/2，+π → 3π/2
        Assert.Equal(3.0 * Math.PI / 2.0, g!.Text1.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyType2TextBeforeSegmentStart_UsesFirstSegmentDirection()
    {
        // 文本点 (-10,0)/(-200,0) 投到首段 (0,0)→(100,0) 的 t<0，距起点更近 → 首段方向 0
        foreach (double tx in new[] { -10.0, -200.0 })
        {
            TchArrowGeom? g = TchArrowDecoder.Decode(BuildLegacy(
                arrowType: 2, x1: tx, y1: 0.0,
                points: new[] { (0.0, 0.0), (100.0, 0.0) }), null);
            Assert.NotNull(g);
            Assert.Equal(0.0, g!.Text1.RotationRad, 6);
        }

        // 首段朝左 (100,0)→(0,0)，文本点 (200,0)（t=-1<0）→ 首段方向 π
        TchArrowGeom? left = TchArrowDecoder.Decode(BuildLegacy(
            arrowType: 2, x1: 200.0, y1: 0.0,
            points: new[] { (100.0, 0.0), (0.0, 0.0) }), null);
        Assert.NotNull(left);
        Assert.Equal(Math.PI, left!.Text1.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyLayoutRotationSubtracted_AndNegativeNormalized()
    {
        TchArrowGeom? g = TchArrowDecoder.Decode(BuildLegacy(
            layoutRotation: 0.25, textRotation: 0.5), null);

        Assert.NotNull(g);
        Assert.Equal(2.0 * Math.PI - 0.25, g!.Text1.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyZeroStoredPoints_UsesDefaultOffsetFormula()
    {
        TchArrowGeom? g = TchArrowDecoder.Decode(BuildLegacy(
            arrowType: 2, x1: 0.0, y1: 0.0,
            text2: "12.34", show2: true, x2: 0.0, y2: 0.0), null);

        Assert.NotNull(g);
        Assert.Equal(50.0, g!.Text1.X, 3); // 中点 (50,0) + 左法线 (0,1)*0.3*350
        Assert.Equal(105.0, g.Text1.Y, 3);
        Assert.NotNull(g.Text2);
        Assert.Equal(50.0, g.Text2!.X, 3);
        Assert.Equal(-105.0, g.Text2.Y, 3);
    }

    [Fact]
    public void Decode_LegacyType1ZeroPoint_UsesStartMinusDirection()
    {
        TchArrowGeom? g = TchArrowDecoder.Decode(BuildLegacy(
            arrowType: 1, x1: 0.0, y1: 0.0, points: new[] { (0.0, 0.0), (0.0, 100.0) }), null);

        Assert.NotNull(g);
        Assert.Equal(0.0, g.Text1.X, 3);
        Assert.Equal(-105.0, g.Text1.Y, 3); // 起点 - 方向(0,1)*0.3*350
    }

    [Fact]
    public void Decode_LegacyType3ZeroPoint_UsesMidpointMinusLeftNormal()
    {
        TchArrowGeom? g = TchArrowDecoder.Decode(BuildLegacy(
            arrowType: 3, x1: 0.0, y1: 0.0, points: new[] { (0.0, 0.0), (100.0, 0.0) }), null);

        Assert.NotNull(g);
        Assert.Equal(50.0, g!.Text1.X, 3);
        Assert.Equal(-105.0, g.Text1.Y, 3); // 中点 - 左法线(0,1)*0.3*350
        Assert.Equal(0.0, g.Text1.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyDegeneratePolyline_ZeroPointUsesMidpoint()
    {
        TchArrowGeom? g = TchArrowDecoder.Decode(BuildLegacy(
            arrowType: 2, x1: 0.0, y1: 0.0, points: new[] { (5.0, 5.0), (5.0, 5.0) }), null);

        Assert.NotNull(g);
        Assert.Equal(5.0, g!.Text1.X, 3);
        Assert.Equal(5.0, g.Text1.Y, 3);
        Assert.Equal(0.0, g.Text1.RotationRad, 6);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(5)]
    public void Decode_LegacyOwnVersions_Decoded(int own)
    {
        TchArrowGeom? g = TchArrowDecoder.Decode(BuildLegacy(own: own), null);
        Assert.NotNull(g);
        Assert.Equal("0.38%", g!.Text1.Text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(6)]
    [InlineData(7)]
    public void Decode_LegacyOutOfRangeOwnVersion_ReturnsNull(int own)
    {
        Assert.Null(TchArrowDecoder.Decode(BuildLegacy(own: own), null));
    }

    [Fact]
    public void Decode_LegacyFieldsTable_ObservedAndUnknown()
    {
        Assert.NotNull(TchArrowDecoder.Decode(BuildLegacy(fieldMode: 1), null));
        Assert.Null(TchArrowDecoder.Decode(BuildLegacy(fieldMode: 2), null));
    }

    [Fact]
    public void Decode_LegacyTruncatedPrefixes_ReturnsNull()
    {
        byte[] full = BuildLegacy(text2: "x", show2: true, x2: 1, y2: 2);
        for (int len = 0; len < full.Length; len++)
            Assert.Null(TchArrowDecoder.Decode(full[..len], null));
    }

    [Fact]
    public void Decode_LegacyNonFiniteOrInvalidGeometry_ReturnsNull()
    {
        Assert.Null(TchArrowDecoder.Decode(BuildLegacy(paperHeight: double.NaN), null));
        Assert.Null(TchArrowDecoder.Decode(BuildLegacy(paperHeight: 0.0), null));
        Assert.Null(TchArrowDecoder.Decode(BuildLegacy(x1: double.NaN), null));
        Assert.Null(TchArrowDecoder.Decode(BuildLegacy(layoutRotation: double.NaN), null));
        Assert.Null(TchArrowDecoder.Decode(BuildLegacy(points: new[] { (1.0, 2.0) }), null));
        Assert.Null(TchArrowDecoder.Decode(Array.Empty<byte>(), null));
    }

    [Fact]
    public void Decode_LegacyTruncatedBeforeArrowTypeByte_ReturnsNull()
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(100.0);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(3, 8);
        w.BitDouble(3.5);
        w.BitDouble(0.0);
        w.BitShort8(7);
        w.Bits(4, 8); // own 后即截断（无 arrowType 字节）
        Assert.Null(TchArrowDecoder.Decode(w.ToArray(), null));
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public void Decode_UnsupportedVer_ReturnsNull(int ver)
    {
        Assert.Null(TchArrowDecoder.Decode(new byte[] { (byte)ver, 0x11, 0x00 }, null));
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
        int arrowType = 2, string text1 = "0.38%", string text2 = "12.34",
        bool show2 = true, string tbf = "0",
        double x1 = 100.0, double y1 = 200.0, double x2 = 30.0, double y2 = 40.0,
        double layoutRotation = 0.25, double height = 3.5, double scale = 100.0,
        int own = 6, int own18 = 0x11,
        (double X, double Y)[]? points = null)
    {
        enc ??= s => EncV8(s);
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
        // 流内 Point3d 序 (Y, Z, X)
        main.BitDouble(y1); main.BitDouble(0.0); main.BitDouble(x1);
        main.Bits(0, 8);
        main.BitShort8(points.Length);
        foreach (var (px, py) in points)
        {
            main.RawDouble(px); main.RawDouble(py); main.BitDouble(0.0);
        }
        main.BitDouble(y2); main.BitDouble(0.0); main.BitDouble(x2);

        var t = new TchTestBitWriter();
        t.Utf16Str(Guid1);
        t.Utf16Str(enc(N(scale)));
        t.Utf16Str(enc(N(layoutRotation)));
        t.Utf16Str(enc(tbf));
        t.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        t.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        t.Utf16Str("{2143F26C-50DE-40D1-8DC1-33A8F24F5E74}");
        t.Utf16Str("0");
        t.Utf16Str(enc(N(height)));
        t.Utf16Str(enc("0"));
        t.Utf16Str(enc("7"));
        t.Utf16Str(enc(N(arrowType)));
        t.Utf16Str(text1);
        t.Utf16Str(enc("3"));
        t.Utf16Str(enc("1"));
        t.Utf16Str(enc("-1000"));
        t.Utf16Str(enc(show2 ? "1" : "0"));
        t.Utf16Str(text2);
        return (main.ToArray(), t.ToArray());
    }

    [Fact]
    public void Decode_V8Stream_PointsYzxOrderText2AndRotation()
    {
        var (main, text) = BuildStream(10, 0x11, s => EncV8(s));

        TchArrowGeom? g = TchArrowDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("0.38%", g!.Text1.Text);
        Assert.Equal(100.0, g.Text1.X, 3); // 第三值
        Assert.Equal(200.0, g.Text1.Y, 3); // 第一值
        Assert.Equal(350.0, g.Text1.Height, 3);
        Assert.Equal(2.0 * Math.PI - 0.25, g.Text1.RotationRad, 6);
        Assert.NotNull(g.Text2);
        Assert.Equal("12.34", g.Text2!.Text);
        Assert.Equal(30.0, g.Text2.X, 3);
        Assert.Equal(40.0, g.Text2.Y, 3);
    }

    [Fact]
    public void Decode_V10Stream_FullPathDecoded()
    {
        var (main, text) = BuildStream(11, 0x12, s => EncV10(s), own18: 0x12,
            layoutRotation: 0.0, scale: 200.0);

        TchArrowGeom? g = TchArrowDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("0.38%", g!.Text1.Text);
        Assert.Equal(100.0, g.Text1.X, 3);
        Assert.Equal(200.0, g.Text1.Y, 3);
        Assert.Equal(700.0, g.Text1.Height, 3);
        Assert.Equal(0.0, g.Text1.RotationRad, 6);
    }

    [Fact]
    public void Decode_StreamZeroPoints_UsesDefaultOffsetFormula()
    {
        var (main, text) = BuildStream(x1: 0.0, y1: 0.0, x2: 0.0, y2: 0.0, layoutRotation: 0.0);

        TchArrowGeom? g = TchArrowDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(50.0, g!.Text1.X, 3);
        Assert.Equal(105.0, g.Text1.Y, 3);
        Assert.NotNull(g.Text2);
        Assert.Equal(50.0, g.Text2!.X, 3);
        Assert.Equal(-105.0, g.Text2.Y, 3);
    }

    [Fact]
    public void Decode_StreamShow2False_NonEmptyText2Discarded()
    {
        var (main, text) = BuildStream(show2: false, text2: "12.34", layoutRotation: 0.0);

        TchArrowGeom? g = TchArrowDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("0.38%", g!.Text1.Text);
        Assert.Null(g.Text2);
    }

    [Fact]
    public void Decode_StreamErrorPaths_ReturnNull()
    {
        var (main, text) = BuildStream();
        Assert.Null(TchArrowDecoder.Decode(main, null));
        Assert.Null(TchArrowDecoder.Decode(main, Array.Empty<byte>()));
        var (mTbf, tTbf) = BuildStream(tbf: "1");
        Assert.Null(TchArrowDecoder.Decode(mTbf, tTbf));
        var (mOwn, tOwn) = BuildStream(own: 5);
        Assert.Null(TchArrowDecoder.Decode(mOwn, tOwn));
        var (mO18, tO18) = BuildStream(own18: 0x13);
        Assert.Null(TchArrowDecoder.Decode(mO18, tO18));
        var (mV, tV) = BuildStream(ver18: 0x13);
        Assert.Null(TchArrowDecoder.Decode(mV, tV));
        for (int len = 0; len < main.Length; len++)
            Assert.Null(TchArrowDecoder.Decode(main[..len], text));
        for (int len = 1; len < text.Length; len++)
            Assert.Null(TchArrowDecoder.Decode(main, text[..len]));
    }
}
