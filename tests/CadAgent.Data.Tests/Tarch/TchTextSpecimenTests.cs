using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_TEXT 标本断言（spec §2.1 分母）：5 标本全量解出率 + 样本表逐值。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchTextSpecimenTests
{
    private static (int Total, int Ok, int Empty, List<TchTextRecord> OverlayTexts) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, empty = 0;
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_TEXT", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchTextGeom? g = TchTextDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) continue;
            ok++;
            if (g.Text.Length == 0) empty++;
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        return (total, ok, empty, overlay.Texts.Where(t => t.DxfClass == "TCH_TEXT").ToList());
    }

    private static void AssertSample(
        List<TchTextRecord> texts, string handle, string expectedText, double x, double y, double height,
        double? rotation = null, string? layer = null)
    {
        TchTextRecord rec = texts.Single(t => string.Equals(t.Handle, handle, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("TCH_TEXT", rec.DxfClass);
        Assert.Equal(expectedText, rec.Text);
        Assert.Equal(x, rec.X, 1);
        Assert.Equal(y, rec.Y, 1);
        Assert.Equal(height, rec.Height, 1);
        Assert.Null(rec.Space);
        if (rotation is double rot) Assert.Equal(rot, rec.RotationRad, 3);
        if (layer is not null) Assert.Equal(layer, rec.Layer);
    }

    [SkippableFact]
    public void ArchS1_TextCensus_240Of240_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, empty, texts) = Scan(path!);

        Assert.Equal(240, total);
        Assert.Equal(240, ok);
        Assert.Equal(7, empty);
        Assert.Equal(240, texts.Count);
        AssertSample(texts, "17B", "详幕施", 12802.52, -131569.99, 1400.0, rotation: 0.0);
        AssertSample(texts, "182", "不保温不上人屋面", -5155.82, -143917.89, 175.0);
    }

    [SkippableFact]
    public void ArchS2_TextCensus_43Of43_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ArchS2();
        Skip.If(path is null, "arch-s2 标本不在场");
        var (total, ok, empty, texts) = Scan(path!);

        Assert.Equal(43, total);
        Assert.Equal(43, ok);
        Assert.Equal(1, empty);
        AssertSample(texts, "A15", "丰   安   路", 17144625.43, 30263046.84, 4320.0, rotation: 5.766721769);
        AssertSample(texts, "10", "", 59366.52, 53135.64, 250.0);
    }

    [SkippableFact]
    public void ArchS3_TextCensus_506Of506_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, empty, texts) = Scan(path!);

        Assert.Equal(506, total);
        Assert.Equal(506, ok);
        Assert.Equal(1, empty);
        AssertSample(texts, "276", "消防控制室", 81827.90, 20947.25, 350.0);
        AssertSample(texts, "277", "配套用房", 81464.75, 35424.09, 350.0);
    }

    [SkippableFact]
    public void ElecTdbe01_TextCensus_48Of48_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ElecTdbe01();
        Skip.If(path is null, "elec-tdbe-01 标本不在场");
        var (total, ok, empty, texts) = Scan(path!);

        Assert.Equal(48, total);
        Assert.Equal(48, ok);
        Assert.Equal(1, empty);
        Assert.Equal(19, texts.Count(t => t.Space is null && t.Text.Length > 0)); // 模型空间非空渲染口径
        AssertSample(texts, "1551C", "液位显示仪", 181201.52, 226204.89, 175.0, rotation: 0.0, layer: "TEL_TEXT");
        AssertSample(texts, "10197A8", "弱电系统图（一）", -273215.90, 203081.94, 500.0);
    }

    [SkippableFact]
    public void ElecTdbe02_TextCensus_45Of45_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ElecTdbe02();
        Skip.If(path is null, "elec-tdbe-02 标本不在场");
        var (total, ok, empty, texts) = Scan(path!);

        Assert.Equal(45, total);
        Assert.Equal(45, ok);
        Assert.Equal(0, empty);
        AssertSample(texts, "5931F", "柴油发电机房接地见详图", -63441.49, 141077.74, 350.0);
    }
}
