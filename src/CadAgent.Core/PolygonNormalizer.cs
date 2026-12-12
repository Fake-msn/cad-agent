using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace CadAgent.Core;

/// <summary>
/// 房间多边形归一与哈希（切片#2 spec §7）：量化 1e-6 → 去连续重复点 → 起点取字典序最小顶点
/// → 方向统一到正有向面积一侧（逆时针，见下方注释）。目的：同一房间的顶点循环移位/反向遍历
/// 必须得到同一个 PolygonHash，否则确认状态会在重扫后被误判为 stale。
/// </summary>
public static class PolygonNormalizer
{
    public const double Quantum = 1e-6;

    /// <summary>归一为 [x1,y1,x2,y2,…]（首尾不重复）。少于 3 个有效顶点或非有限 → ArgumentException。</summary>
    public static IReadOnlyList<double> Normalize(IReadOnlyList<double> poly)
    {
        if (poly is null) throw new ArgumentNullException(nameof(poly));
        if (poly.Count < 6 || poly.Count % 2 != 0)
            throw new ArgumentException($"多边形顶点数非法: {poly.Count}（须 ≥3 点且为偶数个分量）", nameof(poly));

        var pts = new List<(long X, long Y)>(poly.Count / 2);
        for (int i = 0; i < poly.Count; i += 2)
        {
            double x = poly[i], y = poly[i + 1];
            if (!double.IsFinite(x) || !double.IsFinite(y))
                throw new ArgumentException($"多边形含非有限分量: ({x}, {y})", nameof(poly));
            long qx = (long)Math.Round(x / Quantum, MidpointRounding.AwayFromZero);
            long qy = (long)Math.Round(y / Quantum, MidpointRounding.AwayFromZero);
            if (pts.Count > 0 && pts[^1] == (qx, qy)) continue;   // 连续重复点
            pts.Add((qx, qy));
        }
        if (pts.Count > 1 && pts[0] == pts[^1]) pts.RemoveAt(pts.Count - 1);  // 显式闭合点
        if (pts.Count < 3)
            throw new ArgumentException($"量化后有效顶点不足 3 个（{pts.Count}）——退化多边形", nameof(poly));

        // 有向面积（正值=逆时针）：统一到“正面积”一侧（逆时针），使反向遍历归一到同一序列。
        // 说明（切片#2 T1 落刀口径）：计划稿正文写作“逆时针→翻回顺时针”（area2 > 0 时反转），
        // 但同一计划的钉子断言 Normalize(样本)[2] == 1000 只在样本保持原序（正面积/逆时针）时成立
        // ——样本 (0,0),(1000,0),(1000,1000),(0,1000) 本身即逆时针，按 area2 > 0 反转后 [2] 为 0。
        // 可复现性（同图同值）才是本类的硬要求，方向本身不承载语义；T4 面过滤（area2 > 0 跳过）
        // 发生在归一之前，不依赖本选择。故此处保留“正面积一侧”，测试逐字不改。
        double area2 = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            var p = pts[i]; var q = pts[(i + 1) % pts.Count];
            area2 += (double)p.X * q.Y - (double)q.X * p.Y;
        }
        if (area2 < 0) pts.Reverse();

        int start = 0;
        for (int i = 1; i < pts.Count; i++)
            if (pts[i].X < pts[start].X || (pts[i].X == pts[start].X && pts[i].Y < pts[start].Y)) start = i;
        if (start != 0) pts = Enumerable.Range(0, pts.Count).Select(k => pts[(start + k) % pts.Count]).ToList();

        var outList = new List<double>(pts.Count * 2);
        foreach (var p in pts) { outList.Add(p.X * Quantum); outList.Add(p.Y * Quantum); }
        return outList;
    }

    /// <summary>归一后按量化整数（InvariantCulture）串接取 SHA-256 十六进制小写；退化/非有限 → ArgumentException。</summary>
    public static string Hash(IReadOnlyList<double> poly)
    {
        var n = Normalize(poly);
        var sb = new StringBuilder(n.Count * 24);
        for (int i = 0; i < n.Count; i += 2)
        {
            sb.Append(((long)Math.Round(n[i] / Quantum, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture))
              .Append(',')
              .Append(((long)Math.Round(n[i + 1] / Quantum, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture))
              .Append(';');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }
}
