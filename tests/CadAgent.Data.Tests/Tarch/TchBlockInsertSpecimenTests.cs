using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_BLOCK_INSERT 标本断言（Task 6 分母）：arch-s1 8/8 解出（AC1027；类数据含 AcDbBlockReference 标准字段块 +
/// TDbBlockInsert own ver=4/mask=0 + TEntityBase ver=10 文本流）；插入定位点（1 点折线）进入 overlay.BlockInserts；
/// 块引用几何未重建（披露）。
/// </summary>
public class TchBlockInsertSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchBlockInsertGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchBlockInsertGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_BLOCK_INSERT", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchBlockInsertGeom? g = TchBlockInsertDecoder.Decode(p.ClassBytes, p.TextBytes, p.HandleBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ArchS1_BlockInsertCensus_8Of8_Decoded()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(8, total);
        Assert.Equal(8, ok);
        Assert.Equal(0, fail);
        Assert.Equal(8, overlay.BlockInserts.Count);
        Assert.All(overlay.BlockInserts, r =>
        {
            Assert.Equal("TCH_BLOCK_INSERT", r.DxfClass);
            Assert.Single(r.Polylines);
            Assert.False(r.Polylines[0].Closed);
            Assert.Single(r.Polylines[0].Points);
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(4, g.Version);
            Assert.Equal(0, g.MaskFlags);
            // 记录字段同 TEntityBase 观测值。
            Assert.Equal(10, g.EntityBaseVersion);
            Assert.Equal(0x11, g.KeyVersion);
            Assert.Equal(50.0, g.ScaleD8);
            Assert.Equal(0.0, g.ScaleD10);
            Assert.Equal(1, g.TbfFlags);
            Assert.Equal("{B57091A6-F071-40A1-90B5-CF05B09C431A}", g.LayoutGuid);
            Assert.Equal("{2143F26C-50DE-40D1-8DC1-33A8F24F5E74}", g.BaseGuid);
            Assert.False(g.HasAttributes);
            Assert.Equal((0.0, 0.0, 1.0), (g.NormalX, g.NormalY, g.NormalZ));
            Assert.Equal(0x1176UL, g.BlockTableHandle);
            Assert.Equal(0UL, g.Block2dHandle);
            Assert.Equal(0.0, g.InsertZ);
            Assert.Single(g.InsertMarker);
            Assert.Equal((g.InsertX, g.InsertY), g.InsertMarker[0]);
        });
        // data flags：0×6（X=1+ulp, Y=-1-ulp, Z=1+ulp）/ 2×2（单值三轴 1+ulp）。
        Assert.Equal(6, geoms.Count(g => g.ScaleDataFlags == 0));
        Assert.Equal(2, geoms.Count(g => g.ScaleDataFlags == 2));
        Assert.All(geoms, g =>
        {
            Assert.Equal(1.0000000000000002, g.ScaleX);
            Assert.Equal(1.0000000000000002, g.ScaleZ);
        });
        Assert.Equal(2, geoms.Count(g => g.ScaleY == 1.0000000000000002));
        Assert.Equal(6, geoms.Count(g => g.ScaleY == -1.0000000000000002));
        // 旋转：π/2×4 / 3π/2×4。
        Assert.Equal(4, geoms.Count(g => Math.Abs(g.RotationRad - (Math.PI / 2)) < 1e-9));
        Assert.Equal(4, geoms.Count(g => Math.Abs(g.RotationRad - (Math.PI * 1.5)) < 1e-9));

        // 样本 #1（handle 1173）：insert=(-43036.55413867463, 68651.23185211263, 0)；成品记录 handle "1173"。
        TchBlockInsertGeom s1 = geoms[0];
        Assert.Equal(-43036.55413867463, s1.InsertX, 9);
        Assert.Equal(68651.23185211263, s1.InsertY, 9);
        Assert.Equal(Math.PI / 2, s1.RotationRad, 9);
        Assert.Equal(0, s1.ScaleDataFlags);
        TchGeomRecord r1 = overlay.BlockInserts[0];
        Assert.Equal("1173", r1.Handle);
        Assert.Equal((s1.InsertX, s1.InsertY), r1.Polylines[0].Points[0]);

        // 样本 #2（handle 1183）：insert=(-43056.54428113837, 69158.06250419558, 0)；dataFlags=2、旋转 3π/2。
        TchBlockInsertGeom s2 = geoms[1];
        Assert.Equal(-43056.54428113837, s2.InsertX, 9);
        Assert.Equal(69158.06250419558, s2.InsertY, 9);
        Assert.Equal(2, s2.ScaleDataFlags);
        Assert.Equal(Math.PI * 1.5, s2.RotationRad, 9);
        // 末样本（handle 12BB）：insert=(-60367.91435858025, 67163.21058775748, 0)。
        TchBlockInsertGeom sLast = geoms[^1];
        Assert.Equal(-60367.91435858025, sLast.InsertX, 9);
        Assert.Equal(67163.21058775748, sLast.InsertY, 9);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoBlockInsertPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ArchS2(), "arch-s2"),
            (TarchSpecimens.ArchS3(), "arch-s3"),
            (TarchSpecimens.ElecTdbe01(), "elec-tdbe-01"),
            (TarchSpecimens.ElecTdbe02(), "elec-tdbe-02"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
        {
            using var reader = new DwgReader(path!);
            var doc = reader.Read();
            int payloads = reader.TchPayloads.Items.Count(p =>
                string.Equals(p.DxfClassName, "TCH_BLOCK_INSERT", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_BLOCK_INSERT payloads={payloads}");
            Assert.True(overlay.BlockInserts.Count == 0, $"{label}: TCH_BLOCK_INSERT overlay records={overlay.BlockInserts.Count}");
        }
    }
}
