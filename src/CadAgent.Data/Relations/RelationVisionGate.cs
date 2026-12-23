using System.Text.Json;
using ACadSharp.Entities;
using CadAgent.Core;
using CadAgent.Data.ArchInfo;
using CadAgent.Data.Semantic;
using CadAgent.Data.Vision;

namespace CadAgent.Data.Relations;

public sealed record VisionBlockCandidate(string BlockName, int Instances, string Handle, string? SheetId);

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
        IReadOnlyDictionary<string, IReadOnlyList<VisionGraphicClaim>> claimsByBlock,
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
            if (!claimsByBlock.TryGetValue(c.BlockName, out var claims) || claims.Count == 0)
            {
                amb.Add(new RelationAmbiguity("vision-rejected", c.Handle, c.SheetId, "无视觉 claims", ""));
                continue;
            }
            foreach (var cl in claims)
            {
                if (cl.Kind == "symbol-class")
                {
                    bool ok = AllowedClasses.Contains(cl.Text) && cl.Confidence >= MinConfidence && !string.IsNullOrWhiteSpace(cl.Region);
                    if (!ok)
                    {
                        amb.Add(new RelationAmbiguity("vision-rejected", c.Handle, c.SheetId,
                            $"symbol-class 不过信: {cl.Text}@{cl.Confidence}", cl.Region));
                        continue;
                    }
                    if (Enum.TryParse<SemanticClass>(cl.Text, true, out var cls) && Enum.IsDefined(typeof(SemanticClass), cls))
                    {
                        foreach (var (h, sheet) in handlesByBlock.GetValueOrDefault(c.BlockName) ?? new List<(string, string?)>())
                            extra.Add(new SemanticAnnotation(h, cls, Provenance.LlmInference, AcceptedConfidence,
                                $"视觉补盲: {cl.Text}", sheet));
                    }
                }
                else
                {
                    if (cl.Confidence >= MinConfidence && gtTexts.Contains(Norm(cl.Text)))
                        hints.Add(new RelationLabelHint(c.BlockName, cl.Text.Trim()));
                    else
                        amb.Add(new RelationAmbiguity("vision-rejected", c.Handle, c.SheetId,
                            $"label-attach 不过信(无 GT 命中或低置信): {cl.Text}", cl.Region));
                }
            }
        }
        return new VisionGateResult(extra, hints, amb);
    }

    /// <summary>解析 View `--vision-graphic` 的 stdout JSON：{"results":[{"block","claims":[…]}]}。</summary>
    public static Dictionary<string, IReadOnlyList<VisionGraphicClaim>> ParseGraphicResults(string json)
    {
        var dict = new Dictionary<string, IReadOnlyList<VisionGraphicClaim>>(StringComparer.Ordinal);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("results", out var arr) || arr.ValueKind != JsonValueKind.Array) return dict;
        foreach (var r in arr.EnumerateArray())
        {
            if (!r.TryGetProperty("block", out var b) || b.ValueKind != JsonValueKind.String) continue;
            var list = new List<VisionGraphicClaim>();
            if (r.TryGetProperty("claims", out var cs) && cs.ValueKind == JsonValueKind.Array)
            {
                foreach (var c in cs.EnumerateArray())
                {
                    string? kind = c.TryGetProperty("kind", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
                    string? text = c.TryGetProperty("text", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                    string? region = c.TryGetProperty("region", out var rg) && rg.ValueKind == JsonValueKind.String ? rg.GetString() : null;
                    if (kind is null || text is null || region is null) continue;
                    double conf = c.TryGetProperty("confidence", out var cf) && cf.ValueKind == JsonValueKind.Number && cf.TryGetDouble(out var dv) ? dv : 0;
                    list.Add(new VisionGraphicClaim(kind, text, region, conf));
                }
            }
            dict[b.GetString()!] = list;
        }
        return dict;
    }
}
