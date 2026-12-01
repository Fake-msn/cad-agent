using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CSMath;

namespace CadAgent.Acceptance.Tests;

/// <summary>
/// Task 6 合成 Green 夹具（spec §8.3）：临时目录内生成
/// <list type="bullet">
/// <item>标本 DXF：模型空间一条 Line，层 DIM_SYMB（约定库/别名均未覆盖 → 必然歧义，
/// 只能由 scenario.layerRules 显式裁定）；</item>
/// <item>最小 skill 包（仅 skill.yaml：不提供别名，避免与"显式层规则唯一来源"混淆）；</item>
/// <item>scenario JSON：Green/census=0 断言 + 唯一 layerRule + add-text 参数（x/y/height 为 JSON number）。</item>
/// </list>
/// Dispose 清理：先 ClearAllPools（WAL 句柄），再删工件目录/工作目录/本夹具根目录；
/// 清理失败吞 IOException/UnauthorizedAccessException（测试兜底，不掩盖断言失败）。
/// </summary>
public sealed class AcceptanceFixture : IDisposable
{
    private readonly List<string> _outputDirs = new();

    public string Root { get; }
    public string SpecimenPath { get; }
    public string SpecimenSha256 { get; }

    public AcceptanceFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "acceptance-green-fixture-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(Root, "specimen"));
        Directory.CreateDirectory(Path.Combine(Root, "skills", "pkg"));
        File.WriteAllText(
            Path.Combine(Root, "skills", "pkg", "skill.yaml"),
            "name: green-fixture\nversion: \"1.0.0\"\n",
            new UTF8Encoding(false));

        SpecimenPath = Path.Combine(Root, "specimen", "synthetic-green.dxf");
        CreateSyntheticDrawing(SpecimenPath);
        SpecimenSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(SpecimenPath)));
    }

    /// <summary>独立的报告输出目录（不存在；由 GreenRunner 创建）。Dispose 时一并清理。</summary>
    public string NewOutputDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "acceptance-green-" + Guid.NewGuid().ToString("N"));
        _outputDirs.Add(dir);
        return dir;
    }

    /// <summary>写 scenario.json（可覆盖 sha / 变体）。默认 sha 为标本真实 SHA256。</summary>
    public string WriteScenario(string? sha256 = null, Action<JsonObject>? mutate = null)
    {
        JsonObject node = Template(sha256 ?? SpecimenSha256);
        mutate?.Invoke(node);
        string path = Path.Combine(Root, "scenario.json");
        File.WriteAllText(
            path,
            node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }),
            new UTF8Encoding(false));
        return path;
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (string dir in _outputDirs)
        {
            TryDeleteDirectory(dir);
        }

        TryDeleteDirectory(Root);
    }

    private static void CreateSyntheticDrawing(string path)
    {
        var document = new CadDocument();
        var layer = new Layer("DIM_SYMB");
        document.Layers.Add(layer);
        document.Entities.Add(new Line
        {
            StartPoint = (XYZ)new XY(0, 0),
            EndPoint = (XYZ)new XY(100, 0),
            Layer = layer
        });
        using FileStream stream = File.Create(path);
        DxfWriter.Write(stream, document);
    }

    private static JsonObject Template(string sha256) => new()
    {
        ["schemaVersion"] = 1,
        ["specimen"] = new JsonObject
        {
            ["relativePath"] = "specimen/synthetic-green.dxf",
            ["sha256"] = sha256,
            ["expectedGate"] = "Green",
            ["expectedCensusTotal"] = 0
        },
        ["autoAdjudication"] = new JsonObject
        {
            ["enabled"] = true,
            ["scope"] = "isolated-copy",
            ["layerPolicy"] = "unique-deterministic",
            ["blockPolicy"] = "unique-deterministic",
            ["allowProductionWrites"] = false
        },
        ["skillDirs"] = new JsonArray("skills/pkg"),
        ["layerRules"] = new JsonArray(new JsonObject
        {
            ["layer"] = "DIM_SYMB",
            ["class"] = "Annotation"
        }),
        ["transaction"] = new JsonObject
        {
            ["kind"] = "add-text",
            ["params"] = new JsonObject
            {
                ["x"] = 0,
                ["y"] = 0,
                ["text"] = "验收闭环",
                ["height"] = 350,
                ["layer"] = "DIM_SYMB"
            }
        },
        ["assertions"] = new JsonObject
        {
            ["requireMappedLayersAtLeast"] = 1,
            ["requireMappedBlocksAtLeast"] = 0,
            ["requireNoAmbiguousItems"] = true,
            ["requireAuditChain"] = true,
            ["requireRollbackHash"] = true,
            ["requireSourceBytesUnchanged"] = true
        }
    };

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
