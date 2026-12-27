using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_SYMB_SECTION 标本断言（Batch 7 分母）：2 有样标本 4/4 实例解出（每条双端 2 记录）。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchSectionSpecimenTests
{
    private static (int Total, int Ok, int Fail, List<TchTextRecord> Records) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, fail = 0;
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_SYMB_SECTION", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            if (TchSectionDecoder.Decode(p.ClassBytes, p.TextBytes) is null) fail++; else ok++;
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        List<TchTextRecord> records = overlay.Texts.Where(t => t.DxfClass == "TCH_SYMB_SECTION").ToList();
        return (total, ok, fail, records);
    }

    private static void AssertPair(List<TchTextRecord> records, string handle, string text,
        double x1, double y1, double x2, double y2, double height)
    {
        TchTextRecord a = records.Single(r => r.Handle == handle);
        TchTextRecord b = records.Single(r => r.Handle == handle + "#2");
        Assert.Equal("TCH_SYMB_SECTION", a.DxfClass);
        Assert.Equal("DIM_SYMB", a.Layer);
        Assert.Null(a.Space);
        Assert.Equal(text, a.Text);
        Assert.Equal(x1, a.X, 2);
        Assert.Equal(y1, a.Y, 2);
        Assert.Equal(text, b.Text);
        Assert.Equal(x2, b.X, 2);
        Assert.Equal(y2, b.Y, 2);
        Assert.Equal(height, a.Height, 2);
        Assert.Equal(0.0, a.RotationRad, 3);
    }

    [SkippableFact]
    public void ArchS1_SectionCensus_3Of3_Decoded_WithTwoEndRecordsAndSamples()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, fail, records) = Scan(path!);

        Assert.Equal(3, total);
        Assert.Equal(3, ok);
        Assert.Equal(0, fail);
        Assert.Equal(6, records.Count);
        Assert.Equal(6, records.Count(r => r.Space is null && r.Text.Length > 0));

        AssertPair(records, "2085", "2", -145411.81, 213302.92, -132533.91, 213302.92, 250.0);
        AssertPair(records, "254B", "1", 78768.14, 97211.31, 78767.29, 121324.16, 250.0);
        AssertPair(records, "34C9", "1", 15025.13, 426102.90, 15025.13, 445422.33, 250.0);
    }

    [SkippableFact]
    public void ArchS3_SectionCensus_1Of1_Decoded_WithTwoEndRecordsAndSample()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, fail, records) = Scan(path!);

        Assert.Equal(1, total);
        Assert.Equal(1, ok);
        Assert.Equal(0, fail);
        Assert.Equal(2, records.Count);
        Assert.Equal(2, records.Count(r => r.Space is null && r.Text.Length > 0));

        AssertPair(records, "4D24", "1", -5762.09, 33524.69, 92158.16, 33517.22, 525.0);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoSectionPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ArchS2(), "arch-s2"),
            (TarchSpecimens.ElecTdbe01(), "elec-tdbe-01"),
            (TarchSpecimens.ElecTdbe02(), "elec-tdbe-02"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
            TarchSpecimenZeroAssert.AssertNone(path!, label, "TCH_SYMB_SECTION");
    }
}
