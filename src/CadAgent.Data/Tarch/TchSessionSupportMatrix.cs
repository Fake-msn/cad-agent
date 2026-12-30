using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.Tarch;

/// <summary>
/// 会话级有效支持矩阵（R-2 不变量 (c)「几何进入 View 渲染模型」）：
/// 静态 <see cref="TchSupportMatrix"/> 只说明某类「解码器已点亮」，本矩阵进一步要求
/// 本次会话实际解出的 <see cref="TchOverlay"/> 中该类确有产物——TCH_WALL 须在
/// <see cref="TchOverlay.Walls"/> 中有记录，TCH_OPENING 须在
/// <see cref="TchOverlay.Openings"/> 中有记录，TCH_COLUMN 须在
/// <see cref="TchOverlay.Columns"/> 中有记录，TCH_CURTAIN_WALL 须在
/// <see cref="TchOverlay.CurtainWalls"/> 中有记录，TCH_SPACE 须在
/// <see cref="TchOverlay.Spaces"/> 中有记录，TCH_RUPTURE 须在
/// <see cref="TchOverlay.Ruptures"/> 中有记录，TCH_SLAB 须在
/// <see cref="TchOverlay.Slabs"/> 中有记录，TCH_LINESTAIR 须在
/// <see cref="TchOverlay.LineStairs"/> 中有记录，TCH_RECTSTAIR 须在
/// <see cref="TchOverlay.RectStairs"/> 中有记录，TCH_HANDRAIL 须在
/// <see cref="TchOverlay.Handrails"/> 中有记录，TCH_CABLETRY 须在
/// <see cref="TchOverlay.CableTrays"/> 中有记录，TCH_EFITTING 须在
/// <see cref="TchOverlay.EFittings"/> 中有记录，TCH_PIPE 须在
/// <see cref="TchOverlay.Pipes"/> 中有记录，TCH_PIPEFITTING 须在
/// <see cref="TchOverlay.PipeFittings"/> 中有记录，TCH_PIPEVALVE 须在
/// <see cref="TchOverlay.PipeValves"/> 中有记录，TCH_FLANGE 须在
/// <see cref="TchOverlay.Flanges"/> 中有记录，TCH_DOUBLELINEPIPE 须在
/// <see cref="TchOverlay.DoubleLinePipes"/> 中有记录，TCH_EQUIPMENT 须在
/// <see cref="TchOverlay.Equipments"/> 中有记录，TCH_PATH_ARRAY 须在
/// <see cref="TchOverlay.PathArrays"/> 中有记录，TCH_BLOCK_INSERT 须在
/// <see cref="TchOverlay.BlockInserts"/> 中有记录，TCH_WATERTANK 须在
/// <see cref="TchOverlay.WaterTanks"/> 中有记录，TCH_RECT 须在
/// <see cref="TchOverlay.Rects"/> 中有记录，TCH_DIMENSION2 须在
/// <see cref="TchOverlay.DimRecords"/> 中有记录，TCH_TEXT / TCH_MTEXT / TCH_MULTILEADER / TCH_DRAWINGNAME / TCH_ELEVATION / TCH_ARROW / TCH_SYMB_SECTION / TCH_RADIUSDIM / TCH_DRAWINGINDEX / TCH_INDEXPOINTER / TCH_AXIS_LABEL / TCH_COORD / TCH_ERRORMSG / TCH_NORTHTHUMB 须在
/// <see cref="TchOverlay.Texts"/> 中有记录。overlay 为空（DXF 源/侧车缺失）→ 全 false：
/// 已点亮类仍按未解析处理（Yellow 只读），防止假 Green 与写回源/工作副本丢 TCH 对象。
/// </summary>
public sealed class TchSessionSupportMatrix : ISupportMatrix
{
    /// <summary>无任何解码产物（overlay 为空/缺失）：任何类都不支持。</summary>
    public static readonly TchSessionSupportMatrix Empty =
        new(new HashSet<string>(StringComparer.OrdinalIgnoreCase));

    private readonly HashSet<string> _produced;

    private TchSessionSupportMatrix(HashSet<string> produced) => _produced = produced;

    /// <summary>
    /// 由本次会话的 overlay 计算有效矩阵：仅当静态矩阵已点亮 **且** overlay 中该类有实际产物
    /// 才返回 true；overlay 为 null/空 → <see cref="Empty"/>（全 false）。
    /// </summary>
    public static TchSessionSupportMatrix For(TchOverlay? overlay)
    {
        if (overlay is null || overlay.IsEmpty) return Empty;
        var produced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (TchGeomRecord wall in overlay.Walls)
            if (!string.IsNullOrWhiteSpace(wall.DxfClass)) produced.Add(wall.DxfClass.Trim());
        foreach (TchGeomRecord opening in overlay.Openings)
            if (!string.IsNullOrWhiteSpace(opening.DxfClass)) produced.Add(opening.DxfClass.Trim());
        foreach (TchGeomRecord column in overlay.Columns)
            if (!string.IsNullOrWhiteSpace(column.DxfClass)) produced.Add(column.DxfClass.Trim());
        foreach (TchGeomRecord curtainWall in overlay.CurtainWalls)
            if (!string.IsNullOrWhiteSpace(curtainWall.DxfClass)) produced.Add(curtainWall.DxfClass.Trim());
        foreach (TchGeomRecord space in overlay.Spaces)
            if (!string.IsNullOrWhiteSpace(space.DxfClass)) produced.Add(space.DxfClass.Trim());
        foreach (TchGeomRecord rupture in overlay.Ruptures)
            if (!string.IsNullOrWhiteSpace(rupture.DxfClass)) produced.Add(rupture.DxfClass.Trim());
        foreach (TchGeomRecord slab in overlay.Slabs)
            if (!string.IsNullOrWhiteSpace(slab.DxfClass)) produced.Add(slab.DxfClass.Trim());
        foreach (TchGeomRecord stair in overlay.LineStairs)
            if (!string.IsNullOrWhiteSpace(stair.DxfClass)) produced.Add(stair.DxfClass.Trim());
        foreach (TchGeomRecord stair in overlay.RectStairs)
            if (!string.IsNullOrWhiteSpace(stair.DxfClass)) produced.Add(stair.DxfClass.Trim());
        foreach (TchGeomRecord handrail in overlay.Handrails)
            if (!string.IsNullOrWhiteSpace(handrail.DxfClass)) produced.Add(handrail.DxfClass.Trim());
        foreach (TchGeomRecord tray in overlay.CableTrays)
            if (!string.IsNullOrWhiteSpace(tray.DxfClass)) produced.Add(tray.DxfClass.Trim());
        foreach (TchGeomRecord fit in overlay.EFittings)
            if (!string.IsNullOrWhiteSpace(fit.DxfClass)) produced.Add(fit.DxfClass.Trim());
        foreach (TchGeomRecord pipe in overlay.Pipes)
            if (!string.IsNullOrWhiteSpace(pipe.DxfClass)) produced.Add(pipe.DxfClass.Trim());
        foreach (TchGeomRecord fitting in overlay.PipeFittings)
            if (!string.IsNullOrWhiteSpace(fitting.DxfClass)) produced.Add(fitting.DxfClass.Trim());
        foreach (TchGeomRecord valve in overlay.PipeValves)
            if (!string.IsNullOrWhiteSpace(valve.DxfClass)) produced.Add(valve.DxfClass.Trim());
        foreach (TchGeomRecord flange in overlay.Flanges)
            if (!string.IsNullOrWhiteSpace(flange.DxfClass)) produced.Add(flange.DxfClass.Trim());
        foreach (TchGeomRecord dlp in overlay.DoubleLinePipes)
            if (!string.IsNullOrWhiteSpace(dlp.DxfClass)) produced.Add(dlp.DxfClass.Trim());
        foreach (TchGeomRecord equipment in overlay.Equipments)
            if (!string.IsNullOrWhiteSpace(equipment.DxfClass)) produced.Add(equipment.DxfClass.Trim());
        foreach (TchGeomRecord pathArray in overlay.PathArrays)
            if (!string.IsNullOrWhiteSpace(pathArray.DxfClass)) produced.Add(pathArray.DxfClass.Trim());
        foreach (TchGeomRecord blockInsert in overlay.BlockInserts)
            if (!string.IsNullOrWhiteSpace(blockInsert.DxfClass)) produced.Add(blockInsert.DxfClass.Trim());
        foreach (TchGeomRecord waterTank in overlay.WaterTanks)
            if (!string.IsNullOrWhiteSpace(waterTank.DxfClass)) produced.Add(waterTank.DxfClass.Trim());
        foreach (TchGeomRecord rect in overlay.Rects)
            if (!string.IsNullOrWhiteSpace(rect.DxfClass)) produced.Add(rect.DxfClass.Trim());
        foreach (TarchDecodedRecord dim in overlay.DimRecords)
            if (!string.IsNullOrWhiteSpace(dim.DxfClass)) produced.Add(dim.DxfClass.Trim());
        foreach (TchTextRecord text in overlay.Texts)
            if (!string.IsNullOrWhiteSpace(text.DxfClass)) produced.Add(text.DxfClass.Trim());
        return new TchSessionSupportMatrix(produced);
    }

    public bool IsSupported(string cppClassName) =>
        !string.IsNullOrWhiteSpace(cppClassName)
        && TchSupportMatrix.Instance.IsSupported(cppClassName)
        && _produced.Contains(cppClassName.Trim());
}
