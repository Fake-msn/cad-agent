using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_PIPE 标本断言（Task 4a 分母）：1 有样标本 arch-s3 15/15 实例解出（其余 4 标本 0），
/// 水平直线中心线（Start→End 2 点开放折线）进入 overlay.Pipes。
/// </summary>
public class TchPipeSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchPipeGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchPipeGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_PIPE", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchPipeGeom? g = TchPipeDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ArchS3_PipeCensus_15Of15_Decoded_LegacyInline()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(15, total);
        Assert.Equal(15, ok);
        Assert.Equal(0, fail);
        Assert.Equal(15, overlay.Pipes.Count);
        Assert.All(overlay.Pipes, r =>
        {
            Assert.Equal("TCH_PIPE", r.DxfClass);
            Assert.Single(r.Polylines);
            TchGeomPolyline pl = r.Polylines[0];
            Assert.False(pl.Closed);
            Assert.Equal(2, pl.Points.Count);
            Assert.All(pl.Points, pt => Assert.True(double.IsFinite(pt.X) && double.IsFinite(pt.Y)));
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(5, g.Version);
            Assert.Equal(50.0, g.ScaleD8);
            Assert.Equal(0.0, g.ScaleD10);
            Assert.Equal(1, g.PrototypeVersion);
            Assert.Equal(1, g.SysType);
            Assert.Equal(0, g.ModelType);
            Assert.Equal(1, g.FlowDirection);
            Assert.Equal(0.0, g.Bulge);
            Assert.Equal("", g.SysLabel);
            Assert.Equal(0, g.Flag1b8);
            Assert.Equal(0, g.Flag1c8);
            Assert.Equal(10, g.Field210);
            Assert.Equal(3.0, g.Field268);
            Assert.False(g.DrawLabel);
            Assert.Equal(2, g.PipeVersion);
            Assert.Equal(0.5, g.Radius);
            Assert.Equal(0.0, g.Field2f8);
            Assert.Equal(25.0, g.DnDiameter);
            Assert.Equal(0.6, g.PipeWeight);
            Assert.Equal(7, g.DnDimType);
            Assert.Equal("dn", g.DnLabel);
            Assert.Equal(0.0, g.Field338);
            Assert.Equal(0.0, g.Field340);
            Assert.Equal(0.0, g.OldDimType);
            Assert.Equal("", g.DimText);
            Assert.Equal(2, g.Centerline.Count);
            Assert.Equal((g.StartX, g.StartY), g.Centerline[0]);
            Assert.Equal((g.EndX, g.EndY), g.Centerline[1]);
            // 非竖直：|Δx|>=0.1 或 |Δy|>=0.1。
            Assert.True(Math.Abs(g.EndX - g.StartX) >= 0.1 || Math.Abs(g.EndY - g.StartY) >= 0.1);
        });

        // 样本 #1（handle 1826）：Start(-400.02404105496174,-499.98397854917266) →
        // End(-270.0240429623192,-499.9891867843364)；标签点 (-335.016027945326,-299.98658409727955)。
        TchPipeGeom sample = geoms[0];
        Assert.Equal(-400.02404105496174, sample.StartX, 9);
        Assert.Equal(-499.98397854917266, sample.StartY, 9);
        Assert.Equal(-270.0240429623192, sample.EndX, 9);
        Assert.Equal(-499.9891867843364, sample.EndY, 9);
        Assert.Equal(-335.016027945326, sample.LabelPointX, 9);
        Assert.Equal(-299.98658409727955, sample.LabelPointY, 9);
        Assert.Equal((-400.02404105496174, -499.98397854917266), sample.Centerline[0]);
        Assert.Equal((-270.0240429623192, -499.9891867843364), sample.Centerline[1]);
        TchGeomRecord rec = overlay.Pipes[0];
        Assert.Equal("1826", rec.Handle);
        Assert.Equal(2, rec.Polylines[0].Points.Count);
        Assert.Equal(sample.Centerline[0], rec.Polylines[0].Points[0]);
        Assert.Equal(sample.Centerline[1], rec.Polylines[0].Points[1]);

        // 样本 #11（handle 1723）：Start(1200.0160303115845,-399.9519157409668) →
        // End(1200.0108222961426,-269.95191764831543)。
        TchPipeGeom sample11 = geoms[3];
        Assert.Equal(1200.0160303115845, sample11.StartX, 9);
        Assert.Equal(-399.9519157409668, sample11.StartY, 9);
        Assert.Equal(1200.0108222961426, sample11.EndX, 9);
        Assert.Equal(-269.95191764831543, sample11.EndY, 9);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoPipePayloadOrOverlayRecords()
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
                string.Equals(p.DxfClassName, "TCH_PIPE", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_PIPE payloads={payloads}");
            Assert.True(overlay.Pipes.Count == 0, $"{label}: TCH_PIPE overlay records={overlay.Pipes.Count}");
        }
    }
}
