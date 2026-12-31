using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_DOUBLELINEPIPE 标本断言（Task 4b 分母）：1 有样标本 arch-s3 2/2 实例解出（其余 4 标本 0），
/// 中心线 + ±Width/2 双线（3 条 2 点开放折线）进入 overlay.DoubleLinePipes；断管缺口未重建（披露）。
/// </summary>
public class TchDoubleLinePipeSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchDoubleLinePipeGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchDoubleLinePipeGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_DOUBLELINEPIPE", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchDoubleLinePipeGeom? g = TchDoubleLinePipeDecoder.Decode(p.ClassBytes, p.TextBytes, p.HandleBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ArchS3_DoubleLinePipeCensus_2Of2_Decoded_LegacyInline()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(2, total);
        Assert.Equal(2, ok);
        Assert.Equal(0, fail);
        Assert.Equal(2, overlay.DoubleLinePipes.Count);
        Assert.All(overlay.DoubleLinePipes, r =>
        {
            Assert.Equal("TCH_DOUBLELINEPIPE", r.DxfClass);
            Assert.Equal(3, r.Polylines.Count);
            Assert.All(r.Polylines, pl =>
            {
                Assert.False(pl.Closed);
                Assert.Equal(2, pl.Points.Count);
                Assert.All(pl.Points, pt => Assert.True(double.IsFinite(pt.X) && double.IsFinite(pt.Y)));
            });
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(5, g.Version);
            Assert.Equal(150.0, g.ScaleD8);
            Assert.Equal(0.0, g.ScaleD10);
            Assert.Equal(1, g.PrototypeVersion);
            Assert.Equal(0, g.SysType);
            Assert.Equal(0, g.ModelType);
            Assert.Equal(1, g.FlowDirection);
            Assert.Equal(0.0, g.Bulge);
            Assert.Equal("", g.SysLabel);
            Assert.Equal(0, g.Flag1b8);
            Assert.Equal(0, g.Flag1c8);
            Assert.Equal(1, g.List1Count);
            Assert.Equal(0, g.Field210);
            Assert.Equal(0, g.List2Count);
            Assert.Equal(3.0, g.Field268);
            Assert.False(g.DrawLabel);
            Assert.Equal(2, g.PipeVersion);
            Assert.Equal(30.0, g.Radius);
            Assert.Equal(0.0, g.Field2f8);
            Assert.Equal(300.0, g.DnDiameter);
            Assert.Equal(0.35, g.PipeWeight);
            Assert.Equal(4, g.DnDimType);
            Assert.Equal("DN", g.DnLabel);
            Assert.Equal(0.0, g.OldDimType);
            Assert.Equal("", g.DimText);
            Assert.Equal(2, g.DoubleLineVersion);
            Assert.Equal(300.0, g.Width);
            Assert.Equal(1.0, g.Rate);
            Assert.Equal(1, g.FlangeLinkType);
            Assert.Equal(440.0, g.FlangeDn);
            Assert.Equal(24.0, g.FlangeThick);
            Assert.Equal(0.0, g.Spare);
            Assert.Equal(2, g.Centerline.Count);
            Assert.Equal((g.StartX, g.StartY), g.Centerline[0]);
            Assert.Equal((g.EndX, g.EndY), g.Centerline[1]);
            // 侧线沿法向 ±Width/2（此处管沿 Y 轴，法向 ±X）。
            Assert.Equal(150.0, Math.Abs(g.SideLineA[0].X - g.StartX), 6);
            Assert.Equal(150.0, Math.Abs(g.SideLineB[0].X - g.StartX), 6);
            Assert.Equal(g.StartY, g.SideLineA[0].Y, 6);
            Assert.Equal(g.EndY, g.SideLineA[1].Y, 6);
            Assert.Equal(g.StartY, g.SideLineB[0].Y, 6);
            Assert.Equal(g.EndY, g.SideLineB[1].Y, 6);
        });

        // 样本 #1（handle 5D36）：Start(26199.69267447119,-292200.3134866627) →
        // End(26199.692674471193,-308526.97331205045)；标签点 (26799.69267447119,-300363.6433993566)。
        TchDoubleLinePipeGeom s1 = geoms[0];
        Assert.Equal(26199.69267447119, s1.StartX, 9);
        Assert.Equal(-292200.3134866627, s1.StartY, 9);
        Assert.Equal(26199.692674471193, s1.EndX, 9);
        Assert.Equal(-308526.97331205045, s1.EndY, 9);
        Assert.Equal(26799.69267447119, s1.LabelPointX, 9);
        Assert.Equal(-300363.6433993566, s1.LabelPointY, 9);
        Assert.Equal(8163.32991269388, s1.Field338, 9);
        Assert.Equal(16326.65982538776, s1.Field340, 9);
        TchGeomRecord r1 = overlay.DoubleLinePipes[0];
        Assert.Equal("5D36", r1.Handle);
        Assert.Equal(s1.Centerline[0], r1.Polylines[0].Points[0]);
        Assert.Equal(s1.Centerline[1], r1.Polylines[0].Points[1]);
        Assert.Equal(s1.SideLineA[0], r1.Polylines[1].Points[0]);
        Assert.Equal(s1.SideLineB[1], r1.Polylines[2].Points[1]);

        // 样本 #2（handle 5D46）：Start(27499.69267447119,-287800.3134866627) →
        // End(27499.692674471193,-308526.97331205045)。
        TchDoubleLinePipeGeom s2 = geoms[1];
        Assert.Equal(27499.69267447119, s2.StartX, 9);
        Assert.Equal(-287800.3134866627, s2.StartY, 9);
        Assert.Equal(27499.692674471193, s2.EndX, 9);
        Assert.Equal(-308526.97331205045, s2.EndY, 9);
        Assert.Equal(10363.32991269388, s2.Field338, 9);
        Assert.Equal(20726.65982538776, s2.Field340, 9);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoDoubleLinePipePayloadOrOverlayRecords()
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
                string.Equals(p.DxfClassName, "TCH_DOUBLELINEPIPE", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_DOUBLELINEPIPE payloads={payloads}");
            Assert.True(overlay.DoubleLinePipes.Count == 0, $"{label}: TCH_DOUBLELINEPIPE overlay records={overlay.DoubleLinePipes.Count}");
        }
    }
}
