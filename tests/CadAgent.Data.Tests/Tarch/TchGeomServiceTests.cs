// TchGeomService 单测：真实标本 TCH_WALL 解码计数与样本坐标（SkippableFact 门控标本在场）。
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

public class TchGeomServiceTests
{
    [Fact]
    public void DecodeFile_NonDwg_ReturnsEmpty()
    {
        Assert.Empty(TchGeomService.DecodeFile("not-a-drawing.dxf"));
        Assert.Empty(TchGeomService.DecodeFile(Path.Combine(Path.GetTempPath(), "tch-geom.txt")));
        // 重载披露跳过数：非 dwg 早退 → skipped 恒 0
        Assert.Empty(TchGeomService.DecodeFile("not-a-drawing.dxf", out int skipped1));
        Assert.Equal(0, skipped1);
        Assert.Empty(TchGeomService.DecodeFile(Path.Combine(Path.GetTempPath(), "tch-geom.txt"), out int skipped2));
        Assert.Equal(0, skipped2);
    }

    [SkippableFact]
    public void DecodeFile_ArchS1_SkippedIsZero()
    {
        var path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var recs = TchGeomService.DecodeFile(path!, out int skipped);
        Assert.Equal(305, recs.Count);
        Assert.Equal(0, skipped);
    }

    [SkippableFact]
    public void DecodeFile_ArchS1_DecodesAll305Walls()
    {
        var path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var geoms = TchGeomService.DecodeFile(path!);

        Assert.Equal(305, geoms.Count);
        Assert.All(geoms, g =>
        {
            Assert.Equal("TCH_WALL", g.DxfClass);
            Assert.NotEmpty(g.Polylines);
            Assert.All(g.Polylines, pl =>
            {
                Assert.NotEmpty(pl.Points);
                Assert.All(pl.Points, pt =>
                    Assert.True(double.IsFinite(pt.X) && double.IsFinite(pt.Y), "坐标须有限"));
            });
        });

        // 证据 doc §3：s1 wall 29E 流序 p1=(a=291257.94, b=0, c=99573.857) → 世界 X=c, Y=a。
        TchGeomRecord wall = Assert.Single(geoms.Where(g => g.Handle == "29E"));
        Assert.Equal("TCH_WALL", wall.DxfClass);
        TchGeomPolyline poly = wall.Polylines[0];
        Assert.False(poly.Closed);
        Assert.Equal(2, poly.Points.Count);
        Assert.Equal(99573.857, poly.Points[0].X, 2);
        Assert.Equal(291257.94, poly.Points[0].Y, 2);
        Assert.Equal(99573.857, poly.Points[1].X, 2);
        Assert.Equal(290057.94, poly.Points[1].Y, 2);
    }

    [SkippableFact]
    public void DecodeFile_ArchS3_DecodesAll696Walls()
    {
        var path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var geoms = TchGeomService.DecodeFile(path!);

        Assert.Equal(696, geoms.Count);
        Assert.All(geoms, g =>
        {
            Assert.Equal("TCH_WALL", g.DxfClass);
            Assert.NotEmpty(g.Polylines);
            Assert.All(g.Polylines, pl =>
            {
                Assert.NotEmpty(pl.Points);
                Assert.All(pl.Points, pt =>
                    Assert.True(double.IsFinite(pt.X) && double.IsFinite(pt.Y), "坐标须有限"));
            });
        });

        // 证据 doc §3：s3 wall 241 p1=(68499.69, 28599.69, 0)（标准 X,Y,Z）。
        TchGeomRecord wall = Assert.Single(geoms.Where(g => g.Handle == "241"));
        (double X, double Y) p0 = wall.Polylines[0].Points[0];
        Assert.Equal(68499.69, p0.X, 2);
        Assert.Equal(28599.69, p0.Y, 2);
    }

    [SkippableFact]
    public void DecodeFile_ElecTdbe01_DecodesAll40Walls()
    {
        var path = TarchSpecimens.ElecTdbe01();
        Skip.If(path is null, "elec-tdbe-01 标本不在场");
        var geoms = TchGeomService.DecodeFile(path!);

        // elec-tdbe-01：AC1018 ver=6 + 内联 XDataMap + own 闸 v=9（0x55 blob 头 nibble=0xB，仅 XOR）
        Assert.Equal(40, geoms.Count);
        Assert.All(geoms, g =>
        {
            Assert.Equal("TCH_WALL", g.DxfClass);
            Assert.NotEmpty(g.Polylines);
            Assert.All(g.Polylines, pl =>
            {
                Assert.NotEmpty(pl.Points);
                Assert.All(pl.Points, pt =>
                    Assert.True(double.IsFinite(pt.X) && double.IsFinite(pt.Y), "坐标须有限"));
            });
        });

        // 实测钉值（与同标本 TCH_DIMENSION2 origin ≈ (-144189.76, 254368.55) 同区，墙网端点互连）。
        TchGeomRecord wall = Assert.Single(geoms.Where(g => g.Handle == "101B6BD"));
        TchGeomPolyline poly = wall.Polylines[0];
        Assert.Equal(2, poly.Points.Count);
        Assert.Equal(-141470.128, poly.Points[0].X, 2);
        Assert.Equal(254468.546, poly.Points[0].Y, 2);
        Assert.Equal(-145370.128, poly.Points[1].X, 2);
        Assert.Equal(254468.546, poly.Points[1].Y, 2);
    }

    [Fact]
    public void DecodePayloads_MixedBatch_DecodesWallsFiltersOthersCountsSkipped()
    {
        var layerNames = new Dictionary<ulong, string> { [0x10] = "WALL" };
        var blockNames = new Dictionary<ulong, string> { [0x20] = "B1" };
        var payloads = new[]
        {
            TchSyntheticPayloads.WallV5(0xA1, 0x10, 0, 0, 10, 0),
            TchSyntheticPayloads.WallV5(0xA2, 0x10, 0, 0, 5, 0, entityMode: 0, ownerBlockHandle: 0x20),
            new TchRawPayload(0xA3, "TCH_WALL", new byte[] { 1 }, 0x10, ClassBytes: new byte[] { 1 }),
            TchSyntheticPayloads.Dim2V5(0xA4, 0x10, 0, 0, new[] { 1.0 }), // 非 TCH_WALL 静默忽略
            TchSyntheticPayloads.WallV5(0xA5, 0x10, 0, 0, 7, 0, entityMode: 0, ownerBlockHandle: 0x99),
            TchSyntheticPayloads.WallV5(0xA6, 0x99, 0, 0, 8, 0, entityMode: 1),
        };

        var recs = TchGeomService.DecodePayloads(payloads, layerNames, blockNames, out int skipped);

        Assert.Equal(4, recs.Count);
        Assert.Equal(1, skipped);
        Assert.Equal(new[] { "A1", "A2", "A5", "A6" }, recs.Select(r => r.Handle));
        Assert.Equal("WALL", recs[0].Layer);
        Assert.Null(recs[0].Space);
        Assert.Equal("block:B1", recs[1].Space);
        Assert.Equal("block:99", recs[2].Space);
        Assert.Equal("paper", recs[3].Space);
        Assert.Null(recs[3].Layer); // 图层句柄 0x99 未知 → null
    }

    [Fact]
    public void TchSpaceOwnership_Label_AllModes()
    {
        var blocks = new Dictionary<ulong, string> { [0x20] = "B1" };
        Assert.Null(TchSpaceOwnership.Label(2, 0x20, blocks));
        Assert.Equal("paper", TchSpaceOwnership.Label(1, 0x20, blocks));
        Assert.Equal("block:B1", TchSpaceOwnership.Label(0, 0x20, blocks));
        Assert.Equal("block:99", TchSpaceOwnership.Label(0, 0x99, blocks));
        Assert.Equal("block:?", TchSpaceOwnership.Label(0, null, blocks));
        Assert.Equal("block:?", TchSpaceOwnership.Label(3, null, blocks));
    }

    [SkippableFact]
    public void DecodeFile_ArchS1_StillDecodesOnlyTchWall_NotTheSevenNewLitClasses()
    {
        // 显式钉住现状（决策）：archinfo / archinfo dimaudit 的场景几何**本切片仍只解 TCH_WALL**。
        // 静态矩阵已点亮 7 个新类，但 TchGeomService.DecodeFile 不按类分派 →
        // 消费方口径不一致（后续 ticket）。若将来改为按类分派，本用例必须同步更新。
        var path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var geoms = TchGeomService.DecodeFile(path!);

        Assert.NotEmpty(geoms);
        Assert.All(geoms, g => Assert.Equal("TCH_WALL", g.DxfClass));
        foreach (string lit in new[]
        {
            "TCH_OPENING", "TCH_COLUMN", "TCH_CURTAIN_WALL", "TCH_SPACE",
            "TCH_RUPTURE", "TCH_SLAB", "TCH_LINESTAIR",
        })
        {
            Assert.True(TchSupportMatrix.Instance.IsSupported(lit), lit);
            Assert.DoesNotContain(geoms, g => g.DxfClass == lit);
        }
    }
}
