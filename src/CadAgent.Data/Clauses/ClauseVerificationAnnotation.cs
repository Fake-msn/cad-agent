using CadAgent.Core;

namespace CadAgent.Data.Clauses;

/// <summary>
/// 切片#7 终审修复波 R4：审图报告「核对方式」注解（不动 RuleSource/Rule 冻结面，在填表处追加）。
/// 含 ClauseRef 的规则在核对方式文本后追加索引身份态（StandardVerification）与标志
/// （OcrSuspect/Truncated/IdentityPending/TablePresent/Duplicate）；索引不可用/条目缺失
/// 如实标注「标志未核」（不省略不假装）；legacy 规则（无 ClauseRef）文本逐字不变。
/// 格式：<c>{Verification}｜身份: {StandardVerification}｜[Truncated][IdentityPending]</c>；
/// Raw 条目基准恒为 <c>pending-original</c>（原始层不得冒充已核验）。
/// </summary>
public static class ClauseVerificationAnnotation
{
    /// <summary>标志展示序（枚举值升序，确定性输出）。</summary>
    private static readonly ClauseFlags[] FlagOrder =
    {
        ClauseFlags.OcrSuspect, ClauseFlags.Truncated, ClauseFlags.IdentityPending,
        ClauseFlags.TablePresent, ClauseFlags.Duplicate,
    };

    /// <summary>
    /// 构造单条规则的核对方式注解文本。<paramref name="record"/> 为索引绑定条目（可空）；
    /// <paramref name="indexAvailable"/> false 表示索引不可用（与条目缺失分别如实标注）。
    /// </summary>
    public static string BuildVerificationAnnotation(Rule rule, ClauseRecord? record,
        bool indexAvailable = true)
    {
        if (rule.ClauseRef is null) return rule.Source.Verification;                 // legacy 逐字不变
        if (!indexAvailable) return $"{rule.Source.Verification}｜索引不可用，标志未核";
        if (record is null) return $"{rule.Source.Verification}｜条款未命中，标志未核";

        string basis = record.Layer == ClauseLayer.Raw ? "pending-original" : rule.Source.Verification;
        var flags = new List<string>();
        foreach (ClauseFlags f in FlagOrder)
            if (record.Flags.HasFlag(f)) flags.Add($"[{f}]");
        string flagPart = flags.Count == 0 ? "" : "｜" + string.Concat(flags);
        return $"{basis}｜身份: {record.StandardVerification}{flagPart}";
    }
}
