using System.Text.Json;
using CadAgent.View.Rendering;

namespace CadAgent.PerfBaseline;

/// <summary>
/// 单用例全量指标容器（自 Program.cs 抽出，字段语义与原私有类一致）。
/// Key/Sha256 供 --corpus 模式回填（相对语料根的路径 + 内容指纹）；
/// ToEntry() 投影为 spec §7.3 基线 JSON 条目。
/// </summary>
internal sealed class Metrics
{
    public string Name = "";
    public string Kind = "";
    public bool Targets;
    public long SourceBytes;
    public double LoadSourceMs = -1;
    public double LoadWorkingMs = -1;
    public double LoadNoSourceMs = -1;
    public double WriteMs = -1;
    public bool? SourceUntouched;
    public bool? NoSourceReread;
    public string CensusState = "";
    public int UnparsedCount = -1;
    public int TopEntities;
    public double BuildMs;
    public double IndexBuildMs;
    public int ItemCount;
    public int HatchPoints;
    public int TextItems;
    public double HashColdMs;
    public double HashRepeatMs;
    public double HashInvalidateMs = -1;
    public long HashRevision = -1;
    public bool HashEqual;
    public double SnapshotMs;
    /// <summary>冷首渲观测值；目标判定只消费 SnapshotWarmMs。</summary>
    public double SnapshotColdMs;
    public int SnapshotKb;
    public double SnapshotWarmMs;
    public double RefinedFrameMs;
    public double RefinedEncodeMs;
    public double RefinedWarmMs;
    public double InteractiveFrameMs;
    public double InteractiveFrameMinMs;
    public double InteractiveFrameMaxMs;
    public bool InteractiveBlitNoRebuild;
    public IReadOnlyList<double> InteractiveFrameSamples = Array.Empty<double>();
    public double InteractiveRebuildMs;
    public double InteractiveRebuildMedianMs;
    public double InteractiveRebuildMinMs;
    public IReadOnlyList<double> InteractiveRebuildSamples = Array.Empty<double>();
    public bool InteractiveRebuildRebuilt;
    public RenderQuality InteractiveRebuildQuality;
    // Task 3 渲染配置注入证据（仅 markdown 明细；不进基线 JSON 契约）：
    // 冷 Refined 帧基元层 LOD 降级计数 + 平移段画布状态注记（「概览」等）。
    public int RefinedBaseTextSkipped;
    public int RefinedBaseHatchDowngraded;
    public string PanRenderNote = "";
    public double HitMedianTotalMs;
    public double HitMedianPerCallMs;
    public double HitMinTotalMs;
    public double HitMaxTotalMs;
    public IReadOnlyList<double> HitSamples = Array.Empty<double>();
    public int HitCount;
    public long ManagedMb;

    // 切片 #4：快照分段（诊断口径）与块展开深度；-1=未测哨兵（沿 LoadSourceMs 约定）。
    public double SnapshotCropMs = -1;
    public double SnapshotDrawMs = -1;
    public double SnapshotEncodeMs = -1;
    public int MaxInsertDepth = -1;

    // --corpus 模式回填（非 corpus 场景保持默认值）
    public string Key = "";
    public string? Sha256;

    /// <summary>投影为基线 JSON 条目（spec §7.3）：load 优先源首载，合成/无源首载时退回 working 载；
    /// snapshotMs 记暖值（min-of-2 重复快照，spec §2.2 判定口径「快照 RenderPng（暖）」），
    /// 冷首渲另存 snapshotColdMs 仅记录不判定。</summary>
    public BaselineEntry ToEntry() => new(Name, Kind, SourceBytes, ItemCount,
        InteractiveFrameMs, HitMedianPerCallMs, RefinedFrameMs, SnapshotWarmMs, SnapshotMs,
        InteractiveRebuildMedianMs,
        LoadSourceMs < 0 ? LoadWorkingMs : LoadSourceMs, BuildMs, IndexBuildMs, HashColdMs,
        ManagedMb, Sha256,
        SnapshotCropMs < 0 ? null : SnapshotCropMs,
        SnapshotDrawMs < 0 ? null : SnapshotDrawMs,
        SnapshotEncodeMs < 0 ? null : SnapshotEncodeMs,
        MaxInsertDepth < 0 ? null : MaxInsertDepth);
}

/// <summary>基线 JSON 单图条目（spec §7.3 schemaVersion 1；时间 ms、内存 MB、内容 SHA-256 大写十六进制）。
/// SnapshotMs=暖值（min-of-2，判定口径 spec §2.2）；SnapshotColdMs=冷首渲（仅记录，不参与判定）。</summary>
internal sealed record BaselineEntry(string Name, string Kind, long SourceBytes, int ItemCount,
    double FrameMs, double HitPerItemMs, double RefinedMs, double SnapshotMs, double SnapshotColdMs,
    double RebuildMs,
    double LoadMs, double BuildMs, double IndexMs, double HashMs, long MemoryMb, string? Sha256,
    double? SnapshotCropMs = null, double? SnapshotDrawMs = null, double? SnapshotEncodeMs = null,
    int? MaxInsertDepth = null);

/// <summary>
/// 渲染图元聚合指标（合成已知图直钉入口，spec §5.4）：块展开最大深度 = 逐图元
/// ParentInsertChain?.Count ?? 0 取最大值，空列表=0。BenchSession 的 MaxInsertDepth
/// 唯一聚合口径（直钉见 PerfBaseline.Tests.SnapshotSegmentTests）。
/// </summary>
internal static class RenderItemMetrics
{
    public static int ComputeMaxInsertDepth(IReadOnlyList<RenderItem> items) =>
        items.Count == 0 ? 0 : items.Max(i => i.ParentInsertChain?.Count ?? 0);
}

/// <summary>
/// 基线 JSON 顶层文档（spec §7.3）：Drawings 键 = 相对语料根路径（无绝对路径）；
/// 供后续回归对比工具（--baseline/--compare）复用。
/// </summary>
internal sealed record BaselineFile(int SchemaVersion, string MachineTag, DateTime CapturedAtUtc,
    string Framework, string Os, int Samples, Dictionary<string, BaselineEntry> Drawings);

/// <summary>
/// 基线/汇总 JSON 的统一序列化配置（spec §7.3：键一律 camelCase，缩进便于 diff；
/// 相对路径键统一正斜杠）。PropertyNameCaseInsensitive 仅为兼容历史 PascalCase 产物的
/// --reserialize 迁移读取，写出面永远是 camelCase；后续工具（--baseline/--compare）
/// 读入必须走 ReadSummary/ReadManifest（先校验、键归一，再返回）。
/// </summary>
internal static class BaselineJson
{
    /// <summary>当前基线 JSON schema 版本（spec §7.3）。</summary>
    public const int SchemaVersion = 1;

    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>
    /// 读入基线/汇总 JSON 并校验（spec §7.3）：文档非空、schemaVersion==1、drawings 非空引用、
    /// 键非空且归一为正斜杠、条目非 null、归一后无键碰撞。校验失败抛异常（不产生任何写出副作用）。
    /// </summary>
    public static BaselineFile ReadSummary(string json, string origin)
    {
        var file = JsonSerializer.Deserialize<BaselineFile>(json, Options)
            ?? throw new InvalidOperationException("not a BaselineFile JSON document: " + origin);
        if (file.SchemaVersion != SchemaVersion)
        {
            throw new InvalidOperationException(
                $"unsupported schemaVersion {file.SchemaVersion} (expected {SchemaVersion}): {origin}");
        }
        if (file.Drawings is null)
            throw new InvalidOperationException("baseline JSON missing drawings object: " + origin);
        var dict = new Dictionary<string, BaselineEntry>(file.Drawings.Count, StringComparer.Ordinal);
        foreach (var pair in file.Drawings)
        {
            string key = Corpus.NormalizeRelativePath(pair.Key);
            if (key.Length == 0)
                throw new InvalidOperationException("baseline JSON drawings contains an empty key: " + origin);
            if (pair.Value is null)
                throw new InvalidOperationException("baseline JSON drawings entry is null: " + key + " in " + origin);
            dict[key] = pair.Value;
        }
        if (dict.Count != file.Drawings.Count)
            throw new InvalidOperationException("baseline JSON keys collide after slash-normalization: " + origin);
        return file with { Drawings = dict };
    }

    /// <summary>
    /// 读入语料清单 JSON 并校验：文档非空、files 非空引用、relativePath 非空且归一为正斜杠、
    /// 条目非 null、归一后无碰撞。校验失败抛异常（不产生任何写出副作用）。
    /// </summary>
    public static CorpusManifest ReadManifest(string json, string origin)
    {
        var manifest = JsonSerializer.Deserialize<CorpusManifest>(json, Options)
            ?? throw new InvalidOperationException("not a CorpusManifest JSON document: " + origin);
        if (manifest.Files is null)
            throw new InvalidOperationException("manifest JSON missing files array: " + origin);
        var list = new List<CorpusManifestEntry>(manifest.Files.Count);
        foreach (CorpusManifestEntry? e in manifest.Files)
        {
            if (e is null)
                throw new InvalidOperationException("manifest JSON files contains a null entry: " + origin);
            string key = Corpus.NormalizeRelativePath(e.RelativePath);
            if (key.Length == 0)
                throw new InvalidOperationException("manifest JSON files contains an empty relativePath: " + origin);
            list.Add(e with { RelativePath = key });
        }
        if (list.Select(x => x.RelativePath).Distinct(StringComparer.Ordinal).Count() != list.Count)
            throw new InvalidOperationException("manifest JSON paths collide after slash-normalization: " + origin);
        return manifest with { Files = list };
    }
}
