using CadAgent.Core.Cad;

namespace CadAgent.Core;

public sealed record BaseLayerState(string Name, int Color, bool On, bool Frozen, bool Plot);
public sealed record BaseLayerEdit(string Name, BaseAction Action);
public sealed record BaseBindResult(bool Bound, string OutPath, IReadOnlyList<string> Warnings, string? DegradedReason);

/// <summary>--bind 编排（spec §1 D5-1/D5-5）：Open→读层→按规则改层→SaveAs→Close(false)。
/// 运行期失败不抛（返回 Bound=false + DegradedReason 供调用方降级引用式）；参数/路径错直接抛（不降级）。</summary>
public static class BaseBindRunner
{
    public static BaseBindResult TryBind(Func<ICadRuntime> runtimeFactory, string archPath, string outPath, BaseRuleSet rules)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(outPath);
        string absArch = Path.GetFullPath(archPath);
        string absOut = Path.GetFullPath(outPath);
        if (string.Equals(absArch, absOut, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("产物路径不得与建筑图相同（禁止写回原图）");
        if (!File.Exists(absArch)) throw new FileNotFoundException("建筑图不存在", absArch);
        var runtime = runtimeFactory();
        try
        {
            runtime.Open(absArch);
            var layers = runtime.ReadBaseLayers();
            var edits = layers.Select(l => new BaseLayerEdit(l.Name, BaseRuleMatcher.Decide(rules, l.Name).Action)).ToList();
            runtime.ApplyBaseLayerEdits(edits);
            runtime.SaveAs(absOut);
            runtime.Close(false);   // SaveAs 已落产物；Close(false) 保证原图不保存
            return new BaseBindResult(true, outPath, Array.Empty<string>(), null);
        }
        catch (Exception ex) when (ex is not InvalidOperationException and not FileNotFoundException)
        {
            try { runtime.Close(false); } catch { /* 降级路径 best-effort 关文档；不 quit 他方实例 */ }
            return new BaseBindResult(false, outPath, Array.Empty<string>(), $"{ex.GetType().Name}: {ex.Message}");
        }
        finally { runtime.Dispose(); }
    }
}
