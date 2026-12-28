using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_LINESTAIR 标本断言（Batch 22 分母）：2 有样标本 53/53 实例解出
/// （arch-s1 8、arch-s3 45；arch-s2/elec-tdbe-01/02 0），楼梯侧边/踏步/折断符号线段进入 overlay.LineStairs。
/// </summary>
public class TchLineStairSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchLineStairGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchLineStairGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_LINESTAIR", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchLineStairGeom? g = TchLineStairDecoder.Decode(p.ClassBytes, p.TextBytes, null);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ArchS1_LineStairCensus_8Of8_Decoded_StreamContainer()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(8, total);
        Assert.Equal(8, ok);
        Assert.Equal(0, fail);
        Assert.Equal(8, overlay.LineStairs.Count);
        Assert.All(overlay.LineStairs, r => Assert.Equal("TCH_LINESTAIR", r.DxfClass));
        Assert.All(overlay.LineStairs, r => Assert.Null(r.Space));
        Assert.Equal(5, geoms.Count(g => g.TwoDFlag == 1));
        Assert.Equal(3, geoms.Count(g => g.TwoDFlag == 3));
        Assert.All(geoms, g =>
        {
            Assert.Equal(10, g.Version);
            Assert.Equal(4, g.StairOwn);
            Assert.Equal(3, g.LineOwn);
            Assert.True(g.StepNum is 9 or 10);
            Assert.Equal(5u, g.Flags190);
            Assert.False(g.IsAscent);
            Assert.True(g.HasSlant);
            Assert.Equal(260.0, g.StepWidth);
            Assert.True(g.StairWidth > 0);
            Assert.True(g.Segments.Count >= 11);
            Assert.All(g.Segments, s =>
            {
                Assert.Equal(2, s.Count);
                Assert.All(s, p => Assert.True(double.IsFinite(p.X) && double.IsFinite(p.Y)));
            });
        });

        TchLineStairGeom s2D08 = geoms[0];
        Assert.Equal(65974.2825051881, s2D08.OriginX, 6);
        Assert.Equal(168631.15673008517, s2D08.OriginY, 6);
        Assert.Equal(1500.03, s2D08.OriginZ, 6);
        Assert.Equal(0.0, s2D08.Rotation);
        Assert.Equal(9, s2D08.StepNum);
        Assert.Equal(11, s2D08.Segments.Count);
        Assert.Equal(67374.2825051876, s2D08.Segments[1][0].X, 6); // origin.x + stairWidth
        Assert.Equal(170711.15673008517, s2D08.Segments[0][1].Y, 6); // origin.y + 260*8

        TchLineStairGeom s2D63 = geoms.Single(g => g.TwoDFlag == 3 && Math.Abs(g.OriginX - 59786.5014367519) < 1e-6);
        Assert.Equal(3.141592653589793, s2D63.Rotation, 9);
        Assert.Equal(23, s2D63.Segments.Count);
    }

    [SkippableFact]
    public void ArchS3_LineStairCensus_45Of45_Decoded_LegacyContainer()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(45, total);
        Assert.Equal(45, ok);
        Assert.Equal(0, fail);
        Assert.Equal(45, overlay.LineStairs.Count);
        Assert.All(overlay.LineStairs, r => Assert.Equal("TCH_LINESTAIR", r.DxfClass));
        Assert.All(overlay.LineStairs, r => Assert.Null(r.Space));
        Assert.Equal(31, geoms.Count(g => g.TwoDFlag == 1));
        Assert.Equal(14, geoms.Count(g => g.TwoDFlag == 3));
        Assert.All(geoms, g =>
        {
            Assert.Equal(5, g.Version);
            Assert.Equal(3, g.StairOwn);
            Assert.Equal(2, g.LineOwn);
            Assert.Equal(5u, g.Flags190);
            Assert.False(g.IsAscent);
            Assert.True(g.StepNum >= 6);
            Assert.Equal(260.0, g.StepWidth);
            Assert.True(g.Segments.Count >= 8);
            Assert.All(g.Segments, s => Assert.Equal(2, s.Count));
        });

        TchLineStairGeom sample = geoms[0];
        Assert.Equal(18799.9658398959, sample.OriginX, 6);
        Assert.Equal(997339.6865133371, sample.OriginY, 6);
        Assert.Equal(3.1415926535899756, sample.Rotation, 9);
        Assert.Equal(10, sample.StepNum);
        Assert.Equal(12, sample.Segments.Count);
        Assert.Equal(18799.9658398959, sample.Segments[0][0].X, 3);
        Assert.Equal(997339.6865133371, sample.Segments[0][0].Y, 3);
        // rotation=π：perp=(0,-1)，side0 end=(x, y-2340)
        Assert.Equal(18799.9658398959, sample.Segments[0][1].X, 3);
        Assert.Equal(994999.6865133371, sample.Segments[0][1].Y, 3);

        TchLineStairGeom breakStair = geoms.Single(g => g.TwoDFlag == 3
            && Math.Abs(g.OriginX - 18799.965839895893) < 1e-6
            && Math.Abs(g.OriginY - 397339.3730266752) < 1e-6);
        Assert.Equal(0.3427090612784673, breakStair.BreakStart, 9);
        Assert.Equal(0.6572909387215327, breakStair.BreakEnd, 9);
        Assert.Equal(23, breakStair.Segments.Count);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoLineStairPayloadOrOverlayRecords()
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
                string.Equals(p.DxfClassName, "TCH_LINESTAIR", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_LINESTAIR payloads={payloads}");
            Assert.True(overlay.LineStairs.Count == 0, $"{label}: TCH_LINESTAIR overlay records={overlay.LineStairs.Count}");
        }
    }
}
