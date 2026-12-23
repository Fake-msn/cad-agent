// 天正位流解码端到端 golden 对拍（T9 收口）
// 钉死 TarchDecodeService.DecodeFile 全链（捕获→解码→组装）对 vendor 金标的样本级/总量级一致：
// 计数对拍、类分布对拍（金标样本口径）、逐 handle TextItems 包含（collection assert）、
// rawBytesLen 长度口径（R-9：金标是唯一长度基准）。标本只读、缺标本显式跳过不假装。
//
// R-2 裁定：elec-tdbe-02 文本断言一律大小写不敏感（金标 TWTSYS(00000386)，用
// Contains(..., StringComparison.OrdinalIgnoreCase)）。
// 截断金标（arch-s1/s3，matchedTotal=2000 为采集截断上限）：总量只断言下界，不断言精确总数。

using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tarch;

namespace CadAgent.Data.Tests.Tarch;

public class TarchDecodeEndToEndTests
{
    [SkippableFact]
    public void ElecTdbe01_Decode_Vs_Golden()
    {
        var specimen = TarchSpecimens.ElecTdbe01();
        Skip.If(specimen is null, "elec-tdbe-01 标本不在场");
        var records = TarchDecodeService.DecodeFile(specimen!);
        var golden = TarchGolden.Load("elec-tdbe-01");

        // 计数对拍：非截断金标精确一致（matchedTotal=205）。
        Assert.Equal(205, records.Count);
        Assert.Equal(golden.MatchedTotal, records.Count);

        // 类分布对拍（金标样本口径）：golden Samples 按 DxfClass 分组计数
        // （TCH_DRAWINGNAME/TCH_MULTILEADER 等）== 我方输出同句柄子集的分组计数。
        var goldenHandles = golden.Samples.Select(s => s.Handle).ToHashSet(StringComparer.Ordinal);
        var expectedDist = golden.Samples.GroupBy(s => s.DxfClass)
            .OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => (Class: g.Key, Count: g.Count())).ToList();
        var actualDist = records.Where(r => goldenHandles.Contains(r.Handle))
            .GroupBy(r => r.DxfClass)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (Class: (string?)g.Key, Count: g.Count())).ToList();
        Assert.Equal(expectedDist, actualDist);

        // 逐 handle 样本级对拍：句柄在场、类/长度口径一致、金标 TextItems 全含于我方
        // （collection assert——如 "地下室A区防火分区一火灾报警及消防联动系统图"/"1:100"）。
        AssertSampleLevel(records, golden);
    }

    [SkippableFact]
    public void ElecTdbe02_Decode_Vs_Golden()
    {
        var specimen = TarchSpecimens.ElecTdbe02();
        Skip.If(specimen is null, "elec-tdbe-02 标本不在场");
        var records = TarchDecodeService.DecodeFile(specimen!);
        var golden = TarchGolden.Load("elec-tdbe-02");

        // 计数对拍：非截断金标精确一致（matchedTotal=342）。
        Assert.Equal(342, records.Count);
        Assert.Equal(golden.MatchedTotal, records.Count);

        // TCH_EQUIPMENT 在场且文本含 TwtSys(...)（R-2：大小写不敏感——金标 TWTSYS(00000386)）。
        var equipment = records.Where(r => r.DxfClass == "TCH_EQUIPMENT").ToList();
        Assert.NotEmpty(equipment);
        Assert.Contains(equipment,
            r => r.TextItems.Any(t => t.Contains("TWTSYS(", StringComparison.OrdinalIgnoreCase)));

        // 逐 handle 样本级对拍（金标样本全为 TCH_EQUIPMENT）：文本包含大小写不敏感（R-2）。
        var byHandle = IndexByHandle(records);
        foreach (var s in golden.Samples)
        {
            Assert.True(byHandle.TryGetValue(s.Handle, out var rec),
                $"金标样本句柄 {s.Handle} 不在我方解码输出");
            if (s.DxfClass is not null) Assert.Equal(s.DxfClass, rec!.DxfClass);
            if (s.RawBytesLen is not null) Assert.Equal(s.RawBytesLen, rec!.RawBytesLen);
            // 金标 label/tarchKind 逐值对拍（R-2：本样本文本断言大小写不敏感；金标 label 全空
            // 时不造断言）。
            if (s.Label is not null)
                Assert.True(rec!.Label is not null && string.Equals(s.Label, rec.Label, StringComparison.OrdinalIgnoreCase),
                    $"句柄 {s.Handle} Label 不合金标：want {s.Label}, got {rec!.Label}");
            if (s.TarchKind is not null) Assert.Equal(s.TarchKind, rec!.Kind.ToString());
            foreach (var t in s.TextItems)
            {
                Assert.True(rec!.TextItems.Any(x => x.Equals(t, StringComparison.OrdinalIgnoreCase)),
                    $"句柄 {s.Handle} TextItems 缺金标文本（大小写不敏感）: {t}");
            }
        }
    }

    [SkippableFact]
    public void ArchS1_Decode_Vs_Golden()
    {
        var specimen = TarchSpecimens.ArchS1();
        Skip.If(specimen is null, "arch-s1 标本不在场");
        var records = TarchDecodeService.DecodeFile(specimen!);
        var golden = TarchGolden.Load("arch-s1");

        // 截断金标（matchedTotal=2000、Truncated=true）：总量只做下界，不断言精确总数。
        Assert.True(records.Count >= golden.MatchedTotal,
            $"解码计数 {records.Count} 低于金标截断下限 {golden.MatchedTotal}");
        AssertSampleLevel(records, golden);
    }

    [SkippableFact]
    public void ArchS2_Decode_Vs_Golden()
    {
        var specimen = TarchSpecimens.ArchS2();
        Skip.If(specimen is null, "arch-s2 标本不在场");
        var records = TarchDecodeService.DecodeFile(specimen!);
        var golden = TarchGolden.Load("arch-s2");

        // 非截断金标（matchedTotal=121、Truncated=false）：精确计数对拍。
        Assert.False(golden.Truncated);
        Assert.Equal(golden.MatchedTotal, records.Count);
        AssertSampleLevel(records, golden);
    }

    [SkippableFact]
    public void ArchS3_Decode_Vs_Golden()
    {
        var specimen = TarchSpecimens.ArchS3();
        Skip.If(specimen is null, "arch-s3 标本不在场");
        var records = TarchDecodeService.DecodeFile(specimen!);
        var golden = TarchGolden.Load("arch-s3");

        // 截断金标（matchedTotal=2000、Truncated=true）：总量只做下界，不断言精确总数。
        Assert.True(records.Count >= golden.MatchedTotal,
            $"解码计数 {records.Count} 低于金标截断下限 {golden.MatchedTotal}");
        AssertSampleLevel(records, golden);
    }

    /// <summary>
    /// 样本级诚实对拍（truncated 金标唯一口径）：逐金标样本断言「金标有的必须在我方输出里对上」——
    /// 句柄在场；dxfClass/rawBytesLen/label/tarchKind 非空才比（金标大量 null 不造断言）；
    /// TextItems 全含。label 逐值等值（MULTILEADER join "\n"+上标记归一 / ChooseBinaryLabel
    /// 精确复现）；tarchKind 按同名映射到 TarchEntityKind（Text/Dimension/Equipment/…）。
    /// </summary>
    private static void AssertSampleLevel(IReadOnlyList<TarchDecodedRecord> records, TarchGolden golden)
    {
        var byHandle = IndexByHandle(records);
        foreach (var s in golden.Samples)
        {
            Assert.True(byHandle.TryGetValue(s.Handle, out var rec),
                $"金标样本句柄 {s.Handle} 不在我方解码输出");
            if (s.DxfClass is not null) Assert.Equal(s.DxfClass, rec!.DxfClass);
            if (s.RawBytesLen is not null) Assert.Equal(s.RawBytesLen, rec!.RawBytesLen);
            if (s.Label is not null) Assert.Equal(s.Label, rec!.Label);
            if (s.TarchKind is not null) Assert.Equal(s.TarchKind, rec!.Kind.ToString());
            foreach (var t in s.TextItems)
                Assert.Contains(t, rec!.TextItems);
        }
    }

    private static Dictionary<string, TarchDecodedRecord> IndexByHandle(IReadOnlyList<TarchDecodedRecord> records) =>
        records.GroupBy(r => r.Handle, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
}
