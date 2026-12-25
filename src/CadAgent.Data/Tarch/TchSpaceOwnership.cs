namespace CadAgent.Data.Tarch;

/// <summary>
/// 天正记录层空间归属标签（<see cref="TarchDecodeService"/> 与 <see cref="TchGeomService"/> 共用）：
/// EntityMode 2=模型空间→null；1=图纸空间→"paper"；其余（块内实体）→"block:{块名}"，
/// 块名未知退句柄十六进制，无句柄退 "?"。
/// </summary>
internal static class TchSpaceOwnership
{
    internal static string? Label(
        byte entityMode, ulong? ownerBlockHandle, IReadOnlyDictionary<ulong, string> blockNames)
    {
        return entityMode switch
        {
            2 => null,
            1 => "paper",
            _ => ownerBlockHandle is ulong oh && blockNames.TryGetValue(oh, out var bn)
                ? "block:" + bn
                : "block:" + (ownerBlockHandle?.ToString("X") ?? "?"),
        };
    }
}
