using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_WATERTANK 标本断言（Task 7 分母）：arch-s3 1/1（AC1018 legacy ver=5 内联、entityFields 2 条），
/// 平面主矩形 + 孔矩形闭合折线进入 overlay.WaterTanks；其余 4 标本零分母。
/// </summary>
public class TchWaterTankSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchWaterTankGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchWaterTankGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_WATERTANK", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchWaterTankGeom? g = TchWaterTankDecoder.Decode(p.ClassBytes, p.TextBytes, p.HandleBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ArchS3_WaterTankCensus_1Of1_Decoded_LegacyV5()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(1, total);
        Assert.Equal(1, ok);
        Assert.Equal(0, fail);
        TchGeomRecord rec = Assert.Single(overlay.WaterTanks);
        Assert.Equal("5C43", rec.Handle);
        Assert.Equal("TCH_WATERTANK", rec.DxfClass);
        Assert.Equal(2, rec.Polylines.Count);
        Assert.True(rec.Polylines[0].Closed);
        Assert.Equal(4, rec.Polylines[0].Points.Count);
        Assert.True(rec.Polylines[1].Closed);
        Assert.Equal(4, rec.Polylines[1].Points.Count);

        TchWaterTankGeom g = Assert.Single(geoms);
        Assert.Equal(5, g.Version);
        Assert.Equal(100.0, g.ScaleD8);
        Assert.Equal(0.0, g.ScaleD10);
        Assert.Equal(0, g.TbfFlags);
        Assert.Equal(2, g.OwnerVersion);
        Assert.Equal(2, g.EntityFields.Count);
        Assert.Equal(("SLEEPER_LEN", 2.1), g.EntityFields[0]);
        Assert.Equal(("TANK_ELEV", 0.0), g.EntityFields[1]);
        Assert.Equal(66549.69267447271, g.Location.X, 9);
        Assert.Equal(1294099.6865133406, g.Location.Y, 9);
        Assert.Equal(0.0, g.Location.Z);
        Assert.Equal(67299.69267447271, g.Point168.X, 9);
        Assert.Equal(1297849.6865133406, g.Point168.Y, 9);
        Assert.Equal((0.0, 0.0, 0.0), g.Point180);
        Assert.Equal((0.0, 0.0, 0.0), g.Point198);
        Assert.Equal((0.0, 0.0, 0.0), g.Point1B0);
        Assert.Equal((0.0, 0.0, 0.0), g.Point1C8);
        Assert.Equal((0.0, 0.0, 0.0), g.Point1E0);
        Assert.True(g.NeedHoleFlag1F8);
        Assert.True(g.Flag1FC);
        Assert.Equal(1, g.Shape);
        Assert.Equal(0, g.ShowType);
        Assert.Equal(9, g.Field202);
        Assert.Equal(1, g.Field203);
        Assert.Equal(1.8, g.Field208);
        Assert.Equal(0.0, g.Field210);
        Assert.Equal(0.5, g.Field218);
        Assert.Equal(0.5, g.Field220);
        Assert.Equal(2.0, g.Field228);
        Assert.Equal(8.0, g.Field230);
        Assert.Equal(2.0, g.Field238);
        Assert.Equal(4.71238898038469, g.Rotation240, 9);
        Assert.Equal(0.0, g.Field248);
        Assert.Equal(0.0, g.Field250);
        Assert.Equal(0.0, g.Field258);
        Assert.Equal(0.2, g.Field260);
        Assert.Equal(0x5C46UL, g.HardPointer268);
        Assert.Equal(0x5C47UL, g.HardPointer270);
        Assert.False(g.Flag278);
        Assert.Equal(0xFF, g.Field27C);
        Assert.Equal((0.0, 0.0, 0.0), g.Point280);
        Assert.Equal("", g.Field298);
        Assert.Equal(4, g.PlanOutline.Count);
        Assert.Equal(65549.69267447271, g.PlanOutline[0].X, 6);
        Assert.Equal(1298099.6865133406, g.PlanOutline[0].Y, 6);
        Assert.Equal(65549.69267447271, g.PlanOutline[1].X, 6);
        Assert.Equal(1290099.6865133406, g.PlanOutline[1].Y, 6);
        Assert.Equal(67549.69267447271, g.PlanOutline[2].X, 6);
        Assert.Equal(1290099.6865133406, g.PlanOutline[2].Y, 6);
        Assert.Equal(67549.69267447271, g.PlanOutline[3].X, 6);
        Assert.Equal(1298099.6865133406, g.PlanOutline[3].Y, 6);
        Assert.Equal(4, g.HoleOutline.Count);
        Assert.Equal(67049.69267447271, g.HoleOutline[0].X, 6);
        Assert.Equal(1298099.6865133406, g.HoleOutline[0].Y, 6);
        Assert.Equal(67049.69267447271, g.HoleOutline[1].X, 6);
        Assert.Equal(1297599.6865133406, g.HoleOutline[1].Y, 6);
        Assert.Equal(67549.69267447271, g.HoleOutline[2].X, 6);
        Assert.Equal(1297599.6865133406, g.HoleOutline[2].Y, 6);
        Assert.Equal(67549.69267447271, g.HoleOutline[3].X, 6);
        Assert.Equal(1298099.6865133406, g.HoleOutline[3].Y, 6);
        Assert.Equal(rec.Polylines[0].Points[0], g.PlanOutline[0]);
        Assert.Equal(rec.Polylines[1].Points[0], g.HoleOutline[0]);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoWaterTankPayloadOrOverlayRecords()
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
                string.Equals(p.DxfClassName, "TCH_WATERTANK", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_WATERTANK payloads={payloads}");
            Assert.True(overlay.WaterTanks.Count == 0, $"{label}: TCH_WATERTANK overlay records={overlay.WaterTanks.Count}");
        }
    }
}
