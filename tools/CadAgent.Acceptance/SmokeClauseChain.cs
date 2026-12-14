using System.Security.Cryptography;
using System.Text.Json;

namespace CadAgent.Acceptance;

/// <summary>
/// 切片#3：条款链 smoke（clause index→search→verify）。合成夹具：临时 standards 目录
/// （extraction md 已核验层 + MinerU JSON 原始层）。断言：索引条目数≥2、检索命中已核验条款 Id、
/// verify 逐字回指通过。CLI 需显式 --standards（不依赖 CWD）。
/// </summary>
internal static class SmokeClauseChain
{
    private const string ExtractionMd = """
        ## 1. 标准身份

        | 项 | 值 | 依据 |
        |---|---|---|
        | 源文件 | `standards-src/MinerU_建筑电气制图标准__20261120133023.json` | 源文件名 |
        | 标准号/年份 | **转换件内不存在** ⚠ | checks.txt |

        ## 3. 规则条文清单

        | # | 条文 | 情态 | 逐字摘录（节选） | 机器可检解释 | 状态 |
        |---|---|---|---|---|---|
        | A1 | 3.1.1（JSON页7/正文p4） | 应 | "图线宽度应根据图纸类型选用" | 基准线宽 | TEXT |
        """;

    private const string MinerUJson = """
        { "pdf_info": [ { "page_idx": 6, "para_blocks": [
          { "type": "title", "lines": [ { "spans": [ { "content": "3.1 图线" } ] } ] },
          { "type": "text",  "lines": [ { "spans": [ { "content": "图线宽度应根据图纸类型选用" } ] } ] } ] } ] }
        """;

    internal static void Run(List<AcceptanceCase> cases, string tempRoot, string projectDir)
    {
        string std = Path.Combine(tempRoot, "clause-standards");
        Directory.CreateDirectory(std);
        File.WriteAllText(Path.Combine(std, "extraction-electrical.md"), ExtractionMd);
        File.WriteAllText(Path.Combine(std, "MinerU_建筑电气制图标准__20261120133023.json"), MinerUJson);
        string sha = Sha256File(Path.Combine(std, "extraction-electrical.md"));

        SmokeRunner.ExecuteCase(cases, "clause-index", sha, tempRoot,
            () => CliRunner.Run(projectDir, "clause", "index", "--standards", std),
            r => JsonInt(r, "entries") >= 2 ? null : $"索引条目数={JsonInt(r, "entries")}（期望 ≥2）");
        if (Failed(cases, "clause-index")) return;

        SmokeRunner.ExecuteCase(cases, "clause-search", sha, tempRoot,
            () => CliRunner.Run(projectDir, "clause", "search", "线宽", "--standards", std, "--json"),
            r => r.Stdout.Contains("MinerU_建筑电气制图标准#3.1.1", StringComparison.Ordinal)
                ? null : "检索未命中已核验条款 #3.1.1");
        if (Failed(cases, "clause-search")) return;

        SmokeRunner.ExecuteCase(cases, "clause-verify", sha, tempRoot,
            () => CliRunner.Run(projectDir, "clause", "verify",
                "MinerU_建筑电气制图标准#3.1.1", "--standards", std),
            r => r.Stdout.Contains("核验通过", StringComparison.Ordinal) ? null : "verify 未通过");
        if (Failed(cases, "clause-verify")) return;

        // 常驻负路径（R7 索引侧变异固化）：篡改已建索引摘录后 verify 必须拒绝（exit≠0）。
        // 反相包装把「正确拒绝」记 Passed、「错误放行」记 Failed——防"短路核验+照打通过"假绿，
        // 与 #7 Verify_TamperedText_FailsExitOne 同机制（同对象/同分支/同观察）。
        SmokeRunner.ExecuteCase(cases, "clause-verify-tampered", sha, tempRoot,
            () =>
            {
                string idxPath = Path.Combine(projectDir, ".cadagent", "clause-index.json");
                const string raw = "图线宽度应根据图纸类型选用";
                // 字面替换须同时命中原始与 \uXXXX 转义两种落盘形态（JsonSerializer 默认转义非 ASCII）。
                string escaped = JsonSerializer.Serialize(raw).Trim('"');
                string json = File.ReadAllText(idxPath);
                json = json.Replace(escaped, "篡改后的文本").Replace(raw, "篡改后的文本");
                File.WriteAllText(idxPath, json);
                var r = CliRunner.Run(projectDir, "clause", "verify",
                    "MinerU_建筑电气制图标准#3.1.1", "--standards", std);
                return r.ExitCode != 0
                    ? new CliResult(0, "verify correctly rejected tampered index", r.Stderr)
                    : new CliResult(1, r.Stdout, "verify wrongly accepted tampered index");
            });
    }

    private static bool Failed(List<AcceptanceCase> cases, string id) =>
        cases.Any(c => c.Id == id && c.Status != CaseStatus.Passed);

    /// <summary>取 stdout 末条 JSON 消息按 JSON 解析。
    /// 形状适配（断言口径不动）：CLI 语义族 stdout 为 WriteIndented 多行 JSON
    /// （CommandRouter.SemanticJsonOpts，切片#1 起的 stdout 契约）——brief 原「末个非空行」
    /// 只适配单行 JSON（缩进 JSON 的末行是「}」）。此处沿用 Task 3 SmokeLightingChain.LastJson
    /// 的「从末个 '{' 回溯定位消息起点严格解析」写法（R6）：断言仍为 JSON 取值比较（防缩进/子串假绿）。</summary>
    private static JsonElement LastJson(CliResult r)
    {
        // clause index 可能在 JSON 之后输出 skip 行（非 JSON 行不参与回溯，防全解析失败误导报错）。
        string stdout = string.Join('\n', r.Stdout.Split('\n')
            .Where(l => !l.StartsWith("skip\t", StringComparison.Ordinal)));
        for (int i = stdout.LastIndexOf('{'); i >= 0; i = i > 0 ? stdout.LastIndexOf('{', i - 1) : -1)
        {
            try
            {
                return JsonDocument.Parse(stdout[i..]).RootElement.Clone();
            }
            catch (JsonException)
            {
                // 嵌套 '{' 或残片起点——继续向前找消息起点。
            }
        }
        return JsonDocument.Parse(stdout).RootElement.Clone(); // 无可用消息：让解析错误如实上抛
    }

    private static int JsonInt(CliResult r, string name) => LastJson(r).GetProperty(name).GetInt32();

    private static string Sha256File(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
