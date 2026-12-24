// 移植自 maiyulao-cad v11.7.0（MIT）
// rust/cadpeek_rs/src/text_decode.rs（DrawingScaleContext::from_span_and_texts / insunits_scale_to_mm）
// rust/crates/cad-plugin-api/src/rule_pack.rs（insertion_unit 表 ×1000 → 毫米系数） @ e0c34b0
// R-11：ScaleContext 构建（图幅跨度/文字高/$INSUNITS → 毫米系数）。
using ACadSharp.Entities;
using CadAgent.Core.Cad;
using CadAgent.Core.Cad.Scene;

namespace CadAgent.Data.DimAudit;

/// <summary>
/// 从场景切片与炸开件文档构建尺度上下文 <see cref="ScaleContext"/>（R-11）：
/// span = 全部场景实体 bbox 并集宽/高（空场景回退 100×100）；
/// textHeights 取模型空间 TextEntity/MText 的字高（有限且 |h|&gt;1e-6，最多 2048 个）；
/// insunits 取自文档头 $INSUNITS 并按上游 insertion_unit 表换算毫米。
/// </summary>
public static class ScaleContextBuilder
{
    private const int MaxTextHeights = 2048;
    private const double EmptySceneSpan = 100.0;
    private const double MinTextHeightAbs = 1e-6;

    public static ScaleContext Build(DrawingSession exploded, NormalizedScene scene)
    {
        ArgumentNullException.ThrowIfNull(exploded);
        ArgumentNullException.ThrowIfNull(scene);

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
        double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        foreach (SceneEntity e in scene.Entities)
        {
            Aabb b = e.Bbox;
            if (!double.IsFinite(b.MinX) || !double.IsFinite(b.MinY)
                || !double.IsFinite(b.MaxX) || !double.IsFinite(b.MaxY))
                continue;
            minX = Math.Min(minX, b.MinX);
            minY = Math.Min(minY, b.MinY);
            maxX = Math.Max(maxX, b.MaxX);
            maxY = Math.Max(maxY, b.MaxY);
        }

        double spanW, spanH;
        if (minX <= maxX && minY <= maxY)
        {
            spanW = maxX - minX;
            spanH = maxY - minY;
        }
        else
        {
            spanW = EmptySceneSpan;
            spanH = EmptySceneSpan;
        }

        var textHeights = new List<double>();
        foreach (Entity ent in exploded.Doc.Entities)
        {
            double h;
            if (ent is TextEntity text) h = text.Height;
            else if (ent is MText mtext) h = mtext.Height;
            else continue;
            if (!double.IsFinite(h) || Math.Abs(h) <= MinTextHeightAbs) continue;
            textHeights.Add(h);
            if (textHeights.Count >= MaxTextHeights) break;
        }

        short insunitsCode = (short)exploded.Doc.Header.InsUnits;
        double? insunitsToMm = InsunitsToMm(insunitsCode);
        return new ScaleContext(spanW, spanH, textHeights, insunitsCode, insunitsToMm);
    }

    /// <summary>$INSUNITS 码 → 每绘图单位毫米数（上游 insertion_unit 表 ×1000；0/未知 → null）。</summary>
    public static double? InsunitsToMm(short code) => code switch
    {
        1 => 25.4,
        2 => 304.8,
        3 => 1609344.0,
        4 => 1.0,
        5 => 10.0,
        6 => 1000.0,
        7 => 1e6,
        8 => 2.54e-5,
        9 => 2.54e-2,
        10 => 914.4,
        11 => 1e-7,
        12 => 1e-6,
        13 => 1e-3,
        14 => 100.0,
        15 => 10000.0,
        16 => 100000.0,
        17 => 1e12,
        18 => 1.495978707e14,
        19 => 9.4607304725808e18,
        20 => 3.085677581491367e19,
        21 => 304.8006096012192,
        22 => 25.400050800101603,
        23 => 914.4018288036576,
        24 => 1609347.2186944373,
        _ => null,
    };
}
