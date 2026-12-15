using ACadSharp;
using ACadSharp.Blocks;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;
using CadAgent.Core;

namespace CadAgent.Data.Base;

public sealed record BasePlanItem(string ArchLayer, BaseAction Action, BaseAction RequestedAction, string? RulePattern, bool Exact);

public sealed record BasePrepareResult(string OutPath, string XrefName, string XrefPath, IReadOnlyList<BasePlanItem> Plan, IReadOnlyList<string> Warnings);

public static class BaseDrawingBuilder
{
    public const string DefaultXrefName = "BASEARCH";
    public const short GrayIndex = 8;

    /// <summary>逐层决策；drop 降级为 hide（引用式）；冲突入 warnings。</summary>
    public static IReadOnlyList<BasePlanItem> PlanLayers(IReadOnlyList<string> archLayers, BaseRuleSet rules, List<string> warnings)
    {
        var plan = new List<BasePlanItem>();
        foreach (string layer in archLayers)
        {
            var hits = BaseRuleMatcher.Matches(rules, layer);
            var dec = BaseRuleMatcher.Decide(rules, layer);
            if (hits.Count > 1)
                warnings.Add($"conflict: layer '{layer}' matched [{string.Join(", ", hits.Select(h => $"{h.Pattern}->{h.Action}"))}] -> took '{dec.RulePattern}'");
            var effective = dec.Action == BaseAction.Drop ? BaseAction.Hide : dec.Action;
            plan.Add(new BasePlanItem(layer, effective, dec.Action, dec.RulePattern, dec.Exact));
        }
        return plan;
    }

    public static BasePrepareResult Build(string archPath, string outPath, BaseRuleSet rules, string xrefName = DefaultXrefName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outPath);
        string absArch = Path.GetFullPath(archPath);
        if (string.Equals(absArch, Path.GetFullPath(outPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("产物路径不得与建筑图相同（禁止写回原图）");
        if (!File.Exists(absArch)) throw new FileNotFoundException("建筑图不存在", absArch);
        // API 实测（ACadSharp 3.8.35）：DwgReader 不 dispose 会持文件句柄到 GC 终结（File.Delete 抛占用）；
        // 文档为急加载，dispose 后 doc 独立可用（探针实证）。故 using 收口（同 BaseRulesDeriver 惯例）。
        CadDocument archDoc;
        using (var archReader = new DwgReader(absArch)) archDoc = archReader.Read();
        var archLayers = archDoc.Layers.Select(l => l.Name).Where(n => !string.IsNullOrEmpty(n)).ToList();
        var warnings = new List<string>();
        var plan = PlanLayers(archLayers, rules, warnings);

        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;   // CJK 路径钉 AC1027（AC1015/AC1018 写中文有损）
        var xref = new BlockRecord(xrefName, absArch, isOverlay: false);
        doc.BlockRecords.Add(xref);
        doc.Entities.Add(new Insert(xref) { InsertPoint = new XYZ(0, 0, 0) });
        foreach (var item in plan)
        {
            var l = new Layer($"{xrefName}|{item.ArchLayer}") { Color = new Color(GrayIndex) };
            if (item.Action == BaseAction.Hide)
            {
                l.IsOn = false;
                l.PlotFlag = false;
                l.Flags = LayerFlags.Frozen;
            }
            doc.Layers.Add(l);
        }
        string? dir = Path.GetDirectoryName(Path.GetFullPath(outPath));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        string tmp = outPath + ".tmp";
        using (var fs = File.Create(tmp)) new DwgWriter(fs, doc).Write();
        File.Move(tmp, outPath, overwrite: true);

        var errors = BaseDrawingValidator.Validate(outPath, absArch, xrefName, plan);
        if (errors.Count > 0)
        {
            try { File.Delete(outPath); } catch { /* 清理失败不掩盖原错 */ }
            throw new InvalidOperationException("底图回读校验失败（产物已删除）: " + string.Join("; ", errors));
        }
        return new BasePrepareResult(outPath, xrefName, absArch, plan, warnings);
    }
}
