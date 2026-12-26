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
        var loadedClassic = UiLayoutStore.Load(_dir);
        Assert.Equal(UiLayout.Classic, loadedClassic.Layout);
        Assert.False(loadedClassic.Corrupt); // 合法写入/读回不得误报损坏
        UiLayoutStore.Save(_dir, UiLayout.Floating);
        var loadedFloating = UiLayoutStore.Load(_dir);
        Assert.Equal(UiLayout.Floating, loadedFloating.Layout);
        Assert.False(loadedFloating.Corrupt);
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

    /// <summary>
    /// I-1：结构合法但「缺 layout 键 / layout 非字符串」的坏形态——一律回退悬浮并标损坏，
    /// 不得抛异常（改坏 ValueKind 守卫走 el.GetString() 时 {"layout":123} 会抛 InvalidOperationException）。
    /// </summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("""{"layout":123}""")]
    [InlineData("""{"layout":null}""")]
    public void Load_MissingOrNonStringLayout_DefaultsToFloating_FlagsCorrupt_DoesNotThrow(string content)
    {
        Directory.CreateDirectory(Path.Combine(_dir, ".cadagent"));
        File.WriteAllText(Path.Combine(_dir, ".cadagent", "ui-layout.json"), content);
        var r = UiLayoutStore.Load(_dir);
        Assert.Equal(UiLayout.Floating, r.Layout);
        Assert.True(r.Corrupt);
    }

    /// <summary>I-1：合法值接受大小写/首尾空白，且 Corrupt==false。</summary>
    [Theory]
    [InlineData("""{"layout":" CLASSIC "}""", UiLayout.Classic)]
    [InlineData("""{"layout":"Classic"}""", UiLayout.Classic)]
    [InlineData("""{"layout":" FLOATING "}""", UiLayout.Floating)]
    public void Load_ValidValue_NormalizesCaseAndWhitespace_NotCorrupt(string content, UiLayout expected)
    {
        Directory.CreateDirectory(Path.Combine(_dir, ".cadagent"));
        File.WriteAllText(Path.Combine(_dir, ".cadagent", "ui-layout.json"), content);
        var r = UiLayoutStore.Load(_dir);
        Assert.Equal(expected, r.Layout);
        Assert.False(r.Corrupt);
    }
}
