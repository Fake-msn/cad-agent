using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.Tarch;

/// <summary>
/// 天正实体几何读取口：<see cref="DecodeFile"/> 走 <see cref="DwgReader"/> 读 TchPayloads，
/// 仅解 TCH_WALL（其余类本切片不解），逐条解析 LayerHandle→图层名、空间归属（与
/// TarchDecodeService 同款 switch）后交 <see cref="TchWallGeomDecoder.Decode"/>。
/// 单条容错：一条 payload 解码异常/结构不符 → 丢弃该条、继续（不杀批次）。
/// </summary>
public static class TchGeomService
{
    /// <summary>
    /// 解码单个 DWG 的 TCH_WALL 几何 → 记录列表（顺序 = 读取顺序，仅含解出项）。
    /// 非 .dwg 源 → 空列表。文件级读失败（损坏 DWG）抛出，由调用方降级/报错。
    /// </summary>
    public static IReadOnlyList<TchGeomRecord> DecodeFile(string dwgPath)
    {
        if (!string.Equals(Path.GetExtension(dwgPath), ".dwg", StringComparison.OrdinalIgnoreCase))
        {
            return Array.Empty<TchGeomRecord>();
        }

        using var reader = new DwgReader(dwgPath);
        var doc = reader.Read();

        var blockNames = new Dictionary<ulong, string>();
        foreach (var br in doc.BlockRecords)
        {
            blockNames[br.Handle] = br.Name;
        }

        var layerNames = new Dictionary<ulong, string>();
        foreach (var layer in doc.Layers)
        {
            layerNames[layer.Handle] = layer.Name;
        }

        var outList = new List<TchGeomRecord>();
        foreach (var p in reader.TchPayloads.Items)
        {
            if (!string.Equals(p.DxfClassName, "TCH_WALL", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            string? layer = p.LayerHandle is ulong lh && layerNames.TryGetValue(lh, out var ln)
                ? ln
                : null;
            string? space = p.EntityMode switch
            {
                2 => null,
                1 => "paper",
                _ => p.OwnerBlockHandle is ulong oh && blockNames.TryGetValue(oh, out var bn)
                    ? "block:" + bn
                    : "block:" + (p.OwnerBlockHandle?.ToString("X") ?? "?"),
            };
            TchGeomRecord? rec;
            try
            {
                rec = TchWallGeomDecoder.Decode(
                    p.Handle.ToString("X"), layer, space,
                    p.ClassBytes ?? Array.Empty<byte>(), p.TextBytes);
            }
            catch
            {
                rec = null; // 单条容错：一个坏 payload 不杀整批
            }
            if (rec is not null)
            {
                outList.Add(rec);
            }
        }
        return outList;
    }
}
