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

    // ===== 终审 C1：解包目录防混库 =====

    /// <summary>裁定1：显式目标目录已存在且非空（含任意文件/子目录）→ Ok=false、Error 含「非空」+指引、
    /// 零调 hh、UnpackDir 回 null（用户既有内容不交 CLI 失败清理，防误删）。</summary>
    [Fact]
    public void Unpack_ExplicitNonEmptyDir_RefusesWithoutInvokingHh()
    {
        string dest = Path.Combine(_dir, "unp");
        Directory.CreateDirectory(dest);
        File.WriteAllText(Path.Combine(dest, "stale.htm"), "x");   // 上次解包残留
        int calls = 0;
        ChmUnpacker.RunHhForTests = (_, __) => { calls++; return 0; };
        var r = ChmUnpacker.Unpack(FakeChm(), dest);
        Assert.False(r.Ok);
        Assert.Contains("非空", r.Error!);
        Assert.Contains("请先清空该目录或换新目录", r.Error!);
        Assert.Equal(0, calls);
        Assert.Null(r.UnpackDir);
        Assert.True(File.Exists(Path.Combine(dest, "stale.htm")));  // 既有内容原样保留
    }

    /// <summary>裁定2：默认临时目录（unpackDir=null）解包前删除重建——上次残留不混入本次语料。</summary>
    [Fact]
    public void Unpack_DefaultTempDir_RecreatedClean_NoStaleMix()
    {
        ChmUnpacker.PollIntervalForTests = TimeSpan.FromMilliseconds(5);
        string def = ChmUnpacker.DefaultUnpackDir()!;
        try
        {
            Directory.CreateDirectory(def);
            File.WriteAllText(Path.Combine(def, "stale-old.htm"), "old");   // 上次残留
            ChmUnpacker.RunHhForTests = (dest, chm) =>
            {
                File.WriteAllText(Path.Combine(dest, "new.htm"), "y");
                return 0;
            };
            var r = ChmUnpacker.Unpack(FakeChm(), null);
            Assert.True(r.Ok, r.Error);
            Assert.False(File.Exists(Path.Combine(def, "stale-old.htm")));  // 残留已清（重建）
            Assert.True(File.Exists(Path.Combine(def, "new.htm")));
            Assert.Equal(1, r.FileCount);                                    // 只数本次产物
        }
        finally { try { Directory.Delete(def, true); } catch { } }
    }
}
