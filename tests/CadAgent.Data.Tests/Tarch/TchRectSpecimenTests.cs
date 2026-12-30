using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_RECT 标本断言（Task 7 分母）：elec-tdbe-01 1/1（AC1018 legacy ver=6 内联、空 XDataMap），
/// 闭合矩形轮廓折线进入 overlay.Rects；其余 4 标本零分母。
/// </summary>
public class TchRectSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchRectGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchRectGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_RECT", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchRectGeom? g = TchRectDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ElecTdbe01_RectCensus_1Of1_Decoded_LegacyV6()
    {
        string? path = TarchSpecimens.ElecTdbe01();
        Skip.If(path is null, "elec-tdbe-01 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(1, total);
        Assert.Equal(1, ok);
        Assert.Equal(0, fail);
        TchGeomRecord rec = Assert.Single(overlay.Rects);
        Assert.Equal("101C934", rec.Handle);
        Assert.Equal("TCH_RECT", rec.DxfClass);
        Assert.Single(rec.Polylines);
        Assert.True(rec.Polylines[0].Closed);
        Assert.Equal(4, rec.Polylines[0].Points.Count);

        TchRectGeom g = Assert.Single(geoms);
        Assert.Equal(6, g.Version);
        Assert.Equal(100.0, g.ScaleD8);
        Assert.Equal(0.0, g.ScaleD10);
        Assert.Equal(1, g.TbfFlags);
        Assert.Equal(2, g.OwnerVersion);
        Assert.Equal(0, g.RectFlag);
        Assert.Equal(-167565.30168138383, g.CenterX, 9);
        Assert.Equal(230685.79456238757, g.CenterY, 9);
        Assert.Equal(0.0, g.CenterZ);
        Assert.Equal(0.0, g.RotationRad);
        Assert.Equal(18995.134623829596, g.Width, 9);
        Assert.Equal(54700.94060577953, g.Height, 9);
        Assert.Equal(0.0, g.Elevation);
        Assert.Equal((0.0, 0.0, 1.0), (g.NormalX, g.NormalY, g.NormalZ));
        Assert.Equal(0, g.BasePosition);
        Assert.Empty(g.Diagonals);
        Assert.Equal(4, g.Outline.Count);
        Assert.Equal(-177062.86899329865, g.Outline[0].X, 6);
        Assert.Equal(203335.3242594978, g.Outline[0].Y, 6);
        Assert.Equal(-158067.73436946905, g.Outline[1].X, 6);
        Assert.Equal(203335.3242594978, g.Outline[1].Y, 6);
        Assert.Equal(-158067.73436946905, g.Outline[2].X, 6);
        Assert.Equal(258036.26486527734, g.Outline[2].Y, 6);
        Assert.Equal(-177062.86899329862, g.Outline[3].X, 6);
        Assert.Equal(258036.26486527734, g.Outline[3].Y, 6);
        Assert.Equal(rec.Polylines[0].Points[0], g.Outline[0]);
        Assert.Equal(rec.Polylines[0].Points[3], g.Outline[3]);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoRectPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ArchS1(), "arch-s1"),
            (TarchSpecimens.ArchS2(), "arch-s2"),
            (TarchSpecimens.ArchS3(), "arch-s3"),
            (TarchSpecimens.ElecTdbe02(), "elec-tdbe-02"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
        {
            using var reader = new DwgReader(path!);
            var doc = reader.Read();
            int payloads = reader.TchPayloads.Items.Count(p =>
                string.Equals(p.DxfClassName, "TCH_RECT", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_RECT payloads={payloads}");
            Assert.True(overlay.Rects.Count == 0, $"{label}: TCH_RECT overlay records={overlay.Rects.Count}");
        }
    }
}
