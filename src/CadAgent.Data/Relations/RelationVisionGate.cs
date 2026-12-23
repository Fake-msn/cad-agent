using System.Globalization;
using System.Text.Json;
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Data.ArchInfo;
using CadAgent.Data.Semantic;
using CadAgent.Data.Vision;

namespace CadAgent.Data.Relations;

public sealed record VisionBlockCandidate(string BlockName, int Instances, string Handle, string? SheetId);

/// <summary>单块读图解析结果（M1 收口）：claims + parseError（读图/解析失败的诚实降级标志，脱敏消息）。</summary>
public sealed record ParsedGraphicBlock(IReadOnlyList<VisionGraphicClaim> Claims, string? ParseError);

public sealed record VisionGateResult(
    IReadOnlyList<SemanticAnnotation> ExtraAnnotations,
    IReadOnlyList<RelationLabelHint> LabelHints,
    IReadOnlyList<RelationAmbiguity> Ambiguities);

/// <summary>视觉补盲（spec §5.5）：候选（无组件类 annotation 的块组）+ 过信闸（R-6/R-8）。</summary>
public static class RelationVisionGate
{
    public const double MinConfidence = 0.8;
    public const double AcceptedConfidence = 0.9;
    private static readonly HashSet<string> AllowedClasses = new(StringComparer.Ordinal) { "Lighting", "Equipment", "Device" };

    public static IReadOnlyList<VisionBlockCandidate> FindCandidates(
        SemanticOverlay overlay, IReadOnlyList<WalkedEntity> walked, int maxBlocks = 20)
    {
        var compHandles = overlay.Annotations
            .Where(a => a.Class is SemanticClass.Lighting or SemanticClass.Equipment or SemanticClass.Device)
            .Select(a => a.TargetHandle).ToHashSet(StringComparer.Ordinal);
        var list = new List<VisionBlockCandidate>();
        var groups = walked.Where(w => w.Entity is Insert ins && ins.Block is not null && !string.IsNullOrEmpty(ins.Block.Name))
            .GroupBy(w => ((Insert)w.Entity).Block!.Name, StringComparer.Ordinal);
        foreach (var g in groups)
        {
            if (g.Any(x => compHandles.Contains(x.HandlePath))) continue;
            var ordered = g.OrderBy(x => x.HandlePath, StringComparer.Ordinal).ToList();
            list.Add(new VisionBlockCandidate(g.Key, ordered.Count, ordered[0].HandlePath, ordered[0].SheetId));
        }
        return list.OrderBy(c => c.BlockName, StringComparer.Ordinal).Take(maxBlocks).ToList();
    }

    public static VisionGateResult Gate(
        IReadOnlyList<VisionBlockCandidate> candidates,
        IReadOnlyDictionary<string, ParsedGraphicBlock> resultsByBlock,
        IReadOnlyList<WalkedEntity> walked)
    {
        var extra = new List<SemanticAnnotation>();
        var hints = new List<RelationLabelHint>();
        var amb = new List<RelationAmbiguity>();
        var handlesByBlock = walked.Where(w => w.Entity is Insert ins && ins.Block is not null)
            .GroupBy(w => ((Insert)w.Entity).Block!.Name, StringComparer.Ordinal)
            .ToDictionary(g => g.Key,
                g => g.OrderBy(x => x.HandlePath, StringComparer.Ordinal).Select(x => (x.HandlePath, x.SheetId)).ToList(),
                StringComparer.Ordinal);
        static string Norm(string s) => new string(s.Where(c => !char.IsWhiteSpace(c)).ToArray());
        // R-8：GT 归一命中=同 SheetId 的 WalkedEntity 文字 trim+去空白归一相等。
        var gtTexts = new HashSet<string>(walked.Select(w => ArchText.TryGet(w.Entity))
            .Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => Norm(t!)), StringComparer.Ordinal);

        foreach (var c in candidates)
        {
            if (!resultsByBlock.TryGetValue(c.BlockName, out var blk) || blk.Claims.Count == 0)
            {
                // fail-closed 口径不变（一律 vision-rejected 不建边），原因诚实：无 claims 但有 parseError
                // → 写明读图/解析失败原因，而非笼统「无视觉 claims」。
                string reason = blk?.ParseError is { Length: > 0 } pe
                    ? $"视觉输出解析/读图失败: {pe}"
                    : "无视觉 claims";
                amb.Add(new RelationAmbiguity("vision-rejected", c.Handle, c.SheetId, reason, ""));
                continue;
            }
            foreach (var cl in blk.Claims)
            {
                if (cl.Kind == "symbol-class")
                {
                    bool ok = AllowedClasses.Contains(cl.Text) && cl.Confidence >= MinConfidence && !string.IsNullOrWhiteSpace(cl.Region);
                    if (!ok)
                    {
                        amb.Add(new RelationAmbiguity("vision-rejected", c.Handle, c.SheetId,
                            $"symbol-class 不过信: {cl.Text}@{cl.Confidence.ToString("0.###", CultureInfo.InvariantCulture)}", cl.Region));
                        continue;
                    }
                    if (Enum.TryParse<SemanticClass>(cl.Text, true, out var cls) && Enum.IsDefined(typeof(SemanticClass), cls))
                    {
                        foreach (var (h, sheet) in handlesByBlock.GetValueOrDefault(c.BlockName) ?? new List<(string, string?)>())
                            extra.Add(new SemanticAnnotation(h, cls, Provenance.LlmInference, AcceptedConfidence,
                                $"视觉补盲: {cl.Text}", sheet));
                    }
                }
                else if (cl.Kind == "label-attach")
                {
                    if (cl.Confidence >= MinConfidence && gtTexts.Contains(Norm(cl.Text)))
                        hints.Add(new RelationLabelHint(c.BlockName, cl.Text.Trim()));
                    else
                        amb.Add(new RelationAmbiguity("vision-rejected", c.Handle, c.SheetId,
                            $"label-attach 不过信(无 GT 命中或低置信): {cl.Text}", cl.Region));
                }
                else
                {
                    // fail-closed：未知 kind 不猜不吞，一律 vision-rejected（可回指 claim 文字）。
                    amb.Add(new RelationAmbiguity("vision-rejected", c.Handle, c.SheetId,
                        $"未知 kind 不入边: {cl.Kind}({cl.Text})", cl.Region));
                }
            }
        }
        return new VisionGateResult(extra, hints, amb);
    }

    /// <summary>解析 View `--vision-graphic` 的 stdout JSON：{"results":[{"block","claims":[…],"parseError":…}]}。
    /// 对齐 ParseGraphicClaims「任意输出不抛」口径：非 JSON→空字典（诚实降级）；根/元素非对象跳过；
    /// confidence 缺失/非数字/越界 [0,1] 同通道跳过；kind 白名单（symbol-class|label-attach），未知跳过；
    /// 每块 parseError 一并收集（M1 收口：读图失败块可回指失败原因）。</summary>
    public static Dictionary<string, ParsedGraphicBlock> ParseGraphicResults(string json)
    {
        var dict = new Dictionary<string, ParsedGraphicBlock>(StringComparer.Ordinal);
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(json);
        }
        catch (JsonException)
        {
            return dict;
        }
        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return dict;
            if (!doc.RootElement.TryGetProperty("results", out var arr) || arr.ValueKind != JsonValueKind.Array) return dict;
            foreach (var r in arr.EnumerateArray())
            {
                if (r.ValueKind != JsonValueKind.Object) continue;
                if (!r.TryGetProperty("block", out var b) || b.ValueKind != JsonValueKind.String) continue;
                var list = new List<VisionGraphicClaim>();
                if (r.TryGetProperty("claims", out var cs) && cs.ValueKind == JsonValueKind.Array)
                {
                    foreach (var c in cs.EnumerateArray())
                    {
                        if (c.ValueKind != JsonValueKind.Object) continue;
                        if (!c.TryGetProperty("kind", out var k) || k.ValueKind != JsonValueKind.String) continue;
                        if (!c.TryGetProperty("text", out var t) || t.ValueKind != JsonValueKind.String) continue;
                        if (!c.TryGetProperty("region", out var rg) || rg.ValueKind != JsonValueKind.String) continue;
                        if (!c.TryGetProperty("confidence", out var cf) || cf.ValueKind != JsonValueKind.Number) continue;
                        // 与 ParseGraphicClaims 同口径（R5）：缺失/非数字/不可表示/越界置信度与缺字段同通道跳过，不静默取 0。
                        if (!cf.TryGetDouble(out var conf) || conf < 0 || conf > 1) continue;
                        string kind = k.GetString()!;
                        if (kind is not ("symbol-class" or "label-attach")) continue;
                        list.Add(new VisionGraphicClaim(kind, t.GetString()!, rg.GetString()!, conf));
                    }
                }
                string? parseError = r.TryGetProperty("parseError", out var pe) && pe.ValueKind == JsonValueKind.String
                    ? pe.GetString()
                    : null;
                dict[b.GetString()!] = new ParsedGraphicBlock(list, parseError);
            }
        }
        return dict;
    }
}
