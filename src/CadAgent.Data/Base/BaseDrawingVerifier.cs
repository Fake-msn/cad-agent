using System.Globalization;
using ACadSharp;
using ACadSharp.Blocks;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Core;

namespace CadAgent.Data.Base;

public sealed record BaseVerifyCriterion(string Name, bool Passed, string Summary);

public sealed record BaseVerifyReport(string HostFile, string ArchFile, string? ElecFile,
    IReadOnlyList<BaseVerifyCriterion> Criteria, IReadOnlyList<string> Diffs);

/// <summary>对拍验收（spec D5-4）：5 判据 + 逐层差异，不设硬门禁（差异只报告不影响退出码）。</summary>
public static class BaseDrawingVerifier
{
    public static BaseVerifyReport Verify(string hostPath, string archPath, string? elecPath, BaseRuleSet rules,
        string xrefName = BaseDrawingBuilder.DefaultXrefName)
    {
        // ACadSharp 事实（同 BaseDrawingBuilder/BaseRulesDeriver 惯例）：DwgReader 不 dispose 会持句柄到
        // GC 终结（测试 finally File.Delete 会锁死）——using 收口；文档急加载，dispose 后 doc 独立可用。
        CadDocument host, arch;
        using (var r = new DwgReader(hostPath)) host = r.Read();
        using (var r = new DwgReader(archPath)) arch = r.Read();
        var archLayers = arch.Layers.Select(l => l.Name).Where(n => !string.IsNullOrEmpty(n)).ToList();
        var plan = BaseDrawingBuilder.PlanLayers(archLayers, rules, new List<string>());
        var diffs = new List<string>();
        var criteria = new List<BaseVerifyCriterion>();

        // C1 覆盖条目齐：每层有 `<xref>|<层>` 覆盖层，且开/冻/打印状态与动作一致（hide→隐藏，gray→灰显可见）。
        // 判别力口径（本库测试 2）：仅查名字存在判不出「校验规则更宽后宿主仍留旧状态」——A-*→hide 时宿主的
        // BASEARCH|A-WALL 仍可见灰显＝缺 hide 形态覆盖条目，必须计 missing（否则该用例恒绿无判别力）。
        int covered = 0;
        foreach (var item in plan)
        {
            string name = $"{xrefName}|{item.ArchLayer}";
            var l = host.Layers.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            bool wantHidden = item.Action is BaseAction.Hide or BaseAction.Drop;
            bool isHidden = l is not null && (!l.IsOn || (l.Flags & LayerFlags.Frozen) != 0 || !l.PlotFlag);
            if (l is not null && isHidden == wantHidden) covered++;
            else diffs.Add($"C1 missing override: {name}"
                + (l is null ? "" : $" (planned {(wantHidden ? "hidden" : "gray")}, host {(isHidden ? "hidden" : "gray/visible")})"));
        }
        criteria.Add(new("C1-overrides-complete", covered == plan.Count, $"{covered}/{plan.Count}"));

        // C2 保留层（gray 动作）颜色为灰
        int grayTotal = 0, grayOk = 0;
        foreach (var item in plan.Where(p => p.Action == BaseAction.Gray))
        {
            grayTotal++;
            var l = host.Layers.FirstOrDefault(x => string.Equals(x.Name, $"{xrefName}|{item.ArchLayer}", StringComparison.OrdinalIgnoreCase));
            if (l is not null && l.Color.Index == BaseDrawingBuilder.GrayIndex) grayOk++;
            else diffs.Add($"C2 not gray: {xrefName}|{item.ArchLayer}");
        }
        criteria.Add(new("C2-kept-layers-gray", grayOk == grayTotal, $"{grayOk}/{grayTotal}"));

        // C3 隐藏集合与样本一致（有样本才判）
        if (elecPath is not null)
        {
            var elecLayers = BaseRulesDeriver.ReadLayers(elecPath);
            int cmp = 0, same = 0;
            foreach (var item in plan)
            {
                var (_, sampleAction) = BaseRulesDeriver.ClassifySampleLayers(elecLayers, item.ArchLayer);
                bool sampleHidden = sampleAction is BaseAction.Hide or BaseAction.Drop;
                bool oursHidden = item.Action == BaseAction.Hide;
                cmp++;
                if (sampleHidden == oursHidden) same++;
                else diffs.Add($"C3 hidden-set diff: {item.ArchLayer} sample={(sampleHidden ? "hidden" : "gray")} ours={(oursHidden ? "hidden" : "gray")}");
            }
            criteria.Add(new("C3-hidden-set-vs-sample", same == cmp, $"{same}/{cmp}"));
        }

        // C4 模型空间恰 1 个 xref INSERT
        int inserts = host.Entities.OfType<Insert>().Count(i => i.Block?.Name == xrefName);
        if (inserts != 1) diffs.Add($"C4 inserts of {xrefName}={inserts.ToString(CultureInfo.InvariantCulture)}");
        criteria.Add(new("C4-single-insert", inserts == 1, inserts.ToString(CultureInfo.InvariantCulture)));

        // C5 XREF 记录有效：flags XRef + 未解析 + path 逐字 == arch 绝对路径且文件存在 + 版本 AC1024/AC1027
        var xr = host.BlockRecords.FirstOrDefault(b => b.Name == xrefName);
        string xrefPath = xr?.BlockEntity?.XRefPath ?? "";
        bool ok5 = xr is not null && (xr.Flags & BlockTypeFlags.XRef) != 0 && xr.Entities.Count == 0
                   && string.Equals(xrefPath, Path.GetFullPath(archPath), StringComparison.Ordinal)
                   && File.Exists(xrefPath)
                   && host.Header.Version is ACadVersion.AC1024 or ACadVersion.AC1027;
        if (!ok5) diffs.Add("C5 xref record invalid (flags/unresolved/path/version)");
        criteria.Add(new("C5-xref-record-valid", ok5, ok5 ? "ok" : "invalid"));

        return new BaseVerifyReport(Path.GetFileName(hostPath), Path.GetFileName(archPath),
            elecPath is null ? null : Path.GetFileName(elecPath), criteria, diffs);
    }
}
