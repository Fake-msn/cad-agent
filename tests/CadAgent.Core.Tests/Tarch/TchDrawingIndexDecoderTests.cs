using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchDrawingIndexDecoderTests
{
    private static void WriteFields(TchTestBitWriter w, int mode)
    {
        if (mode == 0) { w.BitLongZero(); return; }
        if (mode == 1)
        {
            w.BitLong8(1);
            w.InlineStr(Encoding.ASCII.GetBytes("Ydist"));
            w.BitShort8(200);
            w.BitDouble(2.0);
            return;
        }
        w.BitLong8(1);
        w.InlineStr(Encoding.ASCII.GetBytes("bad"));
        w.BitShort8(201);
    }

    private static byte[] BuildLegacy(
        int ver = 5, int ownVer = 2, double scale = 160.0, double layoutRotation = 0.0,
        double paperHeight = 3.5, double textRotation = 0.0,
        double x = -81759.982, double y = 13533.5892,
        double d190 = 3.75, double d1a0 = 0.0,
        string index = "1", string drawing = "A20", string scaleText = "1:100",
        double d1d0 = 3.5, double d1d8 = 9.64286, int isDrawScale = 0, int oldStyle = 2,
        double d1e0 = 0.0, int fieldMode = 0)
    {
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        if (ver > 1) w.BitDouble(scale);
        if (ver > 2) w.BitDouble(layoutRotation);
        if (ver > 3) w.Bits(0, 8);
        if (ver > 4) WriteFields(w, fieldMode);
        w.Bits(3, 8); // TDbSymbWithText legacy ver_w=3
        w.BitDouble(paperHeight);
        w.BitDouble(textRotation);
        w.BitShort8(7);
        w.Bits((ulong)ownVer, 8);
        w.RawDouble(x);
        w.RawDouble(y);
        w.BitDouble(d190);
        w.BitDouble(d1a0);
        w.InlineStr(Encoding.ASCII.GetBytes(index));
        w.InlineStr(Encoding.ASCII.GetBytes(drawing));
        if (ownVer >= 2)
        {
            w.InlineStr(Encoding.ASCII.GetBytes(scaleText));
            w.BitDouble(d1d0);
            w.BitDouble(d1d8);
            w.Bits((ulong)isDrawScale, 8);
            w.Bits((ulong)oldStyle, 8);
            w.BitDouble(d1e0);
        }
        return w.ToArray();
    }

    [Fact]
    public void Decode_LegacyOwn2_DecodesLabelsAtCenterWithHalfHeightOffsets()
    {
        TchDrawingIndexGeom? g = TchDrawingIndexDecoder.Decode(BuildLegacy(), null);

        Assert.NotNull(g);
        Assert.Equal("1", g!.IndexLabel);
        Assert.Equal("A20", g.DrawingLabel);
        Assert.Equal("1:100", g.ScaleText);
        Assert.Equal(-81759.982, g.CenterX, 3);
        Assert.Equal(13533.5892, g.CenterY, 3);
        Assert.Equal(160.0, g.ScaleFactor, 6);
        Assert.Equal(3.5, g.PaperHeight, 6);
        Assert.Equal(3.75, g.D190, 6);
        Assert.False(g.IsDrawScale);
        Assert.Equal(2, g.OldStyle);
        Assert.Equal(2, g.Texts.Count);
        Assert.Equal(TchDrawingIndexDecoder.RoleIndex, g.Texts[0].Role);
        Assert.Equal("1", g.Texts[0].Text);
        Assert.Equal(-81759.982, g.Texts[0].X, 3);
        Assert.Equal(13533.5892 + 280.0, g.Texts[0].Y, 3);
        Assert.Equal(560.0, g.Texts[0].Height, 3);
        Assert.Equal(TchDrawingIndexDecoder.RoleDrawing, g.Texts[1].Role);
        Assert.Equal("A20", g.Texts[1].Text);
        Assert.Equal(13533.5892 - 280.0, g.Texts[1].Y, 3);
        Assert.Equal(560.0, g.Texts[1].Height, 3);
        Assert.Equal(0.0, g.Texts[1].RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyOnlyIndex_AnchorsAtCenter()
    {
        TchDrawingIndexGeom? g = TchDrawingIndexDecoder.Decode(
            BuildLegacy(index: "A", drawing: "", scaleText: "1:100"), null);

        Assert.NotNull(g);
        TchDrawingIndexText t = Assert.Single(g!.Texts);
        Assert.Equal(TchDrawingIndexDecoder.RoleIndex, t.Role);
        Assert.Equal("A", t.Text);
        Assert.Equal(-81759.982, t.X, 3);
        Assert.Equal(13533.5892, t.Y, 3);
        Assert.Equal(560.0, t.Height, 3);
    }

    [Fact]
    public void Decode_LegacyDrawScale_AddsScaleTextAtDecodedXDistAndLayoutAngle()
    {
        TchDrawingIndexGeom? g = TchDrawingIndexDecoder.Decode(
            BuildLegacy(index: "1", drawing: "", scaleText: "1:50", isDrawScale: 1,
                layoutRotation: 0.25, scale: 50.0, d1d0: 3.5, d1d8: 9.0), null);

        Assert.NotNull(g);
        Assert.True(g!.IsDrawScale);
        Assert.Equal(2, g.Texts.Count);
        TchDrawingIndexText s = g.Texts[1];
        Assert.Equal(TchDrawingIndexDecoder.RoleScale, s.Role);
        Assert.Equal("1:50", s.Text);
        Assert.Equal(-81759.982 + Math.Cos(0.25) * 450.0, s.X, 3);
        Assert.Equal(13533.5892 + Math.Sin(0.25) * 450.0, s.Y, 3);
        Assert.Equal(175.0, s.Height, 3);
        Assert.Equal(0.25, s.RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyOwn1_AppliesDefaults()
    {
        TchDrawingIndexGeom? g = TchDrawingIndexDecoder.Decode(
            BuildLegacy(ownVer: 1, index: "B", drawing: "", scale: 100.0, d190: 3.5), null);

        Assert.NotNull(g);
        Assert.Equal("1:100", g!.ScaleText);
        Assert.Equal(3.5, g.ScaleHeightRaw, 6);
        Assert.Equal(3.5 * 9.0 / 7.0, g.ScaleXDistRaw, 6);
        Assert.False(g.IsDrawScale);
        Assert.Equal(2, g.OldStyle);
        Assert.Equal(0.0, g.D1E0, 6);
        Assert.Equal("B", Assert.Single(g.Texts).Text);
    }

    [Fact]
    public void Decode_LegacyVer1Own0_AppliesAllDefaults()
    {
        TchDrawingIndexGeom? g = TchDrawingIndexDecoder.Decode(
            BuildLegacy(ver: 1, ownVer: 0, index: "A", drawing: "B"), null);

        Assert.NotNull(g);
        Assert.Equal("1:100", g!.ScaleText);
        Assert.Equal(1.0, g.ScaleFactor, 6);
        Assert.Equal(3.5, g.PaperHeight, 6);
        Assert.False(g.IsDrawScale);
        Assert.Equal(2, g.OldStyle);
        Assert.Equal(0.0, g.D1E0, 6);
        Assert.Equal(2, g.Texts.Count);
        Assert.Equal(TchDrawingIndexDecoder.RoleIndex, g.Texts[0].Role);
        Assert.Equal("A", g.Texts[0].Text);
        Assert.Equal(3.5, g.Texts[0].Height, 3);
        Assert.Equal("B", g.Texts[1].Text);
    }

    [Fact]
    public void Decode_LegacyFieldTable_ObservedAndUnknown()
    {
        TchDrawingIndexGeom? ok = TchDrawingIndexDecoder.Decode(BuildLegacy(fieldMode: 1), null);
        Assert.NotNull(ok);
        Assert.Equal("A20", ok!.DrawingLabel);
        Assert.Null(TchDrawingIndexDecoder.Decode(BuildLegacy(fieldMode: 999), null));
    }

    [Fact]
    public void Decode_LegacyV6StreamContainer_ReadsStringsFromStreamAndTrimsNul()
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
        main.Bits(2, 8); // own=2
        main.RawDouble(10.0);
        main.RawDouble(20.0);
        main.BitDouble(4.0);
        main.BitDouble(0.0);
        main.BitDouble(3.5);
        main.BitDouble(9.0);
        main.Bits(1, 8);
        main.Bits(2, 8);
        main.BitDouble(0.0);
        var text = new TchTestBitWriter();
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str("Idx\0");
        text.Utf16Str("Drw\0");
        text.Utf16Str("1:50\0");

        TchDrawingIndexGeom? g = TchDrawingIndexDecoder.Decode(main.ToArray(), text.ToArray());

        Assert.NotNull(g);
        Assert.Equal("Idx", g!.IndexLabel);
        Assert.Equal("Drw", g.DrawingLabel);
        Assert.Equal("1:50", g.ScaleText);
        Assert.Equal(10.0, g.CenterX, 3);
        Assert.Equal(20.0, g.CenterY, 3);
        Assert.Equal(175.0, g.Texts[0].Height, 3);
        Assert.Equal(0.25, g.Texts[0].RotationRad, 6);
        Assert.Equal(3, g.Texts.Count);
    }

    [Fact]
    public void Decode_LegacyTruncatedPrefixes_ReturnsNull()
    {
        byte[] full = BuildLegacy(isDrawScale: 1);
        for (int len = 0; len < full.Length; len++)
            Assert.Null(TchDrawingIndexDecoder.Decode(full[..len], null));
    }

    [Fact]
    public void Decode_LegacyInvalidVersionOrNonFinite_ReturnsNull()
    {
        Assert.Null(TchDrawingIndexDecoder.Decode(BuildLegacy(ownVer: 3), null));
        Assert.Null(TchDrawingIndexDecoder.Decode(BuildLegacy(x: double.NaN), null));
        Assert.Null(TchDrawingIndexDecoder.Decode(BuildLegacy(y: double.PositiveInfinity), null));
        Assert.Null(TchDrawingIndexDecoder.Decode(BuildLegacy(paperHeight: double.NaN), null));
        Assert.Null(TchDrawingIndexDecoder.Decode(BuildLegacy(paperHeight: 0.0), null));
        Assert.Null(TchDrawingIndexDecoder.Decode(BuildLegacy(d190: double.NaN), null));
        Assert.Null(TchDrawingIndexDecoder.Decode(BuildLegacy(layoutRotation: double.NaN), null));
        Assert.Null(TchDrawingIndexDecoder.Decode(BuildLegacy(d1d0: double.NaN), null));
        Assert.Null(TchDrawingIndexDecoder.Decode(Array.Empty<byte>(), null));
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
        double scale = 50.0, double layoutRotation = 0.0,
        double paperHeight = 3.5, double textRotation = 0.0,
        double cx = 126889.17, double cy = 20938.1677,
        double d190 = 4.0, double d1a0 = 0.0,
        string index = "1", string drawing = "", string scaleText = "1:100",
        double d1d0 = 3.5, double d1d8 = 9.0, int isDrawScale = 0, int oldStyle = 2,
        double d1e0 = 0.7, double d198 = 6.0, string tbf = "0", int ownVer = 3)
    {
        enc ??= s => EncV8(s);
        string N(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var main = new TchTestBitWriter();
        main.Bits((ulong)ver, 8);
        main.Bits((ulong)ver18, 8);
        main.BitLongZero();
        main.Bits(4, 8); // TDbSymbWithText new gate
        main.Bits((ulong)ver18, 8);
        main.Bits((ulong)ownVer, 8); // DrawingIndex own gate ver（实测 3）
        main.Bits((ulong)ver18, 8);
        main.RawDouble(cx);
        main.RawDouble(cy);

        var t = new TchTestBitWriter();
        t.Utf16Str(Guid1);
        t.Utf16Str(enc(N(scale)));
        t.Utf16Str(enc(N(layoutRotation)));
        t.Utf16Str(enc(tbf));
        t.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        t.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        t.Utf16Str(Guid2);
        t.Utf16Str(enc("0"));
        t.Utf16Str(enc(N(paperHeight)));
        t.Utf16Str(enc(N(textRotation)));
        t.Utf16Str(enc("7"));
        t.Utf16Str(enc(N(d190)));
        t.Utf16Str(enc(N(d1a0)));
        t.Utf16Str(index + "\0");
        t.Utf16Str(drawing);
        t.Utf16Str(scaleText + "\0");
        t.Utf16Str(enc(N(d1d0)));
        t.Utf16Str(enc(N(d1d8)));
        t.Utf16Str(enc(N(isDrawScale)));
        t.Utf16Str(enc(N(oldStyle)));
        t.Utf16Str(enc(N(d1e0)));
        t.Utf16Str(enc(N(d198)));
        return (main.ToArray(), t.ToArray());
    }

    [Fact]
    public void Decode_V8Stream_DecodesFieldsAndSingleIndexText()
    {
        var (main, text) = BuildStream();

        TchDrawingIndexGeom? g = TchDrawingIndexDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("1", g!.IndexLabel);
        Assert.Equal("", g.DrawingLabel);
        Assert.Equal("1:100", g.ScaleText);
        Assert.Equal(126889.17, g.CenterX, 2);
        Assert.Equal(20938.1677, g.CenterY, 2);
        Assert.Equal(50.0, g.ScaleFactor, 6);
        Assert.Equal(3.5, g.PaperHeight, 6);
        Assert.Equal(4.0, g.D190, 6);
        Assert.Equal(0.7, g.D1E0, 6);
        Assert.Equal(6.0, g.D198, 6);
        Assert.Equal(2, g.OldStyle);
        Assert.False(g.IsDrawScale);
        TchDrawingIndexText t = Assert.Single(g.Texts);
        Assert.Equal(TchDrawingIndexDecoder.RoleIndex, t.Role);
        Assert.Equal("1", t.Text);
        Assert.Equal(126889.17, t.X, 2);
        Assert.Equal(20938.1677, t.Y, 2);
        Assert.Equal(175.0, t.Height, 3);
        Assert.Equal(0.0, t.RotationRad, 3);
    }

    [Fact]
    public void Decode_V10Stream_FullPathWithDrawingLabelAndScaleText()
    {
        var (main, text) = BuildStream(11, 0x12, s => EncV10(s),
            scale: 200.0, layoutRotation: 0.25, paperHeight: 3.5, textRotation: 0.0,
            cx: 100.0, cy: 200.0, d190: 5.0, d1a0: 1.0,
            index: "B", drawing: "A20", scaleText: "1:50",
            d1d0: 3.5, d1d8: 9.0, isDrawScale: 1, oldStyle: 2, d1e0: 0.0, d198: 6.0);

        TchDrawingIndexGeom? g = TchDrawingIndexDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("B", g!.IndexLabel);
        Assert.Equal("A20", g.DrawingLabel);
        Assert.Equal("1:50", g.ScaleText);
        Assert.True(g.IsDrawScale);
        Assert.Equal(3, g.Texts.Count);
        Assert.Equal(TchDrawingIndexDecoder.RoleIndex, g.Texts[0].Role);
        Assert.Equal(200.0 + 350.0, g.Texts[0].Y, 3);
        Assert.Equal(700.0, g.Texts[0].Height, 3);
        Assert.Equal(TchDrawingIndexDecoder.RoleDrawing, g.Texts[1].Role);
        Assert.Equal(200.0 - 350.0, g.Texts[1].Y, 3);
        TchDrawingIndexText s = g.Texts[2];
        Assert.Equal(TchDrawingIndexDecoder.RoleScale, s.Role);
        Assert.Equal(100.0 + Math.Cos(0.25) * 1800.0, s.X, 3);
        Assert.Equal(200.0 + Math.Sin(0.25) * 1800.0, s.Y, 3);
        Assert.Equal(700.0, s.Height, 3);
        Assert.Equal(0.25, s.RotationRad, 6);
    }

    [Fact]
    public void Decode_StreamErrorPaths_ReturnNull()
    {
        var (main, text) = BuildStream();
        Assert.Null(TchDrawingIndexDecoder.Decode(main, null));
        Assert.Null(TchDrawingIndexDecoder.Decode(main, Array.Empty<byte>()));
        var (mTbf, tTbf) = BuildStream(tbf: "1");
        Assert.Null(TchDrawingIndexDecoder.Decode(mTbf, tTbf));
        var (mV, tV) = BuildStream(ver18: 0x13);
        Assert.Null(TchDrawingIndexDecoder.Decode(mV, tV));
        var (mOwn, tOwn) = BuildStream(ownVer: 2);
        Assert.Null(TchDrawingIndexDecoder.Decode(mOwn, tOwn));
        for (int len = 0; len < main.Length; len++)
            Assert.Null(TchDrawingIndexDecoder.Decode(main[..len], text));
        for (int len = 1; len < text.Length; len++)
            Assert.Null(TchDrawingIndexDecoder.Decode(main, text[..len]));
    }

    [Fact]
    public void Decode_StreamNonFiniteOrInvalidValues_ReturnsNull()
    {
        var (m1, t1) = BuildStream(d190: double.NaN);
        Assert.Null(TchDrawingIndexDecoder.Decode(m1, t1));
        var (m2, t2) = BuildStream(paperHeight: double.NaN);
        Assert.Null(TchDrawingIndexDecoder.Decode(m2, t2));
        var (m3, t3) = BuildStream(paperHeight: 0.0);
        Assert.Null(TchDrawingIndexDecoder.Decode(m3, t3));
        var (m4, t4) = BuildStream(cx: double.NaN);
        Assert.Null(TchDrawingIndexDecoder.Decode(m4, t4));
        var (m5, t5) = BuildStream(layoutRotation: double.NaN);
        Assert.Null(TchDrawingIndexDecoder.Decode(m5, t5));
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public void Decode_UnsupportedVer7or8_ReturnsNull(int ver)
    {
        Assert.Null(TchDrawingIndexDecoder.Decode(new byte[] { (byte)ver, 0x11, 0x00 }, null));
    }
}
