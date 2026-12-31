using ACadSharp;
using ACadSharp.IO;
using CadAgent.Core.Cad.Tarch;

namespace CadAgent.Data.Tarch;

/// <summary>
/// DrawingSession DWG 读取顺带解码（零额外读盘，R-3）：从 DwgReader.TchPayloads 解已点亮类产物——
/// TCH_WALL 几何（TchGeomService.DecodePayloads）+ TCH_OPENING 平面轮廓几何（TchOpeningDecoder，
/// 闭合矩形入 Overlay.Openings）+ TCH_COLUMN 截面轮廓几何（TchColumnDecoder，闭合/开口折线入 Overlay.Columns）
/// + TCH_CURTAIN_WALL 中心线几何（TchCurtainWallDecoder，bulge 弧已采样折线入 Overlay.CurtainWalls）
/// + TCH_SPACE 房间边界几何（TchSpaceDecoder，主边界+孔闭合折线入 Overlay.Spaces）
/// + TCH_RUPTURE 折断符号几何（TchRuptureDecoder，分段锯齿/直线开放折线入 Overlay.Ruptures）
/// + TCH_SLAB 平板边界几何（TchSlabDecoder，主边界+孔闭合折线入 Overlay.Slabs）
/// + TCH_LINESTAIR 直线楼梯几何（TchLineStairDecoder，分段开放折线入 Overlay.LineStairs；含侧梁曲线）
/// + TCH_RECTSTAIR 矩形楼梯几何（TchRectStairDecoder，两跑开放折线 + 平台闭合折线入 Overlay.RectStairs；含子跑侧梁曲线）
/// + TCH_HANDRAIL 独立栏杆几何（TchHandRailDecoder，两侧边开放折线 + 首尾连线入 Overlay.Handrails）
/// + TCH_CABLETRY 桥架几何（TchCableTrayDecoder，矩形轮廓 4 条开放边折线入 Overlay.CableTrays）
/// + TCH_EFITTING 电气附件几何（TchEFittingDecoder，弯头 7 段 / 三通 10 段轮廓开放边折线入 Overlay.EFittings）
/// + TCH_PIPE 管线中心线（TchPipeDecoder，Start→End 2 点开放折线入 Overlay.Pipes）
/// + TCH_PIPEFITTING 管件定位点（TchPipeFittingDecoder，单位置点 1 点折线入 Overlay.PipeFittings）
/// + TCH_PIPEVALVE 阀门插入定位点（TchPipeValveDecoder，1 点折线入 Overlay.PipeValves；块引用未重建）
/// + TCH_FLANGE 法兰定位点（TchFlangeDecoder，1 点折线入 Overlay.Flanges；terminal 线未重建）
/// + TCH_DOUBLELINEPIPE 双线管（TchDoubleLinePipeDecoder，中心线 + ±Width/2 双线 3 条 2 点开放折线入 Overlay.DoubleLinePipes）
/// + TCH_EQUIPMENT 设备插入定位点（TchEquipmentDecoder，1 点折线入 Overlay.Equipments；块引用未重建）
/// + TCH_PATH_ARRAY 路径阵列路径折线（TchPathArrayDecoder，路径顶点开放折线入 Overlay.PathArrays；块引用阵列未重建）
/// + TCH_BLOCK_INSERT 块插入定位点（TchBlockInsertDecoder，1 点折线入 Overlay.BlockInserts；块引用未重建）
/// + TCH_WATERTANK 水箱平面矩形（TchWaterTankDecoder，主矩形+孔矩形闭合折线入 Overlay.WaterTanks；其余 DrawPlan 细节未重建）
/// + TCH_RECT 矩形轮廓（TchRectDecoder，闭合轮廓折线+RectFlag 对角线开放折线入 Overlay.Rects）
/// + TCH_DIMENSION2 量测记录（TarchDecodeService.DecodeOne，
/// 仅留 DimensionRun 有量测者；供 DimGeomAdapter 渲染）+ TCH_TEXT / TCH_MTEXT / TCH_MULTILEADER /
/// TCH_DRAWINGNAME / TCH_ELEVATION / TCH_ARROW / TCH_SYMB_SECTION / TCH_RADIUSDIM / TCH_DRAWINGINDEX /
/// TCH_INDEXPOINTER / TCH_AXIS_LABEL / TCH_COORD / TCH_ERRORMSG / TCH_NORTHTHUMB 文本标注
/// （TchTextDecoder / TchMTextDecoder / TchMultiLeaderDecoder / TchDrawingNameDecoder /
/// TchElevationDecoder / TchArrowDecoder / TchSectionDecoder / TchRadiusDimDecoder / TchDrawingIndexDecoder /
/// TchIndexPointerDecoder / TchAxisLabelDecoder / TchCoordDecoder / TchPromptMarkDecoder / TchNorthThumbDecoder）。
/// TCH_ARROW 可含 text1/text2 两条记录、TCH_SYMB_SECTION 双端两条记录、TCH_DRAWINGINDEX 索引/图号/比例最多三条（`#2`/`#3`）、
/// TCH_INDEXPOINTER / TCH_AXIS_LABEL 依次多记录（`#2`..）、TCH_COORD 坐标 X/Y 两条（`#2`）。
/// TCH_NORTHTHUMB 无可见文本（标本串空）：空文本记录承载锚点参数以点亮矩阵（渲染跳过空文本）。
/// 其余类不产物。
/// </summary>
public static class TchOverlayDecoder
{
    public static TchOverlay Decode(
        IReadOnlyList<TchRawPayload> payloads, CadDocument doc, TchGlobalConfig? config = null)
    {
        if (payloads.Count == 0) return TchOverlay.Empty;

        var layerNames = new Dictionary<ulong, string>();
        foreach (var layer in doc.Layers) layerNames[layer.Handle] = layer.Name;
        var blockNames = new Dictionary<ulong, string>();
        foreach (var br in doc.BlockRecords) blockNames[br.Handle] = br.Name;

        var walls = TchGeomService.DecodePayloads(payloads, layerNames, blockNames, out _);
        var dims = new List<TarchDecodedRecord>();
        var texts = new List<TchTextRecord>();
        var openings = new List<TchGeomRecord>();
        var columns = new List<TchGeomRecord>();
        var curtainWalls = new List<TchGeomRecord>();
        var spaces = new List<TchGeomRecord>();
        var ruptures = new List<TchGeomRecord>();
        var slabs = new List<TchGeomRecord>();
        var lineStairs = new List<TchGeomRecord>();
        var rectStairs = new List<TchGeomRecord>();
        var handrails = new List<TchGeomRecord>();
        var cableTrays = new List<TchGeomRecord>();
        var efittings = new List<TchGeomRecord>();
        var pipes = new List<TchGeomRecord>();
        var pipeFittings = new List<TchGeomRecord>();
        var pipeValves = new List<TchGeomRecord>();
        var flanges = new List<TchGeomRecord>();
        var doubleLinePipes = new List<TchGeomRecord>();
        var equipments = new List<TchGeomRecord>();
        var pathArrays = new List<TchGeomRecord>();
        var blockInserts = new List<TchGeomRecord>();
        var waterTanks = new List<TchGeomRecord>();
        var rects = new List<TchGeomRecord>();
        foreach (TchRawPayload p in payloads)
        {
            bool isOpening = string.Equals(p.DxfClassName, "TCH_OPENING", StringComparison.OrdinalIgnoreCase);
            bool isColumn = string.Equals(p.DxfClassName, "TCH_COLUMN", StringComparison.OrdinalIgnoreCase);
            bool isCurtainWall = string.Equals(p.DxfClassName, "TCH_CURTAIN_WALL", StringComparison.OrdinalIgnoreCase);
            bool isSpace = string.Equals(p.DxfClassName, "TCH_SPACE", StringComparison.OrdinalIgnoreCase);
            bool isRupture = string.Equals(p.DxfClassName, "TCH_RUPTURE", StringComparison.OrdinalIgnoreCase);
            bool isSlab = string.Equals(p.DxfClassName, "TCH_SLAB", StringComparison.OrdinalIgnoreCase);
            bool isLineStair = string.Equals(p.DxfClassName, "TCH_LINESTAIR", StringComparison.OrdinalIgnoreCase);
            bool isRectStair = string.Equals(p.DxfClassName, "TCH_RECTSTAIR", StringComparison.OrdinalIgnoreCase);
            bool isHandRail = string.Equals(p.DxfClassName, "TCH_HANDRAIL", StringComparison.OrdinalIgnoreCase);
            bool isCableTray = string.Equals(p.DxfClassName, "TCH_CABLETRY", StringComparison.OrdinalIgnoreCase);
            bool isEFitting = string.Equals(p.DxfClassName, "TCH_EFITTING", StringComparison.OrdinalIgnoreCase);
            bool isPipe = string.Equals(p.DxfClassName, "TCH_PIPE", StringComparison.OrdinalIgnoreCase);
            bool isPipeFitting = string.Equals(p.DxfClassName, "TCH_PIPEFITTING", StringComparison.OrdinalIgnoreCase);
            bool isPipeValve = string.Equals(p.DxfClassName, "TCH_PIPEVALVE", StringComparison.OrdinalIgnoreCase);
            bool isFlange = string.Equals(p.DxfClassName, "TCH_FLANGE", StringComparison.OrdinalIgnoreCase);
            bool isDoubleLinePipe = string.Equals(p.DxfClassName, "TCH_DOUBLELINEPIPE", StringComparison.OrdinalIgnoreCase);
            bool isEquipment = string.Equals(p.DxfClassName, "TCH_EQUIPMENT", StringComparison.OrdinalIgnoreCase);
            bool isPathArray = string.Equals(p.DxfClassName, "TCH_PATH_ARRAY", StringComparison.OrdinalIgnoreCase);
            bool isBlockInsert = string.Equals(p.DxfClassName, "TCH_BLOCK_INSERT", StringComparison.OrdinalIgnoreCase);
            bool isWaterTank = string.Equals(p.DxfClassName, "TCH_WATERTANK", StringComparison.OrdinalIgnoreCase);
            bool isRect = string.Equals(p.DxfClassName, "TCH_RECT", StringComparison.OrdinalIgnoreCase);
            bool isDim = string.Equals(p.DxfClassName, "TCH_DIMENSION2", StringComparison.OrdinalIgnoreCase);
            bool isText = string.Equals(p.DxfClassName, "TCH_TEXT", StringComparison.OrdinalIgnoreCase);
            bool isMLeader = string.Equals(p.DxfClassName, "TCH_MULTILEADER", StringComparison.OrdinalIgnoreCase);
            bool isDrawingName = string.Equals(p.DxfClassName, "TCH_DRAWINGNAME", StringComparison.OrdinalIgnoreCase);
            bool isElevation = string.Equals(p.DxfClassName, "TCH_ELEVATION", StringComparison.OrdinalIgnoreCase);
            bool isMText = string.Equals(p.DxfClassName, "TCH_MTEXT", StringComparison.OrdinalIgnoreCase);
            bool isArrow = string.Equals(p.DxfClassName, "TCH_ARROW", StringComparison.OrdinalIgnoreCase);
            bool isSection = string.Equals(p.DxfClassName, "TCH_SYMB_SECTION", StringComparison.OrdinalIgnoreCase);
            bool isRadiusDim = string.Equals(p.DxfClassName, "TCH_RADIUSDIM", StringComparison.OrdinalIgnoreCase);
            bool isDrawingIndex = string.Equals(p.DxfClassName, "TCH_DRAWINGINDEX", StringComparison.OrdinalIgnoreCase);
            bool isIndexPointer = string.Equals(p.DxfClassName, "TCH_INDEXPOINTER", StringComparison.OrdinalIgnoreCase);
            bool isAxisLabel = string.Equals(p.DxfClassName, "TCH_AXIS_LABEL", StringComparison.OrdinalIgnoreCase);
            bool isCoord = string.Equals(p.DxfClassName, "TCH_COORD", StringComparison.OrdinalIgnoreCase);
            bool isErrorMsg = string.Equals(p.DxfClassName, "TCH_ERRORMSG", StringComparison.OrdinalIgnoreCase);
            bool isNorthThumb = string.Equals(p.DxfClassName, "TCH_NORTHTHUMB", StringComparison.OrdinalIgnoreCase);
            if (!isOpening && !isColumn && !isCurtainWall && !isSpace && !isRupture && !isSlab && !isLineStair && !isRectStair && !isHandRail && !isCableTray && !isEFitting && !isPipe && !isPipeFitting && !isPipeValve && !isFlange && !isDoubleLinePipe && !isEquipment && !isPathArray && !isBlockInsert && !isWaterTank && !isRect && !isDim && !isText && !isMLeader && !isDrawingName && !isElevation && !isMText && !isArrow && !isSection && !isRadiusDim && !isDrawingIndex && !isIndexPointer && !isAxisLabel && !isCoord && !isErrorMsg && !isNorthThumb) continue;
            string? layer = p.LayerHandle is ulong lh && layerNames.TryGetValue(lh, out var name) ? name : null;
            string? space = TchSpaceOwnership.Label(p.EntityMode, p.OwnerBlockHandle, blockNames);
            if (isOpening)
            {
                TchOpeningGeom? og = TchOpeningDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (og is null) continue;
                openings.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_OPENING", layer, space,
                    new[] { new TchGeomPolyline(og.Outline, true) }));
                continue;
            }
            if (isColumn)
            {
                TchColumnGeom? cg = TchColumnDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (cg is null) continue;
                columns.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_COLUMN", layer, space,
                    new[] { new TchGeomPolyline(cg.Outline, cg.Closed) }));
                continue;
            }
            if (isCurtainWall)
            {
                TchCurtainWallGeom? cw = TchCurtainWallDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (cw is null) continue;
                curtainWalls.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_CURTAIN_WALL", layer, space,
                    new[] { new TchGeomPolyline(cw.Centerline, false) }));
                continue;
            }
            if (isRupture)
            {
                TchRuptureGeom? rg = TchRuptureDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (rg is null) continue;
                var polys = new List<TchGeomPolyline>(rg.Segments.Count);
                foreach (var seg in rg.Segments) polys.Add(new TchGeomPolyline(seg, false));
                ruptures.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_RUPTURE", layer, space, polys));
                continue;
            }
            if (isLineStair)
            {
                TchLineStairGeom? ls = TchLineStairDecoder.Decode(p.ClassBytes, p.TextBytes, config);
                if (ls is null) continue;
                var polys = new List<TchGeomPolyline>(ls.Segments.Count);
                foreach (var seg in ls.Segments) polys.Add(new TchGeomPolyline(seg, false));
                lineStairs.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_LINESTAIR", layer, space, polys));
                continue;
            }
            if (isRectStair)
            {
                TchRectStairGeom? rs = TchRectStairDecoder.Decode(p.ClassBytes, p.TextBytes, config);
                if (rs is null) continue;
                var polys = new List<TchGeomPolyline>(
                    rs.Segments.Count + rs.HandrailPolylines.Count + rs.HandrailSegments.Count
                    + rs.ArrowPolylines.Count + rs.EvaRadiusPolylines.Count + rs.EvaRadiusSegments.Count
                    + rs.OutRailPolylines.Count + rs.OutRailSegments.Count + 1);
                foreach (var seg in rs.Segments) polys.Add(new TchGeomPolyline(seg, false));
                foreach (var hp in rs.HandrailPolylines) polys.Add(new TchGeomPolyline(hp, false));
                foreach (var hs in rs.HandrailSegments) polys.Add(new TchGeomPolyline(hs, false));
                foreach (var ap in rs.ArrowPolylines) polys.Add(new TchGeomPolyline(ap, false));
                foreach (var ep in rs.EvaRadiusPolylines) polys.Add(new TchGeomPolyline(ep, false));
                foreach (var es in rs.EvaRadiusSegments) polys.Add(new TchGeomPolyline(es, false));
                foreach (var op in rs.OutRailPolylines) polys.Add(new TchGeomPolyline(op, false));
                foreach (var os in rs.OutRailSegments) polys.Add(new TchGeomPolyline(os, false));
                if (rs.SlabOutline.Count >= 2) polys.Add(new TchGeomPolyline(rs.SlabOutline, true));
                rectStairs.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_RECTSTAIR", layer, space, polys));
                continue;
            }
            if (isHandRail)
            {
                TchHandRailGeom? hr = TchHandRailDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (hr is null) continue;
                var polys = new List<TchGeomPolyline>(
                    hr.SidePolylines.Count + hr.SideSegments.Count);
                foreach (var sp in hr.SidePolylines) polys.Add(new TchGeomPolyline(sp, false));
                foreach (var ss in hr.SideSegments) polys.Add(new TchGeomPolyline(ss, false));
                handrails.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_HANDRAIL", layer, space, polys));
                continue;
            }
            if (isCableTray)
            {
                TchCableTrayGeom? ct = TchCableTrayDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (ct is null) continue;
                var polys = new List<TchGeomPolyline>(ct.Edges.Count);
                foreach (var e in ct.Edges) polys.Add(new TchGeomPolyline(e, false));
                cableTrays.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_CABLETRY", layer, space, polys));
                continue;
            }
            if (isEFitting)
            {
                TchEFittingGeom? ef = TchEFittingDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (ef is null) continue;
                var polys = new List<TchGeomPolyline>(ef.Edges.Count);
                foreach (var e in ef.Edges) polys.Add(new TchGeomPolyline(e, false));
                efittings.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_EFITTING", layer, space, polys));
                continue;
            }
            if (isPipe)
            {
                TchPipeGeom? pg = TchPipeDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (pg is null) continue;
                pipes.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_PIPE", layer, space,
                    new[] { new TchGeomPolyline(pg.Centerline, false) }));
                continue;
            }
            if (isPipeFitting)
            {
                TchPipeFittingGeom? pf = TchPipeFittingDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (pf is null) continue;
                pipeFittings.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_PIPEFITTING", layer, space,
                    new[] { new TchGeomPolyline(pf.LocationMarker, false) }));
                continue;
            }
            if (isPipeValve)
            {
                TchPipeValveGeom? pv = TchPipeValveDecoder.Decode(p.ClassBytes, p.TextBytes, p.HandleBytes);
                if (pv is null) continue;
                pipeValves.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_PIPEVALVE", layer, space,
                    new[] { new TchGeomPolyline(pv.LocationMarker, false) }));
                continue;
            }
            if (isFlange)
            {
                TchFlangeGeom? fg = TchFlangeDecoder.Decode(p.ClassBytes, p.TextBytes, p.HandleBytes);
                if (fg is null) continue;
                flanges.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_FLANGE", layer, space,
                    new[] { new TchGeomPolyline(fg.LocationMarker, false) }));
                continue;
            }
            if (isDoubleLinePipe)
            {
                TchDoubleLinePipeGeom? dp = TchDoubleLinePipeDecoder.Decode(p.ClassBytes, p.TextBytes, p.HandleBytes);
                if (dp is null) continue;
                doubleLinePipes.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_DOUBLELINEPIPE", layer, space,
                    new[]
                    {
                        new TchGeomPolyline(dp.Centerline, false),
                        new TchGeomPolyline(dp.SideLineA, false),
                        new TchGeomPolyline(dp.SideLineB, false),
                    }));
                continue;
            }
            if (isEquipment)
            {
                TchEquipmentGeom? eq = TchEquipmentDecoder.Decode(p.ClassBytes, p.TextBytes, p.HandleBytes);
                if (eq is null) continue;
                equipments.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_EQUIPMENT", layer, space,
                    new[] { new TchGeomPolyline(eq.InsertMarker, false) }));
                continue;
            }
            if (isPathArray)
            {
                TchPathArrayGeom? pa = TchPathArrayDecoder.Decode(p.ClassBytes, p.TextBytes, p.HandleBytes);
                if (pa is null) continue;
                pathArrays.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_PATH_ARRAY", layer, space,
                    new[] { new TchGeomPolyline(pa.PathPolyline, false) }));
                continue;
            }
            if (isBlockInsert)
            {
                TchBlockInsertGeom? bi = TchBlockInsertDecoder.Decode(p.ClassBytes, p.TextBytes, p.HandleBytes);
                if (bi is null) continue;
                blockInserts.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_BLOCK_INSERT", layer, space,
                    new[] { new TchGeomPolyline(bi.InsertMarker, false) }));
                continue;
            }
            if (isWaterTank)
            {
                TchWaterTankGeom? wt = TchWaterTankDecoder.Decode(p.ClassBytes, p.TextBytes, p.HandleBytes);
                if (wt is null) continue;
                var polys = new List<TchGeomPolyline> { new(wt.PlanOutline, true) };
                if (wt.HoleOutline.Count >= 2) polys.Add(new TchGeomPolyline(wt.HoleOutline, true));
                waterTanks.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_WATERTANK", layer, space, polys));
                continue;
            }
            if (isRect)
            {
                TchRectGeom? rc = TchRectDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (rc is null) continue;
                var polys = new List<TchGeomPolyline> { new(rc.Outline, true) };
                foreach (var diag in rc.Diagonals) polys.Add(new TchGeomPolyline(diag, false));
                rects.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_RECT", layer, space, polys));
                continue;
            }
            if (isSlab)
            {
                TchSlabGeom? sl = TchSlabDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (sl is null) continue;
                var polys = new List<TchGeomPolyline>(1 + sl.Holes.Count)
                {
                    new(sl.Outer.Outline, sl.Outer.Closed),
                };
                foreach (TchSlabPoly hole in sl.Holes) polys.Add(new TchGeomPolyline(hole.Outline, hole.Closed));
                slabs.Add(new TchGeomRecord(p.Handle.ToString("X"), "TCH_SLAB", layer, space, polys));
                continue;
            }
            if (isSpace)
            {
                TchSpaceGeom? sg = TchSpaceDecoder.Decode(p.ClassBytes, p.TextBytes, config, p.HandleBytes);
                if (sg is null) continue;
                var polys = new List<TchGeomPolyline> { new(sg.Outer.Outline, sg.Outer.Closed) };
                foreach (TchSpacePoly hole in sg.Holes) polys.Add(new TchGeomPolyline(hole.Outline, hole.Closed));
                string h = p.Handle.ToString("X");
                string? hatchLayer = sg.HatchLayerHandle is ulong hh && layerNames.TryGetValue(hh, out string? hln)
                    ? hln : layer;
                string? areaLayer = sg.AreaLayerHandle is ulong ah && layerNames.TryGetValue(ah, out string? aln)
                    ? aln : layer;
                spaces.Add(new TchGeomRecord(h, "TCH_SPACE", layer, space, polys)
                {
                    Hatch = sg.HasHatch,
                    HatchFill = sg.HasHatch && string.Equals(sg.HatchStyle, "SOLID", StringComparison.OrdinalIgnoreCase),
                    HatchScale = sg.HatchScale,
                    HatchAngleRad = sg.HatchAngle,
                    HatchTrueColor = sg.HatchTrueColor,
                    HatchLayer = hatchLayer,
                });
                for (int i = 0; i < sg.Texts.Count; i++)
                {
                    TchSpaceText t = sg.Texts[i];
                    string? textLayer = t.Kind == TchSpaceTextKind.Area ? areaLayer : layer;
                    texts.Add(new TchTextRecord(h + "#T" + (i + 1), "TCH_SPACE_TEXT", textLayer, space,
                        t.Text, t.X, t.Y, t.Height, t.RotationRad));
                }
                continue;
            }
            if (isDim)
            {
                TarchDecodedRecord rec = TarchDecodeService.DecodeOne(p, p.Handle.ToString("X"), layer, space);
                if (rec.DimensionRun is { Measurements.Count: > 0 }) dims.Add(rec);
                continue;
            }
            if (isSection)
            {
                TchSectionGeom? sec = TchSectionDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (sec is null) continue;
                string h = p.Handle.ToString("X");
                texts.Add(new TchTextRecord(h, "TCH_SYMB_SECTION", layer, space,
                    sec.Text, sec.X1, sec.Y1, sec.Height, sec.RotationRad));
                texts.Add(new TchTextRecord(h + "#2", "TCH_SYMB_SECTION", layer, space,
                    sec.Text, sec.X2, sec.Y2, sec.Height, sec.RotationRad));
                continue;
            }
            if (isArrow)
            {
                TchArrowGeom? arrow = TchArrowDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (arrow is null) continue;
                string h = p.Handle.ToString("X");
                TchArrowTextGeom a1 = arrow.Text1;
                texts.Add(new TchTextRecord(h, "TCH_ARROW", layer, space,
                    a1.Text, a1.X, a1.Y, a1.Height, a1.RotationRad));
                if (arrow.Text2 is TchArrowTextGeom a2)
                {
                    texts.Add(new TchTextRecord(h + "#2", "TCH_ARROW", layer, space,
                        a2.Text, a2.X, a2.Y, a2.Height, a2.RotationRad));
                }
                continue;
            }
            if (isDrawingIndex)
            {
                TchDrawingIndexGeom? di = TchDrawingIndexDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (di is null) continue;
                string h = p.Handle.ToString("X");
                foreach (TchDrawingIndexText t in di.Texts)
                {
                    string handle = t.Role switch
                    {
                        TchDrawingIndexDecoder.RoleIndex => h,
                        TchDrawingIndexDecoder.RoleDrawing => h + "#2",
                        _ => h + "#3",
                    };
                    texts.Add(new TchTextRecord(handle, "TCH_DRAWINGINDEX", layer, space,
                        t.Text, t.X, t.Y, t.Height, t.RotationRad));
                }
                continue;
            }
            if (isIndexPointer)
            {
                TchIndexPointerGeom? ip = TchIndexPointerDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (ip is null) continue;
                string h = p.Handle.ToString("X");
                for (int i = 0; i < ip.Texts.Count; i++)
                {
                    TchIndexPointerText t = ip.Texts[i];
                    string handle = i == 0 ? h : h + "#" + (i + 1);
                    texts.Add(new TchTextRecord(handle, "TCH_INDEXPOINTER", layer, space,
                        t.Text, t.X, t.Y, t.Height, t.RotationRad));
                }
                continue;
            }
            if (isAxisLabel)
            {
                TchAxisLabelGeom? ax = TchAxisLabelDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (ax is null) continue;
                string h = p.Handle.ToString("X");
                for (int i = 0; i < ax.Texts.Count; i++)
                {
                    TchAxisLabelText t = ax.Texts[i];
                    string handle = i == 0 ? h : h + "#" + (i + 1);
                    texts.Add(new TchTextRecord(handle, "TCH_AXIS_LABEL", layer, space,
                        t.Text, t.X, t.Y, t.Height, t.RotationRad));
                }
                continue;
            }
            if (isCoord)
            {
                TchCoordGeom? cg = TchCoordDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (cg is null) continue;
                string h = p.Handle.ToString("X");
                texts.Add(new TchTextRecord(h, "TCH_COORD", layer, space,
                    cg.Text1, cg.Texts[0].X, cg.Texts[0].Y, cg.Texts[0].Height, cg.Texts[0].RotationRad));
                texts.Add(new TchTextRecord(h + "#2", "TCH_COORD", layer, space,
                    cg.Text2, cg.Texts[1].X, cg.Texts[1].Y, cg.Texts[1].Height, cg.Texts[1].RotationRad));
                continue;
            }
            if (isErrorMsg)
            {
                TchPromptMarkGeom? pm = TchPromptMarkDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (pm is null) continue;
                texts.Add(new TchTextRecord(p.Handle.ToString("X"), "TCH_ERRORMSG", layer, space,
                    pm.Text, pm.X, pm.Y, pm.Height, pm.RotationRad));
                continue;
            }
            if (isNorthThumb)
            {
                TchNorthThumbGeom? nt = TchNorthThumbDecoder.Decode(p.ClassBytes, p.TextBytes);
                if (nt is null) continue;
                texts.Add(new TchTextRecord(p.Handle.ToString("X"), "TCH_NORTHTHUMB", layer, space,
                    nt.Text, nt.X, nt.Y, nt.PaperHeight * nt.ScaleFactor, nt.RotationRad));
                continue;
            }
            TchTextGeom? geom = isText
                ? TchTextDecoder.Decode(p.ClassBytes, p.TextBytes)
                : isMText
                    ? TchMTextDecoder.Decode(p.ClassBytes, p.TextBytes)
                    : isMLeader
                        ? TchMultiLeaderDecoder.Decode(p.ClassBytes, p.TextBytes)
                        : isDrawingName
                            ? TchDrawingNameDecoder.Decode(p.ClassBytes, p.TextBytes)
                            : isRadiusDim
                                ? TchRadiusDimDecoder.Decode(p.ClassBytes, p.TextBytes)
                                : TchElevationDecoder.Decode(p.ClassBytes, p.TextBytes);
            if (geom is null) continue;
            string dxfClass = isText ? "TCH_TEXT"
                : isMText ? "TCH_MTEXT"
                : isMLeader ? "TCH_MULTILEADER"
                : isDrawingName ? "TCH_DRAWINGNAME"
                : isRadiusDim ? "TCH_RADIUSDIM"
                : "TCH_ELEVATION";
            texts.Add(new TchTextRecord(
                p.Handle.ToString("X"), dxfClass, layer, space,
                geom.Text, geom.X, geom.Y, geom.Height, geom.RotationRad));
        }
        return new TchOverlay(walls, dims)
        {
            Texts = texts, Openings = openings, Columns = columns,
            CurtainWalls = curtainWalls, Spaces = spaces,
            Ruptures = ruptures, Slabs = slabs, LineStairs = lineStairs, RectStairs = rectStairs,
            Handrails = handrails, CableTrays = cableTrays, EFittings = efittings,
            Pipes = pipes, PipeFittings = pipeFittings,
            PipeValves = pipeValves, Flanges = flanges, DoubleLinePipes = doubleLinePipes,
            Equipments = equipments, PathArrays = pathArrays, BlockInserts = blockInserts,
            WaterTanks = waterTanks, Rects = rects,
            // TDbConfig 缺失/解码失败 → 房间文本走默认口径（displayFlag=1、precision=2），
            // 形态与有 config 时不同；显式披露而不是静默。
            ConfigMissing = config is null,
        };
    }
}
