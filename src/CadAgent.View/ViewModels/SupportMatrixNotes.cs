using CadAgent.Core;
using CadAgent.Data;

namespace CadAgent.View.ViewModels;

/// <summary>
/// 支持矩阵点亮后的 census 警示文案（MainWindow stateNotes 单点来源，R-5）：
/// 未点亮类 → 「含 {N} 个未解析天正对象，显示不完整（只读审查）」；
/// 点亮类 → 「另 {M} 个已支持天正对象已解析显示（TCH_WALL 40、TCH_DIMENSION2 6）」。
/// </summary>
public static class SupportMatrixNotes
{
    public static IReadOnlyList<string> Build(UnparsedCensus census, ISupportMatrix matrix)
    {
        if (census.TotalCount == 0) return Array.Empty<string>();
        UnparsedSplit split = census.SplitBy(matrix);
        var notes = new List<string>();
        if (split.UnsupportedCount > 0)
            notes.Add($"含 {split.UnsupportedCount} 个未解析天正对象，显示不完整（只读审查）");
        if (split.SupportedCount > 0)
            notes.Add($"另 {split.SupportedCount} 个已支持天正对象已解析显示（{string.Join("、", split.Supported.Select(c => $"{c.CppClassName} {c.Count}"))}）");
        return notes;
    }
}
