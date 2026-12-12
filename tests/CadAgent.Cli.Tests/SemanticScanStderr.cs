namespace CadAgent.Cli.Tests;

/// <summary>
/// 切片#2 T7b2 起 <c>semantic scan</c> 默认自动深读：运行时非 acad（或桥不可用/外来实例/缺字体）
/// 时会多打一行「自动深读降级（reason）：guidance」操作者指引（spec §11 逐次披露）。
/// 既有 legacy 用例钉的是「无 relay 输出/无异常」的 stderr 契约，故先滤掉该类降级指引行再断言，
/// 不放松任何其他 stderr 内容（异常、用法错误、厂商警示仍照旧可见）。
/// </summary>
internal static class SemanticScanStderr
{
    private const string DegradePrefix = "自动深读降级";

    internal static string WithoutDeepReadDegrade(string stderr) =>
        string.Join("\n", stderr.Split('\n')
            .Where(l => !l.TrimStart().StartsWith(DegradePrefix, StringComparison.Ordinal)));
}
