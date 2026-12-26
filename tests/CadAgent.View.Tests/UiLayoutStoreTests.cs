using CadAgent.View.Services;
using Xunit;

namespace CadAgent.View.Tests;

public class UiLayoutStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cadagent-uilayout-" + Guid.NewGuid().ToString("N"));
    public UiLayoutStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Load_Missing_DefaultsToFloating_NotCorrupt()
    {
        var r = UiLayoutStore.Load(_dir);
        Assert.Equal(UiLayout.Floating, r.Layout);
        Assert.False(r.Corrupt);
    }

    [Fact]
    public void Save_ThenLoad_RoundTrips()
    {
        UiLayoutStore.Save(_dir, UiLayout.Classic);
        Assert.True(File.Exists(Path.Combine(_dir, ".cadagent", "ui-layout.json")));
        Assert.Equal(UiLayout.Classic, UiLayoutStore.Load(_dir).Layout);
        UiLayoutStore.Save(_dir, UiLayout.Floating);
        Assert.Equal(UiLayout.Floating, UiLayoutStore.Load(_dir).Layout);
    }

    [Fact]
    public void Load_CorruptJson_DefaultsToFloating_AndFlagsCorrupt()
    {
        Directory.CreateDirectory(Path.Combine(_dir, ".cadagent"));
        File.WriteAllText(Path.Combine(_dir, ".cadagent", "ui-layout.json"), "{ not json");
        var r = UiLayoutStore.Load(_dir);
        Assert.Equal(UiLayout.Floating, r.Layout);
        Assert.True(r.Corrupt);
    }

    [Fact]
    public void Load_UnknownValue_DefaultsToFloating_AndFlagsCorrupt()
    {
        Directory.CreateDirectory(Path.Combine(_dir, ".cadagent"));
        File.WriteAllText(Path.Combine(_dir, ".cadagent", "ui-layout.json"), """{"layout":"weird"}""");
        var r = UiLayoutStore.Load(_dir);
        Assert.Equal(UiLayout.Floating, r.Layout);
        Assert.True(r.Corrupt);
    }

    [Fact]
    public void Load_ValidJsonButNonObjectRoot_DefaultsToFloating_AndFlagsCorrupt()
    {
        Directory.CreateDirectory(Path.Combine(_dir, ".cadagent"));
        string path = Path.Combine(_dir, ".cadagent", "ui-layout.json");
        foreach (string content in new[] { "[]", "123" })
        {
            File.WriteAllText(path, content);
            var r = UiLayoutStore.Load(_dir);
            Assert.Equal(UiLayout.Floating, r.Layout);
            Assert.True(r.Corrupt);
        }
    }
}
