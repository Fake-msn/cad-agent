using System.Security.Cryptography;
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data.Tests.Tarch;
using CadAgent.Data.Writeback;
using Xunit;
using Xunit.Abstractions;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// 写回 P1 Task 6：等长改写端到端往返（源 → 副本 → 按 plan 等长补丁 → 写回 → 门禁① → 产出新文件）。
/// 判据：
/// - AC1027（s1，加密路）：改 origin.x + flags&amp;2 点表坐标 → 读回解出新值正确、未改字段等于源、门禁①通过；
/// - AC1018（s3，V5 明文路）：改 origin + dir + off + segment[i] → 同上；
/// - 压缩选择子字段不可等长改写 → Apply 拒绝 → 整体 Ok=false 且不产出输出文件；
/// - 「只改了该改的」：目标对象 RawBytes 发生变化的位必须全部落在被改字段的位区间内；
/// - 原件只读：源 SHA256 写前写后一致；暂存输出全部走 Path.GetTempPath()，标本目录只读。
/// </summary>
public class TchEditRoundTripTests
{
    private const string Dim2ClassName = "TCH_DIMENSION2";

    private readonly ITestOutputHelper _output;

    public TchEditRoundTripTests(ITestOutputHelper output)
    {
        this._output = output;
    }

    // —— 标本读 / 解码工具 ——

    private static (ACadSharp.CadDocument Doc, IReadOnlyList<TchRawPayload> Payloads) ReadAll(string path)
    {
        using var reader = new DwgReader(path);
        reader.Configuration = new DwgReaderConfiguration { KeepUnknownEntities = true };
        ACadSharp.CadDocument doc = reader.Read();
        return (doc, reader.TchPayloads.Items.ToList());
    }

    private sealed record Dim2Trace(
        IReadOnlyList<TchFieldSpan> Spans,
        byte[] Main,
        TchEncDim2Result? Enc,
        TchDim2V5Result? V5);

    private static Dim2Trace? TracePayload(TchRawPayload payload)
    {
        if (!string.Equals(payload.DxfClassName, Dim2ClassName, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        byte[]? main = payload.ClassBytes is { Length: > 0 } classBytes ? classBytes : payload.RawBytes;
        if (main is null || main.Length == 0)
        {
            return null;
        }
        try
        {
            if (payload.TextBytes is { Length: > 0 } textBytes)
            {
                IReadOnlyList<string> strings = TchEncDim2Decoder.ReadTextStrings(textBytes);
                TchEncDim2Result? enc = TchEncDim2Decoder.Decode(main, strings);
                if (enc is null)
                {
                    return null;
                }
                return new Dim2Trace(TchFieldTrace.FromEnc(enc, main, strings), main, enc, null);
            }
            TchDim2V5Result? v5 = TchDim2V5Decoder.Decode(main);
            if (v5 is null)
            {
                return null;
            }
            return new Dim2Trace(TchFieldTrace.FromV5(v5, main), main, null, v5);
        }
        catch
        {
            return null;
        }
    }

    private static TchFieldSpan? FindSpan(Dim2Trace trace, string field, int index)
    {
        return trace.Spans.FirstOrDefault(s => s.Field == field && s.Index == index);
    }

    private static bool HasEditableSpan(Dim2Trace trace, string field, int index)
    {
        TchFieldSpan? span = FindSpan(trace, field, index);
        return span is not null && span.Selector == 0;
    }

    private static double? ReadField(Dim2Trace trace, string field, int index)
    {
        if (trace.Enc is not null)
        {
            TchEncDim2Result e = trace.Enc;
            switch (field)
            {
                case "origin.x": return index == 0 ? e.Origin.X : null;
                case "origin.y": return index == 0 ? e.Origin.Y : null;
                case "origin.z": return index == 0 ? e.Origin.Z : null;
                case "dir": return index == 0 ? e.D168 : null;
                case "off": return index == 0 ? e.D170 : null;
                case "segment": return index >= 0 && index < e.Segments.Count ? e.Segments[index] : null;
            }
        }
        else if (trace.V5 is not null)
        {
            TchDim2V5Result v = trace.V5;
            switch (field)
            {
                case "origin.x": return index == 0 ? v.Origin.X : null;
                case "origin.y": return index == 0 ? v.Origin.Y : null;
                case "origin.z": return index == 0 ? v.Origin.Z : null;
                case "dir": return index == 0 ? v.DirectionRad : null;
                case "off": return index == 0 ? v.DimlineOffset : null;
                case "segment": return index >= 0 && index < v.Segments.Count ? v.Segments[index] : null;
            }
        }
        if (field is "point.x" or "point.y")
        {
            TchFieldSpan? span = FindSpan(trace, field, index);
            if (span is null || span.Selector != 0 || span.BitLength != TchFieldTraceRawDoubleBits)
            {
                return null;
            }
            return new TchBitReader(trace.Main, span.BitStart).ReadRawDouble();
        }
        return null;
    }

    // TchFieldTrace.RawDoubleSpanBits 为 internal（Core），测试侧用公开口径 64。
    private const int TchFieldTraceRawDoubleBits = 64;

    // —— 位差异断言工具 ——

    private static List<long> DifferingBits(byte[] before, byte[] after)
    {
        var result = new List<long>();
        long totalBits = (long)before.Length * 8;
        for (long bit = 0; bit < totalBits; bit++)
        {
            int mask = 0x80 >> (int)(bit & 7);
            int bi = (int)(bit >> 3);
            bool a = (before[bi] & mask) != 0;
            bool b = (after[bi] & mask) != 0;
            if (a != b)
            {
                result.Add(bit);
            }
        }
        return result;
    }

    /// <summary>被改字段在主数据流中的可改写位区间（BitDouble 跳过 2 位选择子；RawDouble 无选择子）。</summary>
    private static (long Start, long EndExclusive) EditableBitRange(Dim2Trace trace, string field, int index)
    {
        TchFieldSpan span = FindSpan(trace, field, index)
            ?? throw new InvalidOperationException($"缺少 span: {field}[{index}]");
        if (span.BitLength == 66)
        {
            return (span.BitStart + 2, span.BitStart + 66);
        }
        return (span.BitStart, span.BitStart + span.BitLength);
    }

    private static void AssertOnlyAllowedBitsChanged(
        byte[] beforeRaw, byte[] afterRaw, TchRawPayload sourcePayload, Dim2Trace trace, byte[] mainAfter,
        IReadOnlyList<TchFieldEdit> edits)
    {
        Assert.Equal(beforeRaw.Length, afterRaw.Length);
        long mainOffset = sourcePayload.ClassBytes is { Length: > 0 } ? sourcePayload.ClassDataStartBits : 0;
        var ranges = new List<(long Start, long EndExclusive)>();
        foreach (TchFieldEdit edit in edits)
        {
            (long s, long e) = EditableBitRange(trace, edit.Field, edit.Index);
            ranges.Add((s + mainOffset, e + mainOffset));
        }
        List<long> rawDiff = DifferingBits(beforeRaw, afterRaw);
        Assert.NotEmpty(rawDiff);
        foreach (long bit in rawDiff)
        {
            Assert.True(ranges.Any(r => bit >= r.Start && bit < r.EndExclusive),
                $"RawBytes 位 {bit} 发生变化但不在被改字段位区间内");
        }
        // ClassBytes 侧同样只允许被改区间变化
        List<long> classDiff = DifferingBits(trace.Main, mainAfter);
        foreach (long bit in classDiff)
        {
            Assert.True(ranges.Any(r => bit >= r.Start - mainOffset && bit < r.EndExclusive - mainOffset),
                $"ClassBytes 位 {bit} 发生变化但不在被改字段位区间内");
        }
    }

    private static bool SameBits(double a, double b) =>
        BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);

    private static bool SameBits(double? a, double? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }
        return SameBits(a.Value, b.Value);
    }

    // —— 文件工具 ——

    private static string TempCopy(string src)
    {
        string dst = Path.Combine(Path.GetTempPath(), $"tch-edit-src-{Guid.NewGuid():N}.dwg");
        File.Copy(src, dst);
        return dst;
    }

    private static string TempPath()
    {
        return Path.Combine(Path.GetTempPath(), $"tch-edit-out-{Guid.NewGuid():N}.dwg");
    }

    private static string Sha256(string path)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(fs));
    }

    private static TchWritebackPlan PlanFor(ulong handle, params TchFieldEdit[] edits) =>
        new(handle.ToString("X"), edits);

    /// <summary>
    /// 句柄流捕获的末字节可能越过对象数据区末尾（填充位取自对象后 CRC16，而对象数据区被改写后 CRC 随之变化），
    /// 故目标对象只断言句柄流的有效前缀逐字节相等；RawBytes 位级差异由 AssertOnlyAllowedBitsChanged 严格约束。
    /// </summary>
    private static void AssertHandleBytesPrefixEqual(byte[]? before, byte[]? after)
    {
        if (before is null || after is null)
        {
            Assert.Equal(before, after);
            return;
        }
        Assert.Equal(before.Length, after.Length);
        for (int i = 0; i < before.Length - 1; i++)
        {
            Assert.Equal(before[i], after[i]);
        }
    }

    // —— 用例 ——

    /// <summary>
    /// brief Step 1：AC1027（s1，加密路）——改 origin.x + flags&amp;2 点表某一坐标；
    /// 读回：新值正确、未改字段等于源、门禁①通过、只改了该改的位、源 SHA 未变。
    /// </summary>
    [SkippableFact]
    public void WriteWithPlan_Ac1027_OriginAndPointTable()
    {
        string? src = TarchSpecimens.ArchS1();
        Skip.If(src is null, "标本不在场");

        var (srcDoc, srcPayloads) = ReadAll(src!);
        TchRawPayload? target = null;
        Dim2Trace? trace = null;
        foreach (TchRawPayload p in srcPayloads)
        {
            Dim2Trace? t = TracePayload(p);
            if (t?.Enc is null)
            {
                continue;
            }
            if (HasEditableSpan(t, "origin.x", 0) && HasEditableSpan(t, "point.x", 0))
            {
                double? ox = ReadField(t, "origin.x", 0);
                double? px = ReadField(t, "point.x", 0);
                if (ox is not null && px is not null && double.IsFinite(ox.Value) && double.IsFinite(px.Value))
                {
                    target = p;
                    trace = t;
                    break;
                }
            }
        }
        Skip.If(target is null || trace is null, "s1 上找不到同时含可改 origin.x 与点表坐标的 dim2 载荷");

        double oldOriginX = ReadField(trace!, "origin.x", 0)!.Value;
        double oldPointX = ReadField(trace!, "point.x", 0)!.Value;
        double newOriginX = oldOriginX + 123.456;
        double newPointX = oldPointX + 7.25;
        TchFieldEdit[] edits =
        {
            new("origin.x", 0, newOriginX),
            new("point.x", 0, newPointX),
        };
        TchWritebackPlan[] plans = { PlanFor(target!.Handle, edits) };

        string tmpSrc = TempCopy(src!);
        string tmpOut = TempPath();
        string shaSource = Sha256(src!);
        string shaCopy = Sha256(tmpSrc);
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteWithPlan(tmpSrc, tmpOut, plans);
            this._output.WriteLine($"outcome ok={outcome.Ok} written={outcome.TchWritten} expected={outcome.TchExpected} reason={outcome.Reason}");
            Assert.True(outcome.Ok, outcome.Reason);
            Assert.Equal(outcome.TchExpected, outcome.TchWritten);
            Assert.True(File.Exists(tmpOut), "成功写回必须产出输出文件");
            Assert.Equal(shaSource, Sha256(src!));
            Assert.Equal(shaCopy, Sha256(tmpSrc));

            var (_, outPayloads) = ReadAll(tmpOut);
            TchGateResult gate = TchRoundTripGate.Evaluate(srcPayloads, outPayloads, plans);
            this._output.WriteLine($"gate passed={gate.Passed} failures={gate.Failures.Count}");
            Assert.True(gate.Passed, string.Join("; ", gate.Failures.Take(5)));

            TchRawPayload after = outPayloads.Single(q => q.Handle == target!.Handle);
            Assert.Equal(target!.RawBytes.Length, after.RawBytes.Length);
            Assert.Equal(target.TextBytes, after.TextBytes);
            AssertHandleBytesPrefixEqual(target.HandleBytes, after.HandleBytes);
            Assert.Equal(target.ClassBytes!.Length, after.ClassBytes!.Length);

            Dim2Trace afterTrace = TracePayload(after)!;
            Assert.NotNull(afterTrace.Enc);
            Assert.True(SameBits(ReadField(afterTrace, "origin.x", 0)!.Value, newOriginX), "origin.x 读回不等于目标值");
            Assert.True(SameBits(ReadField(afterTrace, "point.x", 0)!.Value, newPointX), "point.x[0] 读回不等于目标值");
            // 未改字段等于源
            Assert.True(SameBits(ReadField(afterTrace, "origin.y", 0), ReadField(trace!, "origin.y", 0)));
            Assert.True(SameBits(ReadField(afterTrace, "origin.z", 0), ReadField(trace!, "origin.z", 0)));
            Assert.True(SameBits(ReadField(afterTrace, "point.y", 0), ReadField(trace!, "point.y", 0)));
            foreach (TchFieldSpan s in trace!.Spans.Where(s => s.Field.StartsWith("point.", StringComparison.Ordinal)))
            {
                if (s.Field == "point.x" && s.Index == 0)
                {
                    continue;
                }
                Assert.True(SameBits(ReadField(afterTrace, s.Field, s.Index), ReadField(trace, s.Field, s.Index)),
                    $"{s.Field}[{s.Index}] 未改字段发生变化");
            }
            // 只改了该改的位
            AssertOnlyAllowedBitsChanged(target.RawBytes, after.RawBytes, target, trace, after.ClassBytes!, edits);
        }
        finally
        {
            File.Delete(tmpSrc);
            File.Delete(tmpOut);
        }
    }

    /// <summary>
    /// brief Step 1：AC1018（s3，V5 明文路）——改 origin + dir + off + segment[i]；
    /// 读回：新值正确、未改字段等于源、门禁①通过、只改了该改的位、源 SHA 未变。
    /// </summary>
    [SkippableFact]
    public void WriteWithPlan_Ac1018_OriginDirOffSegments()
    {
        string? src = TarchSpecimens.ArchS3();
        Skip.If(src is null, "标本不在场");

        var (_, srcPayloads) = ReadAll(src!);
        TchRawPayload? target = null;
        Dim2Trace? trace = null;
        foreach (TchRawPayload p in srcPayloads)
        {
            Dim2Trace? t = TracePayload(p);
            if (t?.V5 is null)
            {
                continue;
            }
            if (!HasEditableSpan(t, "origin.x", 0) || !HasEditableSpan(t, "dir", 0)
                || !HasEditableSpan(t, "off", 0) || !HasEditableSpan(t, "segment", 0))
            {
                continue;
            }
            double?[] olds =
            {
                ReadField(t, "origin.x", 0), ReadField(t, "dir", 0), ReadField(t, "off", 0), ReadField(t, "segment", 0),
            };
            if (olds.All(v => v is not null && double.IsFinite(v.Value)))
            {
                target = p;
                trace = t;
                break;
            }
        }
        Skip.If(target is null || trace is null, "s3 上找不到含可改 origin.x/dir/off/segment 的 dim2 载荷");

        double oldOriginX = ReadField(trace!, "origin.x", 0)!.Value;
        double oldDir = ReadField(trace!, "dir", 0)!.Value;
        double oldOff = ReadField(trace!, "off", 0)!.Value;
        double oldSeg = ReadField(trace!, "segment", 0)!.Value;
        double newOriginX = oldOriginX + 321.125;
        double newDir = oldDir + 0.375;
        double newOff = oldOff - 11.5;
        double newSeg = oldSeg + 5.75;
        TchFieldEdit[] edits =
        {
            new("origin.x", 0, newOriginX),
            new("dir", 0, newDir),
            new("off", 0, newOff),
            new("segment", 0, newSeg),
        };
        TchWritebackPlan[] plans = { PlanFor(target!.Handle, edits) };

        string tmpSrc = TempCopy(src!);
        string tmpOut = TempPath();
        string shaSource = Sha256(src!);
        string shaCopy = Sha256(tmpSrc);
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteWithPlan(tmpSrc, tmpOut, plans);
            this._output.WriteLine($"outcome ok={outcome.Ok} written={outcome.TchWritten} expected={outcome.TchExpected} reason={outcome.Reason}");
            Assert.True(outcome.Ok, outcome.Reason);
            Assert.Equal(outcome.TchExpected, outcome.TchWritten);
            Assert.True(File.Exists(tmpOut), "成功写回必须产出输出文件");
            Assert.Equal(shaSource, Sha256(src!));
            Assert.Equal(shaCopy, Sha256(tmpSrc));

            var (_, outPayloads) = ReadAll(tmpOut);
            TchGateResult gate = TchRoundTripGate.Evaluate(srcPayloads, outPayloads, plans);
            this._output.WriteLine($"gate passed={gate.Passed} failures={gate.Failures.Count}");
            Assert.True(gate.Passed, string.Join("; ", gate.Failures.Take(5)));

            TchRawPayload after = outPayloads.Single(q => q.Handle == target!.Handle);
            Assert.Equal(target!.RawBytes.Length, after.RawBytes.Length);
            Assert.Equal(target.ClassBytes!.Length, after.ClassBytes!.Length);

            Dim2Trace afterTrace = TracePayload(after)!;
            Assert.NotNull(afterTrace.V5);
            Assert.True(SameBits(ReadField(afterTrace, "origin.x", 0)!.Value, newOriginX), "origin.x 读回不等于目标值");
            Assert.True(SameBits(ReadField(afterTrace, "dir", 0)!.Value, newDir), "dir 读回不等于目标值");
            Assert.True(SameBits(ReadField(afterTrace, "off", 0)!.Value, newOff), "off 读回不等于目标值");
            Assert.True(SameBits(ReadField(afterTrace, "segment", 0)!.Value, newSeg), "segment[0] 读回不等于目标值");
            // 未改字段等于源
            Assert.True(SameBits(ReadField(afterTrace, "origin.y", 0), ReadField(trace!, "origin.y", 0)));
            Assert.True(SameBits(ReadField(afterTrace, "origin.z", 0), ReadField(trace!, "origin.z", 0)));
            foreach (TchFieldSpan s in trace!.Spans)
            {
                if ((s.Field == "origin.x" && s.Index == 0) || (s.Field == "dir" && s.Index == 0)
                    || (s.Field == "off" && s.Index == 0) || (s.Field == "segment" && s.Index == 0))
                {
                    continue;
                }
                Assert.True(SameBits(ReadField(afterTrace, s.Field, s.Index), ReadField(trace, s.Field, s.Index)),
                    $"{s.Field}[{s.Index}] 未改字段发生变化");
            }
            AssertOnlyAllowedBitsChanged(target.RawBytes, after.RawBytes, target, trace, after.ClassBytes!, edits);
        }
        finally
        {
            File.Delete(tmpSrc);
            File.Delete(tmpOut);
        }
    }

    /// <summary>
    /// brief Step 1：目标字段为压缩编码（选择子 != 0）→ Apply 拒绝 → 整体 Ok=false 且不产出输出文件。
    /// 真实标本：s1 的 origin.z 在 668/668 条 dim2 上选择子均为 2（压缩零）；程序化扫描取首个压缩字段，
    /// 不硬编码字段名（若该版标本未找到压缩字段则 Skip，合成路径由同文件合成用例兜底）。
    /// </summary>
    [SkippableFact]
    public void WriteWithPlan_CompressedField_IsRejectedWithoutOutput()
    {
        string? src = TarchSpecimens.ArchS1() ?? TarchSpecimens.ArchS3();
        Skip.If(src is null, "标本不在场");

        var (_, srcPayloads) = ReadAll(src!);
        TchRawPayload? target = null;
        TchFieldSpan? compressedSpan = null;
        foreach (TchRawPayload p in srcPayloads)
        {
            Dim2Trace? t = TracePayload(p);
            if (t is null)
            {
                continue;
            }
            TchFieldSpan? s = t.Spans.FirstOrDefault(s => s.Selector != 0);
            if (s is not null)
            {
                target = p;
                compressedSpan = s;
                break;
            }
        }
        Skip.If(target is null || compressedSpan is null, "标本上无压缩选择子字段可测");

        TchWritebackPlan[] plans =
        {
            PlanFor(target!.Handle, new TchFieldEdit(compressedSpan!.Field, compressedSpan.Index, 1.0)),
        };
        this._output.WriteLine($"compressed span: handle={target.Handle:X} {compressedSpan.Field}[{compressedSpan.Index}] selector={compressedSpan.Selector}");

        string tmpSrc = TempCopy(src!);
        string tmpOut = TempPath();
        string shaSource = Sha256(src!);
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteWithPlan(tmpSrc, tmpOut, plans);
            this._output.WriteLine($"outcome ok={outcome.Ok} reason={outcome.Reason}");
            Assert.False(outcome.Ok, "压缩编码字段不可等长改写，必须 fail-closed");
            Assert.False(string.IsNullOrWhiteSpace(outcome.Reason));
            Assert.Contains("压缩", outcome.Reason!, StringComparison.Ordinal);
            Assert.False(File.Exists(tmpOut), "fail-closed 不得留下半成品输出文件");
            Assert.Equal(shaSource, Sha256(src!));
        }
        finally
        {
            File.Delete(tmpSrc);
            File.Delete(tmpOut);
        }
    }

    /// <summary>
    /// 合成路径兜底（brief：标本上找不到压缩字段时用合成载荷覆盖拒绝路径）：
    /// <see cref="TchSyntheticPayloads.Dim2V5"/> 的 origin.z 以 BitDouble(0.0) 写成选择子 2（压缩零）；
    /// 计划改 origin.z → 拒绝（错误含「压缩」）且不返回部分应用载荷；正对照改 origin.x 成功且等长；
    /// 另：ClassBytes 起点位偏移未捕获（ClassDataStartBits=0）→ fail-closed。
    /// </summary>
    [Fact]
    public void WriteWithPlan_CompressedField_SyntheticPayload_IsRejected()
    {
        TchRawPayload synthetic = TchSyntheticPayloads.Dim2V5(0xA1, null, 1.5, 2.5, new[] { 3.0 });
        TchRawPayload rawOnly = synthetic with { ClassBytes = null };

        (TchRawPayload? patched, string? error) =
            TchWritebackService.ApplyEditsToPayload(rawOnly, new[] { new TchFieldEdit("origin.z", 0, 1.0) });
        Assert.Null(patched);
        Assert.NotNull(error);
        Assert.Contains("压缩", error!, StringComparison.Ordinal);

        // 正对照：origin.x（选择子 0）可等长改写，其余字段不变
        (patched, error) = TchWritebackService.ApplyEditsToPayload(
            rawOnly, new[] { new TchFieldEdit("origin.x", 0, 9.5) });
        Assert.Null(error);
        Assert.NotNull(patched);
        Assert.Equal(rawOnly.RawBytes.Length, patched!.RawBytes.Length);
        TchDim2V5Result decoded = TchDim2V5Decoder.Decode(patched.RawBytes)!;
        Assert.True(SameBits(decoded.Origin.X, 9.5));
        Assert.True(SameBits(decoded.Origin.Y, 2.5));
        Assert.Equal(3.0, Assert.Single(decoded.Segments));

        // ClassBytes 起点位偏移未捕获（合成载荷 ClassDataStartBits=0）→ fail-closed，不猜偏移
        (patched, error) = TchWritebackService.ApplyEditsToPayload(
            synthetic, new[] { new TchFieldEdit("origin.x", 0, 9.5) });
        Assert.Null(patched);
        Assert.NotNull(error);
        Assert.Contains("未捕获", error!, StringComparison.Ordinal);
    }
}
