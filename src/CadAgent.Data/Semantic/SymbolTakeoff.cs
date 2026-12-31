using System.Globalization;

namespace CadAgent.Data.Semantic;

/// <summary>图例模板：名称 + 不变指纹 + 图例声明数（null＝图例未声明，如实不造数）。</summary>
public sealed record SymbolTemplate(string Name, InvariantFingerprint Fingerprint, int? DeclaredCount);

/// <summary>
/// 待算量实例：句柄路径 + 不变指纹 + 块名 + 插入点（世界坐标）。
/// <para>**去重口径＝<see cref="IdentityKey"/>（句柄路径 + 块名 + 插入点），不得只用裸句柄**：
/// ACadSharp 读侧会把重复句柄降级为 <c>Handle=0</c> 再由 <c>createMissingHandles</c> 重分配
/// （本仓已取证该机制真实存在），两个**不同**实例可能拿到相同句柄路径；只用句柄去重会把它们
/// 并成一个，使 <c>Count</c>/<c>Delta</c> 静默少计。</para>
/// </summary>
public sealed record SymbolInstance(
    string Handle,
    InvariantFingerprint Fingerprint,
    string BlockName = "",
    double InsertX = 0,
    double InsertY = 0)
{
    /// <summary>实例身份键（去重口径）：句柄路径 ␟ 块名 ␟ 插入点 X ␟ 插入点 Y（␟＝U+001F）。</summary>
    public string IdentityKey => FormattableString.Invariant(
        $"{Handle}\u001F{BlockName}\u001F{InsertX:R}\u001F{InsertY:R}");
}

/// <summary>
/// 单模板算量结果：实例数 + 声明数 + 差异（差异如实，不取整、不静默）。
/// <para><c>Handles</c>＝裸句柄路径（人读用；句柄降级时**可能含重复**）；
/// <c>InstanceKeys</c>＝<see cref="SymbolInstance.IdentityKey"/>（唯一，机器消费用）。</para>
/// </summary>
public sealed record TemplateTakeoff(
    string Name, int Count, int? DeclaredCount, int? Delta,
    IReadOnlyList<string> Handles, IReadOnlyList<string> InstanceKeys);

/// <summary>
/// 单实例归属：唯一模板（未匹配为 null）+ 归属距离 + 竞争者个数（≥2 即歧义已披露）+ 身份键。
/// </summary>
public sealed record InstanceAssignment(
    string Handle, string? TemplateName, double Distance, int ContenderCount, string IdentityKey);

/// <summary>算量总结果。Warnings 承载全部歧义/未匹配/差异披露。</summary>
public sealed record SymbolTakeoffResult(
    IReadOnlyList<TemplateTakeoff> Templates,
    IReadOnlyList<InstanceAssignment> Assignments,
    IReadOnlyList<string> Warnings);

/// <summary>文档级实例扫描结果（<see cref="BlockSymbolMatcher.CollectSymbolInstances"/> 产出）。</summary>
public sealed record SymbolInstanceScan(IReadOnlyList<SymbolInstance> Instances, IReadOnlyList<string> Warnings);

/// <summary>
/// 符号算量子集（G6-3）：图例模板的不变匹配 + 竞争分配去重 + 计数/差异披露。
/// <para>**范围**：只做 v11.7.0 <c>symbol_takeoff.rs</c> 的 Pass2（不变匹配 + 竞争分配）；
/// Pass1（表结构图例提取）与 Pass3（0 层碎片聚类）本批不做。本模块为自研，未取 v11.7.0 代码。</para>
/// <para>**竞争分配口径**：每个实例只归属一个模板——候选＝距离 ≤ <see cref="MatchThreshold"/> 的模板
/// （图元种类计数不相容者距离恒为 1.0，自然出局），取（距离升序, 名称 Ordinal）首项为唯一归属；
/// 候选数 ≥2 一律进 Warnings（不静默归属）；候选数为 0 的实例不计入任何模板并进 Warnings；
/// **同一身份键**（句柄路径 + 块名 + 插入点）重复传入只计一次并进 Warnings；裸句柄相同但身份键
/// 不同的实例**分别计入**并进 Warnings（句柄降级/重复风险披露，不得少计）。</para>
/// <para>**差异披露口径**：<c>Delta = Count − DeclaredCount</c>，非零即进 Warnings
/// （与 <c>LegendAccountingExtractor</c> 的表-实例差异披露同口径，不取整）。</para>
/// </summary>
public static class SymbolTakeoff
{
    /// <summary>
    /// 匹配阈值＝<see cref="BlockFingerprint.NearThreshold"/>（0.15，既有近似匹配口径，本模块不另设魔法阈值）。
    /// 启发式失效条件：模板与实例图元种类计数不同 → 判不相容、距离 1.0，永不匹配。成因是
    /// <see cref="BlockFingerprint"/> 在**非相似嵌套变换**（镜像 / 非均匀缩放 Insert）下把圆/弧
    /// 采样成线段（圆 <see cref="BlockFingerprint.CircleSegments"/> 段 / 弧
    /// <see cref="BlockFingerprint.ArcSegments"/> 段），另一侧仍保留圆/弧；顶层实体（恒等变换）不受影响。
    /// </summary>
    public const double MatchThreshold = BlockFingerprint.NearThreshold;

    /// <summary>模板名重复时的警告文案前缀（首个模板生效，后续同名不进统计）。</summary>
    internal const string DuplicateTemplateWarning = "图例模板重名，仅取首个: ";

    public static SymbolTakeoffResult Run(
        IReadOnlyList<SymbolTemplate> templates, IReadOnlyList<SymbolInstance> instances)
    {
        var warnings = new List<string>();

        // 重名模板：取首个，后续不进统计（不静默丢弃——进 Warnings）。
        var unique = new List<SymbolTemplate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in templates)
        {
            if (seen.Add(t.Name)) { unique.Add(t); continue; }
            warnings.Add(DuplicateTemplateWarning + t.Name);
        }
        unique.Sort((x, y) => string.CompareOrdinal(x.Name, y.Name)); // 输出确定性

        var handles = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var keys = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var t in unique) { handles[t.Name] = new List<string>(); keys[t.Name] = new List<string>(); }

        var assignments = new List<InstanceAssignment>();
        var seenInstances = new HashSet<string>(StringComparer.Ordinal);
        var bareHandleUse = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var inst in instances)
        {
            // 同一**身份键**（句柄路径 + 块名 + 插入点）只算一次（重复传入不得静默双计）。
            string key = inst.IdentityKey;
            if (!seenInstances.Add(key))
            {
                warnings.Add($"实例 {inst.Handle} 重复出现，仅计一次");
                continue;
            }
            bareHandleUse[inst.Handle] = bareHandleUse.GetValueOrDefault(inst.Handle) + 1;

            var all = new List<(string Name, double D)>(unique.Count);
            foreach (var t in unique)
                all.Add((t.Name, InvariantSymbolFingerprint.Distance(inst.Fingerprint, t.Fingerprint)));
            all.Sort((x, y) =>
            {
                int c = x.D.CompareTo(y.D);
                return c != 0 ? c : string.CompareOrdinal(x.Name, y.Name);
            });
            var candidates = all.Where(c => c.D <= MatchThreshold).ToList();

            if (candidates.Count == 0)
            {
                // 无模板（unique 空）时最近模板不存在——如实披露为「无图例模板」。
                var nearest = all.Count > 0 ? all[0] : ("（无图例模板）", 1.0);
                assignments.Add(new InstanceAssignment(inst.Handle, null, nearest.Item2, 0, key));
                string th = MatchThreshold.ToString(CultureInfo.InvariantCulture);
                string nd = nearest.Item2.ToString("G6", CultureInfo.InvariantCulture);
                warnings.Add($"实例 {inst.Handle} 未匹配任何图例模板"
                    + $"（最近 {nearest.Item1} d={nd}，阈值 {th}），未计入算量");
                continue;
            }

            var win = candidates[0];
            handles[win.Name].Add(inst.Handle);
            keys[win.Name].Add(key);
            assignments.Add(new InstanceAssignment(inst.Handle, win.Name, win.D, candidates.Count, key));
            if (candidates.Count > 1)
            {
                var runner = candidates[1];
                string wd = win.D.ToString("G6", CultureInfo.InvariantCulture);
                string rd = runner.D.ToString("G6", CultureInfo.InvariantCulture);
                warnings.Add($"实例 {inst.Handle} 在 {candidates.Count} 个图例模板间竞争，唯一归属 {win.Name}"
                    + $"（d={wd}），次优 {runner.Name}（d={rd}）");
            }
        }

        // 裸句柄在多个**不同**身份键上出现 → 句柄降级/重复风险如实披露（实例未被合并，计数未少计）。
        foreach (var kv in bareHandleUse.Where(kv => kv.Value > 1)
                     .OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            string n = kv.Value.ToString(CultureInfo.InvariantCulture);
            warnings.Add($"句柄 {kv.Key} 在 {n} 个不同实例上重复出现（句柄降级/重复风险），"
                + "已按「句柄路径+块名+插入点」身份键分别计入，未合并");
        }

        var result = new List<TemplateTakeoff>(unique.Count);
        foreach (var t in unique)
        {
            var hs = handles[t.Name];
            var ks = keys[t.Name];
            int? delta = t.DeclaredCount is null ? null : hs.Count - t.DeclaredCount.Value;
            result.Add(new TemplateTakeoff(t.Name, hs.Count, t.DeclaredCount, delta, hs, ks));
            if (delta is int d && d != 0)
            {
                string declared = t.DeclaredCount!.Value.ToString(CultureInfo.InvariantCulture);
                string diff = d.ToString(CultureInfo.InvariantCulture);
                warnings.Add($"模板 {t.Name} 算量计数 {hs.Count} 与图例声明数 {declared} 不等，差异 {diff}");
            }
        }

        // 输出确定性：按身份键（句柄可能重复，裸句柄排序不稳定）再按句柄。
        assignments.Sort((x, y) =>
        {
            int c = string.CompareOrdinal(x.IdentityKey, y.IdentityKey);
            return c != 0 ? c : string.CompareOrdinal(x.Handle, y.Handle);
        });
        return new SymbolTakeoffResult(result, assignments, warnings);
    }
}
