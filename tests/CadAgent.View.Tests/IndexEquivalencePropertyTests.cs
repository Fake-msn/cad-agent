using CadAgent.Data;
using CadAgent.View.Rendering;

namespace CadAgent.View.Tests;

/// <summary>
/// 项3泛化 Task 6 §6.1：索引↔线性命中等价（语料 + 对抗合成）。
/// 独立线性参考（逐项精确 <see cref="RenderItemIndex.Hits"/>，绕过索引宽相位）与
/// <see cref="RenderItemIndex.FirstHit"/> 全等——网格/溢出表/可见层过滤任何一条路径
/// 出错都必须显红。语料缺失时显式 Skipped；根存在但损坏必须失败。
/// 只断正确性，绝不断耗时（spec §6 尾注）。
/// </summary>
public class IndexEquivalencePropertyTests
{
    // ---- 语料面（spec §6.1：每图抽 2,000 图元；**10 随机种子**×200 探针×容差{0.5,5,50}
    // （Task6 复审 Minor：3→10 对齐 spec 口径——线性参考早退+图元抽样，全量 12 图实测增量 <1min），
    // 取点为「均匀随机 + 图元锚定」混合——纯均匀在 1e9 级大幅面/稀疏图上可合法零命中，
    // 会把「等价不可信」守卫误伤为 flake；锚定面见 ProbeOf） ----

    [Trait("Category", "RealCorpus")]
    [SkippableFact]
    public void FirstHit_Corpus_MatchesLinearReference()
    {
        Skip.If(CorpusTestLocator.Resolve() is null, "真实泛化语料未配置或不存在");
        CorpusTestLocator.EnsureValid();
        var drawings = CorpusTestLocator.Drawings();

        foreach (string path in drawings)
        {
            string tempDir = MakeTempDir();
            string copy = Path.Combine(tempDir, Path.GetFileName(path));
            try
            {
                File.Copy(path, copy);
                var session = DrawingSession.Load(copy);
                // 语料单图最大 958k 图元（M1 实测）：全量线性参考会把测试推到不可接受的时长，
                // 按 spec §6.1「每图抽 2,000 图元」等距抽样（跨全列表取样，避免前缀空间偏置）。
                IReadOnlyList<RenderItem> items = StrideSample(RenderModelBuilder.Build(session), 2000);
                var index = new RenderItemIndex(items);
                var bounds = RenderModelBuilder.Bounds(items);
                Assert.True(bounds.MaxX > bounds.MinX && bounds.MaxY > bounds.MinY,
                    $"{path}: 抽样幅面退化（({bounds})），索引对拍无意义");

                HashSet<string> hidden = new(StringComparer.OrdinalIgnoreCase)
                    { items[0].Layer, items[items.Count / 2].Layer };

                foreach (int seed in new[] { 11, 22, 33, 44, 55, 66, 77, 88, 99, 1010 })
                {
                    var rnd = new Random(seed);
                    int hits = 0;
                    int hiddenHits = 0;
                    for (int p = 0; p < 200; p++)
                    {
                        if (!ProbeOf(p, rnd, bounds, items, index, out double x, out double y)) continue;
                        foreach (double tol in new[] { 0.5, 5, 50 })
                        {
                            int? expected = LinearFirstHit(index, items, x, y, tol, null);
                            Assert.Equal(expected, index.FirstHit(x, y, tol, null));
                            if (expected is not null) hits++;

                            // 隐藏层过滤面：同一探针在 hidden 生效下再对拍一次。
                            int? expectedH = LinearFirstHit(index, items, x, y, tol, hidden);
                            Assert.Equal(expectedH, index.FirstHit(x, y, tol, hidden));
                            if (expectedH is not null) hiddenHits++;
                        }
                    }
                    Assert.True(hits > 0, $"{path} seed={seed} 无命中，等价不可信");
                    Assert.True(hiddenHits > 0, $"{path} seed={seed} 隐藏层过滤无命中，不能证明非空等价");
                }
            }
            finally { TryDeleteTree(tempDir); }
        }
    }

    // ---- 对抗合面（工具百万级场景的小体量替身，含 1e9 离群 + 非有限 + 零长退化） ----

    [Fact]
    public void FirstHit_AdversarialSynthetic_MatchesLinearReference()
    {
        IReadOnlyList<RenderItem> items = AdversarialMixedItems();
        var index = new RenderItemIndex(items);
        var bounds = RenderModelBuilder.Bounds(items);
        foreach (int seed in new[] { 11, 22, 33, 44, 55, 66, 77, 88, 99, 1010 })
        {
            var rnd = new Random(seed);
            int hits = 0;
            for (int p = 0; p < 200; p++)
            {
                if (!ProbeOf(p, rnd, bounds, items, index, out double x, out double y)) continue;
                foreach (double tol in new[] { 0.5, 5, 50 })
                {
                    int? expected = LinearFirstHit(index, items, x, y, tol, null);
                    Assert.Equal(expected, index.FirstHit(x, y, tol, null));
                    if (expected is not null) hits++;
                }
            }
            Assert.True(hits > 0, $"seed={seed} 无命中，等价不可信");
        }
    }

    // ---- Task5 移交③：1e9 离群图元定向探针（格/溢出表往返后仍能取回） ----

    [Fact]
    public void FirstHit_OutlierItem_DirectProbe_ReturnsOverflowItem()
    {
        IReadOnlyList<RenderItem> items = AdversarialMixedItems();
        var index = new RenderItemIndex(items);
        int outlierIdx = -1;
        for (int i = 0; i < items.Count; i++)
            if (items[i].Handle == "OUTLIER") { outlierIdx = i; break; }
        Assert.True(outlierIdx >= 0, "OUTLIER 图元缺失（夹具被改）");

        // 小世界容差直接探针离群段端点/中点/近旁：16×16 网格对拍覆盖不到 1e9 单点，
        // 必须证明大坐标经格索引/溢出表往返后命中仍正确且有界。
        foreach ((double px, double py) in new[]
        {
            (1e9, 1e9), (1e9 + 0.5, 1e9 + 0.5), (1e9 + 1, 1e9 + 1), (1e9 + 0.25, 1e9 + 0.25),
        })
        {
            Assert.Equal(LinearFirstHit(index, items, px, py, 0.25, null), index.FirstHit(px, py, 0.25, null));
            Assert.Equal(outlierIdx, index.FirstHit(px, py, 0.25, null));
        }
    }

    // ---- helpers（本文件内定义，不引用 RenderItemIndexTests 的 private helper） ----

    /// <summary>
    /// 探针取点（两族混合，等价对拍语义不变）：偶数号=全幅面均匀随机（brief 原口径，
    /// 覆盖 miss 面）；奇数号=图元锚定探针——随机取一个图元、在其索引包围盒内取中点±抖动
    /// （覆盖 hit 面：稀疏大图/含 1e9 离群的大幅面下，纯均匀随机 200 点可以合法地一个不中，
    /// “无命中”会误伤不变量本身；锚定探针保证每 seed 至少若干真实命中，等价断言不虚设）。
    /// 返回 false=该点无有效几何（退化包围盒）跳过。
    /// </summary>
    private static bool ProbeOf(
        int p, Random rnd, (double MinX, double MinY, double MaxX, double MaxY) bounds,
        IReadOnlyList<RenderItem> items, RenderItemIndex index, out double x, out double y)
    {
        if (p % 2 == 0)
        {
            x = bounds.MinX + rnd.NextDouble() * (bounds.MaxX - bounds.MinX);
            y = bounds.MinY + rnd.NextDouble() * (bounds.MaxY - bounds.MinY);
            return true;
        }
        var box = index.BoundsOf(rnd.Next(items.Count));
        if (!double.IsFinite(box.MinX) || !double.IsFinite(box.MaxX) ||
            !double.IsFinite(box.MinY) || !double.IsFinite(box.MaxY) ||
            box.MaxX < box.MinX || box.MaxY < box.MinY)
        {
            x = y = 0;
            return false;
        }
        double sx = box.MaxX - box.MinX, sy = box.MaxY - box.MinY;
        x = box.MinX + (0.5 + (rnd.NextDouble() - 0.5) * 0.6) * sx;
        y = box.MinY + (0.5 + (rnd.NextDouble() - 0.5) * 0.6) * sy;
        return true;
    }

    /// <summary>
    /// 对抗替身（≤2,051 项，与 tools --adversarial 同形状缩比）：500 网格线 +
    /// NaN/±Inf 折线 + 零长线 + (1e9,1e9) 离群段。离群段置尾：线性首个命中须为它
    /// （其余项距 1e9 全部 ≫ 探针容差，无先占）。
    /// </summary>
    private static IReadOnlyList<RenderItem> AdversarialMixedItems()
    {
        var items = new List<RenderItem>(512);
        for (int i = 0; i < 500; i++)
        {
            double x = i % 25, y = i / 25;
            items.Add(new RenderItem(RenderKind.Line, new[] { (x, y), (x + 0.5, y + 0.5) },
                "GRID", 0xFFFFFF, null, 0, 0, ((ulong)i + 1).ToString()));
        }
        items.Add(new RenderItem(RenderKind.Polyline, new (double, double)[]
        {
            (double.NaN, 3), (4, double.PositiveInfinity), (4.5, 3.5), (5, 3),
        }, "NF", 0xFFFFFF, null, 0, 0, "NF1"));
        items.Add(new RenderItem(RenderKind.Line, new[] { (7.0, 7.0), (7.0, 7.0) },
            "0", 0xFFFFFF, null, 0, 0, "ZL1"));
        items.Add(new RenderItem(RenderKind.Line, new[] { (1e9, 1e9), (1e9 + 1, 1e9 + 1) },
            "0", 0xFFFFFF, null, 0, 0, "OUTLIER"));
        return items;
    }

    private static int? LinearFirstHit(RenderItemIndex index, IReadOnlyList<RenderItem> items, double x, double y, double tol, HashSet<string>? hidden)
    {
        for (int i = 0; i < items.Count; i++)
        {
            RenderItem it = items[i];
            if (hidden is not null && hidden.Contains(it.Layer)) continue;
            if (index.Hits(it, x, y, tol)) return i;
        }
        return null;
    }

    private static IReadOnlyList<RenderItem> StrideSample(IReadOnlyList<RenderItem> items, int max)
    {
        if (items.Count <= max) return items;
        var step = (double)items.Count / max;
        var picked = new List<RenderItem>(max);
        for (int k = 0; k < max; k++) picked.Add(items[(int)(k * step)]);
        return picked;
    }

    private static string MakeTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "corpus-case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDeleteTree(string dir)
    {
        try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
    }
}
