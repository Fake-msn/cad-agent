using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchAxisLabelDecoderTests
{
    private sealed record LabelSpec(string Text, int Flags = 0, double Offset = 0.0,
        double? D1 = null, double? D2 = null, double? D3 = null, double? D4 = null);

    private static void WriteShort(TchTestBitWriter w, int v)
    {
        if (v >= 0 && v <= 255) { w.BitShort8(v); return; }
        w.Bits(0, 2);
        w.Bits((ulong)(v & 0xff), 8);
        w.Bits((ulong)((v >> 8) & 0xff), 8);
    }

    private static byte[] BuildLegacy(
        int ver = 5, int own = 4, double scale = 100.0, double layout = 0.0,
        double x1 = 10.0, double y1 = 20.0, double x2 = 110.0, double y2 = 20.0,
        LabelSpec[]? labels = null, double bulge = 0.0,
        double v1e0 = 0.0, double v1e8 = 40.0, double v1f0 = 40.0, double v1f8 = 4.0,
        int u210 = 7, int u212 = 0, int f150 = 0, int fieldMode = 0)
    {
        labels ??= new[] { new LabelSpec("1"), new LabelSpec("2") };
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        w.BitDouble(scale);
        w.BitDouble(layout);
        w.Bits(0, 8);
        WriteFields(w, fieldMode);
        w.Bits((ulong)own, 8);
        if (own < 3) w.Bits((ulong)f150, 8); else WriteShort(w, f150);
        w.RawDouble(x1); w.RawDouble(y1);
        w.RawDouble(x2); w.RawDouble(y2);
        w.BitDouble(bulge);
        if (own < 6) w.Bits((ulong)labels.Length, 8); else WriteShort(w, labels.Length);
        foreach (LabelSpec l in labels)
        {
            if (own < 3) w.Bits((ulong)l.Flags, 8); else WriteShort(w, l.Flags);
            w.InlineStr(Encoding.ASCII.GetBytes(l.Text));
            w.BitDouble(l.Offset);
            if (own > 2)
            {
                if ((l.Flags & 0x80) != 0) w.BitDouble(l.D1 ?? 1.0);
                if ((l.Flags & 0x100) != 0) w.BitDouble(l.D2 ?? 2.0);
            }
            if (own > 4)
            {
                if ((l.Flags & 0x400) != 0) w.BitDouble(l.D3 ?? 3.0);
                if ((l.Flags & 0x800) != 0) w.BitDouble(l.D4 ?? 4.0);
            }
        }
        w.BitDouble(v1e0);
        w.BitDouble(v1e8);
        if (own >= 3) w.BitDouble(v1f0);
        w.BitDouble(v1f8);
        if (own > 3) WriteShort(w, u210);
        if (own > 4) WriteShort(w, u212);
        return w.ToArray();
    }

    private static void WriteFields(TchTestBitWriter w, int mode)
    {
        if (mode == 0) { w.BitLongZero(); return; }
        if (mode == 1)
        {
            w.BitLong8(1);
            w.InlineStr(Encoding.ASCII.GetBytes("Field0"));
            w.BitShort8(0);
            w.Bit(true);
            return;
        }
        w.BitLong8(1);
        w.InlineStr(Encoding.ASCII.GetBytes("bad"));
        w.BitShort8(201);
    }

    [Fact]
    public void Decode_Legacy_DecodesAxisSegmentLabelsAndGlobalFields()
    {
        TchAxisLabelGeom? g = TchAxisLabelDecoder.Decode(BuildLegacy(), null);

        Assert.NotNull(g);
        Assert.Equal(4, g!.OwnVersion);
        Assert.Equal(0, g.F150);
        Assert.Equal(10.0, g.P160X, 3);
        Assert.Equal(20.0, g.P160Y, 3);
        Assert.Equal(110.0, g.P178X, 3);
        Assert.Equal(20.0, g.P178Y, 3);
        Assert.Equal(0.0, g.Bulge, 6);
        Assert.Equal(0.0, g.V1E0, 6);
        Assert.Equal(40.0, g.V1E8, 6);
        Assert.Equal(40.0, g.V1F0, 6);
        Assert.Equal(4.0, g.V1F8, 6);
        Assert.Equal(7, g.U210);
        Assert.Equal(0, g.U212);
        Assert.Equal(100.0, g.ScaleFactor, 6);
        Assert.Equal(2, g.Labels.Count);
        Assert.Equal(2, g.Texts.Count);
        Assert.Equal("1", g.Texts[0].Text);
        Assert.Equal(10.0, g.Texts[0].X, 3);
        Assert.Equal(20.0, g.Texts[0].Y, 3);
        Assert.Equal(350.0, g.Texts[0].Height, 3);
        Assert.Equal("2", g.Texts[1].Text);
        Assert.Equal(110.0, g.Texts[1].X, 3);
        Assert.Equal(0.0, g.Texts[1].RotationRad, 6);
    }

    [Fact]
    public void Decode_LegacyWithOptionalFlagDoubles_Decoded()
    {
        var labels = new[]
        {
            new LabelSpec("A", 0x180, 1.0, D1: 1.5, D2: 2.5),
            new LabelSpec("B", 0x480, 2.0, D1: 3.5, D3: 4.5), // 0x480=0x400|0x80
        };
        TchAxisLabelGeom? g = TchAxisLabelDecoder.Decode(BuildLegacy(own: 5, labels: labels, u212: 3), null);

        Assert.NotNull(g);
        Assert.Equal(2, g!.Labels.Count);
        Assert.Equal(1.5, g.Labels[0].D1!.Value, 6);
        Assert.Equal(2.5, g.Labels[0].D2!.Value, 6);
        Assert.Null(g.Labels[0].D3);
        Assert.Equal(3.5, g.Labels[1].D1!.Value, 6);
        Assert.Null(g.Labels[1].D2);
        Assert.Equal(4.5, g.Labels[1].D3!.Value, 6);
        Assert.Null(g.Labels[1].D4);
        Assert.Equal(3, g.U212);
        Assert.Equal("A", g.Texts[0].Text);
    }

    [Fact]
    public void Decode_LegacyOwn6_UsesShortCountAndFlags()
    {
        TchAxisLabelGeom? g = TchAxisLabelDecoder.Decode(
            BuildLegacy(own: 6, labels: new[] { new LabelSpec("X", 0), new LabelSpec("Y", 0) }), null);

        Assert.NotNull(g);
        Assert.Equal("X", g!.Labels[0].Text);
        Assert.Equal("Y", g.Labels[1].Text);
    }

    [Fact]
    public void Decode_LegacyOwn2_DefaultsF150AndV1F0()
    {
        TchAxisLabelGeom? g = TchAxisLabelDecoder.Decode(
            BuildLegacy(own: 2, f150: 9, v1e8: 33.0, v1f0: 99.0, u210: 0,
                labels: new[] { new LabelSpec("A") }), null);

        Assert.NotNull(g);
        Assert.Equal(9, g!.F150);
        Assert.Equal(33.0, g.V1E8, 6);
        Assert.Equal(33.0, g.V1F0, 6); // own<3 默认 v1f0 = v1e8
        Assert.Equal(1, g.Texts.Count);
        Assert.Equal(60.0, g.Texts[0].X, 3); // 单标签取中点
        Assert.Equal(20.0, g.Texts[0].Y, 3);
    }

    [Fact]
    public void Decode_LegacyOwn1_AppliesDefaults()
    {
        TchAxisLabelGeom? g = TchAxisLabelDecoder.Decode(
            BuildLegacy(own: 1, f150: 12, v1e8: 33.0, labels: new[] { new LabelSpec("A") }), null);

        Assert.NotNull(g);
        Assert.Equal(1, g!.OwnVersion);
        Assert.Equal(12, g.F150);
        Assert.Equal(33.0, g.V1F0, 6);
        Assert.Equal(0, g.U210);
        Assert.Equal(0, g.U212);
        Assert.Equal(60.0, Assert.Single(g.Texts).X, 3);
    }

    [Fact]
    public void Decode_LegacyOwn3_ReadsShortF150AndFlagsWithDefaults()
    {
        var labels = new[]
        {
            new LabelSpec("1-A", 0x80, 1.0, D1: 5.0),
            new LabelSpec("1-B", 0, 2.0),
        };
        TchAxisLabelGeom? g = TchAxisLabelDecoder.Decode(
            BuildLegacy(own: 3, f150: 300, labels: labels, v1f0: 77.0, u210: 9, u212: 9), null);

        Assert.NotNull(g);
        Assert.Equal(300, g!.F150);
        Assert.Equal(5.0, g.Labels[0].D1!.Value, 6);
        Assert.Equal(77.0, g.V1F0, 6);
        Assert.Equal(0, g.U210);
        Assert.Equal(0, g.U212);
        Assert.Equal(2, g.Texts.Count);
    }

    [Fact]
    public void Decode_LegacyEmptyLabels_SkipsEmptyTextsAndKeepsLayoutPositions()
    {
        var labels = new[]
        {
            new LabelSpec("A"),
            new LabelSpec(""),
            new LabelSpec(" "),
            new LabelSpec("B"),
        };
        TchAxisLabelGeom? g = TchAxisLabelDecoder.Decode(BuildLegacy(own: 4, labels: labels), null);

        Assert.NotNull(g);
        Assert.Equal(4, g!.Labels.Count);
        Assert.Equal(2, g.Texts.Count);
        Assert.Equal("A", g.Texts[0].Text);
        Assert.Equal(10.0, g.Texts[0].X, 3);
        Assert.Equal("B", g.Texts[1].Text);
        Assert.Equal(110.0, g.Texts[1].X, 3);
        Assert.All(g.Texts, t => Assert.False(string.IsNullOrWhiteSpace(t.Text)));
    }

    [Fact]
    public void Decode_LegacyCountOverCap_ReturnsNull()
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(100.0);
        w.BitDouble(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(6, 8); // own=6：count 走 BitShort
        WriteShort(w, 0);
        w.RawDouble(0.0); w.RawDouble(0.0);
        w.RawDouble(100.0); w.RawDouble(0.0);
        w.BitDouble(0.0);
        WriteShort(w, 2049);

        Assert.Null(TchAxisLabelDecoder.Decode(w.ToArray(), null));
    }

    [Fact]
    public void Decode_LegacyFieldTable_ObservedAndUnknown()
    {
        TchAxisLabelGeom? ok = TchAxisLabelDecoder.Decode(BuildLegacy(fieldMode: 1), null);
        Assert.NotNull(ok);
        Assert.Equal("2", ok!.Labels[1].Text);
        Assert.Null(TchAxisLabelDecoder.Decode(BuildLegacy(fieldMode: 999), null));
    }

    [Fact]
    public void Decode_LegacyTruncatedPrefixes_ReturnsNull()
    {
        byte[] full = BuildLegacy(own: 5, labels: new[]
        {
            new LabelSpec("A", 0x80, D1: 1.0),
            new LabelSpec("B", 0x400, D3: 2.0),
        });
        for (int len = 0; len < full.Length; len++)
            Assert.Null(TchAxisLabelDecoder.Decode(full[..len], null));
    }

    [Fact]
    public void Decode_LegacyInvalidOrNonFinite_ReturnsNull()
    {
        Assert.Null(TchAxisLabelDecoder.Decode(BuildLegacy(own: 7), null));
        Assert.Null(TchAxisLabelDecoder.Decode(BuildLegacy(x1: double.NaN), null));
        Assert.Null(TchAxisLabelDecoder.Decode(BuildLegacy(y2: double.PositiveInfinity), null));
        Assert.Null(TchAxisLabelDecoder.Decode(BuildLegacy(bulge: double.NaN), null));
        Assert.Null(TchAxisLabelDecoder.Decode(BuildLegacy(v1e0: double.NaN), null));
        Assert.Null(TchAxisLabelDecoder.Decode(BuildLegacy(layout: double.NaN), null));
        Assert.Null(TchAxisLabelDecoder.Decode(Array.Empty<byte>(), null));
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
        double scale = 50.0, double layout = 0.0,
        double x1 = 0.0, double y1 = 0.0, double x2 = 100.0, double y2 = 0.0,
        LabelSpec[]? labels = null, double bulge = 0.0,
        double v1e0 = 0.0, double v1e8 = 40.0, double v1f0 = 40.0, double v1f8 = 4.0,
        int u210 = 7, int u212 = 1, int own = 7, string tbf = "0")
    {
        enc ??= s => EncV8(s);
        labels ??= new[] { new LabelSpec("A"), new LabelSpec("B") };
        string N(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var main = new TchTestBitWriter();
        main.Bits((ulong)ver, 8);
        main.Bits((ulong)ver18, 8);
        main.BitLongZero();
        main.Bits((ulong)own, 8);
        WriteShort(main, 0); // f150
        main.Bits((ulong)ver18, 8);
        main.RawDouble(x1); main.RawDouble(y1);
        main.RawDouble(x2); main.RawDouble(y2);

        var t = new TchTestBitWriter();
        t.Utf16Str(Guid1);
        t.Utf16Str(enc(N(scale)));
        t.Utf16Str(enc(N(layout)));
        t.Utf16Str(enc(tbf));
        t.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        t.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        t.Utf16Str(Guid2);
        t.Utf16Str(enc("0"));
        t.Utf16Str(enc(N(bulge)));
        t.Utf16Str(enc(N(labels.Length)));
        foreach (LabelSpec l in labels)
        {
            t.Utf16Str(enc(N(l.Flags)));
            t.Utf16Str(l.Text);
            t.Utf16Str(enc(N(l.Offset)));
            if ((l.Flags & 0x80) != 0) t.Utf16Str(enc(N(l.D1 ?? 1.0)));
            if ((l.Flags & 0x100) != 0) t.Utf16Str(enc(N(l.D2 ?? 2.0)));
            if ((l.Flags & 0x400) != 0) t.Utf16Str(enc(N(l.D3 ?? 3.0)));
            if ((l.Flags & 0x800) != 0) t.Utf16Str(enc(N(l.D4 ?? 4.0)));
        }
        t.Utf16Str(enc(N(v1e0)));
        t.Utf16Str(enc(N(v1e8)));
        t.Utf16Str(enc(N(v1f0)));
        t.Utf16Str(enc(N(v1f8)));
        t.Utf16Str(enc(N(u210)));
        t.Utf16Str(enc(N(u212)));
        return (main.ToArray(), t.ToArray());
    }

    [Fact]
    public void Decode_V8Stream_DecodesLabelsAndGlobals()
    {
        var (main, text) = BuildStream();

        TchAxisLabelGeom? g = TchAxisLabelDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(7, g!.OwnVersion);
        Assert.Equal(0, g.F150);
        Assert.Equal(50.0, g.ScaleFactor, 6);
        Assert.Equal(0.0, g.P160X, 3);
        Assert.Equal(100.0, g.P178X, 3);
        Assert.Equal(7, g.U210);
        Assert.Equal(1, g.U212);
        Assert.Equal(2, g.Labels.Count);
        Assert.Equal("A", g.Labels[0].Text);
        Assert.Equal(175.0, g.Texts[0].Height, 3);
        Assert.Equal(0.0, g.Texts[0].X, 3);
        Assert.Equal(100.0, g.Texts[1].X, 3);
        Assert.Equal(0.0, g.Texts[1].RotationRad, 6);
    }

    [Fact]
    public void Decode_V10Stream_FullPathWithFlagDoublesAndLayoutRotation()
    {
        var labels = new[]
        {
            new LabelSpec("1-A", 0x180, 1.0, D1: 5.0, D2: 6.0),
            new LabelSpec("1-B", 0xC80, 2.0, D1: 7.0, D3: 8.0, D4: 9.0), // 0xC80=0x800|0x400|0x80
            new LabelSpec("1-C", 0x0, 0.0),
        };
        var (main, text) = BuildStream(11, 0x12, s => EncV10(s),
            scale: 100.0, layout: 0.25, x1: 10.0, y1: 20.0, x2: 210.0, y2: 20.0,
            labels: labels, u212: 65535);

        TchAxisLabelGeom? g = TchAxisLabelDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("1-A", g!.Texts[0].Text);
        Assert.Equal(10.0, g.Texts[0].X, 3);
        Assert.Equal(110.0, g.Texts[1].X, 3);
        Assert.Equal(210.0, g.Texts[2].X, 3);
        Assert.Equal(0.25, g.Texts[0].RotationRad, 6);
        Assert.Equal(350.0, g.Texts[0].Height, 3);
        Assert.Equal(5.0, g.Labels[0].D1!.Value, 6);
        Assert.Equal(6.0, g.Labels[0].D2!.Value, 6);
        Assert.Null(g.Labels[0].D3);
        Assert.Equal(7.0, g.Labels[1].D1!.Value, 6);
        Assert.Null(g.Labels[1].D2);
        Assert.Equal(8.0, g.Labels[1].D3!.Value, 6);
        Assert.Equal(9.0, g.Labels[1].D4!.Value, 6);
        Assert.Equal(65535, g.U212);
    }

    [Fact]
    public void Decode_StreamErrorPaths_ReturnNull()
    {
        var (main, text) = BuildStream();
        Assert.Null(TchAxisLabelDecoder.Decode(main, null));
        Assert.Null(TchAxisLabelDecoder.Decode(main, Array.Empty<byte>()));
        var (mTbf, tTbf) = BuildStream(tbf: "1");
        Assert.Null(TchAxisLabelDecoder.Decode(mTbf, tTbf));
        var (mV, tV) = BuildStream(ver18: 0x13);
        Assert.Null(TchAxisLabelDecoder.Decode(mV, tV));
        var (mOwn, tOwn) = BuildStream(own: 6);
        Assert.Null(TchAxisLabelDecoder.Decode(mOwn, tOwn));
        for (int len = 0; len < main.Length; len++)
            Assert.Null(TchAxisLabelDecoder.Decode(main[..len], text));
        for (int len = 1; len < text.Length; len++)
            Assert.Null(TchAxisLabelDecoder.Decode(main, text[..len]));
    }

    [Fact]
    public void Decode_StreamNonFiniteValues_ReturnNull()
    {
        var (m1, t1) = BuildStream(x1: double.NaN);
        Assert.Null(TchAxisLabelDecoder.Decode(m1, t1));
        var (m2, t2) = BuildStream(y2: double.PositiveInfinity);
        Assert.Null(TchAxisLabelDecoder.Decode(m2, t2));
        var (m3, t3) = BuildStream(bulge: double.NaN);
        Assert.Null(TchAxisLabelDecoder.Decode(m3, t3));
        var (m4, t4) = BuildStream(v1e0: double.NaN);
        Assert.Null(TchAxisLabelDecoder.Decode(m4, t4));
        var (m5, t5) = BuildStream(layout: double.NaN);
        Assert.Null(TchAxisLabelDecoder.Decode(m5, t5));
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public void Decode_UnsupportedVer7or8_ReturnsNull(int ver)
    {
        Assert.Null(TchAxisLabelDecoder.Decode(new byte[] { (byte)ver, 0x11, 0x00 }, null));
    }
}
