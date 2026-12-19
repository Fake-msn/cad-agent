using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ChmUnpackerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cst-chm-" + Guid.NewGuid().ToString("N"));
    public ChmUnpackerTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { ChmUnpacker.RunHhForTests = ChmUnpacker.DefaultRunHh; ChmUnpacker.PollIntervalForTests = TimeSpan.FromSeconds(2); try { Directory.Delete(_dir, true); } catch { } }

    private string FakeChm(string magic = "ITSF")
    {
        string p = Path.Combine(_dir, "x.chm");
        File.WriteAllBytes(p, System.Text.Encoding.ASCII.GetBytes(magic + "\0\0\0\0"));
        return p;
    }

    [Fact]
    public void IsChmHeader_AndAscii()
    {
        Assert.True(ChmUnpacker.IsChmHeader(FakeChm()));
        Assert.False(ChmUnpacker.IsChmHeader(FakeChm("ABCD")));
        Assert.True(ChmUnpacker.IsAsciiPath(@"C:\Temp\a"));
        Assert.False(ChmUnpacker.IsAsciiPath(@"E:\随机任务\a"));
    }

    [Fact]
    public void Unpack_RejectsNonAsciiDest_WithGuidance()
    {
        var r = ChmUnpacker.Unpack(FakeChm(), Path.Combine(_dir, "规范-unpack"));
        Assert.False(r.Ok);
        Assert.Contains("ASCII", r.Error!);
    }

    [Fact]
    public void Unpack_RunsHhAndReturnsStableCount()
    {
        ChmUnpacker.PollIntervalForTests = TimeSpan.FromMilliseconds(5);
        ChmUnpacker.RunHhForTests = (dest, chm) =>
        {
            Directory.CreateDirectory(Path.Combine(dest, "规范", "s1"));
            File.WriteAllText(Path.Combine(dest, "规范", "s1", "a.htm"), "x");
            File.WriteAllText(Path.Combine(dest, "b.htm"), "y");
            return 0;
        };
        var r = ChmUnpacker.Unpack(FakeChm(), Path.Combine(_dir, "unp"));
        Assert.True(r.Ok, r.Error);
        Assert.Equal(2, r.FileCount);
    }

    [Fact]
    public void Unpack_NonZeroExit_Reports()
    {
        ChmUnpacker.PollIntervalForTests = TimeSpan.FromMilliseconds(5);
        ChmUnpacker.RunHhForTests = (_, __) => 7;
        var r = ChmUnpacker.Unpack(FakeChm(), Path.Combine(_dir, "unp"));
        Assert.False(r.Ok);
        Assert.Contains("7", r.Error!);
    }

    [Fact]
    public void Unpack_RejectsNonAsciiSource_WithoutInvokingHh()
    {
        string p = Path.Combine(_dir, "规范-中文名.chm");
        File.WriteAllBytes(p, System.Text.Encoding.ASCII.GetBytes("ITSF\0\0\0\0"));
        int calls = 0;
        ChmUnpacker.RunHhForTests = (_, __) => { calls++; return 0; };
        var r = ChmUnpacker.Unpack(p, Path.Combine(_dir, "unp"));
        Assert.False(r.Ok);
        Assert.Contains("ASCII", r.Error!);
        Assert.Equal(0, calls);
    }

    [Fact]
    public void Unpack_NormalizesForwardSlashDest_ToFullPath()
    {
        ChmUnpacker.PollIntervalForTests = TimeSpan.FromMilliseconds(5);
        string? captured = null;
        ChmUnpacker.RunHhForTests = (dest, chm) =>
        {
            captured = dest;
            File.WriteAllText(Path.Combine(dest, "a.htm"), "x");
            return 0;
        };
        string fwd = Path.Combine(_dir, "unp").Replace('\\', '/');
        var r = ChmUnpacker.Unpack(FakeChm(), fwd);
        Assert.True(r.Ok, r.Error);
        Assert.NotNull(captured);
        Assert.Equal(Path.GetFullPath(Path.Combine(_dir, "unp")), captured);
        Assert.DoesNotContain('/', captured!);
    }
}
