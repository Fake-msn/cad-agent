using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_MULTILEADER 标本断言（Batch 2 分母）：5 标本 741/741 全量解出 + 样本表逐值。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchMultiLeaderSpecimenTests
{
    private static (int Total, int Ok, int Empty, int OverlayTotal, List<TchTextRecord> Records) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, empty = 0;
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_MULTILEADER", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchTextGeom? g = TchMultiLeaderDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) continue;
            ok++;
            if (g.Text.Length == 0) empty++;
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        List<TchTextRecord> records = overlay.Texts.Where(t => t.DxfClass == "TCH_MULTILEADER").ToList();
        return (total, ok, empty, records.Count, records);
    }

    private static void AssertSample(
        List<TchTextRecord> records, string handle, string expectedText, double x, double y, double height,
        double expectedRotation = 0.0, string? layer = null)
    {
        TchTextRecord rec = records.Single(r => string.Equals(r.Handle, handle, StringComparison.OrdinalIgnoreCase));
        Assert.Equal("TCH_MULTILEADER", rec.DxfClass);
        Assert.Equal(expectedText, rec.Text);
        Assert.Equal(x, rec.X, 1);
        Assert.Equal(y, rec.Y, 1);
        Assert.Equal(height, rec.Height, 1);
        Assert.Equal(expectedRotation, rec.RotationRad, 3);
        Assert.Null(rec.Space);
        if (layer is not null) Assert.Equal(layer, rec.Layer);
    }

    [SkippableFact]
    public void ArchS1_MultiLeaderCensus_166Of166_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, empty, overlayTotal, records) = Scan(path!);

        Assert.Equal(166, total);
        Assert.Equal(166, ok);
        Assert.Equal(0, empty);
        Assert.Equal(166, overlayTotal);
        Assert.Equal(162, records.Count(r => r.Space is null && r.Text.Length > 0)); // 模型空间渲染口径
        AssertSample(records, "170", "消防救援窗", 184576.98, 119028.16, 175.0);
        AssertSample(records, "173", "消防救援窗", 84576.98, 119028.16, 175.0);
        AssertSample(records, "174", "结构斜梁", 175134.68, 217320.95, 350.0);
    }

    [SkippableFact]
    public void ArchS2_MultiLeaderCensus_17Of17_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ArchS2();
        Skip.If(path is null, "arch-s2 标本不在场");
        var (total, ok, empty, overlayTotal, records) = Scan(path!);

        Assert.Equal(17, total);
        Assert.Equal(17, ok);
        Assert.Equal(0, empty);
        Assert.Equal(17, overlayTotal);
        Assert.Equal(17, records.Count(r => r.Space is null && r.Text.Length > 0));
        Assert.All(records, r => Assert.Equal(5.766721769, r.RotationRad, 3)); // 布局旋转 330.4°
        AssertSample(records, "24", "无障碍停车位", 17051916.76, 30154605.10, 1400.0, 5.766721769);
        AssertSample(records, "29", "无障碍停车位", 17099741.86, 30127305.57, 1400.0, 5.766721769);
    }

    [SkippableFact]
    public void ArchS3_MultiLeaderCensus_340Of340_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, empty, overlayTotal, records) = Scan(path!);

        Assert.Equal(340, total);
        Assert.Equal(340, ok);
        Assert.Equal(0, empty);
        Assert.Equal(340, overlayTotal);
        Assert.Equal(302, records.Count(r => r.Space is null && r.Text.Length > 0));
        Assert.Equal(3, records.Count(r => r.RotationRad > 1e-6)); // 3 条布局旋转 270°
        Assert.All(records.Where(r => r.RotationRad > 1e-6),
            r => Assert.Equal(3.0 * Math.PI / 2.0, r.RotationRad, 3));
        AssertSample(records, "11AA", "消防取水口", 26274.78, -310962.17, 350.0);
        AssertSample(records, "12CE", "平坡出入口", 35901.83, -3436.93, 350.0);
    }

    [SkippableFact]
    public void ElecTdbe01_MultiLeaderCensus_28Of28_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ElecTdbe01();
        Skip.If(path is null, "elec-tdbe-01 标本不在场");
        var (total, ok, empty, overlayTotal, records) = Scan(path!);

        Assert.Equal(28, total);
        Assert.Equal(28, ok);
        Assert.Equal(0, empty);
        Assert.Equal(28, overlayTotal);
        Assert.Equal(28, records.Count(r => r.Space is null && r.Text.Length > 0));
        AssertSample(records, "11931",
            "DC24V电源线，ZNRV-2X2.5-JDG20-WC.CC 余同\n火灾报警总线，ZNRVS-2X1.5-JDG20-WC.CC 余同",
            1287.76, 220971.92, 350.0, layer: "TEL_LEAD");
        AssertSample(records, "11C47",
            "DC24V电源线，ZNRV-2X2.5-JDG20-WC.CC 余同\n火灾报警总线，ZNRVS-2X1.5-JDG20-WC.CC 余同",
            252887.43, 255957.47, 350.0);
    }

    [SkippableFact]
    public void ElecTdbe02_MultiLeaderCensus_190Of190_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ElecTdbe02();
        Skip.If(path is null, "elec-tdbe-02 标本不在场");
        var (total, ok, empty, overlayTotal, records) = Scan(path!);

        Assert.Equal(190, total);
        Assert.Equal(190, ok);
        Assert.Equal(0, empty);
        Assert.Equal(190, overlayTotal);
        Assert.Equal(104, records.Count(r => r.Space is null && r.Text.Length > 0));
        AssertSample(records, "59254", "接地线：热镀锌扁钢25X4,H=0.3m\n沿墙明敷，余同",
            -160480.12, 142553.20, 525.0);
        AssertSample(records, "59270", "LEB   H=0.3m与主筋采用\n-40x5热镀锌扁钢焊接连通详15D502",
            -163900.00, 139949.54, 525.0);
    }
}
