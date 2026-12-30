using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_EFITTING 标本断言（Task 3 分母）：2 有样标本 19/19 实例解出
/// （elec-tdbe-01 3、elec-tdbe-02 16；arch-s1/s2/s3 0），
/// 弯头（Runtime=2）7 段 / 三通（Runtime=5）10 段轮廓开放边折线进入 overlay.EFittings。
/// </summary>
public class TchEFittingSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchEFittingGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchEFittingGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_EFITTING", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchEFittingGeom? g = TchEFittingDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    private static void AssertOutlineEdges(TchEFittingGeom g)
    {
        Assert.Equal(g.Kind == 1 ? 7 : 10, g.Edges.Count);
        Assert.All(g.Edges, e =>
        {
            Assert.Equal(2, e.Count);
            Assert.All(e, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
        });
        // 闭合折线：边 i 起点 = 边 i-1 终点。
        for (int i = 1; i < g.Edges.Count; i++)
        {
            Assert.Equal(g.Edges[i - 1][1], g.Edges[i][0]);
        }
        // 首尾闭合：最后一条终点 = 第一条起点。
        Assert.Equal(g.Edges[^1][1], g.Edges[0][0]);
    }

    [SkippableFact]
    public void ElecTdbe01_EFittingCensus_3Of3_Decoded_LegacyInline()
    {
        string? path = TarchSpecimens.ElecTdbe01();
        Skip.If(path is null, "elec-tdbe-01 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(3, total);
        Assert.Equal(3, ok);
        Assert.Equal(0, fail);
        Assert.Equal(3, overlay.EFittings.Count);
        Assert.All(overlay.EFittings, r =>
        {
            Assert.Equal("TCH_EFITTING", r.DxfClass);
            Assert.Equal(7, r.Polylines.Count);
            Assert.All(r.Polylines, pl =>
            {
                Assert.False(pl.Closed);
                Assert.Equal(2, pl.Points.Count);
            });
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(6, g.Version);
            Assert.Equal(1, g.InterfacesVersion);
            Assert.Equal(2, g.FittingVersion);
            Assert.Equal(1, g.OwnVersion);
            Assert.Equal(2, g.Runtime);
            Assert.Equal(1, g.Kind);
            Assert.Equal(1, g.Elbow);
            Assert.Equal(0, g.BTransFit);
            Assert.Equal(0, g.Cover);
            Assert.Equal(0, g.Style);
            Assert.Equal(1, g.ShowCntLine);
            Assert.Equal(0, g.Corner);
            Assert.Equal(-1, g.LineColor);
            Assert.Equal("C-02A", g.Type);
            Assert.True(g.B > 0);
            Assert.True(g.L > 0);
            AssertOutlineEdges(g);
        });
        Assert.Equal(2, geoms.Count(g => g.L == 700.0 && g.B == 400.0));
        Assert.Equal(1, geoms.Count(g => g.L == 500.0 && g.B == 200.0));
        Assert.Equal(2, geoms.Count(g => g.CabletrayLayer == "CABLETRAY_WEAK"));
        Assert.Equal(1, geoms.Count(g => g.CabletrayLayer == "CABLETRAY_RADIO"));

        // 样本 #1（handle 101BBA2）：Mid(-119523.76193256852,253766.91259106295)，
        // MajBr=(1,0)，MinBr=(0,-1)，B=400，L=700 → P0→P1 顶边 y=253966.91259106295。
        TchEFittingGeom sample = geoms[0];
        Assert.Equal(-119523.76193256852, sample.MidX, 6);
        Assert.Equal(253766.91259106295, sample.MidY, 6);
        Assert.Equal(-120023.76193256852, sample.Edges[0][0].X, 6);
        Assert.Equal(253966.91259106295, sample.Edges[0][0].Y, 6);
        Assert.Equal(-119323.76193256852, sample.Edges[0][1].X, 6);
        Assert.Equal(253966.91259106295, sample.Edges[0][1].Y, 6);
    }

    [SkippableFact]
    public void ElecTdbe02_EFittingCensus_16Of16_Decoded_TextStream()
    {
        string? path = TarchSpecimens.ElecTdbe02();
        Skip.If(path is null, "elec-tdbe-02 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(16, total);
        Assert.Equal(16, ok);
        Assert.Equal(0, fail);
        Assert.Equal(16, overlay.EFittings.Count);
        Assert.All(overlay.EFittings, r =>
        {
            Assert.Equal("TCH_EFITTING", r.DxfClass);
            Assert.True(r.Polylines.Count is 7 or 10);
            Assert.All(r.Polylines, pl =>
            {
                Assert.False(pl.Closed);
                Assert.Equal(2, pl.Points.Count);
            });
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(6, g.Version);
            Assert.Equal(1, g.InterfacesVersion);
            Assert.Equal(2, g.FittingVersion);
            Assert.Equal(1, g.OwnVersion);
            Assert.Equal(0, g.Cover);
            Assert.Equal(0, g.Style);
            Assert.Equal(1, g.ShowCntLine);
            Assert.Equal(0, g.Corner);
            Assert.Equal(300.0, g.B);
            AssertOutlineEdges(g);
        });
        Assert.Equal(12, geoms.Count(g => g.Kind == 1 && g.Runtime == 2 && g.Elbow == 1 && g.Type == "C-02A"));
        Assert.Equal(4, geoms.Count(g => g.Kind == 2 && g.Runtime == 5 && g.Tee == 1 && g.Type == "C-03A"));
        Assert.Equal(1, geoms.Count(g => g.H == 150.0));
        Assert.Equal(15, geoms.Count(g => g.H == 100.0));
        Assert.Equal(1, geoms.Count(g => g.BTransFit == 1));

        // 样本 #1（handle 59C31）：弯头，L=600，B=300，Mid(1554370.499999708,1248975)，
        // MajBr=(-1,0)，MinBr=(0,1) → P0→P1 边 y=1248825（x 1554820.5→1554220.5）。
        TchEFittingGeom elbow = geoms[0];
        Assert.Equal(1, elbow.Kind);
        Assert.Equal(1554370.499999708, elbow.MidX, 6);
        Assert.Equal(1248975.0, elbow.MidY, 6);
        Assert.Equal(1554820.499999708, elbow.Edges[0][0].X, 6);
        Assert.Equal(1248825.0, elbow.Edges[0][0].Y, 6);
        Assert.Equal(1554220.499999708, elbow.Edges[0][1].X, 6);
        Assert.Equal(1248825.0, elbow.Edges[0][1].Y, 6);

        // 样本 #5（首个 bTransFit=0 三通 handle 59C3F）：Tee=1，L1=900，L2=600，B=300，Mid(1607925,1220438.5)。
        TchEFittingGeom tee = geoms.First(g => g.Kind == 2 && g.BTransFit == 0);
        Assert.Equal(1607925.0, tee.MidX, 6);
        Assert.Equal(1220438.5, tee.MidY, 6);
        Assert.Equal(900.0, tee.L1);
        Assert.Equal(600.0, tee.L2);
        Assert.Equal(1608375.0, tee.Edges[0][0].X, 6);
        Assert.Equal(1220588.5, tee.Edges[0][0].Y, 6);
        Assert.Equal(1607475.0, tee.Edges[0][1].X, 6);
        Assert.Equal(1220588.5, tee.Edges[0][1].Y, 6);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoEFittingPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ArchS1(), "arch-s1"),
            (TarchSpecimens.ArchS2(), "arch-s2"),
            (TarchSpecimens.ArchS3(), "arch-s3"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
        {
            using var reader = new DwgReader(path!);
            var doc = reader.Read();
            int payloads = reader.TchPayloads.Items.Count(p =>
                string.Equals(p.DxfClassName, "TCH_EFITTING", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_EFITTING payloads={payloads}");
            Assert.True(overlay.EFittings.Count == 0, $"{label}: TCH_EFITTING overlay records={overlay.EFittings.Count}");
        }
    }
}
