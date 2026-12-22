using CadAgent.Core;

namespace CadAgent.Core.Tests;

/// <summary>切片#2 T1：多边形归一——量化 1e-6、去连续重复点、起点取字典序最小、方向统一顺时针；
/// 哈希对顶点循环移位与反向遍历不变（同图同值），对 1e-6 以上变化敏感。</summary>
public class PolygonNormalizerTests
{
    private static double[] Sq(double x0, double y0, double s) =>
        new[] { x0, y0, x0 + s, y0, x0 + s, y0 + s, x0, y0 + s };

    [Fact]
    public void Hash_RotatedAndReversedSamePolygon_IsEqual()
    {
        var a = PolygonNormalizer.Hash(Sq(0, 0, 1000));
        // 循环移位：从第二个顶点起，末尾补回第一个点
        var shifted = new[] { 1000d, 0, 1000, 1000, 0, 1000, 0, 0 };
        // 反向遍历（逆时针 → 归一后应翻回顺时针）
        var reversed = new[] { 0d, 0, 0, 1000, 1000, 1000, 1000, 0 };
        Assert.Equal(a, PolygonNormalizer.Hash(shifted));
        Assert.Equal(a, PolygonNormalizer.Hash(reversed));
    }

    [Fact]
    public void Normalize_QuantizesBelowOneMicronAndDropsConsecutiveDuplicates()
    {
        var poly = new[] { 0d, 0, 1000.0000001, 0, 1000.0000002, 0, 1000d, 1000, 0, 1000 };
        var n = PolygonNormalizer.Normalize(poly);
        Assert.Equal(8, n.Count);                                      // 三个近重复点收敛为一个
        Assert.True(SignedArea2(n) < 0, "归一后方向应为顺时针（有向面积为负）");  // spec §7
    }

    /// <summary>有向面积的两倍（Shoelace）：负值 = 顺时针，正值 = 逆时针。</summary>
    private static double SignedArea2(IReadOnlyList<double> poly)
    {
        double s = 0;
        int count = poly.Count / 2;
        for (int i = 0; i < count; i++)
        {
            int j = (i + 1) % count;
            s += poly[i * 2] * poly[j * 2 + 1] - poly[j * 2] * poly[i * 2 + 1];
        }
        return s;
    }

    [Fact]
    public void Hash_ChangeBeyondQuantum_Changes()
    {
        Assert.NotEqual(PolygonNormalizer.Hash(Sq(0, 0, 1000)),
                        PolygonNormalizer.Hash(Sq(0, 0, 1000.001)));
    }

    /// <summary>毫米域量化步长保持 1e-6（金值钉住）：换 ScaleContext 派生公式后既有
    /// PolygonHash 必须逐位不变，否则确认状态会在升级后被误判 stale（零迁移保证）。
    /// 先跑取实测值再填入——此测试为特征化金值，改动前后都必须绿。</summary>
    [Fact]
    public void Hash_MmPolygon_MatchesLegacyPinnedHash()
    {
        Assert.Equal("96bab9dfd311e21de16bba4309150cc8475c82059e110321a26f7791582b55e4",
            PolygonNormalizer.Hash(Sq(0, 0, 1000)));
    }

    /// <summary>GIS 量级（1e7）重扫噪声稳定：顶点抖动 2e-6（旧 1e-6 网格下会翻格）→ 哈希必须相同。
    /// 量化步长须随坐标量级放大且吸附到十进制档位，网格不得随量级微抖整体漂移。</summary>
    [Fact]
    public void Hash_GisPolygon_RescanJitter_Stable()
    {
        var stable = new[] { 1e7, 1e7, 1e7 + 500, 1e7, 1e7 + 500, 1e7 + 500, 1e7, 1e7 + 500 };
        var jittered = new[] { 1e7, 1e7, 1e7 + 500, 1e7, 1e7 + 500, 1e7 + 500, 1e7 + 2e-6, 1e7 + 500 };
        Assert.Equal(PolygonNormalizer.Hash(stable), PolygonNormalizer.Hash(jittered));
    }

    [Fact]
    public void Normalize_DegeneratePolygon_Throws()
    {
        Assert.Throws<ArgumentException>(() => PolygonNormalizer.Normalize(new[] { 0d, 0 }));
        Assert.Throws<ArgumentException>(() => PolygonNormalizer.Normalize(new[] { 0d, 0, 0, 1e-9 }));
        Assert.Throws<ArgumentException>(() => PolygonNormalizer.Normalize(new double[] { }));
    }

    /// <summary>3 个以上互不重复但共线的顶点：有向面积恰为 0，归一化两个方向都会抛（否则正/反向序列不同 → 哈希不同，
    /// 违反反向不变契约并让已确认房间在重扫后被误判 stale）。</summary>
    [Fact]
    public void Normalize_CollinearPoints_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
            PolygonNormalizer.Normalize(new[] { 0d, 0, 1000, 0, 2000, 0 }));
        Assert.Throws<ArgumentException>(() =>
            PolygonNormalizer.Normalize(new[] { 2000d, 0, 1000, 0, 0, 0 }));
    }

    [Fact]
    public void Normalize_NonFinite_Throws()
    {
        Assert.Throws<ArgumentException>(() =>
            PolygonNormalizer.Normalize(new[] { 0d, 0, double.NaN, 0, 10d, 10, 0, 10 }));
    }
}
