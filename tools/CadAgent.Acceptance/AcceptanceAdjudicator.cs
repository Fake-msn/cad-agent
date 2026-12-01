using System.Text.Json;
using ACadSharp.Entities;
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
/// <item>块：精确指纹 AutoSeeds 只记录决定（标注已由扫描器以 GeometryInference 0.9 落盘）；
/// 近似 Suggestions 仅当"唯一候选且 Distance&lt;=BlockFingerprint.NearThreshold"才应用，
/// 写 <see cref="Provenance.GeometryInference"/>，evidence <c>acceptance-auto:{runId}:block:{block}:{symbol}</c>；
/// 多候选/无候选/超阈/歧义一律 Errors，不静默跳过。</item>
/// <item>审计：<c>acceptance-map</c> / <c>acceptance-map-block</c>，Source="acceptance"，
/// Session=runId，overlay-only 故 before==after（hash=session.ComputeHash()）。</item>
/// <item>绝不调用会 stamp HumanConfirmed 的生产 semantic map/map-block；HumanConfirmed 句柄跳过，
/// 其余句柄先清"陈旧非原生标注"（保留 NativeObject 原生种子）再落标注。</item>
/// </list>
/// 策略闸（autoAdjudication）在写任何东西之前校验，越权配置直接返回 Errors。
/// </summary>
public static class AcceptanceAdjudicator
{
    internal const string AuditSource = "acceptance";
    internal const string LayerAuditKind = "acceptance-map";
    internal const string BlockAuditKind = "acceptance-map-block";
    internal const string EvidencePrefix = "acceptance-auto";
    private const string Policy = "unique-deterministic";
    private const string IsolatedScope = "isolated-copy";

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

        var decisions = new List<AdjudicationDecision>();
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
        if (errors.Count > 0) return new AdjudicationResult(decisions, errors);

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

        // overlay-only 不变量：叠加层写入不改变图纸投影，before==after 必须相等。
        string hash = session.ComputeHash();

        ApplyLayers(overlay, scan, scenario, runId, audit, op, hash, byLayer, humanHandles, decisions, errors);
        ApplyBlocks(overlay, scan, scenario, runId, audit, op, hash, walked, humanHandles, decisions, errors);

        return new AdjudicationResult(decisions, errors);
    }

    private static void ApplyLayers(SemanticOverlay overlay, ScanResult scan,
        GreenScenario scenario, string runId, IAuditStore audit, OperatorIdentity op, string hash,
        IReadOnlyDictionary<string, List<WalkedEntity>> byLayer, HashSet<string> humanHandles,
        List<AdjudicationDecision> decisions, List<string> errors)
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

            overlay.ConfirmMapping(new LayerMapping(ambiguous.LayerName, rule.Class,
                $"{EvidencePrefix}:{runId}", DateTimeOffset.UtcNow));
            foreach (WalkedEntity entity in entities)
            {
                if (humanHandles.Contains(entity.HandlePath)) continue; // 人工决定永不覆盖
                overlay.Annotations.RemoveAll(a =>
                    a.TargetHandle == entity.HandlePath && a.Provenance != Provenance.NativeObject);
                overlay.UpsertAnnotation(new SemanticAnnotation(entity.HandlePath, rule.Class,
                    Provenance.LayerInference, 1.0,
                    $"{EvidencePrefix}:{runId}:layer:{ambiguous.LayerName}", entity.SheetId));
            }

            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(),
                runId, AuditSource, LayerAuditKind, ambiguous.LayerName,
                JsonSerializer.Serialize(new
                {
                    layer = ambiguous.LayerName,
                    @class = rule.Class.ToString(),
                    runId,
                    policy = Policy,
                }),
                hash, hash, "", ""));
            decisions.Add(new AdjudicationDecision(ambiguous.LayerName, "layer", rule.Class.ToString(), 1.0, null,
                Policy));
        }
    }

    private static void ApplyBlocks(SemanticOverlay overlay, ScanResult scan, GreenScenario scenario, string runId,
        IAuditStore audit, OperatorIdentity op, string hash, IReadOnlyList<WalkedEntity> walked,
        HashSet<string> humanHandles, List<AdjudicationDecision> decisions, List<string> errors)
    {
        BlockMatchResult? match = scan.BlockMatch;
        if (match is null) return;

        // 块级歧义：扫描器已披露但无法自动裁定 → 失败（spec §8.3.4 第 5 步，不静默跳过）。
        foreach (BlockAmbiguous ambiguous in match.Ambiguous)
            errors.Add($"block:{ambiguous.BlockName}:ambiguous:{ambiguous.Reason}");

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
            audit.Append(BlockAuditEntry(op, runId, hash, seed.BlockName, seed.SymbolName, cls,
                seed.Handles.Count, distance: 0, exact: true));
            decisions.Add(new AdjudicationDecision(seed.BlockName, "block", seed.SymbolName, 0.9, null,
                "exact-fingerprint"));
        }

        // 近似建议：唯一候选且距离不超 NearThreshold 才确认（同分/多候选/无候选/超阈 → 失败）。
        foreach (BlockSuggestion suggestion in match.Suggestions)
        {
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
            if (!insertGroups.TryGetValue(suggestion.BlockName, out List<WalkedEntity>? instances)
                || instances.Count == 0)
            {
                errors.Add($"block:{suggestion.BlockName}:no-instances");
                continue;
            }

            foreach (WalkedEntity instance in instances)
            {
                if (humanHandles.Contains(instance.HandlePath)) continue; // 人工决定永不覆盖
                overlay.Annotations.RemoveAll(a =>
                    a.TargetHandle == instance.HandlePath && a.Provenance != Provenance.NativeObject);
                overlay.UpsertAnnotation(new SemanticAnnotation(instance.HandlePath, cls,
                    Provenance.GeometryInference, candidate.Confidence,
                    $"{EvidencePrefix}:{runId}:block:{suggestion.BlockName}:{candidate.SymbolName}",
                    instance.SheetId));
            }

            audit.Append(BlockAuditEntry(op, runId, hash, suggestion.BlockName, candidate.SymbolName, cls,
                instances.Count, candidate.Distance, exact: false));
            decisions.Add(new AdjudicationDecision(suggestion.BlockName, "block", candidate.SymbolName,
                candidate.Confidence, candidate.Distance, Policy));
        }
    }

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
