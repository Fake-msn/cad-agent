using CadAgent.Core;
using CadAgent.Data.Semantic;

namespace CadAgent.Data.Tests;

/// <summary>切片#6 T2：楼层解析矩阵——单一层号自动（0.95）、区间/列表待确认（0.5）、
/// 无层号类型桶（屋面/设备层等）、无层号不可判定、冲突不猜、标题栏优先。</summary>
public class StoreyParserTests
{
    private static SheetRecord Sheet(string name, string? number = null,
        IReadOnlyDictionary<string, string>? attrs = null) =>
        new("S0", name, number, "1:100", "电气", null, (0, 0, 100, 100), null,
            attrs ?? new Dictionary<string, string>());

    [Theory]
    [InlineData("一层平面图", 1, FloorKind.Ground)]
    [InlineData("1F平面图", 1, FloorKind.Ground)]
    [InlineData("三层平面图", 3, FloorKind.Upper)]
    [InlineData("十层平面图", 10, FloorKind.Upper)]
    [InlineData("十一层平面图", 11, FloorKind.Upper)]
    [InlineData("二十三层平面图", 23, FloorKind.Upper)]
    [InlineData("负一层平面图", -1, FloorKind.Basement)]
    [InlineData("地下2层平面图", -2, FloorKind.Basement)]
    [InlineData("B1平面图", -1, FloorKind.Basement)]
    public void Parse_SingleFloor_AutoWithHighConfidence(string name, int floor, FloorKind kind)
    {
        var r = StoreyParser.Parse(Sheet(name));
        Assert.Equal(new[] { floor }, r.Floors);
        Assert.Equal(kind, r.Kind);
        Assert.Equal(0.95, r.Confidence);
        Assert.False(r.RequiresConfirmation);
    }

    [Theory]
    [InlineData("屋面平面图", FloorKind.Roof)]
    [InlineData("屋顶平面图", FloorKind.Roof)]
    [InlineData("机房层平面图", FloorKind.Equipment)]
    [InlineData("设备层平面图", FloorKind.Equipment)]
    [InlineData("夹层平面图", FloorKind.Mezzanine)]
    [InlineData("避难层平面图", FloorKind.Refuge)]
    public void Parse_NoNumberButKindKnown_TypedBucketWithoutConfirmation(string name, FloorKind kind)
    {
        var r = StoreyParser.Parse(Sheet(name));
        Assert.Empty(r.Floors);
        Assert.Equal(kind, r.Kind);
        Assert.Equal(0.95, r.Confidence);
        Assert.False(r.RequiresConfirmation);
    }

    [Theory]
    [InlineData("1~3层平面图", new[] { 1, 2, 3 })]
    [InlineData("1-4层平面图", new[] { 1, 2, 3, 4 })]
    [InlineData("2，4，6层平面图", new[] { 2, 4, 6 })]
    [InlineData("一~三层平面图", new[] { 1, 2, 3 })]      // A：中文区间（修前误判 [3] 0.95 自动归属）
    [InlineData("二，四，六层平面图", new[] { 2, 4, 6 })]  // A：中文列表（修前误判 [6] 0.95 自动归属）
    [InlineData("1~3F平面图", new[] { 1, 2, 3 })]         // A：F 后缀区间（修前 Single 拾 "3F" 自动归属）
    public void Parse_RangeOrList_RequiresConfirmation(string name, int[] floors)
    {
        var r = StoreyParser.Parse(Sheet(name));
        Assert.Equal(floors, r.Floors);
        Assert.Equal(0.5, r.Confidence);
        Assert.True(r.RequiresConfirmation);   // 永不自动归属（spec §4 不变量 1）
        Assert.Null(r.FloorLabel);
    }

    [Theory]
    [InlineData("地下1~2层平面图", new[] { -1, -2 })]   // C：紧邻前缀「地下」→ 整体取负
    [InlineData("负1~2层平面图", new[] { -1, -2 })]     // C：前缀「负」
    [InlineData("B1~2层平面图", new[] { -1, -2 })]       // C：前缀「B」（区间形态，非单层 B1）
    public void Parse_BasementRange_NegatesWholeSet(string name, int[] floors)
    {
        var r = StoreyParser.Parse(Sheet(name));
        Assert.Equal(floors, r.Floors);
        Assert.Equal(FloorKind.Basement, r.Kind);
        Assert.Equal(0.5, r.Confidence);
        Assert.True(r.RequiresConfirmation);
    }

    [Theory]
    // A 兜底：文本含区间/列表分隔符而 ListRx 未命中 → 空集合+待确认（宁可待确认不猜），
    // 覆盖单层/地下室部分命中（"一层，北区"修前被单层规则误自动归属 [1]）。
    [InlineData("一层，北区平面图")]
    [InlineData("3~屋面层平面图")]
    public void Parse_SeparatorPresentButListUnparsed_EmptyAndRequiresConfirmation(string name)
    {
        var r = StoreyParser.Parse(Sheet(name));
        Assert.Empty(r.Floors);
        Assert.Equal(FloorKind.Unknown, r.Kind);
        Assert.Equal(0, r.Confidence);
        Assert.True(r.RequiresConfirmation);
        Assert.Contains(name, r.Evidence);   // 证据原文
    }

    [Fact]
    public void Parse_NoFloorAndNoKind_EmptyAndRequiresConfirmation()
    {
        var r = StoreyParser.Parse(Sheet("平面图"));
        Assert.Empty(r.Floors);
        Assert.Equal(FloorKind.Unknown, r.Kind);
        Assert.True(r.RequiresConfirmation);
        Assert.Equal(0, r.Confidence);
    }

    [Fact]
    public void Parse_ConflictingFloors_DoesNotGuess()
    {
        var r = StoreyParser.Parse(Sheet("三层平面图（1F）"));
        Assert.Empty(r.Floors);
        Assert.True(r.RequiresConfirmation);
        Assert.Contains("三层", r.Evidence);
        Assert.Contains("1F", r.Evidence);
    }

    [Fact]
    public void Parse_ConflictingAcrossRules_ReturnsEmptyWithBothEvidence()
    {
        // R1：Basement 命中后不得短路——「三层」也命中单层规则，跨规则楼层集不同→空集合+双证据（spec §7 不猜）
        var r = StoreyParser.Parse(Sheet("负一层平面图（三层）"));
        Assert.Empty(r.Floors);
        Assert.Equal(FloorKind.Unknown, r.Kind);
        Assert.True(r.RequiresConfirmation);
        Assert.Contains("负一", r.Evidence);
        Assert.Contains("三层", r.Evidence);
    }

    [Fact]
    public void Parse_SynonymousBasementNotations_SingleFloor()
    {
        // R2：同一规则（Basement）两处同义命中「地下二层」≡「B2F」楼层集一致 → 单一证据来源 [-2]，
        // 全部命中片段须一并掩去，残留「2F」不得被单层规则误读为正层伪造跨规则冲突。
        var r = StoreyParser.Parse(Sheet("地下二层平面图（B2F）"));
        Assert.Equal(new[] { -2 }, r.Floors);
        Assert.Equal(FloorKind.Basement, r.Kind);
        Assert.Equal(0.95, r.Confidence);
        Assert.False(r.RequiresConfirmation);
    }

    [Fact]
    public void Parse_SynonymousBasementPrefix_SingleFloor()
    {
        // R2：前缀写法「B1」与「地下一层」同为 {-1}，不得因只掩第一处而误冲突。
        var r = StoreyParser.Parse(Sheet("B1地下一层平面图"));
        Assert.Equal(new[] { -1 }, r.Floors);
        Assert.Equal(FloorKind.Basement, r.Kind);
        Assert.False(r.RequiresConfirmation);
    }

    [Fact]
    public void Parse_TitleAttributeTakesPriorityOverName()
    {
        var attrs = new Dictionary<string, string> { ["图名"] = "五层平面图" };
        var r = StoreyParser.Parse(Sheet("平面图", attrs: attrs));
        Assert.Equal(new[] { 5 }, r.Floors);
        Assert.Contains("图名", r.Evidence);
    }

    [Fact]
    public void Parse_AttributeMissing_FallsBackToNameWithSourceNoted()
    {
        var r = StoreyParser.Parse(Sheet("二层平面图", number: "E-02"));
        Assert.Equal(new[] { 2 }, r.Floors);
        Assert.Contains("Name", r.Evidence);
    }

    [Fact]
    public void ParseFloorList_AcceptsRangeTildeAndComma()
    {
        Assert.Equal(new[] { 1, 2, 3 }, StoreyParser.ParseFloorList("1-3"));
        Assert.Equal(new[] { 1, 2, 3 }, StoreyParser.ParseFloorList("1~3"));
        Assert.Equal(new[] { 2, 4, 6 }, StoreyParser.ParseFloorList("2,4,6"));
        Assert.Equal(new[] { 5 }, StoreyParser.ParseFloorList("5"));
    }

    [Fact]
    public void ParseFloorList_ChineseNumerals_RangeAndList()
    {
        Assert.Equal(new[] { 1, 2, 3 }, StoreyParser.ParseFloorList("一~三"));   // A：confirm-storey 同语法可用
        Assert.Equal(new[] { 2, 4, 6 }, StoreyParser.ParseFloorList("二，四，六"));
    }

    [Fact]
    public void ParseFloorList_PreservesNegativeSigns()
    {
        // B：分隔符盲切 `-` 会把负楼层切成正数（"-3~-1"→[1,3]、"-1"→[1]），
        // 用户照文档 confirm-storey --floors -3~-1 会把地下共享图静默确认成地上层——回归钉死。
        Assert.Equal(new[] { -3, -2, -1 }, StoreyParser.ParseFloorList("-3~-1"));
        Assert.Equal(new[] { -1 }, StoreyParser.ParseFloorList("-1"));
        Assert.Equal(new[] { -1, -2 }, StoreyParser.ParseFloorList("-1,-2"));
        Assert.Equal(new[] { 1, 2, 3 }, StoreyParser.ParseFloorList("1-3"));     // 正区间中缀不回归
    }

    [Fact]
    public void ParseChineseNumeral_HandlesUpToNinetyNine()
    {
        Assert.Equal(1, StoreyParser.ParseChineseNumeral("一"));
        Assert.Equal(10, StoreyParser.ParseChineseNumeral("十"));
        Assert.Equal(11, StoreyParser.ParseChineseNumeral("十一"));
        Assert.Equal(23, StoreyParser.ParseChineseNumeral("二十三"));
        Assert.Equal(99, StoreyParser.ParseChineseNumeral("九十九"));
        Assert.Null(StoreyParser.ParseChineseNumeral("甲"));
    }
}
