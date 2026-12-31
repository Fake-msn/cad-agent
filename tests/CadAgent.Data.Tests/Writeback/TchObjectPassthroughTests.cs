using ACadSharp;
using ACadSharp.IO;
using ACadSharp.Objects;
using CadAgent.Data.Tests.Tarch;
using CadAgent.Data.Writeback;
using Xunit;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// 写侧无写出实现的对象（VisualStyle）走「原始字节直通」：
/// 读侧按对象句柄捕获对象数据区原始字节 + 句柄流位长（MC），写侧原样写回，
/// 字典条目引用与对象句柄均保持；门禁② 对象层按「类型|句柄|名称」严格对账（不再登记放行）。
/// </summary>
public class TchObjectPassthroughTests
{
    private static string TempCopy(string src)
    {
        string dst = Path.Combine(Path.GetTempPath(), $"tch-passthru-src-{Guid.NewGuid():N}.dwg");
        File.Copy(src, dst);
        return dst;
    }

    private static string TempOut() =>
        Path.Combine(Path.GetTempPath(), $"tch-passthru-out-{Guid.NewGuid():N}.dwg");

    private static (CadDocument Doc, IReadOnlyList<TchRawPayload> RawObjects) ReadWithRaw(string path)
    {
        using var reader = new DwgReader(path);
        reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
        CadDocument doc = reader.Read();
        return (doc, reader.RawObjects.ToList());
    }

    [SkippableFact]
    public void Read_S3_CapturesVisualStyleRawPayloads_OnlyForPassthroughClasses()
    {
        string? src = TarchSpecimens.ArchS3();
        Skip.If(src is null, "标本不在场");

        (CadDocument doc, IReadOnlyList<TchRawPayload> rawObjects) = ReadWithRaw(src!);

        Assert.NotEmpty(rawObjects);
        Assert.All(rawObjects, p => Assert.Equal("VISUALSTYLE", p.DxfClassName, StringComparer.OrdinalIgnoreCase));
        Assert.All(rawObjects, p => Assert.NotNull(p.RawBytes));
        Assert.All(rawObjects, p => Assert.NotEmpty(p.RawBytes!));

        HashSet<ulong> styleHandles = DwgWriteDropPolicy.AllObjects(doc)
            .OfType<VisualStyle>().Select(v => v.Handle).ToHashSet();
        Assert.All(rawObjects, p => Assert.Contains(p.Handle, styleHandles));
        Assert.Equal(styleHandles.Count, rawObjects.Count);
    }

    [SkippableFact]
    public void WriteIdentity_S3_PreservesVisualStyles_Verbatim_WithNoRegisteredLoss()
    {
        string? src = TarchSpecimens.ArchS3();
        Skip.If(src is null, "标本不在场");
        string tmpSrc = TempCopy(src!), tmpOut = TempOut();
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);

            Assert.True(outcome.Ok, outcome.Reason);
            Assert.Empty(outcome.Dropped); // 视觉样式不再丢 → 无登记放行项

            (CadDocument srcDoc, IReadOnlyList<TchRawPayload> srcRaw) = ReadWithRaw(tmpSrc);
            (CadDocument outDoc, IReadOnlyList<TchRawPayload> outRaw) = ReadWithRaw(tmpOut);

            var srcStyles = DwgWriteDropPolicy.AllObjects(srcDoc).OfType<VisualStyle>().Select(v => v.Handle).ToHashSet();
            var outStyles = DwgWriteDropPolicy.AllObjects(outDoc).OfType<VisualStyle>().Select(v => v.Handle).ToHashSet();
            Assert.Equal(srcStyles, outStyles);
            Assert.NotEmpty(srcStyles);

            var sourceByHandle = srcRaw.ToDictionary(p => p.Handle);
            var outputByHandle = outRaw.ToDictionary(p => p.Handle);
            foreach (KeyValuePair<ulong, TchRawPayload> kv in sourceByHandle)
            {
                Assert.True(outputByHandle.ContainsKey(kv.Key), $"输出缺视觉样式原始载荷 {kv.Key:X}");
                Assert.Equal(kv.Value.RawBytes, outputByHandle[kv.Key].RawBytes);
            }
        }
        finally
        {
            File.Delete(tmpSrc);
            File.Delete(tmpOut);
        }
    }

    [SkippableFact]
    public void WriteIdentity_S1_PreservesAllVisualStyles_WithNoRegisteredLoss()
    {
        string? src = TarchSpecimens.ArchS1();
        Skip.If(src is null, "标本不在场");
        string tmpSrc = TempCopy(src!), tmpOut = TempOut();
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(tmpSrc, tmpOut);

            Assert.True(outcome.Ok, outcome.Reason);
            Assert.Empty(outcome.Dropped);

            (CadDocument srcDoc, _) = ReadWithRaw(tmpSrc);
            (CadDocument outDoc, _) = ReadWithRaw(tmpOut);
            var srcStyles = DwgWriteDropPolicy.AllObjects(srcDoc).OfType<VisualStyle>().Select(v => v.Handle).ToHashSet();
            var outStyles = DwgWriteDropPolicy.AllObjects(outDoc).OfType<VisualStyle>().Select(v => v.Handle).ToHashSet();
            Assert.Equal(srcStyles, outStyles);
            Assert.True(srcStyles.Count >= 1);
        }
        finally
        {
            File.Delete(tmpSrc);
            File.Delete(tmpOut);
        }
    }
}
