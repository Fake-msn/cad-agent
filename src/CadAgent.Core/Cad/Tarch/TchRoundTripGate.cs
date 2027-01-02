// 天正 TCH 写回往返保真门禁①②（纯函数，零 I/O、不在内部抛异常）。
// 依据：docs/superpowers/specs/2026-12-30-tch-writeback-pipeline-design.md §6 / §4.2；
//       SDD R-G0-d（identity 门追加非 TCH 文档级比对：类型直方图 / 句柄集合 / 文本值多重集）。

using System.Globalization;
using System.Text;
using ACadSharp;
using ACadSharp.Classes;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Objects;
using ACadSharp.Tables;

namespace CadAgent.Core.Cad.Tarch;

/// <summary>
/// 门禁结果：<paramref name="Passed"/> 为 false 时 <paramref name="Failures"/> 至少 1 条，
/// 每条以失败码为前缀（missing / unexpected-handle / unmodified-changed / length-changed /
/// edit-not-applied / plan-invalid / doc-*）。
/// <paramref name="Notes"/> 为已记录但不判失败的观察项（AC1018 文本值差异，见 R-G0-d）。
/// </summary>
public sealed record TchGateResult(bool Passed, IReadOnlyList<string> Failures)
{
    /// <summary>非判定性观察项（如 AC1018 文本值差异：记录但不判失败）。</summary>
    public IReadOnlyList<string> Notes { get; init; } = Array.Empty<string>();
}

/// <summary>
/// 非 TCH 文档级快照（R-G0-d）：已识别实体（排除 <see cref="UnknownEntity"/>）的
/// 类型直方图 / 句柄集合（排序、含重数）/ 文本值多重集（<see cref="TextEntity"/> + <see cref="MText"/>，排序）。
/// 口径与 Gate 0 G0-2 探针一致：TCH 图元与代理未知图元不在本快照口径内（由 TCH 载荷门禁负责）。
/// </summary>
public sealed record TchDocumentSnapshot(
    ACadVersion Version,
    IReadOnlyDictionary<string, int> TypeHistogram,
    IReadOnlyList<ulong> Handles,
    IReadOnlyList<string> TextValues)
{
    /// <summary>
    /// 非实体对象层快照：每项为 <c>类型全名|句柄(十六进制)|名称</c>，按序数排序。
    /// </summary>
    public IReadOnlyList<string> Objects { get; init; } = Array.Empty<string>();

    /// <summary>
    /// 类号表快照：每项为 <c>DxfName=ClassNumber</c>，按序数排序。
    /// 写侧不得重排类号（TCH 载荷按字节原样写回、内嵌源类号）；写前写后必须强等。
    /// </summary>
    public IReadOnlyList<string> ClassNumbers { get; init; } = Array.Empty<string>();
}

/// <summary>
/// 往返保真门禁①②：
/// ① 语义：目标对象（在 plans 内）用对应解码器再解，被改字段等于目标值、其余字段等于源；
/// ② 结构：非目标对象各流逐字相等、目标对象各流长度不变、handle 集合相等。
/// 文档级（<see cref="EvaluateDocuments"/>）：非 TCH 实体类型直方图 / 句柄集合强等；
/// 文本值 AC1024+ 强等，AC1018 及更早仅记录差异（写侧 CJK 有损为既有实证）。
/// </summary>
public static class TchRoundTripGate
{
    private const string Dim2ClassName = "TCH_DIMENSION2";

    /// <summary>
    /// 载荷级门禁①②（brief 接口）。空集合 → Passed；null 参数按空集合处理；不抛异常。
    /// </summary>
    public static TchGateResult Evaluate(
        IReadOnlyList<TchRawPayload> before,
        IReadOnlyList<TchRawPayload> after,
        IReadOnlyList<TchWritebackPlan> plans)
    {
        var failures = new List<string>();
        Dictionary<ulong, TchRawPayload> beforeByHandle = indexByHandle(before);
        Dictionary<ulong, TchRawPayload> afterByHandle = indexByHandle(after);
        Dictionary<ulong, List<TchFieldEdit>> planByHandle = indexPlans(plans, failures);

        // ② handle 集合相等：源有后缺 → missing；后多源无 → unexpected-handle
        foreach (KeyValuePair<ulong, TchRawPayload> kv in beforeByHandle)
        {
            if (!afterByHandle.ContainsKey(kv.Key))
            {
                failures.Add($"missing: handle {kv.Key:X}（{kv.Value.DxfClassName}）在输出载荷中缺失");
            }
        }
        foreach (KeyValuePair<ulong, TchRawPayload> kv in afterByHandle)
        {
            if (!beforeByHandle.ContainsKey(kv.Key))
            {
                failures.Add($"unexpected-handle: handle {kv.Key:X}（{kv.Value.DxfClassName}）在源载荷中不存在");
            }
        }
        // plan 指向源不存在的句柄 → fail-closed（不得静默忽略计划）
        foreach (KeyValuePair<ulong, List<TchFieldEdit>> kv in planByHandle)
        {
            if (!beforeByHandle.ContainsKey(kv.Key))
            {
                failures.Add($"edit-not-applied: plan 目标句柄 {kv.Key:X} 在源载荷中不存在");
            }
        }

        foreach (KeyValuePair<ulong, TchRawPayload> kv in beforeByHandle)
        {
            if (!afterByHandle.TryGetValue(kv.Key, out TchRawPayload? afterPayload))
            {
                continue;
            }
            planByHandle.TryGetValue(kv.Key, out List<TchFieldEdit>? edits);
            if (edits is null || edits.Count == 0)
            {
                checkUnmodifiedObject(kv.Value, afterPayload, failures);
            }
            else
            {
                checkTargetObject(kv.Value, afterPayload, edits, failures);
            }
        }

        return new TchGateResult(failures.Count == 0, failures);
    }

    // —— ② 结构：非目标对象三流逐字相等（+ 类名不变）——

    private static void checkUnmodifiedObject(TchRawPayload before, TchRawPayload after, List<string> failures)
    {
        ulong handle = before.Handle;
        if (!string.Equals(before.DxfClassName, after.DxfClassName, StringComparison.Ordinal))
        {
            failures.Add($"unmodified-changed: handle {handle:X} 类名 {before.DxfClassName} → {after.DxfClassName}");
            return;
        }
        var diffs = new List<string>(4);
        if (!bytesEqual(before.RawBytes, after.RawBytes)) diffs.Add("RawBytes");
        if (!bytesEqual(before.ClassBytes, after.ClassBytes)) diffs.Add("ClassBytes");
        if (!bytesEqual(before.TextBytes, after.TextBytes)) diffs.Add("TextBytes");
        if (!bytesEqual(before.HandleBytes, after.HandleBytes)) diffs.Add("HandleBytes");
        if (diffs.Count > 0)
        {
            failures.Add(
                $"unmodified-changed: handle {handle:X}（{before.DxfClassName}）未在计划中的对象流字节不同：{string.Join("/", diffs)}");
        }
    }

    // —— 目标对象：结构长度不变 + 语义（被改字段等于目标值、其余字段等于源）——

    private static void checkTargetObject(
        TchRawPayload before, TchRawPayload after, List<TchFieldEdit> edits, List<string> failures)
    {
        ulong handle = before.Handle;
        if (!string.Equals(before.DxfClassName, after.DxfClassName, StringComparison.Ordinal))
        {
            failures.Add($"unmodified-changed: handle {handle:X} 类名 {before.DxfClassName} → {after.DxfClassName}");
            return;
        }

        // ② 目标对象各流长度不变（含 null 性）；长度变了解码无意义，不追加语义噪声
        var lengthDiffs = new List<string>(4);
        checkStreamLength("RawBytes", before.RawBytes, after.RawBytes, handle, lengthDiffs, failures);
        checkStreamLength("ClassBytes", before.ClassBytes, after.ClassBytes, handle, lengthDiffs, failures);
        checkStreamLength("TextBytes", before.TextBytes, after.TextBytes, handle, lengthDiffs, failures);
        checkStreamLength("HandleBytes", before.HandleBytes, after.HandleBytes, handle, lengthDiffs, failures);
        if (lengthDiffs.Count > 0)
        {
            return;
        }

        // ① 语义：两侧都用对应解码器再解
        Dim2View? source = decodeDim2(before);
        Dim2View? target = decodeDim2(after);
        if (source is null || target is null)
        {
            failures.Add(
                $"edit-not-applied: handle {handle:X} 载荷无法按 {Dim2ClassName} 解码（源 {(source is null ? "解码失败" : "可解")} / 输出 {(target is null ? "解码失败" : "可解")}）");
            return;
        }

        // 被改字段等于目标值
        foreach (TchFieldEdit? edit in edits)
        {
            if (edit is null)
            {
                failures.Add($"edit-not-applied: handle {handle:X} 计划含空编辑项");
                continue;
            }
            if (!double.IsFinite(edit.Value))
            {
                failures.Add(
                    $"edit-not-applied: handle {handle:X} 字段 {edit.Field}[{edit.Index}] 目标值非有限（{edit.Value}）");
                continue;
            }
            if (!tryGetFieldValue(target, edit.Field, edit.Index, out double actual))
            {
                failures.Add(
                    $"edit-not-applied: handle {handle:X} 字段 {edit.Field}[{edit.Index}] 在输出载荷中不可解");
                continue;
            }
            if (!sameBits(actual, edit.Value))
            {
                failures.Add(
                    $"edit-not-applied: handle {handle:X} 字段 {edit.Field}[{edit.Index}] 目标 {edit.Value:R} 实际 {actual:R}");
            }
        }

        // 未改字段与源逐字段相等（忽略被改 (Field, Index)）
        var edited = new HashSet<(string Field, int Index)>();
        foreach (TchFieldEdit? edit in edits)
        {
            if (edit is not null)
            {
                edited.Add((edit.Field, edit.Index));
            }
        }
        checkDecodedEquality(source, target, edited, handle, failures);
    }

    private static void checkStreamLength(
        string name, byte[]? before, byte[]? after, ulong handle, List<string> lengthDiffs, List<string> failures)
    {
        if ((before is null) != (after is null))
        {
            lengthDiffs.Add(name);
            failures.Add(
                $"length-changed: handle {handle:X} {name} 存在性变化（源 {(before is null ? "null" : $"{before.Length} 字节")} → 输出 {(after is null ? "null" : $"{after.Length} 字节")}）");
            return;
        }
        if (before is not null && after is not null && before.Length != after.Length)
        {
            lengthDiffs.Add(name);
            failures.Add($"length-changed: handle {handle:X} {name} 长度 {before.Length} → {after.Length}");
        }
    }

    private static void checkDecodedEquality(
        Dim2View source, Dim2View target, HashSet<(string Field, int Index)> edited, ulong handle, List<string> failures)
    {
        if (source.Ver != target.Ver)
        {
            failures.Add($"unmodified-changed: handle {handle:X} Ver {source.Ver} → {target.Ver}");
        }
        if (source.Ver2 != target.Ver2)
        {
            failures.Add($"unmodified-changed: handle {handle:X} Ver2 {source.Ver2} → {target.Ver2}");
        }
        if (source.Layout != target.Layout)
        {
            failures.Add($"unmodified-changed: handle {handle:X} Layout {source.Layout} → {target.Layout}");
        }
        if (source.Flags != target.Flags)
        {
            failures.Add($"unmodified-changed: handle {handle:X} flags {source.Flags} → {target.Flags}");
        }

        compareNumeric("origin.x", 0, source.OriginX, target.OriginX, edited, handle, failures);
        compareNumeric("origin.y", 0, source.OriginY, target.OriginY, edited, handle, failures);
        compareNumeric("origin.z", 0, source.OriginZ, target.OriginZ, edited, handle, failures);
        compareNumeric("dir", 0, source.Dir, target.Dir, edited, handle, failures);
        compareNumeric("off", 0, source.Off, target.Off, edited, handle, failures);

        if (source.Segments.Count != target.Segments.Count)
        {
            failures.Add($"unmodified-changed: handle {handle:X} 段数 {source.Segments.Count} → {target.Segments.Count}");
        }
        else
        {
            for (int i = 0; i < source.Segments.Count; i++)
            {
                compareNumeric("segment", i, source.Segments[i], target.Segments[i], edited, handle, failures);
            }
        }

        if (!textEntriesEqual(source.TextEntries, target.TextEntries))
        {
            failures.Add(
                $"unmodified-changed: handle {handle:X} 文本表 {source.TextEntries.Count} 项 → {target.TextEntries.Count} 项（内容不等）");
        }

        // 点表（flags&2）：按 (Field, Index) 逐项比对；结构（键集合）也必须一致
        var pointKeys = new HashSet<(string Field, int Index)>(source.Points.Keys);
        pointKeys.UnionWith(target.Points.Keys);
        foreach ((string field, int index) in pointKeys.OrderBy(k => k.Field, StringComparer.Ordinal).ThenBy(k => k.Index))
        {
            if (edited.Contains((field, index)))
            {
                continue;
            }
            bool hasSource = source.Points.TryGetValue((field, index), out double sv);
            bool hasTarget = target.Points.TryGetValue((field, index), out double tv);
            if (!hasSource || !hasTarget)
            {
                failures.Add(
                    $"unmodified-changed: handle {handle:X} 点表 {field}[{index}] 结构变化（源 {(hasSource ? "有" : "无")} / 输出 {(hasTarget ? "有" : "无")}）");
                continue;
            }
            if (!sameBits(sv, tv))
            {
                failures.Add($"unmodified-changed: handle {handle:X} 字段 {field}[{index}] {sv:R} → {tv:R}");
            }
        }
    }

    private static void compareNumeric(
        string field, int index, double source, double target,
        HashSet<(string Field, int Index)> edited, ulong handle, List<string> failures)
    {
        if (edited.Contains((field, index)))
        {
            return;
        }
        if (!sameBits(source, target))
        {
            failures.Add($"unmodified-changed: handle {handle:X} 字段 {field}[{index}] {source:R} → {target:R}");
        }
    }

    // —— 语义解码视图（TCH_DIMENSION2：有文本流走 AC1027 加密路，否则走 AC1018 V5 内联路）——

    private sealed class Dim2View
    {
        public int Ver;
        public int Ver2;
        public int Layout = -1;
        // 注：主数据流仅用于点表 span 读取（readPoints），不入视图
        public double OriginX;
        public double OriginY;
        public double OriginZ;
        public double Dir;
        public double Off;
        public IReadOnlyList<double> Segments = Array.Empty<double>();
        public int Flags;
        public IReadOnlyList<(int Key, string Text)> TextEntries = Array.Empty<(int, string)>();
        public IReadOnlyDictionary<(string Field, int Index), double> Points =
            new Dictionary<(string, int), double>();
    }

    private static Dim2View? decodeDim2(TchRawPayload payload)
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
                IReadOnlyList<TchFieldSpan> spans = TchFieldTrace.FromEnc(enc, main, strings);
                return new Dim2View
                {
                    // Ver/Ver2/Layout 来自解码结果（与 TchFieldTrace 同一读取来源）
                    Ver = enc.Ver,
                    Ver2 = enc.Ver2,
                    Layout = enc.Layout,
                    OriginX = enc.Origin.X,
                    OriginY = enc.Origin.Y,
                    OriginZ = enc.Origin.Z,
                    Dir = enc.D168,
                    Off = enc.D170,
                    Segments = enc.Segments,
                    Flags = enc.Flags,
                    TextEntries = enc.TextEntries,
                    Points = readPoints(main, spans),
                };
            }
            TchDim2V5Result? v5 = TchDim2V5Decoder.Decode(main);
            if (v5 is null)
            {
                return null;
            }
            IReadOnlyList<TchFieldSpan> v5Spans = TchFieldTrace.FromV5(v5, main);
            return new Dim2View
            {
                Ver = v5.Ver,
                Ver2 = v5.Ver2, // V5 无 Layout（-1 占位，两侧一致才相等）
                Layout = -1,
                OriginX = v5.Origin.X,
                OriginY = v5.Origin.Y,
                OriginZ = v5.Origin.Z,
                Dir = v5.DirectionRad,
                Off = v5.DimlineOffset,
                Segments = v5.Segments,
                Flags = v5.Flags,
                TextEntries = v5.TextEntries,
                Points = readPoints(main, v5Spans),
            };
        }
        catch
        {
            return null; // 只失败报告、不 throw
        }
    }

    private static IReadOnlyDictionary<(string Field, int Index), double> readPoints(
        byte[] main, IReadOnlyList<TchFieldSpan> spans)
    {
        var points = new Dictionary<(string, int), double>();
        foreach (TchFieldSpan span in spans)
        {
            if (span is null || (span.Field != "point.x" && span.Field != "point.y"))
            {
                continue;
            }
            if (span.Selector != 0 || span.BitLength != TchFieldTrace.RawDoubleSpanBits)
            {
                continue;
            }
            double? value = new TchBitReader(main, span.BitStart).ReadRawDouble();
            if (value is not null)
            {
                points[(span.Field, span.Index)] = value.Value;
            }
        }
        return points;
    }

    private static bool tryGetFieldValue(Dim2View view, string field, int index, out double value)
    {
        value = 0;
        switch (field)
        {
            case "origin.x":
                value = view.OriginX;
                return index == 0;
            case "origin.y":
                value = view.OriginY;
                return index == 0;
            case "origin.z":
                value = view.OriginZ;
                return index == 0;
            case "dir":
                value = view.Dir;
                return index == 0;
            case "off":
                value = view.Off;
                return index == 0;
            case "segment":
                if (index >= 0 && index < view.Segments.Count)
                {
                    value = view.Segments[index];
                    return true;
                }
                return false;
            case "point.x":
            case "point.y":
                return view.Points.TryGetValue((field, index), out value);
            default:
                return false;
        }
    }

    // —— 文档级非 TCH 比对（R-G0-d）——

    /// <summary>
    /// 从文档模型取非 TCH 快照：遍历全部块记录（含模型/图纸空间与块定义），排除 UnknownEntity；
    /// 类型直方图按托管类型名、句柄排序、文本值（TextEntity/MText）按序数排序。null 文档返回空快照。
    /// </summary>
    public static TchDocumentSnapshot Snapshot(CadDocument doc)
    {
        var histogram = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var handles = new List<ulong>();
        var texts = new List<string>();
        var objects = new List<string>();
        var classNumbers = new List<string>();
        if (doc is not null)
        {
            foreach (BlockRecord record in doc.BlockRecords)
            {
                foreach (Entity entity in record.Entities)
                {
                    if (entity is null || entity is UnknownEntity)
                    {
                        continue; // TCH 与代理未知图元不进非 TCH 口径
                    }
                    string typeName = entity.GetType().Name;
                    histogram[typeName] = histogram.TryGetValue(typeName, out int count) ? count + 1 : 1;
                    handles.Add(entity.Handle);
                    if (entity is TextEntity text)
                    {
                        texts.Add(text.Value ?? string.Empty);
                    }
                    else if (entity is MText mtext)
                    {
                        texts.Add(mtext.Value ?? string.Empty);
                    }
                }
            }

            // 对象层（表条目 / 字典 / XRecord / 视觉样式 / 动态块对象等）：实体已由上面覆盖，这里只取非实体
            foreach (CadObject item in DwgWriteDropPolicy.AllObjects(doc))
            {
                if (item is Entity)
                {
                    continue;
                }

                string name = item is TableEntry entry ? entry.Name ?? string.Empty : string.Empty;
                string entryText = $"{item.GetType().FullName}|{item.Handle:X}|{name}";
                string? fingerprint = fieldFingerprint(item);
                if (fingerprint is not null)
                {
                    entryText += $"|fp={fingerprint}";
                }

                objects.Add(entryText);
            }

            foreach (DxfClass dxfClass in doc.Classes)
            {
                classNumbers.Add($"{dxfClass.DxfName}={dxfClass.ClassNumber}");
            }
        }
        handles.Sort();
        texts.Sort(StringComparer.Ordinal);
        objects.Sort(StringComparer.Ordinal);
        classNumbers.Sort(StringComparer.Ordinal);
        return new TchDocumentSnapshot(
            doc?.Header?.Version ?? ACadVersion.Unknown, histogram, handles, texts)
        {
            Objects = objects,
            ClassNumbers = classNumbers,
        };
    }

    /// <summary>
    /// 文档级门禁（R-G0-d）：版本不变、类型直方图强等、句柄集合强等、非实体对象集合强等（所有版本）；
    /// 文本值 AC1024+ 强等，AC1018 及更早仅记录到 <see cref="TchGateResult.Notes"/> 不判失败。
    /// 对象层豁免应优先按句柄（<paramref name="exemptObjectHandles"/> = 登记 drop 的 Handle + 归属连带句柄），
    /// 写回服务走句柄级、不按类型豁免（混合场景保护：同类未登记对象丢失仍判失败）；
    /// <paramref name="exemptObjectTypes"/> 为显式调用方保留的类型级豁免，从对象层两侧一并剔除后比对。
    /// </summary>
    public static TchGateResult EvaluateDocuments(
        TchDocumentSnapshot before,
        TchDocumentSnapshot after,
        IReadOnlyCollection<string>? exemptObjectTypes = null,
        IReadOnlyCollection<ulong>? exemptObjectHandles = null)
    {
        var failures = new List<string>();
        var notes = new List<string>();
        if (before is null || after is null)
        {
            failures.Add("doc-snapshot-missing: 文档快照为空（源/输出至少一侧缺失），fail-closed");
            return new TchGateResult(false, failures);
        }

        if (before.Version != after.Version)
        {
            failures.Add($"doc-version-changed: 版本 {before.Version} → {after.Version}");
        }

        // 类号表（强等）：写侧不得重排类号——TCH 载荷按字节原样写回、内嵌源类号，重排会让对象读回映射到别的类
        List<string> beforeClassNumbers = (before.ClassNumbers ?? Array.Empty<string>()).OrderBy(s => s, StringComparer.Ordinal).ToList();
        List<string> afterClassNumbers = (after.ClassNumbers ?? Array.Empty<string>()).OrderBy(s => s, StringComparer.Ordinal).ToList();
        if (!beforeClassNumbers.SequenceEqual(afterClassNumbers, StringComparer.Ordinal))
        {
            var beforeClassSet = new HashSet<string>(beforeClassNumbers, StringComparer.Ordinal);
            var afterClassSet = new HashSet<string>(afterClassNumbers, StringComparer.Ordinal);
            List<string> missingClasses = beforeClassNumbers.Where(s => !afterClassSet.Contains(s)).ToList();
            List<string> extraClasses = afterClassNumbers.Where(s => !beforeClassSet.Contains(s)).ToList();
            string classSample = string.Empty;
            if (missingClasses.Count > 0)
            {
                classSample += $"；源有后无样例 {string.Join(", ", missingClasses.Take(5))}";
            }
            if (extraClasses.Count > 0)
            {
                classSample += $"；输出多出样例 {string.Join(", ", extraClasses.Take(5))}";
            }
            failures.Add(
                $"doc-class-numbers-differ: 类号表不等（源 {beforeClassNumbers.Count} / 输出 {afterClassNumbers.Count}，差异 {missingClasses.Count} 项{classSample}）");
        }

        // 类型直方图（强等）
        var keys = new SortedSet<string>(StringComparer.Ordinal);
        if (before.TypeHistogram is not null)
        {
            foreach (string key in before.TypeHistogram.Keys)
            {
                keys.Add(key);
            }
        }
        if (after.TypeHistogram is not null)
        {
            foreach (string key in after.TypeHistogram.Keys)
            {
                keys.Add(key);
            }
        }
        foreach (string key in keys)
        {
            int bc = 0;
            int ac = 0;
            before.TypeHistogram?.TryGetValue(key, out bc);
            after.TypeHistogram?.TryGetValue(key, out ac);
            if (bc != ac)
            {
                failures.Add($"doc-type-histogram-differs: 类型 {key} 计数 {bc} → {ac}");
            }
        }

        // 句柄集合（强等，含重数）
        List<ulong> bh = (before.Handles ?? Array.Empty<ulong>()).OrderBy(h => h).ToList();
        List<ulong> ah = (after.Handles ?? Array.Empty<ulong>()).OrderBy(h => h).ToList();
        if (!bh.SequenceEqual(ah))
        {
            var beforeSet = new HashSet<ulong>(bh);
            var afterSet = new HashSet<ulong>(ah);
            List<ulong> missing = beforeSet.Where(h => !afterSet.Contains(h)).OrderBy(h => h).ToList();
            List<ulong> extra = afterSet.Where(h => !beforeSet.Contains(h)).OrderBy(h => h).ToList();
            string sample = string.Empty;
            if (missing.Count > 0)
            {
                sample += $"；缺失样例 {string.Join(",", missing.Take(5).Select(h => h.ToString("X")))}";
            }
            if (extra.Count > 0)
            {
                sample += $"；多出样例 {string.Join(",", extra.Take(5).Select(h => h.ToString("X")))}";
            }
            failures.Add(
                $"doc-handle-set-differs: 非 TCH 句柄集合不等（源 {bh.Count} / 输出 {ah.Count}，缺失 {missing.Count}，多出 {extra.Count}{sample}）");
        }

        // 文本值多重集：AC1024+ 强等；AC1018 及更早只记录差异（写侧 CJK 有损为既有实证）
        List<string> bt = (before.TextValues ?? Array.Empty<string>()).OrderBy(t => t, StringComparer.Ordinal).ToList();
        List<string> at = (after.TextValues ?? Array.Empty<string>()).OrderBy(t => t, StringComparer.Ordinal).ToList();
        if (!bt.SequenceEqual(at, StringComparer.Ordinal))
        {
            string detail = describeTextDiff(bt, at);
            if (before.Version >= ACadVersion.AC1024)
            {
                failures.Add($"doc-text-differs: 文本值多重集不等（{detail}）");
            }
            else
            {
                notes.Add($"doc-text-differs（{before.Version} 仅记录不判失败）：{detail}");
            }
        }

        // 对象层（非实体对象：表条目 / 字典 / XRecord / 视觉样式 / 动态块对象等）强等；
        // 仅登记放行的句柄（exemptObjectHandles = drop 自身句柄 + 归属连带句柄）——以及显式给定的
        // exemptObjectTypes——从两侧一并剔除后比对；无法归属的缺失一律判失败。
        // 句柄级豁免为默认口径（G3-2）：同类未登记对象的丢失不得被同类豁免掩盖。
        List<string> bo = filterObjects(before.Objects, exemptObjectTypes, exemptObjectHandles);
        List<string> ao = filterObjects(after.Objects, exemptObjectTypes, exemptObjectHandles);
        HashSet<ulong> fieldDiffHandles = addObjectFieldFailures(bo, ao, failures);
        // 已判字段差异的同句柄条目不再进集合比较（同一根因只报一个失败码）
        List<string> boSetEntries = bo.Where(e => !isFieldDiffEntry(e, fieldDiffHandles)).ToList();
        List<string> aoSetEntries = ao.Where(e => !isFieldDiffEntry(e, fieldDiffHandles)).ToList();
        if (!boSetEntries.SequenceEqual(aoSetEntries, StringComparer.Ordinal))
        {
            var beforeSet = new HashSet<string>(boSetEntries, StringComparer.Ordinal);
            var afterSet = new HashSet<string>(aoSetEntries, StringComparer.Ordinal);
            List<string> missingObjects = boSetEntries.Where(o => !afterSet.Contains(o)).ToList();
            List<string> extraObjects = aoSetEntries.Where(o => !beforeSet.Contains(o)).ToList();
            string objectSample = string.Empty;
            if (missingObjects.Count > 0)
            {
                objectSample += $"；缺失样例 {string.Join(", ", missingObjects.Take(5))}";
            }
            if (extraObjects.Count > 0)
            {
                objectSample += $"；多出样例 {string.Join(", ", extraObjects.Take(5))}";
            }
            failures.Add(
                $"doc-object-set-differs: 非实体对象集合不等（源 {bo.Count} / 输出 {ao.Count}，缺失 {missingObjects.Count}，多出 {extraObjects.Count}{objectSample}）");
        }

        return new TchGateResult(failures.Count == 0, failures) { Notes = notes };
    }

    /// <summary>
    /// 剔除豁免项后按序数排序；null 视为空集。
    /// 条目形如 <c>类型全名|句柄(十六进制)|名称</c>：句柄按第二段匹配豁免句柄（默认口径，句柄级），
    /// 类型按第一段匹配显式给定的豁免类型（类型级，写回服务不传，避免掩盖同类未登记对象丢失）。
    /// </summary>
    private static List<string> filterObjects(
        IReadOnlyList<string>? objects,
        IReadOnlyCollection<string>? exemptObjectTypes,
        IReadOnlyCollection<ulong>? exemptObjectHandles)
    {
        var result = new List<string>();
        if (objects is null)
        {
            return result;
        }

        HashSet<string>? exemptTypes = exemptObjectTypes is null || exemptObjectTypes.Count == 0
            ? null
            : new HashSet<string>(exemptObjectTypes, StringComparer.Ordinal);
        HashSet<ulong>? exemptHandles = exemptObjectHandles is null || exemptObjectHandles.Count == 0
            ? null
            : new HashSet<ulong>(exemptObjectHandles);

        foreach (string item in objects)
        {
            if (item is null)
            {
                continue;
            }

            int first = item.IndexOf('|');
            if (first < 0)
            {
                result.Add(item);
                continue;
            }

            string typeName = item.Substring(0, first);
            if (exemptTypes is not null && exemptTypes.Contains(typeName))
            {
                continue;
            }

            if (exemptHandles is not null)
            {
                int second = item.IndexOf('|', first + 1);
                string handleText = second > first
                    ? item.Substring(first + 1, second - first - 1)
                    : item.Substring(first + 1);
                if (ulong.TryParse(handleText, System.Globalization.NumberStyles.HexNumber,
                        System.Globalization.CultureInfo.InvariantCulture, out ulong handle)
                    && exemptHandles.Contains(handle))
                {
                    continue;
                }
            }

            result.Add(item);
        }

        result.Sort(StringComparer.Ordinal);
        return result;
    }

    private static string describeTextDiff(List<string> before, List<string> after)
    {
        var lost = new List<string>(before);
        foreach (string value in after)
        {
            lost.Remove(value); // 多重集差（保留未匹配项）
        }
        var added = new List<string>(after);
        foreach (string value in before)
        {
            added.Remove(value);
        }
        string lostSample = string.Join("|", lost.Take(3).Select(shorten));
        string addedSample = string.Join("|", added.Take(3).Select(shorten));
        return $"源 {before.Count} 条 / 输出 {after.Count} 条，丢失 {lost.Count}，新增 {added.Count}"
            + (lost.Count > 0 ? $"；丢失样例 [{lostSample}]" : string.Empty)
            + (added.Count > 0 ? $"；新增样例 [{addedSample}]" : string.Empty);
    }

    private static string shorten(string text)
    {
        const int max = 24;
        return text.Length <= max ? text : text.Substring(0, max) + "…";
    }

    // —— 小工具 ——

    private static Dictionary<ulong, TchRawPayload> indexByHandle(IReadOnlyList<TchRawPayload>? payloads)
    {
        var map = new Dictionary<ulong, TchRawPayload>();
        if (payloads is null)
        {
            return map;
        }
        foreach (TchRawPayload? payload in payloads)
        {
            if (payload is not null && !map.ContainsKey(payload.Handle))
            {
                map[payload.Handle] = payload; // 同句柄重复时取首条（句柄集合口径）
            }
        }
        return map;
    }

    private static Dictionary<ulong, List<TchFieldEdit>> indexPlans(
        IReadOnlyList<TchWritebackPlan>? plans, List<string> failures)
    {
        var map = new Dictionary<ulong, List<TchFieldEdit>>();
        if (plans is null)
        {
            return map;
        }
        foreach (TchWritebackPlan? plan in plans)
        {
            if (plan is null)
            {
                continue;
            }
            if (!tryParseHandle(plan.Handle, out ulong handle))
            {
                failures.Add($"plan-invalid: 计划句柄无法解析为十六进制句柄（{plan.Handle ?? "<null>"}）");
                continue;
            }
            if (!map.TryGetValue(handle, out List<TchFieldEdit>? list))
            {
                list = new List<TchFieldEdit>();
                map[handle] = list;
            }
            if (plan.Edits is not null)
            {
                list.AddRange(plan.Edits);
            }
        }
        return map;
    }

    private static bool tryParseHandle(string? text, out ulong handle)
    {
        handle = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }
        string s = text.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            s = s.Substring(2);
        }
        if (s.Length == 0 || s.Length > 16)
        {
            return false;
        }
        return ulong.TryParse(s, System.Globalization.NumberStyles.HexNumber,
            System.Globalization.CultureInfo.InvariantCulture, out handle);
    }

    private static bool bytesEqual(byte[]? a, byte[]? b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }
        if (a is null || b is null)
        {
            return false;
        }
        return a.AsSpan().SequenceEqual(b);
    }

    private static bool sameBits(double a, double b) =>
        BitConverter.DoubleToInt64Bits(a) == BitConverter.DoubleToInt64Bits(b);

    private static bool textEntriesEqual(
        IReadOnlyList<(int Key, string Text)> a, IReadOnlyList<(int Key, string Text)> b)
    {
        if (ReferenceEquals(a, b))
        {
            return true;
        }
        if (a is null || b is null || a.Count != b.Count)
        {
            return false;
        }
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Key != b[i].Key || !string.Equals(a[i].Text, b[i].Text, StringComparison.Ordinal))
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// 对象层字段指纹：只覆盖 DWG 往返真正承载的字段（读侧会写回的字段），
    /// 用于门禁② 的字段级对账（存在性之外再保证字段不丢）。目前仅 DimensionAssociation；
    /// 其余类型返回 null（按存在性对账）。
    /// </summary>
    private static string? fieldFingerprint(CadObject item)
    {
        if (item is not DimensionAssociation association)
        {
            return null;
        }

        var sb = new StringBuilder();
        sb.Append("flags=").Append(association.AssociativityFlags.ToString());
        sb.Append(";trans=").Append(association.IsTransSpace ? "1" : "0");
        sb.Append(";rot=").Append(((byte)association.RotatedDimensionType).ToString(CultureInfo.InvariantCulture));
        sb.Append(";dim=").Append(handleText(association.Dimension));
        appendPointRef(sb, "p1", association.FirstPointRef);
        appendPointRef(sb, "p2", association.SecondPointRef);
        appendPointRef(sb, "p3", association.ThirdPointRef);
        appendPointRef(sb, "p4", association.FourthPointRef);
        return sb.ToString();
    }

    private static void appendPointRef(StringBuilder sb, string tag, DimensionAssociation.OsnapPointRef? pointRef)
    {
        sb.Append(';').Append(tag).Append('=');
        if (pointRef is null)
        {
            sb.Append('-');
            return;
        }

        sb.Append(((byte)pointRef.ObjectOsnapType).ToString(CultureInfo.InvariantCulture))
            .Append('/')
            .Append(handleText(pointRef.Geometry));
    }

    private static string handleText(CadObject? obj) => obj is null ? "-" : obj.Handle.ToString("X");

    private static bool tryParseEntryHandle(string entry, out ulong handle)
    {
        handle = 0;
        int first = entry.IndexOf('|');
        if (first < 0)
        {
            return false;
        }

        int second = entry.IndexOf('|', first + 1);
        if (second < 0)
        {
            return false;
        }

        string hex = entry.Substring(first + 1, second - first - 1);
        return ulong.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out handle);
    }

    /// <summary>对象层字段级对账：同句柄对象两侧都在但条目不同（字段指纹变化）→ 单独失败码。</summary>
    private static HashSet<ulong> addObjectFieldFailures(
        List<string> beforeEntries, List<string> afterEntries, List<string> failures)
    {
        var beforeByHandle = new Dictionary<ulong, string>();
        foreach (string entry in beforeEntries)
        {
            if (tryParseEntryHandle(entry, out ulong handle) && !beforeByHandle.ContainsKey(handle))
            {
                beforeByHandle[handle] = entry;
            }
        }

        var afterByHandle = new Dictionary<ulong, string>();
        foreach (string entry in afterEntries)
        {
            if (tryParseEntryHandle(entry, out ulong handle) && !afterByHandle.ContainsKey(handle))
            {
                afterByHandle[handle] = entry;
            }
        }

        var fieldDiffHandles = new HashSet<ulong>();
        foreach (KeyValuePair<ulong, string> kv in beforeByHandle.OrderBy(k => k.Key))
        {
            if (!afterByHandle.TryGetValue(kv.Key, out string? afterEntry))
            {
                continue;
            }

            if (string.Equals(kv.Value, afterEntry, StringComparison.Ordinal))
            {
                continue;
            }

            fieldDiffHandles.Add(kv.Key);
            failures.Add($"doc-object-fields-differ: handle {kv.Key:X} 对象条目不同（源 {kv.Value} / 输出 {afterEntry}）");
        }

        return fieldDiffHandles;
    }

    /// <summary>该条目是否属于已判字段差异的同句柄对（集合比较时剔除，避免同根因双报码）。</summary>
    private static bool isFieldDiffEntry(string entry, HashSet<ulong> fieldDiffHandles)
        => fieldDiffHandles.Count > 0
            && tryParseEntryHandle(entry, out ulong handle)
            && fieldDiffHandles.Contains(handle);
}
