using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>
/// 切片#1：净距校核（纯函数）。gap = 距离 − 灯具半边长 halfSize；gap &lt; 规则 MinDistanceMm 即违规。
/// 点↔障碍/墙：点到 ObstacleItem.Bbox（6 分量 [minX,minY,minZ,maxX,maxY,maxZ]）的最近距离；
/// 点↔邻灯：中心距 − 2×halfSize（Class==Lighting 的规则）。同一目标多规则被违反时：
/// 存在 Force=Mandatory 的被违反规则 → 必选其中最严者（Ruling R25，防最严 Recommended
/// 掩盖 Mandatory）；否则才选整体最严（MinDistanceMm 最大）。
/// GeometryAvailable=false 的障碍不参与测量（存在但不可测，由调用方记入 UnmeasurableObstacles 披露，
/// 不得当作无障碍）。规则匹配：rule.Class==目标类别 且 (rule.Kind=="*" 或 OrdinalIgnoreCase 相等)。
/// </summary>
public static class ClearanceChecker
{
    public static IReadOnlyList<ClearanceViolation> Check(
        LuminairePoint point, double halfSize,
        IReadOnlyList<ObstacleItem> obstacles, IReadOnlyList<LuminairePoint> others,
        IReadOnlyList<ClearanceRule> rules)
    {
        var result = new List<ClearanceViolation>();
        foreach (var o in obstacles)
        {
            if (!o.GeometryAvailable || o.Bbox is null || o.Bbox.Length < 6) continue;
            double gap = DistanceToBbox(point.X, point.Y, o.Bbox) - halfSize;
            if (gap < 0) gap = 0;
            AppendStrictest(result, rules, o.Class, o.Kind, point.X, point.Y,
                NearestPointX(point.X, o.Bbox), NearestPointY(point.Y, o.Bbox), gap);
        }
        foreach (var other in others)
        {
            double gap = Math.Sqrt(Sq(other.X - point.X) + Sq(other.Y - point.Y)) - 2 * halfSize;
            if (gap < 0) gap = 0;
            AppendStrictest(result, rules, SemanticClass.Lighting, "*", point.X, point.Y, other.X, other.Y, gap);
        }
        return result;
    }

    private static void AppendStrictest(List<ClearanceViolation> into, IReadOnlyList<ClearanceRule> rules,
        SemanticClass cls, string kind, double x1, double y1, double x2, double y2, double gap)
    {
        ClearanceRule? strictest = null;
        foreach (var r in rules)
        {
            if (r.Class != cls) continue;
            if (!string.Equals(r.Kind, "*", StringComparison.Ordinal) &&
                !string.Equals(r.Kind, kind, StringComparison.OrdinalIgnoreCase)) continue;
            if (gap >= r.MinDistanceMm) continue;
            // Ruling R25：被违反的 Mandatory 规则优先于任何非 Mandatory；同 mandatory 性
            // （同为 Mandatory 或同为非 Mandatory）时才比 MinDistanceMm 取更严者。
            if (strictest is null) { strictest = r; continue; }
            bool rMandatory = r.Force == RuleForce.Mandatory;
            bool sMandatory = strictest.Force == RuleForce.Mandatory;
            if ((rMandatory && !sMandatory) ||
                (rMandatory == sMandatory && r.MinDistanceMm > strictest.MinDistanceMm))
                strictest = r;
        }
        if (strictest is null) return;
        into.Add(new ClearanceViolation(strictest.Id ?? strictest.Class.ToString(), x1, y1, x2, y2,
            gap, strictest.MinDistanceMm, cls));
    }

    private static double DistanceToBbox(double x, double y, double[] b)
    {
        double dx = Math.Max(Math.Max(b[0] - x, 0), x - b[3]);
        double dy = Math.Max(Math.Max(b[1] - y, 0), y - b[4]);
        return Math.Sqrt(dx * dx + dy * dy);
    }

    private static double NearestPointX(double x, double[] b) => Math.Clamp(x, b[0], b[3]);
    private static double NearestPointY(double y, double[] b) => Math.Clamp(y, b[1], b[4]);
    private static double Sq(double v) => v * v;
}
