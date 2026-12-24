using CadAgent.Core.Cad.Scene;

namespace CadAgent.Core.Tests.Scene;

public class AabbSpatialIndexTests
{
    private static List<int> BruteForce((Aabb Box, int Data)[] items, Aabb query)
        => items.Where(it => !(it.Box.MaxX < query.MinX || it.Box.MinX > query.MaxX
                              || it.Box.MaxY < query.MinY || it.Box.MinY > query.MaxY))
                .Select(it => it.Data).ToList();

    [Fact]
    public void Query_MatchesBruteForce_IncludingBoundaryTouching_AndEmpty()
    {
        var items = new (Aabb, int)[]
        {
            (new Aabb(0, 0, 10, 10), 0), (new Aabb(10, 0, 20, 10), 1), (new Aabb(5, 5, 5, 5), 2),
            (new Aabb(100, 100, 101, 101), 3),
        };
        var idx = AabbSpatialIndex.BulkLoad(items);
        var q1 = new Aabb(10, 0, 10, 10); // 与 0、1、2 边触（闭区间）
        Assert.Equal(BruteForce(items, q1), idx.LocateInEnvelopeIntersecting(q1).OrderBy(i => i).ToList());
        Assert.Contains(0, idx.LocateInEnvelopeIntersecting(q1));
        Assert.Contains(1, idx.LocateInEnvelopeIntersecting(q1));
        Assert.Empty(idx.LocateInEnvelopeIntersecting(new Aabb(50, 50, 60, 60)));
    }

    [Fact]
    public void Query_Randomized_ParityWithBruteForce()
    {
        var rng = new Random(12345);
        var items = Enumerable.Range(0, 120).Select(i =>
        {
            double x = rng.NextDouble() * 100, y = rng.NextDouble() * 100, w = rng.NextDouble() * 10;
            return (new Aabb(x, y, x + w, y + w), i);
        }).ToArray();
        var idx = AabbSpatialIndex.BulkLoad(items);
        for (int k = 0; k < 60; k++)
        {
            double x = rng.NextDouble() * 100, y = rng.NextDouble() * 100, w = rng.NextDouble() * 20;
            var q = new Aabb(x, y, x + w, y + w);
            Assert.Equal(BruteForce(items, q), idx.LocateInEnvelopeIntersecting(q).OrderBy(i => i).ToList());
        }
    }
}
