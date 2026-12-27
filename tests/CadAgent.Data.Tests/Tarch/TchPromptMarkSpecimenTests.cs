using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_ERRORMSG 标本断言（Batch 13 分母）：arch-s3 1 + elec-tdbe-02 1，共 2/2 解出（均块内，文本 重合的墙体）。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchPromptMarkSpecimenTests
{
    private static (int Total, int Ok, List<TchTextRecord> Records) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0;
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_ERRORMSG", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            if (TchPromptMarkDecoder.Decode(p.ClassBytes, p.TextBytes) is not null) ok++;
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        List<TchTextRecord> records = overlay.Texts.Where(t => t.DxfClass == "TCH_ERRORMSG").ToList();
        return (total, ok, records);
    }

    [SkippableFact]
    public void ArchS3_ErrorMsgCensus_1Of1_Decoded_WithTextAndPosition()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, records) = Scan(path!);

        Assert.Equal(1, total);
        Assert.Equal(1, ok);
        TchTextRecord rec = Assert.Single(records);
        Assert.Equal("5D3D", rec.Handle);
        Assert.Equal("TCH_ERRORMSG", rec.DxfClass);
        Assert.Equal("重合的墙体", rec.Text);
        Assert.Equal(15799.69, rec.X, 2);
        Assert.Equal(41199.69, rec.Y, 2);
        Assert.Equal(525.0, rec.Height, 2);
        Assert.Equal(0.0, rec.RotationRad, 3);
        Assert.NotNull(rec.Space);
    }

    [SkippableFact]
    public void ElecTdbe02_ErrorMsgCensus_1Of1_Decoded_FromV6TextStream()
    {
        string? path = TarchSpecimens.ElecTdbe02();
        Skip.If(path is null, "elec-tdbe-02 标本不在场");
        var (total, ok, records) = Scan(path!);

        Assert.Equal(1, total);
        Assert.Equal(1, ok);
        TchTextRecord rec = Assert.Single(records);
        Assert.Equal("42B0F", rec.Handle);
        Assert.Equal("重合的墙体", rec.Text);
        Assert.Equal(28749.91, rec.X, 2);
        Assert.Equal(-52511.98, rec.Y, 2);
        Assert.Equal(875.0, rec.Height, 2);
        Assert.NotNull(rec.Space);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoErrorMsgPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ArchS1(), "arch-s1"),
            (TarchSpecimens.ArchS2(), "arch-s2"),
            (TarchSpecimens.ElecTdbe01(), "elec-tdbe-01"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
            TarchSpecimenZeroAssert.AssertNone(path!, label, "TCH_ERRORMSG");
    }
}
