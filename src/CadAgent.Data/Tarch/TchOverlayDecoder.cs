using ACadSharp;
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.Tarch;

/// <summary>
/// DrawingSession DWG 读取顺带解码（零额外读盘，R-3）：从 DwgReader.TchPayloads 解已点亮类产物——
/// TCH_WALL 几何（TchGeomService.DecodePayloads）+ TCH_DIMENSION2 量测记录（TarchDecodeService.DecodeOne，
/// 仅留 DimensionRun 有量测者；供 DimGeomAdapter 渲染）+ TCH_TEXT / TCH_MULTILEADER 文本标注
/// （TchTextDecoder / TchMultiLeaderDecoder）。其余类不产物。
/// </summary>
public static class TchOverlayDecoder
{
    public static TchOverlay Decode(IReadOnlyList<TchRawPayload> payloads, CadDocument doc)
    {
        if (payloads.Count == 0) return TchOverlay.Empty;

        var layerNames = new Dictionary<ulong, string>();
        foreach (var layer in doc.Layers) layerNames[layer.Handle] = layer.Name;
        var blockNames = new Dictionary<ulong, string>();
        foreach (var br in doc.BlockRecords) blockNames[br.Handle] = br.Name;

        var walls = TchGeomService.DecodePayloads(payloads, layerNames, blockNames, out _);
        var dims = new List<TarchDecodedRecord>();
        var texts = new List<TchTextRecord>();
        foreach (TchRawPayload p in payloads)
        {
            bool isDim = string.Equals(p.DxfClassName, "TCH_DIMENSION2", StringComparison.OrdinalIgnoreCase);
            bool isText = string.Equals(p.DxfClassName, "TCH_TEXT", StringComparison.OrdinalIgnoreCase);
            bool isMLeader = string.Equals(p.DxfClassName, "TCH_MULTILEADER", StringComparison.OrdinalIgnoreCase);
            if (!isDim && !isText && !isMLeader) continue;
            string? layer = p.LayerHandle is ulong lh && layerNames.TryGetValue(lh, out var name) ? name : null;
            string? space = TchSpaceOwnership.Label(p.EntityMode, p.OwnerBlockHandle, blockNames);
            if (isDim)
            {
                TarchDecodedRecord rec = TarchDecodeService.DecodeOne(p, p.Handle.ToString("X"), layer, space);
                if (rec.DimensionRun is { Measurements.Count: > 0 }) dims.Add(rec);
                continue;
            }
            TchTextGeom? geom = isText
                ? TchTextDecoder.Decode(p.ClassBytes, p.TextBytes)
                : TchMultiLeaderDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (geom is null) continue;
            texts.Add(new TchTextRecord(
                p.Handle.ToString("X"), isText ? "TCH_TEXT" : "TCH_MULTILEADER", layer, space,
                geom.Text, geom.X, geom.Y, geom.Height, geom.RotationRad));
        }
        return new TchOverlay(walls, dims) { Texts = texts };
    }
}
