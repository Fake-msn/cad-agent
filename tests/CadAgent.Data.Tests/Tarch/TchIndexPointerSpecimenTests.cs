using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_INDEXPOINTER 标本断言（Batch 10 分母）：2 有样标本 74/74 解出（arch-s1 29、arch-s3 45；共 208 条文本记录）。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchIndexPointerSpecimenTests
{
    private static (int Total, int Ok, List<TchTextRecord> Records) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0;
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_INDEXPOINTER", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            if (TchIndexPointerDecoder.Decode(p.ClassBytes, p.TextBytes) is not null) ok++;
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        List<TchTextRecord> records = overlay.Texts.Where(t => t.DxfClass == "TCH_INDEXPOINTER").ToList();
        return (total, ok, records);
    }

    private static TchTextRecord Find(List<TchTextRecord> records, string handle) =>
        records.Single(r => string.Equals(r.Handle, handle, StringComparison.OrdinalIgnoreCase));

    [SkippableFact]
    public void ArchS1_IndexPointerCensus_29Of29_Decoded_WithUpDownAndIndexGroups()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, records) = Scan(path!);

        Assert.Equal(29, total);
        Assert.Equal(29, ok);
        Assert.Equal(82, records.Count); // 29 主记录：12 Up + 12 Down + 29 Index + 29 Drawing
        Assert.Equal(29, records.Select(r => r.Handle.Split('#')[0]).Distinct().Count());
        Assert.Equal(53, records.Count(r => r.Handle.Contains('#')));
        Assert.Equal(16, records.Count(r => r.Space is not null)); // #22-29 共 8 条块内 → 16 文本记录

        TchTextRecord up = Find(records, "16B");
        Assert.Equal("TCH_INDEXPOINTER", up.DxfClass);
        Assert.Equal("自助洗车棚排水沟", up.Text);
        Assert.Equal(-138951.34, up.X, 2);
        Assert.Equal(-22439.77, up.Y, 2);
        Assert.Equal(175.0, up.Height, 1);
        TchTextRecord down = Find(records, "16B#2");
        Assert.Equal("参国标24J306", down.Text);
        Assert.Equal(-22789.77, down.Y, 2);
        TchTextRecord idx = Find(records, "16B#3");
        Assert.Equal("2", idx.Text);
        Assert.Equal(-22527.27, idx.Y, 2);
        TchTextRecord drw = Find(records, "16B#4");
        Assert.Equal("3-25", drw.Text);
        Assert.Equal(-22702.27, drw.Y, 2);

        // 无 Up/Down 的纯索引记录（pidx=1）：仅 INDEX/DRAWING 两条
        TchTextRecord idx2 = Find(records, "5888");
        Assert.Equal("1", idx2.Text);
        Assert.Equal(172785.97, idx2.X, 2);
        Assert.Equal(224436.67, idx2.Y, 2);
        Assert.Equal(350.0, idx2.Height, 1);
        TchTextRecord drw2 = Find(records, "5888#2");
        Assert.Equal("D01", drw2.Text);
        Assert.Equal(224086.67, drw2.Y, 2);
        Assert.DoesNotContain(records, r => r.Handle == "5888#3");
    }

    [SkippableFact]
    public void ArchS3_IndexPointerCensus_45Of45_Decoded_WithUpDownListsAndBlockRecords()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, records) = Scan(path!);

        Assert.Equal(45, total);
        Assert.Equal(45, ok);
        Assert.Equal(126, records.Count); // 45 主记录：14 Up + 14 Down + 45 Index + 45 Drawing + 4 子索引对(8)
        Assert.Equal(45, records.Select(r => r.Handle.Split('#')[0]).Distinct().Count());
        Assert.Equal(81, records.Count(r => r.Handle.Contains('#')));
        Assert.Equal(14, records.Count(r => r.Text == "参西南18J812"));
        Assert.Equal(4, records.Count(r => r.Text == "5a"));
        Assert.Equal(5, records.Count(r => r.Text == "4")); // 4 条子图号 + 1 条基础索引 "4"（#39）

        TchTextRecord up = Find(records, "4D44");
        Assert.Equal("散水暗沟", up.Text);
        Assert.Equal(78064.36, up.X, 2);
        Assert.Equal(113682.56, up.Y, 2);
        Assert.Equal(350.0, up.Height, 1);
        TchTextRecord down = Find(records, "4D44#2");
        Assert.Equal("参西南18J812", down.Text);
        Assert.Equal(112982.56, down.Y, 2);
        TchTextRecord idx = Find(records, "4D44#3");
        Assert.Equal("5", idx.Text);
        Assert.Equal(113507.56, idx.Y, 2);
        TchTextRecord drw = Find(records, "4D44#4");
        Assert.Equal("7", drw.Text);
        Assert.Equal(113157.56, drw.Y, 2);
        TchTextRecord subIdx = Find(records, "4D44#5");
        Assert.Equal("5a", subIdx.Text);
        Assert.Equal(79064.36, subIdx.X, 2);
        Assert.Equal(113507.56, subIdx.Y, 2);
        TchTextRecord subDrw = Find(records, "4D44#6");
        Assert.Equal("4", subDrw.Text);
        Assert.Equal(79064.36, subDrw.X, 2);
        Assert.Equal(113157.56, subDrw.Y, 2);

        // 块内记录（em=0 owner=19665）：d8=200 → 字高 700、Space 非空
        TchTextRecord blkIdx = Find(records, "692A");
        Assert.Equal("3", blkIdx.Text);
        Assert.Equal(43521.72, blkIdx.X, 2);
        Assert.Equal(87399.83, blkIdx.Y, 2);
        Assert.Equal(700.0, blkIdx.Height, 1);
        Assert.NotNull(blkIdx.Space);
        TchTextRecord blkDrw = Find(records, "692A#2");
        Assert.Equal("DT01", blkDrw.Text);
        Assert.Equal(86699.83, blkDrw.Y, 2);
        Assert.NotNull(blkDrw.Space);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoIndexPointerPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ArchS2(), "arch-s2"),
            (TarchSpecimens.ElecTdbe01(), "elec-tdbe-01"),
            (TarchSpecimens.ElecTdbe02(), "elec-tdbe-02"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
            TarchSpecimenZeroAssert.AssertNone(path!, label, "TCH_INDEXPOINTER");
    }
}
