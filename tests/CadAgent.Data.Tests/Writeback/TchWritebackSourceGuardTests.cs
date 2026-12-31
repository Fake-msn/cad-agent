using CadAgent.Data.Writeback;
using Xunit;

namespace CadAgent.Data.Tests.Writeback;

/// <summary>
/// 原件只读护栏（内容级）：输出路径若已存在且与源文件字节完全相同（同一文件的别名：符号链接 /
/// 目录 junction / 8.3 短名 / 副本），必须 fail-closed——否则末尾 File.Move(overwrite: true)
/// 会把源图纸覆盖掉且不可恢复。路径字符串比较挡不住这些别名。
/// </summary>
public class TchWritebackSourceGuardTests
{
    private static readonly byte[] Sentinel = { 0x41, 0x43, 0x31, 0x30, 0x31, 0x38, 0x00, 0xFF, 0x42 };

    private static string TempPath(string tag) =>
        Path.Combine(Path.GetTempPath(), $"tch-guard-{tag}-{Guid.NewGuid():N}.dwg");

    [Fact]
    public void IsSameContent_IdenticalCopy_IsTrue()
    {
        string a = TempPath("a"), b = TempPath("b");
        File.WriteAllBytes(a, Sentinel);
        File.WriteAllBytes(b, Sentinel);
        try
        {
            Assert.True(TchWritebackService.isSameContent(a, b));
        }
        finally
        {
            File.Delete(a);
            File.Delete(b);
        }
    }

    [Fact]
    public void IsSameContent_DifferentContent_IsFalse()
    {
        string a = TempPath("a"), b = TempPath("b");
        File.WriteAllBytes(a, Sentinel);
        File.WriteAllBytes(b, new byte[] { 1, 2, 3 });
        try
        {
            Assert.False(TchWritebackService.isSameContent(a, b));
        }
        finally
        {
            File.Delete(a);
            File.Delete(b);
        }
    }

    [Fact]
    public void IsSameContent_MissingOutput_IsFalse()
    {
        string a = TempPath("a"), b = TempPath("b");
        File.WriteAllBytes(a, Sentinel);
        try
        {
            Assert.False(TchWritebackService.isSameContent(a, b));
        }
        finally
        {
            File.Delete(a);
        }
    }

    [Fact]
    public void Write_OutputIsByteIdenticalCopyOfSource_FailsClosed_BothFilesUnchanged()
    {
        string src = TempPath("src"), copy = TempPath("copy");
        File.WriteAllBytes(src, Sentinel);
        File.WriteAllBytes(copy, Sentinel);
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(src, copy);

            Assert.False(outcome.Ok);
            Assert.Contains("内容相同", outcome.Reason!, StringComparison.Ordinal);
            Assert.Equal(Sentinel, File.ReadAllBytes(src));
            Assert.Equal(Sentinel, File.ReadAllBytes(copy));
        }
        finally
        {
            File.Delete(src);
            File.Delete(copy);
        }
    }

    /// <summary>输出已存在但内容不同 → 不得被内容护栏误拒（护栏只拦「与源字节相同」）。</summary>
    [Fact]
    public void Write_OutputWithDifferentContent_IsNotRejectedByContentGuard()
    {
        string src = TempPath("src"), other = TempPath("other");
        File.WriteAllBytes(src, Sentinel);
        File.WriteAllBytes(other, new byte[] { 9, 9, 9 });
        try
        {
            TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(src, other);

            Assert.False(outcome.Ok); // 哨兵不是合法 DWG，后续解析必然失败
            Assert.DoesNotContain("内容相同", outcome.Reason ?? string.Empty, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(src);
            File.Delete(other);
        }
    }

    /// <summary>输出是源文件的符号链接（路径字符串不同、指向同一文件）→ 必须被内容级护栏拦下。</summary>
    [SkippableFact]
    public void Write_OutputIsSymlinkToSource_FailsClosed_SourceUnchanged()
    {
        string src = TempPath("src"), link = TempPath("link");
        File.WriteAllBytes(src, Sentinel);
        try
        {
            try
            {
                File.CreateSymbolicLink(link, src);
            }
            catch (Exception ex)
            {
                Skip.If(true, $"本机无符号链接权限：{ex.GetType().Name}");
            }

            TchWritebackOutcome outcome = TchWritebackService.WriteIdentity(src, link);

            Assert.False(outcome.Ok);
            Assert.Contains("内容相同", outcome.Reason!, StringComparison.Ordinal);
            Assert.Equal(Sentinel, File.ReadAllBytes(src));
        }
        finally
        {
            File.Delete(src);
            try { File.Delete(link); } catch { }
        }
    }
}
