using System.Text.Json;
using CadAgent.Core;
using CadAgent.Data.Clauses;
using CadAgent.Llm;

namespace CadAgent.Cli;

/// <summary>
/// clause ingest（spec §4.3）：读 MinerU 配置/token → MinerU v4 解析 PDF → layout.json 落 standards-src
/// → 报告零条目/兜底；审计 clause-ingested。
/// 用法: clause ingest <pdf路径> --name <标准名> [--standards <目录>]
/// </summary>
public static partial class CommandRouter
{
    internal static Func<string, HttpMessageHandler?, IMineruClient>? MineruClientFactoryForTests;

    private static int ClauseIngest(string[] args, string[] positional, string agentDir, string session,
        TextWriter stdout, TextWriter stderr)
    {
        if (positional.Length < 3)
        {
            stderr.WriteLine("用法: clause ingest <pdf路径> --name <标准名> [--standards <目录>]");
            return 1;
        }
        string pdfPath = positional[2];
        string? name = GetOption(args, "--name");
        if (string.IsNullOrWhiteSpace(name)) { stderr.WriteLine("clause ingest 需要 --name <标准名>"); return 1; }
        if (!File.Exists(pdfPath)) { stderr.WriteLine($"PDF 不存在: {Path.GetFileName(pdfPath)}"); return 1; }
        string? standardsDir = ResolveStandardsDir(args);
        if (standardsDir is null) { stderr.WriteLine("未找到 standards-src（可用 --standards <dir> 指定）"); return 1; }

        var protector = new DpapiKeyProtector(Path.Combine(agentDir, "keys"));
        string? token = MineruToken.Resolve(protector);
        if (string.IsNullOrEmpty(token))
        {
            stderr.WriteLine("未配置 MinerU token（设置页→MinerU 或环境变量 MINERU_TOKEN）");
            return 1;
        }

        var options = MineruConfigStore.Load(agentDir);
        string layoutJson;
        try
        {
            IMineruClient client = MineruClientFactoryForTests?.Invoke(token, null) ?? new MineruClient(token);
            layoutJson = client.ExtractLayoutJsonAsync(Path.GetFileName(pdfPath), File.ReadAllBytes(pdfPath), options)
                .GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"MinerU 解析失败: {ex.Message}");
            return 1;
        }

        ClauseIngestResult result;
        try { result = ClauseIngestService.Write(standardsDir, name!, layoutJson, DateTimeOffset.Now); }
        catch (Exception ex) { stderr.WriteLine($"落盘失败: {ex.Message}"); return 1; }
        foreach (string w in result.Warnings) stderr.WriteLine(w);

        using (var audit = OpenAudit(agentDir))
        {
            var op = Identity(agentDir).Current;
            audit.Append(new AuditEntry(DateTimeOffset.UtcNow, op.Account, op.Role.ToString(), session,
                "clause", "clause-ingested", result.OutPath,
                JsonSerializer.Serialize(new
                {
                    file = Path.GetFileName(result.OutPath),
                    entries = result.EntryCount,
                    warnings = result.Warnings,
                }), "", "", "", ""));
        }
        stdout.WriteLine(JsonSerializer.Serialize(new
        {
            file = Path.GetFileName(result.OutPath),
            entries = result.EntryCount,
            warnings = result.Warnings,
        }, SemanticJsonOpts));
        return 0;
    }
}
