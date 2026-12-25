using CadAgent.Core;

namespace CadAgent.Core.Tests.Mineru;

public class MineruConfigStoreTests
{
    [Fact]
    public void Load_MissingFile_ReturnsDefaults()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cadagent-mineru-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var o = MineruConfigStore.Load(dir);
            Assert.Equal(MineruMode.Auto, o.Mode);
            Assert.Equal("ch", o.Language);
            Assert.True(o.EnableFormula);
            Assert.True(o.EnableTable);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void SaveThenLoad_Roundtrip_IncludingEnumAsString()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cadagent-mineru-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            MineruConfigStore.Save(dir, new MineruOptions(MineruMode.Ocr, "en", false, true));
            string raw = File.ReadAllText(MineruConfigStore.PathFor(dir));
            Assert.Contains("\"ocr\"", raw);         // JsonStringEnumConverter
            var o = MineruConfigStore.Load(dir);
            Assert.Equal(MineruMode.Ocr, o.Mode);
            Assert.Equal("en", o.Language);
            Assert.False(o.EnableFormula);
            Assert.True(o.EnableTable);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Load_CorruptFile_ReturnsDefaults()
    {
        string dir = Path.Combine(Path.GetTempPath(), "cadagent-mineru-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(MineruConfigStore.PathFor(dir), "{broken");
            Assert.Equal(MineruMode.Auto, MineruConfigStore.Load(dir).Mode);
        }
        finally { Directory.Delete(dir, true); }
    }
}
