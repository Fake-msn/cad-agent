using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_PIPEVALVE 标本断言（Task 4b 分母）：1 有样标本 arch-s3 4/4 实例解出（其余 4 标本 0），
/// 插入定位点（1 点折线）进入 overlay.PipeValves；块引用未重建（披露）。
/// </summary>
public class TchPipeValveSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchPipeValveGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchPipeValveGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_PIPEVALVE", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchPipeValveGeom? g = TchPipeValveDecoder.Decode(p.ClassBytes, p.TextBytes, p.HandleBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ArchS3_PipeValveCensus_4Of4_Decoded_LegacyInline()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(4, total);
        Assert.Equal(4, ok);
        Assert.Equal(0, fail);
        Assert.Equal(4, overlay.PipeValves.Count);
        Assert.All(overlay.PipeValves, r =>
        {
            Assert.Equal("TCH_PIPEVALVE", r.DxfClass);
            Assert.Single(r.Polylines);
            Assert.False(r.Polylines[0].Closed);
            Assert.Single(r.Polylines[0].Points);
            Assert.True(double.IsFinite(r.Polylines[0].Points[0].X));
            Assert.True(double.IsFinite(r.Polylines[0].Points[0].Y));
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(5, g.Version);
            Assert.Equal(150.0, g.ScaleD8);
            Assert.Equal(0.0, g.ScaleD10);
            Assert.Equal(1, g.AttachVersion);
            Assert.Equal(0, g.AttachSysType);
            Assert.Equal(2, g.ValveVersion);
            Assert.Equal("", g.SysBlock);
            Assert.Equal(225.1666049835747, g.ScaleX1b8);
            Assert.Equal(1.7320508075717953, g.Width1b0);
            Assert.False(g.HorizontalFlag);
            Assert.Equal(2, g.Quadrant);
            Assert.False(g.HasFlange);
            Assert.Equal(0x24B6UL, g.Block2dHandle);
            Assert.Equal(0x24BDUL, g.Block3dHandle);
            Assert.Single(g.LocationMarker);
            Assert.Equal((g.PointX, g.PointY), g.LocationMarker[0]);
        });

        // 样本 #1（handle 24B3，无挂接管）：attached=0。
        TchPipeValveGeom s1 = geoms[0];
        Assert.Equal(0UL, s1.AttachedPipeHandle);
        Assert.Equal(26199.999999999367, s1.PointX, 9);
        Assert.Equal(543.775075197278, s1.PointY, 9);
        Assert.Equal(-2.228244384338001e-16, s1.DirX, 12);
        Assert.Equal(1.0, s1.DirY);
        Assert.Equal(225.1666049835747, s1.ScaleY1c0);
        Assert.Equal(225.1666049835747, s1.Field1c8);
        Assert.Equal(0.0, s1.FlangeWidth1d8);
        Assert.Equal(0.0, s1.FlangeDn1d0);
        TchGeomRecord r1 = overlay.PipeValves[0];
        Assert.Equal("24B3", r1.Handle);
        Assert.Equal((s1.PointX, s1.PointY), r1.Polylines[0].Points[0]);

        // 样本 #4（handle 5D38，挂双线管 5D36）：scaleY=300、flange 字段 300/0/0.071058/440。
        TchPipeValveGeom s4 = geoms[2];
        Assert.Equal(0x5D36UL, s4.AttachedPipeHandle);
        Assert.Equal(26199.69267447119, s4.PointX, 9);
        Assert.Equal(-299456.85189812817, s4.PointY, 9);
        Assert.Equal(300.0, s4.ScaleY1c0);
        Assert.Equal(0.0, s4.Field1c8);
        Assert.Equal(0.0710584946696121, s4.FlangeWidth1d8, 12);
        Assert.Equal(440.0, s4.FlangeDn1d0);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoPipeValvePayloadOrOverlayRecords()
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
                string.Equals(p.DxfClassName, "TCH_PIPEVALVE", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_PIPEVALVE payloads={payloads}");
            Assert.True(overlay.PipeValves.Count == 0, $"{label}: TCH_PIPEVALVE overlay records={overlay.PipeValves.Count}");
        }
    }
}
