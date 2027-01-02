using CadAgent.Core.Cad;

namespace CadAgent.Adapters.Acad;

/// <summary>
/// <b>B（2027-01-02）：天正「版本 × 专业」→ <c>/p</c> profile 名 + AutoCAD 产品版本根。</b>
/// <para>本机配套（2027-01-02 只读核对）：T20V10（<c>C:\Tangent\TArchT20V10</c> = 建筑、<c>TElecT20V10</c> = 电气）
/// 装在 AutoCAD 2017（<c>R21.0</c>）；T20V5（<c>C:\Tangent\TElecT20V5</c> = 电气）装在 AutoCAD 2014（<c>R19.1</c>）。
/// 此前 profile 名（<see cref="TArchProfileName"/> = TElec20V5）与版本根（<see cref="RegistryProductRoot"/> = R19.1）
/// 均硬编码 —— 无法按需选 V10 + 2017。</para>
/// <para>入口：环境变量 <c>CADAGENT_TARCH_VERSION</c>（V5 | V10，默认 V5）+
/// <c>CADAGENT_TARCH_DISCIPLINE</c>（elec | arch，默认 elec）；非法值 <b>fail-loud</b>（CadRuntimeException）。
/// 默认组合（V5 + elec）→ TElec20V5 / R19.1，与历史行为逐字一致。</para>
/// </summary>
public sealed partial class AcadRuntime
{
    internal const string TArchVersionVariable = "CADAGENT_TARCH_VERSION";
    internal const string TArchDisciplineVariable = "CADAGENT_TARCH_DISCIPLINE";

    /// <summary>版本 → AutoCAD 产品版本根（注册表 <c>Software\Autodesk\AutoCAD\R*</c>）。</summary>
    internal static readonly IReadOnlyDictionary<string, string> TArchVersionToProductRoot =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["V5"] = @"Software\Autodesk\AutoCAD\R19.1",    // AutoCAD 2014
            ["V10"] = @"Software\Autodesk\AutoCAD\R21.0",  // AutoCAD 2017
        };

    /// <summary>专业 → profile 名前缀（天正产品代号）。</summary>
    internal static readonly IReadOnlyDictionary<string, string> TArchDisciplinePrefix =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["elec"] = "TElec",   // 电气
            ["arch"] = "TArch",   // 建筑
        };

    internal sealed record TArchLaunchTarget(
        string Version, string Discipline, string ProfileName, string RegistryProductRoot);

    /// <summary>
    /// 解析当前选择：参数覆盖优先、其次环境变量、最后默认（V5 + elec）。
    /// 非法版本/专业 → <see cref="CadRuntimeException"/>（fail-loud，不猜、不静默回退）。
    /// </summary>
    internal static TArchLaunchTarget ResolveTArchLaunchTarget(
        string? versionOverride = null, string? disciplineOverride = null)
    {
        string version = (versionOverride ?? Environment.GetEnvironmentVariable(TArchVersionVariable) ?? "").Trim();
        if (version.Length == 0) version = "V5";
        version = version.ToUpperInvariant();

        string discipline = (disciplineOverride ?? Environment.GetEnvironmentVariable(TArchDisciplineVariable) ?? "").Trim();
        if (discipline.Length == 0) discipline = "elec";
        discipline = discipline.ToLowerInvariant();

        if (!TArchVersionToProductRoot.TryGetValue(version, out string? root))
            throw new CadRuntimeException(
                $"不支持的 {TArchVersionVariable}='{version}'：仅支持 V5（AutoCAD 2014）/ V10（AutoCAD 2017）");
        if (!TArchDisciplinePrefix.TryGetValue(discipline, out string? prefix))
            throw new CadRuntimeException(
                $"不支持的 {TArchDisciplineVariable}='{discipline}'：仅支持 elec（电气 TElec）/ arch（建筑 TArch）");

        string profile = prefix + "20" + version;   // TElec20V5 / TElec20V10 / TArch20V10 / TArch20V5
        return new TArchLaunchTarget(version, discipline, profile, root);
    }

    /// <summary>当前生效的天正 profile 名（由 <see cref="ResolveTArchLaunchTarget"/> 决定）。</summary>
    internal static string CurrentTArchProfileName() => ResolveTArchLaunchTarget().ProfileName;

    /// <summary>
    /// 由 profile 名推断产品版本根（…20V10 → R21.0；…20V5 → R19.1）；不可识别 → null
    /// （调用方回退 <see cref="RegistryProductRoot"/> 旧常量，保持历史兼容）。
    /// </summary>
    internal static string? RegistryProductRootForProfile(string profileName)
    {
        if (string.IsNullOrWhiteSpace(profileName)) return null;
        foreach (var kv in TArchVersionToProductRoot)
        {
            if (profileName.EndsWith("20" + kv.Key, StringComparison.OrdinalIgnoreCase))
                return kv.Value;
        }
        return null;
    }
}
