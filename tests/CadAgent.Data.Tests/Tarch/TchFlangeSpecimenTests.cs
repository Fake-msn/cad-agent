using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_FLANGE 标本断言（Task 4b 分母）：1 有样标本 arch-s3 4/4 实例解出（其余 4 标本 0），
/// 定位点（1 点折线）进入 overlay.Flanges；terminal 焊缝/法兰线未重建（披露）。
/// </summary>
public class TchFlangeSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchFlangeGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchFlangeGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_FLANGE", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchFlangeGeom? g = TchFlangeDecoder.Decode(p.ClassBytes, p.TextBytes, p.HandleBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ArchS3_FlangeCensus_4Of4_Decoded_LegacyInline()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(4, total);
        Assert.Equal(4, ok);
        Assert.Equal(0, fail);
        Assert.Equal(4, overlay.Flanges.Count);
        Assert.All(overlay.Flanges, r =>
        {
            Assert.Equal("TCH_FLANGE", r.DxfClass);
            Assert.Single(r.Polylines);
            Assert.False(r.Polylines[0].Closed);
            Assert.Single(r.Polylines[0].Points);
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(5, g.Version);
            Assert.Equal(150.0, g.ScaleD8);
            Assert.Equal(0.0, g.ScaleD10);
            Assert.Equal(1, g.NodeVersion);
            Assert.Equal(0, g.NodeFlag150);
            Assert.Equal(1, g.Interface.Version);
            Assert.Equal(0, g.Interface.SysType);
            Assert.Equal(1, g.Interface.Field18);
            Assert.Equal(0, g.Interface.Field1C);
            Assert.Equal(0, g.Interface.Field20);
            Assert.Equal("", g.Interface.Label);
            Assert.Equal("", g.Interface.ExtraLabel);
            Assert.Equal("1.0", g.NodeLabel);
            Assert.Equal(1, g.OwnVersion);
            Assert.Equal(2, g.FlangeVersion);
            Assert.Equal(0x251AUL, g.LayerHandle);
            Assert.Single(g.LocationMarker);
            Assert.Equal((g.LocX, g.LocY), g.LocationMarker[0]);
            Assert.Equal(g.Interface.PointX, g.LocX);
            Assert.Equal(g.Interface.PointY, g.LocY);
        });
        // 4 例均挂双线管：5D36 ×2（5D39/5D4A）、5D46 ×2（5D49/5D4D）。
        Assert.Equal(2, geoms.Count(g => g.InterfaceHandle == 0x5D36UL));
        Assert.Equal(2, geoms.Count(g => g.InterfaceHandle == 0x5D46UL));

        // 样本 #1（handle 5D39）：loc(26199.692674471193,-308526.97331205045)；Dir≈(0,1,0)；
        // 接口句柄 5D36（双线管 #3 末端）。
        TchFlangeGeom s1 = geoms[0];
        Assert.Equal(0x5D36UL, s1.InterfaceHandle);
        Assert.Equal(26199.692674471193, s1.LocX, 9);
        Assert.Equal(-308526.97331205045, s1.LocY, 9);
        Assert.Equal(0.0, s1.Interface.DirX, 12);
        Assert.Equal(1.0, s1.Interface.DirY);
        TchGeomRecord r1 = overlay.Flanges[0];
        Assert.Equal("5D39", r1.Handle);
        Assert.Equal((s1.LocX, s1.LocY), r1.Polylines[0].Points[0]);

        // 样本 #3（handle 5D4A）：挂 5D36 起点，Dir≈(0,-1,0)。
        TchFlangeGeom s3 = geoms[2];
        Assert.Equal(26199.69267447119, s3.LocX, 9);
        Assert.Equal(-292200.3134866627, s3.LocY, 9);
        Assert.Equal(-1.0, s3.Interface.DirY);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoFlangePayloadOrOverlayRecords()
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
                string.Equals(p.DxfClassName, "TCH_FLANGE", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_FLANGE payloads={payloads}");
            Assert.True(overlay.Flanges.Count == 0, $"{label}: TCH_FLANGE overlay records={overlay.Flanges.Count}");
        }
    }
}
