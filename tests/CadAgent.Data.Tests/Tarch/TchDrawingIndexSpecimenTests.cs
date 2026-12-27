using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

/// <summary>
/// TCH_DRAWINGINDEX 标本断言（Batch 9 分母）：2 有样标本 79/79 解出（arch-s1 73 索引 + 8 比例，arch-s3 6 组索引/图号）。
/// 夹具缺失跳过；在场必绿。
/// </summary>
public class TchDrawingIndexSpecimenTests
{
    private static (int Total, int Ok, int EmptyIndex, List<TchTextRecord> Records) Scan(string path)
    {
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        int total = 0, ok = 0, empty = 0;
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_DRAWINGINDEX", StringComparison.OrdinalIgnoreCase)) continue;
            total++;
            TchDrawingIndexGeom? g = TchDrawingIndexDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (g is null) continue;
            ok++;
            if (g.IndexLabel.Length == 0) empty++;
        }
        TchOverlay overlay = TchOverlayDecoder.Decode(reader.TchPayloads.Items, doc);
        List<TchTextRecord> records = overlay.Texts.Where(t => t.DxfClass == "TCH_DRAWINGINDEX").ToList();
        return (total, ok, empty, records);
    }

    private static TchTextRecord Find(List<TchTextRecord> records, string handle) =>
        records.Single(r => string.Equals(r.Handle, handle, StringComparison.OrdinalIgnoreCase));

    [SkippableFact]
    public void ArchS1_DrawingIndexCensus_73Of73_Decoded_WithIndexAndScaleRecords()
    {
        string? path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        var (total, ok, empty, records) = Scan(path!);

        Assert.Equal(73, total);
        Assert.Equal(73, ok);
        Assert.Equal(0, empty);
        Assert.Equal(81, records.Count); // 73 索引 + 8 条比例（IsDrawScale=1）(#3)
        Assert.Equal(0, records.Count(r => r.Handle.Contains("#2")));
        Assert.Equal(8, records.Count(r => r.Handle.EndsWith("#3")));
        Assert.Equal(8, records.Count(r => r.Text == "1:50"));
        Assert.Equal(0, records.Count(r => r.Text == "1:100")); // IsDrawScale=0 的不渲染比例文本
        Assert.All(records, r => Assert.Null(r.Space));

        TchTextRecord idx = Find(records, "DD8");
        Assert.Equal("TCH_DRAWINGINDEX", idx.DxfClass);
        Assert.Equal("1", idx.Text);
        Assert.Equal(126889.17, idx.X, 2);
        Assert.Equal(20938.17, idx.Y, 2);
        Assert.Equal(175.0, idx.Height, 1);
        Assert.Equal(0.0, idx.RotationRad, 3);

        TchTextRecord idx2 = Find(records, "2344");
        Assert.Equal("8", idx2.Text);
        Assert.Equal(68986.92, idx2.X, 2);
        Assert.Equal(48211.54, idx2.Y, 2);
        Assert.Equal(175.0, idx2.Height, 1);
        TchTextRecord scale = Find(records, "2344#3");
        Assert.Equal("1:50", scale.Text);
        Assert.Equal(68986.9176 + 9.0 * 50.0, scale.X, 2);
        Assert.Equal(48211.5409, scale.Y, 2);
        Assert.Equal(175.0, scale.Height, 1);
    }

    [SkippableFact]
    public void ArchS3_DrawingIndexCensus_6Of6_Decoded_WithIndexAndDrawingLabelRecords()
    {
        string? path = TarchSpecimens.ArchS3();
        Skip.If(path is null, "arch-s3 标本不在场");
        var (total, ok, empty, records) = Scan(path!);

        Assert.Equal(6, total);
        Assert.Equal(6, ok);
        Assert.Equal(0, empty);
        Assert.Equal(12, records.Count); // 6 组 索引 + 图号 #2
        Assert.Equal(6, records.Count(r => r.Handle.EndsWith("#2")));
        Assert.Equal(0, records.Count(r => r.Handle.Contains("#3"))); // IsDrawScale=0

        TchTextRecord idx = Find(records, "4555");
        Assert.Equal("TCH_DRAWINGINDEX", idx.DxfClass);
        Assert.Equal("1", idx.Text);
        Assert.Equal(-81759.98, idx.X, 2);
        Assert.Equal(13813.59, idx.Y, 2); // 中心 13533.5892 + 0.5*560
        Assert.Equal(560.0, idx.Height, 1);
        TchTextRecord drw = Find(records, "4555#2");
        Assert.Equal("A20", drw.Text);
        Assert.Equal(-81759.98, drw.X, 2);
        Assert.Equal(13253.59, drw.Y, 2); // 中心 - 0.5*560
        Assert.Equal(560.0, drw.Height, 1);

        TchTextRecord idx2 = Find(records, "455A");
        Assert.Equal("3", idx2.Text);
        TchTextRecord drw2 = Find(records, "455A#2");
        Assert.Equal("H23", drw2.Text);
        Assert.Equal(-89260.71, idx2.X, 2);
    }

    [SkippableFact]
    public void ZeroDenominatorSpecimens_HaveNoDrawingIndexPayloadOrOverlayRecords()
    {
        var zero = new (string? Path, string Label)[]
        {
            (TarchSpecimens.ArchS2(), "arch-s2"),
            (TarchSpecimens.ElecTdbe01(), "elec-tdbe-01"),
            (TarchSpecimens.ElecTdbe02(), "elec-tdbe-02"),
        };
        Skip.If(zero.Any(z => z.Path is null), "零分母标本不在场");
        foreach (var (path, label) in zero)
            TarchSpecimenZeroAssert.AssertNone(path!, label, "TCH_DRAWINGINDEX");
    }
}
