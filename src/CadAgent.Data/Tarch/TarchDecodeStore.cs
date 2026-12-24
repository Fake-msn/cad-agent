using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.Tarch;

/// <summary>
/// 天正解码侧车（<projectDir>/.cadagent/tarch-decoded.json）：working copy 丢失 TCH 负载后
/// 二次加载仍可见解码记录。形态镜像 <see cref="UnparsedCensusStore"/>（SourcePath+SourceHash
/// 失配/损坏一律 fail-closed 空；Save 尽力写 + 原子落盘）。
/// <para>
/// <b>已知限制（同 UnparsedCensusStore 单文件多源互斥）</b>：一个项目一份 sidecar——第二源
/// Save 覆盖第一源，Load 靠 SourcePath+SourceHash 诚实返回空；多源场景记录仅最近源有效。
/// </para>
/// <para>
/// <b>脱敏口径</b>：记录载荷（handle/dxfClass/…）内无绝对路径；envelope 的 SourcePath 是
/// 校验用实现细节（镜像 UnparsedCensusStore 约定），不进 stdout/报告。
/// </para>
/// </summary>
public static class TarchDecodeStore
{
    private sealed record Sidecar(string SourcePath, string SourceHash,
        IReadOnlyList<TarchDecodedRecord> Records, string? Producer = null);

    /// <summary>写入侧车标（"CadAgent/<版本>"）：仅可观测；载入忽略，不参与信任判定。</summary>
    private static readonly string ProducerId =
        "CadAgent/" + (typeof(TarchDecodeStore).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(TarchDecodeStore).Assembly.GetName().Version?.ToString() ?? "unknown");

    private static string SidecarPath(string projectDir) =>
        Path.Combine(projectDir, ".cadagent", "tarch-decoded.json");

    private static string HashOf(string sourcePath)
    {
        using var fs = File.OpenRead(sourcePath);
        return Convert.ToHexString(SHA256.HashData(fs));
    }

    /// <summary>
    /// 载入（fail-closed）：SourcePath+SourceHash 全匹配且元素全合法才返回记录；sidecar 缺失/
    /// 损坏/源变化/记录 null/元素损坏（null 元素、Handle/DxfClass 缺失或列表字段 null）→ 一律空列表
    /// （调用方回退重新解码）。
    /// </summary>
    public static IReadOnlyList<TarchDecodedRecord> Load(string projectDir, string sourcePath)
    {
        string p = SidecarPath(projectDir);
        if (!File.Exists(p) || !File.Exists(sourcePath)) return Array.Empty<TarchDecodedRecord>();
        try
        {
            var sc = JsonSerializer.Deserialize<Sidecar>(File.ReadAllText(p), TarchJson.Opts);
            if (sc == null || sc.SourcePath != Path.GetFullPath(sourcePath) || sc.SourceHash != HashOf(sourcePath)
                || sc.Records == null)
                return Array.Empty<TarchDecodedRecord>();
            // Fix Round 1：JSON 合法 + 路径/哈希匹配但元素非法（[null]、缺必填的 {} 等）→ 整体
            // 拒绝，绝不把坏记录递给下游（TarchJson.Project 取 r.Handle 会 NRE 杀掉 extract）。
            // 校验级联镜像 UnparsedCensusStore：逐元素校验 throw → 下面 catch → 空。
            ValidateRecords(sc.Records);
            // R-5：坏 DimensionRun（null 列表或非有限数值）净化为 null；旧侧车无该字段本就为 null。
            return sc.Records
                .Select(r => r.DimensionRun is null ? r : r with { DimensionRun = SanitizeRun(r.DimensionRun) })
                .ToList();
        }
        catch
        {
            return Array.Empty<TarchDecodedRecord>();   // 损坏 sidecar 降级空（调用方重解码）
        }
    }

    /// <summary>
    /// 元素级有效性闸（镜像 <see cref="UnparsedCensus"/> 校验级联的失败模式：「JSON 合法 +
    /// 路径/哈希匹配但载荷非法 → 下游 NRE」）：null 元素或必填 Handle/DxfClass 为 null/空 →
    /// throw（由 <see cref="Load"/> 的 catch 降级空）。终审 Fix 4：TextItems/Properties/Warnings
    /// 列表必须非 null（手改侧车缺字段/显式 null 会令 extract 的 rec.TextItems.Where(...) NRE），
    /// 同判损坏——允许空列表，不允许 null。仅钉住会让投影/枚举炸掉的必填字段，不过度校验。
    /// </summary>
    private static void ValidateRecords(IReadOnlyList<TarchDecodedRecord> records)
    {
        foreach (var r in records)
            if (r is null || string.IsNullOrEmpty(r.Handle) || string.IsNullOrEmpty(r.DxfClass)
                || r.TextItems is null || r.Properties is null || r.Warnings is null)
                throw new InvalidOperationException(
                    "Invalid tarch sidecar record: handle/dxfClass must be non-null and non-empty, textItems/properties/warnings must be non-null");
    }

    /// <summary>
    /// DimensionRun 净化（R-5）：列表非 null 且全有限、各可空数值有限才保留；否则丢弃该字段为 null
    /// （不拒整条记录）。
    /// </summary>
    private static TchDimensionRunView? SanitizeRun(TchDimensionRunView run)
    {
        bool ok = run.Measurements is not null && run.MeasurementLabels is not null
            && run.Measurements.All(double.IsFinite)
            && Fin(run.AnchorX) && Fin(run.AnchorY) && Fin(run.DirectionRad)
            && Fin(run.DimlineOffset) && Fin(run.ObjectScale);
        return ok ? run : null;
        static bool Fin(double? v) => v is null || double.IsFinite(v.Value);
    }

    /// <summary>
    /// 写 sidecar（幂等复写）：记录序列化 camelCase + 枚举字符串 + WhenWritingNull（同
    /// <see cref="TarchJson.Opts"/>，往返对称）。尽力写：只读项目/占用/路径不支持 → false
    /// 不抛（同 <see cref="UnparsedCensusStore.Save"/>——侧车是性能证据，不得阻断只读流程）。
    /// </summary>
    /// <returns>true=已落盘；false=尽力写失败（权限/占用/不支持），sidecar 保持原状。</returns>
    public static bool Save(string projectDir, string sourcePath, IReadOnlyList<TarchDecodedRecord> records)
    {
        try
        {
            string p = SidecarPath(projectDir);
            string dir = Path.GetDirectoryName(p)!;
            Directory.CreateDirectory(dir);
            CleanupOrphanTemps(dir);
            // 快照：调用方后续改动列表不影响已落盘语义（镜像 UnparsedCensusStore 快照口径）。
            var sc = new Sidecar(Path.GetFullPath(sourcePath), HashOf(sourcePath), records.ToArray(), ProducerId);
            // 原子写：先写 tmp 再 Move——写中途崩溃不损既有 sidecar。
            string tmp = p + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(sc, TarchJson.Opts));
            File.Move(tmp, p, overwrite: true);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>尽力清理崩溃遗留的写临时文件（>1 天）：失败不影响保存（镜像 UnparsedCensusStore）。</summary>
    private static void CleanupOrphanTemps(string dir)
    {
        try
        {
            DateTime cutoff = DateTime.UtcNow.AddDays(-1);
            foreach (string orphan in Directory.EnumerateFiles(dir, "tarch-decoded.json.*.tmp"))
                if (File.GetLastWriteTimeUtc(orphan) < cutoff) File.Delete(orphan);
        }
        catch
        {
            // 清理属尽力而为（权限/占用/枚举竞态）：不得因清理失败阻断 sidecar 写入。
        }
    }
}
