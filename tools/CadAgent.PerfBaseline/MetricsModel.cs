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
    public double HitMedianTotalMs;
    public double HitMedianPerCallMs;
    public double HitMinTotalMs;
    public double HitMaxTotalMs;
    public IReadOnlyList<double> HitSamples = Array.Empty<double>();
    public int HitCount;
    public long ManagedMb;

    // --corpus 模式回填（非 corpus 场景保持默认值）
    public string Key = "";
    public string? Sha256;

    /// <summary>投影为基线 JSON 条目（spec §7.3）：load 优先源首载，合成/无源首载时退回 working 载。</summary>
    public BaselineEntry ToEntry() => new(Name, Kind, SourceBytes, ItemCount,
        InteractiveFrameMs, HitMedianPerCallMs, RefinedFrameMs, SnapshotMs, InteractiveRebuildMedianMs,
        LoadSourceMs < 0 ? LoadWorkingMs : LoadSourceMs, BuildMs, IndexBuildMs, HashColdMs,
        ManagedMb, Sha256);
}

/// <summary>基线 JSON 单图条目（spec §7.3 schemaVersion 1；时间 ms、内存 MB、内容 SHA-256 大写十六进制）。</summary>
internal sealed record BaselineEntry(string Name, string Kind, long SourceBytes, int ItemCount,
    double FrameMs, double HitPerItemMs, double RefinedMs, double SnapshotMs, double RebuildMs,
    double LoadMs, double BuildMs, double IndexMs, double HashMs, long MemoryMb, string? Sha256);

/// <summary>
/// 基线 JSON 顶层文档（spec §7.3）：Drawings 键 = 相对语料根路径（无绝对路径）；
/// 供后续回归对比工具（--baseline/--compare）复用。
/// </summary>
internal sealed record BaselineFile(int SchemaVersion, string MachineTag, DateTime CapturedAtUtc,
    string Framework, string Os, int Samples, Dictionary<string, BaselineEntry> Drawings);

/// <summary>
/// 基线/汇总 JSON 的统一序列化配置（spec §7.3：键一律 camelCase，缩进便于 diff）。
/// PropertyNameCaseInsensitive 仅为兼容历史 PascalCase 产物的 --reserialize 迁移读取，
/// 写出面永远是 camelCase；后续工具（--baseline/--compare）读入也应复用本配置。
/// </summary>
internal static class BaselineJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };
}
