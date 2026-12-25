using ACadSharp.IO;

namespace CadAgent.Data.Tests.Tarch;

public class TchPayloadCaptureTests
{
    [SkippableFact]
    public void DwgReader_Captures_TchPayloads_Matching_Golden()
    {
        var path = TarchSpecimens.ElecTdbe01();
        Skip.If(path is null, "elec-tdbe-01.dwg 标本不在场");
        using var reader = new DwgReader(path);
        reader.Read();
        var golden = TarchGolden.Load("elec-tdbe-01");
        Assert.Equal(golden.MatchedTotal, reader.TchPayloads.Items.Count);
        foreach (var s in golden.Samples.Where(x => x.RawBytesLen is not null))
        {
            var rec = reader.TchPayloads.Items.Single(x => x.Handle.ToString("X") == s.Handle);
            Assert.Equal(s.DxfClass, rec.DxfClassName);
            Assert.Equal(s.RawBytesLen!.Value, rec.RawBytes.Length);   // 118F1 = 225
            Assert.NotNull(rec.LayerHandle);
            Assert.NotNull(rec.ClassBytes);
            Assert.NotEmpty(rec.ClassBytes!);
        }
    }

    [SkippableFact]
    public void DwgReader_Captures_TchPayloads_Matching_Golden_Elec02()
    {
        var path = TarchSpecimens.ElecTdbe02();
        Skip.If(path is null, "elec-tdbe-02.dwg 标本不在场");
        using var reader = new DwgReader(path);
        reader.Read();
        var golden = TarchGolden.Load("elec-tdbe-02");
        Assert.Equal(golden.MatchedTotal, reader.TchPayloads.Items.Count);
        foreach (var s in golden.Samples.Where(x => x.RawBytesLen is not null))
        {
            var rec = reader.TchPayloads.Items.Single(x => x.Handle.ToString("X") == s.Handle);
            Assert.Equal(s.DxfClass, rec.DxfClassName);
            Assert.Equal(s.RawBytesLen!.Value, rec.RawBytes.Length);   // 42950 = 280 / 42953 = 288
            Assert.NotNull(rec.LayerHandle);
            Assert.NotNull(rec.ClassBytes);
            Assert.NotEmpty(rec.ClassBytes!);
        }
    }

    [SkippableFact]
    public void DwgReader_Captures_SpaceOwnership()
    {
        var path = TarchSpecimens.ArchS1();
        Skip.If(path is null, "arch-s1 标本不在场");
        using var reader = new DwgReader(path);
        var doc = reader.Read();
        var blk = doc.BlockRecords.First(b => b.Name == "R54QA3H5");
        var inBlock = reader.TchPayloads.Items.Single(x => x.Handle == 0x1D4F);
        Assert.Equal(0, inBlock.EntityMode);
        Assert.Equal(blk.Handle, inBlock.OwnerBlockHandle);
        Assert.NotNull(inBlock.ClassBytes);
        Assert.NotEmpty(inBlock.ClassBytes!);
        Assert.NotNull(inBlock.TextBytes);
        Assert.NotEmpty(inBlock.TextBytes!);
        var model = reader.TchPayloads.Items.Single(x => x.Handle == 0x12);
        Assert.Equal(2, model.EntityMode);
        Assert.Null(model.OwnerBlockHandle);
        Assert.NotNull(model.ClassBytes);
        Assert.NotEmpty(model.ClassBytes!);
        Assert.NotNull(model.TextBytes);
        Assert.NotEmpty(model.TextBytes!);
    }
}
