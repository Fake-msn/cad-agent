using CadAgent.Llm;

namespace CadAgent.Llm.Tests;

public class MineruTokenTests
{
    private sealed class MemProtector : IKeyProtector
    {
        public Dictionary<string, string> Keys { get; } = new();
        public void Store(string profileName, string apiKey) => Keys[profileName] = apiKey;
        public string? Retrieve(string profileName) => Keys.TryGetValue(profileName, out var k) ? k : null;
        public void Delete(string profileName) => Keys.Remove(profileName);
    }

    [Fact]
    public void Resolve_PrefersEnv_OverStore()
    {
        var p = new MemProtector();
        p.Store("mineru", "stored-token");
        string? old = Environment.GetEnvironmentVariable("MINERU_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("MINERU_TOKEN", "env-token");
            Assert.Equal("env-token", MineruToken.Resolve(p));
        }
        finally { Environment.SetEnvironmentVariable("MINERU_TOKEN", old); }
    }

    [Fact]
    public void Resolve_UsesStore_WhenNoEnv()
    {
        var p = new MemProtector();
        p.Store("mineru", "stored-token");
        string? old = Environment.GetEnvironmentVariable("MINERU_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("MINERU_TOKEN", null);
            Assert.Equal("stored-token", MineruToken.Resolve(p));
        }
        finally { Environment.SetEnvironmentVariable("MINERU_TOKEN", old); }
    }

    [Fact]
    public void Resolve_Null_WhenNeither()
    {
        var p = new MemProtector();
        string? old = Environment.GetEnvironmentVariable("MINERU_TOKEN");
        try
        {
            Environment.SetEnvironmentVariable("MINERU_TOKEN", null);
            Assert.Null(MineruToken.Resolve(p));
        }
        finally { Environment.SetEnvironmentVariable("MINERU_TOKEN", old); }
    }
}
