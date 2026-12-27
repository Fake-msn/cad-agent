using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_AXIS_LABEL 标本断言（Batch 11 分母）：2 有样标本 22/22 解出（arch-s1 20→53 标签，arch-s3 2→21 标签）。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchAxisLabelSpecimenTests
{
    private static (int Total, int Ok, List<TchTextRecord> Records) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0;
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_AXIS_LABEL", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            if (TchAxisLabelDecoder.Decode(p.ClassBytes, p.TextBytes) is not null) ok++;
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        List<TchTextRecord> records = overlay.Texts.Where(t => t.DxfClass == "TCH_AXIS_LABEL").ToList();
        return (total, ok, records);
    }

    private static TchTextRecord Find(List<TchTextRecord> records, string handle) =>
        records.Single(r => string.Equals(r.Handle, handle, StringComparison.OrdinalIgnoreCase));

    [SkippableFact]
    public void ArchS1_AxisLabelCensus_20Of20_Decoded_WithEvenlySpacedLabels()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, records) = Scan(path!);

        Assert.Equal(20, total);
        Assert.Equal(20, ok);
        Assert.Equal(53, records.Count);
        Assert.Equal(20, records.Select(r => r.Handle.Split('#')[0]).Distinct().Count());

        // 单标签：中点
        TchTextRecord single = Find(records, "1C8F");
        Assert.Equal("TCH_AXIS_LABEL", single.DxfClass);
        Assert.Equal("1-A", single.Text);
        Assert.Equal(92982.94, single.X, 2);
        Assert.Equal(112150.71, single.Y, 2);
        Assert.Equal(175.0, single.Height, 1);
        Assert.Null(single.Space);
        // 多标签：沿 p160→p178 均匀（5 标签 A..E）
        TchTextRecord a = Find(records, "1CA6");
        Assert.Equal("A", a.Text);
        Assert.Equal(63707.94, a.X, 2);
        Assert.Equal(96642.35, a.Y, 2);
        TchTextRecord b = Find(records, "1CA6#2");
        Assert.Equal("B", b.Text);
        Assert.Equal(63707.94, b.X, 2);
        Assert.Equal(102216.13, b.Y, 2);
        TchTextRecord e = Find(records, "1CA6#5");
        Assert.Equal("E", e.Text);
        Assert.Equal(118937.49, e.Y, 2);
        // 块内记录（em=0 owner=7492）：Space 非空
        TchTextRecord blk = Find(records, "1D53");
        Assert.Equal("2-A", blk.Text);
        Assert.Equal(-224558.16, blk.X, 2);
        Assert.Equal(342128.87, blk.Y, 2);
        Assert.NotNull(blk.Space);
    }

    [SkippableFact]
    public void ArchS3_AxisLabelCensus_2Of2_Decoded_WithBlockLabels()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, records) = Scan(path!);

        Assert.Equal(2, total);
        Assert.Equal(2, ok);
        Assert.Equal(21, records.Count);
        Assert.Equal(2, records.Select(r => r.Handle.Split('#')[0]).Distinct().Count());

        TchTextRecord first = Find(records, "51");
        Assert.Equal("TCH_AXIS_LABEL", first.DxfClass);
        Assert.Equal("1", first.Text);
        Assert.Equal(-0.31, first.X, 2);
        Assert.Equal(121199.69, first.Y, 2);
        Assert.Equal(700.0, first.Height, 1);
        Assert.NotNull(first.Space);
        TchTextRecord last = Find(records, "51#10");
        Assert.Equal("9", last.Text);
        Assert.Equal(-0.31, last.X, 2);
        Assert.Equal(-10000.31, last.Y, 2);
        TchTextRecord mid = Find(records, "51#3");
        Assert.Equal("1/2", mid.Text);

        TchTextRecord alpha = Find(records, "61");
        Assert.Equal("A", alpha.Text);
        Assert.Equal(94199.69, alpha.X, 2);
        Assert.Equal(-0.31, alpha.Y, 2);
        TchTextRecord j = Find(records, "61#11");
        Assert.Equal("J", j.Text);
        Assert.Equal(-10000.31, j.X, 2);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoAxisLabelPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ArchS2(), "arch-s2"),
            (TarchSpecimens.ElecTdbe01(), "elec-tdbe-01"),
            (TarchSpecimens.ElecTdbe02(), "elec-tdbe-02"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
            TarchSpecimenZeroAssert.AssertNone(path!, label, "TCH_AXIS_LABEL");
    }
}
