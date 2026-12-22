using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace CadAgent.Core;

/// <summary>
/// 房间多边形归一与哈希（切片#2 spec §7）：量化（步长 ScaleContext 派生，毫米域恒 1e-6）→
/// 去连续重复点 → 起点取字典序最小顶点 → 方向统一顺时针（spec §7 原文口径）。
/// 目的：同一房间的顶点循环移位/反向遍历必须得到同一个 PolygonHash，否则确认状态会在
/// 重扫后被误判为 stale。
/// </summary>
public static class PolygonNormalizer
{
    /// <summary>量化步长地板：DXF 写回量化噪声下限（2026-12-04 零长段事故实测 1e-9 不够、1e-6 可用）。</summary>
    public const double QuantumFloor = 1e-6;

    /// <summary>
    /// 量化步长（ScaleContext 派生）：max(噪声地板, 坐标量级×1e-12) 后向下吸附十进制档位。
    /// 量级 ≤1e6（毫米图纸全部常用坐标域）恒为 1e-6——既有 PolygonHash 零迁移；
    /// GIS/微米极端量级下随坐标圆整噪声放大，且档位吸附保证网格不随量级微抖漂移
    /// （同一多边形先归一化再哈希与直接哈希必须同值）。
    /// </summary>
    public static double QuantumFor(IReadOnlyList<double> poly)
    {
        double mag = 0;
        foreach (double v in poly)
            if (double.IsFinite(v)) mag = Math.Max(mag, Math.Abs(v));
        double scaled = Math.Max(QuantumFloor, mag * 1e-12);
        double decade = Math.Pow(10, Math.Floor(Math.Log10(scaled) + 1e-9));
        return Math.Max(QuantumFloor, decade);
    }

    /// <summary>归一为 [x1,y1,x2,y2,…]（首尾不重复）。少于 3 个有效顶点或非有限 → ArgumentException。</summary>
    public static IReadOnlyList<double> Normalize(IReadOnlyList<double> poly)
    {
        if (poly is null) throw new ArgumentNullException(nameof(poly));
        if (poly.Count < 6 || poly.Count % 2 != 0)
            throw new ArgumentException($"多边形顶点数非法: {poly.Count}（须 ≥3 点且为偶数个分量）", nameof(poly));

        double quantum = QuantumFor(poly);
        var pts = new List<(long X, long Y)>(poly.Count / 2);
        for (int i = 0; i < poly.Count; i += 2)
        {
            double x = poly[i], y = poly[i + 1];
            if (!double.IsFinite(x) || !double.IsFinite(y))
                throw new ArgumentException($"多边形含非有限分量: ({x}, {y})", nameof(poly));
            long qx = (long)Math.Round(x / quantum, MidpointRounding.AwayFromZero);
            long qy = (long)Math.Round(y / quantum, MidpointRounding.AwayFromZero);
            if (pts.Count > 0 && pts[^1] == (qx, qy)) continue;   // 连续重复点
            pts.Add((qx, qy));
        }
        if (pts.Count > 1 && pts[0] == pts[^1]) pts.RemoveAt(pts.Count - 1);  // 显式闭合点
        if (pts.Count < 3)
            throw new ArgumentException($"量化后有效顶点不足 3 个（{pts.Count}）——退化多边形", nameof(poly));

        // 有向面积（正值=逆时针）；统一为顺时针（面积为负），使反向遍历归一到同一序列（spec §7）。
        double area2 = 0;
        for (int i = 0; i < pts.Count; i++)
        {
            var p = pts[i]; var q = pts[(i + 1) % pts.Count];
            area2 += (double)p.X * q.Y - (double)q.X * p.Y;
        }
        if (area2 == 0)
            throw new ArgumentException("退化多边形：有向面积为 0", nameof(poly));
        if (area2 > 0) pts.Reverse();

        int start = 0;
        for (int i = 1; i < pts.Count; i++)
            if (pts[i].X < pts[start].X || (pts[i].X == pts[start].X && pts[i].Y < pts[start].Y)) start = i;
        if (start != 0) pts = Enumerable.Range(0, pts.Count).Select(k => pts[(start + k) % pts.Count]).ToList();

        var outList = new List<double>(pts.Count * 2);
        foreach (var p in pts) { outList.Add(p.X * quantum); outList.Add(p.Y * quantum); }
        return outList;
    }

    /// <summary>归一后按量化整数（InvariantCulture）串接取 SHA-256 十六进制小写；退化/非有限 → ArgumentException。</summary>
    public static string Hash(IReadOnlyList<double> poly)
    {
        var n = Normalize(poly);
        double quantum = QuantumFor(poly);
        var sb = new StringBuilder(n.Count * 24);
        for (int i = 0; i < n.Count; i += 2)
        {
            sb.Append(((long)Math.Round(n[i] / quantum, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture))
              .Append(',')
              .Append(((long)Math.Round(n[i + 1] / quantum, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture))
              .Append(';');
        }
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
    }
}
