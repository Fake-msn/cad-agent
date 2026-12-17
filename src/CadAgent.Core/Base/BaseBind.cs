using CadAgent.Core.Cad;

namespace CadAgent.Core;

public sealed record BaseLayerState(string Name, int Color, bool On, bool Frozen, bool Plot);
public sealed record BaseLayerEdit(string Name, BaseAction Action);
public sealed record BaseBindResult(bool Bound, string OutPath, IReadOnlyList<string> Warnings, string? DegradedReason);

/// <summary>--bind 编排（spec §1 D5-1/D5-5）：Open→读层→按规则改层→SaveAs→Close(false)。
/// 运行期失败不抛（返回 Bound=false + DegradedReason 供调用方降级引用式）；参数/路径错直接抛（不降级）。
/// R8 drop 真删语义：Drop=删对象+删层；单层删不动→该层降级 Hide 重试并记
/// Warnings（drop degraded to hide: &lt;层&gt; (&lt;原因&gt;)），不得整体降级引用式。</summary>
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
        var warnings = new List<string>();
        try
        {
            runtime.Open(absArch);
            var layers = runtime.ReadBaseLayers();
            var edits = layers.Select(l => new BaseLayerEdit(l.Name, BaseRuleMatcher.Decide(rules, l.Name).Action)).ToList();
            try { runtime.ApplyBaseLayerEdits(edits); }
            catch (Exception) { ApplyPerLayer(runtime, edits, warnings); }   // R8 逐层归因，见下
            runtime.SaveAs(absOut);
            runtime.Close(false);   // SaveAs 已落产物；Close(false) 保证原图不保存
            return new BaseBindResult(true, outPath, warnings, null);
        }
        catch (Exception ex) when (ex is not InvalidOperationException and not FileNotFoundException)
        {
            try { runtime.Close(false); } catch { /* 降级路径 best-effort 关文档；不 quit 他方实例 */ }
            return new BaseBindResult(false, outPath, warnings, $"{ex.GetType().Name}: {ex.Message}");
        }
        finally { runtime.Dispose(); }
    }

    // R8 逐层归因（先试 ApplyBaseLayerEdits 单独每层，逐层 try）：批量改层失败后逐层重做——
    // Drop 层删不动（如仍被块定义/参照占用）→该层改 Hide 重试并记 Warnings，不得整体降级引用式；
    // 非 Drop 层失败、Hide 重试亦失败→上抛（整体运行期失败仍走降级引用式）。
    // 批量失败是原子性未知的中途失败：Drop 重做若因“层已不存在”再失败且层确已消失，
    // 说明批量阶段已把该层真删成功——照常跳过不误报降级（Gray/Hide 重做幂等，无此歧义）。
    private static void ApplyPerLayer(ICadRuntime runtime, List<BaseLayerEdit> edits, List<string> warnings)
    {
        foreach (var edit in edits)
        {
            if (edit.Action != BaseAction.Drop)
            {
                runtime.ApplyBaseLayerEdits(new[] { edit });   // 非 Drop 失败→上抛=降级引用式
                continue;
            }
            try { runtime.ApplyBaseLayerEdits(new[] { edit }); }
            catch (Exception dropEx)
            {
                try { runtime.ApplyBaseLayerEdits(new[] { new BaseLayerEdit(edit.Name, BaseAction.Hide) }); }
                catch (Exception hideEx)
                {
                    bool present = runtime.ReadBaseLayers()
                        .Any(l => string.Equals(l.Name, edit.Name, StringComparison.OrdinalIgnoreCase));
                    if (!present) continue;   // 批量阶段已真删成功（部分应用后的重做）→不误报
                    throw new CadRuntimeException($"Drop 层降级 Hide 亦失败: {edit.Name}: {hideEx.Message}", hideEx);
                }
                warnings.Add($"drop degraded to hide: {edit.Name} ({dropEx.GetType().Name}: {dropEx.Message})");
            }
        }
    }
}
