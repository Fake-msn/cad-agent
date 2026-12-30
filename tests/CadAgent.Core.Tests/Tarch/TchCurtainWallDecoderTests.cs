using System.Globalization;
using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchCurtainWallDecoderTests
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

    private static void WritePoly(TchTestBitWriter w, int flags, double[] xy)
    {
        w.Bits((ulong)flags, 8);
        WriteBitShort(w, xy.Length / 2);
        for (int i = 0; i < xy.Length / 2; i++)
        {
            w.RawDouble(xy[i * 2]);
            w.RawDouble(xy[(i * 2) + 1]);
            w.BitDouble(0.0);
        }
    }

    private static void WriteDouble(byte[] buf, int off, double v)
    {
        long bits = BitConverter.DoubleToInt64Bits(v);
        for (int i = 0; i < 8; i++) buf[off + i] = (byte)((bits >> (8 * i)) & 0xff);
    }

    private static void WriteU32(byte[] buf, int offset, uint value)
    {
        for (int i = 0; i < 4; i++) buf[offset + i] = (byte)(value >> (8 * i));
    }

    private static byte SwapNibble(byte b) => (byte)((b >> 4) | (b << 4));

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
        int ver = 5, int own = 7, int tbf = 0, int fieldMode = 0, bool withXData = false,
        double sx = 10.0, double sy = 20.0, double sz = 0.0,
        double ex = 110.0, double ey = 20.0, double ez = 0.0,
        double bulge = 0.0, uint flag = 0x1810F,
        int cOwn = 2, int colAlign = 1,
        double colU = 100.0, double colV = 100.0, double rowU = 100.0, double rowV = 100.0,
        double glaze = 0.0, double rowDist = 0.0,
        int rowNum = 1, int colNum = 1, double[]? rowValues = null, double[]? colValues = null,
        bool wallPoly = false, int polyFlags = 1, double[]? polyPts = null, long? polyCountOverride = null,
        byte? keyByteOverride = null, bool badTag = false, bool boolBit = false, string wallStr = "",
        int c308 = 0, int style198 = 20, int c348 = 0, double d1a8 = 80.08, double[]? wallDs = null,
        int c240 = 0, double d300 = 0.0, int c3c0 = 0)
    {
        int blobOwn = own is >= 7 and <= 11 ? own : 7;
        int blobLen = blobOwn >= 11 ? 0x59 : 0x55;
        var plain = new byte[blobLen];
        bool reversed = blobOwn >= 8;
        int startOff = reversed ? 0x19 : 0x01;
        int endOff = reversed ? 0x01 : 0x19;
        WriteDouble(plain, startOff, sx);
        WriteDouble(plain, startOff + 8, sy);
        WriteDouble(plain, startOff + 16, sz);
        WriteDouble(plain, endOff, ex);
        WriteDouble(plain, endOff + 8, ey);
        WriteDouble(plain, endOff + 16, ez);
        WriteDouble(plain, 0x31, bulge);
        WriteU32(plain, 0x39, flag);
        if (blobOwn >= 11)
        {
            int tag = unchecked((int)flag + 0xF) - (badTag ? 1 : 0);
            WriteU32(plain, 0x55, unchecked((uint)tag));
        }
        byte expectedNibble = blobOwn switch { 7 or 10 => 0x0A, 8 or 9 => 0x0B, _ => 0x0D };
        bool swap = blobOwn is 7 or 10 or 11;
        byte key = keyByteOverride ?? expectedNibble;
        var enc = new byte[blobLen];
        enc[0] = key;
        for (int i = 1; i < blobLen; i++)
        {
            byte d = (byte)(plain[i] ^ key);
            enc[i] = swap ? SwapNibble(d) : d;
        }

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
                    w.InlineStr(Encoding.ASCII.GetBytes("CURTAIN"));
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
        foreach (byte b in enc) w.Bits(b, 8);
        w.Bits(0, 8); // v19c
        if ((flag & 0x10) != 0)
        {
            double[] pts = polyPts ?? new[] { 1.0, 2.0, 3.0, 4.0 };
            if (polyCountOverride is long count)
            {
                w.Bits((ulong)polyFlags, 8);
                WriteBitShort(w, count);
                for (long i = 0; i < count; i++)
                {
                    w.RawDouble(0.0); w.RawDouble(0.0); w.BitDouble(0.0);
                }
            }
            else
            {
                WritePoly(w, polyFlags, pts);
            }
        }
        WriteBitShort(w, c308);
        w.Bits((ulong)style198, 8);
        w.Bits((ulong)c348, 8);
        w.BitDouble(d1a8);
        double[] ds = wallDs ?? new[] { 0.0, 0.0, 0.0, 0.0 };
        foreach (double d in ds) w.BitDouble(d);
        w.Bits((ulong)c240, 8);
        w.Bit(boolBit);
        w.InlineStr(Encoding.ASCII.GetBytes(wallStr));
        w.BitDouble(d300);
        if (own > 8) w.Bits((ulong)c3c0, 8);
        w.Bits((ulong)cOwn, 8);
        if (cOwn < 3)
        {
            w.Bits((ulong)colAlign, 8);
            w.BitDouble(colU); w.BitDouble(colV); w.BitDouble(rowU);
            w.BitDouble(rowV); w.BitDouble(glaze); w.BitDouble(rowDist);
            w.Bits((ulong)rowNum, 8);
            w.Bits((ulong)colNum, 8);
            if ((flag & 0x100) == 0 && rowNum != 0)
            {
                for (int i = 0; i < rowNum; i++) w.BitDouble(rowValues is not null && i < rowValues.Length ? rowValues[i] : 10.0 + i);
            }
            if ((flag & 0x10000) == 0 && colNum != 0)
            {
                for (int i = 0; i < colNum; i++) w.BitDouble(colValues is not null && i < colValues.Length ? colValues[i] : 20.0 + i);
            }
        }
        return w.ToArray();
    }

    // —— legacy ——

    [Fact]
    public void Decode_LegacyV5Own7_FullFields_StraightCenterline()
    {
        byte[] main = BuildLegacy(ver: 5, own: 7, sx: 10.5, sy: 20.25, sz: 0.0, ex: 110.5, ey: 20.25, ez: 0.0,
            bulge: 0.0, flag: 0x1810F, colAlign: 1, colU: 100, colV: 300,
            rowU: 100, rowV: 100, glaze: 0, rowDist: 0, rowNum: 1, colNum: 1);

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(10.5, g!.StartX, 6);
        Assert.Equal(20.25, g.StartY, 6);
        Assert.Equal(0.0, g.StartZ);
        Assert.Equal(110.5, g.EndX, 6);
        Assert.Equal(20.25, g.EndY, 6);
        Assert.Equal(0.0, g.EndZ);
        Assert.Equal(0.0, g.Bulge);
        Assert.Equal(0x1810Fu, g.Flag);
        Assert.Equal(1, g.ColAlignment);
        Assert.Equal(100.0, g.ColU);
        Assert.Equal(300.0, g.ColV);
        Assert.Equal(100.0, g.RowU);
        Assert.Equal(100.0, g.RowV);
        Assert.Equal(0.0, g.GlazeDist);
        Assert.Equal(0.0, g.RowDist);
        Assert.Equal(1, g.RowNum);
        Assert.Equal(1, g.ColNum);
        Assert.Empty(g.RowValues);
        Assert.Empty(g.ColValues);
        Assert.Equal(2, g.Centerline.Count);
        Assert.Equal((10.5, 20.25), g.Centerline[0]);
        Assert.Equal((110.5, 20.25), g.Centerline[1]);
    }

    [Fact]
    public void Decode_LegacyV5Own7_RowAndColListsReadWhenAverageBitsClear()
    {
        byte[] main = BuildLegacy(flag: 0x8000, rowNum: 2, colNum: 3,
            rowValues: new[] { 10.0, 20.0 }, colValues: new[] { 30.0, 40.0, 50.0 });

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(0x8000u, g!.Flag);
        Assert.Equal(new[] { 10.0, 20.0 }, g.RowValues);
        Assert.Equal(new[] { 30.0, 40.0, 50.0 }, g.ColValues);
    }

    [Fact]
    public void Decode_LegacyV5Own7_OnlyColAverageClear_ReadsColsNotRows()
    {
        byte[] main = BuildLegacy(flag: 0x8100, rowNum: 2, colNum: 2,
            rowValues: new[] { 99.0, 99.0 }, colValues: new[] { 7.0, 8.0 });

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Empty(g!.RowValues);
        Assert.Equal(new[] { 7.0, 8.0 }, g.ColValues);
    }

    [Fact]
    public void Decode_LegacyV5Own7_BulgeArc_SamplesEightSegments()
    {
        byte[] main = BuildLegacy(sx: 0.0, sy: 0.0, ex: 100.0, ey: 0.0, bulge: 0.5);

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(0.5, g!.Bulge);
        Assert.Equal(9, g.Centerline.Count);
        Assert.Equal((0.0, 0.0), g.Centerline[0]);
        Assert.Equal((100.0, 0.0), g.Centerline[^1]);
        Assert.All(g.Centerline, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        Assert.True(Math.Abs(g.Centerline[4].Y) > 1.0);
    }

    [Fact]
    public void Decode_LegacyV6_TbfFieldsAndXData_Aligns()
    {
        byte[] main = BuildLegacy(ver: 6, own: 7, tbf: 3, fieldMode: 1, withXData: true,
            flag: 0x8000, rowNum: 1, colNum: 1, rowValues: new[] { 55.0 });

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(0x8000u, g!.Flag);
        Assert.Equal(new[] { 55.0 }, g.RowValues);
        Assert.Equal(2, g.Centerline.Count);
    }

    [Fact]
    public void Decode_LegacyV4_NoFieldCount_Parses()
    {
        byte[] main = BuildLegacy(ver: 4, own: 7, tbf: 0);

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(2, g!.Centerline.Count);
    }

    [Fact]
    public void Decode_LegacyV5_WallPolyFlag_SkipsPolyAndFieldsStayAligned()
    {
        byte[] main = BuildLegacy(flag: 0x1810F | 0x10u, wallPoly: true,
            polyFlags: 1, polyPts: new[] { 1.0, 2.0, 3.0, 4.0, 5.0, 6.0 },
            colV: 250.0);

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(0x1811Fu, g!.Flag);
        Assert.Equal(250.0, g.ColV);
        Assert.Equal(2, g.Centerline.Count);
    }

    [Fact]
    public void Decode_LegacyV5_WallPolyCountTooLarge_FailsClosed()
    {
        byte[] main = BuildLegacy(flag: 0x1810F | 0x10u, wallPoly: true, polyCountOverride: 1025);
        Assert.Null(TchCurtainWallDecoder.Decode(main, null));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    public void Decode_LegacyV5_Own8To10_ReversedBlobPointMapping(int own)
    {
        byte[] main = BuildLegacy(own: own, sx: 1.0, sy: 2.0, sz: 3.0, ex: 4.0, ey: 5.0, ez: 6.0,
            bulge: 0.25);

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(1.0, g!.StartX);
        Assert.Equal(2.0, g.StartY);
        Assert.Equal(3.0, g.StartZ);
        Assert.Equal(4.0, g.EndX);
        Assert.Equal(5.0, g.EndY);
        Assert.Equal(6.0, g.EndZ);
        Assert.Equal(0.25, g.Bulge);
        Assert.Equal(9, g.Centerline.Count);
    }

    [Fact]
    public void Decode_LegacyV5_Own11_Blob59TagCheckAndC3C0()
    {
        byte[] ok = BuildLegacy(own: 11, sx: 7.0, sy: 8.0, ex: 9.0, ey: 10.0, flag: 0x1810F, c3c0: 5);
        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(ok, null);
        Assert.NotNull(g);
        Assert.Equal(7.0, g!.StartX);
        Assert.Equal(8.0, g.StartY);
        Assert.Equal(9.0, g.EndX);
        Assert.Equal(10.0, g.EndY);
        Assert.Equal(0x1810Fu, g.Flag);

        byte[] bad = BuildLegacy(own: 11, badTag: true);
        Assert.Null(TchCurtainWallDecoder.Decode(bad, null));
    }

    [Fact]
    public void Decode_LegacyV5_CurtainOwn1_FlagFixupMovesBit7ToColAverage()
    {
        byte[] main = BuildLegacy(flag: 0x80, cOwn: 1, rowNum: 2, colNum: 2,
            rowValues: new[] { 11.0, 12.0 }, colValues: new[] { 21.0, 22.0 });

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(0x10000u, g!.Flag);
        Assert.Equal(new[] { 11.0, 12.0 }, g.RowValues);
        Assert.Empty(g.ColValues); // 修正后 ColAverage 位置位 → 跳过 col 数组
    }

    [Fact]
    public void Decode_LegacyV5_BoolBitAndInlineWallString_OneBitAlignment()
    {
        byte[] main = BuildLegacy(boolBit: true, wallStr: "note", colV: 180.0);

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Equal(180.0, g!.ColV);
        Assert.Equal(0x1810Fu, g.Flag);
    }

    [Fact]
    public void Decode_LegacyInvalidInputs_FailClosed()
    {
        Assert.Null(TchCurtainWallDecoder.Decode(null, null));
        Assert.Null(TchCurtainWallDecoder.Decode(Array.Empty<byte>(), null));
        Assert.Null(TchCurtainWallDecoder.Decode(BuildLegacy(ver: 0), null));
        Assert.Null(TchCurtainWallDecoder.Decode(BuildLegacy(ver: 7), null));
        Assert.Null(TchCurtainWallDecoder.Decode(BuildLegacy(ver: 8), null));
        Assert.Null(TchCurtainWallDecoder.Decode(BuildLegacy(own: 6), null));
        Assert.Null(TchCurtainWallDecoder.Decode(BuildLegacy(own: 12), null));
        Assert.Null(TchCurtainWallDecoder.Decode(BuildLegacy(own: 7, keyByteOverride: 0x0B), null));
        Assert.Null(TchCurtainWallDecoder.Decode(BuildLegacy(own: 8, keyByteOverride: 0x0A), null));
        Assert.Null(TchCurtainWallDecoder.Decode(BuildLegacy(cOwn: 3), null));
        Assert.Null(TchCurtainWallDecoder.Decode(BuildLegacy(cOwn: 4), null));
        Assert.Null(TchCurtainWallDecoder.Decode(BuildLegacy(ver: 6, fieldMode: 3), null));
    }

    [Fact]
    public void Decode_LegacyNonFiniteOrTruncated_FailClosed()
    {
        byte[] nanStart = BuildLegacy(sx: double.NaN);
        Assert.Null(TchCurtainWallDecoder.Decode(nanStart, null));
        Assert.Null(TchCurtainWallDecoder.Decode(BuildLegacy(bulge: double.NaN), null));
        Assert.Null(TchCurtainWallDecoder.Decode(BuildLegacy(colU: double.NaN), null));
        Assert.Null(TchCurtainWallDecoder.Decode(BuildLegacy(flag: 0x8000, rowNum: 1,
            rowValues: new[] { double.PositiveInfinity }), null));
        byte[] valid = BuildLegacy();
        Assert.NotNull(TchCurtainWallDecoder.Decode(valid, null));
        Assert.Null(TchCurtainWallDecoder.Decode(valid.Take(valid.Length / 2).ToArray(), null));
    }

    private static (byte[] Main, byte[] Text) BuildStream(
        int ver = 10, int ver18 = 0x12, int wallOwn = 12, int wallOwn18 = -1, int tbf = 3,
        double sx = 100.0, double sy = 200.0, double sz = 300.0,
        double ex = 500.0, double ey = 600.0, double ez = 700.0,
        double bulge = 0.0, uint flag = 0x1810F,
        int cOwn = 3, int cOwn18 = -1, int colAlign = 1,
        double colU = 100.0, double colV = 200.0, double rowU = 100.0, double rowV = 100.0,
        double glaze = 0.0, double rowDist = 0.0,
        int rowNum = 1, int colNum = 1, double[]? rowValues = null, double[]? colValues = null,
        bool wallPoly = false, int fieldMode = 0, bool withXData = false, int xDataType = 3,
        string guid1 = Guid1, string guid2 = Guid2, string layout2Text = "0",
        int c308 = 0, int style198 = 20, int c348 = 0, double d1a8 = 80.08, double[]? wallDs = null,
        int c240 = 0, int bool2f0 = 0, int c3c0 = 0, double d300 = 0.0, string s2f8 = "")
    {
        int effWall18 = wallOwn18 < 0 ? ver18 : wallOwn18;
        int effCOwn18 = cOwn18 < 0 ? (ver18 is 0x11 or 0x12 ? ver18 : 0x12) : cOwn18;
        int KeyOf(int v) => v == 0x11 ? 0x11 : 0x12;
        int YOf(int v) => KeyOf(v) == 0x12 ? 0x76 : 0xdf;
        int XorOf(int v) => KeyOf(v) == 0x12 ? 0 : 0x09;
        string E(string s) => Enc(s, YOf(ver18), XorOf(ver18), KeyOf(ver18) == 0x12);
        string EO(string s) => Enc(s, YOf(effWall18), XorOf(effWall18), KeyOf(effWall18) == 0x12);
        string EC(string s) => Enc(s, YOf(effCOwn18), XorOf(effCOwn18), KeyOf(effCOwn18) == 0x12);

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
                text.Utf16Str("CURTAIN");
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
            main.BitLong8((byte)xDataType);
            if (xDataType == 3) main.BitLong8(1);
        }
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str(guid2);
        text.Utf16Str(E(layout2Text));

        main.Bits((ulong)wallOwn, 8);
        main.Bits((ulong)effWall18, 8);
        // 主流流序 (a,b,c) → 世界 (X=c, Y=a, Z=b)：写 (Y, Z, X)。
        main.BitDouble(sy); main.BitDouble(sz); main.BitDouble(sx);
        main.BitDouble(ey); main.BitDouble(ez); main.BitDouble(ex);

        text.Utf16Str(EO(Num(bulge)));
        text.Utf16Str(EO(flag.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(EO("0"));
        text.Utf16Str(EO("0"));
        text.Utf16Str(EO("0"));
        text.Utf16Str(EO("0")); // style19c
        if ((flag & 0x10) != 0) WritePoly(main, 1, new[] { 1.0, 2.0, 3.0, 4.0 });
        text.Utf16Str(EO(c308.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(EO(style198.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(EO(c348.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(EO(Num(d1a8)));
        double[] ds = wallDs ?? new[] { 0.0, 0.0, 0.0, 0.0 };
        foreach (double d in ds) text.Utf16Str(EO(Num(d)));
        text.Utf16Str(EO(c240.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(EO(bool2f0.ToString(CultureInfo.InvariantCulture)));
        text.Utf16Str(s2f8);
        text.Utf16Str(EO(Num(d300)));
        text.Utf16Str(EO(c3c0.ToString(CultureInfo.InvariantCulture)));

        main.Bits((ulong)cOwn, 8);
        if (cOwn == 3)
        {
            main.Bits((ulong)effCOwn18, 8);
            text.Utf16Str(EC(colAlign.ToString(CultureInfo.InvariantCulture)));
            text.Utf16Str(EC(Num(colU))); text.Utf16Str(EC(Num(colV)));
            text.Utf16Str(EC(Num(rowU))); text.Utf16Str(EC(Num(rowV)));
            text.Utf16Str(EC(Num(glaze))); text.Utf16Str(EC(Num(rowDist)));
            text.Utf16Str(EC(rowNum.ToString(CultureInfo.InvariantCulture)));
            text.Utf16Str(EC(colNum.ToString(CultureInfo.InvariantCulture)));
            if ((flag & 0x100) == 0 && rowNum != 0)
            {
                for (int i = 0; i < rowNum; i++)
                    text.Utf16Str(EC(Num(rowValues is not null && i < rowValues.Length ? rowValues[i] : 10.0 + i)));
            }
            if ((flag & 0x10000) == 0 && colNum != 0)
            {
                for (int i = 0; i < colNum; i++)
                    text.Utf16Str(EC(Num(colValues is not null && i < colValues.Length ? colValues[i] : 20.0 + i)));
            }
        }
        else if (cOwn < 3)
        {
            main.Bits((ulong)colAlign, 8);
            main.BitDouble(colU); main.BitDouble(colV); main.BitDouble(rowU);
            main.BitDouble(rowV); main.BitDouble(glaze); main.BitDouble(rowDist);
            main.Bits((ulong)rowNum, 8);
            main.Bits((ulong)colNum, 8);
            if ((flag & 0x100) == 0 && rowNum != 0)
            {
                for (int i = 0; i < rowNum; i++)
                    main.BitDouble(rowValues is not null && i < rowValues.Length ? rowValues[i] : 10.0 + i);
            }
            if ((flag & 0x10000) == 0 && colNum != 0)
            {
                for (int i = 0; i < colNum; i++)
                    main.BitDouble(colValues is not null && i < colValues.Length ? colValues[i] : 20.0 + i);
            }
        }
        return (main.ToArray(), text.ToArray());
    }

    // —— stream ——

    [Fact]
    public void Decode_StreamV10_FullFields_WorldMappingAndStraightCenterline()
    {
        var (main, text) = BuildStream(sx: 100.0, sy: 200.0, sz: 300.0,
            ex: 500.0, ey: 600.0, ez: 700.0, bulge: 0.0, flag: 0x1810F,
            colAlign: 1, colU: 100.0, colV: 300.0, rowU: 100.0, rowV: 100.0);

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(100.0, g!.StartX);
        Assert.Equal(200.0, g.StartY);
        Assert.Equal(300.0, g.StartZ);
        Assert.Equal(500.0, g.EndX);
        Assert.Equal(600.0, g.EndY);
        Assert.Equal(700.0, g.EndZ);
        Assert.Equal(0x1810Fu, g.Flag);
        Assert.Equal(1, g.ColAlignment);
        Assert.Equal(100.0, g.ColU);
        Assert.Equal(300.0, g.ColV);
        Assert.Equal(1, g.RowNum);
        Assert.Equal(1, g.ColNum);
        Assert.Empty(g.RowValues);
        Assert.Empty(g.ColValues);
        Assert.Equal(2, g.Centerline.Count);
        Assert.Equal((100.0, 200.0), g.Centerline[0]);
        Assert.Equal((500.0, 600.0), g.Centerline[1]);
    }

    [Fact]
    public void Decode_StreamV8Keys_WithRowAndColLists()
    {
        var (main, text) = BuildStream(ver18: 0x11, wallOwn18: 0x11, cOwn18: 0x11,
            flag: 0x8000, rowNum: 2, colNum: 3,
            rowValues: new[] { 10.0, 20.0 }, colValues: new[] { 30.0, 40.0, 50.0 });

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(0x8000u, g!.Flag);
        Assert.Equal(new[] { 10.0, 20.0 }, g.RowValues);
        Assert.Equal(new[] { 30.0, 40.0, 50.0 }, g.ColValues);
        Assert.Equal(100.0, g.StartX);
        Assert.Equal(500.0, g.EndX);
    }

    [Fact]
    public void Decode_Stream_MixedOwn18Keys_ParseIndependently()
    {
        var (main, text) = BuildStream(ver18: 0x12, wallOwn18: 0x11, cOwn18: 0x12,
            flag: 0x8000, rowNum: 1, colNum: 1, rowValues: new[] { 55.0 });

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(new[] { 55.0 }, g!.RowValues);
        Assert.Equal(100.0, g.ColU);
    }

    [Fact]
    public void Decode_Stream_ListConditions_RespectAverageBitsSeparately()
    {
        var (mainRowClear, textRowClear) = BuildStream(flag: 0x18000, rowNum: 2, colNum: 2,
            rowValues: new[] { 1.0, 2.0 }, colValues: new[] { 9.0, 9.0 });
        TchCurtainWallGeom? rowClear = TchCurtainWallDecoder.Decode(mainRowClear, textRowClear);
        Assert.NotNull(rowClear);
        Assert.Equal(new[] { 1.0, 2.0 }, rowClear!.RowValues);
        Assert.Empty(rowClear.ColValues);

        var (mainColClear, textColClear) = BuildStream(flag: 0x8100, rowNum: 2, colNum: 2,
            rowValues: new[] { 9.0, 9.0 }, colValues: new[] { 7.0, 8.0 });
        TchCurtainWallGeom? colClear = TchCurtainWallDecoder.Decode(mainColClear, textColClear);
        Assert.NotNull(colClear);
        Assert.Empty(colClear!.RowValues);
        Assert.Equal(new[] { 7.0, 8.0 }, colClear.ColValues);
    }

    [Fact]
    public void Decode_Stream_WallPolyFlag_SkipsPolyAndFieldsStayAligned()
    {
        var (main, text) = BuildStream(flag: 0x1810F | 0x10u, wallPoly: true, colV: 250.0);

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(0x1811Fu, g!.Flag);
        Assert.Equal(250.0, g.ColV);
        Assert.Equal(2, g.Centerline.Count);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Decode_Stream_EntityFieldsAndXData_Align(int fieldMode)
    {
        var (main, text) = BuildStream(fieldMode: fieldMode, withXData: true, colV: 180.0);

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(180.0, g!.ColV);
        Assert.Equal(0x1810Fu, g.Flag);
    }

    [Fact]
    public void Decode_Stream_CurtainOwn2_DirectMainFields()
    {
        var (main, text) = BuildStream(cOwn: 2, flag: 0x8000, rowNum: 2, colNum: 1,
            rowValues: new[] { 10.0, 20.0 });

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(new[] { 10.0, 20.0 }, g!.RowValues);
        Assert.Equal(100.0, g.ColU);
        Assert.Equal(500.0, g.EndX);
    }

    [Fact]
    public void Decode_Stream_CurtainOwn1_FlagFixupSkipsColArray()
    {
        var (main, text) = BuildStream(cOwn: 1, flag: 0x80, rowNum: 2, colNum: 2,
            rowValues: new[] { 11.0, 12.0 }, colValues: new[] { 21.0, 22.0 });

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(0x10000u, g!.Flag);
        Assert.Equal(new[] { 11.0, 12.0 }, g.RowValues);
        Assert.Empty(g.ColValues);
    }

    [Fact]
    public void Decode_Stream_BulgeArc_SamplesEightSegments()
    {
        var (main, text) = BuildStream(sx: 0.0, sy: 0.0, sz: 0.0,
            ex: 100.0, ey: 0.0, ez: 0.0, bulge: 0.5);

        TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(main, text);

        Assert.NotNull(g);
        Assert.Equal(9, g!.Centerline.Count);
        Assert.Equal((0.0, 0.0), g.Centerline[0]);
        Assert.Equal((100.0, 0.0), g.Centerline[^1]);
        Assert.True(Math.Abs(g.Centerline[4].Y) > 1.0);
    }

    [Fact]
    public void Decode_Stream_InvalidContainerHeadersOrBranches_FailClosed()
    {
        Assert.Null(TchCurtainWallDecoder.Decode(Array.Empty<byte>(), Array.Empty<byte>()));
        var (v, t) = BuildStream();
        Assert.NotNull(TchCurtainWallDecoder.Decode(v, t));
        Assert.Null(TchCurtainWallDecoder.Decode(v, null));
        Assert.Null(TchCurtainWallDecoder.Decode(v, Array.Empty<byte>()));
        foreach (int badVer in new[] { 0, 7, 8, 9, 12 })
        {
            var (m, tx) = BuildStream(ver: badVer);
            Assert.Null(TchCurtainWallDecoder.Decode(m, tx));
        }
        var (badVer18, badVer18T) = BuildStream(ver18: 0x10);
        Assert.Null(TchCurtainWallDecoder.Decode(badVer18, badVer18T));
        var (badWallGate, badWallGateT) = BuildStream(wallOwn: 11);
        Assert.Null(TchCurtainWallDecoder.Decode(badWallGate, badWallGateT));
        var (badWall18, badWall18T) = BuildStream(wallOwn18: 0x10);
        Assert.Null(TchCurtainWallDecoder.Decode(badWall18, badWall18T));
        var (badCOwn, badCOwnT) = BuildStream(cOwn: 4);
        Assert.Null(TchCurtainWallDecoder.Decode(badCOwn, badCOwnT));
        var (badCOwn18, badCOwn18T) = BuildStream(cOwn18: 0x10);
        Assert.Null(TchCurtainWallDecoder.Decode(badCOwn18, badCOwn18T));
        var (badGuid1, badGuid1T) = BuildStream(guid1: "BAD");
        Assert.Null(TchCurtainWallDecoder.Decode(badGuid1, badGuid1T));
        var (badGuid2, badGuid2T) = BuildStream(guid2: "BAD");
        Assert.Null(TchCurtainWallDecoder.Decode(badGuid2, badGuid2T));
        var (badLayout2, badLayout2T) = BuildStream(layout2Text: "x");
        Assert.Null(TchCurtainWallDecoder.Decode(badLayout2, badLayout2T));
        var (badField, badFieldT) = BuildStream(fieldMode: 3);
        Assert.Null(TchCurtainWallDecoder.Decode(badField, badFieldT));
        var (badXData, badXDataT) = BuildStream(withXData: true, xDataType: 99);
        Assert.Null(TchCurtainWallDecoder.Decode(badXData, badXDataT));
    }

    [Fact]
    public void Decode_Stream_NonFiniteOrOutOfRangeScalars_FailClosed()
    {
        var (nanPos, nanPosT) = BuildStream(sx: double.NaN);
        Assert.Null(TchCurtainWallDecoder.Decode(nanPos, nanPosT));
        var (nanCol, nanColT) = BuildStream(colU: double.NaN);
        Assert.Null(TchCurtainWallDecoder.Decode(nanCol, nanColT));
        var (badStyle, badStyleT) = BuildStream(style198: 256);
        Assert.Null(TchCurtainWallDecoder.Decode(badStyle, badStyleT));
        var (badC308, badC308T) = BuildStream(c308: 70000);
        Assert.Null(TchCurtainWallDecoder.Decode(badC308, badC308T));
        var (badBool, badBoolT) = BuildStream(bool2f0: 2);
        Assert.Null(TchCurtainWallDecoder.Decode(badBool, badBoolT));
        var (badAlign, badAlignT) = BuildStream(colAlign: 300);
        Assert.Null(TchCurtainWallDecoder.Decode(badAlign, badAlignT));
        var (badRowNum, badRowNumT) = BuildStream(rowNum: 300);
        Assert.Null(TchCurtainWallDecoder.Decode(badRowNum, badRowNumT));
        var (badC3C0, badC3C0T) = BuildStream(c3c0: 256);
        Assert.Null(TchCurtainWallDecoder.Decode(badC3C0, badC3C0T));
        var (highFlag, highFlagT) = BuildStream(flag: 0xFFFFFFFF);
        Assert.Null(TchCurtainWallDecoder.Decode(highFlag, highFlagT));
    }

    [Fact]
    public void Decode_Stream_TruncatedMainOrText_FailClosed()
    {
        var (main, text) = BuildStream();
        Assert.NotNull(TchCurtainWallDecoder.Decode(main, text));
        Assert.Null(TchCurtainWallDecoder.Decode(main.Take(main.Length / 2).ToArray(), text));
        Assert.Null(TchCurtainWallDecoder.Decode(main, text.Take(text.Length / 2).ToArray()));
    }
}
