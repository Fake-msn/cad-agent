using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_MTEXT 标本断言（Batch 5 分母）：3 有样标本 37/37 全量解出 + 样本表（长说明断言前缀/长度/行数）。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchMTextSpecimenTests
{
    private static (int Total, int Ok, int Empty, int OverlayTotal, List<TchTextRecord> Records) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, empty = 0;
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_MTEXT", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchTextGeom? g = TchMTextDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) continue;
            ok++;
            if (g.Text.Length == 0) empty++;
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        List<TchTextRecord> records = overlay.Texts.Where(t => t.DxfClass == "TCH_MTEXT").ToList();
        return (total, ok, empty, records.Count, records);
    }

    private static TchTextRecord Find(List<TchTextRecord> records, string handle) =>
        records.Single(r => string.Equals(r.Handle, handle, StringComparison.OrdinalIgnoreCase));

    [SkippableFact]
    public void ArchS1_MTextCensus_3Of3_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, empty, overlayTotal, records) = Scan(path!);

        Assert.Equal(3, total);
        Assert.Equal(3, ok);
        Assert.Equal(0, empty);
        Assert.Equal(3, overlayTotal);
        Assert.Equal(3, records.Count(r => r.Space is null && r.Text.Length > 0));
        Assert.All(records, r => Assert.Equal("A-Text", r.Layer));

        TchTextRecord rec = Find(records, "2D3");
        Assert.Equal("TCH_MTEXT", rec.DxfClass);
        Assert.Null(rec.Space);
        Assert.StartsWith("注：1.墙厚未注明者为200或100厚.", rec.Text);
        Assert.Contains("轻钢雨棚详专业厂家设计", rec.Text);
        Assert.Equal(602, rec.Text.Length);
        Assert.Equal(15, rec.Text.Split('\n').Length);
        Assert.Equal(116427.88, rec.X, 2);
        Assert.Equal(254437.99, rec.Y, 2);
        Assert.Equal(252.0, rec.Height, 2);
        Assert.Equal(0.0, rec.RotationRad, 3);
    }

    [SkippableFact]
    public void ArchS3_MTextCensus_33Of33_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, empty, overlayTotal, records) = Scan(path!);

        Assert.Equal(33, total);
        Assert.Equal(33, ok);
        Assert.Equal(0, empty);
        Assert.Equal(33, overlayTotal);
        Assert.Equal(0, records.Count(r => r.Space is null && r.Text.Length > 0)); // 全部在块内，渲染跳过
        Assert.Equal(32, records.Count(r => r.Space == "block:A$C6D8E7A41"));
        Assert.Equal(1, records.Count(r => r.Space == "block:A-XSM"));

        TchTextRecord note = Find(records, "455D");
        Assert.StartsWith("注：1.墙厚未注明者为200或100厚.", note.Text);
        Assert.Equal(648, note.Text.Length);
        Assert.Equal(16, note.Text.Split('\n').Length);
        Assert.Equal(-92555.50, note.X, 1);
        Assert.Equal(30504.27, note.Y, 1);
        Assert.Equal(840.0, note.Height, 2);
        Assert.Equal("A-Text", note.Layer);
        Assert.Equal("block:A-XSM", note.Space);

        TchTextRecord pv1 = Find(records, "64FF");
        Assert.Equal("24.509(光伏完成面)", pv1.Text);
        Assert.Equal(14594.83, pv1.X, 1);
        Assert.Equal(36467.24, pv1.Y, 1);
        Assert.Equal(700.0, pv1.Height, 2);
        Assert.Equal("PUB_TEXT", pv1.Layer);
        Assert.Equal("block:A$C6D8E7A41", pv1.Space);

        TchTextRecord pv2 = Find(records, "6503");
        Assert.Equal("24.300(光伏完成面)", pv2.Text);
        Assert.Equal(8861.41, pv2.X, 1);
        Assert.Equal(27328.42, pv2.Y, 1);
    }

    [SkippableFact]
    public void ElecTdbe01_MTextCensus_1Of1_Decoded_WithSample()
    {
        string? path = TarchSpecimens.ElecTdbe01();
        Skip.If(path is null, "elec-tdbe-01.dwg 标本不在场");
        var (total, ok, empty, overlayTotal, records) = Scan(path!);

        Assert.Equal(1, total);
        Assert.Equal(1, ok);
        Assert.Equal(0, empty);
        Assert.Equal(1, overlayTotal);
        Assert.Equal(1, records.Count(r => r.Space is null && r.Text.Length > 0));

        TchTextRecord rec = Find(records, "1020B34");
        Assert.Equal("TCH_MTEXT", rec.DxfClass);
        Assert.Null(rec.Space);
        Assert.StartsWith("说明：\r\n1.视频安防监控系统", rec.Text);
        Assert.Equal(629, rec.Text.Length);
        Assert.Equal(17, rec.Text.Split('\n').Length);
        Assert.Equal(-309410.43, rec.X, 2);
        Assert.Equal(242797.95, rec.Y, 2);
        Assert.Equal(646.66, rec.Height, 2);
        Assert.Equal(0.0, rec.RotationRad, 3);
        Assert.Equal("_ACM-E-CCTV-AANO", rec.Layer);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoMTextPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ArchS2(), "arch-s2"),
            (TarchSpecimens.ElecTdbe02(), "elec-tdbe-02"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
            TarchSpecimenZeroAssert.AssertNone(path!, label, "TCH_MTEXT");
    }
}
