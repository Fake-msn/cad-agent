using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_RECTSTAIR 标本断言（Batch 24 分母）：2 有样标本 17/17 实例解出
/// （arch-s1 9 stream own7、arch-s3 8 legacy own4；arch-s2/elec-tdbe-01/02 0），
/// 两跑直线楼梯与平台轮廓进入 overlay.RectStairs。
/// </summary>
public class TchRectStairSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchRectStairGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchRectStairGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_RECTSTAIR", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchRectStairGeom? g = TchRectStairDecoder.Decode(p.ClassBytes, p.TextBytes, null);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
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

    /// <summary>标本 flags 均含 bit10（IsArrow）：kind0 单「上」2 点、kind2 单「下」4 点、kind1 两条。</summary>
    private static void AssertAllArrows(TchRectStairGeom g)
    {
        Assert.All(g.ArrowPolylines, pl =>
        {
            Assert.True(pl.Count >= 2);
            Assert.All(pl, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });
        if (g.Kind == 0)
        {
            Assert.Single(g.ArrowPolylines);
            Assert.Equal(2, g.ArrowPolylines[0].Count);
        }
        else if (g.Kind == 2)
        {
            Assert.Single(g.ArrowPolylines);
            Assert.Equal(4, g.ArrowPolylines[0].Count);
        }
        else
        {
            Assert.Equal(2, g.ArrowPolylines.Count);
            Assert.Equal(2, g.ArrowPolylines[0].Count);
            Assert.Equal(4, g.ArrowPolylines[1].Count);
        }
    }

    /// <summary>
    /// TchOverlayDecoder 的 TCH_RECTSTAIR 分支逐条接线：Segments→HandrailPolylines→HandrailSegments→
    /// ArrowPolylines→EvaRadiusPolylines→EvaRadiusSegments→OutRailPolylines→OutRailSegments→闭合平台轮廓。
    /// </summary>
    private static void AssertOverlayWiring(List<TchRectStairGeom> geoms, TchOverlay overlay)
    {
        Assert.Equal(overlay.RectStairs.Count, geoms.Count);
        for (int i = 0; i < geoms.Count; i++)
        {
            TchRectStairGeom g = geoms[i];
            TchGeomRecord r = overlay.RectStairs[i];
            int extra = g.HandrailPolylines.Count + g.HandrailSegments.Count
                      + g.ArrowPolylines.Count + g.EvaRadiusPolylines.Count + g.EvaRadiusSegments.Count
                      + g.OutRailPolylines.Count + g.OutRailSegments.Count
                      + (g.SlabOutline.Count >= 2 ? 1 : 0);
            Assert.Equal(g.Segments.Count + extra, r.Polylines.Count);
            for (int k = 0; k < g.Segments.Count; k++)
            {
                Assert.Equal(g.Segments[k][0], r.Polylines[k].Points[0]);
                Assert.Equal(g.Segments[k][1], r.Polylines[k].Points[1]);
            }
            Assert.True(r.Polylines[^1].Closed);           // 平台轮廓：闭合
            Assert.Equal(4, r.Polylines[^1].Points.Count); // 标本 slab1==slab2 → 4 点
            Assert.Equal(g.SlabOutline[0], r.Polylines[^1].Points[0]);
        }
    }

    [SkippableFact]
    public void ArchS1_RectStairCensus_9Of9_Decoded_StreamContainer()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(9, total);
        Assert.Equal(9, ok);
        Assert.Equal(0, fail);
        Assert.Equal(9, overlay.RectStairs.Count);
        Assert.All(overlay.RectStairs, r => Assert.Equal("TCH_RECTSTAIR", r.DxfClass));
        Assert.All(overlay.RectStairs, r => Assert.Null(r.Space));
        Assert.Equal(4, geoms.Count(g => g.Kind == 0));
        Assert.Equal(2, geoms.Count(g => g.Kind == 1));
        Assert.Equal(3, geoms.Count(g => g.Kind == 2));
        Assert.All(geoms, g =>
        {
            Assert.Equal(10, g.Version);
            Assert.Equal(7, g.RectOwn);
            Assert.Equal(3, g.PolyOwn);
            Assert.Equal(0x60605u, g.Flags);
            Assert.Equal(2, g.Alignment);
            Assert.Equal(260.0, g.TreadWidth);
            Assert.True(g.CutElevation > 0);
            Assert.NotEmpty(g.Segments);
            Assert.Equal(4, g.SlabOutline.Count);
            Assert.All(g.Segments, s =>
            {
                Assert.Equal(2, s.Count);
                Assert.All(s, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
            });
            Assert.Equal(2, g.HandrailPolylines.Count);
            Assert.All(g.HandrailPolylines, pl =>
            {
                Assert.True(pl.Count >= 2);
                Assert.All(pl, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
            });
            Assert.True(g.HandrailSegments.Count >= 1);
            Assert.Equal(g.TotalWidth * g.SlabSize1, AbsArea(g.SlabOutline), 3);
            AssertAllArrows(g);
        });

        TchRectStairGeom sample = geoms[0];
        Assert.Equal(102323.85743550037, sample.OriginX, 6);
        Assert.Equal(65807.9402377219, sample.OriginY, 6);
        Assert.Equal(Math.PI, sample.Rotation, 9);
        Assert.Equal(10, sample.Steps1);
        Assert.Equal(10, sample.Steps2);
        Assert.Equal(1610.0, sample.SlabSize1, 6);
        Assert.Equal(25, sample.Segments.Count);
        Assert.Equal(2650.0 * 1610.0, AbsArea(sample.SlabOutline), 3);
        Assert.Contains(sample.SlabOutline, p => Math.Abs(p.X - 99673.85743550037) < 1e-6 && Math.Abs(p.Y - 67417.9402377219) < 1e-6);
        AssertOverlayWiring(geoms, overlay);
    }

    [SkippableFact]
    public void ArchS3_RectStairCensus_8Of8_Decoded_LegacyContainer()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(8, total);
        Assert.Equal(8, ok);
        Assert.Equal(0, fail);
        Assert.Equal(8, overlay.RectStairs.Count);
        Assert.All(overlay.RectStairs, r => Assert.Equal("TCH_RECTSTAIR", r.DxfClass));
        Assert.All(overlay.RectStairs, r => Assert.Null(r.Space));
        Assert.All(geoms, g =>
        {
            Assert.Equal(5, g.Version);
            Assert.Equal(4, g.RectOwn);
            Assert.Equal(2, g.PolyOwn);
            Assert.Equal(0, g.Kind);
            Assert.Equal(0x60605u, g.Flags);
            Assert.Equal(4, g.SlabOutline.Count);
            Assert.Equal(2, g.HandrailPolylines.Count);
            Assert.True(g.HandrailSegments.Count >= 1);
            Assert.True(g.Segments.Count >= 20);
            Assert.Equal(g.TotalWidth * g.SlabSize1, AbsArea(g.SlabOutline), 3);
            AssertAllArrows(g);
        });
        Assert.Equal(5, geoms.Count(g => g.StartSide == 1));
        Assert.Equal(3, geoms.Count(g => g.StartSide == 0));

        TchRectStairGeom sample = geoms[0];
        Assert.Equal(68199.9658402423, sample.OriginX, 6);
        Assert.Equal(93499.68651333742, sample.OriginY, 6);
        Assert.Equal(Math.PI, sample.Rotation, 9);
        Assert.Equal(2700.0, sample.TotalWidth, 6);
        Assert.Equal(1500.0, sample.SlabSize1, 6);
        Assert.Equal(25, sample.Segments.Count);
        Assert.Equal(2700.0 * 1500.0, AbsArea(sample.SlabOutline), 3);
        AssertOverlayWiring(geoms, overlay);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoRectStairPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ArchS2(), "arch-s2"),
            (TarchSpecimens.ElecTdbe01(), "elec-tdbe-01"),
            (TarchSpecimens.ElecTdbe02(), "elec-tdbe-02"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
        {
            using var reader = new DwgReader(path!);
            var doc = reader.Read();
            int payloads = reader.TchPayloads.Items.Count(p =>
                string.Equals(p.DxfClassName, "TCH_RECTSTAIR", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_RECTSTAIR payloads={payloads}");
            Assert.True(overlay.RectStairs.Count == 0, $"{label}: TCH_RECTSTAIR overlay records={overlay.RectStairs.Count}");
        }
    }
}
