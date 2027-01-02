using ACadSharp;
using ACadSharp.Tables;
using CadAgent.Core.Cad.DimAudit;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.DimAudit;
using CadAgent.Data.Tarch;

namespace CadAgent.View.Rendering;

/// <summary>
/// 解析支持矩阵点亮（渲染侧）：已解 TCH 几何 → 只读 RenderItem（R-4）。
/// TCH_WALL 折线 + TCH_OPENING 平面轮廓折线 + TCH_COLUMN 截面轮廓折线 + TCH_CURTAIN_WALL 中心线折线 + TCH_SPACE 房间边界折线
/// + TCH_RECTSTAIR / TCH_HANDRAIL / TCH_CABLETRY / TCH_EFITTING / TCH_PIPE / TCH_PIPEFITTING / TCH_PIPEVALVE / TCH_FLANGE / TCH_DOUBLELINEPIPE / TCH_EQUIPMENT / TCH_PATH_ARRAY / TCH_BLOCK_INSERT / TCH_WATERTANK / TCH_RECT 几何折线（均仅模型空间；
/// TCH_PIPEFITTING / TCH_PIPEVALVE / TCH_FLANGE / TCH_EQUIPMENT / TCH_BLOCK_INSERT 为 1 点锚点类：模型空间记录渲染为「定位标记（×）」——2 条 Line 斜线，半幅 <see cref="TchRenderItems.AnchorMarkerHalfSize"/> 模型单位；
/// 披露：定位标记**非真实符号几何**（块引用/焊缝等未重建），仅示意锚点位置，且半幅为模型单位常量，不同单位/缩放图纸视觉大小不同）+ TCH_DIMENSION2 量测段线/标注文本（经 DimGeomAdapter.AdaptTarch，
/// dim-audit 同口径；块内/纸面由 AdaptTarch 排除）+ TCH_TEXT / TCH_MTEXT / TCH_MULTILEADER / TCH_DRAWINGNAME / TCH_ELEVATION / TCH_ARROW / TCH_SYMB_SECTION / TCH_RADIUSDIM / TCH_DRAWINGINDEX / TCH_INDEXPOINTER / TCH_AXIS_LABEL / TCH_COORD / TCH_ERRORMSG / TCH_NORTHTHUMB 文本标注
/// （仅模型空间、非空文本；MULTILEADER 两行以 \n 保留）。
/// 句柄命名空间 tch:{handle}:{i} / tch:{handle}:{i}:t / tch:{handle}:t；全部 Locked=true。
/// </summary>
public static class TchRenderItems
{
    public const string HandlePrefix = "tch:";

    /// <summary>
    /// 1 点锚点类定位标记（×）半幅，模型单位（非纸面 mm；无 ScaleContext 依据）。
    /// 披露：定位标记非真实符号几何；不同单位/缩放图纸视觉大小不同（G1-2 仅定位标记，符号化见 G6-3）。
    /// </summary>
    public const double AnchorMarkerHalfSize = 100.0;

    /// <summary>TCH_DIMENSION2 标注纸面字高 mm（同 TarchAssembler.Dim2LabelPaperHeightMm）。</summary>
    private const double DimLabelPaperHeightMm = 3.0;

    public static IReadOnlyList<RenderItem> Build(DrawingSession session) =>
        Build(session.TchOverlay, session.Doc);

    public static IReadOnlyList<RenderItem> Build(TchOverlay overlay, CadDocument doc)
    {
        if (overlay.IsEmpty) return Array.Empty<RenderItem>();
        var items = new List<RenderItem>();

        AddGeometry(items, doc, overlay.Walls);
        AddGeometry(items, doc, overlay.Openings);
        AddGeometry(items, doc, overlay.Columns);
        AddGeometry(items, doc, overlay.CurtainWalls);
        AddGeometry(items, doc, overlay.Spaces);
        AddGeometry(items, doc, overlay.Ruptures);
        AddGeometry(items, doc, overlay.Slabs);
        AddGeometry(items, doc, overlay.LineStairs);
        AddGeometry(items, doc, overlay.RectStairs);
        AddGeometry(items, doc, overlay.Handrails);
        AddGeometry(items, doc, overlay.CableTrays);
        AddGeometry(items, doc, overlay.EFittings);
        AddGeometry(items, doc, overlay.Pipes);
        AddAnchorMarkers(items, doc, overlay.PipeFittings);
        AddAnchorMarkers(items, doc, overlay.PipeValves);
        AddAnchorMarkers(items, doc, overlay.Flanges);
        AddGeometry(items, doc, overlay.DoubleLinePipes);
        AddAnchorMarkers(items, doc, overlay.Equipments);
        AddGeometry(items, doc, overlay.PathArrays);
        AddAnchorMarkers(items, doc, overlay.BlockInserts);
        AddGeometry(items, doc, overlay.WaterTanks);
        AddGeometry(items, doc, overlay.Rects);

        var scaleByHandle = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (TarchDecodedRecord rec in overlay.DimRecords)
        {
            if (rec.DimensionRun?.ObjectScale is double s && double.IsFinite(s) && s > 0)
                scaleByHandle[rec.Handle] = s;
        }

        var (dims, _) = DimGeomAdapter.AdaptTarch(overlay.DimRecords);
        int j = 0;
        foreach (DimGeomRecord d in dims)
        {
            uint color = LayerColor(doc, d.Layer);
            int segIndex = j++;
            items.Add(new RenderItem(
                RenderKind.Line,
                new[] { (d.DefPoint1.X, d.DefPoint1.Y), (d.DefPoint2.X, d.DefPoint2.Y) },
                d.Layer, color, null, 0, 0,
                $"{HandlePrefix}{d.Handle}:{segIndex}", Locked: true));

            if (d.Shown.Length > 0 && scaleByHandle.TryGetValue(d.Handle, out double scale))
            {
                double height = DimLabelPaperHeightMm * scale;
                if (double.IsFinite(height) && height > 0)
                {
                    double rotDeg = Math.Atan2(d.AxisU.Y, d.AxisU.X) * 180.0 / Math.PI;
                    items.Add(new RenderItem(
                        RenderKind.Text,
                        new[] { (d.TextXy.X, d.TextXy.Y) },
                        d.Layer, color, d.Shown, height, rotDeg,
                        $"{HandlePrefix}{d.Handle}:{segIndex}:t", Locked: true));
                }
            }
        }

        foreach (TchTextRecord text in overlay.Texts)
        {
            if (text.Space is not null) continue;
            if (string.IsNullOrEmpty(text.Text)) continue;
            if (!double.IsFinite(text.X) || !double.IsFinite(text.Y)) continue;
            if (!double.IsFinite(text.Height) || text.Height <= 0) continue;
            if (!double.IsFinite(text.RotationRad)) continue;
            string layer = text.Layer ?? "0";
            uint color = LayerColor(doc, layer);
            double rotDeg = text.RotationRad * 180.0 / Math.PI;
            items.Add(new RenderItem(
                RenderKind.Text,
                new[] { (text.X, text.Y) },
                layer, color, text.Text, text.Height, rotDeg,
                $"{HandlePrefix}{text.Handle}:t", Locked: true));
        }
        return items;
    }

    /// <summary>
    /// 1 点锚点类渲染：判定写死为「恰 1 条折线且该折线恰 1 点」的模型空间记录 →
    /// 追加 × 定位标记（2 条 RenderKind.Line 斜线：[(x-h,y-h),(x+h,y+h)] 与 [(x-h,y+h),(x+h,y-h)]，
    /// 半幅 h = <see cref="AnchorMarkerHalfSize"/> 模型单位；句柄 tch:{handle}:0 / :1）。
    /// 其余记录（多点、多折线、Hatch 等）整条走 <see cref="AddRecordGeometry"/>（含 Hatch 分支，不绕过）；
    /// 块内/纸面（Space != null）跳过。披露：定位标记非真实符号几何。
    /// 顺序说明：标记判定先于 Hatch 分支是有意为之（与 G1-2 字面口径一致）——「仅 1 条 1 点折线且 Hatch=true」
    /// 的记录构造上不可达（Hatch 记录点数 ≥3），故不会绕过 Hatch。
    /// </summary>
    private static void AddAnchorMarkers(List<RenderItem> items, CadDocument doc, IReadOnlyList<TchGeomRecord> records)
    {
        foreach (TchGeomRecord rec in records)
        {
            if (rec.Space is not null) continue;
            if (rec.Polylines.Count == 1 && rec.Polylines[0].Points.Count == 1)
            {
                const double h = AnchorMarkerHalfSize;
                (double X, double Y) p = rec.Polylines[0].Points[0];
                string layer = rec.Layer ?? "0";
                uint color = LayerColor(doc, layer);
                items.Add(new RenderItem(
                    RenderKind.Line,
                    new[] { (p.X - h, p.Y - h), (p.X + h, p.Y + h) },
                    layer, color, null, 0, 0,
                    $"{HandlePrefix}{rec.Handle}:0", Locked: true));
                items.Add(new RenderItem(
                    RenderKind.Line,
                    new[] { (p.X - h, p.Y + h), (p.X + h, p.Y - h) },
                    layer, color, null, 0, 0,
                    $"{HandlePrefix}{rec.Handle}:1", Locked: true));
                continue;
            }
            AddRecordGeometry(items, doc, rec);
        }
    }

    private static void AddGeometry(List<RenderItem> items, CadDocument doc, IReadOnlyList<TchGeomRecord> records)
    {
        foreach (TchGeomRecord rec in records) AddRecordGeometry(items, doc, rec);
    }

    private static void AddRecordGeometry(List<RenderItem> items, CadDocument doc, TchGeomRecord rec)
    {
        if (rec.Space is not null) return;
        string layer = rec.Layer ?? "0";
        uint color = LayerColor(doc, layer);
        if (rec.Hatch)
        {
            // 填充渲染口径（显式披露，本切片不做）：只用 HatchLayer + 该图层色。
            // TchGeomRecord 的 HatchScale / HatchAngleRad / HatchTrueColor 是**披露字段**——
            // 已解码并随侧车持久化，但本切片不消费（比例/角度无对应渲染语义；真彩优先级
            // 未定，见后续 ticket）。该决策由 TchRenderItemsTests.Build_SpaceHatch*_ColorIsLayerColorNotTrueColor 钉住。
            string hatchLayer = rec.HatchLayer ?? layer;
            uint hatchColor = LayerColor(doc, hatchLayer);
            var pts = new List<(double X, double Y)>();
            foreach (TchGeomPolyline poly in rec.Polylines)
            {
                if (poly.Points.Count < 3) continue;
                if (pts.Count > 0) pts.Add((double.NaN, double.NaN));
                foreach (var p in poly.Points) pts.Add((p.X, p.Y));
            }
            if (pts.Count >= 3)
            {
                items.Add(new RenderItem(
                    RenderKind.Hatch, pts, hatchLayer, hatchColor, null, 0, 0,
                    $"{HandlePrefix}{rec.Handle}:0", Fill: rec.HatchFill, Locked: true));
                return;
            }
        }
        int i = 0;
        foreach (TchGeomPolyline poly in rec.Polylines)
        {
            if (poly.Points.Count < 2) { i++; continue; }
            items.Add(new RenderItem(
                RenderKind.Polyline,
                poly.Points.Select(p => (p.X, p.Y)).ToList(),
                layer, color, null, 0, 0,
                $"{HandlePrefix}{rec.Handle}:{i++}", Closed: poly.Closed, Locked: true));
        }
    }

    private static uint LayerColor(CadDocument doc, string layerName)
    {
        Layer? layer = null;
        foreach (Layer l in doc.Layers)
        {
            if (string.Equals(l.Name, layerName, StringComparison.OrdinalIgnoreCase)) { layer = l; break; }
        }
        return RenderModelBuilder.LayerColorRgb(layer);
    }
}
