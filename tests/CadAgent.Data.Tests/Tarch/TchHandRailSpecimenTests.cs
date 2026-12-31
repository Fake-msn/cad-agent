using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_HANDRAIL 标本断言（Task 1 分母）：2 有样标本 30/30 实例解出
/// （arch-s1 4 stream own3、arch-s3 26 legacy own2；arch-s2/elec-tdbe-01/02 0），
/// 两条侧边折线 + 首尾连线进入 overlay.Handrails。
/// </summary>
public class TchHandRailSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchHandRailGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchHandRailGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_HANDRAIL", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchHandRailGeom? g = TchHandRailDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    private static void AssertSidesAreOpenPolylines(TchHandRailGeom g)
    {
        Assert.Single(g.PathPolylines);
        Assert.Equal(2, g.SidePolylines.Count);
        Assert.Equal(2, g.SideSegments.Count);
        Assert.Equal(g.PathPolylines[0].Count, g.SidePolylines[0].Count);
        Assert.Equal(g.PathPolylines[0].Count, g.SidePolylines[1].Count);
        Assert.All(g.SidePolylines, pl =>
        {
            Assert.True(pl.Count >= 2);
            Assert.All(pl, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });
        Assert.All(g.SideSegments, seg =>
        {
            Assert.Equal(2, seg.Count);
            Assert.All(seg, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });
        // 连线 = 首-首 / 尾-尾
        Assert.Equal(g.SidePolylines[0][0], g.SideSegments[0][0]);
        Assert.Equal(g.SidePolylines[1][0], g.SideSegments[0][1]);
        Assert.Equal(g.SidePolylines[0][^1], g.SideSegments[1][0]);
        Assert.Equal(g.SidePolylines[1][^1], g.SideSegments[1][1]);
    }

    [SkippableFact]
    public void ArchS1_HandRailCensus_4Of4_Decoded_StreamContainer()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(4, total);
        Assert.Equal(4, ok);
        Assert.Equal(0, fail);
        Assert.Equal(4, overlay.Handrails.Count);
        Assert.All(overlay.Handrails, r =>
        {
            Assert.Equal("TCH_HANDRAIL", r.DxfClass);
            Assert.Null(r.Space);
            Assert.Equal(4, r.Polylines.Count); // 2 侧边 + 2 首尾连线
            Assert.All(r.Polylines, pl => Assert.False(pl.Closed));
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(10, g.Version);
            Assert.Equal(3, g.PolyOwn);
            Assert.Equal(3, g.HandRailOwn);
            Assert.Equal(2, g.Style);
            Assert.Equal(0, g.PolyFlags);
            Assert.Equal(0, g.Alignment);
            Assert.Equal(60.0, g.Width);
            Assert.Equal(120.0, g.Field208);
            Assert.Equal(900.0, g.Field1f8);
            Assert.Equal(5, g.Vertices.Count);
            AssertSidesAreOpenPolylines(g);
        });
        // flags +0x210：1=仅 2D、3=2D+3D；标本 1×1 + 3×3。
        Assert.Equal(1, geoms.Count(g => g.Flags == 1));
        Assert.Equal(3, geoms.Count(g => g.Flags == 3));

        TchHandRailGeom sample = geoms[0];
        Assert.Equal(67504.28250518764, sample.Vertices[0].X, 6);
        Assert.Equal(170711.15673008517, sample.Vertices[0].Y, 6);
        Assert.Equal(64.10384615384615, sample.Vertices[0].Z, 6);
        Assert.Equal(170741.15673008517, sample.Vertices[4].Y, 6);
        Assert.Equal(68724.28250518764, sample.Vertices[4].X, 6);
        // alignment 0、w=60：两侧 ±30（偏离基线）。
        Assert.Equal(67504.2825051876, sample.PathPolylines[0][0].X, 6);
        Assert.Equal(170711.1567300852, sample.PathPolylines[0][0].Y, 6);
        Assert.Equal(67534.2825051876, sample.SidePolylines[0][0].X, 6);
        Assert.Equal(67474.2825051876, sample.SidePolylines[1][0].X, 6);
        Assert.Equal(68724.2825051876, sample.SidePolylines[0][4].X, 6);
        Assert.Equal(170771.1567300852, sample.SidePolylines[0][4].Y, 6);
        Assert.Equal(68724.2825051876, sample.SidePolylines[1][4].X, 6);
        Assert.Equal(170711.1567300852, sample.SidePolylines[1][4].Y, 6);
    }

    [SkippableFact]
    public void ArchS3_HandRailCensus_26Of26_Decoded_LegacyContainer()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(26, total);
        Assert.Equal(26, ok);
        Assert.Equal(0, fail);
        Assert.Equal(26, overlay.Handrails.Count);
        Assert.All(overlay.Handrails, r =>
        {
            Assert.Equal("TCH_HANDRAIL", r.DxfClass);
            Assert.Null(r.Space);
            Assert.Equal(4, r.Polylines.Count);
            Assert.All(r.Polylines, pl => Assert.False(pl.Closed));
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(5, g.Version);
            Assert.Equal(2, g.PolyOwn);
            Assert.Equal(2, g.HandRailOwn);
            Assert.Equal(2, g.Style);
            Assert.Equal(0, g.PolyFlags);
            Assert.Equal(0, g.Alignment);
            Assert.Equal(50.0, g.Width);
            Assert.Equal(120.0, g.Field208);
            Assert.Equal(900.0, g.Field1f8);
            Assert.All(g.Vertices, v => Assert.Equal(0.0, v.Bulge));
            Assert.All(g.PathPolylines, pl => Assert.Equal(g.Vertices.Count, pl.Count));
            AssertSidesAreOpenPolylines(g);
        });
        Assert.Equal(24, geoms.Count(g => g.Vertices.Count == 5));
        Assert.Equal(2, geoms.Count(g => g.Vertices.Count == 6));
        Assert.Equal(8, geoms.Count(g => g.Flags == 1));
        Assert.Equal(18, geoms.Count(g => g.Flags == 3));

        TchHandRailGeom sample = geoms[0];
        Assert.Equal(5, sample.Vertices.Count);
        Assert.Equal(17549.9658398959, sample.Vertices[0].X, 6);
        Assert.Equal(997339.6865133368, sample.Vertices[0].Y, 6);
        Assert.Equal(60.57692307692308, sample.Vertices[0].Z, 6);
        Assert.Equal(18799.965839895667, sample.Vertices[4].X, 6);
        Assert.Equal(997784.6865133371, sample.Vertices[4].Y, 6);
        // alignment 0、w=50：两侧 ±25（miter 拐点）。
        Assert.Equal(17574.9658398959, sample.SidePolylines[0][0].X, 6);
        Assert.Equal(997339.6865133368, sample.SidePolylines[0][0].Y, 6);
        Assert.Equal(17574.9658398959, sample.SidePolylines[0][1].X, 6);
        Assert.Equal(994849.686513381, sample.SidePolylines[0][1].Y, 6);
        Assert.Equal(17324.9658398959, sample.SidePolylines[0][2].X, 6);
        Assert.Equal(994849.686513381, sample.SidePolylines[0][2].Y, 6);
        Assert.Equal(17324.9658398959, sample.SidePolylines[0][3].X, 6);
        Assert.Equal(997809.686513347, sample.SidePolylines[0][3].Y, 6);
        Assert.Equal(18799.9658398959, sample.SidePolylines[0][4].X, 6);
        Assert.Equal(997809.6865133371, sample.SidePolylines[0][4].Y, 6);
        Assert.Equal(17524.9658398959, sample.SidePolylines[1][0].X, 6);
        Assert.Equal(18799.9658398959, sample.SidePolylines[1][4].X, 6);
        Assert.Equal(997759.6865133371, sample.SidePolylines[1][4].Y, 6);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoHandRailPayloadOrOverlayRecords()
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
                string.Equals(p.DxfClassName, "TCH_HANDRAIL", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_HANDRAIL payloads={payloads}");
            Assert.True(overlay.Handrails.Count == 0, $"{label}: TCH_HANDRAIL overlay records={overlay.Handrails.Count}");
        }
    }
}
