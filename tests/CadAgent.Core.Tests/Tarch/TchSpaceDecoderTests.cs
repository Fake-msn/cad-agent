using System.Globalization;
using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchSpaceDecoderTests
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

    private static void WriteBitLong(TchTestBitWriter w, long v)
    {
        if (v == 0) w.BitLongZero();
        else if (v is >= 1 and <= 255) w.BitLong8((byte)v);
        else
        {
            w.Bits(0b00, 2);
            w.Bits((ulong)(v & 0xff), 8);
            w.Bits((ulong)((v >> 8) & 0xff), 8);
            w.Bits((ulong)((v >> 16) & 0xff), 8);
            w.Bits((ulong)((v >> 24) & 0xff), 8);
        }
    }

    private static void Inline(TchTestBitWriter w, string s) =>
        w.InlineStr(Encoding.ASCII.GetBytes(s));

    private static void InlineUtf8Bom(TchTestBitWriter w, string s)
    {
        byte[] body = Encoding.UTF8.GetBytes(s);
        var buf = new byte[body.Length + 3];
        buf[0] = 0xEF; buf[1] = 0xBB; buf[2] = 0xBF;
        Buffer.BlockCopy(body, 0, buf, 3, body.Length);
        w.InlineStr(buf);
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

    private static byte[] BuildLegacy(
        int ver = 5, int own = 5, int fieldMode = 0, bool withXData = false,
        int kind = 164, double lx = 100.0, double ly = 200.0, double lz = 0.0,
        string s170 = "1001", string s178 = "ROOM",
        double[]? outerXy = null, double[]? outerBulges = null, int outerFlags = 1,
        int displayFlags = 0, double textHeight = 3.5, int areaType = 0,
        string s360 = "SOLID", int u368 = 256, int f358 = 0, int f408 = 0,
        string s410 = "ROOM", long n1 = 0, long n2 = 0,
        int? holeCountOverride = null, double[][]? holesXy = null, double[][]? holesBulges = null,
        double d2a0 = 0.0, double d2d8 = 3.5,
        int? fDisplayControl = null, int? fDisplayFlag = null, double? fStucco = null, int? fTrueColor = null,
        double scale = 100.0, double layoutRot = 0.0, double rotation = 0.0, double floorThickness = 0.0,
        double hatchScale = 100.0, double hatchAngle = 0.0, double grossArea = 0.0, double clearHeight = 0.0,
        int nSoft = 0, ulong? fAreaLayer = null)
    {
        outerXy ??= new[] { 0.0, 0.0, 100.0, 0.0, 100.0, 100.0, 0.0, 100.0 };
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        if (ver > 1) w.BitDouble(scale);
        if (ver > 2) w.BitDouble(layoutRot);
        if (ver > 3) w.Bits(0, 8);
        if (ver > 4)
        {
            int customCount = (fDisplayControl is not null ? 1 : 0) + (fDisplayFlag is not null ? 1 : 0)
                + (fStucco is not null ? 1 : 0) + (fTrueColor is not null ? 1 : 0)
                + (fAreaLayer is not null ? 1 : 0);
            if (customCount > 0)
            {
                w.BitLong8((byte)customCount);
                if (fDisplayControl is int dc)
                {
                    InlineUtf8Bom(w, "房间显示控制");
                    w.BitShort8(3);
                    w.Bits((ulong)(dc & 0xff), 8);
                }
                if (fDisplayFlag is int df)
                {
                    InlineUtf8Bom(w, "房间显示方式");
                    w.BitShort8(3);
                    w.Bits((ulong)(df & 0xff), 8);
                }
                if (fStucco is double st)
                {
                    InlineUtf8Bom(w, "粉刷层厚度");
                    w.BitShort8(200);
                    w.BitDouble(st);
                }
                if (fTrueColor is int tc)
                {
                    InlineUtf8Bom(w, "填充真彩颜色");
                    w.BitShort8(6);
                    WriteBitLong(w, tc);
                }
                if (fAreaLayer is not null)
                {
                    InlineUtf8Bom(w, "房间面积图层");
                    w.BitShort8(208);
                }
            }
            else
            {
                switch (fieldMode)
                {
                    case 0: w.BitLongZero(); break;
                    case 1:
                        w.BitLong8(1);
                        Inline(w, "WFUSE");
                        w.BitShort8(101);
                        Inline(w, "SPACE");
                        break;
                    case 2:
                        w.BitLong8(1);
                        Inline(w, "OFFSET");
                        w.BitShort8(200);
                        w.BitDouble(0.5);
                        break;
                    case 3:
                        w.BitLong8(1);
                        Inline(w, "BAD");
                        w.BitShort8(201);
                        break;
                }
            }
        }
        if (ver > 5)
        {
            Inline(w, "TDBXDATAMAP_BLOCK_BEGIN_");
            if (withXData)
            {
                Inline(w, "TCH_KEY");
                w.BitLong8(3);
                w.BitLong8(1);
            }
            Inline(w, "TDBXDATAMAP_BLOCK_END_");
        }
        w.Bits((ulong)own, 8);
        WriteBitShort(w, kind);
        w.BitDouble(lx); w.BitDouble(ly); w.BitDouble(lz);
        Inline(w, s170);
        Inline(w, s178);
        w.BitDouble(grossArea);
        for (int i = 0; i < 6; i++) w.BitDouble(0.0);
        w.BitDouble(clearHeight);
        for (int i = 0; i < 2; i++) w.BitDouble(0.0);
        WritePoly(w, outerFlags, outerXy, outerBulges);
        w.Bits((ulong)displayFlags, 8);
        w.BitDouble(textHeight); w.BitDouble(rotation); w.BitDouble(floorThickness);
        w.Bits((ulong)nSoft, 8); // nSoft
        w.BitDouble(26.0);
        for (int i = 0; i < 4; i++) w.BitDouble(0.0);
        Inline(w, ""); Inline(w, "");
        WriteBitLong(w, f358);
        w.Bits((ulong)(areaType & 0xff), 8);
        Inline(w, s360);
        WriteBitShort(w, u368);
        w.BitDouble(hatchScale); w.BitDouble(hatchAngle);
        w.Bits((ulong)f408, 8);
        Inline(w, s410);
        WriteBitLong(w, n1);
        WriteBitLong(w, n2);
        if (own > 5)
        {
            int hc = holeCountOverride ?? holesXy?.Length ?? 0;
            WriteBitShort(w, hc);
            for (int i = 0; i < hc; i++)
            {
                double[] hxy = holesXy is not null && i < holesXy.Length
                    ? holesXy[i]
                    : new[] { 10.0, 10.0, 20.0, 10.0, 20.0, 20.0, 10.0, 20.0 };
                double[]? hb = holesBulges is not null && i < holesBulges.Length ? holesBulges[i] : null;
                WritePoly(w, 1, hxy, hb);
            }
            w.BitDouble(d2a0);
        }
        if (own == 7) w.BitDouble(d2d8);
        return w.ToArray();
    }

    // —— legacy ——

    [Fact]
    public void Decode_LegacyV5Own5_FullFieldsAndClosedOuter()
    {
        byte[] main = BuildLegacy(ver: 5, own: 5, kind: 32882, lx: 12603.5, ly: -290773.25,
            s170: "1019", s178: "ROOM", displayFlags: 0, textHeight: 3.5,
            outerXy: new[] { 0.0, 0.0, 200.0, 0.0, 200.0, 100.0, 0.0, 100.0 });

        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(32882, g!.Kind);
        Assert.Equal(12603.5, g.LocationX);
        Assert.Equal(-290773.25, g.LocationY);
        Assert.Equal(0.0, g.LocationZ);
        Assert.Equal("1019", g.Str170);
        Assert.Equal("ROOM", g.Str178);
        Assert.Equal(0, g.DisplayFlags);
        Assert.Equal(1.0, g.AreaRatio);
        Assert.Equal(3.5, g.TextHeight);
        Assert.Equal(0, g.AreaType);
        Assert.Equal("SOLID", g.Str360);
        Assert.Equal("ROOM", g.Str410);
        Assert.Equal("", g.Str420);
        Assert.Equal(1, g.Outer.Flags);
        Assert.True(g.Outer.Closed);
        Assert.Equal(4, g.Outer.Vertices.Count);
        Assert.Equal(4, g.Outer.Outline.Count);
        Assert.Equal((0.0, 0.0), g.Outer.Outline[0]);
        Assert.Equal((200.0, 100.0), g.Outer.Outline[2]);
        Assert.Empty(g.Holes);
    }

    [Fact]
    public void Decode_LegacyV5Own5_DisplayFlag0x40_AreaRatioHalf()
    {
        TchSpaceGeom? g = TchSpaceDecoder.Decode(BuildLegacy(displayFlags: 0x40), null);
        Assert.NotNull(g);
        Assert.Equal(0x40, g!.DisplayFlags);
        Assert.Equal(0.5, g.AreaRatio);
    }

    [Fact]
    public void Decode_LegacyV5Own5_BulgeArc_TessellatesOutline()
    {
        byte[] main = BuildLegacy(
            outerXy: new[] { 0.0, 0.0, 100.0, 0.0, 100.0, 100.0, 0.0, 100.0 },
            outerBulges: new[] { 0.5, 0.0, 0.0, 0.0 });

        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(4, g!.Outer.Vertices.Count);
        Assert.True(g.Outer.Outline.Count > 4);
        Assert.All(g.Outer.Outline, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
    }

    [Fact]
    public void Decode_LegacyV5_OpenOuterWithLastBulge_FailsClosed()
    {
        byte[] ok = BuildLegacy(outerFlags: 0,
            outerXy: new[] { 0.0, 0.0, 100.0, 0.0, 100.0, 100.0 });
        TchSpaceGeom? g = TchSpaceDecoder.Decode(ok, null);
        Assert.NotNull(g);
        Assert.False(g!.Outer.Closed);

        byte[] bad = BuildLegacy(outerFlags: 0, outerBulges: new[] { 0.0, 0.0, 0.5 },
            outerXy: new[] { 0.0, 0.0, 100.0, 0.0, 100.0, 100.0 });
        Assert.Null(TchSpaceDecoder.Decode(bad, null));
    }

    [Fact]
    public void Decode_LegacyOwn6_HolesParsed()
    {
        byte[] main = BuildLegacy(own: 6,
            holesXy: new[]
            {
                new[] { 10.0, 10.0, 30.0, 10.0, 30.0, 30.0, 10.0, 30.0 },
                new[] { 50.0, 50.0, 60.0, 50.0, 60.0, 60.0 },
            });

        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(2, g!.Holes.Count);
        Assert.Equal(4, g.Holes[0].Vertices.Count);
        Assert.Equal(3, g.Holes[1].Vertices.Count);
        Assert.True(g.Holes[0].Closed);
        Assert.Equal((10.0, 10.0), g.Holes[0].Outline[0]);
    }

    [Fact]
    public void Decode_LegacyOwn7_HolesAndFinalDouble_Aligns()
    {
        byte[] main = BuildLegacy(own: 7,
            holesXy: new[] { new[] { 10.0, 10.0, 20.0, 10.0, 20.0, 20.0 } },
            d2d8: 7.25);

        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Single(g!.Holes);
        Assert.Equal(164, g.Kind);
        Assert.Equal("1001", g.Str170);
    }

    [Fact]
    public void Decode_LegacyOwn4_ParsesWithoutHoleBlock()
    {
        TchSpaceGeom? g = TchSpaceDecoder.Decode(BuildLegacy(own: 4, kind: 7), null);
        Assert.NotNull(g);
        Assert.Equal(7, g!.Kind);
        Assert.Empty(g.Holes);
    }

    [Fact]
    public void Decode_LegacyV6_FieldsAndXData_Aligns()
    {
        TchSpaceGeom? g = TchSpaceDecoder.Decode(
            BuildLegacy(ver: 6, own: 5, fieldMode: 1, withXData: true, kind: 42), null);
        Assert.NotNull(g);
        Assert.Equal(42, g!.Kind);
        Assert.Equal("ROOM", g.Str410);
    }

    [Fact]
    public void Decode_LegacyInvalidVersionOrOwn_FailClosed()
    {
        Assert.Null(TchSpaceDecoder.Decode(null, null));
        Assert.Null(TchSpaceDecoder.Decode(Array.Empty<byte>(), null));
        Assert.Null(TchSpaceDecoder.Decode(BuildLegacy(ver: 0), null));
        Assert.Null(TchSpaceDecoder.Decode(BuildLegacy(ver: 7), null));
        Assert.Null(TchSpaceDecoder.Decode(BuildLegacy(ver: 8), null));
        Assert.Null(TchSpaceDecoder.Decode(BuildLegacy(own: 3), null));
        Assert.Null(TchSpaceDecoder.Decode(BuildLegacy(own: 8), null));
        Assert.Null(TchSpaceDecoder.Decode(BuildLegacy(ver: 6, fieldMode: 3), null));
    }

    [Fact]
    public void Decode_LegacyNonFiniteOrBadPolyOrTruncated_FailClosed()
    {
        Assert.Null(TchSpaceDecoder.Decode(BuildLegacy(lx: double.NaN), null));
        Assert.Null(TchSpaceDecoder.Decode(BuildLegacy(
            outerXy: new[] { 0.0, 0.0, double.NaN, 0.0, 100.0, 100.0 }), null));
        Assert.Null(TchSpaceDecoder.Decode(BuildLegacy(
            outerXy: new[] { 0.0, 0.0, 1.0, 0.0 }), null)); // 2 顶点
        Assert.Null(TchSpaceDecoder.Decode(BuildLegacy(own: 6,
            holeCountOverride: 1025), null));
        byte[] valid = BuildLegacy();
        Assert.NotNull(TchSpaceDecoder.Decode(valid, null));
        Assert.Null(TchSpaceDecoder.Decode(valid.Take(valid.Length / 2).ToArray(), null));
    }

    private static (byte[] Main, byte[] Text) BuildStream(
        int ver = 10, int ver18 = 0x12, int own = 8, int own18 = -1, int tbf = 3,
        int kind = 164, double lx = 1000.0, double ly = 2000.0, double lz = 0.0,
        string s170 = "1001", string s178 = "面积",
        double[]? outerXy = null, double[]? outerBulges = null, int outerFlags = 1,
        int displayFlags = 0, double textHeight = 5.0, int nSoft = 0,
        int f358 = 0, int areaType = 0,
        string s360 = "SOLID", int u368 = 256, int f408 = 0,
        string s410 = "ROOM", int n1 = 0, int n2 = 0,
        string s348 = "", string s350 = "",
        int? holeCountOverride = null, double[][]? holesXy = null,
        double d2a0 = 0.0, double d2d8 = 3.5,
        int f419 = 0, string s420 = "", double areaRatio = 1.0,
        bool withXData = false, int fieldMode = 0, int xDataType = 3,
        string guid1 = Guid1, string guid2 = Guid2, string layout2Text = "0",
        string guid1Pad = "", string guid2Pad = "", string layout2Pad = "",
        int? fDisplayControl = null, int? fDisplayFlag = null, double? fStucco = null, int? fTrueColor = null,
        double scale = 100.0, double layoutRot = 0.0, double rotation = 0.0, double floorThickness = 0.0,
        double hatchScale = 100.0, double hatchAngle = 0.0, double grossArea = 0.0, double clearHeight = 0.0,
        ulong? fAreaLayer = null)
    {
        outerXy ??= new[] { 0.0, 0.0, 100.0, 0.0, 100.0, 100.0, 0.0, 100.0 };
        int effOwn18 = own18 < 0 ? (ver18 is 0x11 or 0x12 ? ver18 : 0x12) : own18;
        int KeyOf(int v) => v == 0x11 ? 0x11 : 0x12;
        int YOf(int v) => KeyOf(v) == 0x12 ? 0x76 : 0xdf;
        int XorOf(int v) => KeyOf(v) == 0x12 ? 0 : 0x09;
        string E(string s) => Enc(s, YOf(ver18), XorOf(ver18), KeyOf(ver18) == 0x12);
        string EO(string s) => Enc(s, YOf(effOwn18), XorOf(effOwn18), KeyOf(effOwn18) == 0x12);

        var main = new TchTestBitWriter();
        main.Bits((ulong)ver, 8);
        main.Bits((ulong)ver18, 8);
        var text = new TchTestBitWriter();
        text.Utf16Str(guid1 + guid1Pad);
        text.Utf16Str(E(Num(scale)));
        text.Utf16Str(E(Num(layoutRot)));
        text.Utf16Str(E(tbf.ToString(CultureInfo.InvariantCulture)));
        if ((tbf & 1) != 0) text.Utf16Str(E("5")); // TEntityBase ver>6 计数存 n+5
        if ((tbf & 2) != 0) text.Utf16Str(E("3")); // bit2 存 n+3
        int customCount2 = (fDisplayControl is not null ? 1 : 0) + (fDisplayFlag is not null ? 1 : 0)
            + (fStucco is not null ? 1 : 0) + (fTrueColor is not null ? 1 : 0)
            + (fAreaLayer is not null ? 1 : 0);
        if (customCount2 > 0)
        {
            main.BitLong8((byte)customCount2);
            if (fDisplayControl is int dc)
            {
                text.Utf16Str("房间显示控制");
                main.BitShort8(3);
                main.Bits((ulong)(dc & 0xff), 8);
            }
            if (fDisplayFlag is int df)
            {
                text.Utf16Str("房间显示方式");
                main.BitShort8(3);
                main.Bits((ulong)(df & 0xff), 8);
            }
            if (fStucco is double st)
            {
                text.Utf16Str("粉刷层厚度");
                main.BitShort8(200);
                main.BitDouble(st);
            }
            if (fTrueColor is int tc)
            {
                text.Utf16Str("填充真彩颜色");
                main.BitShort8(6);
                WriteBitLong(main, tc);
            }
            if (fAreaLayer is not null)
            {
                text.Utf16Str("房间面积图层");
                main.BitShort8(208);
            }
        }
        else
        {
            switch (fieldMode)
            {
                case 0: main.BitLongZero(); break;
                case 1:
                    main.BitLong8(1);
                    text.Utf16Str("WFUSE");
                    main.BitShort8(101);
                    text.Utf16Str("SPACE");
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
        }
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        if (withXData)
        {
            text.Utf16Str("TCH_KEY");
            main.BitLong8((byte)xDataType);
            if (xDataType == 3) main.BitLong8(1);
        }
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str(guid2 + guid2Pad);
        text.Utf16Str(E(layout2Text) + layout2Pad);

        main.Bits((ulong)own, 8);
        main.Bits((ulong)effOwn18, 8);
        text.Utf16Str(EO(kind.ToString(CultureInfo.InvariantCulture)));
        // 主流流序 (a,b,c) → 世界 (X=c, Y=a, Z=b)：写 (Y, Z, X)。
        main.BitDouble(ly); main.BitDouble(lz); main.BitDouble(lx);
        text.Utf16Str(s170);
        text.Utf16Str(s178);
        text.Utf16Str(EO(Num(grossArea)));
        for (int i = 0; i < 6; i++) text.Utf16Str(EO("0"));
        text.Utf16Str(EO(Num(clearHeight)));
        for (int i = 0; i < 2; i++) text.Utf16Str(EO("0"));
        WritePoly(main, outerFlags, outerXy, outerBulges);
        text.Utf16Str(EO(displayFlags.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(EO(Num(textHeight)));
        text.Utf16Str(EO("0"));
        text.Utf16Str(EO("0"));
        text.Utf16Str(EO(nSoft.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(EO("26"));
        for (int i = 0; i < 4; i++) text.Utf16Str(EO("0"));
        text.Utf16Str(s348);
        text.Utf16Str(s350);
        text.Utf16Str(EO(f358.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(EO(areaType.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(s360);
        text.Utf16Str(EO(u368.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(EO(Num(hatchScale)));
        text.Utf16Str(EO(Num(hatchAngle)));
        text.Utf16Str(EO(f408.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(s410);
        text.Utf16Str(EO(n1.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(EO(n2.ToString(CultureInfo.InvariantCulture)));
        int hc = holeCountOverride ?? holesXy?.Length ?? 0;
        text.Utf16Str(EO(hc.ToString(CultureInfo.InvariantCulture)));
        for (int i = 0; i < (holesXy?.Length ?? 0); i++)
        {
            WritePoly(main, 1, holesXy![i]);
        }
        text.Utf16Str(EO(Num(d2a0)));
        text.Utf16Str(EO(Num(d2d8)));
        if (own > 8)
        {
            text.Utf16Str(EO(f419.ToString(CultureInfo.InvariantCulture)));
            text.Utf16Str(s420);
            text.Utf16Str(EO(Num(areaRatio)));
        }
        return (main.ToArray(), text.ToArray());
    }

    // —— stream ——

    [Fact]
    public void Decode_StreamV10Own8_FullFieldsAndWorldMapping()
    {
        var (main, text) = BuildStream(kind: 2816, lx: 106425.13, ly: 170848.18, lz: 0.0,
            s170: "1044", s178: "面积", displayFlags: 21, textHeight: 5.0, nSoft: 5);

        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(2816, g!.Kind);
        Assert.Equal(106425.13, g.LocationX, 6);
        Assert.Equal(170848.18, g.LocationY, 6);
        Assert.Equal(0.0, g.LocationZ);
        Assert.Equal("1044", g.Str170);
        Assert.Equal("面积", g.Str178);
        Assert.Equal(21, g.DisplayFlags);
        Assert.Equal(1.0, g.AreaRatio);
        Assert.Equal(5.0, g.TextHeight);
        Assert.Equal(0, g.AreaType);
        Assert.Equal("SOLID", g.Str360);
        Assert.Equal("ROOM", g.Str410);
        Assert.True(g.Outer.Closed);
        Assert.Equal(4, g.Outer.Outline.Count);
        Assert.Empty(g.Holes);
    }

    [Fact]
    public void Decode_StreamV10_DisplayFlag0x40_AreaRatioHalf()
    {
        var (main, text) = BuildStream(displayFlags: 0x40);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Equal(0.5, g!.AreaRatio);
    }

    [Fact]
    public void Decode_StreamV8Keys_WithOwn18V8()
    {
        var (main, text) = BuildStream(ver18: 0x11, own18: 0x11, kind: 99, lx: 12.5, ly: -7.5);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Equal(99, g!.Kind);
        Assert.Equal(12.5, g.LocationX, 6);
        Assert.Equal(-7.5, g.LocationY, 6);
    }

    [Fact]
    public void Decode_StreamOwn9_ExtraFieldsAndAreaRatio()
    {
        var (main, text) = BuildStream(own: 9, f419: 3, s420: "EXTRA", areaRatio: 0.75);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Equal("EXTRA", g!.Str420);
        Assert.Equal(0.75, g.AreaRatio);
    }

    [Fact]
    public void Decode_Stream_MixedOwn18Keys_ParseIndependently()
    {
        var (main, text) = BuildStream(ver18: 0x12, own18: 0x11, kind: 77);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Equal(77, g!.Kind);
    }

    [Fact]
    public void Decode_Stream_HolesParsed()
    {
        var (main, text) = BuildStream(holesXy: new[]
        {
            new[] { 10.0, 10.0, 30.0, 10.0, 30.0, 30.0, 10.0, 30.0 },
        });
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Single(g!.Holes);
        Assert.Equal(4, g.Holes[0].Outline.Count);
        Assert.Equal((10.0, 10.0), g.Holes[0].Outline[0]);
    }

    [Fact]
    public void Decode_Stream_BulgeArc_TessellatesOutline()
    {
        var (main, text) = BuildStream(
            outerXy: new[] { 0.0, 0.0, 100.0, 0.0, 100.0, 100.0, 0.0, 100.0 },
            outerBulges: new[] { 0.5, 0.0, 0.0, 0.0 });
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Equal(4, g!.Outer.Vertices.Count);
        Assert.True(g.Outer.Outline.Count > 4);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Decode_Stream_FieldsAndXData_Aligns(int fieldMode)
    {
        var (main, text) = BuildStream(fieldMode: fieldMode, withXData: true, kind: 55);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Equal(55, g!.Kind);
        Assert.Equal("ROOM", g.Str410);
    }

    [Fact]
    public void Decode_Stream_InvalidContainerHeadersOrBranches_FailClosed()
    {
        Assert.Null(TchSpaceDecoder.Decode(Array.Empty<byte>(), Array.Empty<byte>()));
        var (v, t) = BuildStream();
        Assert.NotNull(TchSpaceDecoder.Decode(v, t));
        Assert.Null(TchSpaceDecoder.Decode(v, null));
        Assert.Null(TchSpaceDecoder.Decode(v, Array.Empty<byte>()));
        foreach (int badVer in new[] { 0, 7, 8, 9, 12 })
        {
            var (m, tx) = BuildStream(ver: badVer);
            Assert.Null(TchSpaceDecoder.Decode(m, tx));
        }
        var (badVer18, badVer18T) = BuildStream(ver18: 0x10);
        Assert.Null(TchSpaceDecoder.Decode(badVer18, badVer18T));
        foreach (int badOwn in new[] { 3, 7, 10 })
        {
            var (mo, to) = BuildStream(own: badOwn);
            Assert.Null(TchSpaceDecoder.Decode(mo, to));
        }
        var (badOwn18, badOwn18T) = BuildStream(own18: 0x10);
        Assert.Null(TchSpaceDecoder.Decode(badOwn18, badOwn18T));
        var (badGuid1, badGuid1T) = BuildStream(guid1: "BAD");
        Assert.Null(TchSpaceDecoder.Decode(badGuid1, badGuid1T));
        var (badGuid2, badGuid2T) = BuildStream(guid2: "BAD");
        Assert.Null(TchSpaceDecoder.Decode(badGuid2, badGuid2T));
        var (badLayout2, badLayout2T) = BuildStream(layout2Text: "x");
        Assert.Null(TchSpaceDecoder.Decode(badLayout2, badLayout2T));
        var (badField, badFieldT) = BuildStream(fieldMode: 3);
        Assert.Null(TchSpaceDecoder.Decode(badField, badFieldT));
        var (badXData, badXDataT) = BuildStream(withXData: true, xDataType: 99);
        Assert.Null(TchSpaceDecoder.Decode(badXData, badXDataT));
    }

    [Fact]
    public void Decode_Stream_NonFiniteOrOutOfRangeOrBadPoly_FailClosed()
    {
        var (nanLoc, nanLocT) = BuildStream(lx: double.NaN);
        Assert.Null(TchSpaceDecoder.Decode(nanLoc, nanLocT));
        var (badKind, badKindT) = BuildStream(kind: 70000);
        Assert.Null(TchSpaceDecoder.Decode(badKind, badKindT));
        var (badDisplay, badDisplayT) = BuildStream(displayFlags: 256);
        Assert.Null(TchSpaceDecoder.Decode(badDisplay, badDisplayT));
        var (badSoft, badSoftT) = BuildStream(nSoft: 256);
        Assert.Null(TchSpaceDecoder.Decode(badSoft, badSoftT));
        var (badAreaType, badAreaTypeT) = BuildStream(areaType: 200);
        Assert.Null(TchSpaceDecoder.Decode(badAreaType, badAreaTypeT));
        var (bad368, bad368T) = BuildStream(u368: 70000);
        Assert.Null(TchSpaceDecoder.Decode(bad368, bad368T));
        var (bad408, bad408T) = BuildStream(f408: 256);
        Assert.Null(TchSpaceDecoder.Decode(bad408, bad408T));
        var (badHoles, badHolesT) = BuildStream(holeCountOverride: 1025);
        Assert.Null(TchSpaceDecoder.Decode(badHoles, badHolesT));
        var (badPoly, badPolyT) = BuildStream(outerXy: new[] { 0.0, 0.0, 1.0, 0.0 });
        Assert.Null(TchSpaceDecoder.Decode(badPoly, badPolyT));
        var (badBulge, badBulgeT) = BuildStream(
            outerXy: new[] { 0.0, 0.0, 100.0, 0.0, 100.0, 100.0 },
            outerBulges: new[] { 0.0, 0.0, 0.5 }, outerFlags: 0);
        Assert.Null(TchSpaceDecoder.Decode(badBulge, badBulgeT));
    }

    [Fact]
    public void Decode_Stream_TruncatedMainOrText_FailClosed()
    {
        var (main, text) = BuildStream();
        Assert.NotNull(TchSpaceDecoder.Decode(main, text));
        Assert.Null(TchSpaceDecoder.Decode(main.Take(main.Length / 2).ToArray(), text));
        Assert.Null(TchSpaceDecoder.Decode(main, text.Take(text.Length / 2).ToArray()));
    }

    [Fact]
    public void Decode_LegacyV5_DefaultTexts_NameAndArea()
    {
        byte[] main = BuildLegacy(scale: 100.0, textHeight: 3.5,
            lx: 100.0, ly: 200.0, grossArea: 143.676959, displayFlags: 0);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Equal(1.0, g!.AreaRatio);
        Assert.Equal(143.676959, g.GrossArea);
        Assert.Equal("143.68", g.AreaText);
        Assert.Equal(2, g.Texts.Count);
        TchSpaceText name = g.Texts[0];
        Assert.Equal(TchSpaceTextKind.Name, name.Kind);
        Assert.Equal("ROOM", name.Text);
        Assert.Equal(100.0, name.X, 6);
        Assert.Equal(200.0 + 0.7 * 350.0, name.Y, 6);
        Assert.Equal(350.0, name.Height, 6);
        Assert.Equal(0.0, name.RotationRad);
        TchSpaceText area = g.Texts[1];
        Assert.Equal(TchSpaceTextKind.Area, area.Kind);
        Assert.Equal("143.68", area.Text);
        Assert.Equal(200.0 - 0.5 * 350.0, area.Y, 6);
        Assert.Equal(245.0, area.Height, 6); // own<7 默认 0.7×文本高 × scale
    }

    [Fact]
    public void Decode_LegacyV5_LayoutRotationRotatesOffsets()
    {
        byte[] main = BuildLegacy(layoutRot: Math.PI / 2.0, lx: 100.0, ly: 200.0);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Equal(Math.PI / 2.0, g!.LayoutRotation, 9);
        Assert.Equal(2, g.Texts.Count);
        Assert.Equal(100.0 - 245.0, g.Texts[0].X, 6);
        Assert.Equal(200.0, g.Texts[0].Y, 6);
        Assert.Equal(100.0 + 175.0, g.Texts[1].X, 6);
        Assert.Equal(200.0, g.Texts[1].Y, 6);
    }

    [Fact]
    public void Decode_LegacyV5_FieldsDisplayFlagUnitAndStucco()
    {
        byte[] main = BuildLegacy(fDisplayControl: 0, fDisplayFlag: 0x03,
            fStucco: 20.0, fTrueColor: 0x00112233, grossArea: 9.5, textHeight: 3.5);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Equal(0, g!.DisplayMode);
        Assert.Equal(0x03, g.DisplayFlag);
        Assert.Equal("9.50m²", g.AreaText);
        Assert.Equal(20.0, g.StuccoThickness);
        Assert.Equal(0x00112233u, g.HatchTrueColor);
        Assert.Equal(2, g.Texts.Count);
        Assert.Equal("ROOM", g.Texts[0].Text);
        Assert.Equal("9.50m²", g.Texts[1].Text);
    }

    [Fact]
    public void Decode_LegacyV5_DisplayModeNonZeroIgnoresDisplayFlagField()
    {
        byte[] main = BuildLegacy(fDisplayControl: 1, fDisplayFlag: 0x00);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Equal(1, g!.DisplayMode);
        Assert.Equal(1, g.DisplayFlag);
        Assert.Equal(2, g.Texts.Count);
        Assert.Equal("ROOM", g.Texts[0].Text);
    }

    [Fact]
    public void Decode_LegacyV5_Name2Visible_Ratios()
    {
        byte[] main = BuildLegacy(f408: 1, s410: "ALIAS", lx: 0.0, ly: 0.0);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.True(g!.Name2Visible);
        Assert.Equal(3, g.Texts.Count);
        Assert.Equal(TchSpaceTextKind.Name, g.Texts[0].Kind);
        Assert.Equal(1.4 * 350.0, g.Texts[0].Y, 6);
        Assert.Equal(TchSpaceTextKind.Name2, g.Texts[1].Kind);
        Assert.Equal("ALIAS", g.Texts[1].Text);
        Assert.Equal(0.25 * 350.0, g.Texts[1].Y, 6);
        Assert.Equal(TchSpaceTextKind.Area, g.Texts[2].Kind);
        Assert.Equal(-0.95 * 350.0, g.Texts[2].Y, 6);
    }

    [Fact]
    public void Decode_LegacyV5_HatchMetadataAndHasHatch()
    {
        byte[] main = BuildLegacy(displayFlags: 0xD0, s360: "ANSI31", u368: 3,
            hatchScale: 25.0, hatchAngle: 0.5, fTrueColor: unchecked((int)0xFF102030));
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.True(g!.HasHatch);
        Assert.True(g.IsBalcony);
        Assert.True(g.HalfArea);
        Assert.Equal("ANSI31", g.HatchStyle);
        Assert.Equal(3, g.HatchColorIndex);
        Assert.Equal(25.0, g.HatchScale);
        Assert.Equal(0.5, g.HatchAngle);
        Assert.Equal(0xFF102030u, g.HatchTrueColor);
        Assert.Equal(0.5, g.AreaRatio);
    }

    [Fact]
    public void Decode_StreamV10_DefaultTextsAndAreaRatioHalf()
    {
        var (main, text) = BuildStream(scale: 50.0, textHeight: 5.0,
            lx: 1000.0, ly: 2000.0, grossArea: 10.0, d2a0: 2.0, displayFlags: 0x40);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Equal(0.5, g!.AreaRatio);
        Assert.Equal(2.0, g.DeductArea);
        Assert.Equal(4.0, g.EffectiveArea, 6);
        Assert.Equal("4.00", g.AreaText);
        Assert.Equal(2, g.Texts.Count);
        Assert.Equal(2000.0 + 0.7 * 250.0, g.Texts[0].Y, 6);
        Assert.Equal(250.0, g.Texts[0].Height, 6);
        Assert.Equal(2000.0 - 0.5 * 250.0, g.Texts[1].Y, 6);
        Assert.Equal(175.0, g.Texts[1].Height, 6); // 3.5 * 50
    }

    [Fact]
    public void Decode_StreamV10_Own9_Name3VisibleAndAreaTextHeight()
    {
        var (main, text) = BuildStream(own: 9, f408: 1, f419: 1, s420: "ALIAS2",
            d2d8: 2.0, scale: 50.0, textHeight: 5.0, lx: 0.0, ly: 0.0);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Equal("ALIAS2", g!.RoomName3);
        Assert.True(g.Name3Visible);
        Assert.Equal(2.0, g.AreaTextHeight);
        Assert.Equal(4, g.Texts.Count);
        Assert.Equal(TchSpaceTextKind.Name, g.Texts[0].Kind);
        Assert.Equal(1.4 * 250.0, g.Texts[0].Y, 6);
        Assert.Equal(TchSpaceTextKind.Name2, g.Texts[1].Kind);
        Assert.Equal(0.25 * 250.0, g.Texts[1].Y, 6);
        Assert.Equal(TchSpaceTextKind.Name3, g.Texts[2].Kind);
        Assert.Equal("ALIAS2", g.Texts[2].Text);
        Assert.Equal(-0.95 * 250.0, g.Texts[2].Y, 6);
        Assert.Equal(TchSpaceTextKind.Area, g.Texts[3].Kind);
        Assert.Equal(-2.1 * 250.0, g.Texts[3].Y, 6);
        Assert.Equal(2.0 * 50.0, g.Texts[3].Height, 6);
    }

    [Fact]
    public void Decode_StreamV10_AreaFormulaAndFieldsOverride()
    {
        var (main, text) = BuildStream(grossArea: 10.0, d2a0: 0.5,
            fDisplayControl: 0, fDisplayFlag: 0x03, fStucco: 15.0,
            fTrueColor: unchecked((int)0xC0112233));
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Equal(9.5, g!.EffectiveArea, 6);
        Assert.Equal("9.50m²", g.AreaText);
        Assert.Equal(15.0, g.StuccoThickness);
        Assert.Equal(0xC0112233u, g.HatchTrueColor);
        Assert.Equal(0x03, g.DisplayFlag); // 0x03 = 面积+单位
    }

    [Fact]
    public void Decode_StreamV10_DisplayFlagNameAndCode_Ratios()
    {
        var (main, text) = BuildStream(fDisplayControl: 0, fDisplayFlag: 0x0B,
            lx: 0.0, ly: 0.0, scale: 50.0, textHeight: 5.0, f408: 0);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.Equal(0x0B, g!.DisplayFlag); // bit0 area/bit1 unit/bit3 name+code
        Assert.Equal(3, g.Texts.Count);
        Assert.Equal(TchSpaceTextKind.Name, g.Texts[0].Kind);
        Assert.Equal(1.6 * 250.0, g.Texts[0].Y, 6);
        Assert.Equal(TchSpaceTextKind.Code, g.Texts[1].Kind);
        Assert.Equal("1001", g.Texts[1].Text);
        Assert.Equal(0.25 * 250.0, g.Texts[1].Y, 6);
        Assert.Equal(TchSpaceTextKind.Area, g.Texts[2].Kind);
        Assert.Equal(-1.1 * 250.0, g.Texts[2].Y, 6);
        Assert.EndsWith("m²", g.Texts[2].Text);
    }

    [Fact]
    public void Decode_StreamV10_HatchMetadataDecoded()
    {
        var (main, text) = BuildStream(displayFlags: 0x80, s360: "SOLID",
            u368: 256, hatchScale: 80.0, hatchAngle: 0.25,
            fTrueColor: unchecked((int)0xFF445566));
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, text);
        Assert.NotNull(g);
        Assert.True(g!.HasHatch);
        Assert.Equal("SOLID", g.HatchStyle);
        Assert.Equal(256, g.HatchColorIndex);
        Assert.Equal(80.0, g.HatchScale);
        Assert.Equal(0.25, g.HatchAngle);
        Assert.Equal(0xFF445566u, g.HatchTrueColor);
    }


    // —— Batch19：配置/句柄流/孔拓扑守卫 ——

    private static byte[] HandleBytes(params ulong[] handles)
    {
        var list = new List<byte>();
        foreach (ulong h in handles)
        {
            if (h <= 0xFF)
            {
                list.Add(0x51);
                list.Add((byte)h);
            }
            else if (h <= 0xFFFF)
            {
                list.Add(0x52);
                list.Add((byte)(h >> 8));
                list.Add((byte)h);
            }
            else
            {
                list.Add(0x54);
                list.Add((byte)(h >> 24));
                list.Add((byte)(h >> 16));
                list.Add((byte)(h >> 8));
                list.Add((byte)h);
            }
        }
        return list.ToArray();
    }

    [Fact]
    public void Decode_LegacyV5_ConfigAreaOnly_ProducesSingleAreaWithUnit()
    {
        byte[] main = BuildLegacy(own: 7, scale: 100.0, textHeight: 3.5, d2d8: 2.0,
            lx: 100.0, ly: 200.0, grossArea: 9.5);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null,
            new TchGlobalConfig(11, 19, 2));
        Assert.NotNull(g);
        Assert.Equal(19, g!.DisplayFlag);
        Assert.Equal("9.50m²", g.AreaText);
        TchSpaceText t = Assert.Single(g.Texts);
        Assert.Equal(TchSpaceTextKind.Area, t.Kind);
        Assert.Equal("9.50m²", t.Text);
        Assert.Equal(100.0, t.X, 6);
        Assert.Equal(200.0 + 0.5 * 200.0, t.Y, 6); // 纯面积分支 dy=-(-0.5)*areaHeight
        Assert.Equal(200.0, t.Height, 6);
    }

    [Fact]
    public void Decode_LegacyV5_ConfigPrecision3_FormatsAreaWithThreeDecimals()
    {
        byte[] main = BuildLegacy(own: 7, scale: 100.0, textHeight: 3.5, d2d8: 2.0,
            grossArea: 9.5);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null,
            new TchGlobalConfig(11, 19, 3));
        Assert.NotNull(g);
        Assert.Equal("9.500m²", g!.AreaText);
    }

    [Fact]
    public void Decode_FieldDisplayOverride_WinsOverConfigFlag()
    {
        byte[] main = BuildLegacy(fDisplayControl: 0, fDisplayFlag: 0x03,
            grossArea: 9.5, textHeight: 3.5);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null,
            new TchGlobalConfig(11, 19, 2));
        Assert.NotNull(g);
        Assert.Equal(0x03, g!.DisplayFlag);
        Assert.Equal(2, g.Texts.Count);
        Assert.Equal("9.50m²", g.Texts[1].Text);
    }

    [Fact]
    public void Decode_LegacyV5_HandleStreamMapsStyleSoftHatchAreaLayer()
    {
        byte[] main = BuildLegacy(own: 5, nSoft: 2, fAreaLayer: 0x111);
        byte[] handles = HandleBytes(0x111, 0x222, 0x333, 0x334, 0x444);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null, null, handles);
        Assert.NotNull(g);
        Assert.Equal(0x111UL, g!.AreaLayerHandle);
        Assert.Equal(0x222UL, g.TextStyleHandle);
        Assert.Equal(0x444UL, g.HatchLayerHandle);
        Assert.Equal(0x222UL, g.AreaTextStyleHandle);
    }

    [Fact]
    public void Decode_LegacyOwn7_HandleStreamReadsAreaTextStyleAfterHoles()
    {
        byte[] main = BuildLegacy(own: 7, d2a0: 1.0, d2d8: 2.0);
        byte[] handles = HandleBytes(0x51E, 0x51F, 0x520);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null, null, handles);
        Assert.NotNull(g);
        Assert.Equal(0x51EUL, g!.TextStyleHandle);
        Assert.Equal(0x51FUL, g.HatchLayerHandle);
        Assert.Equal(0x520UL, g.AreaTextStyleHandle);
        Assert.Null(g.AreaLayerHandle);
    }

    [Fact]
    public void Decode_Stream_HandleStreamMapsFieldAreaLayerStyleHatchAreaStyle()
    {
        var (main, text) = BuildStream(fAreaLayer: 0x111);
        byte[] handles = HandleBytes(0x111, 0x222, 0x333, 0x444);
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, text, null, handles);
        Assert.NotNull(g);
        Assert.Equal(0x111UL, g!.AreaLayerHandle);
        Assert.Equal(0x222UL, g.TextStyleHandle);
        Assert.Equal(0x333UL, g.HatchLayerHandle);
        Assert.Equal(0x444UL, g.AreaTextStyleHandle);
    }

    [Fact]
    public void Decode_TruncatedHandleStream_FailsClosed()
    {
        byte[] legacy = BuildLegacy(own: 5, nSoft: 2);
        // style + one soft pointer only → second soft pointer missing
        Assert.Null(TchSpaceDecoder.Decode(legacy, null, null, HandleBytes(0x222, 0x333)));
        var (streamMain, streamText) = BuildStream();
        Assert.Null(TchSpaceDecoder.Decode(streamMain, streamText, null, HandleBytes(0x222, 0x333)));
        Assert.NotNull(TchSpaceDecoder.Decode(legacy, null, null, HandleBytes(0x222, 0x333, 0x334, 0x444)));
    }

    [Fact]
    public void Decode_LegacyOwn6_HoleOutsideOuter_FailsClosed()
    {
        byte[] main = BuildLegacy(own: 6, holesXy: new[]
        {
            new[] { 200.0, 200.0, 220.0, 200.0, 220.0, 220.0, 200.0, 220.0 },
        });
        Assert.Null(TchSpaceDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_LegacyOwn6_HoleTouchingOrCrossingOuter_FailsClosed()
    {
        byte[] touching = BuildLegacy(own: 6, holesXy: new[]
        {
            new[] { 0.0, 0.0, 20.0, 0.0, 20.0, 20.0, 10.0, 20.0 },
        });
        Assert.Null(TchSpaceDecoder.Decode(touching, null));
        byte[] crossing = BuildLegacy(own: 6, holesXy: new[]
        {
            new[] { 50.0, 50.0, 150.0, 50.0, 150.0, 80.0, 50.0, 80.0 },
        });
        Assert.Null(TchSpaceDecoder.Decode(crossing, null));
    }

    [Fact]
    public void Decode_LegacyOwn6_OverlappingOrNestedHoles_FailsClosed()
    {
        byte[] overlapping = BuildLegacy(own: 6, holesXy: new[]
        {
            new[] { 10.0, 10.0, 50.0, 10.0, 50.0, 40.0, 10.0, 40.0 },
            new[] { 30.0, 10.0, 70.0, 10.0, 70.0, 40.0, 30.0, 40.0 },
        });
        Assert.Null(TchSpaceDecoder.Decode(overlapping, null));
        byte[] nested = BuildLegacy(own: 6, holesXy: new[]
        {
            new[] { 10.0, 10.0, 80.0, 10.0, 80.0, 80.0, 10.0, 80.0 },
            new[] { 20.0, 20.0, 40.0, 20.0, 40.0, 40.0, 20.0, 40.0 },
        });
        Assert.Null(TchSpaceDecoder.Decode(nested, null));
    }

    [Fact]
    public void Decode_LegacyOwn6_ValidDisjointHoles_Passes()
    {
        byte[] main = BuildLegacy(own: 6, holesXy: new[]
        {
            new[] { 10.0, 10.0, 40.0, 10.0, 40.0, 40.0, 10.0, 40.0 },
            new[] { 60.0, 60.0, 90.0, 60.0, 90.0, 90.0, 60.0, 90.0 },
        });
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Equal(2, g!.Holes.Count);
    }

    // —— 孔拓扑总工作量预算守卫（fail-closed）——

    private const int BudgetVertexCount = 1024;

    /// <summary>正 N 边形（bulge 全 0）→ TessellateOutline 轮廓点数 = 顶点数。</summary>
    private static double[] RegularPolygon(int n, double cx, double cy, double radius)
    {
        var xy = new double[n * 2];
        for (int i = 0; i < n; i++)
        {
            double t = 2.0 * Math.PI * i / n;
            xy[i * 2] = cx + radius * Math.Cos(t);
            xy[(i * 2) + 1] = cy + radius * Math.Sin(t);
        }
        return xy;
    }

    [Fact]
    public void Decode_LegacyOwn6_HoleCountTimesVerticesOverBudget_FailsClosedFast()
    {
        // 外轮廓 1024 点、3 个互不重叠且严格在内的 1024 点孔 → 拓扑**合法**，
        // 但 work = 3×1024×1024 = 3 145 728、pair = 3×1024×1024 = 3 145 728，
        // 合计 6 291 456 > 4 000 000 → 预算守卫短路返回 null。
        // 若守卫被删（阈值改 long.MaxValue），本用例会走完整拓扑检查并**通过**（NotNull）→ 必红。
        byte[] main = BuildLegacy(own: 6,
            outerXy: RegularPolygon(BudgetVertexCount, 0.0, 0.0, 10000.0),
            holesXy: new[]
            {
                RegularPolygon(BudgetVertexCount, 0.0, 0.0, 100.0),
                RegularPolygon(BudgetVertexCount, 3000.0, 0.0, 100.0),
                RegularPolygon(BudgetVertexCount, 0.0, 3000.0, 100.0),
            });

        Assert.Null(TchSpaceDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_LegacyOwn6_TwelveHolesAt200Vertices_TopologicallyValidButOverBudget_FailsClosed()
    {
        // 误杀面钉死：拓扑完全合法，只是超出总工作量预算 → 静默 fail-closed（不进 overlay）。
        // 外轮廓 1024 点（半径 100000，内切圆半径 ≈99999.53）+ 12 个 200 点孔（半径 500，
        // 圆心 x = -55000 + i×10000 → 最大外延 55500 严格在外；相邻孔间隙 10000−1000=9000）。
        // work = 12×1024×200 = 2 457 600；pair = 66×200×200 = 2 640 000；合计 5 097 600 > 4 000 000 → 守卫短路 null。
        // 外轮廓不能取 2000 点：ReadPoly 在 MaxPolyCount=1024 处已先 fail-closed，那样删守卫也不会变红。
        // 若守卫被删（阈值改 long.MaxValue），拓扑检查会通过（约 7.6e6 次基本运算）→ 本用例必红。
        var holes = new double[12][];
        for (int i = 0; i < holes.Length; i++)
        {
            holes[i] = RegularPolygon(200, -55000.0 + (i * 10000.0), 0.0, 500.0);
        }

        byte[] main = BuildLegacy(own: 6,
            outerXy: RegularPolygon(BudgetVertexCount, 0.0, 0.0, 100000.0),
            holesXy: holes);

        Assert.Null(TchSpaceDecoder.Decode(main, null));
    }

    [Fact]
    public void Decode_LegacyOwn6_TwoHolesAt1024Vertices_WithinBudget_Passes()
    {
        // 接受侧对照：同样 1024 点外轮廓 + 2 个 1024 点孔 →
        // work = 2×1024×1024 = 2 097 152、pair = 1×1024×1024 = 1 048 576，合计 3 145 728 ≤ 4 000 000
        // → 预算守卫不生效，仍由拓扑守卫判定；拓扑合法 → 必须解出。
        byte[] main = BuildLegacy(own: 6,
            outerXy: RegularPolygon(BudgetVertexCount, 0.0, 0.0, 10000.0),
            holesXy: new[]
            {
                RegularPolygon(BudgetVertexCount, 0.0, 0.0, 100.0),
                RegularPolygon(BudgetVertexCount, 3000.0, 0.0, 100.0),
            });

        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Equal(2, g!.Holes.Count);
        Assert.Equal(BudgetVertexCount, g.Outer.Outline.Count);
        Assert.All(g.Holes, h => Assert.Equal(BudgetVertexCount, h.Outline.Count));
    }

    // —— stream 路径语义串尾部 NUL 修剪（与 legacy 路径 ReadInlineAnsi 口径一致）——

    [Fact]
    public void Decode_StreamV10_PaddedUtf16Strings_TrimTrailingNuls()
    {
        var (main, text) = BuildStream(
            own: 9,
            s170: "1001\0", s178: "面积\0",
            s348: "P348\0\0", s350: "P350\0",
            s360: "SOLID\0\0", s410: "ROOM\0",
            s420: "EXTRA\0");

        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal("1001", g!.Str170);
        Assert.Equal("面积", g.Str178);
        Assert.Equal("P348", g.Str348);
        Assert.Equal("P350", g.Str350);
        Assert.Equal("SOLID", g.Str360);
        Assert.Equal("ROOM", g.Str410);
        Assert.Equal("EXTRA", g.Str420);
        Assert.Equal("SOLID", g.HatchStyle);
    }

    [Fact]
    public void Decode_StreamV10_PaddedLayout2AndGuids_StillDecodes()
    {
        // padding NUL 是流里的字面 U+0000，出现在密文串之后（不是加密内容）。
        // 两个尾部 NUL 不经 TrimEnd 会与密文字符凑成额外一对 → 解出脏字符 → sLayout2 的 double.TryParse 失败
        // → 整条 fail-closed（召回损失）。单个 NUL 只是碰巧被 Dec 的字符对循环忽略，不可依赖。
        var baseline = BuildStream();
        var padded = BuildStream(guid1Pad: "\0\0", guid2Pad: "\0\0", layout2Pad: "\0\0");

        TchSpaceGeom? g0 = TchSpaceDecoder.Decode(baseline.Main, baseline.Text);
        TchSpaceGeom? g1 = TchSpaceDecoder.Decode(padded.Main, padded.Text);

        Assert.NotNull(g0);
        Assert.NotNull(g1);
        Assert.Equal(g0!.Kind, g1!.Kind);
        Assert.Equal(g0.Scale, g1.Scale);
        Assert.Equal(g0.LayoutRotation, g1.LayoutRotation);
        Assert.Equal(g0.AreaRatio, g1.AreaRatio);
        Assert.Equal(g0.Str170, g1.Str170);
    }

    // —— effectiveArea 溢出守卫 ——

    [Fact]
    public void Decode_StreamV10Own9_AreaRatioOverflow_FailsClosed()
    {
        // (1e300 − 0) × 1e300 = +Inf；无守卫时 FormatArea 产出 "Infinity"（+ "m²"）。
        var (main, text) = BuildStream(own: 9, areaRatio: 1e300, grossArea: 1e300);
        Assert.Null(TchSpaceDecoder.Decode(main, text));
    }

    // —— TchHandleReader 分支表（code 0 / 0xA / 0xC / 6 / 8）——

    [Fact]
    public void Decode_LegacyV5_HandleFormBranches_CodeAOffsetsCodeCZeroUnknownCodesFailClosed()
    {
        byte[] main = BuildLegacy(own: 5);

        // code 0xA（相对参考句柄偏移，参考 0）→ val；code 0xC → 0（空句柄，本实现显式语义选择）。
        TchSpaceGeom? g = TchSpaceDecoder.Decode(main, null, null, new byte[] { 0xA1, 0x51, 0xC1, 0x51 });
        Assert.NotNull(g);
        Assert.Equal(0x51UL, g!.TextStyleHandle);
        Assert.Equal(0UL, g.HatchLayerHandle);

        // code <= 5（含 code 0）直读绝对句柄（与上游 HandleReference 一致）。
        TchSpaceGeom? g0 = TchSpaceDecoder.Decode(main, null, null, new byte[] { 0x01, 0x51, 0x51, 0x52 });
        Assert.NotNull(g0);
        Assert.Equal(0x51UL, g0!.TextStyleHandle);
        Assert.Equal(0x52UL, g0.HatchLayerHandle);

        // 未知 code（6、8）→ ReadHandle 返回 null → Decode fail-closed。
        Assert.Null(TchSpaceDecoder.Decode(main, null, null, new byte[] { 0x61, 0x51, 0x51, 0x52 }));
        Assert.Null(TchSpaceDecoder.Decode(main, null, null, new byte[] { 0x81, 0x51, 0x51, 0x52 }));
    }

}
