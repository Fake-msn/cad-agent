using System.Globalization;
using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchColumnDecoderTests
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

    private static void WritePoly(TchTestBitWriter w, int flags, double[] xy, double[]? bulges = null)
    {
        w.Bits((ulong)flags, 8);
        WriteBitShort(w, xy.Length / 2);
        for (int i = 0; i < xy.Length / 2; i++)
        {
            w.RawDouble(xy[i * 2]);
            w.RawDouble(xy[(i * 2) + 1]);
            w.BitDouble(bulges is not null && i < bulges.Length ? bulges[i] : 0.0);
        }
    }

    private static byte[] BuildLegacy(
        int ver = 5, int own = 6, int tbf = 0, int fieldMode = 0, bool withXData = false,
        double ix = 1000.0, double iy = 2000.0, double iz = 0.0,
        int flags = 1, double[]? xy = null, double[]? bulges = null,
        double elev = 3000.0, int shape = 0, int list1 = 2, int material = 60, int flag = 0,
        string label = "KZ1", double labelRawX = 0.0, double labelRawY = 0.0, double textHeight = 0.0,
        int list2 = 0, double insulate = 80.0,
        long? polyCountOverride = null)
    {
        xy ??= new[] { 0.0, 0.0, 100.0, 0.0, 100.0, 100.0, 0.0, 100.0 };
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        if (ver > 1) w.BitDouble(100.0);
        if (ver > 2) w.BitDouble(0.0);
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
                    w.InlineStr(Encoding.ASCII.GetBytes("COLUMN"));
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
        if (polyCountOverride is long count)
        {
            w.Bits((ulong)flags, 8);
            WriteBitShort(w, count);
            for (long i = 0; i < count; i++)
            {
                w.RawDouble(0.0); w.RawDouble(0.0); w.BitDouble(0.0);
            }
        }
        else
        {
            WritePoly(w, flags, xy, bulges);
        }
        w.BitDouble(elev);
        w.Bits((ulong)shape, 8);
        w.Bits((ulong)list1, 8);
        w.Bits((ulong)material, 8);
        WriteBitShort(w, flag);
        if (((flag >> 3) & 1) != 0)
        {
            w.InlineStr(Encoding.ASCII.GetBytes(label));
            w.RawDouble(labelRawX);
            w.RawDouble(labelRawY);
            w.BitDouble(textHeight);
        }
        if (own > 4) w.Bits((ulong)list2, 8);
        if (own > 5) w.BitDouble(insulate);
        return w.ToArray();
    }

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

    private static string Num(double v) => v.ToString(CultureInfo.InvariantCulture);

    private static (byte[] Main, byte[] Text) BuildStream(
        int ver = 10, int ver18 = 0x12, int own = 8, int own18 = -1, int tbf = 3,
        double ix = 1000.0, double iy = 2000.0, double iz = 0.0,
        int flags = 1, double[]? xy = null, double[]? bulges = null,
        double elev = 3000.0, int shape = 1, int list1 = 2, int material = 60, int flag = 0,
        string label = "", double labelWorldX = 0.0, double labelWorldY = 0.0, double textHeight = 0.0,
        int list2 = 0, double insulate = 80.0, double thickness = 0.0,
        string str330 = "", string str338 = "", double d3c8 = 0.0,
        int fieldMode = 0, bool withXData = false,
        string guid1 = Guid1, string guid2 = Guid2, string layout2Text = "0",
        long? polyCountOverride = null,
        double labelPosRawFirst = 0.0, double labelPosRawSecond = 0.0)
    {
        xy ??= new[] { -100.0, -100.0, 100.0, -100.0, 100.0, 100.0, -100.0, 100.0 };
        int effOwn18 = own18 < 0 ? ver18 : own18;
        bool v10 = ver18 == 0x12;
        int yKey = v10 ? 0x76 : 0xdf;
        int xor = v10 ? 0 : 0x09;
        string E(string s) => Enc(s, yKey, xor, v10);
        bool v10Own = effOwn18 == 0x12;
        int yKeyOwn = v10Own ? 0x76 : 0xdf;
        int xorOwn = v10Own ? 0 : 0x09;
        string EO(string s) => Enc(s, yKeyOwn, xorOwn, v10Own);

        var main = new TchTestBitWriter();
        main.Bits((ulong)ver, 8);
        main.Bits((ulong)ver18, 8);

        var text = new TchTestBitWriter();
        text.Utf16Str(guid1);
        text.Utf16Str(E("100.0"));
        text.Utf16Str(E("0.0"));
        text.Utf16Str(E(tbf.ToString(CultureInfo.InvariantCulture)));
        if ((tbf & 1) != 0) text.Utf16Str(E("0"));
        if ((tbf & 2) != 0) text.Utf16Str(E("0"));

        switch (fieldMode)
        {
            case 0:
                main.BitLongZero();
                break;
            case 1:
                main.BitLong8(1);
                text.Utf16Str("WFUSE");
                main.BitShort8(101);
                text.Utf16Str("COLUMN");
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

        main.Bits((ulong)own, 8);
        main.Bits((ulong)effOwn18, 8);
        // 主流流序 (a,b,c) → 世界 (X=c, Y=a, Z=b)：写 (iy, iz, ix)。
        main.BitDouble(iy); main.BitDouble(iz); main.BitDouble(ix);
        if (polyCountOverride is long count)
        {
            main.Bits((ulong)flags, 8);
            WriteBitShort(main, count);
            for (long i = 0; i < count; i++)
            {
                main.RawDouble(0.0); main.RawDouble(0.0); main.BitDouble(0.0);
            }
        }
        else
        {
            WritePoly(main, flags, xy, bulges);
        }

        text.Utf16Str(EO(Num(elev)));
        text.Utf16Str(EO(shape.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(EO(list1.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(EO(material.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(EO(flag.ToString(CultureInfo.InvariantCulture)));
        if (((flag >> 3) & 1) != 0)
        {
            text.Utf16Str(label);
            // TDReadItem(Point2d) 新路交换：写 raw (first,second) → 世界 X=second, Y=first。
            main.RawDouble(labelPosRawFirst);
            main.RawDouble(labelPosRawSecond);
            text.Utf16Str(EO(Num(textHeight)));
        }
        text.Utf16Str(EO(list2.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(EO(Num(insulate)));
        if (own > 7)
        {
            text.Utf16Str(EO(Num(thickness)));
            text.Utf16Str(str330);
            text.Utf16Str(str338);
        }
        if (own > 8)
        {
            text.Utf16Str(EO(Num(d3c8)));
        }
        return (main.ToArray(), text.ToArray());
    }

    // —— legacy ——

    [Fact]
    public void Decode_LegacyV5Own6_FullFields_ParsesAndBuildsOutline()
    {
        var main = BuildLegacy(ver: 5, own: 6, ix: 40550.03, iy: 349199.68, iz: 0.0,
            elev: 3000.0, shape: 0, list1: 2, material: 60, list2: 0, insulate: 80.0);

        TchColumnGeom? g = TchColumnDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(40550.03, g!.InsertX, 6);
        Assert.Equal(349199.68, g.InsertY, 6);
        Assert.Equal(0.0, g.InsertZ);
        Assert.Equal(3000.0, g.Elevation);
        Assert.Equal(0, g.Shape);
        Assert.Equal(60, g.Material);
        Assert.Equal(0, g.Flag);
        Assert.Equal("", g.Label);
        Assert.Equal(80.0, g.InsulateThickness);
        Assert.Equal(0.0, g.Thickness);
        Assert.Equal("", g.Str330);
        Assert.Equal("", g.Str338);
        Assert.Equal(0.0, g.D3C8);
        Assert.Equal(1, g.OutlineFlags);
        Assert.True(g.Closed);
        Assert.Equal(4, g.Vertices.Count);
        Assert.Equal(4, g.Outline.Count);
        Assert.Equal((0.0, 0.0), g.Outline[0]);
        Assert.Equal((100.0, 0.0), g.Outline[1]);
        Assert.Equal((100.0, 100.0), g.Outline[2]);
        Assert.Equal((0.0, 100.0), g.Outline[3]);
    }

    [Fact]
    public void Decode_LegacyV6Own6_InlineFieldsAndXData_Parses()
    {
        var main = BuildLegacy(ver: 6, own: 6, tbf: 3, fieldMode: 1, withXData: true,
            shape: 8, list1: 0, material: 255, flag: 0, list2: 7, insulate: 80.08);

        TchColumnGeom? g = TchColumnDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(8, g!.Shape);
        Assert.Equal(255, g.Material);
        Assert.Equal(80.08, g.InsulateThickness, 6);
        Assert.Equal(4, g.Outline.Count);
    }

    [Fact]
    public void Decode_LegacyOwn4_SkipsList2AndInsulate_DefaultsZero()
    {
        var main = BuildLegacy(ver: 5, own: 4, list2: 3, insulate: 77.0, material: 12);

        TchColumnGeom? g = TchColumnDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(12, g!.Material);
        Assert.Equal(0.0, g.InsulateThickness);
        Assert.True(g.Closed);
        Assert.Equal(1, g.OutlineFlags);
    }

    [Fact]
    public void Decode_LegacyOwn5_ReadsList2_NoInsulate()
    {
        var main = BuildLegacy(ver: 5, own: 5, list2: 9);

        TchColumnGeom? g = TchColumnDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(0.0, g!.InsulateThickness);
    }

    [Fact]
    public void Decode_LegacyLabelFlagBit3_ReadsInlineLabelRawPointAndTextHeight()
    {
        var main = BuildLegacy(ver: 5, own: 6, flag: 8, label: "KZ-A",
            labelRawX: 123.5, labelRawY: 456.25, textHeight: 250.0, list2: 1, insulate: 80.0);

        TchColumnGeom? g = TchColumnDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(8, g!.Flag);
        Assert.Equal("KZ-A", g.Label);
        Assert.Equal(123.5, g.LabelX);
        Assert.Equal(456.25, g.LabelY);
        Assert.Equal(250.0, g.TextHeight);
        Assert.Equal(80.0, g.InsulateThickness);
    }

    [Fact]
    public void Decode_LegacyOpenPolygon_ClosedFalse_StraightOutline()
    {
        var xy = new[] { 0.0, 0.0, 50.0, 0.0, 50.0, 60.0 };
        var main = BuildLegacy(ver: 5, own: 6, flags: 0, xy: xy);

        TchColumnGeom? g = TchColumnDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.False(g!.Closed);
        Assert.Equal(0, g.OutlineFlags);
        Assert.Equal(3, g.Vertices.Count);
        Assert.Equal(3, g.Outline.Count);
    }

    [Fact]
    public void Decode_LegacyBulgeArc_TessellatesClosedTwoPointPolygon()
    {
        var xy = new[] { 0.0, 0.0, 100.0, 0.0 };
        var bulge = new[] { 1.0, 1.0 };
        var main = BuildLegacy(ver: 5, own: 6, flags: 1, xy: xy, bulges: bulge);

        TchColumnGeom? g = TchColumnDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.True(g!.Closed);
        Assert.Equal(2, g.Vertices.Count);
        Assert.Equal(1.0, g.Vertices[0].Bulge);
        Assert.Equal(1.0, g.Vertices[1].Bulge);
        Assert.True(g.Outline.Count > 2);
        foreach (var p in g.Outline)
        {
            Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y));
        }
    }

    [Fact]
    public void Decode_LegacyTwoPointStraightPolygon_FailsClosed()
    {
        var xy = new[] { 0.0, 0.0, 100.0, 0.0 };
        Assert.Null(TchColumnDecoder.Decode(BuildLegacy(flags: 1, xy: xy), null));
        Assert.Null(TchColumnDecoder.Decode(BuildLegacy(flags: 0, xy: xy), null));
    }

    [Fact]
    public void Decode_LegacyOpenPolygonWithLastBulge_FailsClosed()
    {
        var xy = new[] { 0.0, 0.0, 50.0, 0.0, 50.0, 60.0 };
        var bulge = new[] { 0.0, 0.0, 0.5 };
        Assert.Null(TchColumnDecoder.Decode(BuildLegacy(flags: 0, xy: xy, bulges: bulge), null));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(8)]
    public void Decode_LegacyOwnOutOfRange_FailsClosed(int own)
    {
        Assert.Null(TchColumnDecoder.Decode(BuildLegacy(own: own), null));
    }

    [Fact]
    public void Decode_ContainerVersionInvalidOrLegacyVer678_FailsClosed()
    {
        Assert.Null(TchColumnDecoder.Decode(Array.Empty<byte>(), null));
        Assert.Null(TchColumnDecoder.Decode(null, null));
        Assert.Null(TchColumnDecoder.Decode(BuildLegacy(ver: 0, own: 6), null));
        Assert.Null(TchColumnDecoder.Decode(BuildLegacy(ver: 7, own: 6), null));
        Assert.Null(TchColumnDecoder.Decode(BuildLegacy(ver: 8, own: 6), null));
    }

    [Fact]
    public void Decode_BadShapeOrFlag_Range_FailsClosed()
    {
        Assert.NotNull(TchColumnDecoder.Decode(BuildLegacy(shape: 8), null));
        Assert.Null(TchColumnDecoder.Decode(BuildLegacy(shape: 9), null));
        Assert.Null(TchColumnDecoder.Decode(BuildLegacy(shape: 255), null));
        Assert.NotNull(TchColumnDecoder.Decode(BuildLegacy(flag: 0x7FFF), null));
        var highFlag = TchColumnDecoder.Decode(BuildLegacy(flag: 0x8000), null);
        Assert.NotNull(highFlag);
        Assert.Equal(0x8000, highFlag!.Flag);
    }

    [Fact]
    public void Decode_PolyCountBoundaries_FailClosed()
    {
        Assert.Null(TchColumnDecoder.Decode(BuildLegacy(polyCountOverride: 1), null));
        Assert.Null(TchColumnDecoder.Decode(BuildLegacy(polyCountOverride: 65), null));
    }

    [Fact]
    public void Decode_LegacyV5_PolyCountAtCap64_Accepted()
    {
        // 接受侧边界：正 64 边形（count 上界 64，非 2 点直段）→
        // Build:281 的 2 点直段拒绝只在 verts.Count == 2 时触发，64 顶点不触发；
        // TessellateOutline（bulge 全 0）→ 轮廓点数 = 顶点数。
        // 把 `count > 64` 改成 `count > 32` 会让本用例变红（拒绝侧 65 用例仍绿）。
        var xy = new double[64 * 2];
        for (int i = 0; i < 64; i++)
        {
            double t = 2.0 * Math.PI * i / 64;
            xy[i * 2] = 100.0 * Math.Cos(t);
            xy[(i * 2) + 1] = 100.0 * Math.Sin(t);
        }

        TchColumnGeom? g = TchColumnDecoder.Decode(BuildLegacy(xy: xy), null);

        Assert.NotNull(g);
        Assert.Equal(64, g!.Vertices.Count);
        Assert.Equal(64, g.Outline.Count);
    }

    [Fact]
    public void Decode_LegacyNonFiniteAndTruncated_FailsClosed()
    {
        Assert.Null(TchColumnDecoder.Decode(BuildLegacy(elev: double.NaN), null));
        Assert.Null(TchColumnDecoder.Decode(BuildLegacy(insulate: double.PositiveInfinity), null));
        var xyBad = new[] { double.NaN, 0.0, 100.0, 0.0, 100.0, 100.0, 0.0, 100.0 };
        Assert.Null(TchColumnDecoder.Decode(BuildLegacy(xy: xyBad), null));
        var bulgeBad = new[] { double.PositiveInfinity, 0.0, 0.0, 0.0 };
        Assert.Null(TchColumnDecoder.Decode(BuildLegacy(bulges: bulgeBad), null));
        var main = BuildLegacy();
        for (int cut = 1; cut <= 8; cut++)
        {
            Assert.Null(TchColumnDecoder.Decode(main[..^cut], null));
        }
    }

    [Fact]
    public void Decode_LegacyUnknownFieldOrXDataType_FailsClosed()
    {
        Assert.Null(TchColumnDecoder.Decode(BuildLegacy(fieldMode: 3), null));
        var bad = BuildLegacy(ver: 6, withXData: false);
        Assert.NotNull(TchColumnDecoder.Decode(bad, null));
    }

    [Fact]
    public void Decode_LegacyLabelWithTextStream_ReadsUtf16FromStream()
    {
        var text = new TchTestBitWriter();
        text.Utf16Str("LBL");
        // 重建 main：label 不再走内联串，而是从文本流读（其余位保持一致）。
        var w = new TchTestBitWriter();
        w.Bits(5, 8); w.BitDouble(100.0); w.BitDouble(0.0); w.Bits(0, 8);
        w.BitLongZero();
        w.Bits(6, 8);
        w.BitDouble(0.0); w.BitDouble(0.0); w.BitDouble(0.0);
        WritePoly(w, 1, new[] { 0.0, 0.0, 100.0, 0.0, 100.0, 100.0, 0.0, 100.0 });
        w.BitDouble(0.0); w.Bits(0, 8); w.Bits(2, 8); w.Bits(60, 8);
        WriteBitShort(w, 8);
        w.RawDouble(11.0); w.RawDouble(22.0);
        w.BitDouble(12.0);
        w.Bits(0, 8);
        w.BitDouble(80.0);

        TchColumnGeom? g = TchColumnDecoder.Decode(w.ToArray(), text.ToArray());

        Assert.NotNull(g);
        Assert.Equal("LBL", g!.Label);
        Assert.Equal(11.0, g.LabelX);
        Assert.Equal(22.0, g.LabelY);
        Assert.Equal(12.0, g.TextHeight);
        Assert.Null(TchColumnDecoder.Decode(w.ToArray(), new byte[] { 0 }));
    }

    // —— V8/V10 加密流 ——

    [Fact]
    public void Decode_StreamV10Own8_FullFieldsAndWorldInsertMapping()
    {
        var (main, text) = BuildStream(ver18: 0x12, own: 8, own18: 0x12, tbf: 3,
            ix: 1000.0, iy: 2000.0, iz: 50.0, elev: 3000.0, shape: 1, list1: 2,
            material: 60, flag: 0, list2: 0, insulate: 80.0, thickness: 84.5,
            str330: "S1", str338: "S2");

        TchColumnGeom? g = TchColumnDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(1000.0, g!.InsertX);
        Assert.Equal(2000.0, g.InsertY);
        Assert.Equal(50.0, g.InsertZ);
        Assert.Equal(3000.0, g.Elevation);
        Assert.Equal(1, g.Shape);
        Assert.Equal(60, g.Material);
        Assert.Equal(0, g.Flag);
        Assert.Equal(80.0, g.InsulateThickness);
        Assert.Equal(84.5, g.Thickness);
        Assert.Equal("S1", g.Str330);
        Assert.Equal("S2", g.Str338);
        Assert.Equal(0.0, g.D3C8);
        Assert.True(g.Closed);
        Assert.Equal(4, g.Outline.Count);
        Assert.Equal((-100.0, -100.0), g.Outline[0]);
    }

    [Fact]
    public void Decode_StreamV8Own8_ParsesWithLegacyEncryptionLayout()
    {
        var (main, text) = BuildStream(ver18: 0x11, own: 8, own18: 0x11, tbf: 0,
            shape: 8, material: 7, insulate: 80.0);

        TchColumnGeom? g = TchColumnDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(8, g!.Shape);
        Assert.Equal(7, g.Material);
        Assert.Equal(80.0, g.InsulateThickness);
    }

    [Fact]
    public void Decode_StreamOwn7_SkipsThicknessStringsAndD3C8()
    {
        var (main, text) = BuildStream(ver18: 0x12, own: 7, own18: 0x12,
            thickness: 99.0, str330: "X", str338: "Y", d3c8: 123.0);

        TchColumnGeom? g = TchColumnDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(0.0, g!.Thickness);
        Assert.Equal("", g.Str330);
        Assert.Equal("", g.Str338);
        Assert.Equal(0.0, g.D3C8);
    }

    [Fact]
    public void Decode_StreamOwn9_ParsesD3C8()
    {
        var (main, text) = BuildStream(ver18: 0x11, own: 9, own18: 0x11,
            thickness: 5.5, str330: "A", str338: "B", d3c8: 321.25);

        TchColumnGeom? g = TchColumnDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(5.5, g!.Thickness);
        Assert.Equal("A", g.Str330);
        Assert.Equal("B", g.Str338);
        Assert.Equal(321.25, g.D3C8);
    }

    [Fact]
    public void Decode_StreamLabelFlagBit3_SwapsLabelPointAxes()
    {
        var (main, text) = BuildStream(ver18: 0x12, own: 8, own18: 0x12, flag: 8,
            label: "KZ-B", textHeight: 250.0, labelPosRawFirst: 111.0, labelPosRawSecond: 222.0);

        TchColumnGeom? g = TchColumnDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("KZ-B", g!.Label);
        Assert.Equal(222.0, g.LabelX);
        Assert.Equal(111.0, g.LabelY);
        Assert.Equal(250.0, g.TextHeight);
    }

    [Fact]
    public void Decode_StreamBulgeAndOpenPolygon_ClosedFlagRespected()
    {
        var xy = new[] { 0.0, 0.0, 100.0, 0.0 };
        var bulge = new[] { 1.0, 1.0 };
        var (main, text) = BuildStream(flags: 1, xy: xy, bulges: bulge);
        TchColumnGeom? g = TchColumnDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.True(g!.Closed);
        Assert.True(g.Outline.Count > 2);

        var xy3 = new[] { 0.0, 0.0, 50.0, 0.0, 50.0, 60.0 };
        var (main2, text2) = BuildStream(flags: 0, xy: xy3);
        TchColumnGeom? g2 = TchColumnDecoder.Decode(main2, text2);
        Assert.NotNull(g2);
        Assert.False(g2!.Closed);
        Assert.Equal(3, g2.Outline.Count);
    }

    [Fact]
    public void Decode_StreamContainerOrOwnInvalid_FailsClosed()
    {
        Assert.Null(TchColumnDecoder.Decode(null, null));
        var (m, t) = BuildStream();
        Assert.NotNull(TchColumnDecoder.Decode(m, t));
        Assert.Null(TchColumnDecoder.Decode(m, null));
        Assert.Null(TchColumnDecoder.Decode(m, Array.Empty<byte>()));
        Assert.Null(TchColumnDecoder.Decode(m, new byte[] { 0, 1, 2 }));
        Assert.Null(TchColumnDecoder.Decode(BuildStream(ver: 0).Main, BuildStream(ver: 0).Text));
        Assert.Null(TchColumnDecoder.Decode(BuildStream(ver: 7).Main, BuildStream(ver: 7).Text));
        Assert.Null(TchColumnDecoder.Decode(BuildStream(ver: 8).Main, BuildStream(ver: 8).Text));
        Assert.Null(TchColumnDecoder.Decode(BuildStream(own: 6).Main, BuildStream(own: 6).Text));
        Assert.Null(TchColumnDecoder.Decode(BuildStream(own: 10).Main, BuildStream(own: 10).Text));
        Assert.Null(TchColumnDecoder.Decode(BuildStream(ver18: 0x10).Main, BuildStream(ver18: 0x10).Text));
        Assert.Null(TchColumnDecoder.Decode(BuildStream(own18: 0x10).Main, BuildStream(own18: 0x10).Text));
        Assert.Null(TchColumnDecoder.Decode(BuildStream(tbf: 4).Main, BuildStream(tbf: 4).Text));
        Assert.Null(TchColumnDecoder.Decode(BuildStream(guid1: "BAD").Main, BuildStream(guid1: "BAD").Text));
        Assert.Null(TchColumnDecoder.Decode(BuildStream(guid2: "BAD").Main, BuildStream(guid2: "BAD").Text));
        Assert.Null(TchColumnDecoder.Decode(BuildStream(layout2Text: "-1.0").Main, BuildStream(layout2Text: "-1.0").Text));
    }

    [Fact]
    public void Decode_StreamUnknownFieldBadShapeAndRange_FailsClosed()
    {
        var bad = BuildStream(fieldMode: 3);
        Assert.Null(TchColumnDecoder.Decode(bad.Main, bad.Text));
        var shape = BuildStream(shape: 9);
        Assert.Null(TchColumnDecoder.Decode(shape.Main, shape.Text));
        var list1 = BuildStream(list1: 256);
        Assert.Null(TchColumnDecoder.Decode(list1.Main, list1.Text));
        var mat = BuildStream(material: 256);
        Assert.Null(TchColumnDecoder.Decode(mat.Main, mat.Text));
        var flag = BuildStream(flag: 0x10000);
        Assert.Null(TchColumnDecoder.Decode(flag.Main, flag.Text));
        var ins = BuildStream(insulate: double.NaN);
        Assert.Null(TchColumnDecoder.Decode(ins.Main, ins.Text));
        var thick = BuildStream(thickness: double.PositiveInfinity);
        Assert.Null(TchColumnDecoder.Decode(thick.Main, thick.Text));
        var d3 = BuildStream(own: 9, d3c8: double.NaN);
        Assert.Null(TchColumnDecoder.Decode(d3.Main, d3.Text));
        var (m2, t2) = BuildStream();
        Assert.Null(TchColumnDecoder.Decode(m2[..^6], t2));
        Assert.Null(TchColumnDecoder.Decode(m2, t2[..^4]));
    }

    [Fact]
    public void Decode_StreamField101And200_CarriesEntityFields()
    {
        var f1 = BuildStream(fieldMode: 1, withXData: true);
        Assert.NotNull(TchColumnDecoder.Decode(f1.Main, f1.Text));
        var f2 = BuildStream(fieldMode: 2, withXData: true);
        Assert.NotNull(TchColumnDecoder.Decode(f2.Main, f2.Text));
    }

    [Fact]
    public void Decode_StreamTwoPointStraightAndOpenLastBulge_FailsClosed()
    {
        var straight = new[] { 0.0, 0.0, 100.0, 0.0 };
        var s = BuildStream(flags: 1, xy: straight);
        Assert.Null(TchColumnDecoder.Decode(s.Main, s.Text));
        var xy3 = new[] { 0.0, 0.0, 50.0, 0.0, 50.0, 60.0 };
        var o = BuildStream(flags: 0, xy: xy3, bulges: new[] { 0.0, 0.0, 0.5 });
        Assert.Null(TchColumnDecoder.Decode(o.Main, o.Text));
        var badCount = BuildStream(polyCountOverride: 65);
        Assert.Null(TchColumnDecoder.Decode(badCount.Main, badCount.Text));
    }
}
