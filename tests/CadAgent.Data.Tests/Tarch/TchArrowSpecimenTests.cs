using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_ARROW 标本断言（Batch 6 分母）：3 有样标本 477/477 实例解出（arch-s2 另含 13 条 text2）+ 样本表。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchArrowSpecimenTests
{
    private static (int Total, int Ok, int Empty, int Secondary, int Fail, List<TchTextRecord> Records) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, empty = 0, secondary = 0, fail = 0;
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_ARROW", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchArrowGeom? g = TchArrowDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) { fail++; continue; }
            ok++;
            if (g.Text1.Text.Length == 0) empty++;
            if (g.Text2 is not null) secondary++;
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        List<TchTextRecord> records = overlay.Texts.Where(t => t.DxfClass == "TCH_ARROW").ToList();
        return (total, ok, empty, secondary, fail, records);
    }

    private static TchTextRecord Find(List<TchTextRecord> records, string handle) =>
        records.Single(r => string.Equals(r.Handle, handle, StringComparison.OrdinalIgnoreCase));

    [SkippableFact]
    public void ArchS1_ArrowCensus_142Of142_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, empty, secondary, fail, records) = Scan(path!);

        Assert.Equal(142, total);
        Assert.Equal(142, ok);
        Assert.Equal(0, empty);
        Assert.Equal(0, secondary);
        Assert.Equal(0, fail);
        Assert.Equal(142, records.Count);
        Assert.Equal(133, records.Count(r => r.Space is null && r.Text.Length > 0));
        Assert.Equal(4, records.Count(r => r.Space == "block:H56W4J"));
        Assert.Equal(4, records.Count(r => r.Space == "block:4RA3QH54QH54WH"));
        Assert.Equal(1, records.Count(r => r.Space == "block:G5R3QH5H"));
        Assert.All(records, r => Assert.Equal("DIM_SYMB", r.Layer));

        TchTextRecord a = Find(records, "10B");
        Assert.Equal("TCH_ARROW", a.DxfClass);
        Assert.Equal("1%%%", a.Text); // 原始存储串（CAD 百分号转义未展开，见 spec）
        Assert.Equal(197853.84, a.X, 2);
        Assert.Equal(-141910.31, a.Y, 2);
        Assert.Equal(175.0, a.Height, 1);
        Assert.Equal(0.0, a.RotationRad, 3);

        TchTextRecord b = Find(records, "262");
        Assert.Equal("1%", b.Text);
        Assert.Equal(103308.24, b.X, 2);
        Assert.Equal(293221.70, b.Y, 2);
        Assert.Equal(3.0 * Math.PI / 2.0, b.RotationRad, 3);

        TchTextRecord c = Find(records, "2D0A");
        Assert.Equal("下", c.Text);
        Assert.Equal(66697.73, c.X, 2);
        Assert.Equal(170851.09, c.Y, 2);
        Assert.Equal(3.0 * Math.PI / 2.0, c.RotationRad, 3);
    }

    [SkippableFact]
    public void ArchS2_ArrowCensus_13Of13_Decoded_WithSecondaryAndSamples()
    {
        string? path = TarchSpecimens.ArchS2();
        Skip.If(path is null, "arch-s2 标本不在场");
        var (total, ok, empty, secondary, fail, records) = Scan(path!);

        Assert.Equal(13, total);
        Assert.Equal(13, ok);
        Assert.Equal(0, empty);
        Assert.Equal(13, secondary);
        Assert.Equal(0, fail);
        Assert.Equal(26, records.Count); // 13 text1 + 13 text2(#2)
        Assert.Equal(26, records.Count(r => r.Space is null && r.Text.Length > 0));
        Assert.All(records, r => Assert.Equal("HT-A-Anno-Mark", r.Layer));

        TchTextRecord t1 = Find(records, "C62");
        Assert.Equal("0.38%", t1.Text);
        Assert.Equal(17113975.03, t1.X, 2);
        Assert.Equal(30288442.33, t1.Y, 2);
        Assert.Equal(1050.0, t1.Height, 1);
        Assert.Equal(6.254152787, t1.RotationRad, 6);

        TchTextRecord t2 = Find(records, "C62#2");
        Assert.Equal("185.21", t2.Text);
        Assert.Equal(17113648.16, t2.X, 2);
        Assert.Equal(30287903.76, t2.Y, 2);
        Assert.Equal(1050.0, t2.Height, 1);
        Assert.Equal(t1.RotationRad, t2.RotationRad, 9);

        TchTextRecord t3 = Find(records, "C6F");
        Assert.Equal("3.97%", t3.Text);
        Assert.Equal(17120321.21, t3.X, 2);
        Assert.Equal(30265375.01, t3.Y, 2);
        Assert.Equal(Math.PI / 2.0, t3.RotationRad, 3);
    }

    [SkippableFact]
    public void ArchS3_ArrowCensus_322Of322_Decoded_WithSamples()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, empty, secondary, fail, records) = Scan(path!);

        Assert.Equal(322, total);
        Assert.Equal(322, ok);
        Assert.Equal(0, empty);
        Assert.Equal(0, secondary);
        Assert.Equal(0, fail);
        Assert.Equal(322, records.Count);
        Assert.Equal(304, records.Count(r => r.Space is null && r.Text.Length > 0));
        Assert.Equal(2, records.Count(r => r.Space == "block:7E"));
        Assert.Equal(16, records.Count(r => r.Space == "block:A$C6D8E7A41"));
        Assert.All(records, r => Assert.Equal("DIM_SYMB", r.Layer));

        TchTextRecord a = Find(records, "F72");
        Assert.Equal("上2F", a.Text);
        Assert.Equal(4076.17, a.X, 2);
        Assert.Equal(13300.18, a.Y, 2);
        Assert.Equal(525.0, a.Height, 1);
        Assert.Equal(Math.PI / 2.0, a.RotationRad, 3);

        TchTextRecord b = Find(records, "12CD");
        Assert.Equal("1:20", b.Text);
        Assert.Equal(73153.18, b.X, 2);
        Assert.Equal(112857.88, b.Y, 2);
        Assert.Equal(Math.PI / 2.0, b.RotationRad, 3);

        TchTextRecord c = Find(records, "5F86");
        Assert.Equal("i=2%", c.Text);
        Assert.Equal(14617.22, c.X, 2);
        Assert.Equal(29004.68, c.Y, 2);
        Assert.Equal(700.0, c.Height, 1);
        Assert.Equal(Math.PI, c.RotationRad, 3);
        Assert.Equal("block:A$C6D8E7A41", c.Space);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoArrowPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ElecTdbe01(), "elec-tdbe-01"),
            (TarchSpecimens.ElecTdbe02(), "elec-tdbe-02"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
            TarchSpecimenZeroAssert.AssertNone(path!, label, "TCH_ARROW");
    }
}
