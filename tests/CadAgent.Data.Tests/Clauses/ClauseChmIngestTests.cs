using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Data.Tests;

public class ClauseChmIngestTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cst-ing-" + Guid.NewGuid().ToString("N"));
    public ClauseChmIngestTests()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        Directory.CreateDirectory(_dir);
    }
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private (string std, string proj, string agent, string chm, string unp) Fixture()
    {
        string std = Path.Combine(_dir, "standards-src"); Directory.CreateDirectory(std);
        File.WriteAllText(Path.Combine(std, "extraction-demo.md"), "# 标准身份\n| 项 | 值 |\n|---|---|\n| 标准号 | GB 50016-2014 |\n\n## 3. 规则条文清单\n| # | 条文 | 情态 | 逐字摘录（节选） | 机器可检解释 | 状态 |\n|---|---|---|---|---|---|\n| A1 | 1.0.1 | 必须 | \"示例条文\" | 解读 | TEXT |\n");
        string agent = Path.Combine(_dir, "agent"); Directory.CreateDirectory(agent);
        string proj = Path.Combine(agent, "clauses-src"); Directory.CreateDirectory(proj);
        string unp = Path.Combine(_dir, "unp"); Directory.CreateDirectory(Path.Combine(unp, "规范", "某标"));
        File.WriteAllText(Path.Combine(unp, "规范", "某标", "01.htm"),
            "<p>GB/T 9999-2021</p><p>3.1.1</p><p>这是来自CHM的条文内容，需要足够长以满足阈值判定，否则会被当作纯图跳过，因此再补充一些中文字符以确保汉字总数超过五十个。</p>",
            System.Text.Encoding.GetEncoding("gb18030"));
        string chm = Path.Combine(_dir, "fake.chm");
        File.WriteAllBytes(chm, System.Text.Encoding.ASCII.GetBytes("ITSF\0\0\0\0"));
        return (std, proj, agent, chm, unp);
    }

    [Fact]
    public void Build_WithChm_Tier_AddsEntriesAndChmHash()
    {
        var (std, proj, agent, chm, unp) = Fixture();
        var idx = ClauseIndexBuilder.Build(std, proj, new ChmIngestInput(unp, chm));
        Assert.Contains(idx.Entries, e => e.Id == "某标#3.1.1" && e.Standard == "GB/T 9999-2021");
        Assert.True(idx.SourceHashes.ContainsKey("chm:fake.chm"));
        Assert.Contains(idx.Entries, e => e.StandardKey == "extraction-demo"); // 既有源仍在
    }

    [Fact]
    public void Current_AfterChmSourceSaved_IsFresh_ThenStaleOnChmChange()
    {
        var (std, proj, agent, chm, unp) = Fixture();
        var idx = ClauseIndexBuilder.Build(std, proj, new ChmIngestInput(unp, chm));
        ClauseIndexStore.Save(ClauseIndexStore.PathFor(agent), idx);
        ChmSourceStore.Save(agent, chm);
        Assert.Null(ClauseIndexStore.Current(agent, std, proj).Error);

        File.AppendAllText(chm, "tamper");
        var stale = ClauseIndexStore.Current(agent, std, proj);
        Assert.NotNull(stale.Error);
        Assert.Contains("过期", stale.Error!);
    }

    [Fact]
    public void ChmSourceStore_RoundTrip()
    {
        var (_, _, agent, chm, _) = Fixture();
        Assert.Null(ChmSourceStore.Load(agent));
        ChmSourceStore.Save(agent, chm);
        Assert.Equal(chm, ChmSourceStore.Load(agent));
    }
}
