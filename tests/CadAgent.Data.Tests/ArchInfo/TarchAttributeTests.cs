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
}
