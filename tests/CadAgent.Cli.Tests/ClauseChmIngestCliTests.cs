using CadAgent.Cli;
using CadAgent.Data.Clauses;

namespace CadAgent.Cli.Tests;

/// <summary>Task4 修复波：Finding1 = clause index 重建清 chm-source 防永久 stale；
/// Finding2 = chm-ingest 缺 standards-src / clause 缺子命令失败路径补 ClauseLog（「失败有据」）。</summary>
public class ClauseChmIngestCliTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cst-chm-cli-" + Guid.NewGuid().ToString("N"));
    private readonly string _proj, _agent;

    private const string ExtractionMd = @"
# 标准身份
| 项 | 值 |
|---|---|
| 标准号 | GB 50016-2014 |

## 3. 规则条文清单
| # | 条文 | 情态 | 逐字摘录（节选） | 机器可检解释 | 状态 |
|---|---|---|---|---|---|
| A1 | 1.0.1 | 必须 | ""示例条文"" | 解读 | TEXT |
";

    public ClauseChmIngestCliTests()
    {
        _proj = Path.Combine(_root, "proj");
        _agent = Path.Combine(_proj, ".cadagent");
        Directory.CreateDirectory(_agent);
    }

    public void Dispose()
    {
        ChmUnpacker.RunHhForTests = ChmUnpacker.DefaultRunHh;
        ChmUnpacker.PollIntervalForTests = TimeSpan.FromSeconds(2);
        try { Directory.Delete(_root, true); } catch { }
    }

    [Fact]
    public void ChmIngest_UsageGuard_NoArgs_Exit1()
    {
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "clause", "chm-ingest" }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("用法: clause chm-ingest", ew.ToString());
    }

    [Fact]
    public void ChmIngest_MissingChm_Exit1WithMessage()
    {
        string dir = Directory.CreateTempSubdirectory("cst-cli-").FullName;
        var sw = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "clause", "chm-ingest", Path.Combine(dir, "nope.chm"), "--project", dir }, sw, ew);
        Assert.Equal(1, rc);
        Assert.Contains("CHM", ew.ToString());
        Directory.Delete(dir, true);
    }

    // ===== Finding 1：clause index 重建清 chm-source 防永久 stale =====

    /// <summary>chm-ingest 落盘等价夹具（Build 含 chm 哈希 + Save + ChmSourceStore.Save）后跑纯
    /// `clause index` 重建：chm-source.json 必须被清除、stdout 有披露行、Current 自愈（Error==null）。</summary>
    [Fact]
    public void Index_Rebuild_ClearsChmSource_Discloses_AndSelfHeals()
    {
        string std = Path.Combine(_root, "standards-src"); Directory.CreateDirectory(std);
        File.WriteAllText(Path.Combine(std, "extraction-demo.md"), ExtractionMd);
        string projClauses = Path.Combine(_agent, "clauses-src"); Directory.CreateDirectory(projClauses);
        string unp = Path.Combine(_root, "unp"); Directory.CreateDirectory(unp);
        string chm = Path.Combine(_root, "fake.chm");
        File.WriteAllBytes(chm, System.Text.Encoding.ASCII.GetBytes("ITSF\0\0\0\0"));

        // 等价 chm-ingest 落盘结果（索引含 chm:fake.chm 哈希 + chm-source.json）
        var idx = ClauseIndexBuilder.Build(std, projClauses, new ChmIngestInput(unp, chm));
        ClauseIndexStore.Save(ClauseIndexStore.PathFor(_agent), idx);
        ChmSourceStore.Save(_agent, chm);
        Assert.Null(ClauseIndexStore.Current(_agent, std, projClauses).Error);   // 夹具自洽（重建前 fresh）

        var so = new StringWriter(); var se = new StringWriter();
        int rc = CommandRouter.Run(new[] { "clause", "index", "--project", _proj, "--standards", std }, so, se);
        Assert.Equal(0, rc);
        Assert.False(File.Exists(ChmSourceStore.PathFor(_agent)));                    // chm-source.json 已删
        Assert.Contains("chm-source 已清除", so.ToString());                            // stdout 披露行
        Assert.Null(ClauseIndexStore.Current(_agent, std, projClauses).Error);         // 自愈成功（不再永久 stale）
        string log = File.ReadAllText(ClauseLog.PathFor(_agent));
        Assert.Contains("\"code\":\"chm-source-cleared\"", log);                      // 裁定的 Warn 日志
        Assert.Contains("\"level\":\"Warn\"", log);
    }

    /// <summary>无 chm-source.json 时零变化：不删不写、stdout 无披露行。</summary>
    [Fact]
    public void Index_WithoutChmSource_NoDisclosureLine_BehaviorUnchanged()
    {
        string std = Path.Combine(_root, "standards-src"); Directory.CreateDirectory(std);
        File.WriteAllText(Path.Combine(std, "extraction-demo.md"), ExtractionMd);
        var so = new StringWriter(); var se = new StringWriter();
        int rc = CommandRouter.Run(new[] { "clause", "index", "--project", _proj, "--standards", std }, so, se);
        Assert.Equal(0, rc);
        Assert.Contains("entries", so.ToString());                 // 既有 JSON 摘要照旧
        Assert.DoesNotContain("chm-source 已清除", so.ToString());  // 无该文件时零披露
    }

    // ===== Finding 2：失败路径补 ClauseLog（「失败有据」），stdout/stderr 文案与退出码不变 =====

    /// <summary>clause 缺子命令 usage 守卫：exit 1 + 既有 stderr 文案不变 + ClauseLog(stage=usage)。</summary>
    [Fact]
    public void Clause_MissingSubcommand_LogsUsageError()
    {
        var so = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "clause", "--project", _proj }, so, ew);
        Assert.Equal(1, rc);
        Assert.Contains("clause 需要子命令", ew.ToString());          // 既有文案不变
        string log = File.ReadAllText(ClauseLog.PathFor(_agent));
        Assert.Contains("\"stage\":\"usage\"", log);
        Assert.Contains("\"code\":\"missing-subcommand\"", log);
        Assert.Contains("\"level\":\"Error\"", log);
    }

    /// <summary>chm-ingest 解包成功但缺 standards-src：exit 1 + 既有 stderr 文案不变 + ClauseLog(stage=config)。</summary>
    [Fact]
    public void ChmIngest_StandardsMissing_LogsConfigError()
    {
        string unp = Path.Combine(_root, "unp");                    // TEMP 为纯 ASCII，过 hh.exe ASCII 闸
        string chm = Path.Combine(_root, "fake.chm");
        File.WriteAllBytes(chm, System.Text.Encoding.ASCII.GetBytes("ITSF\0\0\0\0"));
        ChmUnpacker.PollIntervalForTests = TimeSpan.FromMilliseconds(5);
        ChmUnpacker.RunHhForTests = (dest, _) =>
        {
            File.WriteAllText(Path.Combine(dest, "a.htm"), "x");   // 有产物 → 文件数稳定轮询收敛
            return 0;
        };
        string cwd = Directory.GetCurrentDirectory();
        try
        {
            Directory.SetCurrentDirectory(@"C:\");                 // 向上查找必落空（C:\ 无 standards-src，父为 null）
            var so = new StringWriter(); var ew = new StringWriter();
            int rc = CommandRouter.Run(new[] { "clause", "chm-ingest", chm, "--unpack-dir", unp, "--project", _proj }, so, ew);
            Assert.Equal(1, rc);
            Assert.Contains("未找到 standards-src", ew.ToString()); // 既有文案不变
        }
        finally { Directory.SetCurrentDirectory(cwd); }
        string log = File.ReadAllText(ClauseLog.PathFor(_agent));
        Assert.Contains("\"stage\":\"config\"", log);
        Assert.Contains("\"code\":\"standards-missing\"", log);
        Assert.Contains("\"level\":\"Error\"", log);
    }

    // ===== 终审 C1：unpack 失败路径也清半成品（原先 return 1 在 try/finally 之前 → 失败产物滞留） =====

    /// <summary>keepUnpack=false 口径（无 --unpack-dir、无 --keep-unpack）：hh 起跑后失败留半成品 →
    /// 失败分支清理解包目录（默认临时目录），不留半成品；ClauseLog 照记 unpack-failed。</summary>
    [Fact]
    public void ChmIngest_HhFailure_CleansDefaultUnpackDir_NoHalfProducts()
    {
        string chm = Path.Combine(_root, "fake.chm");
        File.WriteAllBytes(chm, System.Text.Encoding.ASCII.GetBytes("ITSF\0\0\0\0"));
        ChmUnpacker.PollIntervalForTests = TimeSpan.FromMilliseconds(5);
        ChmUnpacker.RunHhForTests = (dest, _) =>
        {
            File.WriteAllText(Path.Combine(dest, "half.htm"), "x");   // hh 起跑后失败的半成品
            return 7;
        };
        string def = ChmUnpacker.DefaultUnpackDir()!;
        var so = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "clause", "chm-ingest", chm, "--project", _proj }, so, ew);
        Assert.Equal(1, rc);
        Assert.Contains("CHM 解包失败", ew.ToString());
        Assert.False(Directory.Exists(def));                          // 失败清理覆盖 unpack 失败分支
        string log = File.ReadAllText(ClauseLog.PathFor(_agent));
        Assert.Contains("\"code\":\"unpack-failed\"", log);
        Assert.Contains("\"level\":\"Error\"", log);
    }

    /// <summary>「不留半成品」压倒 keep：keep-unpack 只保成功产物——显式 --unpack-dir + --keep-unpack 时
    /// hh 起跑后失败的半成品同样清理（裁定 1 保证解包前目标目录为空，删除仅及本次 hh 半成品）。</summary>
    [Fact]
    public void ChmIngest_HhFailure_KeepUnpackOnlyPreservesSuccess_CleansHalfProducts()
    {
        string dest = Path.Combine(_root, "unp-keep");
        string chm = Path.Combine(_root, "fake2.chm");
        File.WriteAllBytes(chm, System.Text.Encoding.ASCII.GetBytes("ITSF\0\0\0\0"));
        ChmUnpacker.PollIntervalForTests = TimeSpan.FromMilliseconds(5);
        ChmUnpacker.RunHhForTests = (d, _) =>
        {
            File.WriteAllText(Path.Combine(d, "half.htm"), "x");
            return 7;
        };
        var so = new StringWriter(); var ew = new StringWriter();
        int rc = CommandRouter.Run(new[] { "clause", "chm-ingest", chm, "--unpack-dir", dest, "--keep-unpack", "--project", _proj }, so, ew);
        Assert.Equal(1, rc);
        Assert.False(Directory.Exists(dest));
    }
}
