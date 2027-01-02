using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;

namespace CadAgent.View.ViewModels;

/// <summary>
/// 支持矩阵点亮后的 census 警示文案（MainWindow stateNotes 单点来源，R-5）：
/// 未点亮占几何类 → 「含 {G} 个未解析天正几何对象，显示不完整（只读审查）」；
/// 未点亮纯标注类 → 「含 {A} 个未解析天正标注对象（仅警示，不阻断修改）」；
/// 点亮类 → 「另 {M} 个已支持天正对象已解析显示（1 点锚点类仅渲染定位标记（×，非真实符号几何）；TCH_WALL 40、TCH_DIMENSION2 6）」。
/// </summary>
public static class SupportMatrixNotes
{
    public static IReadOnlyList<string> Build(UnparsedCensus census, ISupportMatrix matrix)
    {
        if (census.TotalCount == 0) return Array.Empty<string>();
        UnparsedSplit split = census.SplitBy(matrix);
        var notes = new List<string>();
        int geometryCount = split.Unsupported
            .Where(c => TchClassNature.IsGeometryOccupying(c.CppClassName))
            .Sum(c => c.Count);
        int annotationCount = split.Unsupported
            .Where(c => TchClassNature.IsAnnotationOnly(c.CppClassName))
            .Sum(c => c.Count);
        if (geometryCount > 0)
            notes.Add($"含 {geometryCount} 个未解析天正几何对象，显示不完整（只读审查）");
        if (annotationCount > 0)
            notes.Add($"含 {annotationCount} 个未解析天正标注对象（仅警示，不阻断修改）");
        if (split.SupportedCount > 0)
            notes.Add($"另 {split.SupportedCount} 个已支持天正对象已解析显示（1 点锚点类仅渲染定位标记（×，非真实符号几何）；{string.Join("、", split.Supported.Select(c => $"{c.CppClassName} {c.Count}"))}）");
        return notes;
    }
}
