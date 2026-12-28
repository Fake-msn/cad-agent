using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_COLUMN 标本断言（Batch 15 分母）：3 有样标本 278/278 实例解出
/// （arch-s1 46、arch-s3 214、elec-tdbe-01 18；arch-s2/elec-tdbe-02 0），
/// 截面轮廓进入 overlay.Columns（不混入 Walls/Openings）。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchColumnSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchColumnGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchColumnGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_COLUMN", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchColumnGeom? g = TchColumnDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ArchS1_ColumnCensus_46Of46_Decoded_StreamContainer()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(46, total);
        Assert.Equal(46, ok);
        Assert.Equal(0, fail);
        Assert.Equal(46, overlay.Columns.Count);
        Assert.All(overlay.Columns, c => Assert.Equal("TCH_COLUMN", c.DxfClass));
        Assert.All(overlay.Columns, c => Assert.Null(c.Space));
        Assert.All(geoms, g =>
        {
            Assert.Equal(1, g.Shape);
            Assert.Equal(60, g.Material);
            Assert.Equal(3000.0, g.Elevation);
            Assert.Equal(0, g.Flag);
            Assert.Equal(80.0, g.InsulateThickness);
            Assert.Equal(1, g.OutlineFlags);
            Assert.True(g.Closed);
            Assert.Equal(4, g.Vertices.Count);
            Assert.Equal(4, g.Outline.Count);
            Assert.All(g.Vertices, v => Assert.Equal(0.0, v.Bulge));
            Assert.All(g.Outline, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });
        Assert.Equal(8, geoms.Count(g => g.Thickness != 0.0));
        Assert.All(geoms, g => Assert.True(double.IsFinite(g.Thickness)));

        TchColumnGeom s = geoms.Single(g => Math.Abs(g.InsertX - (-42781.688241654076)) < 1e-6
            && Math.Abs(g.InsertY - 71657.94023772454) < 1e-6);
        Assert.Equal(-42781.688241654076, s.InsertX, 6);
        Assert.Equal(71657.94023772454, s.InsertY, 6);
        Assert.Equal(0.0, s.InsertZ, 6);
        Assert.Equal(84.91597036752302, s.Thickness, 6);
        Assert.Equal(80.0, s.InsulateThickness, 6);
        Assert.Equal(4, s.Outline.Count);
        Assert.Equal(-43131.68824165291, s.Outline[0].X, 3);
        Assert.Equal(71307.94023772373, s.Outline[0].Y, 3);
        Assert.Equal(-42431.68824165374, s.Outline[1].X, 3);
        Assert.Equal(71307.94023772312, s.Outline[1].Y, 3);
        Assert.Equal(-42431.68824165524, s.Outline[2].X, 3);
        Assert.Equal(72007.94023772678, s.Outline[2].Y, 3);
        Assert.Equal(-43131.688241654454, s.Outline[3].X, 3);
        Assert.Equal(72007.9402377246, s.Outline[3].Y, 3);

        TchGeomRecord rec = overlay.Columns.Single(c => c.Handle.Equals("1169", StringComparison.OrdinalIgnoreCase));
        TchGeomPolyline poly = Assert.Single(rec.Polylines);
        Assert.True(poly.Closed);
        Assert.Equal(4, poly.Points.Count);
        Assert.Equal(-43131.68824165291, poly.Points[0].X, 3);
        Assert.Equal(71307.94023772373, poly.Points[0].Y, 3);
    }

    [SkippableFact]
    public void ArchS3_ColumnCensus_214Of214_Decoded_LegacyWithBlockMembers()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(214, total);
        Assert.Equal(214, ok);
        Assert.Equal(0, fail);
        Assert.Equal(214, overlay.Columns.Count);
        Assert.Equal(9, overlay.Columns.Count(c => c.Space is null));
        Assert.Equal(205, overlay.Columns.Count(c => c.Space is not null && c.Space.StartsWith("block:", StringComparison.Ordinal)));
        Assert.All(geoms, g =>
        {
            Assert.Equal(0, g.Shape);
            Assert.Equal(60, g.Material);
            Assert.Equal(3000.0, g.Elevation);
            Assert.Equal(0, g.Flag);
            Assert.Equal(80.0, g.InsulateThickness);
            Assert.True(g.Closed);
            Assert.Equal(4, g.Vertices.Count);
        });

        TchColumnGeom s = geoms.Single(g => Math.Abs(g.InsertX - 40550.031563720804) < 1e-6
            && Math.Abs(g.InsertY - 349199.68316276855) < 1e-6
            && Math.Abs(g.Outline[0].X - 40799.91860063781) < 1e-6);
        Assert.Equal(40550.031563720804, s.InsertX, 6);
        Assert.Equal(349199.68316276855, s.InsertY, 6);
        Assert.Equal(40799.91860063781, s.Outline[0].X, 3);
        Assert.Equal(349049.68316276855, s.Outline[0].Y, 3);
        Assert.Equal(40799.91860063781, s.Outline[1].X, 3);
        Assert.Equal(349349.68316276855, s.Outline[1].Y, 3);
        Assert.Equal(40300.1445268038, s.Outline[2].X, 3);
        Assert.Equal(349349.68316276855, s.Outline[2].Y, 3);
        Assert.Equal(40300.1445268038, s.Outline[3].X, 3);
        Assert.Equal(349049.68316276855, s.Outline[3].Y, 3);

        TchGeomRecord rec = overlay.Columns.Single(c => c.Handle.Equals("160D", StringComparison.OrdinalIgnoreCase));
        Assert.Null(rec.Space);
        Assert.True(Assert.Single(rec.Polylines).Closed);
    }

    [SkippableFact]
    public void ElecTdbe01_ColumnCensus_18Of18_Decoded_LegacyPolygonShapes()
    {
        string? path = TarchSpecimens.ElecTdbe01();
        Skip.If(path is null, "elec-tdbe-01 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(18, total);
        Assert.Equal(18, ok);
        Assert.Equal(0, fail);
        Assert.Equal(18, overlay.Columns.Count);
        Assert.All(overlay.Columns, c => Assert.Null(c.Space));
        Assert.Equal(3, geoms.Count(g => g.Vertices.Count == 10));
        Assert.Equal(9, geoms.Count(g => g.Vertices.Count == 6));
        Assert.Equal(6, geoms.Count(g => g.Vertices.Count == 8));
        Assert.All(geoms, g =>
        {
            Assert.Equal(0, g.Shape);
            Assert.Equal(60, g.Material);
            Assert.Equal(3000.0, g.Elevation);
            Assert.Equal(0, g.Flag);
            Assert.Equal(80.08, g.InsulateThickness, 6);
            Assert.True(g.Closed);
            Assert.All(g.Vertices, v => Assert.Equal(0.0, v.Bulge));
        });

        TchColumnGeom s = geoms.Single(g => Math.Abs(g.InsertX - (-107148.76136259665)) < 1e-6);
        Assert.Equal(-107148.76136259665, s.InsertX, 6);
        Assert.Equal(232120.6515489703, s.InsertY, 6);
        Assert.Equal(8, s.Outline.Count);
        Assert.Equal(-107248.76136259665, s.Outline[0].X, 3);
        Assert.Equal(231795.65154897, s.Outline[0].Y, 3);
        Assert.Equal(-107348.76136259665, s.Outline[1].X, 3);
        Assert.Equal(231795.65154897, s.Outline[1].Y, 3);
        Assert.Equal(-107348.76136259665, s.Outline[2].X, 3);
        Assert.Equal(231395.65154897116, s.Outline[2].Y, 3);
        Assert.Equal(-106948.76136259665, s.Outline[3].X, 3);
        Assert.Equal(231395.65154897116, s.Outline[3].Y, 3);
        Assert.Equal(-106948.76136259665, s.Outline[4].X, 3);
        Assert.Equal(231795.65154897, s.Outline[4].Y, 3);
        Assert.Equal(-107048.76136259688, s.Outline[5].X, 3);
        Assert.Equal(231795.65154897, s.Outline[5].Y, 3);
        Assert.Equal(-107048.76136259688, s.Outline[6].X, 3);
        Assert.Equal(233495.65154897, s.Outline[6].Y, 3);
        Assert.Equal(-107248.76136259665, s.Outline[7].X, 3);
        Assert.Equal(233495.65154897, s.Outline[7].Y, 3);

        TchGeomRecord rec = overlay.Columns.Single(c => c.Handle.Equals("101B9F2", StringComparison.OrdinalIgnoreCase));
        TchGeomPolyline poly = Assert.Single(rec.Polylines);
        Assert.True(poly.Closed);
        Assert.Equal(8, poly.Points.Count);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoColumnPayloadOrOverlayRecords()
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
                string.Equals(p.DxfClassName, "TCH_COLUMN", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_COLUMN payloads={payloads}");
            Assert.True(overlay.Columns.Count == 0, $"{label}: TCH_COLUMN overlay columns={overlay.Columns.Count}");
        }
    }
}
