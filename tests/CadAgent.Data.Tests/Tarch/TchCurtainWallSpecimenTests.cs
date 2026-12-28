using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_CURTAIN_WALL 标本断言（Batch 16 分母）：2 有样标本 200/200 实例解出
/// （arch-s1 57、arch-s3 143；arch-s2/elec-tdbe-01/02 0），中心线进入 overlay.CurtainWalls
/// （不混入 Walls/Openings/Columns）。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchCurtainWallSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchCurtainWallGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchCurtainWallGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_CURTAIN_WALL", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchCurtainWallGeom? g = TchCurtainWallDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ArchS1_CurtainWallCensus_57Of57_Decoded_StreamContainer()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(57, total);
        Assert.Equal(57, ok);
        Assert.Equal(0, fail);
        Assert.Equal(57, overlay.CurtainWalls.Count);
        Assert.All(overlay.CurtainWalls, c => Assert.Equal("TCH_CURTAIN_WALL", c.DxfClass));
        Assert.All(overlay.CurtainWalls, c => Assert.Null(c.Space));
        Assert.All(geoms, g =>
        {
            Assert.Equal(1, g.ColAlignment);
            Assert.Equal(1, g.RowNum);
            Assert.Equal(100.0, g.ColU);
            Assert.Equal(100.0, g.RowU);
            Assert.Equal(100.0, g.RowV);
            Assert.Equal(0.0, g.GlazeDist);
            Assert.Equal(0.0, g.RowDist);
            Assert.Empty(g.RowValues); // 所有标本 row average 位置位
            Assert.InRange(g.Centerline.Count, 2, 9);
            Assert.All(g.Centerline, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
            if ((g.Flag & 0x10000u) == 0)
                Assert.Equal(g.ColNum, g.ColValues.Count);
            else
                Assert.Empty(g.ColValues);
        });

        Assert.Equal(22, geoms.Count(g => g.Flag == 0x1810Fu));
        Assert.Equal(27, geoms.Count(g => g.Flag == 0x810Fu));
        Assert.Equal(8, geoms.Count(g => g.Flag == 0x850Du));
        Assert.Equal(39, geoms.Count(g => Math.Abs(g.ColV - 300.0) < 1e-6));
        Assert.Equal(18, geoms.Count(g => Math.Abs(g.ColV - 200.0) < 1e-6));
        Assert.Equal(14, geoms.Count(g => g.Centerline.Count > 2));
        Assert.Equal(43, geoms.Count(g => g.Centerline.Count == 2));
        Assert.All(geoms, g => Assert.Equal(g.Bulge != 0.0, g.Centerline.Count > 2));

        // 样本 1299：带 bulge 的流式弧中心线（8 段采样 → 9 点）。
        TchGeomRecord rec1299 = overlay.CurtainWalls.Single(c => c.Handle.Equals("1299", StringComparison.OrdinalIgnoreCase));
        TchGeomPolyline poly1299 = Assert.Single(rec1299.Polylines);
        Assert.False(poly1299.Closed);
        Assert.Equal(9, poly1299.Points.Count);
        Assert.Equal(-49431.6882416545, poly1299.Points[0].X, 6);
        Assert.Equal(62314.845009423836, poly1299.Points[0].Y, 6);
        Assert.Equal(-49231.68824165383, poly1299.Points[^1].X, 6);
        Assert.Equal(62307.940237721676, poly1299.Points[^1].Y, 6);
        TchCurtainWallGeom g1299 = geoms.Single(g => g.EndX == -49231.68824165383);
        Assert.Equal(-49431.6882416545, g1299.StartX, 6);
        Assert.Equal(62314.845009423836, g1299.StartY, 6);
        Assert.Equal(0.0, g1299.StartZ);
        Assert.Equal(0.0, g1299.EndZ);
        Assert.Equal(0.0690203040382151, g1299.Bulge, 9);
        Assert.Equal(0x1810Fu, g1299.Flag);
        Assert.Equal(300.0, g1299.ColV);
        Assert.Equal(1, g1299.ColNum);
        Assert.Empty(g1299.ColValues);

        // 样本 1E39：col average 位未置 → 读出 11 项列宽（10×500 + 400）。
        TchCurtainWallGeom g1E39 = geoms.Single(g => g.EndX == 207242.23281732044
            && g.EndY == -142082.61193647);
        Assert.Equal(207242.23281732044, g1E39.StartX, 6);
        Assert.Equal(-136682.61193646863, g1E39.StartY, 6);
        Assert.Equal(0.0, g1E39.Bulge);
        Assert.Equal(0x850Du, g1E39.Flag);
        Assert.Equal(200.0, g1E39.ColV);
        Assert.Equal(11, g1E39.ColNum);
        Assert.Equal(11, g1E39.ColValues.Count);
        Assert.Equal(500.0, g1E39.ColValues[0], 6);
        Assert.Equal(400.0, g1E39.ColValues[10], 3);
    }

    [SkippableFact]
    public void ArchS3_CurtainWallCensus_143Of143_Decoded_LegacyContainer()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(143, total);
        Assert.Equal(143, ok);
        Assert.Equal(0, fail);
        Assert.Equal(143, overlay.CurtainWalls.Count);
        Assert.All(overlay.CurtainWalls, c => Assert.Equal("TCH_CURTAIN_WALL", c.DxfClass));
        Assert.Equal(141, overlay.CurtainWalls.Count(c => c.Space is null));
        Assert.Equal(2, overlay.CurtainWalls.Count(c => c.Space is not null && c.Space.StartsWith("block:", StringComparison.Ordinal)));
        Assert.All(geoms, g =>
        {
            Assert.Equal(1, g.ColAlignment);
            Assert.Equal(1, g.RowNum);
            Assert.Equal(100.0, g.ColU);
            Assert.Equal(100.0, g.ColV);
            Assert.Equal(100.0, g.RowU);
            Assert.Equal(100.0, g.RowV);
            Assert.Equal(0.0, g.GlazeDist);
            Assert.Equal(0.0, g.RowDist);
            Assert.Empty(g.RowValues);
            Assert.Empty(g.ColValues); // 全部标本两者 average 位均置位（col 0x10000）
            Assert.InRange(g.Centerline.Count, 2, 9);
            Assert.All(g.Centerline, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
            Assert.Equal(0, g.StartZ);
            Assert.Equal(0, g.EndZ);
        });

        Assert.Equal(18, geoms.Count(g => g.Flag == 0x18101u));
        Assert.Equal(33, geoms.Count(g => g.Flag == 0x1810Fu));
        Assert.Equal(59, geoms.Count(g => g.Flag == 0x18501u));
        Assert.Equal(33, geoms.Count(g => g.Flag == 0x18503u));
        Assert.Equal(13, geoms.Count(g => g.Centerline.Count > 2));
        Assert.Equal(130, geoms.Count(g => g.Centerline.Count == 2));
        Assert.Equal(59, geoms.Count(g => g.ColNum == 1));
        Assert.Equal(40, geoms.Count(g => g.ColNum == 2));

        // 样本 23B：legacy own7 blob 中心线 + 幕墙字段。
        TchGeomRecord rec23B = overlay.CurtainWalls.Single(c => c.Handle.Equals("23B", StringComparison.OrdinalIgnoreCase));
        TchGeomPolyline poly23B = Assert.Single(rec23B.Polylines);
        Assert.Null(rec23B.Space);
        Assert.False(poly23B.Closed);
        Assert.Equal(2, poly23B.Points.Count);
        Assert.Equal(84499.69267447176, poly23B.Points[0].X, 6);
        Assert.Equal(102599.6865133373, poly23B.Points[0].Y, 6);
        Assert.Equal(84499.69267447176, poly23B.Points[1].X, 6);
        Assert.Equal(99199.6865133373, poly23B.Points[1].Y, 6);
        TchCurtainWallGeom g23B = geoms.Single(g => g.StartX == 84499.69267447176 && g.StartY == 102599.6865133373 && g.EndY == 99199.6865133373);
        Assert.Equal(84499.69267447176, g23B.StartX, 6);
        Assert.Equal(99199.6865133373, g23B.EndY, 6);
        Assert.Equal(0.0, g23B.Bulge);
        Assert.Equal(0x1810Fu, g23B.Flag);
        Assert.Equal(1, g23B.ColNum);

        // 样本 284：col average 置位但 colNum=2 → 不读 col 数组。
        TchCurtainWallGeom g284 = geoms.Single(g => g.StartX == 81049.69267447236 && g.StartY == 39199.68651333702 && g.EndX == 81049.69267447176 && g.EndY == 43199.68651333702);
        Assert.Equal(39199.68651333702, g284.StartY, 6);
        Assert.Equal(81049.69267447176, g284.EndX, 6);
        Assert.Equal(0.0, g284.Bulge);
        Assert.Equal(0x18503u, g284.Flag);
        Assert.Equal(2, g284.ColNum);
        Assert.Empty(g284.ColValues);
        TchGeomRecord rec284 = overlay.CurtainWalls.Single(c => c.Handle.Equals("284", StringComparison.OrdinalIgnoreCase));
        Assert.Null(rec284.Space);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoCurtainWallPayloadOrOverlayRecords()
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
                string.Equals(p.DxfClassName, "TCH_CURTAIN_WALL", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_CURTAIN_WALL payloads={payloads}");
            Assert.True(overlay.CurtainWalls.Count == 0, $"{label}: TCH_CURTAIN_WALL overlay records={overlay.CurtainWalls.Count}");
        }
    }
}
