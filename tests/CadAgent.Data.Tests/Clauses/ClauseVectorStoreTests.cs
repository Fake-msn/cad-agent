using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ClauseVectorStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cst-vec-" + Guid.NewGuid().ToString("N"));
    public ClauseVectorStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Chunk_ShortSingle_LongMultiLine_HardSplit()
    {
        Assert.Single(ClauseChunker.Chunk("短文本"));
        var multi = string.Join("\n", Enumerable.Repeat("一二三四五六七八九十", 30)); // 30 行×10 字
        var chunks = ClauseChunker.Chunk(multi, 100);
        Assert.True(chunks.Count >= 3);
        Assert.All(chunks, c => Assert.True(c.Length <= 100));
        Assert.Equal(string.Join("\n", multi.Split('\n')), string.Join("\n", chunks.SelectMany(c => c.Split('\n')))); // 不丢字

        var longLine = new string('字', 250);
        var hard = ClauseChunker.Chunk(longLine, 100);
        Assert.Equal(3, hard.Count);
        Assert.All(hard, c => Assert.True(c.Length <= 100));
        Assert.Equal(longLine, string.Concat(hard));
    }

    [Fact]
    public void Store_RoundTrip_AndValidate()
    {
        string path = ClauseVectorStore.PathFor(_dir);
        var v = new ClauseVectors(ClauseVectorStore.Version, "m1", 4, 800, "hashA",
            new[] { new ClauseVector("k#1.1", 0, "th1", new[] { 0.1f, 0.2f, 0.3f, 0.4f }) });
        ClauseVectorStore.Save(path, v);
        var back = ClauseVectorStore.Load(path)!;
        Assert.Equal("hashA", back.IndexHash);
        Assert.Equal(4, back.Vectors[0].Vector.Length);

        var profile = new EmbeddingProfile("e", "https://example.test", "m1", 4);
        Assert.Null(ClauseVectorStore.Validate(back, "hashA", profile));
        Assert.Contains("过期", ClauseVectorStore.Validate(back, "hashB", profile)!);
        Assert.Contains("不符", ClauseVectorStore.Validate(back, "hashA", profile with { Model = "m2" })!);
        Assert.Contains("不符", ClauseVectorStore.Validate(back, "hashA", profile with { Dimension = 8 })!);
    }
}
