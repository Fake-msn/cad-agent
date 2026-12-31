using System.Reflection;
using ACadSharp;
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tests.Tarch;
using CadAgent.Data.Writeback;
using Xunit;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// 门禁② 对象层对账：非实体对象（表条目 / 字典 / XRecord / 视觉样式 / 动态块对象等）
/// 的「类型+句柄+名称」集合必须写前写后强等；仅登记放行的有损类型可豁免。
/// 补齐前门禁② 只覆盖实体，对象层静默丢失不可见。
/// </summary>
public class TchRoundTripGateObjectLayerTests
{
    private static TchDocumentSnapshot Empty(ACadVersion version) => new TchDocumentSnapshot(
        version,
        new Dictionary<string, int>(),
        Array.Empty<ulong>(),
        Array.Empty<string>());

    [Fact]
    public void EvaluateDocuments_ObjectSetDiffers_FailsWithObjectCode()
    {
        var before = Empty(ACadVersion.AC1027) with
        {
            Objects = new[] { "ACadSharp.Objects.VisualStyle|1|", "ACadSharp.Tables.Layer|2|0" },
        };
        var after = Empty(ACadVersion.AC1027) with
        {
            Objects = new[] { "ACadSharp.Objects.VisualStyle|1|" },
        };

        TchGateResult result = TchRoundTripGate.EvaluateDocuments(before, after);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("doc-object-set-differs", StringComparison.Ordinal));
    }

    [Fact]
    public void EvaluateDocuments_ObjectDiffInExemptType_FailsWithoutExemption_PassesWithIt()
    {
        var before = Empty(ACadVersion.AC1027) with
        {
            Objects = new[] { "ACadSharp.Objects.VisualStyle|1|", "ACadSharp.Tables.Layer|2|0" },
        };
        var after = Empty(ACadVersion.AC1027) with
        {
            Objects = new[] { "ACadSharp.Tables.Layer|2|0" },
        };

        TchGateResult strict = TchRoundTripGate.EvaluateDocuments(before, after);
        Assert.False(strict.Passed);
        Assert.Contains(strict.Failures, f => f.Contains("doc-object-set-differs", StringComparison.Ordinal));

        TchGateResult exempted = TchRoundTripGate.EvaluateDocuments(
            before, after, new[] { "ACadSharp.Objects.VisualStyle" });
        Assert.True(exempted.Passed, string.Join("; ", exempted.Failures));
    }

    /// <summary>
    /// G3-2 门禁② 豁免改句柄级：服务接线的豁免参数只含登记 drop 的 Handle + CollateralHandles，
    /// 类型豁免恒空。混合场景（登记的 VisualStyle|1A| + 连带 Dictionary|1B| + 已捕获的 VisualStyle|1C|）
    /// 下，1A/1B 被豁免，未登记的同类 1C 丢失必须仍判 doc-object-set-differs；
    /// 若退回类型级豁免，1C 会被同类豁免一并掩盖而误判通过（对照断言）。
    /// </summary>
    [Fact]
    public void DocumentGateExemptions_HandleLevel_OnlyDroppedHandleAndCollateral_NotWholeType()
    {
        var dropped = new[]
        {
            new TchDroppedItem("object", "ACadSharp.Objects.VisualStyle", 0x1A, "probe", TchLossDisposition.RegisterLoss)
            {
                CollateralHandles = new ulong[] { 0x1B, 0x1A }, // 含重复句柄：豁免列表必须去重
            },
        };
        var before = Empty(ACadVersion.AC1027) with
        {
            Objects = new[]
            {
                "ACadSharp.Objects.VisualStyle|1A|",
                "ACadSharp.Objects.VisualStyle|1C|",
                "ACadSharp.Objects.Dictionary|1B|",
                "ACadSharp.Tables.Layer|2|0",
            },
        };
        var after = Empty(ACadVersion.AC1027) with
        {
            Objects = new[] { "ACadSharp.Tables.Layer|2|0" },
        };

        var (types, handles) = TchWritebackService.documentGateExemptions(dropped);

        Assert.True(types is null || types.Count == 0, "门禁② 对象层豁免不得再按类型");
        Assert.NotNull(handles);
        Assert.Equal(new ulong[] { 0x1A, 0x1B }, handles!.OrderBy(h => h).ToArray());

        TchGateResult result = TchRoundTripGate.EvaluateDocuments(before, after, types, handles);
        Assert.False(result.Passed);
        string objectFailure = result.Failures.Single(f => f.Contains("doc-object-set-differs", StringComparison.Ordinal));
        Assert.Contains("VisualStyle|1C|", objectFailure, StringComparison.Ordinal);
        Assert.DoesNotContain("VisualStyle|1A|", objectFailure, StringComparison.Ordinal);
        Assert.DoesNotContain("Dictionary|1B|", objectFailure, StringComparison.Ordinal);

        // 对照（旧口径）：类型级豁免把未登记的 VisualStyle|1C| 一并掩盖 → 误判通过
        TchGateResult typeLevel = TchRoundTripGate.EvaluateDocuments(
            before,
            after,
            dropped.Select(d => d.TypeFullName).ToList(),
            dropped.SelectMany(d => d.CollateralHandles).ToList());
        Assert.True(typeLevel.Passed);
    }

    /// <summary>
    /// G3-2 服务接线钉死后测试：调用服务真正使用的 <see cref="TchWritebackService.RunDocumentGate"/>
    /// （而非直接拼豁免参数）。混合场景：登记的 VisualStyle|1A| + 连带 Dictionary|1B| 被豁免，
    /// 同类型但未登记的已捕获 VisualStyle|1C| 丢失必须仍判 doc-object-set-differs 且只点名 1C。
    /// 若服务接线退回类型级豁免（EvaluateDocuments 传 TypeFullName），本测试会因 1C 被一并豁免而变红。
    /// </summary>
    [Fact]
    public void RunDocumentGate_MixedScenario_RegisteredDropExempted_UnregisteredSameTypeStillFails()
    {
        var dropped = new[]
        {
            new TchDroppedItem("object", "ACadSharp.Objects.VisualStyle", 0x1A, "probe", TchLossDisposition.RegisterLoss)
            {
                CollateralHandles = new ulong[] { 0x1B },
            },
        };
        var before = Empty(ACadVersion.AC1027) with
        {
            Objects = new[]
            {
                "ACadSharp.Objects.VisualStyle|1A|",
                "ACadSharp.Objects.VisualStyle|1C|",
                "ACadSharp.Objects.Dictionary|1B|",
                "ACadSharp.Tables.Layer|2|0",
            },
        };
        var after = Empty(ACadVersion.AC1027) with
        {
            Objects = new[] { "ACadSharp.Tables.Layer|2|0" },
        };

        TchGateResult result = TchWritebackService.RunDocumentGate(before, after, dropped);

        Assert.False(result.Passed, "登记 drop 的同类未登记对象丢失不得被类型级豁免掩盖");
        string objectFailure = result.Failures.Single(f => f.Contains("doc-object-set-differs", StringComparison.Ordinal));
        Assert.Contains("VisualStyle|1C|", objectFailure, StringComparison.Ordinal);
        Assert.DoesNotContain("VisualStyle|1A|", objectFailure, StringComparison.Ordinal);
        Assert.DoesNotContain("Dictionary|1B|", objectFailure, StringComparison.Ordinal);
    }

    /// <summary>
    /// G3-2 判别力反例（P0 批次 ledger `:20` 的残留）：**调用处**（<c>Write</c> 里那次门禁② 接线）若被
    /// 内联成类型级豁免（直接调 <see cref="TchRoundTripGate.EvaluateDocuments"/> 并传
    /// <c>TypeFullName</c> 列表），既有两条用例都仍绿——它们直接调
    /// <see cref="TchWritebackService.documentGateExemptions"/> / <see cref="TchWritebackService.RunDocumentGate"/>，
    /// 绕过了调用处。本用例把「混合场景行为」与「调用处接线」钉在同一条断言里：
    /// ① 行为面：登记 drop 的同类未登记对象丢失仍判 <c>doc-object-set-differs</c> 且只点名未登记那条；
    /// ② 接线面：<c>Write</c> 必须经 <see cref="TchWritebackService.RunDocumentGate"/> 走门禁②，
    ///    且 <c>Write</c> 内不得出现对 <see cref="TchRoundTripGate.EvaluateDocuments"/> 的直接调用
    ///    （调用处内联 = 类型级豁免的载体），并要求该接线早于 <c>File.Move</c> 落盘。
    /// 说明：真实「写侧丢弃 1A 且意外丢失同类未登记 1C」的 DWG 无法用公有 API 构造
    /// （写侧丢弃清单与门禁② 豁免同源），故接线判据以 IL 接缝断言形态钉住（与
    /// <c>TchReadSideDuplicateGateTests</c> 的 I2 同口径），不伪造端到端输入。
    /// </summary>
    [Fact]
    public void Write_DocumentGateWiring_MixedScenario_CallSiteNotInlinedAsTypeLevelExemption()
    {
        var dropped = new[]
        {
            new TchDroppedItem("object", "ACadSharp.Objects.VisualStyle", 0x1A, "probe", TchLossDisposition.RegisterLoss)
            {
                CollateralHandles = new ulong[] { 0x1B },
            },
        };
        var before = Empty(ACadVersion.AC1027) with
        {
            Objects = new[]
            {
                "ACadSharp.Objects.VisualStyle|1A|",
                "ACadSharp.Objects.VisualStyle|1C|",
                "ACadSharp.Objects.Dictionary|1B|",
                "ACadSharp.Tables.Layer|2|0",
            },
        };
        var after = Empty(ACadVersion.AC1027) with
        {
            Objects = new[] { "ACadSharp.Tables.Layer|2|0" },
        };

        // ① 行为面（混合场景）：同类未登记对象丢失不得被类型级豁免掩盖。
        TchGateResult result = TchWritebackService.RunDocumentGate(before, after, dropped);
        Assert.False(result.Passed, "登记 drop 的同类未登记对象丢失不得被类型级豁免掩盖");
        string objectFailure = result.Failures.Single(f => f.Contains("doc-object-set-differs", StringComparison.Ordinal));
        Assert.Contains("VisualStyle|1C|", objectFailure, StringComparison.Ordinal);
        Assert.DoesNotContain("VisualStyle|1A|", objectFailure, StringComparison.Ordinal);
        Assert.DoesNotContain("Dictionary|1B|", objectFailure, StringComparison.Ordinal);

        // ② 接线面：调用处必须经 RunDocumentGate，且不得内联 EvaluateDocuments。
        MethodInfo write = Assert.Single(typeof(TchWritebackService)
            .GetMethods(BindingFlags.NonPublic | BindingFlags.Static)
            .Where(m => m.Name == "Write"));
        List<(int Offset, MethodBase Target)> calls = IlCallScanner.DecodeCalls(write);

        int wiringOffset = IlCallScanner.FirstCallOffset(
            calls, typeof(TchWritebackService).FullName!, nameof(TchWritebackService.RunDocumentGate));
        Assert.True(wiringOffset >= 0,
            "Write 未调用 RunDocumentGate：门禁② 接线被摘掉或被内联替换（混合场景豁免粒度不可再由服务接线钉住）");

        int inlined = IlCallScanner.CallCount(
            calls, typeof(TchRoundTripGate).FullName!, nameof(TchRoundTripGate.EvaluateDocuments));
        Assert.Equal(0, inlined);

        int moveOffset = IlCallScanner.FirstCallOffset(calls, "System.IO.File", "Move");
        Assert.True(moveOffset >= 0, "Write 未调用 File.Move（顺序断言失去判别力）");
        Assert.True(wiringOffset < moveOffset,
            $"门禁② 接线（IL_{wiringOffset:X4}）必须早于 File.Move（IL_{moveOffset:X4}）");
    }

    [Fact]
    public void EvaluateDocuments_ObjectSetEqual_Passes()
    {
        var objects = new[] { "ACadSharp.Objects.VisualStyle|1|", "ACadSharp.Tables.Layer|2|0" };
        var before = Empty(ACadVersion.AC1027) with { Objects = objects };
        var after = Empty(ACadVersion.AC1027) with { Objects = objects.Reverse().ToArray() };

        TchGateResult result = TchRoundTripGate.EvaluateDocuments(before, after);

        Assert.True(result.Passed, string.Join("; ", result.Failures));
    }

    /// <summary>
    /// 对象层字段级对账：同句柄同类型但字段指纹不同（写侧字段有损）必须判失败，
    /// 不能只靠「类型+句柄+名称」的存在性检查放行。
    /// </summary>
    [Fact]
    public void EvaluateDocuments_ObjectFieldsDiffer_FailsWithFieldCode()
    {
        var before = Empty(ACadVersion.AC1027) with
        {
            Objects = new[] { "ACadSharp.Objects.DimensionAssociation|2A||fp=flags=FirstPointReference;dim=10" },
        };
        var after = Empty(ACadVersion.AC1027) with
        {
            Objects = new[] { "ACadSharp.Objects.DimensionAssociation|2A||fp=flags=None;dim=10" },
        };

        TchGateResult result = TchRoundTripGate.EvaluateDocuments(before, after);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("doc-object-fields-differ", StringComparison.Ordinal));
        // 同一根因只报字段差异，不得同时报集合缺失/多出（避免诊断噪声与误判「对象集合变了」）
        Assert.DoesNotContain(result.Failures, f => f.Contains("doc-object-set-differs", StringComparison.Ordinal));
    }

    [Fact]
    public void EvaluateDocuments_ObjectFieldsEqual_Passes()
    {
        const string entry = "ACadSharp.Objects.DimensionAssociation|2A||fp=flags=FirstPointReference;dim=10";
        var before = Empty(ACadVersion.AC1027) with { Objects = new[] { entry } };
        var after = Empty(ACadVersion.AC1027) with { Objects = new[] { entry } };

        TchGateResult result = TchRoundTripGate.EvaluateDocuments(before, after);

        Assert.True(result.Passed, string.Join("; ", result.Failures));
    }

    [Fact]
    public void Snapshot_DefaultDocument_ContainsNonEntityObjectsOnly()
    {
        var doc = new CadDocument(ACadVersion.AC1027);

        TchDocumentSnapshot snapshot = TchRoundTripGate.Snapshot(doc);

        Assert.NotEmpty(snapshot.Objects);
        Assert.Contains(snapshot.Objects, o => o.StartsWith("ACadSharp.Tables.Layer|", StringComparison.Ordinal));
        Assert.DoesNotContain(snapshot.Objects, o => o.StartsWith("ACadSharp.Entities.", StringComparison.Ordinal));
    }

    /// <summary>
    /// 真实标本的反向验证：用上游默认写侧配置（动态块数据关闭）整文件重写 s1，
    /// 动态块对象被丢弃 → 对象层对账必须变红（证明该门禁对真实对象层丢失有判别力）。
    /// </summary>
    [SkippableFact]
    public void EvaluateDocuments_S1_PlainWriteWithoutDynamicFlag_FailsOnObjectLayer()
    {
        string? src = TarchSpecimens.ArchS1();
        Skip.If(src is null, "标本不在场");

        CadDocument source;
        using (var reader = new DwgReader(src!))
        {
            reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
            source = reader.Read();
        }

        string plain = Path.Combine(Path.GetTempPath(), $"tch-objgate-{Guid.NewGuid():N}.dwg");
        try
        {
            using (var fs = File.Create(plain))
            {
                new DwgWriter(fs, source).Write(); // 上游默认配置：WriteDynamicBlockData=false
            }

            using var verify = new DwgReader(plain);
            verify.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
            CadDocument output = verify.Read();

            TchGateResult result = TchRoundTripGate.EvaluateDocuments(
                TchRoundTripGate.Snapshot(source), TchRoundTripGate.Snapshot(output));

            Assert.Contains(result.Failures, f => f.Contains("doc-object-set-differs", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(plain);
        }
    }
}
