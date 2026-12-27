using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_COORD 标本断言（Batch 12 分母）：arch-s2 15/15 解出（每条坐标标注 X/Y 两条文本记录）。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchCoordSpecimenTests
{
    private static (int Total, int Ok, List<TchTextRecord> Records) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0;
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_COORD", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            if (TchCoordDecoder.Decode(p.ClassBytes, p.TextBytes) is not null) ok++;
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        List<TchTextRecord> records = overlay.Texts.Where(t => t.DxfClass == "TCH_COORD").ToList();
        return (total, ok, records);
    }

    private static TchTextRecord Find(List<TchTextRecord> records, string handle) =>
        records.Single(r => string.Equals(r.Handle, handle, StringComparison.OrdinalIgnoreCase));

    [SkippableFact]
    public void ArchS2_CoordCensus_15Of15_Decoded_WithXYTexts()
    {
        string? path = TarchSpecimens.ArchS2();
        Skip.If(path is null, "arch-s2 标本不在场");
        var (total, ok, records) = Scan(path!);

        Assert.Equal(15, total);
        Assert.Equal(15, ok);
        Assert.Equal(30, records.Count);
        Assert.Equal(15, records.Select(r => r.Handle.Split('#')[0]).Distinct().Count());
        Assert.Equal(2, records.Count(r => r.Space is not null)); // 仅 #15 块内 → 2 条文本
        Assert.Equal(28, records.Count(r => r.Space is null));

        TchTextRecord x = Find(records, "A20");
        Assert.Equal("TCH_COORD", x.DxfClass);
        Assert.Equal("X=17065.629", x.Text);
        Assert.Equal(17068909.94, x.X, 2);
        Assert.Equal(30286250.86, x.Y, 2);
        Assert.Equal(1050.0, x.Height, 1);
        Assert.Equal(5.766721769, x.RotationRad, 3);
        Assert.Null(x.Space);
        TchTextRecord y = Find(records, "A20#2");
        Assert.Equal("Y=30280.211", y.Text);
        Assert.Equal(17068909.94, y.X, 2);
        Assert.Equal(30285200.86, y.Y, 2);

        TchTextRecord x2 = Find(records, "A23");
        Assert.Equal("X=17078.004", x2.Text);
        TchTextRecord y2 = Find(records, "A23#2");
        Assert.Equal("Y=30283.321", y2.Text);
        Assert.Equal(17077046.98, x2.X, 2);
        Assert.Equal(30287340.19, x2.Y, 2);

        // 块内记录（em=0 owner=6952，d8=0.3 → 字高 3.5*0.3=1.05）
        TchTextRecord blkX = Find(records, "1B4C");
        Assert.Equal("X=17065.629", blkX.Text);
        Assert.Equal(13.96, blkX.X, 2);
        Assert.Equal(8.45, blkX.Y, 2);
        Assert.Equal(1.05, blkX.Height, 3);
        Assert.Equal(5.766721769, blkX.RotationRad, 3);
        Assert.NotNull(blkX.Space);
        TchTextRecord blkY = Find(records, "1B4C#2");
        Assert.Equal("Y=30280.211", blkY.Text);
        Assert.Equal(13.96, blkY.X, 2);
        Assert.Equal(7.40, blkY.Y, 2); // 拐点 7.925 − 0.5×1.05
        Assert.Equal(1.05, blkY.Height, 3);
        Assert.Equal(blkX.Y - blkX.Height, blkY.Y, 3);
        Assert.NotNull(blkY.Space);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoCoordPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ArchS1(), "arch-s1"),
            (TarchSpecimens.ArchS3(), "arch-s3"),
            (TarchSpecimens.ElecTdbe01(), "elec-tdbe-01"),
            (TarchSpecimens.ElecTdbe02(), "elec-tdbe-02"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
            TarchSpecimenZeroAssert.AssertNone(path!, label, "TCH_COORD");
    }
}
