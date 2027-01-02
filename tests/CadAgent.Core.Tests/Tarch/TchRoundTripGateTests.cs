// TchRoundTripGate 单测（Core 合成，零 I/O）：门禁①② 5 类结果码（通过 + 4 失败）
// + 文档级非 TCH 比对（R-G0-d：AC1024+ 文本强等 / AC1018 文本只记录）+ 边界不抛异常。
using System.Text;
using ACadSharp;
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Core.Tests.Tarch;

public class TchRoundTripGateTests
{
    // —— brief Step 1 的 5 类用例 ——

    [Fact]
    public void Evaluate_IdenticalPayloads_Passes()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        var before = new[] { Payload(0x10, main) };
        var after = new[] { Payload(0x10, main) };

        TchGateResult result = TchRoundTripGate.Evaluate(before, after, Array.Empty<TchWritebackPlan>());

        Assert.True(result.Passed);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public void Evaluate_MissingHandle_Fails()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        var before = new[] { Payload(0x10, main), Payload(0x11, main) };
        var after = new[] { Payload(0x10, main) }; // 少 0x11

        TchGateResult result = TchRoundTripGate.Evaluate(before, after, Array.Empty<TchWritebackPlan>());

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("missing", StringComparison.Ordinal));
        Assert.Contains(result.Failures, f => f.Contains("11", StringComparison.Ordinal));
    }

    [Fact]
    public void Evaluate_UneditedObjectChanged_Fails()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        byte[] changed = (byte[])main.Clone();
        changed[changed.Length - 1] ^= 0x01; // 未在 plan 中的对象字节被改

        var before = new[] { Payload(0x10, main) };
        var after = new[] { Payload(0x10, changed) };

        TchGateResult result = TchRoundTripGate.Evaluate(before, after, Array.Empty<TchWritebackPlan>());

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("unmodified-changed", StringComparison.Ordinal));
    }

    [Fact]
    public void Evaluate_EditedFieldNotApplied_Fails()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        var plans = new[] { Plan(0x10, new TchFieldEdit("origin.x", 0, 99.5)) };
        // after 与 before 相同（origin.x 仍为 10.0 ≠ 99.5）
        var before = new[] { Payload(0x10, main) };
        var after = new[] { Payload(0x10, main) };

        TchGateResult result = TchRoundTripGate.Evaluate(before, after, plans);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("edit-not-applied", StringComparison.Ordinal));
    }

    [Fact]
    public void Evaluate_StreamLengthChanged_Fails()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        byte[] longer = new byte[main.Length + 1];
        Array.Copy(main, longer, main.Length);
        var plans = new[] { Plan(0x10, new TchFieldEdit("origin.x", 0, 99.5)) };
        var before = new[] { Payload(0x10, main) };
        var after = new[] { Payload(0x10, longer) }; // 目标对象 ClassBytes 长度变化

        TchGateResult result = TchRoundTripGate.Evaluate(before, after, plans);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("length-changed", StringComparison.Ordinal));
    }

    // —— 通过路径：被改字段等于目标值，其余字段等于源 ——

    [Fact]
    public void Evaluate_EditedFieldApplied_Passes()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        var spans = new List<TchFieldSpan>();
        Assert.NotNull(TchDim2V5Decoder.Decode(main, spans));
        byte[]? patched = TchPayloadPatcher.Apply(main, spans,
            new[] { new TchFieldEdit("origin.x", 0, 99.5) });
        Assert.NotNull(patched);

        var plans = new[] { Plan(0x10, new TchFieldEdit("origin.x", 0, 99.5)) };
        var before = new[] { Payload(0x10, main) };
        var after = new[] { Payload(0x10, patched!) };

        TchGateResult result = TchRoundTripGate.Evaluate(before, after, plans);

        Assert.True(result.Passed, string.Join("; ", result.Failures));
        Assert.Empty(result.Failures);
    }

    [Fact]
    public void Evaluate_EditedFieldAppliedButOtherFieldChanged_Fails()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        var spans = new List<TchFieldSpan>();
        Assert.NotNull(TchDim2V5Decoder.Decode(main, spans));
        // 同一补丁里顺手把未在 plan 的 origin.y 也改了
        byte[]? patched = TchPayloadPatcher.Apply(main, spans, new[]
        {
            new TchFieldEdit("origin.x", 0, 99.5),
            new TchFieldEdit("origin.y", 0, -7.0),
        });
        Assert.NotNull(patched);

        var plans = new[] { Plan(0x10, new TchFieldEdit("origin.x", 0, 99.5)) };
        var before = new[] { Payload(0x10, main) };
        var after = new[] { Payload(0x10, patched!) };

        TchGateResult result = TchRoundTripGate.Evaluate(before, after, plans);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("unmodified-changed", StringComparison.Ordinal));
    }

    [Fact]
    public void Evaluate_PointTableEditedFieldApplied_Passes()
    {
        byte[] main = V5MainWithPoint(10.0, 20.0, 1.5, 2.5);
        var spans = new List<TchFieldSpan>();
        Assert.NotNull(TchDim2V5Decoder.Decode(main, spans));
        byte[]? patched = TchPayloadPatcher.Apply(main, spans,
            new[] { new TchFieldEdit("point.x", 0, -7.25) });
        Assert.NotNull(patched);

        var plans = new[] { Plan(0x10, new TchFieldEdit("point.x", 0, -7.25)) };
        TchGateResult result = TchRoundTripGate.Evaluate(
            new[] { Payload(0x10, main) },
            new[] { Payload(0x10, patched!) },
            plans);

        Assert.True(result.Passed, string.Join("; ", result.Failures));
    }

    // —— 边界与确定性（只失败报告、不 throw）——

    [Fact]
    public void Evaluate_EmptyCollections_Passes()
    {
        TchGateResult result = TchRoundTripGate.Evaluate(
            Array.Empty<TchRawPayload>(), Array.Empty<TchRawPayload>(), Array.Empty<TchWritebackPlan>());

        Assert.True(result.Passed);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public void Evaluate_NullArguments_ReturnDeterministicResult()
    {
        TchGateResult empty = TchRoundTripGate.Evaluate(null!, null!, null!);
        Assert.True(empty.Passed);
        Assert.Empty(empty.Failures);

        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        TchGateResult afterOnly = TchRoundTripGate.Evaluate(null!, new[] { Payload(0x10, main) }, null!);
        Assert.False(afterOnly.Passed);
        Assert.NotEmpty(afterOnly.Failures);
    }

    [Fact]
    public void Evaluate_ExtraHandleInAfter_Fails()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        var before = new[] { Payload(0x10, main) };
        var after = new[] { Payload(0x10, main), Payload(0x12, main) };

        TchGateResult result = TchRoundTripGate.Evaluate(before, after, Array.Empty<TchWritebackPlan>());

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("unexpected-handle", StringComparison.Ordinal));
    }

    [Fact]
    public void Evaluate_UnparseablePlanHandle_Fails()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        var plans = new[] { new TchWritebackPlan("not-a-handle", new[] { new TchFieldEdit("origin.x", 0, 1.0) }) };

        TchGateResult result = TchRoundTripGate.Evaluate(
            new[] { Payload(0x10, main) }, new[] { Payload(0x10, main) }, plans);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("plan-invalid", StringComparison.Ordinal));
    }

    [Fact]
    public void Evaluate_NonFiniteTargetValue_Fails()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        var plans = new[] { Plan(0x10, new TchFieldEdit("origin.x", 0, double.NaN)) };

        TchGateResult result = TchRoundTripGate.Evaluate(
            new[] { Payload(0x10, main) }, new[] { Payload(0x10, main) }, plans);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("edit-not-applied", StringComparison.Ordinal));
    }

    [Fact]
    public void Evaluate_CompressedSelectorTargetCannotApply_Fails()
    {
        // origin.x 为压缩零（选择子 10）→ 目标 1.0 不可能被等长补丁应用；谓词按解码值判 edit-not-applied。
        byte[] main = V5MainWithCompressedOriginX();
        var plans = new[] { Plan(0x10, new TchFieldEdit("origin.x", 0, 1.0)) };

        TchGateResult result = TchRoundTripGate.Evaluate(
            new[] { Payload(0x10, main) }, new[] { Payload(0x10, main) }, plans);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("edit-not-applied", StringComparison.Ordinal));
    }

    [Fact]
    public void Evaluate_UndecodableTargetAfter_FailsWithoutThrowing()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        byte[] garbage = Encoding.ASCII.GetBytes("not-a-tch-dim2-payload");
        var plans = new[] { Plan(0x10, new TchFieldEdit("origin.x", 0, 99.5)) };

        TchGateResult result = TchRoundTripGate.Evaluate(
            new[] { Payload(0x10, main) }, new[] { Payload(0x10, garbage) }, plans);

        Assert.False(result.Passed);
        Assert.NotEmpty(result.Failures);
    }

    [Fact]
    public void Evaluate_PlanTargetsUnknownHandle_Fails()
    {
        byte[] main = V5MainWithOrigin(10.0, 20.0, 0.0);
        var plans = new[] { Plan(0x7F, new TchFieldEdit("origin.x", 0, 99.5)) };

        TchGateResult result = TchRoundTripGate.Evaluate(
            new[] { Payload(0x10, main) }, new[] { Payload(0x10, main) }, plans);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("edit-not-applied", StringComparison.Ordinal));
    }

    // —— 文档级非 TCH 比对（R-G0-d）——

    [Fact]
    public void EvaluateDocuments_IdenticalAc1027_Passes()
    {
        TchDocumentSnapshot before = Snap(ACadVersion.AC1027,
            new (string, int)[] { ("Line", 2), ("TextEntity", 1) },
            new ulong[] { 0x20, 0x21, 0x22 },
            new[] { "A", "B" });
        TchDocumentSnapshot after = Snap(ACadVersion.AC1027,
            new (string, int)[] { ("Line", 2), ("TextEntity", 1) },
            new ulong[] { 0x20, 0x21, 0x22 },
            new[] { "A", "B" });

        TchGateResult result = TchRoundTripGate.EvaluateDocuments(before, after);

        Assert.True(result.Passed);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public void EvaluateDocuments_Ac1024Plus_TextChanged_Fails()
    {
        TchDocumentSnapshot before = Snap(ACadVersion.AC1027,
            new (string, int)[] { ("TextEntity", 1) }, new ulong[] { 0x20 }, new[] { "方案甲" });
        TchDocumentSnapshot after = Snap(ACadVersion.AC1027,
            new (string, int)[] { ("TextEntity", 1) }, new ulong[] { 0x20 }, new[] { "方案乙" });

        TchGateResult result = TchRoundTripGate.EvaluateDocuments(before, after);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("doc-text-differs", StringComparison.Ordinal));
    }

    [Fact]
    public void EvaluateDocuments_Ac1018_TextChanged_RecordedButNotFailed()
    {
        // AC1018 写侧 CJK 有损为既有实证 → 文本值只记录差异，不判失败。
        TchDocumentSnapshot before = Snap(ACadVersion.AC1018,
            new (string, int)[] { ("TextEntity", 1) }, new ulong[] { 0x20 }, new[] { "方案甲" });
        TchDocumentSnapshot after = Snap(ACadVersion.AC1018,
            new (string, int)[] { ("TextEntity", 1) }, new ulong[] { 0x20 }, new[] { "方案?" });

        TchGateResult result = TchRoundTripGate.EvaluateDocuments(before, after);

        Assert.True(result.Passed, string.Join("; ", result.Failures));
        Assert.Empty(result.Failures);
        Assert.Contains(result.Notes, n => n.Contains("doc-text-differs", StringComparison.Ordinal));
    }

    [Fact]
    public void EvaluateDocuments_Ac1018_TypeHistogramChanged_Fails()
    {
        TchDocumentSnapshot before = Snap(ACadVersion.AC1018,
            new (string, int)[] { ("Line", 2) }, new ulong[] { 0x20, 0x21 }, Array.Empty<string>());
        TchDocumentSnapshot after = Snap(ACadVersion.AC1018,
            new (string, int)[] { ("Line", 1) }, new ulong[] { 0x20, 0x21 }, Array.Empty<string>());

        TchGateResult result = TchRoundTripGate.EvaluateDocuments(before, after);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("doc-type-histogram-differs", StringComparison.Ordinal));
    }

    [Fact]
    public void EvaluateDocuments_Ac1018_HandleSetChanged_Fails()
    {
        TchDocumentSnapshot before = Snap(ACadVersion.AC1018,
            new (string, int)[] { ("Line", 1) }, new ulong[] { 0x20 }, Array.Empty<string>());
        TchDocumentSnapshot after = Snap(ACadVersion.AC1018,
            new (string, int)[] { ("Line", 1) }, new ulong[] { 0x21 }, Array.Empty<string>());

        TchGateResult result = TchRoundTripGate.EvaluateDocuments(before, after);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("doc-handle-set-differs", StringComparison.Ordinal));
    }

    /// <summary>
    /// G3-2 混合场景（句柄级豁免）：登记 drop 的 VisualStyle|1A| 仅豁免其句柄；
    /// 同类但已捕获的 VisualStyle|1C| 若丢失必须仍被对象层判失败（不得被类型级豁免掩盖）。
    /// </summary>
    [Fact]
    public void EvaluateDocuments_HandleExemption_ExemptsOnlyDroppedHandle_NotWholeType()
    {
        TchDocumentSnapshot before = Snap(ACadVersion.AC1027,
            new (string, int)[] { ("Line", 1) }, new ulong[] { 0x20 }, Array.Empty<string>()) with
        {
            Objects = new[] { "ACadSharp.Objects.VisualStyle|1A|", "ACadSharp.Objects.VisualStyle|1C|" },
        };
        TchDocumentSnapshot after = Snap(ACadVersion.AC1027,
            new (string, int)[] { ("Line", 1) }, new ulong[] { 0x20 }, Array.Empty<string>());

        // 仅豁免 drop 句柄 1A → 未登记的同类 1C 丢失必须判失败
        TchGateResult handleLevel = TchRoundTripGate.EvaluateDocuments(
            before, after, null, new ulong[] { 0x1A });
        Assert.False(handleLevel.Passed);
        Assert.Contains(handleLevel.Failures, f =>
            f.Contains("doc-object-set-differs", StringComparison.Ordinal)
            && f.Contains("VisualStyle|1C|", StringComparison.Ordinal));
        Assert.DoesNotContain(handleLevel.Failures, f => f.Contains("VisualStyle|1A|", StringComparison.Ordinal));

        // 对照：只丢登记句柄 1A（1C 保留）→ 句柄豁免放行
        TchDocumentSnapshot afterDropOnly = Snap(ACadVersion.AC1027,
            new (string, int)[] { ("Line", 1) }, new ulong[] { 0x20 }, Array.Empty<string>()) with
        {
            Objects = new[] { "ACadSharp.Objects.VisualStyle|1C|" },
        };
        TchGateResult dropped = TchRoundTripGate.EvaluateDocuments(
            before, afterDropOnly, null, new ulong[] { 0x1A });
        Assert.True(dropped.Passed, string.Join("; ", dropped.Failures));
    }

    [Fact]
    public void EvaluateDocuments_VersionChanged_Fails()
    {
        TchDocumentSnapshot before = Snap(ACadVersion.AC1027,
            Array.Empty<(string, int)>(), Array.Empty<ulong>(), Array.Empty<string>());
        TchDocumentSnapshot after = Snap(ACadVersion.AC1018,
            Array.Empty<(string, int)>(), Array.Empty<ulong>(), Array.Empty<string>());

        TchGateResult result = TchRoundTripGate.EvaluateDocuments(before, after);

        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("doc-version-changed", StringComparison.Ordinal));
    }

    [Fact]
    public void EvaluateDocuments_NullSnapshot_FailsWithoutThrowing()
    {
        TchGateResult result = TchRoundTripGate.EvaluateDocuments(null!, null!);
        Assert.False(result.Passed);
        Assert.NotEmpty(result.Failures);
    }

    // —— 合成载荷助手 ——

    private static TchRawPayload Payload(ulong handle, byte[] main) =>
        new(handle, "TCH_DIMENSION2", main, null, null, null, main);

    private static TchWritebackPlan Plan(ulong handle, params TchFieldEdit[] edits) =>
        new(handle.ToString("X"), edits);

    private static TchDocumentSnapshot Snap(
        ACadVersion version,
        IEnumerable<(string Name, int Count)> histogram,
        IEnumerable<ulong> handles,
        IEnumerable<string> texts)
    {
        var hist = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var (name, count) in histogram)
        {
            hist[name] = count;
        }
        return new TchDocumentSnapshot(
            version,
            hist,
            handles.OrderBy(h => h).ToList(),
            texts.OrderBy(t => t, StringComparer.Ordinal).ToList());
    }

    /// <summary>V5 主数据流合成载荷（ver=6 + XDataMap 块 + origin + dir/off + n=0 段 + flags=0）。</summary>
    private static byte[] V5MainWithOrigin(double x, double y, double z)
    {
        var w = new TchTestBitWriter();
        w.Bits(6, 8);
        w.BitDoubleRaw(200.0);
        w.BitDoubleRaw(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        w.Bits(1, 8);
        w.BitDoubleRaw(x); w.BitDoubleRaw(y); w.BitDoubleRaw(z);
        w.BitDoubleRaw(0.5); w.BitDoubleRaw(3.0);
        w.BitShort8(0);
        w.BitShort8(0);
        return w.ToArray();
    }

    /// <summary>V5 主数据流合成载荷：flags=2 点表 1 项。</summary>
    private static byte[] V5MainWithPoint(double x, double y, double px, double py)
    {
        var w = new TchTestBitWriter();
        w.Bits(6, 8);
        w.BitDoubleRaw(200.0);
        w.BitDoubleRaw(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        w.Bits(1, 8);
        w.BitDoubleRaw(x); w.BitDoubleRaw(y); w.BitDoubleRaw(0.0);
        w.BitDoubleRaw(0.5); w.BitDoubleRaw(3.0);
        w.BitShort8(0);
        w.BitShort8(2);               // flags=2 点表
        w.BitShort8(1);               // pn=1
        w.BitShort8(7);               // 点 key
        w.RawDouble(px); w.RawDouble(py);
        return w.ToArray();
    }

    /// <summary>V5 主数据流合成载荷：origin.x 为压缩零（选择子 10）。</summary>
    private static byte[] V5MainWithCompressedOriginX()
    {
        var w = new TchTestBitWriter();
        w.Bits(6, 8);
        w.BitDoubleRaw(200.0);
        w.BitDoubleRaw(0.0);
        w.Bits(0, 8);
        w.BitLongZero();
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_BEGIN_"));
        w.InlineStr(Encoding.ASCII.GetBytes("TDBXDATAMAP_BLOCK_END_"));
        w.Bits(1, 8);
        w.BitDoubleZero();            // origin.x 选择子 10（压缩 0.0）
        w.BitDoubleRaw(20.0); w.BitDoubleRaw(0.0);
        w.BitDoubleRaw(0.5); w.BitDoubleRaw(3.0);
        w.BitShort8(0);
        w.BitShort8(0);
        return w.ToArray();
    }
}
