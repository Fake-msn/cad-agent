using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_EQUIPMENT 标本断言（Task 5 分母）：arch-s1 15/15（ver10 V8 加密文本流）、arch-s3 121/121（ver5 内联串）、
/// elec-tdbe-02 66/66（ver6 文本流）共 202/202 解出，插入定位点（1 点折线）进入 overlay.Equipments；
/// 块引用几何未重建（披露）。
/// </summary>
public class TchEquipmentSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchEquipmentGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchEquipmentGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_EQUIPMENT", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchEquipmentGeom? g = TchEquipmentDecoder.Decode(p.ClassBytes, p.TextBytes, p.HandleBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ArchS1_EquipmentCensus_15Of15_Decoded_V10Encrypted()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(15, total);
        Assert.Equal(15, ok);
        Assert.Equal(0, fail);
        Assert.Equal(15, overlay.Equipments.Count);
        Assert.All(overlay.Equipments, r =>
        {
            Assert.Equal("TCH_EQUIPMENT", r.DxfClass);
            Assert.Single(r.Polylines);
            Assert.False(r.Polylines[0].Closed);
            Assert.Single(r.Polylines[0].Points);
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(10, g.Version);
            Assert.Equal(0.0, g.ScaleD10);
            Assert.Equal(0, g.Flags);
            Assert.Equal(1, g.NodeVersion);
            Assert.Equal(1, g.NodeFlag150);
            Assert.Equal("", g.NodeLabel);
            Assert.Equal(4, g.EquipmentVersion);
            Assert.Equal(0x11, g.EncryptionKey);
            Assert.Equal("{B57091A6-F071-40A1-90B5-CF05B09C431A}", g.LayoutGuid);
            Assert.Equal("{2143F26C-50DE-40D1-8DC1-33A8F24F5E74}", g.BaseGuid);
            Assert.Equal(0UL, g.Block3dHandle);
            Assert.Equal(g.InsertX, g.LocationX);
            Assert.Equal(g.InsertY, g.LocationY);
            Assert.Equal(g.InsertZ, g.LocationZ);
            Assert.Equal(1.0, g.ScaleX);
            Assert.Equal(0.0, g.Field210);
            Assert.Equal(0.0, g.Field240);
            Assert.True(g.AutoScale);
            Assert.Single(g.InsertMarker);
            Assert.Equal((g.InsertX, g.InsertY), g.InsertMarker[0]);
        });
        // d8 分布：50×13 / 100×2；标签：TwtSys(00000079)×12 / (00000080)×2 / 空×1。
        Assert.Equal(13, geoms.Count(g => g.ScaleD8 == 50.0));
        Assert.Equal(2, geoms.Count(g => g.ScaleD8 == 100.0));
        Assert.Equal(12, geoms.Count(g => g.Label == "TwtSys(00000079)"));
        Assert.Equal(2, geoms.Count(g => g.Label == "TwtSys(00000080)"));
        Assert.Equal(1, geoms.Count(g => g.Label == ""));
        // d218：1.0×14 / 0.5×1（handle 97 空标签样本）。
        Assert.Equal(14, geoms.Count(g => g.Field218 == 1.0));
        Assert.Equal(1, geoms.Count(g => g.Field218 == 0.5));
        // 块引用句柄（+0x1a0）：0x31×12 / 0x9A×1 / 0xDD×2。
        Assert.Equal(12, geoms.Count(g => g.Block2dHandle == 0x31UL));
        Assert.Equal(1, geoms.Count(g => g.Block2dHandle == 0x9AUL));
        Assert.Equal(2, geoms.Count(g => g.Block2dHandle == 0xDDUL));

        // 样本 #1（handle 2C）：加密路点流内序 (Y,Z,X) 重排 → insert=(106252.19370259097, 69157.9402377213, 0)。
        TchEquipmentGeom s1 = geoms[0];
        Assert.Equal(106252.19370259097, s1.InsertX, 9);
        Assert.Equal(69157.9402377213, s1.InsertY, 9);
        Assert.Equal(0.0, s1.InsertZ);
        Assert.Equal(1.0, s1.DirectionX);
        Assert.Equal(0.0, s1.DirectionY);
        Assert.Equal(0x31UL, s1.Block2dHandle);
        TchGeomRecord r1 = overlay.Equipments[0];
        Assert.Equal("2C", r1.Handle);
        Assert.Equal((s1.InsertX, s1.InsertY), r1.Polylines[0].Points[0]);
    }

    [SkippableFact]
    public void ArchS3_EquipmentCensus_121Of121_Decoded_LegacyInline()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(121, total);
        Assert.Equal(121, ok);
        Assert.Equal(0, fail);
        Assert.Equal(121, overlay.Equipments.Count);
        Assert.All(overlay.Equipments, r =>
        {
            Assert.Equal("TCH_EQUIPMENT", r.DxfClass);
            Assert.Single(r.Polylines);
            Assert.False(r.Polylines[0].Closed);
            Assert.Single(r.Polylines[0].Points);
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(5, g.Version);
            Assert.Equal(0.0, g.ScaleD10);
            Assert.Equal(0, g.Flags);
            Assert.Equal(1, g.NodeVersion);
            Assert.Equal(1, g.NodeFlag150);
            Assert.Equal("", g.NodeLabel);
            Assert.Equal(3, g.EquipmentVersion);
            Assert.Equal(0, g.EncryptionKey);
            Assert.Equal(0UL, g.Block3dHandle);
            Assert.NotEqual(0UL, g.Block2dHandle);
            Assert.Equal(g.InsertX, g.LocationX);
            Assert.Equal(g.InsertY, g.LocationY);
            Assert.Equal(g.InsertZ, g.LocationZ);
            Assert.True(g.AutoScale);
            Assert.InRange(g.MirrorFlags, 0, 3);
            Assert.Single(g.InsertMarker);
            Assert.Equal((g.InsertX, g.InsertY), g.InsertMarker[0]);
        });
        // d8 分布：150×72 / 100×3 / 200×46；d208：1.0×90 / 0.75×31；d218：1.0×106 / 0.5×15。
        Assert.Equal(72, geoms.Count(g => g.ScaleD8 == 150.0));
        Assert.Equal(3, geoms.Count(g => g.ScaleD8 == 100.0));
        Assert.Equal(46, geoms.Count(g => g.ScaleD8 == 200.0));
        Assert.Equal(90, geoms.Count(g => g.ScaleX == 1.0));
        Assert.Equal(31, geoms.Count(g => g.ScaleX == 0.75));
        Assert.Equal(106, geoms.Count(g => g.Field218 == 1.0));
        Assert.Equal(15, geoms.Count(g => g.Field218 == 0.5));
        Assert.Equal(75, geoms.Count(g => g.Label == "TwtSys(00000079)"));
        Assert.Equal(31, geoms.Count(g => g.Label == "TwtSys(00000080)"));
        Assert.Equal(15, geoms.Count(g => g.Label == ""));

        // 样本 #1（handle 5C61）：loc=(649.6926754495653, 99799.68651235956, 0)；block2d 0x5C64；
        // d228 为文件中的未初始化残留值（1.186087516e-07），原样解码披露。
        TchEquipmentGeom s1 = geoms[0];
        Assert.Equal("TwtSys(00000079)", s1.Label);
        Assert.Equal(0x5C64UL, s1.Block2dHandle);
        Assert.Equal(649.6926754495653, s1.InsertX, 9);
        Assert.Equal(99799.68651235956, s1.InsertY, 9);
        Assert.Equal(0.0, s1.InsertZ);
        Assert.Equal(1.0, s1.DirectionX);
        Assert.Equal(0.0, s1.DirectionY);
        Assert.Equal(1.186087516e-07, s1.Field228);
        Assert.Equal(0.33, s1.Field240);
        TchGeomRecord r1 = overlay.Equipments[0];
        Assert.Equal("5C61", r1.Handle);
        Assert.Equal((s1.InsertX, s1.InsertY), r1.Polylines[0].Points[0]);

        // 样本 #2（handle 5C74）：y=399799.68651235953。
        TchEquipmentGeom s2 = geoms[1];
        Assert.Equal(399799.68651235953, s2.InsertY, 9);
    }

    [SkippableFact]
    public void ElecTdbe02_EquipmentCensus_66Of66_Decoded_Ver6TextStream()
    {
        string? path = TarchSpecimens.ElecTdbe02();
        Skip.If(path is null, "elec-tdbe-02 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(66, total);
        Assert.Equal(66, ok);
        Assert.Equal(0, fail);
        Assert.Equal(66, overlay.Equipments.Count);
        Assert.All(overlay.Equipments, r =>
        {
            Assert.Equal("TCH_EQUIPMENT", r.DxfClass);
            Assert.Single(r.Polylines);
            Assert.False(r.Polylines[0].Closed);
            Assert.Single(r.Polylines[0].Points);
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(6, g.Version);
            Assert.Equal(100.0, g.ScaleD8);
            Assert.Equal(0.0, g.ScaleD10);
            Assert.Equal(0, g.Flags);
            Assert.Equal(1, g.NodeVersion);
            Assert.Equal(1, g.NodeFlag150);
            Assert.Equal("", g.NodeLabel);
            Assert.Equal(3, g.EquipmentVersion);
            Assert.Equal(0, g.EncryptionKey);
            Assert.Equal("TWTSYS(00000386)", g.Label);
            Assert.Equal(0x29CCUL, g.Block2dHandle);
            Assert.Equal(0x29D6UL, g.Block3dHandle);
            Assert.Equal(650.0, g.ScaleX);
            Assert.Equal(250.0, g.Field210);
            Assert.Equal(0.5, g.Field218);
            Assert.Equal(200.0, g.Field230);
            Assert.Equal(0.0, g.Field238);
            Assert.False(g.AutoScale);
            Assert.InRange(g.MirrorFlags, 0, 3);
            Assert.Equal(g.InsertX, g.LocationX);
            Assert.Equal(g.InsertY, g.LocationY);
            Assert.Equal(g.InsertZ, g.LocationZ);
            Assert.Single(g.InsertMarker);
            Assert.Equal((g.InsertX, g.InsertY), g.InsertMarker[0]);
        });
        // 镜像位实测覆盖 0/1/2。
        Assert.Contains(geoms, g => g.MirrorFlags == 0);
        Assert.Contains(geoms, g => g.MirrorFlags == 1);
        Assert.Contains(geoms, g => g.MirrorFlags == 2);
        // 文件中未初始化残留 double 原样解码披露。
        Assert.All(geoms, g =>
        {
            Assert.Equal(1.7539240873521531e+186, g.Field228);
            Assert.Equal(-1.0044616980510016e+61, g.Field240);
        });

        // 样本 #1（handle 42950）与 #2（42951）。
        TchEquipmentGeom s1 = geoms[0];
        Assert.Equal(834.2599397159647, s1.InsertX, 9);
        Assert.Equal(73149.99959025605, s1.InsertY, 9);
        Assert.Equal(0.0, s1.InsertZ);
        TchGeomRecord r1 = overlay.Equipments[0];
        Assert.Equal("42950", r1.Handle);
        Assert.Equal((s1.InsertX, s1.InsertY), r1.Polylines[0].Points[0]);
        TchEquipmentGeom s2 = geoms[1];
        Assert.Equal(12723.6834245481, s2.InsertX, 9);
        Assert.Equal(80249.99978063493, s2.InsertY, 9);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoEquipmentPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ArchS2(), "arch-s2"),
            (TarchSpecimens.ElecTdbe01(), "elec-tdbe-01"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
        {
            using var reader = new DwgReader(path!);
            var doc = reader.Read();
            int payloads = reader.TchPayloads.Items.Count(p =>
                string.Equals(p.DxfClassName, "TCH_EQUIPMENT", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_EQUIPMENT payloads={payloads}");
            Assert.True(overlay.Equipments.Count == 0, $"{label}: TCH_EQUIPMENT overlay records={overlay.Equipments.Count}");
        }
    }
}
