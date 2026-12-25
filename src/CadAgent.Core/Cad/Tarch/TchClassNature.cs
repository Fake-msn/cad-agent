namespace CadAgent.Core.Cad.Tarch;

/// <summary>
/// 天正类「占几何空间 / 纯标注」性质判定（闸口细化：纯标注未解析仅警示，其余阻断修改）。
/// 白名单仅纳入 5 标本 census 观测到的纯文本/标注/符号类；未列入类（含未知、非天正、
/// TCH_SPACE/TCH_RECT/几何类）一律按占几何空间处理（fail-safe 阻断）。
/// </summary>
public static class TchClassNature
{
    private static readonly HashSet<string> AnnotationOnly = new(StringComparer.OrdinalIgnoreCase)
    {
        "TCH_TEXT",
        "TCH_MTEXT",
        "TCH_MULTILEADER",
        "TCH_DRAWINGNAME",
        "TCH_DRAWINGINDEX",
        "TCH_INDEXPOINTER",
        "TCH_AXIS_LABEL",
        "TCH_ELEVATION",
        "TCH_ARROW",
        "TCH_COORD",
        "TCH_RADIUSDIM",
        "TCH_DIMENSION2",
        "TCH_SYMB_SECTION",
        "TCH_NORTHTHUMB",
        "TCH_ERRORMSG",
    };

    /// <summary>是否纯标注类（不占几何空间；未解析时仅警示不阻断修改）。</summary>
    public static bool IsAnnotationOnly(string? cppClassName) =>
        !string.IsNullOrWhiteSpace(cppClassName) && AnnotationOnly.Contains(cppClassName.Trim());

    /// <summary>是否占几何空间（未解析时阻断修改；默认 fail-safe）。</summary>
    public static bool IsGeometryOccupying(string? cppClassName) => !IsAnnotationOnly(cppClassName);
}
