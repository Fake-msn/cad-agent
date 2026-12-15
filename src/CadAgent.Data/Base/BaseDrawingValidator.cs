using System.Globalization;
using ACadSharp;
using ACadSharp.Blocks;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Core;

namespace CadAgent.Data.Base;

public static class BaseDrawingValidator
{
    /// <summary>测试缝（修复轮 1，仿 BaseRuleLoader.DefaultYamlSourceForTests 先例）：非 null 时 Validate
    /// 直接返回其给出的错误清单，跳过真实回读。仅供测试注入失败清单以覆盖 Build 删产物分支；生产代码不设置，行为不变。</summary>
    internal static Func<string, string, string, IReadOnlyList<BasePlanItem>, IReadOnlyList<string>>? ValidateOverrideForTests;

    /// <summary>回读校验（写盘后强制）：版本 AC1027、XREF 记录（flags/path 逐字/未解析）、1 个 INSERT、
    /// 覆盖层存在且颜色/开/冻结/不打印与动作一致。返回错误清单（空=通过）。</summary>
    public static IReadOnlyList<string> Validate(string hostPath, string expectedArchAbsPath, string xrefName, IReadOnlyList<BasePlanItem> plan)
    {
        var testOverride = ValidateOverrideForTests;
        if (testOverride is not null) return testOverride(hostPath, expectedArchAbsPath, xrefName, plan);
        var errors = new List<string>();
        CadDocument back;
        // API 实测：DwgReader 不 dispose 泄漏句柄（读失败也泄漏）；using 收口，异常路径同样释放。
        try { using (var reader = new DwgReader(hostPath)) back = reader.Read(); }
        catch (Exception ex) { return new[] { $"readback failed: {ex.Message}" }; }   // DXF 误用路径也落此

        if (back.Header.Version != ACadVersion.AC1027)
            errors.Add($"version={back.Header.Version} (expected AC1027)");
        var xr = back.BlockRecords.FirstOrDefault(b => b.Name == xrefName);
        if (xr is null) errors.Add($"xref block '{xrefName}' missing");
        else
        {
            if ((xr.Flags & BlockTypeFlags.XRef) == 0) errors.Add("xref flags lack XRef");
            if (xr.Entities.Count != 0) errors.Add($"xref must be unresolved (entities={xr.Entities.Count})");
            string path = xr.BlockEntity?.XRefPath ?? "";
            if (!string.Equals(path, expectedArchAbsPath, StringComparison.Ordinal))
                errors.Add($"xref path mismatch: readback length={path.Length} expected length={expectedArchAbsPath.Length}");
        }
        int inserts = back.Entities.OfType<Insert>().Count(i => i.Block?.Name == xrefName);
        if (inserts != 1) errors.Add($"model-space inserts of {xrefName}={inserts.ToString(CultureInfo.InvariantCulture)} (expected 1)");

        foreach (var item in plan)
        {
            string name = $"{xrefName}|{item.ArchLayer}";
            var l = back.Layers.FirstOrDefault(x => string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase));
            if (l is null) { errors.Add($"override layer missing: {name}"); continue; }
            if (l.Color.Index != BaseDrawingBuilder.GrayIndex) errors.Add($"{name} color={l.Color.Index} (expected 8)");
            bool hide = item.Action == BaseAction.Hide;
            if (l.IsOn == hide) errors.Add($"{name} IsOn={l.IsOn} (expected {!hide})");
            if (((l.Flags & LayerFlags.Frozen) != 0) != hide) errors.Add($"{name} frozen mismatch");
            if (l.PlotFlag == hide) errors.Add($"{name} PlotFlag={l.PlotFlag} (expected {!hide})");
        }
        return errors;
    }
}
