using CadAgent.Core;
using CadAgent.Core.Cad.Tarch;
using CadAgent.Data;
using CadAgent.Data.ArchInfo;

namespace CadAgent.Data.Tests;

/// <summary>
/// T7（R-6）：天正解码记录属性级——ElevationExtractor/RoomDetailExtractor 消费
/// ctx.TarchDecoded 的合成单测。属性级事实无几何定位依据：SheetId/Centroid/Bbox 一律
/// null（不造精度），Provenance=NativeObject、Confidence=ArchConfidence.Rule。
/// </summary>
public class TarchAttributeTests : IDisposable
{
    private readonly string _path = DxfFixture.CreateTempDxf(DxfFixture.AddSampleLine);

    public void Dispose() => File.Delete(_path);

    private static TarchDecodedRecord Rec(string handle, string dxfClass, TarchEntityKind kind, params string[] textItems) =>
        new(handle, dxfClass, kind, null, null, textItems,
            new Dictionary<string, string?>(), Array.Empty<TchPointTriple>(), "inline", 0, Array.Empty<string>());

    private ArchInfoContext Ctx(IReadOnlyList<TarchDecodedRecord> records, ArchRuleSet? rules = null) =>
        ArchInfoContext.Build(DrawingSession.Load(_path), null, rules ?? ArchRuleSet.Empty, tarchDecoded: records);

    [Fact]
    public void ElevationFromTarch_ProducesFact()
    {
        var rec = Rec("2B", "TCH_ELEVATION", TarchEntityKind.Elevation, "±0.000");
        var r = ElevationExtractor.Extract(Ctx(new[] { rec }));

        var fact = Assert.Single(r.Elevations);
        Assert.Equal(0.0, fact.ValueMeters);
        Assert.Equal("±0.000", fact.Text);
        Assert.Equal(Provenance.NativeObject, fact.Provenance);   // R-6
        Assert.Equal(ArchConfidence.Rule, fact.Confidence);      // R-6
        Assert.Null(fact.SheetId);                               // R-6：无幅面定位依据不造
        Assert.Equal("2B", fact.Handle);
        Assert.Equal("elevation:-:2B", fact.FactId);
    }

    [Fact]
    public void RoomFromTarch_PairsNameAndArea()
    {
        var rec = Rec("2C", "TCH_SPACE", TarchEntityKind.Space, "配电间", "12.5");
        var rules = ArchRuleLoader.LoadYaml("""
roomKeywords:
  - { keyword: "配电", function: electricalRoom, electricalRelevant: true }
""");
        var r = RoomDetailExtractor.Extract(Ctx(new[] { rec }, rules));

        var room = Assert.Single(r.Rooms);
        Assert.Equal("配电间", room.Name);
        Assert.Equal(12.5, room.AreaM2!.Value, 2);
        Assert.Equal(RoomFunction.ElectricalRoom, room.Function);   // 现有分类助手
        Assert.True(room.ElectricalRelevant);                        // 现有判定
        Assert.Equal(Provenance.NativeObject, room.Provenance);      // R-6
        Assert.Equal(ArchConfidence.Rule, room.Confidence);          // R-6
        Assert.Null(room.SheetId);                                   // R-6
        Assert.Equal("2C", room.Handle);
        Assert.Null(room.Centroid);                                  // R-6：不造精度
        Assert.Null(room.Bbox);                                      // R-6：不造精度
        Assert.Equal("tarch 解码 TCH_SPACE", room.Evidence);
        Assert.Empty(r.UnassignedTexts);
    }

    [Fact]
    public void UnparsableTarchElevation_GoesToWarnings()
    {
        var rec = Rec("2D", "TCH_ELEVATION", TarchEntityKind.Elevation, "标高见说明");
        var r = ElevationExtractor.Extract(Ctx(new[] { rec }));

        Assert.Empty(r.Elevations);                                  // 解不出不进事实（不变量 3）
        Assert.Contains(r.Warnings, w => w.Contains("标高见说明") && w.Contains("2D"));
    }

    [Fact]
    public void EnvelopeFromTarch_Wall_Opening_Mapped()
    {
        // T8（R-6）：Kind∈{Wall,Opening,Column} 进围护；TCH_DOOR/TCH_WINDOW/TCH_OPENING 经
        // ClassifyTarchClass 合类为 Kind=Opening（R-3：合类后 DOOR/WINDOW 之分保留在 DxfClass）
        // → 按 DxfClass 细分 Door/Window/Opening。无几何定位依据：SheetId/Bbox 一律 null（不造精度）。
        var recs = new[]
        {
            Rec("30", "TCH_WALL", TarchEntityKind.Wall) with { Layer = "A-WALL", Label = "W1" },
            Rec("31", "TCH_DOOR", TarchEntityKind.Opening) with { Label = "M1" },
            Rec("32", "TCH_WINDOW", TarchEntityKind.Opening),
            Rec("33", "TCH_OPENING", TarchEntityKind.Opening),
            Rec("34", "TCH_COLUMN", TarchEntityKind.Column),
        };
        var r = EnvelopeExtractor.Extract(Ctx(recs));

        Assert.Equal(5, r.Items.Count);
        var wall = r.Items.Single(i => i.Handle == "30");
        Assert.Equal(ArchElementKind.Wall, wall.Kind);
        Assert.Equal("A-WALL", wall.Layer);                        // rec.Layer 透传
        Assert.Equal("tarch 解码 TCH_WALL:W1", wall.Evidence);      // 模板 $\"…{DxfClass}:{Label}\"
        Assert.Equal("envelope:-:30", wall.FactId);

        Assert.Equal(ArchElementKind.Door, r.Items.Single(i => i.Handle == "31").Kind);     // DxfClass 含 DOOR
        Assert.Equal("tarch 解码 TCH_DOOR:M1", r.Items.Single(i => i.Handle == "31").Evidence);
        Assert.Equal(ArchElementKind.Window, r.Items.Single(i => i.Handle == "32").Kind);   // 含 WINDOW
        Assert.Equal("tarch 解码 TCH_WINDOW:", r.Items.Single(i => i.Handle == "32").Evidence); // Label null→空串
        Assert.Equal(ArchElementKind.Opening, r.Items.Single(i => i.Handle == "33").Kind);  // 否则 Opening
        Assert.Equal(ArchElementKind.Column, r.Items.Single(i => i.Handle == "34").Kind);
        Assert.Equal("", r.Items.Single(i => i.Handle == "31").Layer);                      // rec.Layer ?? ""

        Assert.All(r.Items, f =>
        {
            Assert.Null(f.SheetId);                              // R-6：无幅面定位依据不造
            Assert.Null(f.Bbox);                                 // R-6：无几何不造包围盒
            Assert.Equal(Provenance.NativeObject, f.Provenance); // R-6
            Assert.Equal(ArchConfidence.Rule, f.Confidence);     // R-6
        });
    }

    [Fact]
    public void AxisFromTarch_Unlocatable_GoesToAmbiguous()
    {
        // T8（R-6）：TCH_DECODED 无轴坐标——合 LabelRx 的轴号无几何定位依据，逐条进
        // AmbiguousLabels（plan 逐字形状），绝不造 AxisFact 位置（不变量 3）。
        // TextItems 与 Label 两源同规则（含空 Label 不吞没 TextItems 候选）。
        var textRec = Rec("2E", "TCH_AXIS", TarchEntityKind.Axis, "A");
        var labelRec = Rec("2F", "TCH_AXIS", TarchEntityKind.Axis) with { Label = "B" };
        var r = AxisGridExtractor.Extract(Ctx(new[] { textRec, labelRec }));

        Assert.Empty(r.Axes);                                                           // R-6：不造位置
        Assert.Contains("tarch 轴号 A（2E）无法定位", r.AmbiguousLabels);                // plan 逐字
        Assert.Contains("tarch 轴号 B（2F）无法定位", r.AmbiguousLabels);                // Label 源同规则
        Assert.Equal(2, r.AmbiguousLabels.Count);                                       // 不多造不重复
    }

    [Fact]
    public void AxisFromTarch_HyphenatedLabel_Disclosed()
    {
        // 终审 Fix 1：连字符轴号（"1-A"/"1-1"/"2-B"/"3-4"…）不合 LabelRx——不得静默蒸发
        // （真实语料 s1 15/20 条 TCH_AXIS_LABEL 记录共 26 条此类文本曾整体消失），
        // 走「格式未识别」兄弟句披露；合 LabelRx 的仍保留 plan 逐字形状（上一测试）。
        var rec = Rec("2H", "TCH_AXIS", TarchEntityKind.Axis, "1-A");
        var r = AxisGridExtractor.Extract(Ctx(new[] { rec }));

        Assert.Empty(r.Axes);                                                           // R-6：不造位置
        Assert.Contains("tarch 轴号 1-A（2H）格式未识别，无法定位", r.AmbiguousLabels);
    }

    [Fact]
    public void AxisFromTarch_PaddedLabel_TrimmedToValidLabel()
    {
        // 终审 Fix 1：tarch 候选 Trim() 后匹配——" A " 按合法轴号 "A" 走 plan 逐字句
        // （" A " 不再因空白蒸发），Trim 后单条披露不重复。
        var rec = Rec("2I", "TCH_AXIS", TarchEntityKind.Axis, " A ");
        var r = AxisGridExtractor.Extract(Ctx(new[] { rec }));

        Assert.Empty(r.Axes);
        // Trim 后单条披露不重复，逐字 plan 形状
        Assert.Equal("tarch 轴号 A（2I）无法定位", Assert.Single(r.AmbiguousLabels));
    }

    [Fact]
    public void RoomFromTarch_BareInteger_NotPaired()
    {
        // 终审 Fix 2：裸整数（无单位无小数点）不作面积候选——房号 "101" 不得被当面积
        // 伪造 RoomDetailFact(AreaM2=101)（语料 TCH_SPACE 房号 1001–1046）。
        // 零事实、原文进 UnassignedTexts + 警示行（房号/面积未分，不吞不猜）；
        // 小数面积仍有效（RoomFromTarch_PairsNameAndArea 钉 ["配电间","12.5"]）。
        var rec = Rec("2G", "TCH_SPACE", TarchEntityKind.Space, "配电间", "101");
        var r = RoomDetailExtractor.Extract(Ctx(new[] { rec }));

        Assert.Empty(r.Rooms);
        Assert.Contains("101", r.UnassignedTexts);
        Assert.Contains("tarch 房间数值存疑（房号/面积未分）: '101'（2G）", r.Warnings);
    }

    [Theory]
    [InlineData("12㎡")]
    [InlineData("12m2")]
    [InlineData("12m²")]
    public void RoomFromTarch_UnitIntegerArea_PairsWithRoomName(string areaText)
    {
        // 面积防伪造边界（a）：带显式单位（㎡/m2/m²）的整数是合法面积候选（IsTarchArea：
        // 单位豁免裸整数门）——与房名恰一配一成 RoomDetailFact(AreaM2=12)，不落未归属、
        // 不发房号/面积未分警示。
        var rec = Rec("2J", "TCH_SPACE", TarchEntityKind.Space, "配电间", areaText);
        var r = RoomDetailExtractor.Extract(Ctx(new[] { rec }));

        var room = Assert.Single(r.Rooms);
        Assert.Equal("配电间", room.Name);
        Assert.Equal(12.0, room.AreaM2!.Value, 2);
        Assert.Empty(r.UnassignedTexts);
        Assert.Empty(r.Warnings);
    }

    [Fact]
    public void RoomFromTarch_TwoDecimalAreaCandidates_ZeroForgery()
    {
        // 面积防伪造边界（b）：双小数面积候选 → 配对歧义（面积候选 ≠ 恰一）→ 零 rooms、
        // 三条原文全进 UnassignedTexts（不吞）、零伪造（不挑一个候选造 AreaM2、也不发
        // 房号/面积未分警示——12.5/13.5 是带小数的面积形而非裸整数，按最终修复语义不伪造
        // 警示行）。
        var rec = Rec("2K", "TCH_SPACE", TarchEntityKind.Space, "配电间", "12.5", "13.5");
        var r = RoomDetailExtractor.Extract(Ctx(new[] { rec }));

        Assert.Empty(r.Rooms);
        Assert.Equal(new[] { "配电间", "12.5", "13.5" }, r.UnassignedTexts);
        Assert.Empty(r.Warnings);
    }
}
