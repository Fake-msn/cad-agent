using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_ELEVATION 标本断言（Batch 4 分母）：3 有样标本 601/601 全量解出 + 样本表逐值。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchElevationSpecimenTests
{
    private static (int Total, int Ok, int Empty, int OverlayTotal, List<TchTextRecord> Records) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, empty = 0;
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_ELEVATION", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchTextGeom? g = TchElevationDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) continue;
            ok++;
            if (g.Text.Length == 0) empty++;
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        List<TchTextRecord> records = overlay.Texts.Where(t => t.DxfClass == "TCH_ELEVATION").ToList();
        return (total, ok, empty, records.Count, records);
    }

    private static void AssertSample(
        List<TchTextRecord> records, string handle, string expectedText, double x, double y, double height,
        double expectedRotation = 0.0, string? layer = null)
    {
        TchTextRecord rec = records.Single(r => string.Equals(r.Handle, handle, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("TCH_ELEVATION", rec.DxfClass);
        Assert.Equal(expectedText, rec.Text);
        Assert.Equal(x, rec.X, 2);
        Assert.Equal(y, rec.Y, 2);
        Assert.Equal(height, rec.Height, 1);
        Assert.Equal(expectedRotation, rec.RotationRad, 3);
        Assert.Null(rec.Space);
        if (layer is not null) Assert.Equal(layer, rec.Layer);
    }

    [SkippableFact]
    public void ArchS1_ElevationCensus_320Of320_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, empty, overlayTotal, records) = Scan(path!);

        Assert.Equal(320, total);
        Assert.Equal(320, ok);
        Assert.Equal(0, empty);
        Assert.Equal(320, overlayTotal);
        Assert.Equal(309, records.Count(r => r.Space is null && r.Text.Length > 0)); // 模型空间渲染口径
        Assert.Equal(4, records.Count(r => r.Space == "block:H56W4J"));
        Assert.Equal(7, records.Count(r => r.Space == "block:4RA3QH54QH54WH"));
        Assert.Equal(0, records.Count(r => r.RotationRad > 1e-6));
        AssertSample(records, "183", "5.5&结构", -144643.65, -4528.98, 175.0, 0.0, "DIM_ELEV");
        AssertSample(records, "201", "12.7&装饰铝板", 281150.02, 98360.61, 175.0, 0.0, "A-ANN0-ELEV");
        AssertSample(records, "263", "12.6&结构", 293510.44, 103040.79, 175.0);
    }

    [SkippableFact]
    public void ArchS2_ElevationCensus_23Of23_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ArchS2();
        Skip.If(path is null, "arch-s2 标本不在场");
        var (total, ok, empty, overlayTotal, records) = Scan(path!);

        Assert.Equal(23, total);
        Assert.Equal(23, ok);
        Assert.Equal(0, empty);
        Assert.Equal(23, overlayTotal);
        Assert.Equal(22, records.Count(r => r.Space is null && r.Text.Length > 0));
        Assert.Equal(1, records.Count(r => r.Space == "block:A$C2EC40264"));
        Assert.All(records, r => Assert.Equal(5.766721769, r.RotationRad, 3)); // 布局旋转 330.4°
        AssertSample(records, "C5C", "513.50", 17018198.64, 30190613.71, 1050.0,
            5.766721769, "HT-A-Anno-Elev");
        AssertSample(records, "C5E", "512.5", 17046543.48, 30328999.76, 1050.0, 5.766721769);
        AssertSample(records, "C5F", "511.8", 17204874.97, 30232904.38, 1050.0, 5.766721769);
    }

    [SkippableFact]
    public void ArchS3_ElevationCensus_258Of258_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, empty, overlayTotal, records) = Scan(path!);

        Assert.Equal(258, total);
        Assert.Equal(258, ok);
        Assert.Equal(0, empty);
        Assert.Equal(258, overlayTotal);
        Assert.Equal(238, records.Count(r => r.Space is null && r.Text.Length > 0));
        Assert.Equal(20, records.Count(r => r.Space == "block:A$C26C3740B"));
        Assert.Equal(0, records.Count(r => r.RotationRad > 1e-6));
        AssertSample(records, "10D1", "12.000", 53870.91, 575290.62, 700.0, 0.0, "A-ANN0-ELEV");
        AssertSample(records, "10D5", "18.000&结构", 54210.55, 875320.97, 700.0);
        AssertSample(records, "173C", "-6.200&结构/-5.200&建筑", 11927.99, -292016.12, 350.0);
        AssertSample(records, "1816", "-6.700&结构/-6.400&建筑", 65304.71, -296038.00, 350.0);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoElevationPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ElecTdbe01(), "elec-tdbe-01"),
            (TarchSpecimens.ElecTdbe02(), "elec-tdbe-02"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
            TarchSpecimenZeroAssert.AssertNone(path!, label, "TCH_ELEVATION");
    }
}
