using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchLineStairDecoderTests
{
    private const string Guid1 = "{B57091A6-F071-40A1-90B5-CF05B09C431A}";
    private const string Guid2 = "{2143F26C-50DE-40D1-8DC1-33A8F24F5E74}";

    private static void WriteBitShort(TchTestBitWriter w, long v)
    {
        if (v is >= 1 and <= 255) w.BitShort8(v);
        else if (v == 0) w.Bits(0b10, 2);
        else { w.Bits(0b00, 2); w.U16Le((ushort)v); }
    }

    private static void WriteBitLong(TchTestBitWriter w, long v)
    {
        if (v == 0) w.BitLongZero();
        else if (v is >= 1 and <= 255) w.BitLong8((byte)v);
        else
        {
            w.Bits(0, 2);
            w.Bits((ulong)(v & 0xff), 8);
            w.Bits((ulong)((v >> 8) & 0xff), 8);
            w.Bits((ulong)((v >> 16) & 0xff), 8);
            w.Bits((ulong)((v >> 24) & 0xff), 8);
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

    private static string Enc10(string target)
    {
        var sb = new StringBuilder();
        foreach (char ch in target)
        {
            int w = (ch ^ 0x05) & 0xFFFF;
            sb.Append((char)(0x41 + (w / 26))).Append((char)(0x41 + (w % 26)));
        }
        return sb.ToString();
    }

    private static string Num(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static void AssertPt((double X, double Y) p, double x, double y)
    {
        Assert.Equal(x, p.X, 6);
        Assert.Equal(y, p.Y, 6);
    }

    private static byte[] BuildLegacy(
        int ver = 5, int stairOwn = 3, int subOwn = 2,
        int steps = 10, double stepHeight = 150.0, int flags170 = 1,
        double breakStart = 0.4, double breakEnd = 0.6, uint flags190 = 5,
        double stepWidth = 260.0, double stairWidth = 1300.0,
        double ox = 0.0, double oy = 0.0, double oz = 0.0, double rotation = 0.0,
        int tbfCount0 = 0)
    {
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        if (ver > 1) w.BitDouble(50.0);
        if (ver > 2) w.BitDouble(0.0);
        if (ver > 3)
        {
            w.Bits(1, 8); // tbf=1 (bit0 指针计数)
            w.Bits((ulong)tbfCount0, 8);
        }
        if (ver > 4) w.BitLongZero();
        if (ver > 5)
        {
            w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
            w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        }
        if (ver > 7) w.InlineStr(Encoding.ASCII.GetBytes(Guid1));
        w.Bits((ulong)stairOwn, 8);
        WriteBitShort(w, steps);
        w.BitDouble(stepHeight);
        w.Bits((ulong)(flags170 & 0xFF), 8);
        if (stairOwn > 1)
        {
            w.BitDouble(breakStart);
            w.BitDouble(breakEnd);
        }
        if (stairOwn > 2)
        {
            WriteBitLong(w, flags190);
            w.BitDouble(200.0); w.BitDouble(120.0); w.BitDouble(120.0);
        }
        w.Bits((ulong)subOwn, 8);
        w.BitDouble(stepWidth);
        w.BitDouble(stairWidth);
        w.BitDouble(ox); w.BitDouble(oy); w.BitDouble(oz);
        w.BitDouble(rotation);
        if (subOwn > 1) w.BitDouble(0.0);
        return w.ToArray();
    }

    private static (byte[] Main, byte[] Text) BuildStream(
        int steps = 10, int flags170 = 1, uint flags190 = 5,
        double breakStart = 0.4, double breakEnd = 0.6,
        double stepWidth = 260.0, double stairWidth = 1300.0,
        double ox = 0.0, double oy = 0.0, double oz = 0.0, double rotation = 0.0)
    {
        const int ver18 = 0x11;
        const int own18 = 0x11;
        const int sub18 = 0x11;
        int Y = 0xdf, Xor = 0x09;
        string E(string s) => Enc(s, Y, Xor, false);

        var main = new TchTestBitWriter();
        var text = new TchTestBitWriter();
        main.Bits(10, 8);
        main.Bits((ulong)ver18, 8);
        text.Utf16Str(Guid1);
        text.Utf16Str(E("50"));
        text.Utf16Str(E("0"));
        text.Utf16Str(E("1")); // tbf=1
        text.Utf16Str(E("5")); // raw count 5 => 0 pointers
        main.BitLongZero();
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str(Guid2);
        text.Utf16Str(E("0"));
        main.Bits(4, 8); // stairOwn=4
        main.Bits((ulong)own18, 8);
        foreach (string s in new[]
        {
            steps.ToString(), "150", flags170.ToString(), Num(breakStart), Num(breakEnd),
            flags190.ToString(), "200", "120", "120",
        }) text.Utf16Str(E(s));
        main.Bits(3, 8); // subOwn=3
        main.Bits((ulong)sub18, 8);
        text.Utf16Str(E(Num(stepWidth)));
        text.Utf16Str(E(Num(stairWidth)));
        main.BitDouble(oy); main.BitDouble(oz); main.BitDouble(ox); // 流序 (Y,Z,X)
        text.Utf16Str(E(Num(rotation)));
        text.Utf16Str(E("0"));
        return (main.ToArray(), text.ToArray());
    }

    private static (byte[] Main, byte[] Text) BuildStreamV9(
        int steps = 10, int flags170 = 1, uint flags190 = 5,
        double breakStart = 0.4, double breakEnd = 0.6,
        double stepWidth = 260.0, double stairWidth = 1300.0,
        double ox = 0.0, double oy = 0.0, double oz = 0.0, double rotation = 0.0,
        int mode = 0x10)
    {
        string E(string s) => Enc10(s);
        var main = new TchTestBitWriter();
        var text = new TchTestBitWriter();
        main.Bits(9, 8);
        main.Bits((ulong)mode, 8);
        text.Utf16Str(E("50"));
        text.Utf16Str(E("0"));
        text.Utf16Str(E("1")); // tbf=1
        text.Utf16Str(E("5")); // raw count 5 => 0 pointers (ver>6 delta +5)
        main.BitLongZero(); // fields count 0
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str(Guid1); // ver9 明文 GUID 在末尾
        main.Bits(4, 8); // stairOwn=4
        main.Bits(0x10, 8); // own18 mode
        foreach (string s in new[]
        {
            steps.ToString(), "150", flags170.ToString(), Num(breakStart), Num(breakEnd),
            flags190.ToString(), "200", "120", "120",
        }) text.Utf16Str(E(s));
        main.Bits(3, 8); // subOwn=3
        main.Bits(0x10, 8); // sub18 mode
        text.Utf16Str(E(Num(stepWidth)));
        text.Utf16Str(E(Num(stairWidth)));
        main.BitDouble(ox); main.BitDouble(oy); main.BitDouble(oz); // ver9 点序直接 (X,Y,Z)
        text.Utf16Str(E(Num(rotation)));
        text.Utf16Str(E("0"));
        return (main.ToArray(), text.ToArray());
    }

    [Fact]
    public void Decode_LegacyV5_2DFlag1_StandardStairSidesAndTreads()
    {
        TchLineStairGeom? g = TchLineStairDecoder.Decode(BuildLegacy(), null);
        Assert.NotNull(g);
        Assert.Equal(10, g!.StepNum);
        Assert.Equal(1, g.TwoDFlag);
        Assert.False(g.IsAscent);
        Assert.Equal(12, g.Segments.Count); // 2 侧边 + 10 踏步线
        AssertPt(g.Segments[0][0], 0, 0);
        AssertPt(g.Segments[0][1], 0, 2340); // L2*(steps-1)=260*9
        AssertPt(g.Segments[1][0], 1300, 0);
        AssertPt(g.Segments[1][1], 1300, 2340);
        AssertPt(g.Segments[2][0], 0, 0);
        AssertPt(g.Segments[2][1], 1300, 0);
        AssertPt(g.Segments[3][0], 0, 260);
        AssertPt(g.Segments[3][1], 1300, 260);
        AssertPt(g.Segments[11][0], 0, 2340);
        AssertPt(g.Segments[11][1], 1300, 2340);
    }

    [Fact]
    public void Decode_LegacyV5_2DFlag3_BreakSectionClipsAndAddsSevenBreakLines()
    {
        byte[] main = BuildLegacy(flags170: 19, breakStart: 0.3427090612784673,
            breakEnd: 0.6572909387215327);
        TchLineStairGeom? g = TchLineStairDecoder.Decode(main, null,
            new TchGlobalConfig(8, 19, 2, 0));
        Assert.NotNull(g);
        Assert.Equal(3, g!.TwoDFlag);
        Assert.True(g.Segments.Count > 7);
        Assert.All(g.Segments, s =>
        {
            Assert.Equal(2, s.Count);
            Assert.All(s, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });
    }

    [Fact]
    public void Decode_LegacyV5_AscentStair_StepIntervalCount()
    {
        // u190=7: bit1 ascent=1, bit2 slant=1 -> uVar32=steps，长度=L2*steps，踏步线 steps+1
        TchLineStairGeom? g = TchLineStairDecoder.Decode(BuildLegacy(flags190: 7), null);
        Assert.NotNull(g);
        Assert.True(g!.IsAscent);
        Assert.True(g.HasSlant);
        Assert.Equal(13, g.Segments.Count); // 2 + 11 (0..10)
        AssertPt(g.Segments[0][1], 0, 2600);
    }

    [Fact]
    public void Decode_StreamV10_Own4_SubOwn3_MatchesLegacyGeometry()
    {
        var (main, text) = BuildStream();
        TchLineStairGeom? s = TchLineStairDecoder.Decode(main, text);
        TchLineStairGeom? l = TchLineStairDecoder.Decode(BuildLegacy(), null);
        Assert.NotNull(s);
        Assert.NotNull(l);
        Assert.Equal(4, s!.StairOwn);
        Assert.Equal(3, s.LineOwn);
        Assert.Equal(10, s.StepNum);
        Assert.Equal(s.Segments.Count, l!.Segments.Count);
        AssertPt(s.Segments[0][0], 0, 0);
        AssertPt(s.Segments[0][1], 0, 2340);
        AssertPt(s.Segments[1][0], 1300, 0);
    }

    [Fact]
    public void Decode_LegacyV5_NonZeroTbfPointerCount_Ignored()
    {
        TchLineStairGeom? g = TchLineStairDecoder.Decode(BuildLegacy(ver: 5, tbfCount0: 2), null);
        Assert.NotNull(g);
        Assert.Equal(12, g!.Segments.Count);
        AssertPt(g.Segments[0][0], 0, 0);
        AssertPt(g.Segments[0][1], 0, 2340);
    }

    [Fact]
    public void Decode_LegacyV8_Extended_InlineGuidAndCountOffsetIgnored()
    {
        byte[] main = BuildLegacy(ver: 8, tbfCount0: 5, stepWidth: 270.0, stairWidth: 1200.0,
            ox: 344308.2914848975, oy: 291369.897515152, oz: 0.0, steps: 7);
        TchLineStairGeom? g = TchLineStairDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Equal(8, g!.Version);
        Assert.Equal(3, g.StairOwn);
        Assert.Equal(2, g.LineOwn);
        Assert.Equal(7, g.StepNum);
        Assert.Equal(270.0, g.StepWidth);
        Assert.Equal(1200.0, g.StairWidth);
        Assert.Equal(344308.2914848975, g.OriginX, 6);
        Assert.Equal(291369.897515152, g.OriginY, 6);
        Assert.Equal(9, g.Segments.Count); // 2 侧边 + 7 踏步
        AssertPt(g.Segments[0][1], 344308.2914848975, 291369.897515152 + 270.0 * 6);
    }

    [Fact]
    public void Decode_StreamV9_Mode10_DirectOriginOrderAndMatchesLegacyGeometry()
    {
        var (main, text) = BuildStreamV9(ox: 100.0, oy: 200.0, oz: 300.0, rotation: Math.PI);
        TchLineStairGeom? s = TchLineStairDecoder.Decode(main, text);
        Assert.NotNull(s);
        Assert.Equal(9, s!.Version);
        Assert.Equal(4, s.StairOwn);
        Assert.Equal(3, s.LineOwn);
        Assert.Equal(100.0, s.OriginX, 6);
        Assert.Equal(200.0, s.OriginY, 6);
        Assert.Equal(300.0, s.OriginZ, 6);
        Assert.Equal(Math.PI, s.Rotation, 9);
        Assert.Equal(12, s.Segments.Count);
        AssertPt(s.Segments[0][0], 100, 200);
        AssertPt(s.Segments[0][1], 100, 200 - 2340);
        AssertPt(s.Segments[1][0], 100 - 1300, 200);

        TchLineStairGeom? l = TchLineStairDecoder.Decode(
            BuildLegacy(ox: 100.0, oy: 200.0, oz: 300.0, rotation: Math.PI), null);
        Assert.NotNull(l);
        Assert.Equal(l!.Segments.Count, s.Segments.Count);
        for (int i = 0; i < l.Segments.Count; i++)
        {
            AssertPt(s.Segments[i][0], l.Segments[i][0].X, l.Segments[i][0].Y);
            AssertPt(s.Segments[i][1], l.Segments[i][1].X, l.Segments[i][1].Y);
        }
    }

    [Fact]
    public void Decode_LegacyV5_2DFlag2_ClipsInsideAndBoundaryPlusFiveSectionLines()
    {
        TchLineStairGeom? g = TchLineStairDecoder.Decode(BuildLegacy(flags170: 2), null);
        Assert.NotNull(g);
        Assert.Equal(2, g!.TwoDFlag);
        Assert.Equal(13, g.Segments.Count); // 5 内部段 + 3 边界段 + 5 剖切折线
        Assert.All(g.Segments, s =>
        {
            Assert.Equal(2, s.Count);
            Assert.All(s, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });
        AssertPt(g.Segments[0][0], 0, 260);
        AssertPt(g.Segments[0][1], 1300, 260);
        // 最后 5 段为 param3 相邻点折线 [B,I10,Pminus,Pplus,I9,A]
        AssertPt(g.Segments[8][0], 1300, 1404);
        AssertPt(g.Segments[12][1], 0, 936);
    }

    [Fact]
    public void Decode_LegacyV5_2DFlag4_ReversedSectionClipsInsideAndBoundaryPlusFiveLines()
    {
        TchLineStairGeom? g = TchLineStairDecoder.Decode(BuildLegacy(flags170: 4), null);
        Assert.NotNull(g);
        Assert.Equal(4, g!.TwoDFlag);
        Assert.Equal(13, g.Segments.Count); // 5 内部段 + 3 边界段 + 5 剖切折线
        Assert.All(g.Segments, s =>
        {
            Assert.Equal(2, s.Count);
            Assert.All(s, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });
        // 与 2DFlag=2 反向：仅保留上方内侧段（首段 y=1040，切口位于 A/B 之上）
        AssertPt(g.Segments[0][0], 0, 1040);
        Assert.True(g.Segments[0][1].X > 288 && g.Segments[0][1].X < 289);
        // 最后 5 段仍为 param3 正向相邻点折线 [B,I10,Pminus,Pplus,I9,A]
        int n = g.Segments.Count;
        AssertPt(g.Segments[n - 5][0], 1300, 1404);
        AssertPt(g.Segments[n - 1][1], 0, 936);
    }

    [Fact]
    public void Decode_LegacyV5_StepNumAboveCap_FailsClosed()
    {
        // MaxStepNum = 1024（与本切片 MaxPolyCount / MaxHoleCount 口径一致）；
        // 原 0xFFFF 会让单对象产出 65537 条 curve，2DFlag 2/4 下再放大到 ≈59 万段。
        Assert.Null(TchLineStairDecoder.Decode(BuildLegacy(steps: 1025, flags170: 1), null));
    }

    [Fact]
    public void Decode_LegacyV5_StepNumAtCap_Accepted()
    {
        // 接受侧边界：stepNum = 1024、isAscent=false（flags190=5）→ length = 260 × 1023；
        // intervals = 1023、includeAllSteps = true → k=0..1023 共 1024 条踏步线 + 2 条侧边 = 1026 段。
        TchLineStairGeom? g = TchLineStairDecoder.Decode(BuildLegacy(steps: 1024, flags170: 1), null);
        Assert.NotNull(g);
        Assert.Equal(1024, g!.StepNum);
        Assert.False(g.IsAscent);
        Assert.Equal(1026, g.Segments.Count);
    }

    [Fact]
    public void Decode_LegacyV5_2DFlag2_BreakRatioOutOfRange_FailsClosed()
    {
        // BuildSection: !(1.5 >= 0 && 1.5 <= 1) → null；2DFlag 2/3/4 必须 fail-closed，
        // 不得退回未裁剪的完整侧边+踏步几何。
        Assert.Null(TchLineStairDecoder.Decode(
            BuildLegacy(flags170: 2, breakStart: 1.5, breakEnd: 0.6), null));
    }

    [Fact]
    public void Decode_LegacyV5_2DFlag3_BreakRatioOutOfRange_FailsClosed()
    {
        // BuildSection: !(-0.1 >= 0 && -0.1 <= 1) → null。
        Assert.Null(TchLineStairDecoder.Decode(
            BuildLegacy(flags170: 3, breakStart: 0.4, breakEnd: -0.1), null));
    }

    [Fact]
    public void Decode_LegacyV5_2DFlag4_BreakRatioOutOfRange_FailsClosed()
    {
        Assert.Null(TchLineStairDecoder.Decode(
            BuildLegacy(flags170: 4, breakStart: 2.0, breakEnd: 0.6), null));
    }

    [Fact]
    public void Decode_LegacyV5_2DFlag1_SideBeamOffsetsSideAndTreads()
    {
        // GetSideBeam(0)=3DFlag&2（flags170 0x20）：TDbStair::ExplodeOrDraw2d 341–521 直线分支，
        // side0 沿 angle(p1→p2)−π/2=rotation 平移 +d1a0(=120)，追加 P1/P2 连线与偏移侧曲线，踏步改连偏移侧。
        TchLineStairGeom? g0 = TchLineStairDecoder.Decode(BuildLegacy(flags170: 0x21), null);
        Assert.NotNull(g0);
        Assert.Equal(1, g0!.TwoDFlag);
        Assert.Equal(15, g0.Segments.Count); // 2 侧边 + 3 侧梁段 + 10 踏步
        AssertPt(g0.Segments[0][0], 0, 0);
        AssertPt(g0.Segments[0][1], 0, 2340);
        AssertPt(g0.Segments[1][0], 1300, 0);
        AssertPt(g0.Segments[2][0], 0, 0);
        AssertPt(g0.Segments[2][1], 120, 0);
        AssertPt(g0.Segments[3][0], 0, 2340);
        AssertPt(g0.Segments[3][1], 120, 2340);
        AssertPt(g0.Segments[4][0], 120, 0);
        AssertPt(g0.Segments[4][1], 120, 2340);
        AssertPt(g0.Segments[5][0], 120, 0);
        AssertPt(g0.Segments[5][1], 1300, 0);
        AssertPt(g0.Segments[6][0], 120, 260);
        AssertPt(g0.Segments[6][1], 1300, 260);
        AssertPt(g0.Segments[14][0], 120, 2340);
        AssertPt(g0.Segments[14][1], 1300, 2340);

        // GetSideBeam(1)=3DFlag&4（flags170 0x40）：side1 平移 −d1a0（x=1180）。
        TchLineStairGeom? g1 = TchLineStairDecoder.Decode(BuildLegacy(flags170: 0x41), null);
        Assert.NotNull(g1);
        Assert.Equal(15, g1!.Segments.Count);
        AssertPt(g1.Segments[2][0], 1300, 0);
        AssertPt(g1.Segments[2][1], 1180, 0);
        AssertPt(g1.Segments[3][0], 1300, 2340);
        AssertPt(g1.Segments[3][1], 1180, 2340);
        AssertPt(g1.Segments[4][0], 1180, 0);
        AssertPt(g1.Segments[4][1], 1180, 2340);
        AssertPt(g1.Segments[5][0], 0, 0);
        AssertPt(g1.Segments[5][1], 1180, 0);
        AssertPt(g1.Segments[14][0], 0, 2340);
        AssertPt(g1.Segments[14][1], 1180, 2340);

        // 双侧重梁（3DFlag=6）：两段连线各 2 + 偏移侧各 1 + 两原始侧 + 10 踏步 = 18 段。
        TchLineStairGeom? gb = TchLineStairDecoder.Decode(BuildLegacy(flags170: 0x61), null);
        Assert.NotNull(gb);
        Assert.Equal(18, gb!.Segments.Count);
        AssertPt(gb.Segments[4][0], 120, 0);
        AssertPt(gb.Segments[4][1], 120, 2340);
        AssertPt(gb.Segments[7][0], 1180, 0);
        AssertPt(gb.Segments[7][1], 1180, 2340);
        AssertPt(gb.Segments[8][0], 120, 0);
        AssertPt(gb.Segments[8][1], 1180, 0);
        AssertPt(gb.Segments[17][0], 120, 2340);
        AssertPt(gb.Segments[17][1], 1180, 2340);
    }

    [Fact]
    public void Decode_SideBeam_RotatedOffsetDirection_UsesCurveAngleMinusHalfPi()
    {
        // rotation=π：侧曲线 p1→p2 方向 3π/2，angle−π/2=π → offset(+d1a0) 沿 (-1,0) 平移 120。
        TchLineStairGeom? g = TchLineStairDecoder.Decode(
            BuildLegacy(flags170: 0x21, ox: 100.0, oy: 200.0, rotation: Math.PI), null);
        Assert.NotNull(g);
        Assert.Equal(15, g!.Segments.Count);
        AssertPt(g.Segments[2][0], 100, 200);
        AssertPt(g.Segments[2][1], -20, 200);
        AssertPt(g.Segments[3][0], 100, 200 - 2340);
        AssertPt(g.Segments[3][1], -20, 200 - 2340);
        AssertPt(g.Segments[4][0], -20, 200);
        AssertPt(g.Segments[4][1], -20, 200 - 2340);
        AssertPt(g.Segments[5][0], -20, 200);
        AssertPt(g.Segments[5][1], 100 - 1300, 200);
    }

    [Fact]
    public void Decode_StreamV10_SideBeam_MatchesLegacyGeometry()
    {
        var (main, text) = BuildStream(flags170: 0x21);
        TchLineStairGeom? s = TchLineStairDecoder.Decode(main, text);
        TchLineStairGeom? l = TchLineStairDecoder.Decode(BuildLegacy(flags170: 0x21), null);
        Assert.NotNull(s);
        Assert.NotNull(l);
        Assert.Equal(15, s!.Segments.Count);
        Assert.Equal(l!.Segments.Count, s.Segments.Count);
        for (int i = 0; i < l.Segments.Count; i++)
        {
            AssertPt(s.Segments[i][0], l.Segments[i][0].X, l.Segments[i][0].Y);
            AssertPt(s.Segments[i][1], l.Segments[i][1].X, l.Segments[i][1].Y);
        }
        AssertPt(s.Segments[4][0], 120, 0);
        AssertPt(s.Segments[4][1], 120, 2340);
    }

    [Fact]
    public void Decode_SideBeam_WithSectionFlags_ClipsSameCurveList()
    {
        // 2DFlag=2/3/4 的剖切多边形由原始侧曲线构造（native 在裁剪前还原），侧梁曲线同在曲线表内一并裁剪。
        TchLineStairGeom? g2 = TchLineStairDecoder.Decode(BuildLegacy(flags170: 0x22), null);
        Assert.NotNull(g2);
        Assert.Equal(2, g2!.TwoDFlag);
        Assert.All(g2.Segments, s =>
        {
            Assert.Equal(2, s.Count);
            Assert.All(s, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });
        Assert.True(g2.Segments.Count > 8);

        TchLineStairGeom? g3 = TchLineStairDecoder.Decode(BuildLegacy(flags170: 0x23), null);
        Assert.NotNull(g3);
        Assert.Equal(3, g3!.TwoDFlag);
        Assert.True(g3.Segments.Count > 7);
        Assert.All(g3.Segments, s =>
        {
            Assert.Equal(2, s.Count);
            Assert.All(s, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });
    }

    [Fact]
    public void Decode_LegacyV5_Own2NoSideBeamBits_Accepted()
    {
        // 正对照：与 Decode_InvalidOrUnsupported_FailClosed 中 `stairOwn<=2 + 侧梁位` 负向配对。
        // 同一 own<=2 载荷在不带侧梁位（flags170=1、无 flags190 块）时须正常解码，
        // 防止回归把 legacy own<=2 整体拒掉。
        TchLineStairGeom? g = TchLineStairDecoder.Decode(
            BuildLegacy(stairOwn: 2, subOwn: 2, flags170: 1), null);
        Assert.NotNull(g);
        Assert.Equal(2, g!.StairOwn);
        Assert.Equal(2, g.LineOwn);
        Assert.Equal(1, g.TwoDFlag);
        Assert.Equal(12, g.Segments.Count); // 2 侧边 + 10 踏步
        Assert.All(g.Segments, s =>
        {
            Assert.Equal(2, s.Count);
            Assert.All(s, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });
        AssertPt(g.Segments[0][0], 0, 0);
        AssertPt(g.Segments[0][1], 0, 2340);
    }

    [Fact]
    public void Decode_InvalidOrUnsupported_FailClosed()
    {
        Assert.Null(TchLineStairDecoder.Decode(null, null));
        Assert.Null(TchLineStairDecoder.Decode(Array.Empty<byte>(), null));
        Assert.Null(TchLineStairDecoder.Decode(BuildLegacy(flags170: 5), null)); // 2DFlag=5
        Assert.Null(TchLineStairDecoder.Decode(BuildLegacy(flags170: 0x68), null)); // 2DFlag=8（含侧梁位仍拒绝）
        Assert.Null(TchLineStairDecoder.Decode(BuildLegacy(stairOwn: 2, subOwn: 2, flags170: 0x21), null)); // 侧梁偏移 d1a0 未随载荷读入（own<=2）fail-closed
        Assert.Null(TchLineStairDecoder.Decode(BuildLegacy(flags170: 0x21, flags190: 5 | 0x80), null)); // 侧梁 + 未知 flags190 位
        Assert.Null(TchLineStairDecoder.Decode(BuildLegacy(flags190: 5 | 0x400), null)); // arrow
        Assert.Null(TchLineStairDecoder.Decode(BuildLegacy(flags190: 5 | 0x80), null)); // unknown flag
        Assert.Null(TchLineStairDecoder.Decode(BuildLegacy(steps: 1), null));
        Assert.Null(TchLineStairDecoder.Decode(BuildLegacy(stepWidth: 0.0), null));
        Assert.Null(TchLineStairDecoder.Decode(BuildLegacy(ox: double.NaN), null));
        Assert.Null(TchLineStairDecoder.Decode(BuildLegacy(stairOwn: 4), null));
        Assert.Null(TchLineStairDecoder.Decode(BuildLegacy(subOwn: 3), null));
        byte[] ok = BuildLegacy();
        Assert.Null(TchLineStairDecoder.Decode(ok.Take(ok.Length / 2).ToArray(), null));
        byte[] breakMain = BuildLegacy(flags170: 19);
        Assert.Null(TchLineStairDecoder.Decode(breakMain, null,
            new TchGlobalConfig(8, 19, 2, 0x20))); // SingleSectionControl 分支无标本 fail-closed
        byte[] v8BadGuid = BuildLegacy(ver: 8, tbfCount0: 5);
        Assert.Null(TchLineStairDecoder.Decode(v8BadGuid.Take(v8BadGuid.Length - 12).ToArray(), null));
        var (sm, st) = BuildStream();
        Assert.Null(TchLineStairDecoder.Decode(sm, null));
        Assert.Null(TchLineStairDecoder.Decode(sm, st.Take(st.Length / 2).ToArray()));
        var (m9, t9) = BuildStreamV9();
        Assert.Null(TchLineStairDecoder.Decode(m9, null));
        Assert.Null(TchLineStairDecoder.Decode(m9, t9.Take(t9.Length / 2).ToArray()));
        var (m9BadMode, t9b) = BuildStreamV9(mode: 0x11);
        Assert.Null(TchLineStairDecoder.Decode(m9BadMode, t9b));
    }
}
