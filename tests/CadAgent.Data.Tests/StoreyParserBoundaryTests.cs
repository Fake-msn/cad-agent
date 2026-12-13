using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

/// <summary>R18⑥ 边界钉（防漂移）：降序列表 "3-1" 保序不展开（不凭空造 2 层）、Parse 级恒区间口径
/// （0.5 + RequiresConfirmation，永不自动归属）；负号重叠 "-3--1" 歧义不猜（空集合）。
/// 对照 StoreyParser.ParseFloorList 文档口径逐字钉住，改动两侧任一判据即红。</summary>
public class StoreyParserBoundaryTests
{
    private static SheetRecord Sheet(string name) =>
        new("S0", name, null, "1:100", "电气", null, (0, 0, 100, 100), null, new Dictionary<string, string>());

    [Fact]
    public void DescendingList_3To1_PreservesOrderAndStaysPending()
    {
        // ParseFloorList 级："3-1" 非升序区间不展开为 1..3，保序 [3,1]。
        Assert.Equal(new[] { 3, 1 }, StoreyParser.ParseFloorList("3-1"));
        // Parse 级：列表/区间恒 0.5 + RequiresConfirmation（永不自动归属）。
        var r = StoreyParser.Parse(Sheet("3-1层平面图"));
        Assert.Equal(new[] { 3, 1 }, r.Floors);
        Assert.Equal(0.5, r.Confidence);
        Assert.True(r.RequiresConfirmation);
    }

    [Fact]
    public void OverlappingNegativeSigns_Minus3ToMinus1_EmptyWithoutGuessing()
    {
        // ParseFloorList 级："-3--1" 负号与区间中缀撞车有歧义——不猜，空集合。
        Assert.Empty(StoreyParser.ParseFloorList("-3--1"));
        // Parse 级同样不猜：不得落成 [-3,-2,-1] 或 [3,1]，空集合 + 待确认。
        var r = StoreyParser.Parse(Sheet("-3--1层平面图"));
        Assert.Empty(r.Floors);
        Assert.True(r.RequiresConfirmation);
    }
}
