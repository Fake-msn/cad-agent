using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchIndexPointerDecoderTests
{
    private static void WriteFields(TchTestBitWriter w, int mode)
    {
        if (mode == 0) { w.BitLongZero(); return; }
        if (mode == 1)
        {
            w.BitLong8(1);
            w.InlineStr(Encoding.ASCII.GetBytes("DimPos"));
            w.BitShort8(2);
            w.Bits(2, 8);
            return;
        }
        if (mode == 2)
        {
            w.BitLong8(2);
            w.InlineStr(Encoding.ASCII.GetBytes("DimPos"));
            w.BitShort8(2);
            w.Bits(2, 8);
            w.InlineStr(Encoding.ASCII.GetBytes("TextStyleId"));
            w.BitShort8(208);
            return;
        }
        w.BitLong8(1);
        w.InlineStr(Encoding.ASCII.GetBytes("bad"));
        w.BitShort8(201);
    }

    private static void WriteShort(TchTestBitWriter w, int v)
    {
        if (v >= 0 && v <= 255) { w.BitShort8(v); return; }
        w.Bits(0, 2);
        w.Bits((ulong)(v & 0xff), 8);
        w.Bits((ulong)((v >> 8) & 0xff), 8);
    }

    private static byte[] BuildLegacy(
        int ver = 5, int own = 3, double scale = 100.0, double layoutRotation = 0.0,
        double paperHeight = 3.5, double textRotation = 0.0,
        int pidx = 0, double p1x = 10.0, double p1y = 20.0, double p2x = 30.0, double p2y = 40.0,
        double v1b0 = 5.0, double v1b8 = 2.0, double v1c0 = 7.0,
        string index = "1", string drawing = "DT01", string up = "UpText", string down = "DownText",
        string[]? list1 = null, string[]? list2 = null,
        double v268 = -1000.0, double v278 = 0.0, int v270 = 3, double v310 = 0.0, string text3 = "",
        int fieldMode = 0, int polyCount = 0)
    {
        list1 ??= new[] { "4" };
        list2 ??= new[] { "5a" };
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        w.BitDouble(scale);
        w.BitDouble(layoutRotation);
        w.Bits(0, 8);
        WriteFields(w, fieldMode);
        w.Bits(3, 8);
        w.BitDouble(paperHeight);
        w.BitDouble(textRotation);
        w.BitShort8(7);
        w.Bits((ulong)own, 8);
        w.Bits((ulong)pidx, 8);
        w.RawDouble(p1x); w.RawDouble(p1y);
        w.RawDouble(p2x); w.RawDouble(p2y);
        w.BitDouble(v1b0);
        w.BitDouble(v1b8);
        w.BitDouble(v1c0);
        w.InlineStr(Encoding.ASCII.GetBytes(index));
        w.InlineStr(Encoding.ASCII.GetBytes(drawing));
        w.InlineStr(Encoding.ASCII.GetBytes(up));
        w.InlineStr(Encoding.ASCII.GetBytes(down));
        if (own > 1)
        {
            w.Bits((ulong)list1.Length, 8);
            foreach (string s in list1) w.InlineStr(Encoding.ASCII.GetBytes(s));
            w.Bits((ulong)list2.Length, 8);
            foreach (string s in list2) w.InlineStr(Encoding.ASCII.GetBytes(s));
        }
        if (own >= 3)
        {
            w.BitDouble(v268);
            w.BitDouble(v278);
            w.Bits((ulong)v270, 8);
            w.Bits(0, 8); // poly flag
            WriteShort(w, polyCount); // point count
            w.BitDouble(v310);
            w.InlineStr(Encoding.ASCII.GetBytes(text3));
        }
        return w.ToArray();
    }

    [Fact]
    public void Decode_Legacy_DecodesAllTextsPositionsAndFields()
    {
        TchIndexPointerGeom? g = TchIndexPointerDecoder.Decode(BuildLegacy(), null);

        Assert.NotNull(g);
        Assert.Equal(0, g!.PointIndexStyle);
        Assert.Equal(10.0, g.P1X, 3);
        Assert.Equal(20.0, g.P1Y, 3);
        Assert.Equal(30.0, g.P2X, 3);
        Assert.Equal(40.0, g.P2Y, 3);
        Assert.Equal(5.0, g.RadiusRaw, 6);
        Assert.Equal(2.0, g.TextBaseLenRaw, 6);
        Assert.Equal(7.0, g.Aux1C0Raw, 6);
        Assert.Equal(0.0, g.BaseLen2Raw, 6);
        Assert.Equal("1", g.IndexLabel);
        Assert.Equal("DT01", g.DrawingLabel);
        Assert.Equal("UpText", g.UpText);
        Assert.Equal("DownText", g.DownText);
        Assert.Equal(3, g.Style270);
        Assert.Equal(new[] { "4" }, g.SubDrawings);
        Assert.Equal(new[] { "5a" }, g.SubIndexes);
        Assert.Equal(6, g.Texts.Count);

        // base = p2 + (v1b8*scale, 0) = (230, 40); height = 3.5*100 = 350
        Assert.Equal(TchIndexPointerDecoder.RoleUp, g.Texts[0].Role);
        Assert.Equal("UpText", g.Texts[0].Text);
        Assert.Equal(230.0, g.Texts[0].X, 3);
        Assert.Equal(390.0, g.Texts[0].Y, 3); // +350 法向
        Assert.Equal(350.0, g.Texts[0].Height, 3);
        Assert.Equal(TchIndexPointerDecoder.RoleDown, g.Texts[1].Role);
        Assert.Equal("DownText", g.Texts[1].Text);
        Assert.Equal(230.0, g.Texts[1].X, 3);
        Assert.Equal(-310.0, g.Texts[1].Y, 3);
        Assert.Equal(TchIndexPointerDecoder.RoleIndex, g.Texts[2].Role);
        Assert.Equal("1", g.Texts[2].Text);
        Assert.Equal(230.0, g.Texts[2].X, 3);
        Assert.Equal(215.0, g.Texts[2].Y, 3);
        Assert.Equal(TchIndexPointerDecoder.RoleDrawing, g.Texts[3].Role);
        Assert.Equal("DT01", g.Texts[3].Text);
        Assert.Equal(-135.0, g.Texts[3].Y, 3);
        // 子索引对：spacing = 2*v1b0*scale = 1000 → center (1230, 40)
        Assert.Equal(TchIndexPointerDecoder.RoleSubIndex, g.Texts[4].Role);
        Assert.Equal("5a", g.Texts[4].Text);
        Assert.Equal(1230.0, g.Texts[4].X, 3);
        Assert.Equal(215.0, g.Texts[4].Y, 3);
        Assert.Equal(TchIndexPointerDecoder.RoleSubDrawing, g.Texts[5].Role);
        Assert.Equal("4", g.Texts[5].Text);
        Assert.Equal(1230.0, g.Texts[5].X, 3);
        Assert.Equal(-135.0, g.Texts[5].Y, 3);
        Assert.All(g.Texts, t => Assert.Equal(0.0, t.RotationRad, 6));
    }

    [Fact]
    public void Decode_LegacyNoUpDown_EmitsBaseIndexAndDrawingOnly()
    {
        TchIndexPointerGeom? g = TchIndexPointerDecoder.Decode(
            BuildLegacy(own: 3, pidx: 1, index: "3", drawing: "DT01", up: "", down: "",
                list1: Array.Empty<string>(), list2: Array.Empty<string>()), null);

        Assert.NotNull(g);
        Assert.Equal(1, g!.PointIndexStyle);
        Assert.Equal(2, g.Texts.Count);
        Assert.Equal(TchIndexPointerDecoder.RoleIndex, g.Texts[0].Role);
        Assert.Equal("3", g.Texts[0].Text);
        Assert.Equal(215.0, g.Texts[0].Y, 3);
        Assert.Equal(TchIndexPointerDecoder.RoleDrawing, g.Texts[1].Role);
        Assert.Equal("DT01", g.Texts[1].Text);
    }

    [Fact]
    public void Decode_LegacyOwn1_AppliesDefaultsAndSkipsLists()
    {
        TchIndexPointerGeom? g = TchIndexPointerDecoder.Decode(
            BuildLegacy(own: 1, index: "1", drawing: "-", up: "", down: ""), null);

        Assert.NotNull(g);
        Assert.Empty(g!.SubDrawings);
        Assert.Empty(g.SubIndexes);
        Assert.Equal(3, g.Style270);
        Assert.Equal("", g.Text3);
        Assert.Equal(2, g.Texts.Count);
    }

    [Fact]
    public void Decode_LegacyOwn2_DecodesListsWithDefaults()
    {
        TchIndexPointerGeom? g = TchIndexPointerDecoder.Decode(
            BuildLegacy(own: 2, text3: "ignored", v268: 12.0, v270: 9, v310: 5.0), null);

        Assert.NotNull(g);
        Assert.Equal(3, g!.Style270);
        Assert.Equal("", g.Text3);
        Assert.Equal(0.0, g.BaseLen2Raw, 6);
        Assert.Equal(new[] { "4" }, g.SubDrawings);
        Assert.Equal(new[] { "5a" }, g.SubIndexes);
        Assert.Equal(6, g.Texts.Count);
    }

    [Fact]
    public void Decode_LegacyMismatchedListLengths_ReturnsNull()
    {
        Assert.Null(TchIndexPointerDecoder.Decode(
            BuildLegacy(own: 3, list1: new[] { "4", "4b" }, list2: new[] { "5a" }), null));
        Assert.Null(TchIndexPointerDecoder.Decode(
            BuildLegacy(own: 3, list1: new[] { "4" }, list2: new[] { "5a", "5b" }), null));
    }

    [Fact]
    public void Decode_LegacyPolyCountOverCap_ReturnsNull()
    {
        Assert.Null(TchIndexPointerDecoder.Decode(BuildLegacy(own: 4, polyCount: 2049), null));
    }

    [Fact]
    public void Decode_V8Stream_ListCountOverByte_ReturnsNull()
    {
        var many = new string[256];
        Array.Fill(many, "x");
        var (main, text) = BuildStream(list1: many, list2: Array.Empty<string>());

        Assert.Null(TchIndexPointerDecoder.Decode(main, text));
    }

    [Fact]
    public void Decode_LegacyPolyAndText3_Decoded()
    {
        TchIndexPointerGeom? g = TchIndexPointerDecoder.Decode(
            BuildLegacy(own: 4, text3: "T3", v310: 9.5), null);

        Assert.NotNull(g);
        Assert.Equal("T3", g!.Text3);
        Assert.Equal(9.5, g.BaseLen2Raw, 6);
        Assert.Equal(TchIndexPointerDecoder.RoleText3, g.Texts[^1].Role);
        Assert.Equal("T3", g.Texts[^1].Text);
    }

    [Fact]
    public void Decode_LegacyFieldTable_ObservedAndUnknown()
    {
        TchIndexPointerGeom? ok = TchIndexPointerDecoder.Decode(BuildLegacy(fieldMode: 1), null);
        Assert.NotNull(ok);
        Assert.Equal("DT01", ok!.DrawingLabel);
        TchIndexPointerGeom? ok2 = TchIndexPointerDecoder.Decode(BuildLegacy(fieldMode: 2), null);
        Assert.NotNull(ok2);
        Assert.Equal("DT01", ok2!.DrawingLabel);
        Assert.Null(TchIndexPointerDecoder.Decode(BuildLegacy(fieldMode: 999), null));
    }

    [Fact]
    public void Decode_LegacyTruncatedPrefixes_ReturnsNull()
    {
        byte[] full = BuildLegacy(text3: "x");
        for (int len = 0; len < full.Length; len++)
            Assert.Null(TchIndexPointerDecoder.Decode(full[..len], null));
    }

    [Fact]
    public void Decode_LegacyInvalidSymbolOrNonFinite_ReturnsNull()
    {
        Assert.Null(TchIndexPointerDecoder.Decode(BuildLegacy(own: 5), null));
        Assert.Null(TchIndexPointerDecoder.Decode(BuildLegacy(p1x: double.NaN), null));
        Assert.Null(TchIndexPointerDecoder.Decode(BuildLegacy(p2y: double.PositiveInfinity), null));
        Assert.Null(TchIndexPointerDecoder.Decode(BuildLegacy(paperHeight: double.NaN), null));
        Assert.Null(TchIndexPointerDecoder.Decode(BuildLegacy(paperHeight: 0.0), null));
        Assert.Null(TchIndexPointerDecoder.Decode(BuildLegacy(v1b0: double.NaN), null));
        Assert.Null(TchIndexPointerDecoder.Decode(BuildLegacy(v1b8: double.NaN), null));
        Assert.Null(TchIndexPointerDecoder.Decode(BuildLegacy(layoutRotation: double.NaN), null));
        Assert.Null(TchIndexPointerDecoder.Decode(Array.Empty<byte>(), null));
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
        int pidx = 0, double p1x = 10.0, double p1y = 20.0, double p2x = 30.0, double p2y = 40.0,
        double v1b0 = 5.0, double v1b8 = 2.0, double v1c0 = 7.0,
        string index = "2", string drawing = "3-25", string up = "自助洗车棚排水沟", string down = "参国标24J306",
        string[]? list1 = null, string[]? list2 = null,
        double v268 = -1000.0, double v278 = 0.0, int v270 = 3, double v310 = 0.0, string text3 = "",
        string tbf = "0", int ownVer = 5)
    {
        enc ??= s => EncV8(s);
        list1 ??= Array.Empty<string>();
        list2 ??= Array.Empty<string>();
        string N(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var main = new TchTestBitWriter();
        main.Bits((ulong)ver, 8);
        main.Bits((ulong)ver18, 8);
        main.BitLongZero();
        main.Bits(4, 8);
        main.Bits((ulong)ver18, 8);
        main.Bits((ulong)ownVer, 8);
        main.Bits((ulong)ver18, 8);
        main.RawDouble(p1x); main.RawDouble(p1y);
        main.RawDouble(p2x); main.RawDouble(p2y);
        main.Bits(0, 8);
        main.BitShort8(0);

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
        t.Utf16Str(enc(N(pidx)));
        t.Utf16Str(enc(N(v1b0)));
        t.Utf16Str(enc(N(v1b8)));
        t.Utf16Str(enc(N(v1c0)));
        t.Utf16Str(index);
        t.Utf16Str(drawing);
        t.Utf16Str(up);
        t.Utf16Str(down);
        t.Utf16Str(enc(N(list1.Length)));
        foreach (string s in list1) t.Utf16Str(s);
        t.Utf16Str(enc(N(list2.Length)));
        foreach (string s in list2) t.Utf16Str(s);
        t.Utf16Str(enc(N(v268)));
        t.Utf16Str(enc(N(v278)));
        t.Utf16Str(enc(N(v270)));
        t.Utf16Str(enc(N(v310)));
        t.Utf16Str(text3);
        return (main.ToArray(), t.ToArray());
    }

    [Fact]
    public void Decode_V8Stream_DecodesUpDownAndIndexLabels()
    {
        var (main, text) = BuildStream(10, 0x11, s => EncV8(s));

        TchIndexPointerGeom? g = TchIndexPointerDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(0, g!.PointIndexStyle);
        Assert.Equal(10.0, g.P1X, 3);
        Assert.Equal(20.0, g.P1Y, 3);
        Assert.Equal(30.0, g.P2X, 3);
        Assert.Equal(40.0, g.P2Y, 3);
        Assert.Equal("2", g.IndexLabel);
        Assert.Equal("3-25", g.DrawingLabel);
        Assert.Equal("自助洗车棚排水沟", g.UpText);
        Assert.Equal("参国标24J306", g.DownText);
        Assert.Equal(3, g.Style270);
        // base = p2 + (2*50, 0) = (130, 40); height = 175
        Assert.Equal(4, g.Texts.Count);
        Assert.Equal(TchIndexPointerDecoder.RoleUp, g.Texts[0].Role);
        Assert.Equal(130.0, g.Texts[0].X, 3);
        Assert.Equal(215.0, g.Texts[0].Y, 3);
        Assert.Equal(175.0, g.Texts[0].Height, 3);
        Assert.Equal(TchIndexPointerDecoder.RoleDown, g.Texts[1].Role);
        Assert.Equal(-135.0, g.Texts[1].Y, 3);
        Assert.Equal("2", g.Texts[2].Text);
        Assert.Equal(TchIndexPointerDecoder.RoleDrawing, g.Texts[3].Role);
        Assert.Equal("3-25", g.Texts[3].Text);
    }

    [Fact]
    public void Decode_V10Stream_FullPathWithSubIndexesAndLayoutRotation()
    {
        var (main, text) = BuildStream(11, 0x12, s => EncV10(s),
            scale: 100.0, layoutRotation: 0.25, pidx: 1,
            p1x: 0.0, p1y: 0.0, p2x: 100.0, p2y: 100.0,
            v1b0: 5.0, v1b8: 1.0, v1c0: 7.0,
            index: "B", drawing: "8", up: "入口坡道", down: "参西南18J812",
            list1: new[] { "4" }, list2: new[] { "5a" }, text3: "T3");

        TchIndexPointerGeom? g = TchIndexPointerDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(1, g!.PointIndexStyle);
        Assert.Equal("T3", g.Text3);
        Assert.Equal(7, g.Texts.Count); // up, down, idx, drw, sub2, t3
        double len = 1.0 * 100.0;
        double bx = 100.0 + Math.Cos(0.25) * len;
        double by = 100.0 + Math.Sin(0.25) * len;
        Assert.Equal(bx + Math.Cos(0.25 + Math.PI / 2) * 350.0, g.Texts[0].X, 3);
        Assert.Equal(by + Math.Sin(0.25 + Math.PI / 2) * 350.0, g.Texts[0].Y, 3);
        Assert.Equal(0.25, g.Texts[0].RotationRad, 6);
        Assert.Equal(TchIndexPointerDecoder.RoleSubIndex, g.Texts[4].Role);
        Assert.Equal("5a", g.Texts[4].Text);
        Assert.Equal(bx + Math.Cos(0.25) * 1000.0, g.Texts[4].X, 3);
        Assert.Equal(by + Math.Sin(0.25) * 1000.0 + 175.0, g.Texts[4].Y, 3);
        Assert.Equal(TchIndexPointerDecoder.RoleSubDrawing, g.Texts[5].Role);
        Assert.Equal("4", g.Texts[5].Text);
        Assert.Equal(TchIndexPointerDecoder.RoleText3, g.Texts[6].Role);
    }

    [Fact]
    public void Decode_StreamErrorPaths_ReturnNull()
    {
        var (main, text) = BuildStream();
        Assert.Null(TchIndexPointerDecoder.Decode(main, null));
        Assert.Null(TchIndexPointerDecoder.Decode(main, Array.Empty<byte>()));
        var (mTbf, tTbf) = BuildStream(tbf: "1");
        Assert.Null(TchIndexPointerDecoder.Decode(mTbf, tTbf));
        var (mV, tV) = BuildStream(ver18: 0x13);
        Assert.Null(TchIndexPointerDecoder.Decode(mV, tV));
        var (mOwn, tOwn) = BuildStream(ownVer: 4);
        Assert.Null(TchIndexPointerDecoder.Decode(mOwn, tOwn));
        for (int len = 0; len < main.Length; len++)
            Assert.Null(TchIndexPointerDecoder.Decode(main[..len], text));
        for (int len = 1; len < text.Length; len++)
            Assert.Null(TchIndexPointerDecoder.Decode(main, text[..len]));
    }

    [Fact]
    public void Decode_StreamNonFiniteValues_ReturnNull()
    {
        var (m1, t1) = BuildStream(p1x: double.NaN);
        Assert.Null(TchIndexPointerDecoder.Decode(m1, t1));
        var (m2, t2) = BuildStream(p2y: double.PositiveInfinity);
        Assert.Null(TchIndexPointerDecoder.Decode(m2, t2));
        var (m3, t3) = BuildStream(paperHeight: 0.0);
        Assert.Null(TchIndexPointerDecoder.Decode(m3, t3));
        var (m4, t4) = BuildStream(v1b0: double.NaN);
        Assert.Null(TchIndexPointerDecoder.Decode(m4, t4));
        var (m5, t5) = BuildStream(layoutRotation: double.NaN);
        Assert.Null(TchIndexPointerDecoder.Decode(m5, t5));
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public void Decode_UnsupportedVer7or8_ReturnsNull(int ver)
    {
        Assert.Null(TchIndexPointerDecoder.Decode(new byte[] { (byte)ver, 0x11, 0x00 }, null));
    }
}
