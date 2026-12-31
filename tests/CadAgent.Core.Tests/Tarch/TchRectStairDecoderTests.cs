using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchRectStairDecoderTests
{
    private const string Guid1 = "{B57091A6-F071-40A1-90B5-CF05B09C431A}";
    private const string Guid2 = "{2143F26C-50DE-40D1-8DC1-33A8F24F5E74}";
    private const uint Flags = 0x60605u;

    private static string Enc(string target)
    {
        string u = "A" + target[0] + "Z" + target.Substring(1);
        var sb = new StringBuilder();
        foreach (char ch in u)
        {
            int w = (ch ^ 0x09) & 0xFFFF;
            sb.Append((char)(0xdf + (w / 26))).Append((char)(0xdf + (w % 26)));
        }
        return sb.ToString();
    }

    private static string Num(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);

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

    private static byte[] BuildLegacy(
        double ox = 1000, double oy = 2000, double oz = 0, double rotation = Math.PI,
        double stepHeight = 150, double treadWidth = 260, double width1 = 1275,
        double totalWidth = 2650, int steps1 = 10, int steps2 = 10, int kind = 0,
        int startSide = 0, int alignment = 2, uint flags = Flags,
        double cutElev = 675, double breakAngle = Math.PI / 6,
        double slab = 1610, double? mWidth = null, double? slab1 = null, double? slab2 = null)
    {
        var w = new TchTestBitWriter();
        w.Bits(5, 8);
        w.BitDouble(50);
        w.BitDouble(0);
        w.Bits(1, 8); w.Bits(0, 8); // tbf=1 count 0
        w.BitLongZero(); // entity fields count 0
        w.Bits(2, 8); // TDbPolyPathEnt own=2
        w.Bits(4, 8); // TDbRectStair own=4
        w.BitDouble(ox); w.BitDouble(oy); w.BitDouble(oz);
        w.BitDouble(rotation);
        w.BitDouble(stepHeight);
        w.BitDouble(treadWidth);
        w.BitDouble(width1);
        w.BitDouble(mWidth ?? slab);
        w.Bits((ulong)steps1, 8);
        w.Bits((ulong)steps2, 8);
        w.BitDouble(totalWidth);
        w.BitDouble(900);
        w.Bits((ulong)kind, 8);
        w.Bits((ulong)startSide, 8);
        w.Bits((ulong)alignment, 8);
        w.BitDouble(60);
        w.BitDouble(0);
        WriteBitLong(w, flags);
        w.BitDouble(200); w.BitDouble(120); w.BitDouble(120);
        w.BitDouble(462.657); w.BitDouble(887.343);
        w.Bits(0, 8); // b210
        w.BitDouble(60); w.BitDouble(60); w.BitDouble(cutElev); w.BitDouble(breakAngle);
        w.BitDouble(3.5); w.BitDouble(slab1 ?? slab); w.BitDouble(slab2 ?? slab); w.BitDouble(1200); w.BitDouble(1200);
        return w.ToArray();
    }

    private static (byte[] Main, byte[] Text) BuildStream(
        double ox = 1000, double oy = 2000, double oz = 0, double rotation = Math.PI,
        double stepHeight = 150, double treadWidth = 260, double width1 = 1275,
        double totalWidth = 2650, int steps1 = 10, int steps2 = 10, int kind = 0,
        int startSide = 0, int alignment = 2, uint flags = Flags,
        double cutElev = 675, double breakAngle = Math.PI / 6,
        double slab = 1610, double? mWidth = null, double? slab1 = null, double? slab2 = null)
    {
        var main = new TchTestBitWriter();
        var text = new TchTestBitWriter();
        main.Bits(10, 8);
        main.Bits(0x11, 8);
        text.Utf16Str(Guid1);
        text.Utf16Str(Enc("50"));
        text.Utf16Str(Enc("0"));
        text.Utf16Str(Enc("1"));
        text.Utf16Str(Enc("5"));
        main.BitLongZero();
        text.Utf16Str("TDBXDATAMAP_BLOCK_BEGIN_");
        text.Utf16Str("TDBXDATAMAP_BLOCK_END_");
        text.Utf16Str(Guid2);
        text.Utf16Str(Enc("0"));
        main.Bits(3, 8); // polyOwn=3
        main.Bits(0x11, 8);
        main.Bits(7, 8); // rectOwn=7
        main.Bits(0x11, 8); // own18
        main.BitDouble(oy); main.BitDouble(oz); main.BitDouble(ox); // 流序 (Y,Z,X)
        foreach (string s in new[]
        {
            Num(rotation), Num(stepHeight), Num(treadWidth), Num(width1), Num(mWidth ?? slab),
            steps1.ToString(), steps2.ToString(), Num(totalWidth), "900",
            kind.ToString(), startSide.ToString(), alignment.ToString(), "60", "0",
            flags.ToString(),
            "200", "120", "120",
            "462.6572327259309", "887.342767274069", "0",
            "60", "60", Num(cutElev), Num(breakAngle), "3.5", Num(slab1 ?? slab), Num(slab2 ?? slab), "1200", "1200", "9",
        }) text.Utf16Str(Enc(s));
        return (main.ToArray(), text.ToArray());
    }

    private static double AbsArea(IReadOnlyList<(double X, double Y)> poly)
    {
        double sum = 0;
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Count];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return Math.Abs(sum) * 0.5;
    }

    [Fact]
    public void Decode_LegacyV5_Kind0_TwoFlightsAndSlabRectangle()
    {
        TchRectStairGeom? g = TchRectStairDecoder.Decode(BuildLegacy(), null);
        Assert.NotNull(g);
        Assert.Equal(5, g!.Version);
        Assert.Equal(4, g.RectOwn);
        Assert.Equal(2, g.PolyOwn);
        Assert.Equal(0, g.Kind);
        Assert.Equal(10, g.Steps1);
        Assert.Equal(10, g.Steps2);
        Assert.Equal(1275, g.StairWidth1);
        Assert.Equal(1275, g.StairWidth2);
        Assert.Equal(1610, g.SlabSize1);
        Assert.Equal(1610, g.SlabSize2);
        Assert.Equal(2650, g.TotalWidth);
        Assert.Equal(25, g.Segments.Count); // 2DFlag=2 首跑 13 + 2DFlag=1 次跑 12
        Assert.All(g.Segments, s =>
        {
            Assert.Equal(2, s.Count);
            Assert.All(s, pt => Assert.True(double.IsFinite(pt.X) && double.IsFinite(pt.Y)));
        });
        Assert.Equal(4, g.SlabOutline.Count);
        Assert.Equal(2, g.HandrailPolylines.Count);
        Assert.All(g.HandrailPolylines, pl =>
        {
            Assert.True(pl.Count >= 2);
            Assert.All(pl, pt => Assert.True(double.IsFinite(pt.X) && double.IsFinite(pt.Y)));
        });
        Assert.True(g.HandrailSegments.Count >= 1);
        Assert.Equal(2650.0 * 1610.0, AbsArea(g.SlabOutline), 3);
        Assert.Contains(g.SlabOutline, p => Math.Abs(p.X - (-1650)) < 1e-6 && Math.Abs(p.Y - 2000) < 1e-6);
        Assert.Contains(g.SlabOutline, p => Math.Abs(p.X - 1000) < 1e-6 && Math.Abs(p.Y - 3610) < 1e-6);
    }

    [Fact]
    public void Decode_StreamV10_MatchesLegacyGeometry()
    {
        var (main, text) = BuildStream();
        TchRectStairGeom? s = TchRectStairDecoder.Decode(main, text);
        TchRectStairGeom? l = TchRectStairDecoder.Decode(BuildLegacy(), null);
        Assert.NotNull(s);
        Assert.NotNull(l);
        Assert.Equal(10, s!.Version);
        Assert.Equal(7, s.RectOwn);
        Assert.Equal(3, s.PolyOwn);
        Assert.Equal(1000, s.OriginX, 6);
        Assert.Equal(2000, s.OriginY, 6);
        Assert.Equal(0, s.OriginZ, 6);
        Assert.Equal(l!.Segments.Count, s.Segments.Count);
        Assert.Equal(l.Segments.Count, s.Segments.Count);
        for (int i = 0; i < l.Segments.Count; i++)
        {
            Assert.Equal(l.Segments[i][0].X, s.Segments[i][0].X, 6);
            Assert.Equal(l.Segments[i][0].Y, s.Segments[i][0].Y, 6);
            Assert.Equal(l.Segments[i][1].X, s.Segments[i][1].X, 6);
            Assert.Equal(l.Segments[i][1].Y, s.Segments[i][1].Y, 6);
        }
        Assert.Equal(l.SlabOutline.Count, s.SlabOutline.Count);
        for (int i = 0; i < l.SlabOutline.Count; i++)
        {
            Assert.Equal(l.SlabOutline[i].X, s.SlabOutline[i].X, 6);
            Assert.Equal(l.SlabOutline[i].Y, s.SlabOutline[i].Y, 6);
        }
    }

    [Fact]
    public void Decode_Kind1_Break3_AndKind2_Direct_CountsDiffer()
    {
        TchRectStairGeom? k1 = TchRectStairDecoder.Decode(BuildLegacy(kind: 1), null);
        TchRectStairGeom? k2 = TchRectStairDecoder.Decode(BuildLegacy(kind: 2), null);
        Assert.NotNull(k1);
        Assert.NotNull(k2);
        Assert.Equal(34, k1!.Segments.Count); // 2DFlag=3 首跑 22 + 12
        Assert.Equal(24, k2!.Segments.Count); // 两跑均 2DFlag=1（12+12）
    }

    [Fact]
    public void Decode_Ascent_Alignment_UnequalSlab_AndHandrailGaps()
    {
        TchRectStairGeom? asc = TchRectStairDecoder.Decode(BuildLegacy(flags: Flags | 2u), null);
        Assert.NotNull(asc);
        Assert.Equal(Flags | 2u, asc!.Flags);
        Assert.NotEmpty(asc.Segments);
        Assert.Equal(2, asc.HandrailPolylines.Count);

        TchRectStairGeom? al = TchRectStairDecoder.Decode(
            BuildLegacy(alignment: 1, steps1: 10, steps2: 8, mWidth: 1200, slab: 1200), null);
        Assert.NotNull(al);
        Assert.Equal(1, al!.Alignment);
        Assert.Equal(1200.0, al.SlabSize1, 6);
        Assert.Equal(1460.0, al.SlabSize2, 6);
        Assert.Equal(6, al.SlabOutline.Count);
        Assert.True(AbsArea(al.SlabOutline) > 0);
        Assert.All(al.SlabOutline, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));

        TchRectStairGeom? al0 = TchRectStairDecoder.Decode(
            BuildLegacy(alignment: 0, mWidth: 1200, slab: 1200), null);
        Assert.NotNull(al0);
        Assert.Equal(1200.0, al0!.SlabSize1, 6);
        Assert.Equal(1200.0, al0.SlabSize2, 6);
        Assert.Equal(4, al0.SlabOutline.Count);
    }

    [Fact]
    public void Decode_ConnectRailDisabled_EmitsSeparateRails()
    {
        TchRectStairGeom? g = TchRectStairDecoder.Decode(BuildLegacy(flags: Flags & ~0x20000u), null);
        Assert.NotNull(g);
        Assert.Equal(Flags & ~0x20000u, g!.Flags);
        Assert.True(g.HandrailPolylines.Count >= 2);
        Assert.All(g.HandrailPolylines, pl =>
        {
            Assert.True(pl.Count >= 2);
            Assert.All(pl, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });
        Assert.True(g.HandrailSegments.Count >= 1);
    }

    [Fact]
    public void Decode_ArcPlatform_TessellatesSlabOutlineWithBulge()
    {
        TchRectStairGeom? g = TchRectStairDecoder.Decode(BuildLegacy(flags: Flags | 8u), null);
        Assert.NotNull(g);
        Assert.Equal(Flags | 8u, g!.Flags);
        Assert.True(g.SlabOutline.Count > 4);
        Assert.All(g.SlabOutline, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        Assert.True(AbsArea(g.SlabOutline) > 2650.0 * 1610.0);
        Assert.Equal(2, g.HandrailPolylines.Count);
    }

    [Fact]
    public void Decode_ArrowFlag_EmitsUpAndDownArrowPaths()
    {
        TchRectStairGeom? k0 = TchRectStairDecoder.Decode(BuildLegacy(kind: 0), null);
        Assert.NotNull(k0);
        Assert.Single(k0!.ArrowPolylines);
        Assert.Equal(2, k0.ArrowPolylines[0].Count);

        TchRectStairGeom? k1 = TchRectStairDecoder.Decode(BuildLegacy(kind: 1), null);
        Assert.NotNull(k1);
        Assert.Equal(2, k1!.ArrowPolylines.Count);
        Assert.Equal(2, k1.ArrowPolylines[0].Count);
        Assert.Equal(4, k1.ArrowPolylines[1].Count);

        TchRectStairGeom? k2 = TchRectStairDecoder.Decode(BuildLegacy(kind: 2), null);
        Assert.NotNull(k2);
        Assert.Single(k2!.ArrowPolylines);
        Assert.Equal(4, k2.ArrowPolylines[0].Count);

        TchRectStairGeom? noArrow = TchRectStairDecoder.Decode(BuildLegacy(flags: Flags & ~0x400u), null);
        Assert.NotNull(noArrow);
        Assert.Empty(noArrow!.ArrowPolylines);

        TchRectStairGeom? arc = TchRectStairDecoder.Decode(
            BuildLegacy(kind: 1, startSide: 1, flags: Flags | 8u), null);
        Assert.NotNull(arc);
        Assert.Equal(2, arc!.ArrowPolylines.Count);
        Assert.True(arc.ArrowPolylines[1].Count > 4); // 第 2 节点 bulge=-π 弧细分
        Assert.All(arc.ArrowPolylines, pl =>
            Assert.All(pl, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y))));
    }

    [Fact]
    public void Decode_EvaRadius_SingleAndDouble_EmitsTwoArcsAndLine()
    {
        TchRectStairGeom? single = TchRectStairDecoder.Decode(BuildLegacy(flags: Flags | 0x10000u), null);
        Assert.NotNull(single);
        Assert.Equal(Flags | 0x10000u, single!.Flags);
        Assert.Equal(2, single.EvaRadiusPolylines.Count);
        Assert.Single(single.EvaRadiusSegments);
        Assert.All(single.EvaRadiusPolylines, pl =>
        {
            Assert.True(pl.Count > 2); // 90° 弧 bulge=tan(π/8) 细分
            Assert.All(pl, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });
        Assert.Equal(2, single.EvaRadiusSegments[0].Count);

        TchRectStairGeom? dbl = TchRectStairDecoder.Decode(BuildLegacy(flags: Flags | 0x400000u), null);
        Assert.NotNull(dbl);
        Assert.Equal(2, dbl!.EvaRadiusPolylines.Count);
        Assert.Single(dbl.EvaRadiusSegments);
        // 单 ran = 平台尺寸 + (踏步数-1)*踏步宽；双 run = mWidth
        Assert.NotEqual(single.EvaRadiusPolylines[0][0].X, dbl.EvaRadiusPolylines[0][0].X);

        TchRectStairGeom? both = TchRectStairDecoder.Decode(BuildLegacy(flags: Flags | 0x10000u | 0x400000u), null);
        Assert.NotNull(both);
        Assert.Equal(4, both!.EvaRadiusPolylines.Count);
        Assert.Equal(2, both.EvaRadiusSegments.Count);

        TchRectStairGeom? none = TchRectStairDecoder.Decode(BuildLegacy(), null);
        Assert.NotNull(none);
        Assert.Empty(none!.EvaRadiusPolylines);
        Assert.Empty(none.EvaRadiusSegments);
    }

    [Fact]
    public void Decode_ShowSlabOff_OmitsSlabOutline()
    {
        uint noSlab = Flags & ~0x40000u;
        TchRectStairGeom? g = TchRectStairDecoder.Decode(BuildLegacy(flags: noSlab), null);
        Assert.NotNull(g);
        Assert.Equal(noSlab, g!.Flags);
        Assert.Empty(g.SlabOutline);
        Assert.NotEmpty(g.Segments);
        Assert.True(g.ArrowPolylines.Count >= 1);
        Assert.Equal(2, g.HandrailPolylines.Count);

        TchRectStairGeom? withSlab = TchRectStairDecoder.Decode(BuildLegacy(), null);
        Assert.NotNull(withSlab);
        Assert.Equal(4, withSlab!.SlabOutline.Count);
    }

    [Fact]
    public void Decode_OutRailFlag_EmitsOutRails()
    {
        TchRectStairGeom? g = TchRectStairDecoder.Decode(BuildLegacy(flags: Flags | 0x2000u), null);
        Assert.NotNull(g);
        Assert.Equal(Flags | 0x2000u, g!.Flags);
        Assert.Equal(2, g.OutRailPolylines.Count);
        Assert.True(g.OutRailSegments.Count >= 1); // kind0/sectPos0 只画首跑，剖切后仅首连线
        Assert.All(g.OutRailPolylines, pl =>
        {
            Assert.True(pl.Count >= 2);
            Assert.All(pl, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });

        TchRectStairGeom? none = TchRectStairDecoder.Decode(BuildLegacy(), null);
        Assert.NotNull(none);
        Assert.Empty(none!.OutRailPolylines);
        Assert.Empty(none.OutRailSegments);

        TchRectStairGeom? k2 = TchRectStairDecoder.Decode(BuildLegacy(kind: 2, flags: Flags | 0x2000u), null);
        Assert.NotNull(k2);
        Assert.Equal(4, k2!.OutRailPolylines.Count); // 两跑各 2 条 ±30 偏移线
        Assert.Equal(4, k2.OutRailSegments.Count);   // 每跑首尾各 1 条连线
    }

    private static bool HasSeg(TchRectStairGeom g, double x1, double y1, double x2, double y2) =>
        g.Segments.Any(s =>
            Math.Abs(s[0].X - x1) < 1e-6 && Math.Abs(s[0].Y - y1) < 1e-6
            && Math.Abs(s[1].X - x2) < 1e-6 && Math.Abs(s[1].Y - y2) < 1e-6);

    [Fact]
    public void Decode_SideBeamFlags_EmitsChildSideBeams()
    {
        // bit20 → 子跑 side=startSide；bit21 → side=1−startSide（ExplodeTo 197–211 行 SetSideBeam）；
        // 偏移量=子跑 d1a0=rect d1d0=120（SetBeamThick(GetBeamThick(this)=+0x1d0)）。
        // kind=2 两跑 2DFlag=1 不裁剪：每跑 12 段 + 置位侧 3 段（P1 连线、P2 连线、偏移侧曲线）。
        TchRectStairGeom? b20 = TchRectStairDecoder.Decode(BuildLegacy(kind: 2, flags: Flags | 0x100000u), null);
        Assert.NotNull(b20);
        Assert.Equal(30, b20!.Segments.Count);
        Assert.All(b20.Segments, s => Assert.Equal(2, s.Count));
        Assert.True(HasSeg(b20, 1000, 5950, 880, 5950));   // 首跑 side0 起点连线（rotation=π，偏移 -120 x）
        Assert.True(HasSeg(b20, 1000, 3610, 880, 3610));   // 首跑 side0 终点连线
        Assert.True(HasSeg(b20, 880, 5950, 880, 3610));    // 首跑偏移 side0
        Assert.True(HasSeg(b20, 880, 5950, -275, 5950));   // 首跑踏步 k=0 起于偏移 side0
        Assert.True(HasSeg(b20, 880, 3610, -275, 3610));   // 首跑踏步 k=9
        Assert.True(HasSeg(b20, -1650, 3610, -1530, 3610)); // 次跑 side0 起点连线（rotation=0，偏移 +120 x）
        Assert.True(HasSeg(b20, -1530, 3610, -1530, 5950)); // 次跑偏移 side0
        Assert.True(HasSeg(b20, -1530, 3610, -375, 3610));  // 次跑踏步 k=0

        TchRectStairGeom? b21 = TchRectStairDecoder.Decode(BuildLegacy(kind: 2, flags: Flags | 0x200000u), null);
        Assert.NotNull(b21);
        Assert.Equal(30, b21!.Segments.Count);
        Assert.True(HasSeg(b21, -275, 5950, -155, 5950));   // 首跑 side1 起点连线（偏移 +120 x）
        Assert.True(HasSeg(b21, -275, 3610, -155, 3610));
        Assert.True(HasSeg(b21, -155, 5950, -155, 3610));   // 首跑偏移 side1
        Assert.True(HasSeg(b21, 1000, 5950, -155, 5950));   // 首跑踏步 k=0 止于偏移 side1
        Assert.True(HasSeg(b21, -375, 3610, -495, 3610));   // 次跑 side1 起点连线（偏移 -120 x）
        Assert.True(HasSeg(b21, -495, 3610, -495, 5950));   // 次跑偏移 side1

        TchRectStairGeom? both = TchRectStairDecoder.Decode(
            BuildLegacy(kind: 2, flags: Flags | 0x100000u | 0x200000u), null);
        Assert.NotNull(both);
        Assert.Equal(36, both!.Segments.Count);
        Assert.True(HasSeg(both, 880, 5950, -155, 5950));   // 首跑踏步 k=0 两端均偏移
        Assert.True(HasSeg(both, -1530, 3610, -495, 3610)); // 次跑踏步 k=0 两端均偏移

        // startSide=1 时 bit20 → side1、bit21 → side0（两跑同侧别映射）。
        TchRectStairGeom? ss1 = TchRectStairDecoder.Decode(
            BuildLegacy(kind: 2, startSide: 1, flags: Flags | 0x100000u), null);
        Assert.NotNull(ss1);
        Assert.Equal(30, ss1!.Segments.Count);
        Assert.True(HasSeg(ss1, -1650, 5950, -1530, 5950)); // 首跑 side1 起点连线
        Assert.True(HasSeg(ss1, -1530, 5950, -1530, 3610)); // 首跑偏移 side1
        Assert.True(HasSeg(ss1, -375, 5950, -1530, 5950));  // 首跑踏步 k=0
        Assert.True(HasSeg(ss1, 1000, 3610, 880, 3610));    // 次跑 side1 起点连线
        Assert.True(HasSeg(ss1, 880, 3610, 880, 5950));     // 次跑偏移 side1

        // kind0（首跑 2DFlag=2 剖切裁剪）侧梁曲线同样进入裁剪曲线表，不 fail-closed。
        TchRectStairGeom? k0 = TchRectStairDecoder.Decode(BuildLegacy(kind: 0, flags: Flags | 0x100000u), null);
        Assert.NotNull(k0);
        Assert.True(k0!.Segments.Count > 25);
        Assert.All(k0.Segments, s =>
            Assert.All(s, pt => Assert.True(double.IsFinite(pt.X) && double.IsFinite(pt.Y))));
    }

    [Fact]
    public void Decode_InvalidOrUnsupported_FailClosed()
    {
        Assert.Null(TchRectStairDecoder.Decode(null, null));
        Assert.Null(TchRectStairDecoder.Decode(Array.Empty<byte>(), null));
        Assert.Null(TchRectStairDecoder.Decode(BuildLegacy(flags: Flags | 0x10u), null)); // 未知位 bit4 仍 fail-closed
        Assert.Null(TchRectStairDecoder.Decode(BuildLegacy(flags: Flags | 0x100000u | 0x10u), null)); // 允许侧梁不放宽其它位
        Assert.Null(TchRectStairDecoder.Decode(BuildLegacy(flags: Flags | 0x80000u), null)); // 未观测位 bit19
        Assert.Null(TchRectStairDecoder.Decode(BuildLegacy(slab: 0), null));
        Assert.Null(TchRectStairDecoder.Decode(BuildLegacy(steps1: 1), null));
        Assert.Null(TchRectStairDecoder.Decode(BuildLegacy().Take(120).ToArray(), null));
        var (m, t) = BuildStream();
        Assert.Null(TchRectStairDecoder.Decode(m, null));
        Assert.Null(TchRectStairDecoder.Decode(m, t.Take(t.Length / 2).ToArray()));
        byte[] truncated = m.Take(m.Length - 10).ToArray();
        Assert.Null(TchRectStairDecoder.Decode(truncated, t));
    }
}
