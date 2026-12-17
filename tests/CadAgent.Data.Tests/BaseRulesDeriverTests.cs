using ACadSharp;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Core;
using CadAgent.Data.Base;
using Xunit;

namespace CadAgent.Data.Tests;

/// <summary>底图化规则反推（合成夹具）：匹配前缀、drop/hide/gray 判定、YAML 往返。</summary>
public class BaseRulesDeriverTests
{
    private static string WriteDwg(Action<CadDocument> populate)
    {
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        populate(doc);
        string path = Path.Combine(Path.GetTempPath(), $"base-derive-{Guid.NewGuid():N}.dwg");
        using (var fs = File.Create(path)) new DwgWriter(fs, doc).Write();
        return path;
    }

    [Fact]
    public void Derive_ClassifiesGrayHiddenDropped_WithBindPrefix()
    {
        string arch = WriteDwg(d =>
        {
            d.Layers.Add(new Layer("A-WALL") { Color = new Color(2) });
            d.Layers.Add(new Layer("A-ANNO-TEXT") { Color = new Color(3) });
            d.Layers.Add(new Layer("A-FURN") { Color = new Color(4) });
            d.Layers.Add(new Layer("A-DETAIL") { Color = new Color(5) });
        });
        string elec = WriteDwg(d =>
        {
            d.Layers.Add(new Layer("BASE$0$A-WALL") { Color = new Color(8) });
            var off = new Layer("BASE$0$A-ANNO-TEXT") { Color = new Color(8) };
            off.IsOn = false;
            d.Layers.Add(off);
            var frozen = new Layer("BASE$0$A-FURN") { Color = new Color(8) };
            frozen.Flags = LayerFlags.Frozen;
            d.Layers.Add(frozen);
        });
        try
        {
            var (rules, report) = BaseRulesDeriver.Derive(arch, elec);
            Assert.Equal(BaseAction.Gray, BaseRuleMatcher.Decide(rules, "A-WALL").Action);
            Assert.Equal(BaseAction.Hide, BaseRuleMatcher.Decide(rules, "A-ANNO-TEXT").Action);
            Assert.Equal(BaseAction.Hide, BaseRuleMatcher.Decide(rules, "A-FURN").Action);
            Assert.Equal(BaseAction.Drop, BaseRuleMatcher.Decide(rules, "A-DETAIL").Action);
            // 合并前补测（ISTQB L3）：弱断言（>=）改精确值钉死（夹具实测：默认层 "0" 在电气样本配对为 gray）。
            Assert.Equal(5, report.ArchLayers);   // 0 / A-WALL / A-ANNO-TEXT / A-FURN / A-DETAIL
            Assert.Equal(4, report.Matched);      // 0(gray) + A-WALL(gray) + A-ANNO-TEXT(hide) + A-FURN(hide)
            Assert.Equal(1, report.Dropped);      // A-DETAIL 未配对
            Assert.Equal(2, report.Hidden);
            Assert.Equal(2, report.Gray);
        }
        finally { File.Delete(arch); File.Delete(elec); }
    }

    [Fact]
    public void YamlWriter_RoundTripsThroughLoader()
    {
        var set = new BaseRuleSet(new[]
        {
            new BaseLayerRule("A-ANNO-*", BaseAction.Drop, true),
            new BaseLayerRule("A-WALL", BaseAction.Gray, false),
            new BaseLayerRule("含\"引号\\层", BaseAction.Hide, false),
        });
        string yaml = BaseRuleYamlWriter.Write(set, "generated");
        var back = BaseRuleLoader.LoadYaml(yaml);
        Assert.Equal(BaseAction.Drop, BaseRuleMatcher.Decide(back, "A-ANNO-X").Action);
        Assert.Equal(BaseAction.Gray, BaseRuleMatcher.Decide(back, "A-WALL").Action);
        Assert.Equal(BaseAction.Hide, BaseRuleMatcher.Decide(back, "含\"引号\\层").Action);
    }
}
