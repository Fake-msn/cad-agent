using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_SPACE 标本断言（Batch 17 分母）：2 有样标本 138/138 实例解出
/// （arch-s1 10、arch-s3 128；arch-s2/elec-tdbe-01/02 0），房间边界进入 overlay.Spaces。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchSpaceSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchSpaceGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchSpaceGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_SPACE", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchSpaceGeom? g = TchSpaceDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ArchS1_SpaceCensus_10Of10_Decoded_StreamContainer()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(10, total);
        Assert.Equal(10, ok);
        Assert.Equal(0, fail);
        Assert.Equal(10, overlay.Spaces.Count);
        Assert.All(overlay.Spaces, s => Assert.Equal("TCH_SPACE", s.DxfClass));
        Assert.All(overlay.Spaces, s => Assert.Null(s.Space));
        Assert.Equal(20, overlay.Texts.Count(t => t.DxfClass == "TCH_SPACE_TEXT"));
        Assert.All(overlay.Texts.Where(t => t.DxfClass == "TCH_SPACE_TEXT"), t => Assert.Null(t.Space));
        Assert.All(geoms, g =>
        {
            Assert.Equal(1, g.Outer.Flags);
            Assert.True(g.Outer.Closed);
            Assert.Empty(g.Holes);
            Assert.Equal(1.0, g.AreaRatio);
            Assert.Equal(5.0, g.TextHeight);
            Assert.Equal(0, g.AreaType);
            Assert.Equal("SOLID", g.Str360);
            Assert.Equal("ROOM", g.Str410);
            Assert.Equal("", g.Str420);
            Assert.Equal(21, g.DisplayFlags);
            Assert.Equal(50.0, g.Scale);
            Assert.Equal(1, g.DisplayMode);
            Assert.Equal(1, g.DisplayFlag);
            Assert.True(g.IsMask);
            Assert.False(g.HalfArea);
            Assert.False(g.HasHatch);
            Assert.Equal(3.5, g.AreaTextHeight);
            Assert.Equal(120.0, g.FloorThickness);
            Assert.Equal(3000.0, g.ClearHeight);
            Assert.Equal(0.0, g.Rotation);
            Assert.Equal(0xC0000000u, g.HatchTrueColor);
            Assert.Equal(0.0, g.StuccoThickness);
            Assert.Equal(2, g.Texts.Count);
            Assert.Equal(TchSpaceTextKind.Name, g.Texts[0].Kind);
            Assert.Equal(TchSpaceTextKind.Area, g.Texts[1].Kind);
            Assert.All(g.Outer.Outline, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });
        Assert.Equal(3, geoms.Count(g => g.Outer.Vertices.Count == 4));
        Assert.Equal(3, geoms.Count(g => g.Outer.Vertices.Count == 6));
        Assert.Equal(1, geoms.Count(g => g.Outer.Vertices.Count == 47));
        Assert.Equal(2, geoms.Count(g => g.Outer.Vertices.Any(v => v.Bulge != 0.0)));
        Assert.All(geoms, g => Assert.True(g.Outer.Outline.Count >= g.Outer.Vertices.Count));

        TchSpaceGeom s51B = geoms.Single(g => g.Str170 == "1044"
            && Math.Abs(g.LocationY - 170848.1770668134) < 1e-3);
        Assert.Equal(164, s51B.Kind);
        Assert.Equal(106425.13304958121, s51B.LocationX, 3);
        Assert.Equal(170848.1770668134, s51B.LocationY, 3);
        Assert.Equal(0.0, s51B.LocationZ);
        Assert.Equal("面积", s51B.Str178);
        Assert.Equal(21, s51B.DisplayFlags);
        Assert.Equal(5.749999999993409, s51B.GrossArea, 6);
        Assert.Equal("5.75", s51B.AreaText);
        Assert.Equal(175.0, s51B.Texts[1].Height, 6);
        Assert.Equal(170723.1770668134, s51B.Texts[1].Y, 3);
        Assert.Equal(6, s51B.Outer.Vertices.Count);
        Assert.Equal(6, s51B.Outer.Outline.Count);
        Assert.Equal(107073.86, s51B.Outer.Outline[0].X, 2);
        Assert.Equal(171507.94, s51B.Outer.Outline[0].Y, 2);

        TchGeomRecord rec = overlay.Spaces.Single(c => c.Handle.Equals("51B", StringComparison.OrdinalIgnoreCase));
        TchGeomPolyline poly = Assert.Single(rec.Polylines);
        Assert.True(poly.Closed);
        Assert.Equal(6, poly.Points.Count);
        Assert.Equal(107073.86, poly.Points[0].X, 2);
        TchTextRecord t51Name = overlay.Texts.Single(t => t.Handle == "51B#T1");
        Assert.Equal("TCH_SPACE_TEXT", t51Name.DxfClass);
        Assert.Equal("面积", t51Name.Text);
        Assert.Equal(250.0, t51Name.Height, 6);
        TchTextRecord t51Area = overlay.Texts.Single(t => t.Handle == "51B#T2");
        Assert.Equal("5.75", t51Area.Text);
        Assert.Equal(175.0, t51Area.Height, 6);
    }

    [SkippableFact]
    public void ArchS3_SpaceCensus_128Of128_Decoded_LegacyContainer()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(128, total);
        Assert.Equal(128, ok);
        Assert.Equal(0, fail);
        Assert.Equal(128, overlay.Spaces.Count);
        Assert.All(overlay.Spaces, s => Assert.Equal("TCH_SPACE", s.DxfClass));
        Assert.Equal(114, overlay.Spaces.Count(s => s.Space is null));
        Assert.Equal(14, overlay.Spaces.Count(s => s.Space is not null && s.Space.StartsWith("block:", StringComparison.Ordinal)));
        Assert.Equal(256, overlay.Texts.Count(t => t.DxfClass == "TCH_SPACE_TEXT"));
        Assert.All(geoms, g =>
        {
            Assert.Equal(1, g.Outer.Flags);
            Assert.True(g.Outer.Closed);
            Assert.Empty(g.Holes);
            Assert.Equal(1.0, g.AreaRatio);
            Assert.Equal(3.5, g.TextHeight);
            Assert.Equal(0, g.AreaType);
            Assert.Equal("SOLID", g.Str360);
            Assert.Equal("ROOM", g.Str410);
            Assert.Equal("", g.Str420);
            Assert.True(g.Scale > 0 && double.IsFinite(g.Scale));
            Assert.Equal(1, g.DisplayMode);
            Assert.Equal(1, g.DisplayFlag);
            Assert.False(g.HasHatch);
            Assert.Equal(2.4499999999999997, g.AreaTextHeight, 6);
            Assert.Equal(120.0, g.FloorThickness);
            Assert.Equal(3000.0, g.ClearHeight);
            Assert.Equal(0.0, g.Rotation);
            Assert.Equal(0xC0000000u, g.HatchTrueColor);
            Assert.Equal(2, g.Texts.Count);
            Assert.Equal(g.TextHeight * g.Scale, g.Texts[0].Height, 6);
            Assert.Equal(g.AreaTextHeight * g.Scale, g.Texts[1].Height, 6);
            Assert.All(g.Outer.Outline, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });
        Assert.Equal(3, geoms.Count(g => g.Outer.Vertices.Count == 3));
        Assert.Equal(96, geoms.Count(g => g.Outer.Vertices.Count == 4));
        Assert.Equal(22, geoms.Count(g => g.Outer.Vertices.Count == 6));
        Assert.Equal(9, geoms.Count(g => g.Outer.Vertices.Any(v => v.Bulge != 0.0)));
        Assert.All(geoms, g => Assert.True(g.Outer.Outline.Count >= g.Outer.Vertices.Count));

        TchSpaceGeom s17C0 = geoms.Single(g => g.Str170 == "1019"
            && Math.Abs(g.LocationY - (-290773.8249673182)) < 1e-3);
        Assert.Equal(32882, s17C0.Kind);
        Assert.Equal(12603.300590930507, s17C0.LocationX, 3);
        Assert.Equal(-290773.8249673182, s17C0.LocationY, 3);
        Assert.Equal(0.0, s17C0.LocationZ);
        Assert.Equal("房间", s17C0.Str178);
        Assert.Equal(0, s17C0.DisplayFlags);
        Assert.Equal(143.67695917936993, s17C0.GrossArea, 6);
        Assert.Equal("143.68", s17C0.AreaText);
        Assert.Equal(-290528.8249673182, s17C0.Texts[0].Y, 3);
        Assert.Equal(-290948.8249673182, s17C0.Texts[1].Y, 3);
        Assert.Equal(6, s17C0.Outer.Vertices.Count);
        Assert.Equal(6, s17C0.Outer.Outline.Count);
        Assert.Equal(17599.69, s17C0.Outer.Outline[0].X, 2);
        Assert.Equal(-284700.31, s17C0.Outer.Outline[0].Y, 2);

        TchGeomRecord rec = overlay.Spaces.Single(c => c.Handle.Equals("17C0", StringComparison.OrdinalIgnoreCase));
        Assert.Null(rec.Space);
        TchGeomPolyline poly = Assert.Single(rec.Polylines);
        Assert.True(poly.Closed);
        Assert.Equal(6, poly.Points.Count);
        TchTextRecord t17Name = overlay.Texts.Single(t => t.Handle == "17C0#T1");
        Assert.Equal("房间", t17Name.Text);
        TchTextRecord t17Area = overlay.Texts.Single(t => t.Handle == "17C0#T2");
        Assert.Equal("143.68", t17Area.Text);

        TchSpaceGeom sBulge = geoms.Single(g => g.Str170 == "1038"
            && Math.Abs(g.LocationY - 107734.61) < 0.01);
        Assert.True(sBulge.Outer.Outline.Count > sBulge.Outer.Vertices.Count);

        TchSpaceGeom sBlock = geoms.Single(g => g.Str170 == "1070"
            && Math.Abs(g.LocationX - 80209.29) < 0.01);
        Assert.Equal(0x10, sBlock.DisplayFlags);
        Assert.Equal(1.0, sBlock.AreaRatio);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoSpacePayloadOrOverlayRecords()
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
                string.Equals(p.DxfClassName, "TCH_SPACE", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_SPACE payloads={payloads}");
            Assert.True(overlay.Spaces.Count == 0, $"{label}: TCH_SPACE overlay records={overlay.Spaces.Count}");
        }
    }
}
