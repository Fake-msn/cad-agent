using System.Text;

namespace CadAgent.Data.Tests;

/// <summary>
/// 项3泛化 Task 6 §6.6：census 语料状态（语料 gated，缺失时 Skipped）。
/// 对 12 图逐图验证：
/// ① <c>Load</c> 成功并记录 <c>Unparsed.TotalCount</c>（含 sidecar 尽力写）；
/// ② 「二开移走源」：Green 图（census=0）经 v2 sidecar VerifiedEmpty 信任载入成功（免重读源，
///    R9 语义扩展）；Yellow 图（census&gt;0）经 sidecar persisted 恢复成功——两态 census 计数首开/二开一致；
/// ③ 只读项目目录（.cadagent 被占为文件）不阻断打开、sidecar 尽力写不抛（返回 false）。
/// Green→Yellow 迁移从已校验语料中选择真实 Yellow（Unparsed.TotalCount>0）；语料在场却无 Yellow 时显式失败，不 vacuous 跳过。
/// 逐图结果尽力写 <c>outputs/perf-baseline/generalization/census-corpus.md</c>。无计时断言。
/// </summary>
[Collection("ACadSharp IO")]
public class CensusCorpusTests
{
    [Trait("Category", "RealCorpus")]
    [SkippableFact]
    public void Census_CorpusStates_LoadReopenAndSidecarBestEffort()
    {
        Skip.If(CorpusTestLocator.Resolve() is null, "真实泛化语料未配置或不存在");
        CorpusTestLocator.EnsureValid();
        var drawings = CorpusTestLocator.Drawings();

        var failures = new List<string>();
        var table = new StringBuilder();
        table.AppendLine("# Task 6 §6.6 census 语料状态（逐图结果）");
        table.AppendLine();
        table.AppendLine($"生成：{DateTime.Now:yyyy-MM-dd HH:mm:ss}（CensusCorpusTests 运行随记）");
        table.AppendLine();
        table.AppendLine("| 图纸 | 顶层实体 | census TotalCount | sidecar Save | verifiedEmpty(二开) | 二开实体 | 判定 |");
        table.AppendLine("|---|---|---|---|---|---|---|");

        foreach (string path in drawings)
        {
            string rel = Path.GetRelativePath(CorpusTestLocator.Resolve()!, path).Replace('\\', '/');
            string project = Path.Combine(Path.GetTempPath(), "census-" + Guid.NewGuid().ToString("N"));
            string src = Path.Combine(project, Path.GetFileName(path));
            try
            {
                Directory.CreateDirectory(project);
                File.Copy(path, src);

                // ① 首开（物化 working + census 来自 DWG 通知通道）
                var session = DrawingSession.Load(src);
                int censusFirst = session.Unparsed.TotalCount;
                bool saved = UnparsedCensusStore.Save(project, src, session.Unparsed);

                // ② 移走源 → 二开（sidecar 信任路径）：指纹核验必须在源在场时完成——
                // LoadTrusted 需读源算 hash/size/mtime（源缺失→Empty+false，R9 fail-closed 是设计，
                // UnparsedCensusTrustTests.VerifiedEmpty_TrustedLoad_SourceDeleted 钉住同一时序）：
                // 先 LoadTrusted（源在）拿 persisted/verifiedEmpty，再移走源，最后 Load 信任载入。
                var persisted = UnparsedCensusStore.LoadTrusted(project, src, out bool verifiedEmpty);
                File.Move(src, src + ".moved");
                var reopen = DrawingSession.Load(src, persisted, verifiedEmpty);
                int censusSecond = reopen.Unparsed.TotalCount;

                bool ok = saved && censusSecond == censusFirst && reopen.Doc.Entities.Count == session.Doc.Entities.Count
                    && verifiedEmpty == (censusFirst == 0);
                table.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "| {0} | {1} | {2} | {3} | {4} | {5} | {6} |",
                    rel, session.Doc.Entities.Count, censusFirst, saved, verifiedEmpty,
                    reopen.Doc.Entities.Count, ok ? "OK" : "FAIL"));
                if (!ok)
                    failures.Add($"{rel}: census {censusFirst}->{censusSecond}, saved={saved}, verifiedEmpty={verifiedEmpty}");
            }
            catch (Exception ex)
            {
                table.AppendLine(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "| {0} | - | - | - | - | - | ERROR {1}: {2} |", rel, ex.GetType().Name, ex.Message));
                failures.Add($"{rel}: threw {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                try { Directory.Delete(project, recursive: true); }
                catch (IOException ex) { Console.WriteLine($"WARN temp cleanup failed: {project}: {ex.GetType().Name}: {ex.Message}"); }
            }
        }

        TryWrite("census-corpus.md", table.ToString());
        Assert.True(failures.Count == 0,
            $"census 语料状态失败 {failures.Count}/{drawings.Count} 图:\n" + string.Join("\n", failures));
    }

    [Trait("Category", "RealCorpus")]
    [SkippableFact]
    public void Census_GreenToYellowSourceReplacement_InvalidatesTrustAndRewritesSidecar()
    {
        Skip.If(CorpusTestLocator.Resolve() is null, "真实泛化语料未配置或不存在");
        CorpusTestLocator.EnsureValid();
        var drawings = CorpusTestLocator.Drawings();

        string? yellow = null;
        try
        {
            foreach (string candidate in drawings)
            {
                string copy = CopyToTemp(candidate);
                bool keep = false;
                try
                {
                    var probe = DrawingSession.Load(copy);
                    if (probe.Unparsed.TotalCount > 0) { yellow = copy; keep = true; break; }
                }
                finally { if (!keep) TryDeleteTree(Path.GetDirectoryName(copy)!); }
            }
            Assert.True(yellow is not null, "语料在场但无 Yellow（Unparsed.TotalCount>0）标本；Green→Yellow 迁移场景不可 vacuous 通过。");

            string? green = null;
            foreach (string candidate in drawings.Where(p => p.Contains("structure", StringComparison.OrdinalIgnoreCase)))
            {
                string copy = CopyToTemp(candidate);
                bool keep = false;
                try
                {
                    var probe = DrawingSession.Load(copy);
                    if (probe.Unparsed.TotalCount == 0) { green = copy; keep = true; break; }
                }
                finally { if (!keep) TryDeleteTree(Path.GetDirectoryName(copy)!); }
            }
            Assert.True(green is not null, "No Green structure specimen found; transition scenario requires one.");
            string project = Path.GetDirectoryName(green)!;
            string sidecar = Path.Combine(project, ".cadagent", "unparsed.json");
            try
            {
                var first = DrawingSession.Load(green);
                Assert.Equal(0, first.Unparsed.TotalCount);
                Assert.True(UnparsedCensusStore.Save(project, green, first.Unparsed));
                var trusted = UnparsedCensusStore.LoadTrusted(project, green, out bool before);
                Assert.True(before);
                Assert.Equal(0, trusted.TotalCount);

                File.Copy(yellow!, green, overwrite: true);
                var stale = UnparsedCensusStore.LoadTrusted(project, green, out bool after);
                Assert.False(after, "Replaced source must invalidate verifiedEmpty.");
                Assert.Equal(0, stale.TotalCount);
                var reopened = DrawingSession.Load(green, stale, after);
                Assert.True(reopened.Unparsed.TotalCount > 0, "Yellow source must rebuild non-empty census.");
                Assert.True(UnparsedCensusStore.Save(project, green, reopened.Unparsed));

                using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllText(sidecar));
                string newHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(green)));
                Assert.Equal(newHash, json.RootElement.GetProperty("SourceHash").GetString());
                Assert.False(json.RootElement.GetProperty("VerifiedEmpty").GetBoolean());
                Assert.NotEmpty(json.RootElement.GetProperty("Classes").EnumerateArray());
                Assert.True(UnparsedCensusStore.LoadTrusted(project, green, out bool verified).TotalCount > 0);
                Assert.False(verified);
            }
            finally { TryDeleteTree(project); }
        }
        finally { if (yellow is not null) TryDeleteTree(Path.GetDirectoryName(yellow)!); }
    }

    [Fact]
    public void Census_ForgedVerifiedEmptyWithNonEmptyClasses_FailsClosed()
    {
        string source = DxfFixture.CreateTempDxf(doc =>
            doc.Entities.Add(new ACadSharp.Entities.Line { StartPoint = new CSMath.XYZ(0, 0, 0), EndPoint = new CSMath.XYZ(10, 0, 0) }));
        string project = Path.Combine(Path.GetTempPath(), "forged-census-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(project);
        try
        {
            var census = new UnparsedCensus(new[] { new UnparsedClassBrief("TCH_FORGED", 1) });
            Assert.True(UnparsedCensusStore.Save(project, source, census));
            string sidecar = Path.Combine(project, ".cadagent", "unparsed.json");
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(sidecar))!;
            json["VerifiedEmpty"] = true;
            File.WriteAllText(sidecar, json.ToJsonString());

            var loaded = UnparsedCensusStore.LoadTrusted(project, source, out bool verifiedEmpty);
            Assert.False(verifiedEmpty);
            Assert.Equal(1, loaded.TotalCount);
        }
        finally
        {
            TryDeleteTree(project);
            File.Delete(source);
            File.Delete(source + ".working.dxf");
        }
    }

    /// <summary>brief 钉法：.cadagent 路径被文件占据（模拟只读项目目录，无需 ACL）→ Save 尽力写返回 false、不抛。</summary>
    [Trait("Category", "RealCorpus")]
    [SkippableFact]
    public void Load_WhenCadagentPathIsAFile_StillOpens()
    {
        Skip.If(CorpusTestLocator.Resolve() is null, "真实泛化语料未配置或不存在");
        CorpusTestLocator.EnsureValid();
        var drawings = CorpusTestLocator.Drawings();

        string project = Path.Combine(Path.GetTempPath(), "ro-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(project, ".cadagent"), "not a directory");
        string copy = CopyToTemp(drawings[0]);
        try
        {
            bool saved = UnparsedCensusStore.Save(project, copy, UnparsedCensus.Empty);
            Assert.False(saved); // 尽力写：目录不可用不抛、不阻断打开

            // 只读项目目录仍能加载（.cadagent 占位与会话载入正交：Load 不触碰项目目录）
            var session = DrawingSession.Load(copy);
            Assert.True(session.Doc.Entities.Count > 0);
            Assert.Null(Record.Exception(() => UnparsedCensusStore.Load(project, copy))); // 读侧同样不抛（降级 Empty）
        }
        finally
        {
            TryDeleteTree(Path.GetDirectoryName(copy)!);
            TryDeleteTree(project);
        }
    }

    private static string CopyToTemp(string source)
    {
        string dir = Path.Combine(Path.GetTempPath(), "corpus-case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string copy = Path.Combine(dir, Path.GetFileName(source));
        File.Copy(source, copy);
        return copy;
    }

    private static void TryDeleteTree(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch (IOException ex) { Console.WriteLine($"WARN temp cleanup failed: {dir}: {ex.GetType().Name}: {ex.Message}"); }
    }

    private static void TryWrite(string fileName, string content)
    {
        try
        {
            string outDir = Path.Combine(CorpusTestLocator.RepoRoot, "outputs", "perf-baseline", "generalization");
            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, fileName), content,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (IOException) { }
    }
}
