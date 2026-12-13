using System.Text.RegularExpressions;
using ACadSharp.Entities;
using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>设计说明层数扫描（切片#6 spec §7）：只作 0.5 证据披露，不拦截、不进闸口。</summary>
public static class DesignNoteFloorScanner
{
    public const double Confidence = 0.5;
    private static readonly Regex AboveRx = new(@"(?:地上|共)\s*(?<n>\d+)\s*层", RegexOptions.Compiled);
    private static readonly Regex BelowRx = new(@"(?:地下)\s*(?<n>\d+)\s*层", RegexOptions.Compiled);

    public static IReadOnlyList<FloorEvidence> Scan(IReadOnlyList<WalkedEntity> walked)
    {
        var result = new List<FloorEvidence>();
        foreach (var w in walked)
        {
            if (w.Entity is not TextEntity t) continue;
            string text = (t.Value ?? "").Trim();
            if (text.Length == 0) continue;
            var a = AboveRx.Match(text); var b = BelowRx.Match(text);
            if (!a.Success && !b.Success) continue;
            int? above = null, below = null;
            if (a.Success)
            {
                if (!int.TryParse(a.Groups["n"].Value, out int av)) continue;   // 超长数字串解析失败→跳过该条证据（不猜、不崩）
                above = av;
            }
            if (b.Success)
            {
                if (!int.TryParse(b.Groups["n"].Value, out int bv)) continue;
                below = bv;
            }
            result.Add(new FloorEvidence(above, below, text, w.HandlePath, Confidence));
        }
        return result.OrderBy(e => e.Handle, StringComparer.Ordinal).ToList();
    }
}
