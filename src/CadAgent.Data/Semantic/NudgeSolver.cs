using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>微调结果：解算后的点（未动则 Nudged=false）、审计（未动为 null）、未解冲突。</summary>
public sealed record NudgeResult(LuminairePoint Point, NudgeAudit? Audit,
    IReadOnlyList<ClearanceViolation> Remaining);

/// <summary>
/// 切片#1：净距冲突确定性微调（spec D1-5）。四要素钉死：步长 100mm、步长主序的方向次序
/// (+X→−X→+Y→−Y)、半径上限 floor(spacing/2/100)*100、首个合规解。穷尽→原位+未解违规
/// （不扩大半径、不静默挪出规则）。纯函数：同输入同输出。
/// </summary>
public static class NudgeSolver
{
    public const double StepMm = 100;

    private static readonly (string Name, double Dx, double Dy)[] Directions =
    {
        ("+X", 1, 0), ("-X", -1, 0), ("+Y", 0, 1), ("-Y", 0, -1),
    };

    public static NudgeResult TrySolve(LuminairePoint point, double halfSize, double spacing,
        IReadOnlyList<ObstacleItem> obstacles, IReadOnlyList<LuminairePoint> others,
        IReadOnlyList<ClearanceRule> rules)
    {
        var initial = ClearanceChecker.Check(point, halfSize, obstacles, others, rules);
        if (initial.Count == 0)
            return new NudgeResult(point, null, initial);

        double cap = Math.Floor(spacing / 2 / StepMm) * StepMm;
        for (double offset = StepMm; offset <= cap + 1e-9; offset += StepMm)
        {
            int stepIndex = (int)Math.Round(offset / StepMm);
            foreach (var (name, dx, dy) in Directions)
            {
                var candidate = point with
                {
                    X = point.X + dx * offset,
                    Y = point.Y + dy * offset,
                    Nudged = true,
                };
                if (ClearanceChecker.Check(candidate, halfSize, obstacles, others, rules).Count != 0)
                    continue;
                var audit = new NudgeAudit(point.X, point.Y, candidate.X, candidate.Y,
                    stepIndex, name, initial[0].RuleId);
                return new NudgeResult(candidate, audit, Array.Empty<ClearanceViolation>());
            }
        }
        return new NudgeResult(point, null, initial);
    }
}
