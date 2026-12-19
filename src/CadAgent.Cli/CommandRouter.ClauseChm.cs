using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data.Clauses;

namespace CadAgent.Cli;

public static partial class CommandRouter
{
    /// <summary>clause chm-ingest &lt;chm&gt; [--unpack-dir &lt;ascii&gt;] [--keep-unpack]：解包→切分→并入索引→落盘→审计（spec §3/§5）。
    /// 未显式给 --unpack-dir 且无 --keep-unpack 时，成功后清理解包临时目录；解包失败（Ok=false）时
    /// 「不留半成品」压倒 keep：keep-unpack 只保成功产物——hh 起跑后失败/半成品一律清理（终审 C1 裁定文本）。
    /// 裁定1 已保证显式目标目录解包前为空，失败清理仅及本次 hh 半成品（UnpackDir=null 的用户既有内容不触碰）。</summary>
    private static int ClauseChmIngest(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3)
        {
            stderr.WriteLine("用法: clause chm-ingest <chm路径> [--unpack-dir <dir>] [--keep-unpack]");
            return 1;
        }
        string chm = positional[2];
        string? unpackDirOption = GetOption(args, "--unpack-dir");

        var unpack = ChmUnpacker.Unpack(chm, unpackDirOption);
        if (!unpack.Ok || unpack.UnpackDir is null)
        {
            ClauseLog.Write(agentDir, ClauseLogLevel.Error, "clause chm-ingest", "unpack", "unpack-failed",
                unpack.Error ?? "unknown", new { fileCount = unpack.FileCount });
            stderr.WriteLine($"CHM 解包失败: {unpack.Error}");
            // 终审 C1：unpack 失败分支同样落清理（原先 return 1 在 try/finally 之前 → 失败产物滞留）。
            // 「不留半成品」压倒 keep：keep-unpack 只保成功产物；UnpackDir 非 null 即本次 hh 起跑过，删的只是半成品。
            if (unpack.UnpackDir is not null)
                try { Directory.Delete(unpack.UnpackDir, recursive: true); } catch { }
            return 1;
        }
        ClauseLog.Write(agentDir, ClauseLogLevel.Info, "clause chm-ingest", "unpack", "ok", "解包完成",
            new { fileCount = unpack.FileCount });

        bool keepUnpack = unpackDirOption is not null || args.Contains("--keep-unpack");
        try
        {
            string? std = ResolveStandardsDir(args);
            if (std is null)
            {
                // 修复波 Finding2：失败有据——补 ClauseLog（stage=config），stdout/stderr 文案与退出码不变
                ClauseLog.Write(agentDir, ClauseLogLevel.Error, "clause chm-ingest", "config", "standards-missing", "未找到 standards-src");
                stderr.WriteLine("未找到 standards-src（可用 --standards <dir> 指定）");
                return 1;
            }
            ClauseIndex index;
            try { index = ClauseIndexBuilder.Build(std, ProjectClausesDir(agentDir), new ChmIngestInput(unpack.UnpackDir, chm)); }
            catch (Exception ex)
            {
                ClauseLog.Write(agentDir, ClauseLogLevel.Error, "clause chm-ingest", "segment", "build-failed", ex.Message);
                stderr.WriteLine($"索引构建失败: {ex.Message}");
                return 1;
            }
            string path = ClauseIndexStore.PathFor(agentDir);
            try
            {
                ClauseIndexStore.Save(path, index);          // 先落盘后审计
                ChmSourceStore.Save(agentDir, chm);
            }
            catch (Exception ex)
            {
                ClauseLog.Write(agentDir, ClauseLogLevel.Error, "clause chm-ingest", "save", "save-failed", ex.Message);
                stderr.WriteLine($"索引落盘失败: {ex.Message}");
                return 1;
            }

            using var audit = OpenAudit(agentDir);
            var op = Identity(agentDir).Current;
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "clause", "clause-chm-ingest", path,
                JsonSerializer.Serialize(new { entries = index.Entries.Count, skipped = index.Skipped.Count, sources = index.SourceHashes.Count }),
                "", "", "", ""));

            ClauseLog.Write(agentDir, ClauseLogLevel.Info, "clause chm-ingest", "segment", "ok", "入库完成",
                new { entries = index.Entries.Count, skipped = index.Skipped.Count });
            stdout.WriteLine(JsonSerializer.Serialize(new
            {
                entries = index.Entries.Count,
                verified = index.Entries.Count(e => e.Layer == ClauseLayer.Verified),
                raw = index.Entries.Count(e => e.Layer == ClauseLayer.Raw),
                skipped = index.Skipped.Count,
                sources = index.SourceHashes.Count,
            }, SemanticJsonOpts));
            foreach (var s in index.Skipped) stdout.WriteLine($"skip\t{s}");
            return 0;
        }
        finally
        {
            if (!keepUnpack)
                try { Directory.Delete(unpack.UnpackDir, recursive: true); } catch { }
        }
    }
}
