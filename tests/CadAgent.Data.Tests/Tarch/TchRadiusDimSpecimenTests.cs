using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_RADIUSDIM 标本断言（Batch 8 分母）：arch-s3 85/85 解出并生成默认半径文本。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchRadiusDimSpecimenTests
{
    private static (int Total, int Ok, int Empty, int Fail, List<TchTextRecord> Records) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, empty = 0, fail = 0;
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_RADIUSDIM", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchTextGeom? g = TchRadiusDimDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) { fail++; continue; }
            ok++;
            if (g.Text.Length == 0) empty++;
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        List<TchTextRecord> records = overlay.Texts.Where(t => t.DxfClass == "TCH_RADIUSDIM").ToList();
        return (total, ok, empty, fail, records);
    }

    [SkippableFact]
    public void ArchS3_RadiusDimCensus_85Of85_Decoded_WithGeneratedTextsAndSamples()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, empty, fail, records) = Scan(path!);

        Assert.Equal(85, total);
        Assert.Equal(85, ok);
        Assert.Equal(0, empty);
        Assert.Equal(0, fail);
        Assert.Equal(85, records.Count);
        Assert.Equal(20, records.Count(r => r.Space is null && r.Text.Length > 0));
        Assert.Equal(65, records.Count(r => r.Space is not null));
        Assert.All(records, r => Assert.Equal("A-ANNO-DIMS", r.Layer));

        Assert.Equal(20, records.Count(r => r.Text == "R9000"));
        Assert.Equal(1, records.Count(r => r.Text == "R10200"));
        Assert.Equal(32, records.Count(r => r.Text == "R13000"));
        Assert.Equal(32, records.Count(r => r.Text == "R16500"));

        TchTextRecord a = records.Single(r => r.Handle == "1651");
        Assert.Equal("TCH_RADIUSDIM", a.DxfClass);
        Assert.Null(a.Space);
        Assert.Equal("R9000", a.Text);
        Assert.Equal(79962.41, a.X, 2);
        Assert.Equal(4010.59, a.Y, 2);
        Assert.Equal(450.0, a.Height, 2);
        Assert.Equal(5.4369, a.RotationRad, 4);

        TchTextRecord b = records.Single(r => r.Handle == "1653");
        Assert.Null(b.Space);
        Assert.Equal("R9000", b.Text);
        Assert.Equal(80698.89, b.X, 2);
        Assert.Equal(108586.63, b.Y, 2);
        Assert.Equal(300.0, b.Height, 2);
        Assert.Equal(0.8463, b.RotationRad, 4);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoRadiusDimPayloadOrOverlayRecords()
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
            TarchSpecimenZeroAssert.AssertNone(path!, label, "TCH_RADIUSDIM");
    }
}
