using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_PIPEFITTING 标本断言（Task 4a 分母）：1 有样标本 arch-s3 35/35 实例解出（其余 4 标本 0），
/// 定位点标记（1 点开放折线）进入 overlay.PipeFittings。
/// </summary>
public class TchPipeFittingSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchPipeFittingGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchPipeFittingGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_PIPEFITTING", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchPipeFittingGeom? g = TchPipeFittingDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ArchS3_PipeFittingCensus_35Of35_Decoded_LegacyInline()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(35, total);
        Assert.Equal(35, ok);
        Assert.Equal(0, fail);
        Assert.Equal(35, overlay.PipeFittings.Count);
        Assert.All(overlay.PipeFittings, r =>
        {
            Assert.Equal("TCH_PIPEFITTING", r.DxfClass);
            Assert.Single(r.Polylines);
            TchGeomPolyline pl = r.Polylines[0];
            Assert.False(pl.Closed);
            // ExplodeOrDraw2d（+0x150==0 分支）仅输出定位点标记 → 1 点折线
            // （View 渲染为定位标记 ×，非真实符号几何；块内/纸面跳过）。
            Assert.Single(pl.Points);
            Assert.True(double.IsFinite(pl.Points[0].X) && double.IsFinite(pl.Points[0].Y));
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(5, g.Version);
            Assert.Equal(0.0, g.ScaleD10);
            Assert.Equal(1, g.NodeVersion);
            Assert.Equal(0, g.NodeFlag150);
            Assert.Equal("", g.NodeLabel);
            Assert.Equal(1, g.OwnVersion);
            Assert.InRange(g.Interfaces.Count, 1, 2);
            Assert.All(g.Interfaces, it =>
            {
                Assert.Equal(1, it.Version);
                Assert.InRange(it.SysType, 1, 9);
                Assert.Equal(1, it.Field18);
                Assert.Equal(0, it.Field1C);
                Assert.Equal(0, it.Field20);
                Assert.Equal("", it.Label);
                Assert.Equal("", it.ExtraLabel);
                Assert.True(double.IsFinite(it.PointX) && double.IsFinite(it.PointY) && double.IsFinite(it.PointZ));
                Assert.True(double.IsFinite(it.DirX) && double.IsFinite(it.DirY) && double.IsFinite(it.DirZ));
            });
            Assert.Equal(new[] { (g.LocX, g.LocY) }, g.LocationMarker);
        });

        // 分布：d8 100×28 / 50×7；接口总数 36（34×1 + 1×2）；SysType 9 仅 2 条接口。
        Assert.Equal(28, geoms.Count(g => g.ScaleD8 == 100.0));
        Assert.Equal(7, geoms.Count(g => g.ScaleD8 == 50.0));
        Assert.Equal(36, geoms.Sum(g => g.Interfaces.Count));
        Assert.Equal(1, geoms.Count(g => g.Interfaces.Count == 2));
        Assert.Equal(34, geoms.SelectMany(g => g.Interfaces).Count(i => i.SysType == 1));
        Assert.Equal(2, geoms.SelectMany(g => g.Interfaces).Count(i => i.SysType == 9));

        // 样本 #1（handle 17D2）：loc(0, 2^-33, 0)，单接口 SysType=1，Dir(-1,0,0)。
        TchPipeFittingGeom first = geoms[0];
        Assert.Equal(0.0, first.LocX);
        Assert.True(Math.Abs(first.LocY - 1.1641532182693481e-10) < 1e-20);
        Assert.Equal(0.0, first.LocZ);
        TchPipeFittingInterfaceGeom i0 = Assert.Single(first.Interfaces);
        Assert.Equal(1, i0.SysType);
        Assert.Equal(-1.0, i0.DirX);
        Assert.Equal(0.0, i0.DirY);
        Assert.Equal("17D2", overlay.PipeFittings[0].Handle);
        Assert.Equal((first.LocX, first.LocY), overlay.PipeFittings[0].Polylines[0].Points[0]);

        // 样本 #2（handle 182F）：loc(-400.0480841985794,-1299.9839766417833)。
        TchPipeFittingGeom second = geoms[1];
        Assert.Equal(-400.0480841985794, second.LocX, 6);
        Assert.Equal(-1299.9839766417833, second.LocY, 6);
        Assert.Single(second.Interfaces);
        Assert.Equal(-270.0480841985882, geoms[2].LocX, 6);
        Assert.Equal(-1299.9891858306214, geoms[2].LocY, 6);

        // 样本 #20（handle 1732）：2 个接口（SysType=9），loc(1487.5098123550415,-200.19643211364746)。
        TchPipeFittingGeom two = geoms.Single(g => g.Interfaces.Count == 2);
        Assert.Equal(1487.5098123550415, two.LocX, 6);
        Assert.Equal(-200.19643211364746, two.LocY, 6);
        Assert.All(two.Interfaces, it => Assert.Equal(9, it.SysType));
        Assert.True(Math.Abs(two.Interfaces[0].DirX - 0.0) < 1e-4);
        Assert.True(Math.Abs(two.Interfaces[0].DirY - -1.0) < 1e-4);
        Assert.True(Math.Abs(two.Interfaces[1].DirX - 1.0) < 1e-4);
        Assert.True(Math.Abs(two.Interfaces[1].DirY - 0.0) < 1e-4);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoPipeFittingPayloadOrOverlayRecords()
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
                string.Equals(p.DxfClassName, "TCH_PIPEFITTING", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_PIPEFITTING payloads={payloads}");
            Assert.True(overlay.PipeFittings.Count == 0, $"{label}: TCH_PIPEFITTING overlay records={overlay.PipeFittings.Count}");
        }
    }
}
