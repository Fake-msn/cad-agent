using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_CABLETRY 标本断言（Task 2 分母）：2 有样标本 30/30 实例解出
/// （elec-tdbe-01 7、elec-tdbe-02 23；arch-s1/s2/s3 0），
/// 矩形轮廓 4 条开放边折线进入 overlay.CableTrays。
/// </summary>
public class TchCableTraySpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchCableTrayGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchCableTrayGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_CABLETRY", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchCableTrayGeom? g = TchCableTrayDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    private static void AssertOutlineEdges(TchCableTrayGeom g)
    {
        Assert.Equal(4, g.Corners.Count);
        Assert.Equal(4, g.Edges.Count);
        Assert.All(g.Edges, e =>
        {
            Assert.Equal(2, e.Count);
            Assert.All(e, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
            Assert.True(Math.Abs(e[0].X - e[1].X) > 1e-9 || Math.Abs(e[0].Y - e[1].Y) > 1e-9);
        });
        // 闭合环：边 i 起点 = 角点 i，边 i 终点 = 角点 i+1。
        Assert.Equal((g.Corners[0].X, g.Corners[0].Y), g.Edges[0][0]);
        Assert.Equal((g.Corners[1].X, g.Corners[1].Y), g.Edges[0][1]);
        Assert.Equal((g.Corners[1].X, g.Corners[1].Y), g.Edges[1][0]);
        Assert.Equal((g.Corners[2].X, g.Corners[2].Y), g.Edges[1][1]);
        Assert.Equal((g.Corners[2].X, g.Corners[2].Y), g.Edges[2][0]);
        Assert.Equal((g.Corners[3].X, g.Corners[3].Y), g.Edges[2][1]);
        Assert.Equal((g.Corners[3].X, g.Corners[3].Y), g.Edges[3][0]);
        Assert.Equal((g.Corners[0].X, g.Corners[0].Y), g.Edges[3][1]);
    }

    [SkippableFact]
    public void ElecTdbe01_CableTrayCensus_7Of7_Decoded_LegacyInline()
    {
        string? path = TarchSpecimens.ElecTdbe01();
        Skip.If(path is null, "elec-tdbe-01 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(7, total);
        Assert.Equal(7, ok);
        Assert.Equal(0, fail);
        Assert.Equal(7, overlay.CableTrays.Count);
        Assert.All(overlay.CableTrays, r =>
        {
            Assert.Equal("TCH_CABLETRY", r.DxfClass);
            Assert.Equal(4, r.Polylines.Count); // 矩形轮廓 4 条边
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
            Assert.Equal(2, g.PipeVersion);
            Assert.Equal(1, g.OwnVersion);
            Assert.Equal(0, g.Cover);
            Assert.Equal(0, g.Style);
            Assert.Equal(1, g.ShowCntLine);
            Assert.Equal(0, g.HasCenLine);
            Assert.Equal(0, g.HaveClapboard);
            Assert.Equal(0, g.ShowClapboard);
            Assert.Equal(0, g.SegShow);
            Assert.Equal(256, g.LineColor);
            Assert.Equal(0.0, g.NormalX, 6);
            Assert.Equal(0.0, g.NormalY, 6);
            Assert.Equal(1.0, g.NormalZ, 6);
            Assert.True(g.Height > 0);
            AssertOutlineEdges(g);
            Assert.NotEmpty(g.Type);
            Assert.NotEmpty(g.CabletrayLayer);
        });
        Assert.Equal(4, geoms.Count(g => g.Width == 400.0 && g.Height == 100.0));
        Assert.Equal(2, geoms.Count(g => g.Width == 200.0 && g.Height == 100.0));
        Assert.Equal(1, geoms.Count(g => g.Width == 300.0 && g.Height == 150.0));
        Assert.Equal(4, geoms.Count(g => g.Type == "C-01-10-4"));
        Assert.Equal(2, geoms.Count(g => g.Type == "C-01-10-2"));
        Assert.Equal(1, geoms.Count(g => g.Type == "C-01-15-3"));

        // 样本 #1（handle 101B804）：竖跑 Start(-142550.90291255192, 246768.54642858965) →
        // End(-142550.90291255192, 253368.5464204432)，B=400 → off=(-200,0)。
        TchCableTrayGeom sample = geoms[0];
        Assert.Equal(-142550.90291255192, sample.StartX, 6);
        Assert.Equal(246768.54642858965, sample.StartY, 6);
        Assert.Equal(-142550.90291255192, sample.EndX, 6);
        Assert.Equal(253368.5464204432, sample.EndY, 6);
        Assert.Equal(-142750.90291255192, sample.Corners[0].X, 6);
        Assert.Equal(253368.5464204432, sample.Corners[0].Y, 6);
        Assert.Equal(-142350.90291255192, sample.Corners[1].X, 6);
        Assert.Equal(253368.5464204432, sample.Corners[1].Y, 6);
        Assert.Equal(-142350.90291255192, sample.Corners[2].X, 6);
        Assert.Equal(246768.54642858965, sample.Corners[2].Y, 6);
        Assert.Equal(-142750.90291255192, sample.Corners[3].X, 6);
        Assert.Equal(246768.54642858965, sample.Corners[3].Y, 6);
    }

    [SkippableFact]
    public void ElecTdbe02_CableTrayCensus_23Of23_Decoded_TextStream()
    {
        string? path = TarchSpecimens.ElecTdbe02();
        Skip.If(path is null, "elec-tdbe-02 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(23, total);
        Assert.Equal(23, ok);
        Assert.Equal(0, fail);
        Assert.Equal(23, overlay.CableTrays.Count);
        Assert.All(overlay.CableTrays, r =>
        {
            Assert.Equal("TCH_CABLETRY", r.DxfClass);
            Assert.Equal(4, r.Polylines.Count);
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
            Assert.Equal(2, g.PipeVersion);
            Assert.Equal(1, g.OwnVersion);
            Assert.Equal(0, g.Cover);
            Assert.Equal(0, g.Style);
            Assert.Equal(1, g.ShowCntLine);
            Assert.Equal(0, g.HasCenLine);
            Assert.Equal(0, g.HaveClapboard);
            Assert.Equal(0, g.ShowClapboard);
            Assert.Equal(0, g.SegShow);
            Assert.Equal(256, g.LineColor);
            Assert.Equal(0.0, g.NormalX, 6);
            Assert.Equal(0.0, g.NormalY, 6);
            Assert.Equal(1.0, g.NormalZ, 6);
            Assert.Equal(100.0, g.Height);
            AssertOutlineEdges(g);
            Assert.NotEmpty(g.Type);
            Assert.NotEmpty(g.CabletrayLayer);
        });
        Assert.Equal(22, geoms.Count(g => g.Width == 300.0));
        Assert.Equal(1, geoms.Count(g => g.Width == 600.0));

        // 样本 #1（handle 59C2F）：竖跑 Start(1554370.499999708, 1255500.1203100302) →
        // End(1554370.499999708, 1249425)，B=300 → off=(150,0)。
        TchCableTrayGeom sample = geoms[0];
        Assert.Equal(1554370.499999708, sample.StartX, 6);
        Assert.Equal(1255500.1203100302, sample.StartY, 6);
        Assert.Equal(1554370.499999708, sample.EndX, 6);
        Assert.Equal(1249425.0, sample.EndY, 6);
        Assert.Equal("C-01-10-3", sample.Type);
        Assert.Equal("CABLETRAY", sample.CabletrayLayer);
        Assert.Equal(1554520.499999708, sample.Corners[0].X, 6);
        Assert.Equal(1249425.0, sample.Corners[0].Y, 6);
        Assert.Equal(1554220.499999708, sample.Corners[1].X, 6);
        Assert.Equal(1249425.0, sample.Corners[1].Y, 6);
        Assert.Equal(1554220.499999708, sample.Corners[2].X, 6);
        Assert.Equal(1255500.1203100302, sample.Corners[2].Y, 6);
        Assert.Equal(1554520.499999708, sample.Corners[3].X, 6);
        Assert.Equal(1255500.1203100302, sample.Corners[3].Y, 6);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoCableTrayPayloadOrOverlayRecords()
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
                string.Equals(p.DxfClassName, "TCH_CABLETRY", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_CABLETRY payloads={payloads}");
            Assert.True(overlay.CableTrays.Count == 0, $"{label}: TCH_CABLETRY overlay records={overlay.CableTrays.Count}");
        }
    }
}
