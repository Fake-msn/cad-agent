using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Core;

namespace CadAgent.Data.Semantic;

// records namespace 级 public（ScanResult public 引用要求；类保持 internal）
public sealed record BlockCandidate(string SymbolName, double Distance, double Confidence);
public sealed record BlockSuggestion(string BlockName, int Instances, IReadOnlyList<BlockCandidate> Candidates);
/// <summary>
/// 实体类型直方图条目（R9②，spec §13.2 歧义诊断）。**必须命名 record**——
/// ValueTuple 的 Item1/Item2 是字段非属性，System.Text.Json 会序列化为 {}（陷阱钉死）。
/// </summary>
public sealed record BlockHistEntry(string Type, int Count);
/// <summary>块定义几何 bbox（R9②，PointsOf 口径；零几何→null）。命名 record 同上防 {} 退化。</summary>
public sealed record BlockBbox(double MinX, double MinY, double MaxX, double MaxY);
/// <summary>
/// 块级歧义项。R9② 加性末位：Histogram=块定义全部实体类型计数（含非白名单，诊断全量口径，
/// 按 Type Ordinal 排序）；Bbox=块定义几何 bbox（BboxOf 口径：零 PointsOf 点→null；
/// Hatch+AttDef 代理块可得退化点 bbox）。旧四字段逐字不变。
/// </summary>
public sealed record BlockAmbiguous(string BlockName, int Instances, string Reason, IReadOnlyList<string> SampleHandles,
    IReadOnlyList<BlockHistEntry> Histogram, BlockBbox? Bbox);
public sealed record BlockAutoSeed(string BlockName, string SymbolName, IReadOnlyList<string> Handles);
/// <summary>
/// R9③ 加性末位 NonFiniteDropped：matcher 内块+符号全部 Extract 调用剔除的非有限坐标实体
/// 累计数（spec §13.4 "剔除+披露"）；无符号早退路径 0。旧七字段逐字不变。
/// </summary>
public sealed record BlockMatchResult(
    IReadOnlyList<BlockAutoSeed> AutoSeeds, IReadOnlyList<BlockSuggestion> Suggestions,
    IReadOnlyList<BlockAmbiguous> Ambiguous, int SymbolsLoaded, int SymbolsSkipped,
    int BlocksScanned, int BlocksExcluded, int NonFiniteDropped);

/// <summary>
/// 块级纠偏三级匹配（spec §13.3）：符号索引（skill 包 DXF）→ 排除启发 →
/// 精确自动种子 GeometryInference 0.9 / 近似建议（不自动）/ 无命中高频歧义。
/// 自动种子 marker evidence 前缀="几何指纹精确匹配:"——re-scan 仅清此 marker（保墙/轴启发式）。
/// 精确多符号命中取首（包序+yaml 序确定性，镜像 insert-symbol 首包命中）；
/// 距离消费固定序 Distance(块fp, 符号fp)（T1 非对称口径）。
/// 歧义 reason 存短值{"代理图形不可读","无指纹几何","指纹预算超限","无匹配"}——T3 指引后缀由 CLI 披露侧拼接，不入 record
/// （"指纹预算超限"=深度/预算 fail-closed，与"无指纹几何"区分，复审轮 4）。
/// </summary>
internal static class BlockSymbolMatcher
{
    internal const string EvidencePrefix = "几何指纹精确匹配:";

    /// <summary>fp=null 且块内（直接）含 ProxyEntity：真代理，几何不可读。</summary>
    internal const string ProxyReason = "代理图形不可读";

    /// <summary>fp=null 且块内无 ProxyEntity：只是没有可入指纹的几何（误标纠正，FP-EXT）。</summary>
    internal const string NoFingerprintReason = "无指纹几何";

    /// <summary>
    /// fp=null 且提取因深度/预算 fail-closed（复审轮 4 Minor）：与"无指纹几何"区分披露——
    /// 前者是安全上限拒绝计算，后者是确实没有可哈希几何，运维处置完全不同。
    /// </summary>
    internal const string BudgetReason = "指纹预算超限";

    /// <summary>fp=null 的原因判定（直测入口；嵌套代理不展开——直接实体口径）。</summary>
    internal static string NullFingerprintReason(IEnumerable<Entity> entities)
        => NullFingerprintReason(BlockFingerprintFailure.None, entities);

    /// <summary>
    /// fp=null 的原因判定（含提取失败原因）：DepthExceeded/BudgetExceeded → "指纹预算超限"；
    /// 其余（NoGeometry/NonFiniteOnly/TransformOverflow）沿用代理/无指纹二分。
    /// </summary>
    internal static string NullFingerprintReason(BlockFingerprintFailure failure, IEnumerable<Entity> entities)
        => failure is BlockFingerprintFailure.DepthExceeded or BlockFingerprintFailure.BudgetExceeded
            ? BudgetReason
            : entities.Any(e => e is ProxyEntity) ? ProxyReason : NoFingerprintReason;

    /// <summary>排除启发：系统/图框前缀（OrdinalIgnoreCase）、空定义、ATTDEF 且 bbox 最长边≥500（图框特征）。</summary>
    internal static bool IsExcluded(BlockRecord block)
    {
        string n = block.Name;
        if (n.StartsWith("*Model", StringComparison.OrdinalIgnoreCase) || n.StartsWith("*Paper", StringComparison.OrdinalIgnoreCase)) return true;
        if (n.StartsWith("$LinePat$", StringComparison.OrdinalIgnoreCase) || n.StartsWith("$TCHSYS$", StringComparison.OrdinalIgnoreCase)) return true;
        var ents = block.Entities.ToList();
        if (ents.Count == 0) return true;
        if (ents.Any(e => e is AttributeDefinition))
        {
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var e in ents)
                foreach (var (x, y) in PointsOf(e))
                { if (x < minX) minX = x; if (y < minY) minY = y; if (x > maxX) maxX = x; if (y > maxY) maxY = y; }
            if (maxX > minX && Math.Max(maxX - minX, maxY - minY) >= 500) return true;
        }
        return false;
    }

    // bbox 贡献点（排除启发专用）：线端点/圆外接矩形两角/多段线顶点/文本插入点
    private static IEnumerable<(double X, double Y)> PointsOf(Entity e) => e switch
    {
        Line l => new[] { (l.StartPoint.X, l.StartPoint.Y), (l.EndPoint.X, l.EndPoint.Y) },
        Circle c => new[] { (c.Center.X - c.Radius, c.Center.Y - c.Radius), (c.Center.X + c.Radius, c.Center.Y + c.Radius) },
        LwPolyline lw => lw.Vertices.Select(v => (v.Location.X, v.Location.Y)),
        TextEntity t => new[] { (t.InsertPoint.X, t.InsertPoint.Y) },
        _ => Array.Empty<(double, double)>(),
    };

    // R9② 诊断直方图：块定义**全部实体**类型计数（GetType().Name，含非白名单——诊断全量口径，
    // 与指纹白名单剔除口径区分）；按 Type Ordinal 排序（披露确定性）。
    private static IReadOnlyList<BlockHistEntry> HistogramOf(IEnumerable<Entity> ents) =>
        ents.GroupBy(e => e.GetType().Name, StringComparer.Ordinal)
            .Select(g => new BlockHistEntry(g.Key, g.Count()))
            .OrderBy(h => h.Type, StringComparer.Ordinal)
            .ToList();

    // R9② 诊断 bbox：复用 PointsOf 口径（线端点/圆外接两角/多段线顶点/文本插入点——
    // AttDef : TextEntity 插入点亦参与）。点基守卫：任一点非有限→该实体整条跳过
    // （NaN/∞ 不入 JSON——System.Text.Json 默认拒绝非有限 double）；零点→null。
    // 与 Extract 整条剔除口径有别：Extract 对 Arc 还守卫角度分量，此处仅守卫点——
    // NaN 角但圆心/半径有限的弧 Extract 剔除、此处仍贡献 bbox 角点。
    private static BlockBbox? BboxOf(IEnumerable<Entity> ents)
    {
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        bool any = false;
        foreach (var e in ents)
        {
            var pts = PointsOf(e).ToList();
            if (pts.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) continue;
            foreach (var (x, y) in pts)
            {
                any = true;
                if (x < minX) minX = x; if (y < minY) minY = y;
                if (x > maxX) maxX = x; if (y > maxY) maxY = y;
            }
        }
        return any ? new BlockBbox(minX, minY, maxX, maxY) : null;
    }

    /// <summary>
    /// 三级匹配主入口：自动种子直接落 overlay（建议/歧义只披露不落）。
    /// 符号读失败/超白名单→跳过计数，不整体失败；无符号库→空结果且不动 overlay
    /// （防误清既有种子——无索引时"无匹配"歧义亦无意义）。
    /// </summary>
    internal static BlockMatchResult MatchAndSeed(
        CadDocument doc, IReadOnlyList<WalkedEntity> walked, SemanticOverlay overlay,
        IReadOnlyList<SkillPackage> packages, int minInstances = 3,
        IDictionary<BlockRecord, BlockFingerprint.RawGeometry?>? memo = null)
    {
        // 符号索引（读失败/超白名单→跳过计数，不整体失败）；白名单校验先于 Extract。
        // R2 catch 面实证（ACadSharp 3.8.35，坏 DXF 夹具）：DxfReader 抛型异构且不可靠枚举——
        // 文本/空/二进制垃圾→EndOfStreamException(:IOException)；截断/结构非法→DxfException(:Exception)
        // 或 NullReferenceException（库内 DxfStreamReaderBase.get_ValueAsString 空引用）。
        // 符号 DXF 为外部不可信输入，任何读取失败语义统一=跳过该符号；spec 硬性"不整体失败"，
        // 故此处宽捕（同 ComReplayService.Replay / StepEngine 隔离先例），漏型即整体失败。
        var symbols = new List<(string Name, SemanticClass Class, BlockFingerprint.Fingerprint Fp)>();
        int skipped = 0;
        int nonFiniteDropped = 0; // R9③：块+符号全部 Extract 调用剔除数累计（早退路径归 0）
        foreach (var pkg in packages)
            foreach (var meta in pkg.Symbols)
            {
                try
                {
                    string path = Path.Combine(pkg.SourceDir, "symbols", meta.File);
                    using var fs = File.OpenRead(path);
                    var src = new DxfReader(fs).Read();
                    // FP-EXT：删除"仅 Line/Circle/Arc/TextEntity"白名单——Extract 非 null 即可加载；
                    // 多段线/Hatch 等符号不再被整符号跳过（无几何仍由下方 fp null 计数跳过）。
                    var fp = BlockFingerprint.Extract(src.Entities, out int symDropped);
                    nonFiniteDropped += symDropped; // null（跳过）路径剔除数亦披露
                    if (fp is null) { skipped++; continue; }
                    symbols.Add((meta.Name, meta.Class, fp));
                }
                catch (Exception)
                { skipped++; }
            }

        // 无符号库→空结果（不清 overlay、不报歧义——无索引可匹配）；早退 NonFiniteDropped=0
        if (symbols.Count == 0)
            return new BlockMatchResult(Array.Empty<BlockAutoSeed>(), Array.Empty<BlockSuggestion>(),
                Array.Empty<BlockAmbiguous>(), 0, skipped, 0, 0, 0);

        // re-scan 清陈旧块级种子（仅 marker；保墙/轴 GeometryInference 与 HumanConfirmed）
        overlay.Annotations.RemoveAll(a => a.Provenance == Provenance.GeometryInference
            && a.Evidence.StartsWith(EvidencePrefix, StringComparison.Ordinal));
        var humanHandles = overlay.Annotations.Where(a => a.Provenance == Provenance.HumanConfirmed)
            .Select(a => a.TargetHandle).ToHashSet();

        var insertsByBlock = walked.Where(w => w.Entity is Insert)
            .GroupBy(w => ((Insert)w.Entity).Block?.Name ?? "", StringComparer.OrdinalIgnoreCase).ToList();
        var autoSeeds = new List<BlockAutoSeed>();
        var suggestions = new List<BlockSuggestion>();
        var ambiguous = new List<BlockAmbiguous>();
        int scanned = 0, excluded = 0;

        // 本次扫描的叶块恒等几何记忆化（审查③）：嵌套 Insert 展开时复用，避免同一叶块
        // 在多个父块/多个插入实例下重复展开。仅缓存无嵌套 Insert 的叶块（哈希逐位不变）；
        // 预算仍由 BlockFingerprint 的段数/节点上限 fail-closed 兜底。
        memo ??= new Dictionary<BlockRecord, BlockFingerprint.RawGeometry?>();

        foreach (var block in doc.BlockRecords)
        {
            if (IsExcluded(block)) { excluded++; continue; }
            scanned++;
            var instances = insertsByBlock.FirstOrDefault(g => g.Key.Equals(block.Name, StringComparison.OrdinalIgnoreCase))?.ToList()
                ?? new List<WalkedEntity>();
            var fp = BlockFingerprint.TryExtract(block.Entities, out int blkDropped,
                out var failure, memo);
            nonFiniteDropped += blkDropped; // R9③：null（代理）路径剔除数亦披露
            if (fp is null)
            {
                // fp=null：深度/预算 fail-closed → "指纹预算超限"；含 ProxyEntity → 几何不可读；
                // 否则仅"无指纹几何"（误标纠正）。
                if (instances.Count >= minInstances)
                    ambiguous.Add(new BlockAmbiguous(block.Name, instances.Count,
                        NullFingerprintReason(failure, block.Entities),
                        instances.Take(5).Select(w => w.HandlePath).ToList(),
                        HistogramOf(block.Entities), BboxOf(block.Entities)));
                continue;
            }
            // 第一档：哈希精确→自动种子（多符号取首=包序+yaml 序确定性）
            var exact = symbols.Where(s => s.Fp.Hash == fp.Hash).ToList();
            if (exact.Count > 0)
            {
                var sym = exact[0];
                var handles = new List<string>();
                foreach (var w in instances)
                {
                    if (humanHandles.Contains(w.HandlePath)) continue; // HumanConfirmed 句柄跳过自动种子
                    overlay.UpsertAnnotation(new SemanticAnnotation(w.HandlePath, sym.Class,
                        Provenance.GeometryInference, 0.9, $"{EvidencePrefix} {sym.Name}", w.SheetId));
                    handles.Add(w.HandlePath);
                }
                if (handles.Count > 0) autoSeeds.Add(new BlockAutoSeed(block.Name, sym.Name, handles));
                continue;
            }
            // 第二档：结构相容且 d≤NearThreshold→只建议不自动；全列按 d 升序+名 Ordinal 次序
            var candidates = symbols
                .Where(s => BlockFingerprint.Compatible(s.Fp, fp))
                .Select(s => (s.Name, D: BlockFingerprint.Distance(fp, s.Fp)))
                .Where(t => t.D <= BlockFingerprint.NearThreshold)
                .OrderBy(t => t.D).ThenBy(t => t.Name, StringComparer.Ordinal)
                .Select(t => new BlockCandidate(t.Name, t.D, BlockFingerprint.Confidence(t.D)))
                .ToList();
            if (candidates.Count > 0)
            {
                suggestions.Add(new BlockSuggestion(block.Name, instances.Count, candidates));
                continue;
            }
            // 第三档：无命中且高频（instances≥minInstances）→歧义披露
            if (instances.Count >= minInstances)
                ambiguous.Add(new BlockAmbiguous(block.Name, instances.Count, "无匹配",
                    instances.Take(5).Select(w => w.HandlePath).ToList(),
                    HistogramOf(block.Entities), BboxOf(block.Entities)));
        }
        return new BlockMatchResult(autoSeeds, suggestions, ambiguous, symbols.Count, skipped, scanned, excluded, nonFiniteDropped);
    }

    /// <summary>G6-3 算量桥接（加性）：无指纹块的无变体原因（几何退化 / 关键点超限）。</summary>
    internal const string InvariantUnavailableReason = "不变指纹不可计算（几何退化或关键点超限）";

    /// <summary>
    /// G6-3 算量接线（**加性**，不改 <see cref="MatchAndSeed"/> 的三级判定语义）：
    /// 把遍历到的 Insert 实例扫成算量实例（身份键 + 旋转/镜像/缩放不变指纹）。
    /// <para>指纹取**块定义几何**（恒等变换）：插入变换（旋转/镜像/缩放）**被刻意忽略**，
    /// 不进实例几何——与 <see cref="BlockFingerprint"/>「插入 Scale/Rotation 不进块定义」口径一致。
    /// **后果（如实披露）**：不变性只对**模板侧几何**声明；插入上的**非均匀缩放**（如 2×-x / 1×-y
    /// 畸变）同样算作该模板，本层不区分。</para>
    /// <para>实例身份键＝<see cref="SymbolInstance.IdentityKey"/>（句柄路径 + 块名 + 插入点世界坐标），
    /// **不得只用裸句柄**：ACadSharp 读侧重复句柄会降级为 <c>Handle=0</c> 再重分配（本仓已取证），
    /// 两个不同实例可能拿到相同句柄路径，只用句柄会把它们并成一个（Count/Delta 静默少计）。</para>
    /// <para>排除块沿用 <see cref="IsExcluded"/>（图框/系统块不进算量，与扫描口径一致，不告警）；
    /// 无指纹/预算 fail-closed 的块按块名聚合**披露进 Warnings**（不静默丢弃实例）。</para>
    /// <para>**已知边界（MINSERT 欠计，已披露不静默）**：<c>BlockWalker</c> 只把每个 <c>Insert</c>
    /// yield 一次、全文件无 <c>MInsert</c>/<c>RowCount</c>/<c>ColumnCount</c> 展开，故 rows×cols 阵列
    /// 按 **1 个实例**计入算量（欠计）；每个阵列插入的行列数与副本总数一律进 Warnings。</para>
    /// </summary>
    internal static SymbolInstanceScan CollectSymbolInstances(IReadOnlyList<WalkedEntity> walked,
        IDictionary<BlockRecord, BlockFingerprint.RawGeometry?>? memo = null)
    {
        memo ??= new Dictionary<BlockRecord, BlockFingerprint.RawGeometry?>();
        var cache = new Dictionary<BlockRecord, (InvariantFingerprint? Fp, string? Reason)>();
        var instances = new List<SymbolInstance>();
        var skipped = new Dictionary<string, (string Reason, int Count)>(StringComparer.Ordinal);
        var minsert = new Dictionary<string, List<(int Rows, int Cols)>>(StringComparer.Ordinal);

        foreach (var w in walked)
        {
            if (w.Entity is not Insert ins || ins.Block is null) continue;
            var br = ins.Block;
            if (IsExcluded(br)) continue;
            if (!cache.TryGetValue(br, out var entry))
            {
                var raw = BlockFingerprint.CollectGeometry(br.Entities, out _, out var failure,
                    BlockFingerprint.MaxSegments, BlockFingerprint.MaxNodes, memo);
                var fp = InvariantSymbolFingerprint.FromRaw(raw);
                string? reason = null;
                if (fp is null)
                {
                    reason = raw is null
                        ? NullFingerprintReason(failure, br.Entities)
                        : raw.Lines.Count + raw.Circles.Count + raw.Arcs.Count == 0
                            ? NullFingerprintReason(BlockFingerprintFailure.NoGeometry, br.Entities)
                            : InvariantUnavailableReason;
                }
                entry = (fp, reason);
                cache[br] = entry;
            }
            if (entry.Fp is null)
            {
                if (skipped.TryGetValue(br.Name, out var s))
                    skipped[br.Name] = (s.Reason, s.Count + 1);
                else
                    skipped[br.Name] = (entry.Reason ?? InvariantUnavailableReason, 1);
                continue;
            }
            instances.Add(new SymbolInstance(w.HandlePath, entry.Fp, br.Name, w.WorldX, w.WorldY));
            // MINSERT 欠计披露（不得静默）：阵列按 1 个实例计，行列数与副本总数进 Warnings。
            if (ins.IsMultiple)
            {
                int rows = Math.Max(1, (int)ins.RowCount), cols = Math.Max(1, (int)ins.ColumnCount);
                if (!minsert.TryGetValue(br.Name, out var list))
                    minsert[br.Name] = list = new List<(int, int)>();
                list.Add((rows, cols));
            }
        }

        var warnings = skipped
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv => $"块 {kv.Key} 的 {kv.Value.Count} 个实例未计入算量：{kv.Value.Reason}")
            .ToList();
        warnings.AddRange(minsert
            .OrderBy(kv => kv.Key, StringComparer.Ordinal)
            .Select(kv =>
            {
                int copies = kv.Value.Sum(v => v.Rows * v.Cols);
                string shape = string.Join(",", kv.Value.Select(v => $"{v.Rows}x{v.Cols}"));
                return $"块 {kv.Key} 的 MINSERT 阵列（{kv.Value.Count} 个插入，行×列={shape}，"
                    + $"共 {copies} 个副本）按 {kv.Value.Count} 个实例计入算量，"
                    + "阵列副本数不进算量（欠计已披露）";
            }));
        return new SymbolInstanceScan(instances, warnings);
    }
}
