using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_RUPTURE 标本断言（Batch 20 分母）：2 有样标本 74/74 实例解出
/// （arch-s1 62、arch-s3 12；arch-s2/elec-tdbe-01/02 0），折断分段折线进入 overlay.Ruptures。
/// </summary>
public class TchRuptureSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchRuptureGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchRuptureGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_RUPTURE", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchRuptureGeom? g = TchRuptureDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ArchS1_RuptureCensus_62Of62_Decoded_StreamContainer()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(62, total);
        Assert.Equal(62, ok);
        Assert.Equal(0, fail);
        Assert.Equal(62, overlay.Ruptures.Count);
        Assert.All(overlay.Ruptures, r => Assert.Equal("TCH_RUPTURE", r.DxfClass));
        Assert.All(overlay.Ruptures, r => Assert.Null(r.Space));
        Assert.All(overlay.Ruptures, r =>
        {
            TchGeomPolyline poly = Assert.Single(r.Polylines);
            Assert.False(poly.Closed);
            Assert.Equal(6, poly.Points.Count);
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(10, g.Version);
            Assert.Equal(2, g.OwnVersion);
            Assert.Equal(50.0, g.Scale);
            Assert.Equal(1, g.RuptureNum);
            IReadOnlyList<(double X, double Y)> seg = Assert.Single(g.Segments);
            Assert.Equal(6, seg.Count);
            Assert.True(g.StartX != g.EndX || g.StartY != g.EndY);
            Assert.All(seg, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });

        TchRuptureGeom sample = geoms[0];
        // 1106 为 arch-s1 首条（按 Reader 枚举顺序）
        Assert.Equal(131323.16975539946, sample.StartX, 6);
        Assert.Equal(19988.66774559277, sample.StartY, 6);
        Assert.Equal(144584.8098735494, sample.EndX, 6);
        Assert.Equal(19988.667745592786, sample.EndY, 6);
        IReadOnlyList<(double X, double Y)> s0 = sample.Segments[0];
        Assert.Equal(137897.73981447442, s0[1].X, 6);
        Assert.Equal(137935.95668907237, s0[2].X, 6);
        Assert.Equal(20093.66774559278, s0[2].Y, 6);
        Assert.Equal(137972.98535502114, s0[3].X, 6);
        Assert.Equal(19883.66774559278, s0[3].Y, 6);
        Assert.Equal(138010.23981447442, s0[4].X, 6);

        TchGeomRecord rec = overlay.Ruptures.Single(r => r.Handle.Equals("1106", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("TCH_RUPTURE", rec.DxfClass);
        Assert.False(rec.Hatch);
        TchGeomPolyline poly1106 = Assert.Single(rec.Polylines);
        Assert.False(poly1106.Closed);
        Assert.Equal(6, poly1106.Points.Count);
        Assert.Equal(131323.16975539946, poly1106.Points[0].X, 6);
        Assert.Equal(19988.66774559277, poly1106.Points[0].Y, 6);
        Assert.Equal(137935.95668907237, poly1106.Points[2].X, 6);
        Assert.Equal(20093.66774559278, poly1106.Points[2].Y, 6);
    }

    [SkippableFact]
    public void ArchS3_RuptureCensus_12Of12_Decoded_LegacyContainer()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(12, total);
        Assert.Equal(12, ok);
        Assert.Equal(0, fail);
        Assert.Equal(12, overlay.Ruptures.Count);
        Assert.All(overlay.Ruptures, r => Assert.Equal("TCH_RUPTURE", r.DxfClass));
        Assert.Equal(10, overlay.Ruptures.Count(r => r.Space is null));
        Assert.Equal(2, overlay.Ruptures.Count(r => r.Space is not null && r.Space.StartsWith("block:", StringComparison.Ordinal)));
        Assert.All(overlay.Ruptures, r =>
        {
            TchGeomPolyline poly = Assert.Single(r.Polylines);
            Assert.False(poly.Closed);
            Assert.Equal(6, poly.Points.Count);
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(5, g.Version);
            Assert.Equal(1, g.OwnVersion);
            Assert.True(g.Scale > 0 && double.IsFinite(g.Scale));
            Assert.Contains(g.Scale, new[] { 100.0, 150.0, 200.0 });
            Assert.Equal(1, g.RuptureNum);
            IReadOnlyList<(double X, double Y)> seg = Assert.Single(g.Segments);
            Assert.Equal(6, seg.Count);
            Assert.All(seg, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });

        TchRuptureGeom sample = geoms[0];
        Assert.Equal(399.69267447182324, sample.StartX, 6);
        Assert.Equal(356799.6865133373, sample.StartY, 6);
        Assert.Equal(7599.692674471834, sample.EndX, 6);
        Assert.Equal(357599.6865133373, sample.EndY, 6);
        IReadOnlyList<(double X, double Y)> s0 = sample.Segments[0];
        Assert.Equal((399.69267447182324, 356799.6865133373), s0[0]);
        Assert.Equal(7599.692674471834, s0[5].X, 3);
        Assert.Equal(357599.6865133373, s0[5].Y, 3);

        TchGeomRecord block = overlay.Ruptures.Single(r => r.Handle.Equals("148C", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(block.Space);
        Assert.StartsWith("block:", block.Space, StringComparison.Ordinal);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoRupturePayloadOrOverlayRecords()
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
                string.Equals(p.DxfClassName, "TCH_RUPTURE", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_RUPTURE payloads={payloads}");
            Assert.True(overlay.Ruptures.Count == 0, $"{label}: TCH_RUPTURE overlay records={overlay.Ruptures.Count}");
        }
    }
}
