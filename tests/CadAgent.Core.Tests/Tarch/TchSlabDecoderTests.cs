using System.Text;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchSlabDecoderTests
{
    private static void Inline(TchTestBitWriter w, string s) =>
        w.InlineStr(Encoding.ASCII.GetBytes(s));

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

    private static void WriteBitShort(TchTestBitWriter w, long v)
    {
        if (v == 0) w.Bits(0b10, 2);
        else if (v == 256) w.Bits(0b11, 2);
        else if (v is >= 1 and <= 255) w.BitShort8(v);
        else { w.Bits(0b00, 2); w.U16Le((ushort)v); }
    }

    private static byte[] BuildLegacy(
        int ver = 5, int own = 2, double d8 = 50.0, int tbf = 1,
        double thickness = -120.0, uint visibilityMask = 0, double elevation = 1500.0,
        double[]? outerXy = null, double[]? outerBulges = null, int outerFlags = 1,
        double[][]? holesXy = null, double[][]? holesBulges = null,
        double nx = 0.0, double ny = 0.0, double nz = 1.0,
        int? holeCountOverride = null, bool withXData = false,
        double? overrideD8 = null)
    {
        outerXy ??= new[] { 0.0, 0.0, 100.0, 0.0, 100.0, 100.0, 0.0, 100.0 };
        var w = new TchTestBitWriter();
        w.Bits((ulong)ver, 8);
        if (ver > 1) w.BitDouble(overrideD8 ?? d8);
        if (ver > 2) w.BitDouble(0.0);
        if (ver > 3)
        {
            w.Bits((ulong)tbf, 8);
            if ((tbf & 1) != 0) w.Bits(0, 8);
            if ((tbf & 2) != 0) w.Bits(0, 8);
        }
        if (ver > 4) w.BitLongZero();
        if (ver > 5)
        {
            Inline(w, "TDBXDATAMAP_BLOCK_BEGIN_");
            if (withXData)
            {
                Inline(w, "K");
                w.BitLong8(3);
                w.BitLong8(1);
            }
            Inline(w, "TDBXDATAMAP_BLOCK_END_");
        }
        w.Bits((ulong)own, 8);
        w.BitDouble(thickness);
        if (visibilityMask == 0) w.BitLongZero();
        else
        {
            w.Bits(0b00, 2);
            w.Bits(visibilityMask & 0xff, 8);
            w.Bits((visibilityMask >> 8) & 0xff, 8);
            w.Bits((visibilityMask >> 16) & 0xff, 8);
            w.Bits((visibilityMask >> 24) & 0xff, 8);
        }
        w.BitDouble(elevation);
        WritePoly(w, outerFlags, outerXy, outerBulges);
        int hc = holeCountOverride ?? holesXy?.Length ?? 0;
        WriteBitShort(w, hc);
        for (int i = 0; i < (holesXy?.Length ?? 0); i++)
        {
            double[] hb = holesBulges is not null && i < holesBulges.Length ? holesBulges[i] : new double[holesXy![i].Length / 2];
            WritePoly(w, 1, holesXy![i], hb);
        }
        if (own >= 2)
        {
            w.BitDouble(nx); w.BitDouble(ny); w.BitDouble(nz);
        }
        return w.ToArray();
    }

    [Fact]
    public void Decode_LegacyV5_Own2_RealFieldsAndClosedOutline()
    {
        byte[] main = BuildLegacy(
            outerXy: new[]
            {
                17405.419509376283, 602899.9999998363, 15905.419509376281, 602899.9999998363,
                15905.419509376045, 600000.0000000008, 17405.41950937642, 600000.0000000008,
            },
            thickness: -120.0, elevation: 1578.9);
        TchSlabGeom? g = TchSlabDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Equal(5, g!.Version);
        Assert.Equal(2, g.OwnVersion);
        Assert.Equal(-120.0, g.Thickness);
        Assert.Equal(0u, g.VisibilityMask);
        Assert.Equal(1578.9, g.Elevation, 6);
        Assert.Equal(0.0, g.NormalX);
        Assert.Equal(0.0, g.NormalY);
        Assert.Equal(1.0, g.NormalZ);
        Assert.True(g.Outer.Closed);
        Assert.Equal(4, g.Outer.Vertices.Count);
        Assert.Equal(4, g.Outer.Outline.Count);
        Assert.Equal(17405.419509376283, g.Outer.Outline[0].X, 6);
        Assert.Equal(602899.9999998363, g.Outer.Outline[0].Y, 6);
        Assert.Empty(g.Holes);
    }

    [Fact]
    public void Decode_LegacyV5_Own1_DefaultNormalAndNoNormalBits()
    {
        byte[] main = BuildLegacy(own: 1, elevation: 42.5, nx: 9.0, ny: 9.0, nz: 9.0);
        // own=1 不写 normal；builder 的 own>=2 分支未触发，直接无 normal 位
        TchSlabGeom? g = TchSlabDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Equal(1, g!.OwnVersion);
        Assert.Equal(0.0, g.NormalX);
        Assert.Equal(0.0, g.NormalY);
        Assert.Equal(1.0, g.NormalZ);
        Assert.Equal(42.5, g.Elevation);
        Assert.True(g.Outer.Closed);
    }

    [Fact]
    public void Decode_LegacyV5_HolesAndBulge_Tessellates()
    {
        byte[] main = BuildLegacy(
            holesXy: new[]
            {
                new[] { 10.0, 10.0, 30.0, 10.0, 30.0, 30.0, 10.0, 30.0 },
                new[] { 50.0, 50.0, 80.0, 50.0, 80.0, 80.0, 50.0, 80.0 },
            },
            holesBulges: new[]
            {
                new[] { 0.5, 0.0, 0.0, 0.0 },
                new[] { 0.0, 0.0, 0.0, 0.0 },
            });
        TchSlabGeom? g = TchSlabDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Equal(2, g!.Holes.Count);
        Assert.All(g.Holes, h => Assert.True(h.Closed));
        Assert.True(g.Holes[0].Outline.Count > g.Holes[0].Vertices.Count);
        Assert.Equal(4, g.Holes[1].Outline.Count);
    }

    [Fact]
    public void Decode_LegacyV6_WithXData_Passes()
    {
        byte[] main = BuildLegacy(ver: 6, withXData: true);
        TchSlabGeom? g = TchSlabDecoder.Decode(main, null);
        Assert.NotNull(g);
        Assert.Equal(6, g!.Version);
        Assert.Equal(4, g.Outer.Outline.Count);
    }

    [Fact]
    public void Decode_LegacyV5_PolyCountAtCap_Accepted()
    {
        // 接受侧边界：MaxPolyCount = 1024 个顶点、bulge 全 0 →
        // TessellateOutline 对每个 |bulge| < 1e-12 的顶点只 outList.Add(p0) → 轮廓点数 = 顶点数。
        // 把 MaxPolyCount 从 1024 改成 512 会让本用例变红（拒绝侧 1025 用例仍绿）。
        var xy = new double[1024 * 2];
        for (int i = 0; i < 1024; i++)
        {
            double t = 2.0 * Math.PI * i / 1024;
            xy[i * 2] = 5000.0 * Math.Cos(t);
            xy[(i * 2) + 1] = 5000.0 * Math.Sin(t);
        }

        TchSlabGeom? g = TchSlabDecoder.Decode(BuildLegacy(outerXy: xy), null);

        Assert.NotNull(g);
        Assert.Equal(1024, g!.Outer.Vertices.Count);
        Assert.Equal(1024, g.Outer.Outline.Count);
    }

    [Fact]
    public void Decode_LegacyV5_HoleOutsideOuter_IsKeptAsIs()
    {
        // 显式决策钉死：本切片**不做**孔拓扑校验（与 TchSpaceDecoder.Build 的守卫不同）。
        // 孔完全落在外边界之外仍原样保留，并被渲染成独立闭合折线。
        byte[] main = BuildLegacy(holesXy: new[]
        {
            new[] { 200.0, 200.0, 220.0, 200.0, 220.0, 220.0, 200.0, 220.0 },
        });

        TchSlabGeom? g = TchSlabDecoder.Decode(main, null);

        Assert.NotNull(g);
        Assert.Single(g!.Holes);
        Assert.Equal(4, g.Holes[0].Vertices.Count);
        Assert.Equal(4, g.Holes[0].Outline.Count);
        Assert.True(g.Holes[0].Closed);
    }

    [Fact]
    public void Decode_InvalidInputs_FailClosed()
    {
        Assert.Null(TchSlabDecoder.Decode(null, null));
        Assert.Null(TchSlabDecoder.Decode(Array.Empty<byte>(), null));
        Assert.Null(TchSlabDecoder.Decode(BuildLegacy(ver: 0), null));
        Assert.Null(TchSlabDecoder.Decode(BuildLegacy(ver: 10), null));
        Assert.Null(TchSlabDecoder.Decode(BuildLegacy(own: 3), null));
        Assert.Null(TchSlabDecoder.Decode(BuildLegacy(own: 4), null));
        Assert.Null(TchSlabDecoder.Decode(BuildLegacy(visibilityMask: 1), null));
        Assert.Null(TchSlabDecoder.Decode(BuildLegacy(nz: -1.0), null));
        Assert.Null(TchSlabDecoder.Decode(BuildLegacy(nx: 0.5), null));
        Assert.Null(TchSlabDecoder.Decode(BuildLegacy(overrideD8: double.NaN), null));
        Assert.Null(TchSlabDecoder.Decode(BuildLegacy(holeCountOverride: 1025), null));
        Assert.Null(TchSlabDecoder.Decode(BuildLegacy(outerXy: new[] { 0.0, 0.0, 1.0, 0.0 }), null));
        Assert.Null(TchSlabDecoder.Decode(BuildLegacy(outerXy: new[] { 0.0, 0.0, double.NaN, 0.0, 1.0, 1.0 }), null));
        Assert.Null(TchSlabDecoder.Decode(BuildLegacy(outerFlags: 0, outerBulges: new[] { 0.0, 0.0, 0.0, 0.5 }), null));
        byte[] ok = BuildLegacy();
        Assert.Null(TchSlabDecoder.Decode(ok.Take(ok.Length / 2).ToArray(), null));
    }
}
