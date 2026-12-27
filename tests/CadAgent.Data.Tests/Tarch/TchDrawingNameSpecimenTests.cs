using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_DRAWINGNAME 标本断言（Batch 3 分母）：5 标本 81/81 全量解出 + 样本表逐值。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchDrawingNameSpecimenTests
{
    private static (int Total, int Ok, int Empty, int OverlayTotal, List<TchTextRecord> Records) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, empty = 0;
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_DRAWINGNAME", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchTextGeom? g = TchDrawingNameDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) continue;
            ok++;
            if (g.Text.Length == 0) empty++;
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        List<TchTextRecord> records = overlay.Texts.Where(t => t.DxfClass == "TCH_DRAWINGNAME").ToList();
        return (total, ok, empty, records.Count, records);
    }

    private static void AssertSample(
        List<TchTextRecord> records, string handle, string expectedText, double x, double y, double height,
        double expectedRotation = 0.0, string? layer = null, string? space = null)
    {
        TchTextRecord rec = records.Single(r => string.Equals(r.Handle, handle, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("TCH_DRAWINGNAME", rec.DxfClass);
        Assert.Equal(expectedText, rec.Text);
        Assert.Equal(x, rec.X, 1);
        Assert.Equal(y, rec.Y, 1);
        Assert.Equal(height, rec.Height, 1);
        Assert.Equal(expectedRotation, rec.RotationRad, 3);
        Assert.Equal(space, rec.Space);
        if (layer is not null) Assert.Equal(layer, rec.Layer);
    }

    [SkippableFact]
    public void ArchS1_DrawingNameCensus_32Of32_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, empty, overlayTotal, records) = Scan(path!);

        Assert.Equal(32, total);
        Assert.Equal(32, ok);
        Assert.Equal(0, empty);
        Assert.Equal(32, overlayTotal);
        Assert.Equal(32, records.Count(r => r.Space is null && r.Text.Length > 0));
        AssertSample(records, "DEB", "DT-1 剖面图", 22383.16, 125498.67, 350.0, 0.0, "A-ANNO-SYMB");
        AssertSample(records, "1170", "卫生间1-2大样图", -46630.99, 58639.98, 350.0, 0.0, "A-ANNO-SYMB");
        AssertSample(records, "1EF5", "1#自助洗车棚1-D轴~1-A轴立面图", 61839.61, -147669.748, 700.0);
    }

    [SkippableFact]
    public void ArchS2_DrawingNameCensus_1Of1_Decoded_WithSample()
    {
        string? path = TarchSpecimens.ArchS2();
        Skip.If(path is null, "arch-s2 标本不在场");
        var (total, ok, empty, overlayTotal, records) = Scan(path!);

        Assert.Equal(1, total);
        Assert.Equal(1, ok);
        Assert.Equal(0, empty);
        Assert.Equal(1, overlayTotal);
        Assert.Equal(1, records.Count(r => r.Space is null && r.Text.Length > 0));
        AssertSample(records, "C88", "总平面图", 17063132.60, 30127671.46, 3500.0, 5.766721769, "HT-A-Dims-Symb");
    }

    [SkippableFact]
    public void ArchS3_DrawingNameCensus_14Of14_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, empty, overlayTotal, records) = Scan(path!);

        Assert.Equal(14, total);
        Assert.Equal(14, ok);
        Assert.Equal(0, empty);
        Assert.Equal(14, overlayTotal);
        Assert.Equal(14, records.Count(r => r.Space is null && r.Text.Length > 0));
        AssertSample(records, "2F8", "防火分区示意图", -17711.77, -74100.87, 1400.0, 0.0, "A-ANNO-SYMB");
        AssertSample(records, "2FC", "一层平面图", 47300.23, -24175.33, 1400.0);
    }

    [SkippableFact]
    public void ElecTdbe01_DrawingNameCensus_33Of33_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ElecTdbe01();
        Skip.If(path is null, "elec-tdbe-01 标本不在场");
        var (total, ok, empty, overlayTotal, records) = Scan(path!);

        Assert.Equal(33, total);
        Assert.Equal(33, ok);
        Assert.Equal(0, empty);
        Assert.Equal(33, overlayTotal);
        Assert.Equal(33, records.Count(r => r.Space is null && r.Text.Length > 0));
        AssertSample(records, "118F1", "地下室A区防火分区一火灾报警及消防联动系统图",
            10115.24, 202420.34, 700.0, 0.0, "TEL_SYMB");
        AssertSample(records, "11C07", "地下室B区防火分区一火灾报警及消防联动系统图",
            261714.91, 237405.89, 700.0);
    }

    [SkippableFact]
    public void ElecTdbe02_DrawingNameCensus_1Of1_Decoded_WithSample()
    {
        string? path = TarchSpecimens.ElecTdbe02();
        Skip.If(path is null, "elec-tdbe-02 标本不在场");
        var (total, ok, empty, overlayTotal, records) = Scan(path!);

        Assert.Equal(1, total);
        Assert.Equal(1, ok);
        Assert.Equal(0, empty);
        Assert.Equal(1, overlayTotal);
        Assert.Equal(0, records.Count(r => r.Space is null && r.Text.Length > 0)); // 该条在块内
        AssertSample(records, "58EC4", "A区地下室接地平面图", 130661.97, -144482.84, 3500.0,
            0.0, "TEL_SYMB", "block:A$C08235AA1");
    }
}
