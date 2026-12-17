using ACadSharp.Entities;

namespace CadAgent.Data.ArchInfo;

/// <summary>
/// 实体文本取值。**分支顺序铁律**：MText / AttributeEntity 必须先于 TextEntity
/// （见 TextHandlers.cs:100 注释——顺序错会漏 MText）。
/// </summary>
public static class ArchText
{
    public static string? TryGet(Entity entity) => entity switch
    {
        MText m => m.Value,
        AttributeEntity a => a.Value,
        TextEntity t => t.Value,
        _ => null,
    };
}
