using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_SLAB 标本断言（Batch 21 分母）：1 有样标本 arch-s3 5/5 实例解出
/// （arch-s1/arch-s2/elec-tdbe-01/02 0），平板主边界进入 overlay.Slabs。
/// </summary>
public class TchSlabSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchSlabGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchSlabGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_SLAB", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchSlabGeom? g = TchSlabDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ArchS3_SlabCensus_5Of5_Decoded_LegacyContainer()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(5, total);
        Assert.Equal(5, ok);
        Assert.Equal(0, fail);
        Assert.Equal(5, overlay.Slabs.Count);
        Assert.All(overlay.Slabs, s => Assert.Equal("TCH_SLAB", s.DxfClass));
        Assert.All(overlay.Slabs, s => Assert.Null(s.Space));
        Assert.All(overlay.Slabs, s =>
        {
            TchGeomPolyline poly = Assert.Single(s.Polylines);
            Assert.True(poly.Closed);
            Assert.Equal(4, poly.Points.Count);
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(5, g.Version);
            Assert.Equal(2, g.OwnVersion);
            Assert.Equal(-120.0, g.Thickness);
            Assert.Equal(0u, g.VisibilityMask);
            Assert.Equal(0.0, g.NormalX);
            Assert.Equal(0.0, g.NormalY);
            Assert.Equal(1.0, g.NormalZ);
            Assert.True(g.Outer.Closed);
            Assert.Equal(1, g.Outer.Flags);
            Assert.Equal(4, g.Outer.Vertices.Count);
            Assert.Equal(4, g.Outer.Outline.Count);
            Assert.Empty(g.Holes);
            Assert.All(g.Outer.Outline, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });
        Assert.Equal(3, geoms.Count(g => Math.Abs(g.Elevation - 1578.9) < 1e-6));
        Assert.Equal(2, geoms.Count(g => Math.Abs(g.Elevation - 1500.0) < 1e-6));

        TchSlabGeom sample = geoms[0];
        Assert.Equal(1, sample.Outer.Flags);
        Assert.Equal(17405.419509376283, sample.Outer.Outline[0].X, 6);
        Assert.Equal(602899.9999998363, sample.Outer.Outline[0].Y, 6);
        Assert.Equal(15905.419509376281, sample.Outer.Outline[1].X, 6);
        Assert.Equal(15905.419509376045, sample.Outer.Outline[2].X, 6);
        Assert.Equal(600000.0000000008, sample.Outer.Outline[2].Y, 6);
        Assert.Equal(17405.41950937642, sample.Outer.Outline[3].X, 6);
        Assert.Equal(1578.9, sample.Elevation, 6);

        TchGeomRecord rec = overlay.Slabs.Single(s => s.Handle.Equals("52BA", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("TCH_SLAB", rec.DxfClass);
        Assert.False(rec.Hatch);
        TchGeomPolyline poly52BA = Assert.Single(rec.Polylines);
        Assert.True(poly52BA.Closed);
        Assert.Equal(4, poly52BA.Points.Count);
        Assert.Equal(17405.419509376283, poly52BA.Points[0].X, 6);
        Assert.Equal(602899.9999998363, poly52BA.Points[0].Y, 6);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoSlabPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ArchS1(), "arch-s1"),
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
                string.Equals(p.DxfClassName, "TCH_SLAB", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_SLAB payloads={payloads}");
            Assert.True(overlay.Slabs.Count == 0, $"{label}: TCH_SLAB overlay records={overlay.Slabs.Count}");
        }
    }
}
