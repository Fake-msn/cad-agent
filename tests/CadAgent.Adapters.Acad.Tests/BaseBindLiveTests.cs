using ACadSharp;
using ACadSharp.Entities;
using ACadSharp.IO;
using ACadSharp.Tables;
using CadAgent.Adapters.Acad;
using CadAgent.Core;
using CSMath;

namespace CadAgent.Adapters.Acad.Tests;

/// <summary>--bind 真机：合成建筑图 → TryBind → 原图不变、产物自包含且图层按动作改。
/// 守卫照同目录 live 测试惯例（AcadProbe 四态；AcadLive Collection 串行；不伪造绿）。</summary>
[Trait("Category", "RequiresAutoCAD")]
[Collection("AcadLive")]
public class BaseBindLiveTests
{
    [SkippableFact]
    public void Bind_RealAutoCad_EditsLayers_SavesCopy_LeavesArchUntouched()
    {
        Skip.IfNot(AcadProbe.Available, AcadProbe.SkipReason);
        string dir = Path.Combine(Path.GetTempPath(), $"base-bind-live-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        string arch = Path.Combine(dir, "建筑合成.dwg");
        string host = Path.Combine(dir, "底图绑定.dwg");
        var doc = new CadDocument();
        doc.Header.Version = ACadVersion.AC1027;
        doc.Layers.Add(new Layer("A-WALL") { Color = new Color(2) });
        doc.Layers.Add(new Layer("A-ANNO-TEXT") { Color = new Color(3) });
        doc.Layers.Add(new Layer("A-DETAIL") { Color = new Color(5) });
        doc.Entities.Add(new Line { StartPoint = new XYZ(0, 0, 0), EndPoint = new XYZ(100, 0, 0) });
        using (var fs = File.Create(arch)) new DwgWriter(fs, doc).Write();
        string shaBefore = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch)));
        var rules = BaseRuleLoader.LoadYaml("version: 1\ndefaultAction: gray\nrules:\n  - pattern: \"A-ANNO-*\"\n    action: hide\n  - pattern: \"A-DETAIL\"\n    action: drop\n");
        try
        {
            var r = BaseBindRunner.TryBind(() => new AcadRuntime(), arch, host, rules);
            Assert.True(r.Bound, r.DegradedReason);
            string shaAfter = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(arch)));
            Assert.Equal(shaBefore, shaAfter);                              // 原图未变
            // API 实测（同 BaseDrawingBuilder 惯例）：DwgReader 不 dispose 会持文件句柄（finally 删目录失败）；using 收口。
            using var backReader = new DwgReader(host);
            var back = backReader.Read();
            var wall = back.Layers.Single(l => l.Name == "A-WALL");
            Assert.Equal(8, wall.Color.Index);                              // 灰=color 8
            var anno = back.Layers.Single(l => l.Name == "A-ANNO-TEXT");
            Assert.False(anno.IsOn); Assert.False(anno.PlotFlag); Assert.True((anno.Flags & LayerFlags.Frozen) != 0);
            Assert.DoesNotContain(back.Layers, l => l.Name == "A-DETAIL");  // 真删
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
