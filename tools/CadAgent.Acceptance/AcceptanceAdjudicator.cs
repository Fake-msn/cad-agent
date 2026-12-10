using System.Text.Json;
using ACadSharp.Entities;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data;
using CadAgent.Data.Semantic;

namespace CadAgent.Acceptance;

/// <summary>
/// 单条自动决定（spec §8.3.4 第 4 步"每个自动决定写入报告"）：目标 + 种类（layer/block）
/// + 取值（SemanticClass 名或符号名）+ 置信/距离 + 规则来源。
/// </summary>
public sealed record AdjudicationDecision(string Target, string Kind, string Value, double? Confidence,
    double? Distance, string Rule);

/// <summary>裁定产出：Decisions 供报告复现，Errors 非空即整体失败（GreenRunner 必须 Fail/1）。</summary>
public sealed record AdjudicationResult(IReadOnlyList<AdjudicationDecision> Decisions, IReadOnlyList<string> Errors);

/// <summary>
/// 验收专用自动裁定器（spec §8.3.4/§8.3.5）。只在隔离验收副本上运行，直接更新 overlay：
/// <list type="bullet">
/// <item>层：scenario.LayerRules 是唯一显式候选来源，按层名唯一命中（无规则/重复规则/Unknown 类别
/// 一律 Errors 且不写）；写入非人工 provenance <see cref="Provenance.LayerInference"/> 1.0，
/// evidence 固定 <c>acceptance-auto:{runId}:layer:{layer}</c>。</item>
/// <item>块：精确指纹 AutoSeeds 必须与扫描器落盘的 <see cref="Provenance.GeometryInference"/> 种子
/// 一一对应（任一 handle 缺标注 → <c>block:{block}:annotation-missing</c>），通过后只记录决定于审计；
/// 近似 Suggestions 仅当"唯一候选且 Distance&lt;=BlockFingerprint.NearThreshold"才应用，
/// 写 <see cref="Provenance.GeometryInference"/>，evidence <c>acceptance-auto:{runId}:block:{block}:{symbol}</c>；
/// 多候选/无候选/超阈/歧义一律 Errors，不静默跳过。唯一例外：块级歧义 reason="无指纹几何" 且块定义
/// 全部实体皆注记类（纯文字块，如总平面功能分区文字标识）→ <c>block-skip/text-only</c> 决定 +
/// 0 几何审计后跳过（overlay 零写入）；其余"无指纹几何/预算超限"仍失败。</item>
/// <item>审计：<c>acceptance-map</c> / <c>acceptance-map-block</c>，Source="acceptance"，
/// Session=runId，overlay-only 故 before==after（hash=session.ComputeHash()）。</item>
/// <item>绝不调用会 stamp HumanConfirmed 的生产 semantic map/map-block；HumanConfirmed 句柄跳过，
/// 其余句柄只清陈旧 <see cref="Provenance.LayerInference"/>（NativeObject 原生种子与
/// GeometryInference 块种子保留）再落标注。</item>
/// </list>
/// 两阶段：全部校验（策略闸、枚举/阈值/符号类别/AutoSeed 标注存在性、overlay 错配、层规则唯一性、
/// 层实体存在性）先在内存完成；Errors 非空 → 零写入（不 ConfirmMapping、不改 Annotations、
/// 不写 AuditEntry）且 Decisions 返回空清单；校验全通过后才统一提交写入并产出 Decisions。
/// </summary>
public static class AcceptanceAdjudicator
{
    internal const string AuditSource = "acceptance";
    internal const string LayerAuditKind = "acceptance-map";
    internal const string BlockAuditKind = "acceptance-map-block";
    internal const string EvidencePrefix = "acceptance-auto";
    private const string Policy = "unique-deterministic";
    private const string IsolatedScope = "isolated-copy";

    /// <summary>阶段一产物：层裁定计划（阶段二统一提交）。</summary>
    private sealed record LayerPlan(string LayerName, SemanticClass Class, IReadOnlyList<WalkedEntity> Entities);

    /// <summary>阶段一产物：精确指纹种子计划（已校验符号类别与标注存在性；不重写标注）。</summary>
    private sealed record SeedPlan(string BlockName, string SymbolName, SemanticClass Class, int Instances);

    /// <summary>阶段一产物：近似建议计划（阶段二才落标注）。</summary>
    private sealed record SuggestionPlan(string BlockName, string SymbolName, SemanticClass Class,
        double Confidence, double Distance, IReadOnlyList<WalkedEntity> Instances, bool Skipped = false);

    /// <summary>
    /// 阶段一产物：纯文字块跳过计划（阶段二写 block-skip/text-only 决定 + 0 几何审计）。
    /// 只对扫描歧义 reason="无指纹几何" 且块定义全部实体皆注记类（无任何几何类实体）的块生成。
    /// </summary>
    private sealed record TextOnlySkipPlan(string BlockName, int Instances, int TextEntities, int ZeroLengthLines);

    public static AdjudicationResult Apply(DrawingSession session, SemanticOverlay overlay, ScanResult scan,
        GreenScenario scenario, string runId, IAuditStore audit, IIdentityProvider identity)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(overlay);
        ArgumentNullException.ThrowIfNull(scan);
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        var errors = new List<string>();

        // 策略闸：任何越权配置（关闭自动裁定/非隔离副本/允许生产写入/非唯一确定性）→ 零写入。
        GreenAutoAdjudication auto = scenario.AutoAdjudication;
        if (!auto.Enabled) errors.Add("scenario:auto-adjudication-disabled");
        if (!string.Equals(auto.Scope, IsolatedScope, StringComparison.Ordinal))
            errors.Add($"scenario:scope:{auto.Scope}");
        if (auto.AllowProductionWrites) errors.Add("scenario:allow-production-writes");
        if (!string.Equals(auto.LayerPolicy, Policy, StringComparison.Ordinal))
            errors.Add($"scenario:layer-policy:{auto.LayerPolicy}");
        if (!string.Equals(auto.BlockPolicy, Policy, StringComparison.Ordinal))
            errors.Add($"scenario:block-policy:{auto.BlockPolicy}");
        // 扫描歧义是针对 scan.Overlay 计算的；落到另一份 overlay 上会静默错配，直接失败。
        if (!ReferenceEquals(scan.Overlay, overlay)) errors.Add("scenario:overlay-mismatch");
        if (errors.Count > 0) return Failed(errors);

        OperatorIdentity op = identity.Current;

        // 单次块遍历：层实体句柄（含嵌套 HandlePath，与扫描器同口径）+ 块实例分组。
        var walked = BlockWalker.Walk(session.Doc, session.Sheets).ToList();
        var byLayer = walked
            .GroupBy(w => w.Entity.Layer?.Name ?? "0", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        var humanHandles = overlay.Annotations
            .Where(a => a.Provenance == Provenance.HumanConfirmed)
            .Select(a => a.TargetHandle)
            .ToHashSet(StringComparer.Ordinal);

        // 阶段一：全部校验只在内存完成（计划 = 层 + 种子 + 建议 + 纯文字跳过），任何错误都不产生写入。
        var layerPlans = new List<LayerPlan>();
        var seedPlans = new List<SeedPlan>();
        var suggestionPlans = new List<SuggestionPlan>();
        var textOnlySkips = new List<TextOnlySkipPlan>();
        PlanLayers(scan, scenario, byLayer, layerPlans, errors);
        PlanBlocks(session, overlay, scan, scenario, walked, seedPlans, suggestionPlans, textOnlySkips, errors);

        // 零写入出口：先写后错已被消除——阶段一有过任何失败即不 ConfirmMapping/不改 Annotations/
        // 不写 AuditEntry，Decisions 返回空清单（GreenRunner 只据 Errors 判失败）。
        if (errors.Count > 0) return Failed(errors);

        // 阶段二：校验全通过，统一提交。overlay-only 不变量：叠加层写入不改变图纸投影，
        // before==after 必须相等（哈希只算一次，提交期间无图纸写入）。
        string hash = session.ComputeHash();
        var decisions = new List<AdjudicationDecision>();
        CommitLayers(overlay, layerPlans, runId, audit, op, hash, humanHandles, decisions);
        CommitSeeds(seedPlans, runId, audit, op, hash, decisions);
        CommitSuggestions(overlay, suggestionPlans, runId, audit, op, hash, humanHandles, decisions);
        CommitTextOnlySkips(textOnlySkips, runId, audit, op, hash, decisions);

        return new AdjudicationResult(decisions, errors);
    }

    private static AdjudicationResult Failed(List<string> errors) =>
        new(Array.Empty<AdjudicationDecision>(), errors);

    // ---------------------------------------------------------------------------------------------
    // 阶段一：校验 + 计划（零写入）
    // ---------------------------------------------------------------------------------------------

    private static void PlanLayers(ScanResult scan, GreenScenario scenario,
        IReadOnlyDictionary<string, List<WalkedEntity>> byLayer, List<LayerPlan> plans, List<string> errors)
    {
        foreach (AmbiguousLayer ambiguous in scan.Ambiguous)
        {
            // 唯一显式候选：层名精确（大小写不敏感）匹配 scenario.LayerRules，命中数必须恰为 1。
            var hits = scenario.LayerRules
                .Where(rule => string.Equals(rule.Layer, ambiguous.LayerName, StringComparison.OrdinalIgnoreCase))
                .ToList();
            if (hits.Count != 1)
            {
                errors.Add($"layer:{ambiguous.LayerName}:{(hits.Count == 0 ? "missing" : "duplicate")}");
                continue;
            }
            GreenLayerRule rule = hits[0];
            if (rule.Class == SemanticClass.Unknown)
            {
                errors.Add($"layer:{ambiguous.LayerName}:class-unknown");
                continue;
            }
            if (!byLayer.TryGetValue(ambiguous.LayerName, out List<WalkedEntity>? entities) || entities.Count == 0)
            {
                // 歧义清单声明有实体但文档里找不到——不得静默当作已裁定。
                errors.Add($"layer:{ambiguous.LayerName}:no-entities");
                continue;
            }

            plans.Add(new LayerPlan(ambiguous.LayerName, rule.Class, entities));
        }
    }

    private static void PlanBlocks(DrawingSession session, SemanticOverlay overlay, ScanResult scan,
        GreenScenario scenario, IReadOnlyList<WalkedEntity> walked, List<SeedPlan> seeds,
        List<SuggestionPlan> suggestions, List<TextOnlySkipPlan> textOnlySkips, List<string> errors)
    {
        BlockMatchResult? match = scan.BlockMatch;
        if (match is null) return;

        // 块级歧义：扫描器已披露但无法自动裁定 → 失败（spec §8.3.4 第 5 步，不静默跳过）。
        // 唯一例外：reason="无指纹几何" 且块定义全部实体皆注记类（纯文字块，如总平面功能分区文字标识）
        // ——该块不承载符号语义，记录跳过决定 + 0 几何审计，不阻断（其余 reason 仍 fail-closed）。
        foreach (BlockAmbiguous ambiguous in match.Ambiguous)
        {
            if (PlanTextOnlySkip(session, ambiguous) is TextOnlySkipPlan skip)
            {
                textOnlySkips.Add(skip);
                continue;
            }

            errors.Add($"block:{ambiguous.BlockName}:ambiguous:{ambiguous.Reason}");
        }

        var insertGroups = walked
            .Where(w => w.Entity is Insert)
            .GroupBy(w => ((Insert)w.Entity).Block?.Name ?? "", StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        // 精确指纹自动种子：标注已由 BlockSymbolMatcher 以 GeometryInference 0.9 落 overlay，
        // 此处只补"验收接受"决定与审计（不重写标注、不改扫描器 marker 口径）。
        foreach (BlockAutoSeed seed in match.AutoSeeds)
        {
            if (!TryGetSymbolClass(scenario.SkillDirs, seed.SymbolName, out SemanticClass cls, out string? reason))
            {
                errors.Add($"block:{seed.BlockName}:{reason}");
                continue;
            }
            // fail-closed：验收决定必须与扫描器落盘的几何种子一一对应。任一 handle 缺
            // GeometryInference 标注，即证明该种子来源不可信（overlay 被裁剪/串了别的扫描），
            // 整体失败，不写审计/决定（spec §8.3 第 5 步：块映射 provenance 必须是几何推断）。
            if (seed.Handles.Any(h => !HasGeometrySeed(overlay, h)))
            {
                errors.Add($"block:{seed.BlockName}:annotation-missing");
                continue;
            }
            seeds.Add(new SeedPlan(seed.BlockName, seed.SymbolName, cls, seed.Handles.Count));
        }

        // 近似建议：唯一候选且距离不超 NearThreshold 才确认（同分/多候选/无候选/超阈 → 失败）。
        foreach (BlockSuggestion suggestion in match.Suggestions)
        {
            // 零实例块对 overlay 没有任何影响：先于候选唯一性判定记录“跳过决定”，
            // 否则 0 实例 + 多候选会被误报为 multi-candidate（矩阵实测缺陷）。
            List<WalkedEntity> instances = insertGroups.TryGetValue(suggestion.BlockName, out List<WalkedEntity>? found)
                ? found
                : new List<WalkedEntity>();
            if (instances.Count == 0)
            {
                suggestions.Add(new SuggestionPlan(suggestion.BlockName, "no-instances", SemanticClass.Unknown,
                    0, suggestion.Candidates.Count > 0 ? suggestion.Candidates[0].Distance : 1.0,
                    Array.Empty<WalkedEntity>(), Skipped: true));
                continue;
            }
            if (suggestion.Candidates.Count == 0)
            {
                errors.Add($"block:{suggestion.BlockName}:no-candidate");
                continue;
            }
            if (suggestion.Candidates.Count != 1)
            {
                errors.Add($"block:{suggestion.BlockName}:multi-candidate");
                continue;
            }
            BlockCandidate candidate = suggestion.Candidates[0];
            if (!(candidate.Distance <= BlockFingerprint.NearThreshold))
            {
                errors.Add($"block:{suggestion.BlockName}:beyond-near-threshold");
                continue;
            }
            if (!TryGetSymbolClass(scenario.SkillDirs, candidate.SymbolName, out SemanticClass cls,
                    out string? reason))
            {
                errors.Add($"block:{suggestion.BlockName}:{reason}");
                continue;
            }

            suggestions.Add(new SuggestionPlan(suggestion.BlockName, candidate.SymbolName, cls,
                candidate.Confidence, candidate.Distance, instances));
        }
    }

    /// <summary>
    /// 纯文字块判定（矩阵实测缺口：总图 A$C087F5DE4 = 总平面功能分区文字标识，TextEntity×62）：
    /// 仅当 reason 精确等于扫描器"无指纹几何"、块定义可在 <see cref="DrawingSession.Doc"/> 中按块名
    /// （OrdinalIgnoreCase）解析、且块内非空并**全部**为注记类实体（TextEntity/MText/
    /// AttributeDefinition/AttributeEntity，后两者 : TextEntity）时才计划跳过（返回计划，否则 null）。
    /// "指纹预算超限"、含 Proxy/未知几何、块定义缺失一律返回 null → 仍 fail-closed。
    /// </summary>
    private static bool HasNoEffectiveSegment(IEnumerable<(double X, double Y)> vertices)
    {
        var pts = vertices.ToList();
        if (pts.Count < 2) return true;
        for (int i = 0; i + 1 < pts.Count; i++)
            if (Math.Abs(pts[i].X - pts[i + 1].X) >= 1e-6 || Math.Abs(pts[i].Y - pts[i + 1].Y) >= 1e-6) return false;
        return Math.Abs(pts[^1].X - pts[0].X) < 1e-6 && Math.Abs(pts[^1].Y - pts[0].Y) < 1e-6;
    }

    private static TextOnlySkipPlan? PlanTextOnlySkip(DrawingSession session, BlockAmbiguous ambiguous)
    {
        if (!string.Equals(ambiguous.Reason, BlockSymbolMatcher.NoFingerprintReason, StringComparison.Ordinal))
            return null;
        BlockRecord? block = session.Doc.BlockRecords
            .FirstOrDefault(b => string.Equals(b.Name, ambiguous.BlockName, StringComparison.OrdinalIgnoreCase));
        if (block is null) return null;
        var entities = block.Entities.ToList();
        if (entities.Count == 0) return null;
        // 注记类与零长度线（用户裁定 2026-12-04 视为无效图元）不产有效几何；
        // 任何其他实体（含 Proxy/未知几何）都不得借该口径放过。
        foreach (var e in entities)
        {
            if (e is TextEntity or MText or AttributeDefinition or AttributeEntity) continue;
            if (e is Line l && Math.Abs(l.StartPoint.X - l.EndPoint.X) < 1e-6 && Math.Abs(l.StartPoint.Y - l.EndPoint.Y) < 1e-6) continue;
            if (e is ACadSharp.Entities.Polyline2D p2 && HasNoEffectiveSegment(p2.Vertices.Select(v => (v.Location.X, v.Location.Y)))) continue;
            if (e is ACadSharp.Entities.Polyline3D p3 && HasNoEffectiveSegment(p3.Vertices.Select(v => (v.Location.X, v.Location.Y)))) continue;
            if (e is LwPolyline lw && HasNoEffectiveSegment(lw.Vertices.Select(v => (v.Location.X, v.Location.Y)))) continue;
            return null;
        }
        int textCount = entities.Count(e => e is TextEntity or MText or AttributeDefinition or AttributeEntity);
        int zeroCount = entities.Count(e =>
            (e is Line l && Math.Abs(l.StartPoint.X - l.EndPoint.X) < 1e-6 && Math.Abs(l.StartPoint.Y - l.EndPoint.Y) < 1e-6)
            || (e is LwPolyline lw && HasNoEffectiveSegment(lw.Vertices.Select(v => (v.Location.X, v.Location.Y))))
            || (e is ACadSharp.Entities.Polyline2D p2 && HasNoEffectiveSegment(p2.Vertices.Select(v => (v.Location.X, v.Location.Y))))
            || (e is ACadSharp.Entities.Polyline3D p3 && HasNoEffectiveSegment(p3.Vertices.Select(v => (v.Location.X, v.Location.Y)))));
        return new TextOnlySkipPlan(ambiguous.BlockName, ambiguous.Instances, textCount, zeroCount);
    }

    // ---------------------------------------------------------------------------------------------
    // 阶段二：统一提交（只在阶段一无错误时调用）
    // ---------------------------------------------------------------------------------------------

    private static void CommitLayers(SemanticOverlay overlay, IReadOnlyList<LayerPlan> plans, string runId,
        IAuditStore audit, OperatorIdentity op, string hash, HashSet<string> humanHandles,
        List<AdjudicationDecision> decisions)
    {
        foreach (LayerPlan plan in plans)
        {
            overlay.ConfirmMapping(new LayerMapping(plan.LayerName, plan.Class,
                $"{EvidencePrefix}:{runId}", DateTimeOffset.UtcNow));
            foreach (WalkedEntity entity in plan.Entities)
            {
                if (humanHandles.Contains(entity.HandlePath)) continue; // 人工决定永不覆盖
                // 只清陈旧"层推断"标注：NativeObject 原生种子与 GeometryInference 块指纹种子保留
                // （同一句柄可同时承载块语义与层语义，闸口取高置信）。
                overlay.Annotations.RemoveAll(a =>
                    a.TargetHandle == entity.HandlePath && a.Provenance == Provenance.LayerInference);
                overlay.UpsertAnnotation(new SemanticAnnotation(entity.HandlePath, plan.Class,
                    Provenance.LayerInference, 1.0,
                    $"{EvidencePrefix}:{runId}:layer:{plan.LayerName}", entity.SheetId));
            }

            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(),
                runId, AuditSource, LayerAuditKind, plan.LayerName,
                JsonSerializer.Serialize(new
                {
                    layer = plan.LayerName,
                    @class = plan.Class.ToString(),
                    runId,
                    policy = Policy,
                }),
                hash, hash, "", ""));
            decisions.Add(new AdjudicationDecision(plan.LayerName, "layer", plan.Class.ToString(), 1.0, null,
                Policy));
        }
    }

    private static void CommitSeeds(IReadOnlyList<SeedPlan> seeds, string runId, IAuditStore audit,
        OperatorIdentity op, string hash, List<AdjudicationDecision> decisions)
    {
        foreach (SeedPlan seed in seeds)
        {
            audit.Append(BlockAuditEntry(op, runId, hash, seed.BlockName, seed.SymbolName, seed.Class,
                seed.Instances, distance: 0, exact: true));
            decisions.Add(new AdjudicationDecision(seed.BlockName, "block", seed.SymbolName, 0.9, null,
                "exact-fingerprint"));
        }
    }

    private static void CommitSuggestions(SemanticOverlay overlay, IReadOnlyList<SuggestionPlan> plans,
        string runId, IAuditStore audit, OperatorIdentity op, string hash, HashSet<string> humanHandles,
        List<AdjudicationDecision> decisions)
    {
        foreach (SuggestionPlan plan in plans)
        {
            if (plan.Skipped)
            {
                audit.Append(BlockAuditEntry(op, runId, hash, plan.BlockName, "no-instances", SemanticClass.Unknown,
                    0, plan.Distance, exact: false));
                decisions.Add(new AdjudicationDecision(plan.BlockName, "block-skip", "no-instances",
                    null, null, "skip-no-instances"));
                continue;
            }
            foreach (WalkedEntity instance in plan.Instances)
            {
                if (humanHandles.Contains(instance.HandlePath)) continue; // 人工决定永不覆盖
                overlay.Annotations.RemoveAll(a =>
                    a.TargetHandle == instance.HandlePath && a.Provenance != Provenance.NativeObject);
                overlay.UpsertAnnotation(new SemanticAnnotation(instance.HandlePath, plan.Class,
                    Provenance.GeometryInference, plan.Confidence,
                    $"{EvidencePrefix}:{runId}:block:{plan.BlockName}:{plan.SymbolName}",
                    instance.SheetId));
            }

            audit.Append(BlockAuditEntry(op, runId, hash, plan.BlockName, plan.SymbolName, plan.Class,
                plan.Instances.Count, plan.Distance, exact: false));
            decisions.Add(new AdjudicationDecision(plan.BlockName, "block", plan.SymbolName,
                plan.Confidence, plan.Distance, Policy));
        }
    }

    /// <summary>
    /// 纯文字块跳过提交：overlay 零写入（不落任何标注），只写 block-skip/text-only 决定
    /// 与 0 几何审计（geometry=0），before==after 保持 overlay-only 不变量。
    /// </summary>
    private static void CommitTextOnlySkips(IReadOnlyList<TextOnlySkipPlan> plans, string runId,
        IAuditStore audit, OperatorIdentity op, string hash, List<AdjudicationDecision> decisions)
    {
        foreach (TextOnlySkipPlan plan in plans)
        {
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(),
                runId, AuditSource, BlockAuditKind, plan.BlockName,
                JsonSerializer.Serialize(new
                {
                    block = plan.BlockName,
                    skip = "no-valid-geometry",
                    geometry = 0,
                    textEntities = plan.TextEntities,
                    zeroLengthLines = plan.ZeroLengthLines,
                    instances = plan.Instances,
                    runId,
                    policy = Policy,
                }),
                hash, hash, "", ""));
            decisions.Add(new AdjudicationDecision(plan.BlockName, "block-skip", "no-valid-geometry", null, null,
                "skip-no-valid-geometry"));
        }
    }

    /// <summary>该句柄是否已有扫描器落盘的几何推断种子（AutoSeed 存在性校验用）。</summary>
    private static bool HasGeometrySeed(SemanticOverlay overlay, string handle) =>
        overlay.Annotations.Any(a => a.TargetHandle == handle && a.Provenance == Provenance.GeometryInference);

    private static AuditEntry BlockAuditEntry(OperatorIdentity op, string runId, string hash, string blockName,
        string symbolName, SemanticClass cls, int instances, double distance, bool exact) =>
        new(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), runId, AuditSource, BlockAuditKind, blockName,
            JsonSerializer.Serialize(new
            {
                block = blockName,
                symbol = symbolName,
                @class = cls.ToString(),
                instances,
                distance,
                exact,
                runId,
                policy = Policy,
            }),
            hash, hash, "", "");

    /// <summary>
    /// 符号类别解析（Suggestions 的 BlockCandidate 不携带 class，AutoSeeds 审计需同口径）：
    /// 按 scenario.SkillDirs 顺序首包命中（OrdinalIgnoreCase，镜像 map-block 的符号查找）。
    /// 加载失败/未声明/类别 Unknown 一律返回失败 reason，由调用方 fail-closed。
    /// </summary>
    private static bool TryGetSymbolClass(IReadOnlyList<string> skillDirs, string symbolName,
        out SemanticClass cls, out string? reason)
    {
        cls = SemanticClass.Unknown;
        reason = null;
        foreach (string dir in skillDirs)
        {
            SkillPackage package;
            try
            {
                package = SkillLoader.LoadDirectory(dir);
            }
            catch (Exception ex)
            {
                reason = $"skill-dir-unloadable:{Path.GetFileName(dir)}:{ex.Message}";
                return false;
            }
            SymbolMeta? meta = package.Symbols
                .FirstOrDefault(s => string.Equals(s.Name, symbolName, StringComparison.OrdinalIgnoreCase));
            if (meta is null) continue;
            if (meta.Class == SemanticClass.Unknown)
            {
                reason = $"symbol-class-unknown:{symbolName}";
                return false;
            }
            cls = meta.Class;
            return true;
        }
        reason = $"symbol-not-declared:{symbolName}";
        return false;
    }
}
