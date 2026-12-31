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
/// TCH_PIPEFITTING / TCH_PIPEVALVE / TCH_FLANGE / TCH_EQUIPMENT / TCH_BLOCK_INSERT 仅为 1 点定位标记，按 &lt;2 点规则不产出折线图元）+ TCH_DIMENSION2 量测段线/标注文本（经 DimGeomAdapter.AdaptTarch，
/// dim-audit 同口径；块内/纸面由 AdaptTarch 排除）+ TCH_TEXT / TCH_MTEXT / TCH_MULTILEADER / TCH_DRAWINGNAME / TCH_ELEVATION / TCH_ARROW / TCH_SYMB_SECTION / TCH_RADIUSDIM / TCH_DRAWINGINDEX / TCH_INDEXPOINTER / TCH_AXIS_LABEL / TCH_COORD / TCH_ERRORMSG / TCH_NORTHTHUMB 文本标注
/// （仅模型空间、非空文本；MULTILEADER 两行以 \n 保留）。
/// 句柄命名空间 tch:{handle}:{i} / tch:{handle}:{i}:t / tch:{handle}:t；全部 Locked=true。
/// </summary>
public static class TchRenderItems
{
    public const string HandlePrefix = "tch:";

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
        AddGeometry(items, doc, overlay.PipeFittings);
        AddGeometry(items, doc, overlay.PipeValves);
        AddGeometry(items, doc, overlay.Flanges);
        AddGeometry(items, doc, overlay.DoubleLinePipes);
        AddGeometry(items, doc, overlay.Equipments);
        AddGeometry(items, doc, overlay.PathArrays);
        AddGeometry(items, doc, overlay.BlockInserts);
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

    private static void AddGeometry(List<RenderItem> items, CadDocument doc, IReadOnlyList<TchGeomRecord> records)
    {
        foreach (TchGeomRecord rec in records)
        {
            if (rec.Space is not null) continue;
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
                    continue;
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
