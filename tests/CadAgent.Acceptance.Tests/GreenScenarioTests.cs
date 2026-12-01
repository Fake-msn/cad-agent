using System.Text.Json;
using System.Text.Json.Nodes;
using CadAgent.Acceptance;
using CadAgent.Core;

namespace CadAgent.Acceptance.Tests;

/// <summary>
/// Task 5：Green scenario 的加载与 fail-closed 校验（spec §8.3）。
/// 校验口径以任务简报为准：schemaVersion==1、expectedGate=="Green"、expectedCensusTotal==0；
/// autoAdjudication 必须是 isolated-copy/unique-deterministic/禁止生产写入；
/// skillDirs 相对 scenario 文件解析且每个目录可被 SkillLoader 加载；
/// layerRules 层名唯一且 class 是已定义的非 Unknown 枚举名；transaction 必须 add-text 且齐全五参。
/// 任何不满足 → Validate 返回错误、Load 抛 InvalidDataException（不静默降级）。
/// </summary>
public sealed class GreenScenarioTests : IDisposable
{
    private const string SpecimenSha = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "acceptance-green-scenario-" + Guid.NewGuid().ToString("N"));

    public GreenScenarioTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "skills", "pkg", "symbols"));
        File.WriteAllText(Path.Combine(_root, "skills", "pkg", "skill.yaml"), "name: test-pkg\nversion: \"1.0.0\"\n");
        File.WriteAllText(Path.Combine(_root, "skills", "pkg", "symbols", "symbols.yaml"),
            "symbols:\n  - { name: SYM, file: sym.dxf, class: Annotation, description: 夹具 }\n");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException) { }
    }

    [Fact]
    public void Load_ValidScenario_ResolvesSkillDirsAndRoundTrips()
    {
        string path = WriteScenario();

        Assert.Empty(GreenScenarioService.Validate(path));
        GreenScenario scenario = GreenScenarioService.Load(path);

        Assert.Equal(1, scenario.SchemaVersion);
        Assert.Equal("16#1116_t3.dwg", scenario.Specimen.RelativePath);
        Assert.Equal(SpecimenSha, scenario.Specimen.Sha256);
        Assert.Equal("Green", scenario.Specimen.ExpectedGate);
        Assert.Equal(0, scenario.Specimen.ExpectedCensusTotal);
        Assert.True(scenario.AutoAdjudication.Enabled);
        Assert.Equal("isolated-copy", scenario.AutoAdjudication.Scope);
        Assert.Equal("unique-deterministic", scenario.AutoAdjudication.LayerPolicy);
        Assert.Equal("unique-deterministic", scenario.AutoAdjudication.BlockPolicy);
        Assert.False(scenario.AutoAdjudication.AllowProductionWrites);

        string skillDir = Assert.Single(scenario.SkillDirs);
        Assert.True(Path.IsPathRooted(skillDir));
        Assert.Equal(Path.GetFullPath(Path.Combine(_root, "skills", "pkg")), skillDir);
        Assert.True(Directory.Exists(skillDir));

        var rule = Assert.Single(scenario.LayerRules);
        Assert.Equal("DIM_SYMB", rule.Layer);
        Assert.Equal(SemanticClass.Annotation, rule.Class);

        Assert.Equal("add-text", scenario.Transaction.Kind);
        Assert.Equal("0", scenario.Transaction.Params["x"]);
        Assert.Equal("0", scenario.Transaction.Params["y"]);
        Assert.Equal("验收闭环", scenario.Transaction.Params["text"]);
        Assert.Equal("350", scenario.Transaction.Params["height"]);
        Assert.Equal("DIM_SYMB", scenario.Transaction.Params["layer"]);

        Assert.Equal(1, scenario.Assertions.RequireMappedLayersAtLeast);
        Assert.Equal(0, scenario.Assertions.RequireMappedBlocksAtLeast);
        Assert.True(scenario.Assertions.RequireNoAmbiguousItems);
        Assert.True(scenario.Assertions.RequireAuditChain);
        Assert.True(scenario.Assertions.RequireRollbackHash);
        Assert.True(scenario.Assertions.RequireSourceBytesUnchanged);
    }

    [Theory]
    [InlineData("schema-version")]
    [InlineData("gate")]
    [InlineData("census")]
    [InlineData("auto-disabled")]
    [InlineData("scope")]
    [InlineData("production-writes")]
    [InlineData("layer-policy")]
    [InlineData("block-policy")]
    [InlineData("duplicate-rule")]
    [InlineData("empty-layer")]
    [InlineData("unknown-class")]
    [InlineData("illegal-class")]
    [InlineData("numeric-class")]
    [InlineData("tx-kind")]
    [InlineData("missing-param")]
    [InlineData("skill-dir-missing")]
    [InlineData("skill-dir-invalid")]
    [InlineData("sha")]
    [InlineData("relative-path")]
    [InlineData("unknown-property")]
    [InlineData("missing-section")]
    public void Load_InvalidScenario_FailsClosed(string mutation)
    {
        string path = WriteScenario(node => Mutate(node, mutation));

        Assert.NotEmpty(GreenScenarioService.Validate(path));
        var error = Assert.Throws<InvalidDataException>(() => GreenScenarioService.Load(path));
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public void Load_MissingScenarioFile_FailsClosed()
    {
        string path = Path.Combine(_root, "absent.json");
        Assert.NotEmpty(GreenScenarioService.Validate(path));
        Assert.Throws<InvalidDataException>(() => GreenScenarioService.Load(path));
    }

    [Fact]
    public void SchemaFile_PinsCamelCaseContractAndStrictness()
    {
        string schemaPath = Path.Combine(
            LocateRepositoryRoot(), "tools", "CadAgent.Acceptance", "schemas", "green-scenario-v1.schema.json");
        Assert.True(File.Exists(schemaPath), schemaPath);

        using JsonDocument schema = JsonDocument.Parse(File.ReadAllText(schemaPath));
        JsonElement root = schema.RootElement;
        Assert.False(root.GetProperty("additionalProperties").GetBoolean());
        var required = root.GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Contains("schemaVersion", required);
        Assert.Contains("specimen", required);
        Assert.Contains("autoAdjudication", required);
        Assert.Contains("skillDirs", required);
        Assert.Contains("layerRules", required);
        Assert.Contains("transaction", required);
        Assert.Contains("assertions", required);
        Assert.Equal(1, root.GetProperty("properties").GetProperty("schemaVersion").GetProperty("const").GetInt32());

        var autoRequired = root.GetProperty("properties").GetProperty("autoAdjudication")
            .GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Contains("allowProductionWrites", autoRequired);
        var txRequired = root.GetProperty("properties").GetProperty("transaction")
            .GetProperty("required").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Contains("kind", txRequired);
        Assert.Contains("params", txRequired);
    }

    private void Mutate(JsonObject node, string mutation)
    {
        switch (mutation)
        {
            case "schema-version":
                node["schemaVersion"] = 2;
                break;
            case "gate":
                node["specimen"]!["expectedGate"] = "Yellow";
                break;
            case "census":
                node["specimen"]!["expectedCensusTotal"] = 1;
                break;
            case "auto-disabled":
                node["autoAdjudication"]!["enabled"] = false;
                break;
            case "scope":
                node["autoAdjudication"]!["scope"] = "production";
                break;
            case "production-writes":
                node["autoAdjudication"]!["allowProductionWrites"] = true;
                break;
            case "layer-policy":
                node["autoAdjudication"]!["layerPolicy"] = "name-hint";
                break;
            case "block-policy":
                node["autoAdjudication"]!["blockPolicy"] = "nearest";
                break;
            case "duplicate-rule":
                node["layerRules"] = new JsonArray(
                    new JsonObject { ["layer"] = "DIM_SYMB", ["class"] = "Annotation" },
                    new JsonObject { ["layer"] = "dim_symb", ["class"] = "Annotation" });
                break;
            case "empty-layer":
                node["layerRules"] = new JsonArray(new JsonObject { ["layer"] = " ", ["class"] = "Annotation" });
                break;
            case "unknown-class":
                node["layerRules"] = new JsonArray(new JsonObject { ["layer"] = "DIM_SYMB", ["class"] = "Unknown" });
                break;
            case "illegal-class":
                node["layerRules"] = new JsonArray(new JsonObject { ["layer"] = "DIM_SYMB", ["class"] = "NotAClass" });
                break;
            case "numeric-class":
                node["layerRules"] = new JsonArray(new JsonObject { ["layer"] = "DIM_SYMB", ["class"] = "5" });
                break;
            case "tx-kind":
                node["transaction"]!["kind"] = "move";
                break;
            case "missing-param":
                ((JsonObject)node["transaction"]!["params"]!).Remove("height");
                break;
            case "skill-dir-missing":
                node["skillDirs"] = new JsonArray("skills/absent");
                break;
            case "skill-dir-invalid":
                Directory.CreateDirectory(Path.Combine(_root, "skills", "bare"));
                node["skillDirs"] = new JsonArray("skills/bare");
                break;
            case "sha":
                node["specimen"]!["sha256"] = new string('A', 63);
                break;
            case "relative-path":
                node["specimen"]!["relativePath"] = "  ";
                break;
            case "unknown-property":
                node["autoConfirm"] = true;
                break;
            case "missing-section":
                node.Remove("assertions");
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(mutation), mutation, null);
        }
    }

    private string WriteScenario(Action<JsonObject>? mutate = null)
    {
        var node = JsonNode.Parse(Template)!.AsObject();
        mutate?.Invoke(node);
        string path = Path.Combine(_root, "scenario.json");
        File.WriteAllText(path, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return path;
    }

    private static string LocateRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CadAgent.sln"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("未找到仓库根（CadAgent.sln）。");
    }

    private const string Template = """
        {
          "schemaVersion": 1,
          "specimen": {
            "relativePath": "16#1116_t3.dwg",
            "sha256": "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA",
            "expectedGate": "Green",
            "expectedCensusTotal": 0
          },
          "autoAdjudication": {
            "enabled": true,
            "scope": "isolated-copy",
            "layerPolicy": "unique-deterministic",
            "blockPolicy": "unique-deterministic",
            "allowProductionWrites": false
          },
          "skillDirs": ["skills/pkg"],
          "layerRules": [
            { "layer": "DIM_SYMB", "class": "Annotation" }
          ],
          "transaction": {
            "kind": "add-text",
            "params": { "x": 0, "y": 0, "text": "验收闭环", "height": 350, "layer": "DIM_SYMB" }
          },
          "assertions": {
            "requireMappedLayersAtLeast": 1,
            "requireMappedBlocksAtLeast": 0,
            "requireNoAmbiguousItems": true,
            "requireAuditChain": true,
            "requireRollbackHash": true,
            "requireSourceBytesUnchanged": true
          }
        }
        """;
}
