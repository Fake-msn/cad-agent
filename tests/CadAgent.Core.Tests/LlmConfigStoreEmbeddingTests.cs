using CadAgent.Core;

namespace CadAgent.Core.Tests;

public class LlmConfigStoreEmbeddingTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "cst-llmcfg-" + Guid.NewGuid().ToString("N"), "llm-profiles.json");
    public void Dispose() { try { Directory.Delete(Path.GetDirectoryName(_path)!, true); } catch { } }

    [Fact]
    public void EmbeddingProfiles_RoundTrip_AndSetActive()
    {
        var s = LlmConfigStore.Load(_path);
        Assert.Empty(s.EmbeddingProfiles);
        s.UpsertEmbedding(new EmbeddingProfile("emb", "https://example.test/e", "tongyi-embedding-vision-plus-2026-03-06"));
        s.SetActiveEmbedding("emb");
        s.Save();
        var back = LlmConfigStore.Load(_path);
        Assert.Single(back.EmbeddingProfiles);
        Assert.Equal("emb", back.ActiveEmbeddingProfileName);
        Assert.Equal(1024, back.EmbeddingProfiles[0].Dimension);
        Assert.Equal(20, back.EmbeddingProfiles[0].BatchSize);
    }

    [Fact]
    public void SetActiveEmbedding_Unknown_Throws()
    {
        var s = LlmConfigStore.Load(_path);
        Assert.Throws<InvalidProfileException>(() => s.SetActiveEmbedding("nope"));
    }
}
