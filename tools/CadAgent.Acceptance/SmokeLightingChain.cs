using System.Security.Cryptography;
using System.Text.Json;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Core;

namespace CadAgent.Acceptance;

/// <summary>
/// 切片#3：布灯链 smoke（propose→confirm→write）。合成夹具：含 LAMP 块的 DXF + 预置已确认房间 overlay
/// + 项目级 grid 规则。断言：提案 1 个、确认置 Confirmed、写图后 Insert 数=4（6000×6000 房间/3000 间距=2×2）。
/// </summary>
internal static class SmokeLightingChain
{
    private const string GridYaml = """
        id: grid-default
        source:
          standard: project-local
          clause: slice-1-default
          excerpt: 验收合成网格，非规范条文
          verification: pending-original
        force: recommended
        severity: low
        check:
          type: lighting-grid
          params:
            spacingMm: 3000
            block: LAMP
        """;

    internal static void Run(List<AcceptanceCase> cases, string tempRoot, string projectDir)
    {
        string drawingPath = Path.Combine(projectDir, "lighting.dxf");
        CreateFixture(drawingPath);
        string sha = Sha256File(drawingPath);

        string agentDir = Path.Combine(projectDir, ".cadagent");
        Directory.CreateDirectory(Path.Combine(agentDir, "rules"));
        File.WriteAllText(Path.Combine(agentDir, "rules", "grid.yaml"), GridYaml);
        SeedOverlay(agentDir);

        SmokeRunner.ExecuteCase(cases, "lighting-propose", sha, tempRoot,
            () => CliRunner.Run(projectDir, "lighting", "propose"),
            r => JsonInt(r, "proposed") == 1 ? null : $"propose 产出提案数={JsonInt(r, "proposed")}（期望 1）");
        if (Failed(cases, "lighting-propose")) return;

        SmokeRunner.ExecuteCase(cases, "lighting-confirm", sha, tempRoot,
            () => CliRunner.Run(projectDir, "lighting", "confirm", "--room", "room-1"),
            r => JsonStr(r, "status") == "Confirmed" ? null : $"confirm 后 status={JsonStr(r, "status")}（期望 Confirmed）");
        if (Failed(cases, "lighting-confirm")) return;

        SmokeRunner.ExecuteCase(cases, "lighting-write", sha, tempRoot,
            () => CliRunner.Run(projectDir, "lighting", "write", "--drawing", drawingPath),
            _ =>
            {
                int inserts = CountInserts(drawingPath);
                return inserts == 4 ? null : $"写图后 Insert 数={inserts}（期望 4）";
            });
    }

    private static bool Failed(List<AcceptanceCase> cases, string id) =>
        cases.Any(c => c.Id == id && c.Status != CaseStatus.Passed);

    /// <summary>取 stdout 末条 JSON 消息按 JSON 解析（propose 可能先输出 skip 行）。
    /// 形状适配（断言口径不动）：CLI 语义族 stdout 为 WriteIndented 多行 JSON
    /// （CommandRouter.SemanticJsonOpts，切片#1 起的 stdout 契约）——brief 原「末个非空行」
    /// 只适配单行 JSON（缩进 JSON 的末行是「}」）。此处定位末条 JSON 消息起点后严格解析：
    /// 断言仍为 JSON 取值比较（防缩进/子串匹配的假绿）。</summary>
    private static JsonElement LastJson(CliResult r)
    {
        // propose 可能在 JSON 之后/之前输出 skip 行（非 JSON 行不参与回溯，防全解析失败误导报错）。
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

    private static string JsonStr(CliResult r, string name) => LastJson(r).GetProperty(name).GetString() ?? "";

    private static void CreateFixture(string path)
    {
        // 照 SmokeRunner.CreateSyntheticDrawing 的 ACadSharp 用法写：建 CadDocument + BlockRecord("LAMP")，
        // 用 DxfWriter 落盘（块内可放一个 Circle 以免空块被写器丢弃；形状不参与断言）。
        var doc = new CadDocument();
        var block = new BlockRecord("LAMP");
        doc.BlockRecords.Add(block);
        block.Entities.Add(new Circle { Center = new CSMath.XYZ(0, 0, 0), Radius = 50 });
        using var fs = File.Create(path);
        DxfWriter.Write(fs, doc);
    }

    private static void SeedOverlay(string agentDir)
    {
        var overlay = new SemanticOverlay();
        overlay.UpsertRoomCandidate(new RoomCandidate(
            "room-1", "商铺", "S0",
            new[] { 0d, 0, 6000, 0, 6000, 6000, 0, 6000 },
            new InscribeRect(0, 0, 6000, 6000),
            36, 0.75, Provenance.GeometryInference,
            Array.Empty<string>(), RoomCandidateFlags.None, "poly-1",
            true, "acceptance", DateTimeOffset.UtcNow));
        overlay.Save(Path.Combine(agentDir, "semantic.json"));
    }

    private static int CountInserts(string path)
    {
        // 写回读回数 Insert：写图点位数断言（==4）的判别来源，防"命令退出 0 但没写图"假绿。
        using var reader = new DxfReader(path);
        return reader.Read().Entities.OfType<Insert>().Count();
    }

    private static string Sha256File(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
