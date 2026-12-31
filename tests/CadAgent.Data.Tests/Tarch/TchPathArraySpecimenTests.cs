using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_PATH_ARRAY 标本断言（Task 6 分母）：arch-s1 3/3（AC1027 stream ver=10、polyOwn=1、arrOwn=3）、
/// arch-s2 9/9（AC1018 legacy ver=5、polyOwn=0、arrOwn=2）共 12/12 解出；路径折线（TGGePoly2D 顶点）进入
/// overlay.PathArrays；块引用阵列未重建（披露）。
/// </summary>
public class TchPathArraySpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchPathArrayGeom> Geoms, TchOverlay Overlay) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        var geoms = new List<TchPathArrayGeom>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_PATH_ARRAY", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchPathArrayGeom? g = TchPathArrayDecoder.Decode(p.ClassBytes, p.TextBytes, p.HandleBytes);
            if (g is null) fail++; else { ok++; geoms.Add(g); }
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, fail, geoms, overlay);
    }

    [SkippableFact]
    public void ArchS1_PathArrayCensus_3Of3_Decoded_V10Stream()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(3, total);
        Assert.Equal(3, ok);
        Assert.Equal(0, fail);
        Assert.Equal(3, overlay.PathArrays.Count);
        Assert.All(overlay.PathArrays, r =>
        {
            Assert.Equal("TCH_PATH_ARRAY", r.DxfClass);
            Assert.Single(r.Polylines);
            Assert.False(r.Polylines[0].Closed);
            Assert.Equal(2, r.Polylines[0].Points.Count);
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(10, g.Version);
            Assert.Equal(50.0, g.ScaleD8);
            Assert.Equal(0.0, g.ScaleD10);
            Assert.Equal(1, g.TbfFlags);
            Assert.Equal("{B57091A6-F071-40A1-90B5-CF05B09C431A}", g.LayoutGuid);
            Assert.Equal("{2143F26C-50DE-40D1-8DC1-33A8F24F5E74}", g.BaseGuid);
            Assert.Equal(1, g.PolyOwner);
            Assert.Equal(0x11, g.PolyKeyVersion);
            Assert.Equal(3, g.ArrayOwner);
            Assert.Equal(0x11, g.ArrayKeyVersion);
            Assert.Equal(0UL, g.BindSoftPointer);
            Assert.Equal(0x26BAUL, g.Block2dHandle);
            Assert.Equal(0, g.PolyFlag);
            Assert.Equal((0.0, 0.0, 1.0), (g.VectorX, g.VectorY, g.VectorZ));
            Assert.Equal(120.0, g.Field208);
            Assert.Equal(0, g.Flags218);
            Assert.Equal(1.0, g.Field210);
            Assert.Equal(2, g.Vertices.Count);
            Assert.All(g.Vertices, v => Assert.Equal(0.0, v.Bulge));
            Assert.All(g.Vertices, v => Assert.Equal(0.0, v.Z));
        });

        // 样本 #1（handle 3507）：path v0=(405526.1474907928, 41827.707772545284) → v1=(409926.1474907928, 41827.707772545284)。
        TchPathArrayGeom s1 = geoms[0];
        Assert.Equal(405526.1474907928, s1.Vertices[0].X, 6);
        Assert.Equal(41827.707772545284, s1.Vertices[0].Y, 6);
        Assert.Equal(409926.1474907928, s1.Vertices[1].X, 6);
        Assert.Equal(41827.707772545284, s1.Vertices[1].Y, 6);
        TchGeomRecord r1 = overlay.PathArrays[0];
        Assert.Equal("3507", r1.Handle);
        Assert.Equal((405526.1474907928, 41827.707772545284), r1.Polylines[0].Points[0]);
        Assert.Equal((409926.1474907928, 41827.707772545284), r1.Polylines[0].Points[1]);

        // 样本 #2（3508）/ #3（3509）坐标。
        Assert.Equal(412626.1474907781, geoms[1].Vertices[0].X, 6);
        Assert.Equal(414641.7202188333, geoms[1].Vertices[1].X, 6);
        Assert.Equal(401690.2625492511, geoms[2].Vertices[0].X, 6);
        Assert.Equal(404126.1474907928, geoms[2].Vertices[1].X, 6);
    }

    [SkippableFact]
    public void ArchS2_PathArrayCensus_9Of9_Decoded_LegacyV5()
    {
        string? path = TarchSpecimens.ArchS2();
        Skip.If(path is null, "arch-s2 标本不在场");
        var (total, ok, fail, geoms, overlay) = Scan(path!);

        Assert.Equal(9, total);
        Assert.Equal(9, ok);
        Assert.Equal(0, fail);
        Assert.Equal(9, overlay.PathArrays.Count);
        Assert.All(overlay.PathArrays, r =>
        {
            Assert.Equal("TCH_PATH_ARRAY", r.DxfClass);
            Assert.Single(r.Polylines);
            Assert.False(r.Polylines[0].Closed);
        });
        Assert.All(geoms, g =>
        {
            Assert.Equal(5, g.Version);
            Assert.Equal(0.0, g.ScaleD10);
            Assert.Equal(1, g.TbfFlags);
            Assert.Null(g.LayoutGuid);
            Assert.Null(g.BaseGuid);
            Assert.Equal(0, g.PolyOwner);
            Assert.Equal(0, g.PolyKeyVersion);
            Assert.Equal(2, g.ArrayOwner);
            Assert.Equal(0, g.ArrayKeyVersion);
            Assert.Equal(0UL, g.BindSoftPointer);
            Assert.NotEqual(0UL, g.Block2dHandle);
            Assert.Equal(0, g.PolyFlag);
            Assert.Equal((0.0, 0.0, 1.0), (g.VectorX, g.VectorY, g.VectorZ));
            Assert.Equal(1.0, g.Field210);
            Assert.All(g.Vertices, v => Assert.Equal(0.0, v.Bulge));
            Assert.All(g.Vertices, v => Assert.Equal(0.0, v.Z));
        });
        // d8 分布：500×8 / 1×1（块内 1B47）；字段 208：0.3×4 / 0.5×5；flags218：8×8 / 4×1。
        Assert.Equal(8, geoms.Count(g => g.ScaleD8 == 500.0));
        Assert.Equal(1, geoms.Count(g => g.ScaleD8 == 1.0));
        Assert.Equal(4, geoms.Count(g => g.Field208 == 0.3));
        Assert.Equal(5, geoms.Count(g => g.Field208 == 0.5));
        Assert.Equal(8, geoms.Count(g => g.Flags218 == 8));
        Assert.Equal(1, geoms.Count(g => g.Flags218 == 4));
        // 块引用句柄 +0x200：0x0A4A×4 / 0x0D16×5。
        Assert.Equal(4, geoms.Count(g => g.Block2dHandle == 0x0A4AUL));
        Assert.Equal(5, geoms.Count(g => g.Block2dHandle == 0x0D16UL));
        // 顶点数分布：2×6 / 3×1 / 4×1 / 6×1。
        Assert.Equal(6, geoms.Count(g => g.Vertices.Count == 2));
        Assert.Equal(1, geoms.Count(g => g.Vertices.Count == 3));
        Assert.Equal(1, geoms.Count(g => g.Vertices.Count == 4));
        Assert.Equal(1, geoms.Count(g => g.Vertices.Count == 6));

        // 样本 #1（handle A49）：v0=(17009186.01285471, 30179603.118775792) → v1=(17022876.84042319, 30203711.97327969)。
        TchPathArrayGeom s1 = geoms[0];
        Assert.Equal(0x0A4AUL, s1.Block2dHandle);
        Assert.Equal(0.3, s1.Field208);
        Assert.Equal(17009186.01285471, s1.Vertices[0].X, 6);
        Assert.Equal(30179603.118775792, s1.Vertices[0].Y, 6);
        Assert.Equal(17022876.84042319, s1.Vertices[1].X, 6);
        Assert.Equal(30203711.97327969, s1.Vertices[1].Y, 6);
        TchGeomRecord r1 = overlay.PathArrays[0];
        Assert.Equal("A49", r1.Handle);
        Assert.Equal((17009186.01285471, 30179603.118775792), r1.Polylines[0].Points[0]);
        Assert.Equal((17022876.84042319, 30203711.97327969), r1.Polylines[0].Points[1]);

        // 块内样本 1B47（EntityMode=0、owner=6952）：坐标局部 + flags218=4 + d208=0.5 + Space 非 null（block:…）。
        TchPathArrayGeom blockScoped = geoms[^1];
        Assert.Equal(0x0D16UL, blockScoped.Block2dHandle);
        Assert.Equal(4, blockScoped.Flags218);
        Assert.Equal(0.5, blockScoped.Field208);
        Assert.Equal(3.0521322820859496, blockScoped.Vertices[0].X, 9);
        Assert.Equal(-0.24724818766844692, blockScoped.Vertices[0].Y, 9);
        Assert.Equal(9.915272489022755, blockScoped.Vertices[1].X, 9);
        Assert.Equal(-4.144657296674268, blockScoped.Vertices[1].Y, 9);
        TchGeomRecord rBlock = overlay.PathArrays[^1];
        Assert.Equal("1B47", rBlock.Handle);
        Assert.NotNull(rBlock.Space);
        Assert.StartsWith("block:", rBlock.Space);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoPathArrayPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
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
                string.Equals(p.DxfClassName, "TCH_PATH_ARRAY", StringComparison.OrdinalIgnoreCase));
            TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
            Assert.True(payloads == 0, $"{label}: TCH_PATH_ARRAY payloads={payloads}");
            Assert.True(overlay.PathArrays.Count == 0, $"{label}: TCH_PATH_ARRAY overlay records={overlay.PathArrays.Count}");
        }
    }
}
