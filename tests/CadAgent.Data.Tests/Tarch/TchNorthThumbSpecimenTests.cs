using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_NORTHTHUMB 标本断言（Batch 13 分母）：arch-s1 1 + arch-s3 1，共 2/2 解出（北向符号文本串空，空文本记录点亮）。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchNorthThumbSpecimenTests
{
    private static (int Total, int Ok, List<TchTextRecord> Records) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0;
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_NORTHTHUMB", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            if (TchNorthThumbDecoder.Decode(p.ClassBytes, p.TextBytes) is not null) ok++;
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        List<TchTextRecord> records = overlay.Texts.Where(t => t.DxfClass == "TCH_NORTHTHUMB").ToList();
        return (total, ok, records);
    }

    [SkippableFact]
    public void ArchS1_NorthThumbCensus_1Of1_Decoded_FromV8Stream()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, records) = Scan(path!);

        Assert.Equal(1, total);
        Assert.Equal(1, ok);
        TchTextRecord rec = Assert.Single(records);
        Assert.Equal("5895", rec.Handle);
        Assert.Equal("TCH_NORTHTHUMB", rec.DxfClass);
        Assert.Equal("", rec.Text);
        Assert.Equal(100828.75, rec.X, 2);
        Assert.Equal(118414.58, rec.Y, 2);
        Assert.Equal(350.0, rec.Height, 2);
        Assert.Equal(0.0, rec.RotationRad, 3);
        Assert.Null(rec.Space);
    }

    [SkippableFact]
    public void ArchS3_NorthThumbCensus_1Of1_Decoded_FromLegacyOwn1Defaults()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, records) = Scan(path!);

        Assert.Equal(1, total);
        Assert.Equal(1, ok);
        TchTextRecord rec = Assert.Single(records);
        Assert.Equal("675E", rec.Handle);
        Assert.Equal("", rec.Text);
        Assert.Equal(58773.51, rec.X, 2);
        Assert.Equal(-24332.62, rec.Y, 2);
        Assert.Equal(700.0, rec.Height, 2);
        Assert.Equal(0.0, rec.RotationRad, 3);
        Assert.Null(rec.Space);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoNorthThumbPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ArchS2(), "arch-s2"),
            (TarchSpecimens.ElecTdbe01(), "elec-tdbe-01"),
            (TarchSpecimens.ElecTdbe02(), "elec-tdbe-02"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
            TarchSpecimenZeroAssert.AssertNone(path!, label, "TCH_NORTHTHUMB");
    }
}
