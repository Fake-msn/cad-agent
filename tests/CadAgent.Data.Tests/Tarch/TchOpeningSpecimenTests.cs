using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_OPENING 标本断言（Batch 14 分母）：3 有样标本 348/348 实例解出
/// （arch-s1 63、arch-s3 265、elec-tdbe-01 20；arch-s2/elec-tdbe-02 0），
/// 平面轮廓矩形进入 overlay.Openings（不混入 Walls）。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchOpeningSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchOpeningGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchOpeningGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_OPENING", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchOpeningGeom? g = TchOpeningDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ArchS1_OpeningCensus_63Of63_Decoded_WithSampleAndKinds()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(63, total);
        Assert.Equal(63, ok);
        Assert.Equal(0, fail);
        Assert.Equal(63, overlay.Openings.Count);
        Assert.All(overlay.Openings, o => Assert.Equal("TCH_OPENING", o.DxfClass));
        Assert.All(overlay.Openings, o => Assert.Null(o.Space));
        Assert.Equal(41, geoms.Count(g => g.Kind == 0));
        Assert.Equal(14, geoms.Count(g => g.Kind == 1));
        Assert.Equal(8, geoms.Count(g => g.Kind == 2));

        TchOpeningGeom s = geoms.Single(g => g.Label == "C2705" && Math.Abs(g.InsertY - 290057.940238) < 1e-3);
        Assert.Equal(100973.857435, s.InsertX, 2);
        Assert.Equal(290057.940238, s.InsertY, 2);
        Assert.Equal(900.0, s.InsertZ, 2);
        Assert.Equal(2700.0, s.Width, 3);
        Assert.Equal(100.0, s.Thickness, 3);
        Assert.Equal(1500.0, s.Height, 3);
        Assert.Equal(0.0, s.RotationRad, 6);
        Assert.Equal(3, s.Quadrant);
        Assert.Equal(1, s.Kind);
        Assert.Equal("C2705", s.Label);
        Assert.Equal(100973.857, s.LabelX, 2);
        Assert.Equal(290247.88779, s.LabelY, 2);
        Assert.Equal(0.0, s.LabelZ, 2);
        Assert.Equal(0, s.Flag1D8);
        Assert.Equal(3.5, s.D258, 6);
        Assert.Equal(100.0, s.D210, 6);
        Assert.Equal(4, s.Outline.Count);
        Assert.Equal(102323.857435, s.Outline[0].X, 2);
        Assert.Equal(290007.940238, s.Outline[0].Y, 2);
        Assert.Equal(102323.857435, s.Outline[1].X, 2);
        Assert.Equal(290107.940238, s.Outline[1].Y, 2);
        Assert.Equal(99623.857435, s.Outline[2].X, 2);
        Assert.Equal(290107.940238, s.Outline[2].Y, 2);
        Assert.Equal(99623.857435, s.Outline[3].X, 2);
        Assert.Equal(290007.940238, s.Outline[3].Y, 2);

        TchGeomRecord rec = overlay.Openings.Single(o => o.Handle.Equals("286", StringComparison.OrdinalIgnoreCase));
        TchGeomPolyline poly = Assert.Single(rec.Polylines);
        Assert.True(poly.Closed);
        Assert.Equal(4, poly.Points.Count);
        Assert.Equal(102323.857435, poly.Points[0].X, 2);
        Assert.Equal(290007.940238, poly.Points[0].Y, 2);
    }

    [SkippableFact]
    public void ArchS3_OpeningCensus_265Of265_Decoded_WithSampleAndSpaces()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(265, total);
        Assert.Equal(265, ok);
        Assert.Equal(0, fail);
        Assert.Equal(265, overlay.Openings.Count);
        Assert.Equal(261, overlay.Openings.Count(o => o.Space is null));
        Assert.Equal(4, overlay.Openings.Count(o => o.Space is not null && o.Space.StartsWith("block:", StringComparison.Ordinal)));
        Assert.Equal(221, geoms.Count(g => g.Kind == 0));
        Assert.Equal(38, geoms.Count(g => g.Kind == 1));
        Assert.Equal(6, geoms.Count(g => g.Kind == 2));

        TchOpeningGeom s = geoms.Single(g => g.Label == "FM甲1523" && Math.Abs(g.InsertY - 38249.686513) < 1e-3);
        Assert.Equal(79299.692674, s.InsertX, 2);
        Assert.Equal(38249.686513, s.InsertY, 2);
        Assert.Equal(0.0, s.InsertZ, 2);
        Assert.Equal(1500.0, s.Width, 3);
        Assert.Equal(100.0, s.Thickness, 3);
        Assert.Equal(2300.0, s.Height, 3);
        Assert.Equal(4.71238898038469, s.RotationRad, 6);
        Assert.Equal(0, s.Quadrant);
        Assert.Equal(0, s.Kind);
        Assert.Equal("FM甲1523", s.Label);
        Assert.Equal(78761.591891, s.LabelX, 2);
        Assert.Equal(38249.686513, s.LabelY, 2);
        Assert.Equal(0.0, s.LabelZ, 2);
        Assert.Equal(0, s.Flag1D8);
        Assert.Equal(4, s.Outline.Count);
        Assert.Equal(79249.692674, s.Outline[0].X, 2);
        Assert.Equal(37499.686513, s.Outline[0].Y, 2);
        Assert.Equal(79349.692674, s.Outline[1].X, 2);
        Assert.Equal(37499.686513, s.Outline[1].Y, 2);
        Assert.Equal(79349.692674, s.Outline[2].X, 2);
        Assert.Equal(38999.686513, s.Outline[2].Y, 2);
        Assert.Equal(79249.692674, s.Outline[3].X, 2);
        Assert.Equal(38999.686513, s.Outline[3].Y, 2);

        TchGeomRecord rec = overlay.Openings.Single(o => o.Handle.Equals("285", StringComparison.OrdinalIgnoreCase));
        Assert.True(Assert.Single(rec.Polylines).Closed);
    }

    [SkippableFact]
    public void ElecTdbe01_OpeningCensus_20Of20_Decoded_WithSampleAllModelSpace()
    {
        string? path = TarchSpecimens.ElecTdbe01();
        Skip.If(path is null, "elec-tdbe-01 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(20, total);
        Assert.Equal(20, ok);
        Assert.Equal(0, fail);
        Assert.Equal(20, overlay.Openings.Count);
        Assert.All(overlay.Openings, o => Assert.Null(o.Space));
        Assert.Equal(11, geoms.Count(g => g.Kind == 0));
        Assert.Equal(9, geoms.Count(g => g.Kind == 1));

        TchOpeningGeom s = geoms.Single(g => Math.Abs(g.InsertX - (-145370.127729)) < 1e-3
            && Math.Abs(g.InsertY - 252968.546421) < 1e-3);
        Assert.Equal(-145370.127729, s.InsertX, 2);
        Assert.Equal(252968.546421, s.InsertY, 2);
        Assert.Equal(0.0, s.InsertZ, 2);
        Assert.Equal(1200.0, s.Width, 3);
        Assert.Equal(100.0, s.Thickness, 3);
        Assert.Equal(2100.0, s.Height, 3);
        Assert.Equal(4.712388980438293, s.RotationRad, 6);
        Assert.Equal(3, s.Quadrant);
        Assert.Equal(0, s.Kind);
        Assert.Equal("", s.Label);
        Assert.Equal(0, s.Flag1D8);
        Assert.Equal(4, s.Outline.Count);
        Assert.Equal(-145420.127729, s.Outline[0].X, 2);
        Assert.Equal(252368.546421, s.Outline[0].Y, 2);
        Assert.Equal(-145320.127729, s.Outline[1].X, 2);
        Assert.Equal(252368.546421, s.Outline[1].Y, 2);
        Assert.Equal(-145320.127729, s.Outline[2].X, 2);
        Assert.Equal(253568.546421, s.Outline[2].Y, 2);
        Assert.Equal(-145420.127729, s.Outline[3].X, 2);
        Assert.Equal(253568.546421, s.Outline[3].Y, 2);

        TchGeomRecord rec = overlay.Openings.Single(o => o.Handle.Equals("101B6BF", StringComparison.OrdinalIgnoreCase));
        TchGeomPolyline poly = Assert.Single(rec.Polylines);
        Assert.True(poly.Closed);
        Assert.Equal(4, poly.Points.Count);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoOpeningPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ArchS2(), "arch-s2"),
            (TarchSpecimens.ElecTdbe02(), "elec-tdbe-02"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
        {
            using var reader = new DwgReader(path!);
            var doc = reader.Read();
            int payloads = reader.TchPayloads.Items.Count(p =>
                string.Equals(p.DxfClassName, "TCH_OPENING", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_OPENING payloads={payloads}");
            Assert.True(overlay.Openings.Count == 0, $"{label}: TCH_OPENING overlay openings={overlay.Openings.Count}");
        }
    }
}
