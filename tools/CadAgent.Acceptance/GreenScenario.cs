using System.Text.Json;
using System.Text.Json.Serialization;
using CadAgent.Core;

namespace CadAgent.Acceptance;

/// <summary>显式层规则：层名 → 语义类别。Green 自动裁定的唯一候选来源（spec §8.3.4）。</summary>
public sealed record GreenLayerRule(string Layer, SemanticClass Class);

/// <summary>标本身份：相对 specimen-root 的路径 + SHA256 + 预期闸口/census（Green 场景硬约束）。</summary>
public sealed record GreenSpecimen(string RelativePath, string Sha256, string ExpectedGate, int ExpectedCensusTotal);

/// <summary>
/// 自动裁定开关与策略（spec §8.3.4）：只允许隔离副本（isolated-copy）、
/// 只接受唯一确定性（unique-deterministic），并显式禁止生产写入。
/// </summary>
public sealed record GreenAutoAdjudication(bool Enabled, string Scope, string LayerPolicy, string BlockPolicy,
    bool AllowProductionWrites);

/// <summary>最小闭环事务（当前仅 add-text）；Params 为字符串化参数（JSON 数值按原文保留）。</summary>
public sealed record GreenTransaction(string Kind, IReadOnlyDictionary<string, string> Params);

/// <summary>Green 场景断言阈值（Task 6 消费：映射数下限/零歧义/审计链/回滚哈希/源字节不变）。</summary>
public sealed record GreenAssertions(int RequireMappedLayersAtLeast, int RequireMappedBlocksAtLeast,
    bool RequireNoAmbiguousItems, bool RequireAuditChain, bool RequireRollbackHash, bool RequireSourceBytesUnchanged);

/// <summary>
/// Green 场景（green-scenario-v1.schema.json 的运行时投影）。SkillDirs 在加载时
/// 相对 scenario 文件解析为绝对路径；LayerRules 为层名（大小写不敏感唯一）→ 类别。
/// 构造后不可变；越权/降级配置一律在校验期拒绝（不静默降级）。
/// </summary>
public sealed record GreenScenario(int SchemaVersion, GreenSpecimen Specimen,
    GreenAutoAdjudication AutoAdjudication, IReadOnlyList<string> SkillDirs,
    IReadOnlyList<GreenLayerRule> LayerRules, GreenTransaction Transaction, GreenAssertions Assertions);

/// <summary>
/// green-scenario-v1 加载器（spec §8.3 输入）。校验清单以任务简报为准：
/// schemaVersion==1、expectedGate=="Green"、expectedCensusTotal==0；
/// autoAdjudication.enabled、scope=="isolated-copy"、allowProductionWrites==false、
/// layerPolicy/blockPolicy=="unique-deterministic"；skillDirs 相对 scenario 文件解析且
/// 每个目录可被 <see cref="SkillLoader"/> 加载；layerRules 层名唯一且 class 为已定义非 Unknown
/// 的枚举名（全数字串拒绝，镜像 SkillLoader 符号校验）；transaction 必须 add-text 且含
/// x/y/text/height/layer 五参。任何不满足 → 错误清单非空 / Load 抛 InvalidDataException。
/// JSON 严格：未知成员拒绝（UnmappedMemberHandling.Disallow），与 corpus-manifest 同口径。
/// </summary>
public static class GreenScenarioService
{
    private const int SupportedSchemaVersion = 1;
    private const string RequiredGate = "Green";
    private const string IsolatedScope = "isolated-copy";
    private const string UniqueDeterministic = "unique-deterministic";
    private const string RequiredTransactionKind = "add-text";
    private const int Sha256HexLength = 64;

    private static readonly string[] RequiredTransactionParams = { "x", "y", "text", "height", "layer" };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    /// <summary>校验不通过即抛 InvalidDataException（消息含全部错误）。</summary>
    public static GreenScenario Load(string scenarioPath)
    {
        if (TryLoad(scenarioPath, out GreenScenario? scenario, out IReadOnlyList<string> errors))
            return scenario!;
        throw new InvalidDataException("Green scenario 校验失败: " + string.Join("; ", errors));
    }

    /// <summary>返回错误清单（空=通过）；不做任何写入，供 CLI/测试先行探测。</summary>
    public static IReadOnlyList<string> Validate(string scenarioPath) =>
        TryLoad(scenarioPath, out _, out IReadOnlyList<string> errors) ? Array.Empty<string>() : errors;

    private static bool TryLoad(string scenarioPath, out GreenScenario? scenario, out IReadOnlyList<string> errors)
    {
        scenario = null;
        var found = new List<string>();

        if (string.IsNullOrWhiteSpace(scenarioPath))
        {
            errors = new[] { "scenario 路径不得为空。" };
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(scenarioPath);
        }
        catch (Exception ex)
        {
            errors = new[] { $"scenario 路径非法: {ex.Message}" };
            return false;
        }

        if (!File.Exists(fullPath))
        {
            errors = new[] { $"scenario 文件不存在: {Path.GetFileName(fullPath)}" };
            return false;
        }

        string json;
        try
        {
            json = File.ReadAllText(fullPath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            errors = new[] { $"scenario 文件不可读: {Path.GetFileName(fullPath)}: {ex.Message}" };
            return false;
        }

        ScenarioDto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<ScenarioDto>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            errors = new[] { $"scenario JSON 非法: {ex.Message}" };
            return false;
        }

        if (dto is null)
        {
            errors = new[] { "scenario JSON 为空。" };
            return false;
        }

        string scenarioDir = Path.GetDirectoryName(fullPath)!;
        ValidateDto(dto, scenarioDir, found);
        if (found.Count > 0)
        {
            errors = found;
            return false;
        }

        scenario = new GreenScenario(
            dto.SchemaVersion!.Value,
            new GreenSpecimen(dto.Specimen!.RelativePath!, dto.Specimen.Sha256!, dto.Specimen.ExpectedGate!,
                dto.Specimen.ExpectedCensusTotal!.Value),
            new GreenAutoAdjudication(dto.AutoAdjudication!.Enabled!.Value, dto.AutoAdjudication.Scope!,
                dto.AutoAdjudication.LayerPolicy!, dto.AutoAdjudication.BlockPolicy!,
                dto.AutoAdjudication.AllowProductionWrites!.Value),
            ResolveSkillDirs(dto.SkillDirs!, scenarioDir),
            BuildLayerRules(dto.LayerRules!),
            new GreenTransaction(dto.Transaction!.Kind!,
                dto.Transaction.Params!.ToDictionary(kv => kv.Key, kv => ParamText(kv.Value), StringComparer.Ordinal)),
            new GreenAssertions(
                dto.Assertions!.RequireMappedLayersAtLeast!.Value,
                dto.Assertions.RequireMappedBlocksAtLeast!.Value,
                dto.Assertions.RequireNoAmbiguousItems!.Value,
                dto.Assertions.RequireAuditChain!.Value,
                dto.Assertions.RequireRollbackHash!.Value,
                dto.Assertions.RequireSourceBytesUnchanged!.Value));
        errors = Array.Empty<string>();
        return true;
    }

    private static void ValidateDto(ScenarioDto dto, string scenarioDir, List<string> errors)
    {
        if (dto.SchemaVersion != SupportedSchemaVersion)
            errors.Add($"schemaVersion 必须为 {SupportedSchemaVersion}（实际 {dto.SchemaVersion?.ToString() ?? "缺省"}）。");

        ValidateSpecimen(dto.Specimen, errors);
        ValidateAutoAdjudication(dto.AutoAdjudication, errors);

        // skillDirs：每项相对 scenario 文件解析，目录必须存在且能被 SkillLoader 加载。
        if (dto.SkillDirs is null)
        {
            errors.Add("缺 skillDirs。");
        }
        else
        {
            foreach (string? dir in dto.SkillDirs)
                ValidateSkillDir(dir, scenarioDir, errors);
        }

        // layerRules：层名唯一（OrdinalIgnoreCase，与层映射/别名同口径）、class 必须是已定义的
        // 非 Unknown 枚举名（全数字串拒绝——Enum.TryParse 会把 "5" 解析成已定义数值）。
        if (dto.LayerRules is null)
        {
            errors.Add("缺 layerRules。");
        }
        else
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (LayerRuleDto? rule in dto.LayerRules)
            {
                if (rule is null || string.IsNullOrWhiteSpace(rule.Layer))
                {
                    errors.Add("layerRules 层名不得为空。");
                    continue;
                }
                if (!seen.Add(rule.Layer))
                    errors.Add($"layerRules 层名重复: {rule.Layer}。");
                SemanticClass cls = SemanticClass.Unknown;
                bool legal = !string.IsNullOrWhiteSpace(rule.Class)
                    && !rule.Class.All(char.IsAsciiDigit)
                    && Enum.TryParse(rule.Class, ignoreCase: true, out cls)
                    && string.Equals(Enum.GetName(typeof(SemanticClass), cls), rule.Class,
                        StringComparison.OrdinalIgnoreCase);
                if (!legal)
                    errors.Add($"layerRules class 非法: {rule.Layer}={rule.Class ?? "缺省"}。");
                else if (cls == SemanticClass.Unknown)
                    errors.Add($"layerRules class 不得为 Unknown: {rule.Layer}。");
            }
        }

        // transaction：当前只支持 add-text 最小闭环，五参齐全（不含隐藏默认值）。
        if (dto.Transaction is null)
        {
            errors.Add("缺 transaction。");
        }
        else
        {
            if (!string.Equals(dto.Transaction.Kind, RequiredTransactionKind, StringComparison.Ordinal))
                errors.Add($"transaction.kind 必须为 {RequiredTransactionKind}。");
            if (dto.Transaction.Params is null)
            {
                errors.Add("transaction.params 缺失。");
            }
            else
            {
                foreach (string key in RequiredTransactionParams)
                {
                    if (!dto.Transaction.Params.TryGetValue(key, out JsonElement value))
                    {
                        errors.Add($"transaction.params 缺少必需键: {key}。");
                        continue;
                    }
                    if (!TryParamText(value, out _))
                        errors.Add($"transaction.params.{key} 必须是字符串/数值/布尔。");
                }
            }
        }

        if (dto.Assertions is null)
            errors.Add("缺 assertions。");
        else if (dto.Assertions.RequireMappedLayersAtLeast is null || dto.Assertions.RequireMappedBlocksAtLeast is null
            || dto.Assertions.RequireNoAmbiguousItems is null || dto.Assertions.RequireAuditChain is null
            || dto.Assertions.RequireRollbackHash is null || dto.Assertions.RequireSourceBytesUnchanged is null)
            errors.Add("assertions 字段不完整。");
    }

    private static void ValidateSpecimen(SpecimenDto? specimen, List<string> errors)
    {
        if (specimen is null)
        {
            errors.Add("缺 specimen。");
            return;
        }
        if (string.IsNullOrWhiteSpace(specimen.RelativePath))
            errors.Add("specimen.relativePath 不得为空。");
        if (specimen.Sha256 is null || specimen.Sha256.Length != Sha256HexLength
            || !specimen.Sha256.All(Uri.IsHexDigit))
            errors.Add($"specimen.sha256 必须为 {Sha256HexLength} 位 hex。");
        if (!string.Equals(specimen.ExpectedGate, RequiredGate, StringComparison.Ordinal))
            errors.Add($"specimen.expectedGate 必须为 {RequiredGate}。");
        if (specimen.ExpectedCensusTotal != 0)
            errors.Add("specimen.expectedCensusTotal 必须为 0。");
    }

    private static void ValidateAutoAdjudication(AutoAdjudicationDto? auto, List<string> errors)
    {
        if (auto is null)
        {
            errors.Add("缺 autoAdjudication。");
            return;
        }
        if (auto.Enabled != true)
            errors.Add("autoAdjudication.enabled 必须为 true。");
        if (!string.Equals(auto.Scope, IsolatedScope, StringComparison.Ordinal))
            errors.Add($"autoAdjudication.scope 必须为 {IsolatedScope}。");
        if (auto.AllowProductionWrites != false)
            errors.Add("autoAdjudication.allowProductionWrites 必须为 false。");
        if (!string.Equals(auto.LayerPolicy, UniqueDeterministic, StringComparison.Ordinal))
            errors.Add($"autoAdjudication.layerPolicy 必须为 {UniqueDeterministic}。");
        if (!string.Equals(auto.BlockPolicy, UniqueDeterministic, StringComparison.Ordinal))
            errors.Add($"autoAdjudication.blockPolicy 必须为 {UniqueDeterministic}。");
    }

    private static void ValidateSkillDir(string? dir, string scenarioDir, List<string> errors)
    {
        if (string.IsNullOrWhiteSpace(dir))
        {
            errors.Add("skillDirs 条目不得为空。");
            return;
        }
        string resolved;
        try
        {
            resolved = Path.GetFullPath(Path.Combine(scenarioDir, dir));
        }
        catch (Exception ex)
        {
            errors.Add($"skillDirs 路径非法: {dir}: {ex.Message}");
            return;
        }
        if (!Directory.Exists(resolved))
        {
            errors.Add($"skillDirs 目录不存在: {dir}");
            return;
        }
        try
        {
            SkillLoader.LoadDirectory(resolved);
        }
        catch (Exception ex)
        {
            errors.Add($"skillDirs 无法加载 skill 包: {dir}: {ex.Message}");
        }
    }

    // 已通过 ValidateSkillDir 校验（目录存在且 skill 包可加载），此处只做相对→绝对解析。
    private static IReadOnlyList<string> ResolveSkillDirs(IReadOnlyList<string> dirs, string scenarioDir) =>
        dirs.Select(dir => Path.GetFullPath(Path.Combine(scenarioDir, dir))).ToArray();

    private static IReadOnlyList<GreenLayerRule> BuildLayerRules(IReadOnlyList<LayerRuleDto> rules) =>
        rules.Select(rule => new GreenLayerRule(rule.Layer!,
            Enum.Parse<SemanticClass>(rule.Class!, ignoreCase: true))).ToArray();

    private static string ParamText(JsonElement value) => TryParamText(value, out string text) ? text : string.Empty;

    private static bool TryParamText(JsonElement value, out string text)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                text = value.GetString() ?? string.Empty;
                return true;
            case JsonValueKind.Number:
                text = value.GetRawText();
                return true;
            case JsonValueKind.True:
                text = "true";
                return true;
            case JsonValueKind.False:
                text = "false";
                return true;
            default:
                text = string.Empty;
                return false;
        }
    }

    // ---- DTO：属性名经 camelCase 策略与 schema 一一对应（未知成员拒绝） ---------------------------

    private sealed record ScenarioDto
    {
        public int? SchemaVersion { get; init; }
        public SpecimenDto? Specimen { get; init; }
        public AutoAdjudicationDto? AutoAdjudication { get; init; }
        public IReadOnlyList<string>? SkillDirs { get; init; }
        public IReadOnlyList<LayerRuleDto>? LayerRules { get; init; }
        public TransactionDto? Transaction { get; init; }
        public AssertionsDto? Assertions { get; init; }
    }

    private sealed record SpecimenDto
    {
        public string? RelativePath { get; init; }
        public string? Sha256 { get; init; }
        public string? ExpectedGate { get; init; }
        public int? ExpectedCensusTotal { get; init; }
    }

    private sealed record AutoAdjudicationDto
    {
        public bool? Enabled { get; init; }
        public string? Scope { get; init; }
        public string? LayerPolicy { get; init; }
        public string? BlockPolicy { get; init; }
        public bool? AllowProductionWrites { get; init; }
    }

    private sealed record LayerRuleDto
    {
        public string? Layer { get; init; }
        public string? Class { get; init; }
    }

    private sealed record TransactionDto
    {
        public string? Kind { get; init; }
        public IReadOnlyDictionary<string, JsonElement>? Params { get; init; }
    }

    private sealed record AssertionsDto
    {
        public int? RequireMappedLayersAtLeast { get; init; }
        public int? RequireMappedBlocksAtLeast { get; init; }
        public bool? RequireNoAmbiguousItems { get; init; }
        public bool? RequireAuditChain { get; init; }
        public bool? RequireRollbackHash { get; init; }
        public bool? RequireSourceBytesUnchanged { get; init; }
    }
}
