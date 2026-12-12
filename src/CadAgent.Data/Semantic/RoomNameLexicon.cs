using CadAgent.Core;

namespace CadAgent.Data.Semantic;

/// <summary>
/// 房名词表唯一来源（切片#2 spec §7）：内置默认逐字保留 RoomDetector 旧 13 词（兼容回归），
/// 院标 skill 的 rooms.yaml 追加真实图名（商铺/楼梯/变配电站/电井…）。
/// 并集按 Ordinal 去重，顺序＝默认词表在前、各包按传入序追加（确定性，便于诊断）。
/// </summary>
public static class RoomNameLexicon
{
    public static IReadOnlyList<string> Default { get; } = new[]
    {
        "客厅", "卧室", "主卧", "次卧", "厨房", "卫生间", "餐厅",
        "办公室", "会议室", "走廊", "阳台", "书房", "储物",
    };

    public static IReadOnlyCollection<string> Resolve(IReadOnlyList<SkillPackage>? packages)
    {
        var set = new HashSet<string>(Default, StringComparer.Ordinal);
        if (packages is not null)
            foreach (var pkg in packages)
                foreach (var raw in pkg.RoomNames)
                {
                    string name = raw.Trim();
                    if (name.Length > 0) set.Add(name);
                }
        return set;
    }
}
